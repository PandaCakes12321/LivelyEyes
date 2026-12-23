using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Numerics;
using System.Text.Json;
using Dalamud.Plugin.Ipc;

namespace LivelyEyes;

/// <summary>
/// What Customize+ changes on each character's face (its official IPC: the active profile, its bones). The face areas
/// it edits are left to it - the living face never moves them, so a C+ look (sleepy lids, a shaped mouth) stays as made.
/// Asked on the game's framework thread every couple of seconds, for the characters the eyes are drawn on; read from
/// the render hook.
/// </summary>
public sealed class CustomizePlusBridge
{
    private readonly ICallGateSubscriber<ushort, (int, Guid?)> activeProfile;
    private readonly ICallGateSubscriber<Guid, (int, string?)> profile;
    private readonly ConcurrentDictionary<ushort, long> wanted = new();
    private readonly ConcurrentDictionary<ushort, Edited> edits = new();
    private readonly Dictionary<Guid, Edited> parsed = new();
    private long nextAsk;
    private bool missingLogged;

    /// <summary>A character's C+ face edits: the bones, and the areas they're in.</summary>
    public sealed record Edited(HashSet<string> Bones, HashSet<FaceArea> Areas, bool Eyes);

    private static readonly Edited None = new(new HashSet<string>(), new HashSet<FaceArea>(), false);

    /// <summary>
    /// A temporary profile - what sync plugins put on other players: C+ says the character has one but won't hand its
    /// contents out (its IPC skips temporary profiles). What it edits is unknown, so the lids are left to it: a synced
    /// sleepy or half-closed look stays as made instead of being popped open by the living face's moments.
    /// </summary>
    private static readonly Edited Synced = new(new HashSet<string>(), new HashSet<FaceArea> { FaceArea.Lids }, true);

    public CustomizePlusBridge()
    {
        this.activeProfile = Plugin.PluginInterface.GetIpcSubscriber<ushort, (int, Guid?)>("CustomizePlus.Profile.GetActiveProfileIdOnCharacter");
        this.profile = Plugin.PluginInterface.GetIpcSubscriber<Guid, (int, string?)>("CustomizePlus.Profile.GetByUniqueId");
    }

    /// <summary>(The render hook) The character's C+ face edits - none known: none. Asked for from now on.</summary>
    public Edited For(ushort objectIndex)
    {
        var first = !this.wanted.ContainsKey(objectIndex);
        this.wanted[objectIndex] = Environment.TickCount64;
        if (this.edits.TryGetValue(objectIndex, out var e))
            return e;
        // (not asked yet: left to C+ as if synced until it's been - no popping the lids open in the first seconds)
        return first ? Synced : None;
    }

    /// <summary>(The framework thread) Asks C+ again now and then, for the characters drawn lately.</summary>
    public void Update()
    {
        var now = Environment.TickCount64;
        if (now < this.nextAsk)
            return;
        this.nextAsk = now + 2000;
        foreach (var (index, seen) in this.wanted)
        {
            if (now - seen > 10000)
            {
                this.wanted.TryRemove(index, out _);
                this.edits.TryRemove(index, out _);
                continue;
            }

            this.edits[index] = this.Ask(index);
        }

        if (this.parsed.Count > 64)
            this.parsed.Clear();
    }

    private Edited Ask(ushort index)
    {
        try
        {
            var (code, id) = this.activeProfile.InvokeFunc(index);
            if (code != 0 || id is not { } guid)
                return None;
            if (this.parsed.TryGetValue(guid, out var known))
                return known;
            var (got, json) = this.profile.InvokeFunc(guid);
            // (an active profile C+ won't give out: a temporary one - a sync plugin's. Its lids left to it)
            var e = got == 0 && json != null ? Parse(json) : Synced;
            this.parsed[guid] = e;
            if (ReferenceEquals(e, Synced))
                FileLog.Write($"Customize+ on object {index}: a synced (temporary) profile, contents not readable (code {got}) - the lids left to it");
            else if (e.Bones.Count > 0)
                FileLog.Write($"Customize+ on object {index}: face bones it edits - {string.Join(", ", e.Bones)} (those areas left to it)");
            return e;
        }
        catch (Exception ex)
        {
            // (no Customize+, or an older one without this IPC: nothing to respect)
            if (!this.missingLogged)
            {
                this.missingLogged = true;
                FileLog.Write($"Customize+ not asked ({ex.GetType().Name}) - not installed, or no IPC");
            }

            this.nextAsk = Environment.TickCount64 + 30000;
            return None;
        }
    }

    /// <summary>The face bones a profile's JSON edits ({"Bones": {name: {Translation, Rotation, Scaling, ...}}}).</summary>
    private static Edited Parse(string json)
    {
        var bones = new HashSet<string>();
        var areas = new HashSet<FaceArea>();
        var eyes = false;
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("Bones", out var all) || all.ValueKind != JsonValueKind.Object)
            return None;
        foreach (var bone in all.EnumerateObject())
        {
            var name = bone.Name;
            if (!name.StartsWith("j_", StringComparison.Ordinal))
                continue;
            var changed = Off(bone.Value, "Translation", Vector3.Zero, 0.00001f) || Off(bone.Value, "Rotation", Vector3.Zero, 0.1f)
                          || Off(bone.Value, "Scaling", Vector3.One, 0.00001f) || Off(bone.Value, "ChildScaling", Vector3.One, 0.00001f);
            if (!changed)
                continue;
            if (name.StartsWith("j_f_eye", StringComparison.Ordinal) || name.StartsWith("j_eye", StringComparison.Ordinal))
                eyes = true;
            if (FaceTable.AreaOf(name) is { } area)
            {
                bones.Add(name);
                areas.Add(area);
            }
        }

        return bones.Count == 0 && !eyes ? None : new Edited(bones, areas, eyes);
    }

    private static bool Off(JsonElement bone, string field, Vector3 plain, float by)
    {
        if (!bone.TryGetProperty(field, out var v) || v.ValueKind != JsonValueKind.Object)
            return false;
        float Get(string axis) => v.TryGetProperty(axis, out var a) && a.ValueKind == JsonValueKind.Number ? a.GetSingle() : 0f;
        var value = new Vector3(Get("X"), Get("Y"), Get("Z"));
        return MathF.Abs(value.X - plain.X) > by || MathF.Abs(value.Y - plain.Y) > by || MathF.Abs(value.Z - plain.Z) > by;
    }
}
