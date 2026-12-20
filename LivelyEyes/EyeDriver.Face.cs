using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.Havok.Animation.Rig;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using Skeleton = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Skeleton;

namespace LivelyEyes;

/// <summary>
/// The living face (FaceLife), put on the face skeleton: the table's changes, bone by bone, on top of what the game
/// posed - each bone's change in its own frame, carried down to the bones under it, so lips on the jaw stay on it. The
/// eyes, the bones they hang from and the head are never touched (the eyes have their own aiming).
/// </summary>
public sealed unsafe partial class EyeDriver
{
    private readonly Dictionary<ulong, FaceLife> lives = new();
    private readonly Dictionary<nint, (nint Handle, int Count, FaceBind? Bind)> binds = new();

    /// <summary>A face skeleton matched to its table entry: each table bone's index here (-1: not in this skeleton, or one we never move).</summary>
    private sealed class FaceBind
    {
        public required FaceEntry Face;
        public required int[] Here;
        public required int[] TableOf;     // (each bone here: its table bone, -1)
        public Vector3[] Moves = Array.Empty<Vector3>();
        public Quaternion[] Turns = Array.Empty<Quaternion>();
        public bool[] Any = Array.Empty<bool>();
    }

    /// <summary>What your own face is doing, for the settings window.</summary>
    public string MeFace { get; private set; } = "-";

    private FaceBind? Bind(Skeleton* skeleton, int p, hkaPose* partial, BoneMap map)
    {
        var key = (nint)partial->Skeleton;
        var handle = skeleton->PartialSkeletons[p].SkeletonResourceHandle;
        var boneCount = partial->Skeleton->Bones.Length;
        // (a skeleton freed and another loaded at the same address: only kept while it's still the same one)
        if (this.binds.TryGetValue(key, out var known) && known.Handle == (nint)handle && known.Count == boneCount)
            return known.Bind;
        if (!FaceTable.Ready)
            return null;   // (not loaded yet: asked again next frame)
        var file = handle == null ? string.Empty : ((FFXIVClientStructs.FFXIV.Client.System.Resource.Handle.ResourceHandle*)handle)->FileName.ToString();
        var face = FaceTable.Find(file);
        FaceBind? bind = null;
        if (face != null)
        {
            var count = partial->Skeleton->Bones.Length;
            var parents = partial->Skeleton->ParentIndices;
            // (never moved: the eyes and the bones under them, every bone they hang from, the head)
            var never = new bool[count];
            foreach (var i in map.EyeLTree) if (i >= 0 && i < count) never[i] = true;
            foreach (var i in map.EyeRTree) if (i >= 0 && i < count) never[i] = true;
            foreach (var eye in new[] { map.EyeL, map.EyeR })
                for (int i = eye, steps = 0; i >= 0 && i < count && steps < count; i = parents[i], steps++)
                    never[i] = true;
            if (map.Head >= 0 && map.Head < count) never[map.Head] = true;
            var byName = new Dictionary<string, int>();
            for (var i = 0; i < count; i++)
                byName[partial->Skeleton->Bones[i].Name.String ?? string.Empty] = i;
            var here = new int[face.Bones.Length];
            var tableOf = new int[count];
            Array.Fill(tableOf, -1);
            var matched = 0;
            for (var t = 0; t < face.Bones.Length; t++)
            {
                here[t] = byName.TryGetValue(face.Bones[t], out var i) && !never[i] ? i : -1;
                if (here[t] >= 0) { tableOf[here[t]] = t; matched++; }
            }

            bind = new FaceBind
            {
                Face = face, Here = here, TableOf = tableOf,
                Moves = new Vector3[face.Bones.Length], Turns = new Quaternion[face.Bones.Length], Any = new bool[face.Bones.Length],
            };
            FileLog.Write($"face {file}: table {face.Key}, {matched} of {face.Bones.Length} bones matched");
        }
        else
        {
            FileLog.Write($"face {file}: not in the table - the face is left alone");
        }

        this.binds[key] = ((nint)handle, boneCount, bind);
        return bind;
    }

