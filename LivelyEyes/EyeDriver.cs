using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using Skeleton = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Skeleton;
using FFXIVClientStructs.Havok.Animation.Rig;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using GameCharacter = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using ObjectKind = FFXIVClientStructs.FFXIV.Client.Game.Object.ObjectKind;

namespace LivelyEyes;

/// <summary>
/// Turns the eyeballs (and, when following someone, the neck and head a little) every frame, after the game's
/// animation has posed the characters and before they are drawn: the same render call Customize+ edits bones in.
/// Only adds a small turn on top of what the animation did, so emotes and the game's own looking still show.
/// </summary>
public sealed unsafe partial class EyeDriver : IDisposable
{
    private const string RenderSignature = "E8 ?? ?? ?? ?? 48 81 C3 ?? ?? ?? ?? BF ?? ?? ?? ?? 33 ED";
    private const int MaxCharacters = 24;
    private const float Deg = MathF.PI / 180f;

    private readonly Plugin plugin;
    private readonly Hook<RenderDelegate>? hook;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private long lastTicks;

    private readonly Dictionary<ulong, Gaze> gazes = new();
    private readonly Dictionary<ulong, HeadState> heads = new();
    private readonly Dictionary<ulong, Motion> motion = new();
    private readonly Dictionary<(nint Pose, int Index), Written> written = new();
    private readonly Dictionary<nint, BoneMap> maps = new();
    private readonly Dictionary<(nint Skeleton, int Index), Quaternion> restTurns = new();
    private readonly List<Person> people = new();

    private bool failed;

    public EyeDriver(Plugin plugin)
    {
        this.plugin = plugin;
        try
        {
            var address = Plugin.SigScanner.ScanText(RenderSignature);
            this.hook = Plugin.Interop.HookFromAddress<RenderDelegate>(address, this.OnRender);
            this.hook.Enable();
            FileLog.Write($"started, render hook at 0x{address:X}");
        }
        catch (Exception ex)
        {
            this.Problem = "Couldn't hook into the game's rendering (a game update may have moved it). The eyes stay as the game has them.";
            Plugin.Log.Error(ex, "LivelyEyes: render hook failed");
            FileLog.Error(ex, "render hook");
        }
    }

    private delegate nint RenderDelegate(nint a1, nint a2, nint a3, int a4);

    /// <summary>Shown in the settings when something went wrong.</summary>
    public string? Problem { get; private set; }

    /// <summary>(Settings window) what the last update did, for finding out why nothing moves.</summary>
    public string Status { get => this.status; private set { if (value != this.status) FileLog.Write($"status: {value}"); this.status = value; } }
    private string status = "Not run yet.";
    public long Updates { get; private set; }
    public string MeStatus { get => this.meStatus; private set { if (value != this.meStatus) FileLog.Write($"me: {value}"); this.meStatus = value; } }
    private string meStatus = "-";
    public Vector2 MeAngles { get; private set; }
    /// <summary>Test: the eyes swung slowly left and right, ignoring everything else.</summary>
    public bool TestSwing { get; set; }
    private float swingTime;
    private (nint, int) checkEye;
    private readonly HashSet<nint> loggedFaces = new();
    /// <summary>People who have you targeted, since when (ms).</summary>
    private readonly Dictionary<ulong, long> targetedSince = new();
    private long nextScanLog;
    private string lastScanLog = string.Empty;
    private (nint Pose, int Head) watchFace;
    private readonly Dictionary<int, (Quaternion Turn, Vector3 At)> watchLast = new();
    private long nextWatch;

    /// <summary>
    /// (Diagnostics) After the game's update: each eye-ish bone of your face, against the head - logged when it
    /// turns or moves, so the bones the game itself moves the eyes with (looking at your target) can be found.
    /// </summary>
    private void WatchEyeBones()
    {
        if (this.watchFace.Pose == 0)
            return;
        var now = Environment.TickCount64;
        if (now < this.nextWatch)
            return;
        this.nextWatch = now + 250;
        var pose = (hkaPose*)this.watchFace.Pose;
        var head = BoneAt(pose, this.watchFace.Head);
        if (head == null)
            return;
        var headTurn = ToQuaternion(head->Rotation);
        var toHead = Quaternion.Inverse(headTurn);
        var headAt = ToVector(head->Translation);
        var bones = pose->Skeleton->Bones;
        var changes = new List<string>();
        for (var i = 0; i < bones.Length; i++)
        {
            var n = bones[i].Name.String ?? string.Empty;
            if (!n.Contains("eye", StringComparison.Ordinal))
                continue;
            var b = BoneAt(pose, i);
            if (b == null)
                continue;
            var turn = Quaternion.Normalize(toHead * ToQuaternion(b->Rotation));
            var at = Vector3.Transform(ToVector(b->Translation) - headAt, toHead);
            if (this.watchLast.TryGetValue(i, out var last))
            {
                var dot = Math.Clamp(MathF.Abs(Quaternion.Dot(turn, last.Turn)), 0f, 1f);
                var degrees = 2f * MathF.Acos(dot) / Deg;
                var moved = Vector3.Distance(at, last.At);
                if (degrees > 1.5f || moved > 0.0015f)
                    changes.Add($"{n} {degrees:0.0}deg {moved * 1000:0.0}mm");
            }

            this.watchLast[i] = (turn, at);
        }

        this.watchFace = default;
        if (changes.Count > 0)
            FileLog.Write("eye bones moved: " + string.Join(", ", changes));
    }

    /// <summary>(Diagnostics, once per face) its pose copies and its eye-ish bones, in LivelyEyes.log.</summary>
    private void LogFace(Skeleton* skeleton, int p, hkaPose* partial)
    {
        var slots = skeleton->PartialSkeletons[p].HavokPoses.Length;
        var copies = new List<string>();
        for (var slot = 0; slot < slots; slot++)
        {
            var pose = skeleton->PartialSkeletons[p].GetHavokPose(slot);
            copies.Add(pose == null ? "-" : pose == partial ? "this" : pose->Skeleton == partial->Skeleton ? "same skeleton" : "other");
        }

        var bones = partial->Skeleton->Bones;
        var names = new List<string>();
        for (var i = 0; i < bones.Length; i++)
        {
            var n = bones[i].Name.String ?? string.Empty;
            if (n.Contains("eye", StringComparison.OrdinalIgnoreCase) || n.Contains("me_", StringComparison.Ordinal) || n.Contains("mab", StringComparison.Ordinal) || n.Contains("kao", StringComparison.Ordinal))
                names.Add($"{i}:{n}");
        }

        FileLog.Write($"face skeleton {p}: {bones.Length} bones, pose copies [{string.Join(", ", copies)}]; eye-ish bones: {string.Join(" ", names)}");
    }
    private readonly List<(nint Pose, int Index, Quaternion Turn, hkQsTransformf Wrote)> pendingEyes = new();
    private int keptFrames, keptHits;
    private long nextKeptLog;
    /// <summary>Of the last frames, how often your left eye still held what we wrote when we came back (1 = always; 0 = something else rewrites it, or the game re-animates it every frame).</summary>
    public float KeptShare { get; private set; } = -1f;