    private bool faceErrorLogged;

    /// <summary>MoveFace, a mistake in it costing only this face this frame (the eyes go on): logged once, the match made again.</summary>
    private Dictionary<int, (hkQsTransformf Base, hkQsTransformf Now)>? MoveFaceSafely(Skeleton* skeleton, int p, hkaPose* partial, BoneMap map,
        nint address, ulong id, Gaze gaze, float dt, bool isMe)
    {
        try
        {
            return this.MoveFace(skeleton, p, partial, map, address, id, gaze, dt, isMe);
        }
        catch (Exception e)
        {
            this.binds.Remove((nint)partial->Skeleton);
            if (!this.faceErrorLogged)
            {
                this.faceErrorLogged = true;
                FileLog.Write($"ERROR face (the face skipped, the eyes go on): {e}");
            }

            return null;
        }
    }

    /// <summary>The face's bones moved for this frame (model space: what the game posed, and ours) - null: nothing.</summary>
    private Dictionary<int, (hkQsTransformf Base, hkQsTransformf Now)>? MoveFace(Skeleton* skeleton, int p, hkaPose* partial, BoneMap map,
        nint address, ulong id, Gaze gaze, float dt, bool isMe)
    {
        var c = this.Config;
        if (!c.FaceOn || c.FaceAmount <= 0f)
        {
            if (isMe) this.MeFace = "off";
            return null;
        }

        var bind = this.Bind(skeleton, p, partial, map);
        if (bind == null)
        {
            if (isMe) this.MeFace = FaceTable.Problem ?? (FaceTable.Ready ? "this face isn't in the table" : "loading the face table...");
            return null;
        }

        var count = partial->Skeleton->Bones.Length;
        var parents = partial->Skeleton->ParentIndices;
        var face = bind.Face;
        if (bind.TableOf.Length != count || parents.Length < count)
            return null;   // (the skeleton changed under us: matched again next frame)
        int ParentOf(int i) => parents[i] is var q && q >= 0 && q < count ? q : -1;
        // what the game posed this frame (before anything of ours)
        var bases = new hkQsTransformf?[count];
        hkQsTransformf? BaseOf(int i) => i < 0 || i >= count ? null : bases[i] ??= this.ReadBase(partial, i);

        // how far the game's face is from neutral right now (lids left out: the blink)
        var score = 0f;
        for (var t = 0; t < face.Bones.Length; t++)
        {
            var i = bind.Here[t];
            if (i < 0 || face.Areas[t] == FaceArea.Lids || !face.Neutral.TryGetValue(t, out var n))
                continue;
            var parent = ParentOf(i);
            if (BaseOf(i) is not { } mine || (parent >= 0 && BaseOf(parent) is not { }))
                continue;
            var local = parent >= 0 ? LocalOf(bases[parent]!.Value, mine) : mine;
            var dq = Quaternion.Normalize(Quaternion.Inverse(n.Turn) * ToQuaternion(local.Rotation));
            score += (2f * MathF.Acos(Math.Clamp(MathF.Abs(dq.W), 0f, 1f)) / Deg) + (Vector3.Distance(ToVector(local.Translation), n.At) * 1000f);
        }

        if (!this.lives.TryGetValue(id, out var life))
            this.lives[id] = life = new FaceLife(unchecked((int)id * 31 + 7));
        life.Step(dt, c, face, gaze.Watching, gaze.Locked, score);
        // (the areas Customize+ edits on this character: left to it - never moved)
        var leftAlone = c.RespectCustomizePlus ? this.plugin.CustomizePlus.For(((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)address)->ObjectIndex).Areas : null;
        if (!life.Blend(c, face, bind.Moves, bind.Turns, bind.Any, leftAlone))
        {
            if (isMe) this.MeFace = life.GameBusy ? $"{face.Key}: the game is making a face - staying out of it" : $"{face.Key}: resting (last: {life.Last})";
            return null;
        }

        // down the skeleton (parents first): each changed bone's own frame changed, the bones under it carried along
        var now = new hkQsTransformf?[count];
        var moved = new Dictionary<int, (hkQsTransformf, hkQsTransformf)>();
        for (var i = 0; i < count; i++)
        {
            var parent = ParentOf(i);
            var t = bind.TableOf[i];
            var own = t >= 0 && bind.Any[t];
            var under = parent >= 0 && now[parent] != null;
            if (!own && !under)
                continue;
            if (BaseOf(i) is not { } mine)
                continue;
            hkQsTransformf? parentBase = parent >= 0 ? BaseOf(parent) : null;
            if (parent >= 0 && parentBase == null)
                continue;
            var local = parentBase is { } pb ? LocalOf(pb, mine) : mine;
            if (own)
            {
                var at = ToVector(local.Translation) + bind.Moves[t];
                var turn = Quaternion.Normalize(ToQuaternion(local.Rotation) * bind.Turns[t]);
                local.Translation.X = at.X; local.Translation.Y = at.Y; local.Translation.Z = at.Z;
                local.Rotation.X = turn.X; local.Rotation.Y = turn.Y; local.Rotation.Z = turn.Z; local.Rotation.W = turn.W;
            }

            var result = parent >= 0 ? Compose(now[parent] ?? parentBase!.Value, local) : local;
            if (!float.IsFinite(result.Translation.X + result.Rotation.W))
                continue;
            now[i] = result;
            moved[i] = (mine, result);
        }

        if (isMe)
            this.MeFace = $"{face.Key}: {life.Last}";
        return moved.Count > 0 ? moved : null;
    }

    /// <summary>A bone's transform in its parent's frame, from both in model space.</summary>
    private static hkQsTransformf LocalOf(in hkQsTransformf parent, in hkQsTransformf bone)
    {
        var inv = Quaternion.Inverse(ToQuaternion(parent.Rotation));
        var ps = ToVector(parent.Scale);
        var at = Vector3.Transform(ToVector(bone.Translation) - ToVector(parent.Translation), inv) / Safe(ps);
        var turn = Quaternion.Normalize(inv * ToQuaternion(bone.Rotation));
        var scale = ToVector(bone.Scale) / Safe(ps);
        var t = bone;
        t.Translation.X = at.X; t.Translation.Y = at.Y; t.Translation.Z = at.Z;
        t.Rotation.X = turn.X; t.Rotation.Y = turn.Y; t.Rotation.Z = turn.Z; t.Rotation.W = turn.W;
        t.Scale.X = scale.X; t.Scale.Y = scale.Y; t.Scale.Z = scale.Z;
        return t;
    }

    /// <summary>A bone in model space from its parent's (model space) and its own in the parent's frame.</summary>
    private static hkQsTransformf Compose(in hkQsTransformf parent, in hkQsTransformf local)
    {
        var pq = ToQuaternion(parent.Rotation);
        var ps = ToVector(parent.Scale);
        var at = ToVector(parent.Translation) + Vector3.Transform(ToVector(local.Translation) * ps, pq);
        var turn = Quaternion.Normalize(pq * ToQuaternion(local.Rotation));
        var scale = ToVector(local.Scale) * ps;
        var t = local;
        t.Translation.X = at.X; t.Translation.Y = at.Y; t.Translation.Z = at.Z;
        t.Rotation.X = turn.X; t.Rotation.Y = turn.Y; t.Rotation.Z = turn.Z; t.Rotation.W = turn.W;
        t.Scale.X = scale.X; t.Scale.Y = scale.Y; t.Scale.Z = scale.Z;
        return t;
    }

    private static Vector3 Safe(Vector3 s) => new(MathF.Abs(s.X) < 1e-5f ? 1f : s.X, MathF.Abs(s.Y) < 1e-5f ? 1f : s.Y, MathF.Abs(s.Z) < 1e-5f ? 1f : s.Z);
}