    /// <summary>Your own eyes this frame: who they're on (entity id, 0: nobody), your head's turn (degrees), when. Null: not moved.</summary>
    public (uint Target, Vector2 Head, DateTime At)? MyGaze { get; private set; }

    private Configuration Config => this.plugin.Configuration;

    public void Dispose()
    {
        this.hook?.Disable();
        this.hook?.Dispose();
    }

    /// <summary>After a reload of the settings or a problem: start clean.</summary>
    public void Reset()
    {
        this.written.Clear();
        this.maps.Clear();
        this.restTurns.Clear();
        this.gazes.Clear();
        this.heads.Clear();
        this.motion.Clear();
        this.lives.Clear();
        this.binds.Clear();
        this.failed = false;
        if (this.hook != null)
            this.Problem = null;
    }

    private nint OnRender(nint a1, nint a2, nint a3, int a4)
    {
        if (this.failed) this.Status = "Stopped after an error.";
        else if (!this.Config.Enabled) this.Status = "Off.";
        else if (!WorldSteady()) this.Status = "Waiting (not logged in, or between areas).";
        if (!this.failed && this.Config.Enabled && WorldSteady())
        {
            try
            {
                this.Update();
            }
            catch (Exception ex)
            {
                this.failed = true;
                this.Problem = "The eye update failed and was switched off. Turn the plugin off and on (or reload it) to try again. See /xllog.";
                Plugin.Log.Error(ex, "LivelyEyes: eye update failed");
                FileLog.Error(ex, "eye update");
            }
        }

        var result = this.hook!.Original(a1, a2, a3, a4);
        try
        {
            this.AfterGame();
        }
        catch (Exception ex)
        {
            this.eyeWrites.Clear();
            FileLog.Error(ex, "after the game's update");
        }

        return result;
    }

    /// <summary>The eye turns written this frame (pose, bone, the turn added, what we wrote, whether it's your left eye).</summary>
    private readonly List<(nint Pose, int Index, Quaternion Turn, hkQsTransformf Wrote, bool MyLeft)> eyeWrites = new();
    private int afterFrames, afterChanged;
    private long nextAfterLog;
    /// <summary>How often the game changed your eye after we wrote it, this same frame (-1: not measured yet).</summary>
    public float GameChangedShare { get; private set; } = -1f;

    /// <summary>
    /// After the game's own update this frame: did it change the eyes we turned (its own look-at sets them)? With
    /// "Turn the eyes after the game" on, the turn is added again on top of what the game left.
    /// </summary>
    private void AfterGame()
    {
        this.WatchEyeBones();
        if (this.eyeWrites.Count == 0)
            return;
        foreach (var (posePtr, index, turn, wrote, myLeft) in this.eyeWrites)
        {
            var pose = (hkaPose*)posePtr;
            var bone = BoneAt(pose, index);
            if (bone == null)
                continue;
            var changed = !Same(*bone, wrote);
            if (myLeft)
            {
                this.afterFrames++;
                if (changed) this.afterChanged++;
            }

            if (this.Config.EyesAfterGame && changed)
            {
                var gameLeft = *bone;
                var r = Quaternion.Normalize(turn * ToQuaternion(bone->Rotation));
                bone->Rotation.X = r.X;
                bone->Rotation.Y = r.Y;
                bone->Rotation.Z = r.Z;
                bone->Rotation.W = r.W;
                this.written[(posePtr, index)] = new Written(gameLeft, *bone);   // (base: as the game left it - so turns never pile up)
            }
        }

        this.eyeWrites.Clear();
        if (this.afterFrames >= 60)
        {
            this.GameChangedShare = this.afterChanged / (float)this.afterFrames;
            this.afterFrames = this.afterChanged = 0;
            var now = Environment.TickCount64;
            if (now >= this.nextAfterLog)
            {
                this.nextAfterLog = now + 5000;
                FileLog.Write($"left eye: changed by the game after our write {this.GameChangedShare:P0} (turn again after the game: {this.Config.EyesAfterGame})");
            }
        }
    }

    /// <summary>Logged in and not between areas or logging out (characters can vanish mid-frame then).</summary>
    private static bool WorldSteady() =>
        Plugin.ClientState.IsLoggedIn
        && !Plugin.Condition[ConditionFlag.LoggingOut]
        && !Plugin.Condition[ConditionFlag.BetweenAreas]
        && !Plugin.Condition[ConditionFlag.BetweenAreas51];

    private void Update()
    {
        var ticks = this.clock.ElapsedTicks;
        var dt = this.lastTicks == 0 ? 0f : (float)((ticks - this.lastTicks) / (double)Stopwatch.Frequency);
        this.lastTicks = ticks;
        if (dt <= 0f)
            return;
        dt = MathF.Min(dt, 0.1f);

        var c = this.Config;
        this.Updates++;
        this.swingTime += dt;
        if (Plugin.Condition[ConditionFlag.OccupiedInCutSceneEvent] || Plugin.Condition[ConditionFlag.WatchingCutscene] || Plugin.Condition[ConditionFlag.WatchingCutscene78])
        {
            this.Status = "Paused: cutscene / talking to an NPC.";
            return;
        }

        if (!c.InDuty && (Plugin.Condition[ConditionFlag.BoundByDuty] || Plugin.Condition[ConditionFlag.BoundByDuty56] || Plugin.Condition[ConditionFlag.BoundByDuty95]))
        {
            this.Status = "Paused: in a duty (\"Also in duties\" is off).";
            return;
        }

        if (c.PauseInCombat && Plugin.Condition[ConditionFlag.InCombat])
        {
            this.Status = "Paused: in combat.";
            return;
        }

        var gpose = Plugin.ClientState.IsGPosing;
        if (gpose && !c.InGpose)
        {
            this.Status = "Paused: Group Pose (\"Also in Group Pose\" is off).";
            return;
        }

        var local = Plugin.Objects.LocalPlayer;
        if (local == null)
        {
            this.Status = "Waiting: no character yet.";
            return;
        }

        this.Status = "Running.";
        var localPos = local.Position;
        var now = Environment.TickCount64;

        // Everyone who can be looked at, and whose eyes we move.
        this.people.Clear();
        var stillTargeting = new HashSet<ulong>();
        var movers = new List<(nint Address, ulong Id)>();
        foreach (var obj in Plugin.Objects)
        {
            var address = obj.Address;
            if (address == 0)
                continue;
            var go = (GameObjectStruct*)address;
            var kind = go->ObjectKind;
            var isPc = kind == ObjectKind.Pc;
            var isNpc = kind is ObjectKind.BattleNpc or ObjectKind.EventNpc;
            var isMinion = kind == ObjectKind.Companion;
            if (!isPc && !isNpc && !isMinion)
                continue;

            var index = go->ObjectIndex;
            var isActor = index >= 200; // GPose actors and plugin copies
            if (gpose != isActor)
                continue;

            var id = obj.GameObjectId;
            var pos = obj.Position;
            this.UpdateMotion(id, pos, dt, now);

            // (who has you targeted - the same thing the game shows plugins like Peeping Tom)
            var targetsMe = isPc && !gpose && address != local.Address && c.LookBackAtTargeters
                && obj is Dalamud.Game.ClientState.Objects.Types.ICharacter ch && ch.TargetObjectId == local.GameObjectId;
            if (targetsMe)
            {
                // (only the first few seconds after they target you: someone who keeps you targeted for ages isn't
                // looked back at forever - again only once they untarget you and target you again)
                stillTargeting.Add(id);
                if (!this.targetedSince.TryGetValue(id, out var since))
                    this.targetedSince[id] = since = now;
                targetsMe = now - since <= (long)(c.LookBackSeconds * 1000f);
            }
            if (isPc || (isNpc && c.TrackNpcs) || (isMinion && c.TrackMinions))
                this.people.Add(new Person(id, obj.EntityId, address, pos, this.motion[id].Speed, isPc, isMinion, targetsMe));
            if (isMinion)
                continue; // (looked at, never moved)

            if (movers.Count >= MaxCharacters)
                continue;
            var isMe = gpose ? isPc : address == local.Address;
            if (isMe ? c.Me : (isPc ? c.OtherPlayers : c.Npcs) && Vector3.Distance(pos, localPos) <= c.OthersRange)
                movers.Add((address, id));
        }

        // (stopped targeting you: the next time they do counts as new)
        foreach (var gone in new List<ulong>(this.targetedSince.Keys))
            if (!stillTargeting.Contains(gone))
                this.targetedSince.Remove(gone);

        var sawMe = false;
        foreach (var (address, id) in movers)
        {
            this.Process(address, id, dt, now);
            if (!gpose && address == local.Address)
            {
                sawMe = true;
                var head = this.heads.TryGetValue(id, out var h) ? h.Angles : Vector2.Zero;
                uint entity = 0;
                if (this.gazes.TryGetValue(id, out var g) && g.Watching != 0)
                    foreach (var p in this.people)
                        if (p.Id == g.Watching)
                        {
                            entity = p.Entity;
                            break;
                        }

                this.MyGaze = (entity, head, DateTime.UtcNow);
            }
        }

        if (!sawMe)
            this.MyGaze = null;

        this.Forget(now);
    }

    private void UpdateMotion(ulong id, Vector3 pos, float dt, long now)
    {
        if (!this.motion.TryGetValue(id, out var m))
        {
            this.motion[id] = new Motion { Position = pos, Speed = 0f, LastSeen = now };
            return;
        }

        var flat = new Vector2(pos.X - m.Position.X, pos.Z - m.Position.Z).Length();
        var instant = flat / dt;
        if (instant > 40f)
            instant = 0f; // teleported
        m.Speed += (instant - m.Speed) * (1f - MathF.Exp(-dt * 6f));
        m.Position = pos;
        m.LastSeen = now;
        this.motion[id] = m;
    }

    private void Forget(long now)
    {
        if (this.gazes.Count + this.motion.Count < 64 && now % 64 != 0)
            return;
        foreach (var id in new List<ulong>(this.gazes.Keys))
            if (now - this.gazes[id].LastSeen > 10_000)
            {
                this.gazes.Remove(id);
                this.heads.Remove(id);
                this.lives.Remove(id);
            }

        foreach (var id in new List<ulong>(this.motion.Keys))
            if (now - this.motion[id].LastSeen > 10_000)
                this.motion.Remove(id);
        if (this.written.Count > 4096)
            this.written.Clear();
        if (this.maps.Count > 256)
            this.maps.Clear();
        if (this.binds.Count > 256)
            this.binds.Clear();
        if (this.restTurns.Count > 1024)
            this.restTurns.Clear();
    }

    // ------------------------------------------------------------------ one character

    private void Process(nint address, ulong id, float dt, long now)
    {
        var isMe = Plugin.Objects.LocalPlayer?.Address == address;
        void Say(string what) { if (isMe) this.MeStatus = what; }
        var c = this.Config;
        var go = (GameObjectStruct*)address;
        if (*(int*)&go->RenderFlags != 0)
        {
            Say($"Skipped: character hidden or being drawn (flags {*(int*)&go->RenderFlags}).");
            return; // hidden, or still being put together
        }
        var skeleton = GetSkeleton(address);
        if (skeleton == null)
        {
            Say("Skipped: no human skeleton.");
            return;
        }

        var body = skeleton->PartialSkeletons[0].GetHavokPose(0);
        if (body == null || body->Skeleton == null || body->ModelInSync == 0)
        {
            Say(body == null ? "Skipped: no body pose." : "Skipped: body pose not in sync.");
            return;
        }

        var bodyMap = this.Map(body);
        if (bodyMap.Head < 0)
        {
            Say("Skipped: no head bone.");
            return;
        }

        var root = skeleton->Transform;
        Vector3 rootAt = root.Position;
        Quaternion rootTurn = root.Rotation;
        Vector3 rootScale = root.Scale;
        if (!float.IsFinite(rootAt.X) || !float.IsFinite(rootTurn.W) || rootScale.Y < 0.01f)
            return;
        var toModel = Quaternion.Inverse(rootTurn);
        Vector3 ToModel(Vector3 world) => Vector3.Transform(world - rootAt, toModel) / rootScale;

        if (!this.gazes.TryGetValue(id, out var gaze))
            this.gazes[id] = gaze = new Gaze(unchecked((int)id ^ (int)(id >> 32)));
        if (!this.heads.TryGetValue(id, out var head))
            this.heads[id] = head = new HeadState();
        gaze.LastSeen = now;
        gaze.Logs = isMe;

        var headBase = this.ReadBase(body, bodyMap.Head);
        if (headBase == null)
            return;
        var myHead = ToVector(headBase.Value.Translation);

        // Who is watched, and where their head is (model space of this character).
        Vector3? watched = null;
        (ulong Id, Vector2 Angles)? offer = null;
        Vector2? targetLook = null;
        var target = isMe && c.LookAtTarget ? Plugin.Objects.LocalPlayer?.TargetObject : null;
        if (target != null && target.Address != 0 && target.Address != address)
        {
            // Your target: only them. Mostly their face; now and then a short glance at another part of them
            // (a shoulder, a hand, what they wear) and back.
            var small = target.ObjectKind == Dalamud.Game.ClientState.Objects.Enums.ObjectKind.Companion;
            var them = new Person(target.GameObjectId, target.EntityId, target.Address, target.Position, 0f, true, small);
            gaze.Lock(target.GameObjectId);
            // The game aims your head and eyes at your target itself (vanilla) - left to it. On top, only small looks
            // around them: mostly the face, now and then ears or hair, shoulders, arms, hands, sometimes lower.
            var theirHead = HeadWorld(them);
            var height = Math.Clamp(theirHead.Y - target.Position.Y, 0.3f, 4f);
            var distance = MathF.Max(Flat(target.Position - rootAt), 0.8f);
            head.DownWait -= dt;
            if (head.DownWait <= 0f)
            {
                var r = Random.Shared;
                float Rand(float a, float b) => a + (float)r.NextDouble() * (b - a);
                var sideSign = r.NextDouble() < 0.5 ? -1f : 1f;
                var pick = r.NextDouble();
                if (head.Glancing || pick < 0.35)
                {
                    // back to the face (a little wander there)
                    head.Glancing = false;
                    head.SideGoal = Rand(-0.04f, 0.04f);
                    head.DownGoal = Rand(-0.03f, 0.05f);
                    head.DownWait = Rand(1.5f, 4f);
                }
                else
                {
                    head.Glancing = true;
                    (head.SideGoal, head.DownGoal) = pick switch
                    {
                        < 0.50 => (sideSign * Rand(0.08f, 0.14f), Rand(-0.1f, -0.04f)),  // an ear, the hair
                        < 0.65 => (sideSign * Rand(0.15f, 0.25f), Rand(0.18f, 0.28f)),   // a shoulder
                        < 0.80 => (sideSign * Rand(0.2f, 0.32f), Rand(0.35f, 0.55f)),    // an arm, a hand
                        _ => (Rand(-0.06f, 0.06f), Rand(0.25f, 0.4f)),                   // what they wear
                    };
                    head.DownWait = Rand(0.5f, 1.3f);
                }
            }

            var ease = 1f - MathF.Exp(-dt * 5f);
            head.Down += (head.DownGoal - head.Down) * ease;
            head.Side += (head.SideGoal - head.Side) * ease;
            // (as angles from where the game points the eyes: their height across the distance)
            // (kept small whatever the distance - close up, a hand was 15-35 degrees away: an eye roll, not a glance)
            targetLook = new Vector2(
                Math.Clamp(MathF.Atan2(head.Side * height, distance) / Deg, -7f, 7f),
                Math.Clamp(-MathF.Atan2(head.Down * height, distance) / Deg, -10f, 4f));
        }
        else if (gaze.Locked)
        {
            gaze.Unlock(c);
            head.Down = head.DownGoal = head.Side = head.SideGoal = 0f;
            head.DownWait = 0f;
            head.Glancing = false;
        }
        else if (gaze.Watching != 0)
        {
            foreach (var p in this.people)
            {
                if (p.Id != gaze.Watching)
                    continue;
                if (BodyAngles(ToModel(HeadWorld(p)) - myHead, out var yaw, out _) && MathF.Abs(yaw) <= c.TrackField + 25f
                    && Flat(p.Position - rootAt) <= c.TrackRange * 1.3f)
                    watched = ToModel(HeadWorld(p));
                break;
            }
        }
        else if (c.Track)
        {
            head.ScanIn -= dt;
            if (head.ScanIn <= 0f)
            {
                head.ScanIn = 0.25f;
                var best = float.MaxValue;
                int seen = 0, cool = 0, slowOnes = 0, far = 0, behind = 0;
                foreach (var p in this.people)
                {
                    if (p.Address == address)
                        continue;
                    seen++;
                    // (someone looked at recently stays out of view for at least 45 s - unless they're moving now)
                    if (gaze.IsOnCooldown(p.Id) && !(p.Speed >= c.TrackMinSpeed && p.Speed > 0.8f)) { cool++; continue; }
                    if (p.Speed < c.TrackMinSpeed && !p.TargetsMe) { slowOnes++; continue; }
                    var distance = Flat(p.Position - rootAt);
                    if (distance > (p.TargetsMe ? MathF.Max(c.TrackRange * 2f, 15f) : c.TrackRange) || distance < 0.3f) { far++; continue; }
                    var at = ToModel(HeadWorld(p));
                    if (!BodyAngles(at - myHead, out var yaw, out var pitch) || MathF.Abs(yaw) > MathF.Min(c.TrackField, c.MaxSide * 1.3f + (c.HeadFollow ? c.HeadMaxSide : 0f))) { behind++; continue; }
                    // (moving people first, always - someone standing only when nobody near is moving; then the nearest)
                    var moving = p.Speed > 0.8f;
                    var score = distance - (c.PreferMoving ? (moving ? 1000f : 0f) + MathF.Min(p.Speed, 8f) * 1.5f : 0f)
                        - (p.TargetsMe ? 5000f : 0f);   // (someone who has you targeted: looked back at before anyone else)
                    if (score < best)
                    {
                        best = score;
                        offer = (p.Id, new Vector2(yaw, pitch));
                        gaze.OfferSpeed = p.Speed;
                        gaze.OfferTargetsMe = p.TargetsMe;
                    }
                }

                if (isMe && now >= this.nextScanLog)
                {
                    var line = $"tracking scan: {seen} people, {cool} ignored for now, {slowOnes} too slow, {far} out of the bubble, {behind} not in front; {(offer == null ? "nobody to watch" : "someone to watch")}";
                    if (line != this.lastScanLog)
                    {
                        this.lastScanLog = line;
                        this.nextScanLog = now + 3000;
                        FileLog.Write(line);
                    }
                }
            }
        }

        // Head and neck: the eyes turn alone up to a point; only the turn past it is shared with the head (eased).
        static float Past(float angle, float alone) => MathF.Sign(angle) * MathF.Max(MathF.Abs(angle) - alone, 0f);
        var wantHead = Vector2.Zero;
        var lookAt = Vector2.Zero;
        var lookSet = false;
        if (watched is { } w && BodyAngles(w - myHead, out var hy, out var hp))
        {
            lookAt = new Vector2(hy, hp);
            lookSet = true;
        }
        else if (c.HeadWithGlances)
        {
            // (idle: where the eyes are headed, from the body's forward - the eyes take the head's share back off)
            lookAt = gaze.Target;
            lookSet = true;
        }

        if (gaze.Locked)
            lookSet = false;   // (your target: the game turns your head toward them itself, like vanilla)
        if (c.HeadFollow && lookSet)
        {
            // (first person: the head turns up to 60 degrees each side, and the eyes stay near the middle sooner - the head
            // takes the turn, so whoever you're watching stays in view)
            var fp = plugin.CameraLook.FirstPerson;
            var headSide = fp ? 60f : c.HeadMaxSide;
            var eyesAlone = fp ? 12f : c.EyesAloneSide;
            var headShare = fp ? 1f : c.HeadShare;
            wantHead = new Vector2(
                Math.Clamp(Past(lookAt.X, eyesAlone) * headShare, -headSide, headSide),
                Math.Clamp(Past(lookAt.Y, c.EyesAloneUpDown) * headShare, -c.HeadMaxUpDown, c.HeadMaxUpDown));
        }
        // (the goal itself eased first - a new person or glance doesn't jump it - then a damped spring: the head
        // speeds up and slows down gently, never a sudden start or stop)
        head.Want += (wantHead - head.Want) * (1f - MathF.Exp(-dt * 3f * c.HeadSpeed));
        var omega = 3.2f * c.HeadSpeed;
        var steps = (int)MathF.Ceiling(dt / 0.008f);
        var h = dt / Math.Max(steps, 1);
        for (var i = 0; i < steps; i++)
        {
            var accel = (head.Want - head.Angles) * (omega * omega) - head.Velocity * (2f * omega);
            head.Velocity += accel * h;
            head.Angles += head.Velocity * h;
        }

        if (!float.IsFinite(head.Angles.X) || !float.IsFinite(head.Angles.Y))
        {
            head.Angles = head.Velocity = head.Want = Vector2.Zero;
        }

        Quaternion qNeck = Quaternion.Identity, qHead = Quaternion.Identity;
        Vector3 neckPivot = default, headPivot = default;
        var turning = head.Angles.LengthSquared() > 0.0004f && bodyMap.Neck >= 0;
        if (turning)
            turning = this.TurnBodyHead(body, bodyMap, head.Angles, out qNeck, out qHead, out neckPivot, out headPivot);

        // The face skeleton(s): turned with the head, then the eyes.
        var eyesDone = false;
        // (Customize+ edits this character's eyes: its eye look stays as made - the eyes aren't aimed by us)
        var customEyes = c.RespectCustomizePlus && this.plugin.CustomizePlus.For(((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)address)->ObjectIndex).Eyes;
        if (customEyes && isMe)
            this.MeAngles = Vector2.Zero;
        for (var p = 1; p < skeleton->PartialSkeletonCount; p++)
        {
            var partial = skeleton->PartialSkeletons[p].GetHavokPose(0);
            if (partial == null || partial->Skeleton == null || partial->ModelInSync == 0)
                continue;
            var map = this.Map(partial);
            if (!map.IsFace || map.Head < 0)
            {
                // (glasses, ears and the like: anything above the neck goes with the head, the same turn)
                if (turning && !this.Config.WatchEyeBones)
                {
                    var loose = new Dictionary<int, (hkQsTransformf Base, hkQsTransformf Now)>();
                    this.TurnAboveNeck(partial, Array.Empty<int>(), loose, neckPivot, qNeck, headPivot, qHead);
                    foreach (var (index, r) in loose)
                        this.Write(partial, index, r.Base, r.Now);
                }

                continue;
            }

            if (this.Config.WatchEyeBones)
            {
                // (watching what the game does: the face left alone)
                if (isMe)
                {
                    this.watchFace = ((nint)partial, map.Head);
                    Say("Watching the eye bones (the face left alone).");
                }

                eyesDone = true;
                continue;
            }

            var results = new Dictionary<int, (hkQsTransformf Base, hkQsTransformf Now)>();
            // (the living face first - on what the game posed - then everything turned with the head)
            var faceMoved = !eyesDone ? this.MoveFaceSafely(skeleton, p, partial, map, address, id, gaze, dt, isMe) : null;
            if (turning)
            {
                foreach (var index in map.HeadTree)
                {
                    var b = this.ReadBase(partial, index);
                    if (b == null)
                        continue;
                    var start = faceMoved != null && faceMoved.TryGetValue(index, out var fm) ? fm.Now : b.Value;
                    var moved = Rotated(Rotated(start, neckPivot, qNeck), headPivot, qHead);
                    results[index] = (b.Value, moved);
                }
            }

            if (faceMoved != null)
                foreach (var (index, fm) in faceMoved)
                    results.TryAdd(index, fm);
            // (what sits above the neck but isn't in the head's own tree - ears, a headpiece - turns with the head too)
            if (turning)
                this.TurnAboveNeck(partial, map.HeadTree, results, neckPivot, qNeck, headPivot, qHead);

            if (!eyesDone && !customEyes && map.EyeL >= 0 && map.EyeR >= 0)
            {
                eyesDone = true;
                var shown = this.AimEyes(partial, map, gaze, dt, watched, offer, results, targetLook,
                    gaze.Watching == 0 && c.HeadFollow && c.HeadWithGlances ? head.Angles : Vector2.Zero);
                if (isMe)
                {
                    this.checkEye = ((nint)partial, map.EyeL);
                    if (this.keptFrames >= 60)
                    {
                        this.KeptShare = this.keptHits / (float)this.keptFrames;
                        this.keptFrames = this.keptHits = 0;
                        if (now >= this.nextKeptLog)
                        {
                            this.nextKeptLog = now + 5000;
                            var bone = BoneAt(partial, map.EyeL);
                            FileLog.Write($"left eye: still ours next frame {this.KeptShare:P0}; written turn {(bone == null ? "-" : $"{bone->Rotation.X:0.000} {bone->Rotation.Y:0.000} {bone->Rotation.Z:0.000} {bone->Rotation.W:0.000}")}; gaze {shown.X:0.0} {shown.Y:0.0}");
                        }
                    }

                    this.MeAngles = shown;
                    Say($"Eyes moved (skeleton {p} of {skeleton->PartialSkeletonCount}).{(gaze.Watching != 0 ? " Watching someone." : string.Empty)}{(turning ? " Head turned." : string.Empty)}");
                }
            }

            foreach (var (index, r) in results)
                this.Write(partial, index, r.Base, r.Now);

            // (test) the face's other pose copies: the eyes written into them too - the drawn one may not be copy 0
            if (this.Config.EyesAllPoses && map.EyeL >= 0 && map.EyeR >= 0)
            {
                var slots = skeleton->PartialSkeletons[p].HavokPoses.Length;
                for (var slot = 1; slot < slots; slot++)
                {
                    var other = skeleton->PartialSkeletons[p].GetHavokPose(slot);
                    if (other == null || other == partial || other->Skeleton != partial->Skeleton)
                        continue;
                    foreach (var eye in new[] { map.EyeL, map.EyeR })
                        if (results.TryGetValue(eye, out var r) && BoneAt(other, eye) is var b && b != null)
                            *b = r.Now;
                }
            }

            if (isMe && this.loggedFaces.Add((nint)partial->Skeleton))
                this.LogFace(skeleton, p, partial);

            foreach (var e in this.pendingEyes)
                this.eyeWrites.Add((e.Pose, e.Index, e.Turn, e.Wrote, isMe && e.Index == map.EyeL));
            this.pendingEyes.Clear();
        }

        if (!eyesDone)
            Say($"No eye bones found in {skeleton->PartialSkeletonCount - 1} other skeleton(s).");
    }

    /// <summary>Neck and head (body skeleton) turned by <paramref name="angles"/> (side, up degrees, from the body's forward).</summary>
    private bool TurnBodyHead(hkaPose* body, BoneMap map, Vector2 angles, out Quaternion qNeck, out Quaternion qHead, out Vector3 neckPivot, out Vector3 headPivot)
    {
        qNeck = qHead = Quaternion.Identity;
        neckPivot = headPivot = default;
        var bases = new Dictionary<int, hkQsTransformf>(map.NeckTree.Length);
        foreach (var index in map.NeckTree)
        {
            var b = this.ReadBase(body, index);
            if (b == null)
                return false;
            bases[index] = b.Value;
        }

        var qYaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, angles.X * Deg);
        var forward = Vector3.Transform(Vector3.UnitZ, qYaw);
        var side = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        var full = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(side, angles.Y * Deg) * qYaw);
        qNeck = Quaternion.Slerp(Quaternion.Identity, full, 0.4f);
        qHead = Quaternion.Normalize(full * Quaternion.Inverse(qNeck));

        neckPivot = ToVector(bases[map.Neck].Translation);
        var moved = new Dictionary<int, hkQsTransformf>(bases.Count);
        foreach (var index in map.NeckTree)
            moved[index] = Rotated(bases[index], neckPivot, qNeck);
        headPivot = ToVector(moved[map.Head].Translation);
        foreach (var index in map.HeadTree)
            moved[index] = Rotated(moved[index], headPivot, qHead);
        foreach (var index in map.NeckTree)
            this.Write(body, index, bases[index], moved[index]);

        // (the head's parts on the body itself - hair, ears, chin - that aren't under the head bone in the walk: by position)
        var done = new int[map.NeckTree.Length + map.HeadTree.Length];
        map.NeckTree.CopyTo(done, 0);
        map.HeadTree.CopyTo(done, map.NeckTree.Length);
        var extra = new Dictionary<int, (hkQsTransformf Base, hkQsTransformf Now)>();
        this.TurnAboveNeck(body, done, extra, neckPivot, qNeck, headPivot, qHead, headPartsOnly: true);
        foreach (var (index, r) in extra)
            this.Write(body, index, r.Base, r.Now);
        return true;
    }

    /// <summary>The head's own parts by name: hair, ears, the chin.</summary>
    private static bool HeadPart(string name) =>
        name.Contains("kami", StringComparison.Ordinal) || name.Contains("mimi", StringComparison.Ordinal)
        || name.Contains("ear", StringComparison.Ordinal) || name.Contains("ago", StringComparison.Ordinal)
        || name.Contains("kao", StringComparison.Ordinal) || name.Contains("megane", StringComparison.Ordinal);

    // (skeletons whose above-the-neck bones were already logged once - for the accessory and ear bone names)
    private readonly HashSet<nint> aboveLogged = new();

    /// <summary>
    /// Anything above the neck turns with the head: the same turn the head gets, from the same pivots. Bones in skip (the
    /// head's own tree) are done already. Results: each bone's turn now, and what it was before.
    /// </summary>
    private void TurnAboveNeck(hkaPose* pose, int[] skip, Dictionary<int, (hkQsTransformf Base, hkQsTransformf Now)> results,
        Vector3 neckPivot, Quaternion qNeck, Vector3 headPivot, Quaternion qHead, bool headPartsOnly = false)
    {
        var count = pose->Skeleton->Bones.Length;
        var neckY = neckPivot.Y;
        var logIt = !this.aboveLogged.Contains((nint)pose->Skeleton);
        var names = logIt ? new List<string>() : null;
        for (var i = 0; i < count; i++)
        {
            if (Array.IndexOf(skip, i) >= 0)
                continue;
            if (headPartsOnly && !HeadPart(pose->Skeleton->Bones[i].Name.String ?? string.Empty))
                continue;
            hkQsTransformf start, before;
            if (results.TryGetValue(i, out var r))
            {
                start = r.Now;
                before = r.Base;
            }
            else
            {
                var b = this.ReadBase(pose, i);
                if (b == null)
                    continue;
                start = before = b.Value;
            }

            if (start.Translation.Y <= neckY)
                continue;
            names?.Add(pose->Skeleton->Bones[i].Name.String ?? string.Empty);
            results[i] = (before, Rotated(Rotated(start, neckPivot, qNeck), headPivot, qHead));
        }

        if (logIt)
        {
            this.aboveLogged.Add((nint)pose->Skeleton);
            FileLog.Write($"above the neck (turns with the head): {(names!.Count == 0 ? "none" : string.Join(" ", names))}");
        }
    }

    private Vector2 AimEyes(hkaPose* face, BoneMap map, Gaze gaze, float dt, Vector3? watched, (ulong Id, Vector2 Angles)? offer,
        Dictionary<int, (hkQsTransformf Base, hkQsTransformf Now)> results, Vector2? onTop, Vector2 headTook)
    {
        (hkQsTransformf Base, hkQsTransformf Now)? Current(int index)
        {
            if (results.TryGetValue(index, out var r))
                return r;
            var b = this.ReadBase(face, index);
            return b == null ? null : (b.Value, b.Value);
        }

        var left = Current(map.EyeL);
        var right = Current(map.EyeR);
        if (left == null || right == null)
            return Vector2.Zero;

        // Where the eyes look now (as the animation - the game's own look-at too - left them).
        var turnNow = ToQuaternion(left.Value.Now.Rotation);
        var carry = Quaternion.Normalize(turnNow * Quaternion.Inverse(this.RestTurn(face, map.EyeL)));
        var eyeForward = SafeNormal(Vector3.Transform(Vector3.UnitZ, carry), Vector3.UnitZ);

        // Angles are measured from the head's straight ahead, not from where the eyes already are: the eyes are set
        // to that (never added on top of the game's own turn), so "eyes furthest" is a real limit.
        var frame = carry;
        if (map.Head >= 0 && Current(map.Head) is { } headNow)
            frame = Quaternion.Normalize(ToQuaternion(headNow.Now.Rotation) * Quaternion.Inverse(this.RestTurn(face, map.Head)));
        var f = SafeNormal(Vector3.Transform(Vector3.UnitZ, frame), Vector3.UnitZ);
        var up0 = Vector3.Transform(Vector3.UnitY, frame);
        var u = SafeNormal(up0 - f * Vector3.Dot(up0, f), Vector3.UnitY);
        var l = SafeNormal(Vector3.Cross(u, f), Vector3.UnitX);
        var mid = (ToVector(left.Value.Now.Translation) + ToVector(right.Value.Now.Translation)) / 2f;

        Vector2? watchedAngles = null;
        if (watched is { } target)
        {
            var d = target - mid;
            var ahead = Vector3.Dot(d, f);
            var across = Vector3.Dot(d, l);
            watchedAngles = new Vector2(MathF.Atan2(across, ahead) / Deg, MathF.Atan2(Vector3.Dot(d, u), MathF.Sqrt(ahead * ahead + across * across)) / Deg);
        }

        var angles = gaze.Update(dt, this.Config, watchedAngles, offer) - headTook;
        if (onTop is { } small)
        {
            // Your target: the eyes stay where the game aimed them, only these small looks added on top.
            angles = small;
            var fe = eyeForward;
            var ue0 = Vector3.Transform(Vector3.UnitY, carry);
            var ue = SafeNormal(ue0 - fe * Vector3.Dot(ue0, fe), Vector3.UnitY);
            var le = SafeNormal(Vector3.Cross(ue, fe), Vector3.UnitX);
            f = fe;
            u = ue;
            l = le;
        }
        if (this.TestSwing)
            angles = new Vector2(MathF.Sin(this.swingTime * 1.5f) * 25f, MathF.Sin(this.swingTime * 0.7f) * 8f);
        var yaw = angles.X * Deg;
        var pitch = angles.Y * Deg;
        var dir = Vector3.Normalize(f * MathF.Cos(pitch) * MathF.Cos(yaw) + l * MathF.Cos(pitch) * MathF.Sin(yaw) + u * MathF.Sin(pitch));
        var q = FromTo(eyeForward, dir);

        // Each eye turned about its own centre, the bones under it with it (the game's look-at does the same).
        foreach (var (index, eye, tree) in new[] { (map.EyeL, left.Value, map.EyeLTree), (map.EyeR, right.Value, map.EyeRTree) })
        {
            var pivot = ToVector(eye.Now.Translation);
            foreach (var bone in tree.Length > 0 ? tree : new[] { index })
            {
                var cur = Current(bone);
                if (cur == null)
                    continue;
                var moved = Rotated(cur.Value.Now, pivot, q);
                results[bone] = (cur.Value.Base, moved);
                if (bone == index)
                    this.pendingEyes.Add(((nint)face, index, q, moved));
            }
        }

        return angles;
    }

    // ------------------------------------------------------------------ bones

    private static Skeleton* GetSkeleton(nint address)
    {
        var draw = ((GameCharacter*)address)->GameObject.DrawObject;
        if (draw == null || draw->Object.GetObjectType() != ObjectType.CharacterBase)
            return null;
        var characterBase = (CharacterBase*)draw;
        if (characterBase->GetModelType() != CharacterBase.ModelType.Human)
            return null;
        var skeleton = characterBase->Skeleton;
        if (skeleton == null || skeleton->PartialSkeletons == null || skeleton->PartialSkeletonCount < 1)
            return null;
        return skeleton;
    }

    /// <summary>A bone to change, or null if the index isn't one of the pose's bones (never write past the pose).</summary>
    private static hkQsTransformf* BoneAt(hkaPose* pose, int index)
    {
        if (pose == null || index < 0 || pose->Skeleton == null)
            return null;
        if (index >= pose->ModelPose.Length || index >= pose->LocalPose.Length || index >= pose->Skeleton->Bones.Length)
            return null;
        return pose->AccessBoneModelSpace(index, hkaPose.PropagateOrNot.DontPropagate);
    }

    /// <summary>
    /// The bone as the animation posed it this frame. If the game didn't pose it again since our last change
    /// (it still holds exactly what we wrote), the pose from before our change - so turns never pile up.
    /// </summary>
    private hkQsTransformf? ReadBase(hkaPose* pose, int index)
    {
        var bone = BoneAt(pose, index);
        if (bone == null)
            return null;
        var current = *bone;
        if (this.written.TryGetValue(((nint)pose, index), out var w))
        {
            var kept = Same(current, w.Result);
            if (this.checkEye == ((nint)pose, index))
            {
                this.keptFrames++;
                if (kept) this.keptHits++;
            }

            if (kept)
                return w.Base;
        }

        return current;
    }

    private void Write(hkaPose* pose, int index, hkQsTransformf baseTransform, hkQsTransformf result)
    {
        var bone = BoneAt(pose, index);
        if (bone == null)
            return;
        *bone = result;
        this.written[((nint)pose, index)] = new Written(baseTransform, result);
    }

    private BoneMap Map(hkaPose* pose)
    {
        var key = (nint)pose->Skeleton;
        var count = pose->Skeleton->Bones.Length;
        if (this.maps.TryGetValue(key, out var known) && known.Count == count)
            return known;

        var bones = pose->Skeleton->Bones;
        var parents = pose->Skeleton->ParentIndices;
        var map = new BoneMap { Count = count };
        for (var i = 0; i < count; i++)
        {
            var name = bones[i].Name.String ?? string.Empty;
            switch (name)
            {
                case "j_kubi": map.Neck = i; break;
                case "j_kao": map.Head = i; break;
                case "j_f_eye_l": map.EyeL = i; break;
                case "j_f_eye_r": map.EyeR = i; break;
                default:
                    if (name.StartsWith("j_f_", StringComparison.Ordinal) || name is "j_face" or "n_faceroot")
                        map.IsFace = true;
                    break;
            }
        }

        int[] Subtree(int top)
        {
            if (top < 0)
                return Array.Empty<int>();
            var inside = new bool[count];
            var list = new List<int> { top };
            inside[top] = true;
            for (var i = top + 1; i < count; i++)
            {
                int parent = parents[i];
                if (parent >= 0 && parent < count && inside[parent])
                {
                    inside[i] = true;
                    list.Add(i);
                }
            }

            return list.ToArray();
        }

        map.NeckTree = Subtree(map.Neck);
        map.HeadTree = Subtree(map.Head);
        map.EyeLTree = Subtree(map.EyeL);
        map.EyeRTree = Subtree(map.EyeR);
        this.maps[key] = map;
        return map;
    }

    /// <summary>A bone's rest turn in model space, from the skeleton's reference pose.</summary>
    private Quaternion RestTurn(hkaPose* pose, int index)
    {
        var key = ((nint)pose->Skeleton, index);
        if (this.restTurns.TryGetValue(key, out var turn))
            return turn;
        var parents = pose->Skeleton->ParentIndices;
        var reference = pose->Skeleton->ReferencePose;
        var chain = new List<int>();
        for (var i = index; i >= 0 && i < reference.Length && chain.Count < 512; i = parents[i])
            chain.Add(i);
        turn = Quaternion.Identity;
        for (var k = chain.Count - 1; k >= 0; k--)
            turn = Quaternion.Normalize(turn * ToQuaternion(reference[chain[k]].Rotation));
        this.restTurns[key] = turn;
        return turn;
    }

    /// <summary>World position of someone's head (their head bone), or a guess above their feet.</summary>
    private static Vector3 HeadWorld(Person p)
    {
        var skeleton = GetSkeleton(p.Address);
        if (skeleton != null)
        {
            var pose = skeleton->PartialSkeletons[0].GetHavokPose(0);
            if (pose != null && pose->Skeleton != null)
            {
                var bones = pose->Skeleton->Bones;
                for (var i = 0; i < bones.Length && i < pose->ModelPose.Length; i++)
                {
                    if (bones[i].Name.String != "j_kao")
                        continue;
                    var t = pose->ModelPose[i];
                    var root = skeleton->Transform;
                    Vector3 at = root.Position;
                    Quaternion turn = root.Rotation;
                    Vector3 scale = root.Scale;
                    var world = at + Vector3.Transform(ToVector(t.Translation) * scale, turn);
                    if (float.IsFinite(world.X))
                        return world;
                    break;
                }
            }
        }

        return p.Position + new Vector3(0, p.Small ? 0.4f : 1.5f, 0);
    }

    // ------------------------------------------------------------------ maths

    /// <summary>Side and up angles (degrees) of a direction in model space, from the body's forward (+Z).</summary>
    private static bool BodyAngles(Vector3 d, out float yaw, out float pitch)
    {
        var flat = MathF.Sqrt(d.X * d.X + d.Z * d.Z);
        yaw = pitch = 0f;
        if (flat < 0.05f || !float.IsFinite(flat))
            return false;
        yaw = MathF.Atan2(d.X, d.Z) / Deg;
        pitch = MathF.Atan2(d.Y, flat) / Deg;
        return true;
    }

    private static float Flat(Vector3 v) => MathF.Sqrt(v.X * v.X + v.Z * v.Z);

    private static hkQsTransformf Rotated(hkQsTransformf t, Vector3 pivot, Quaternion q)
    {
        var at = pivot + Vector3.Transform(ToVector(t.Translation) - pivot, q);
        var turn = Quaternion.Normalize(q * ToQuaternion(t.Rotation));
        t.Translation.X = at.X;
        t.Translation.Y = at.Y;
        t.Translation.Z = at.Z;
        t.Rotation.X = turn.X;
        t.Rotation.Y = turn.Y;
        t.Rotation.Z = turn.Z;
        t.Rotation.W = turn.W;
        return t;
    }

    private static bool Same(in hkQsTransformf a, in hkQsTransformf b) =>
        a.Translation.X == b.Translation.X && a.Translation.Y == b.Translation.Y && a.Translation.Z == b.Translation.Z
        && a.Rotation.X == b.Rotation.X && a.Rotation.Y == b.Rotation.Y && a.Rotation.Z == b.Rotation.Z && a.Rotation.W == b.Rotation.W;

    private static Vector3 ToVector(in FFXIVClientStructs.Havok.Common.Base.Math.Vector.hkVector4f v) => new(v.X, v.Y, v.Z);

    private static Quaternion ToQuaternion(in FFXIVClientStructs.Havok.Common.Base.Math.Quaternion.hkQuaternionf q) =>
        Quaternion.Normalize(new Quaternion(q.X, q.Y, q.Z, q.W));

    private static Vector3 SafeNormal(Vector3 v, Vector3 fallback) =>
        v.LengthSquared() > 1e-10f && float.IsFinite(v.X) ? Vector3.Normalize(v) : fallback;

    private static Quaternion FromTo(Vector3 from, Vector3 to)
    {
        from = Vector3.Normalize(from);
        to = Vector3.Normalize(to);
        var dot = Vector3.Dot(from, to);
        if (dot > 0.99999f || !float.IsFinite(dot))
            return Quaternion.Identity;
        var cross = Vector3.Cross(from, to);
        return Quaternion.Normalize(new Quaternion(cross, 1 + dot));
    }

    private readonly record struct Written(hkQsTransformf Base, hkQsTransformf Result);

    private readonly record struct Person(ulong Id, uint Entity, nint Address, Vector3 Position, float Speed, bool IsPlayer, bool Small = false, bool TargetsMe = false);

    private struct Motion
    {
        public Vector3 Position;
        public float Speed;
        public long LastSeen;
    }

    private sealed class HeadState
    {
        public Vector2 Angles;
        public Vector2 Velocity;
        public Vector2 Want;
        /// <summary>(Your target) how far down them the eyes are (0 face, 1 feet), where they're going, until when.</summary>
        public float Down, DownGoal, DownWait, Side, SideGoal;
        public bool Glancing;
        public float ScanIn;
    }

    private sealed class BoneMap
    {
        public int Count;
        public int Neck = -1;
        public int Head = -1;
        public int EyeL = -1;
        public int EyeR = -1;
        public bool IsFace;
        public int[] NeckTree = Array.Empty<int>();
        /// <summary>Each eye and the bones under it (the visible eyeball hangs on those: j_f_eyeprm_02, j_f_eyepuru).</summary>
        public int[] EyeLTree = Array.Empty<int>();
        public int[] EyeRTree = Array.Empty<int>();
        public int[] HeadTree = Array.Empty<int>();
    }
}
