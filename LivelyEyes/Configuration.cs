using System;
using Dalamud.Configuration;

namespace LivelyEyes;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    public bool Enabled = true;

    // Whose eyes move (others: on your screen only).
    public bool Me = true;
    public bool OtherPlayers;
    public bool Npcs;
    public bool InGpose;
    /// <summary>Also inside duties (dungeons, trials, raids...). Off: the eyes are left to the game there.</summary>
    public bool InDuty;
    /// <summary>With someone targeted: look only at them, the eyes now and then going down them and back up.</summary>
    public bool LookAtTarget = true;
    /// <summary>Someone targets you: you look back at them (before anyone walking by).</summary>
    public bool LookBackAtTargeters = true;
    /// <summary>Look back only within this many seconds after they target you (then not again until they retarget).</summary>
    public float LookBackSeconds = 10f;
    /// <summary>The style last picked with the buttons (0 subtle, 1 natural, 2 lively; -1 changed by hand).</summary>
    public int Style;

    /// <summary>Only characters this close to you get lively eyes (yalms). Your own always do.</summary>
    public float OthersRange = 20f;

    // Idle movement.
    /// <summary>How big the little jumps are (1 = natural).</summary>
    public float Amount = 0.8f;
    /// <summary>How often the eyes jump (1 = natural).</summary>
    public float Busyness = 0.7f;
    /// <summary>How often a bigger glance to the side happens (0-1 of jumps).</summary>
    public float GlanceChance = 0.08f;
    /// <summary>Furthest the eyes turn left/right from where the head faces (degrees).</summary>
    public float MaxSide = 20f;
    /// <summary>Furthest the eyes turn up/down from where the head faces (degrees).</summary>
    public float MaxUpDown = 10f;

    // Following people.
    public bool Track = true;
    /// <summary>The bubble: notice people within this distance (yalms).</summary>
    public float TrackRange = 10f;
    /// <summary>Only notice people in front, within this angle each side of where the body faces (degrees).</summary>
    public float TrackField = 80f;
    /// <summary>Only notice people moving at least this fast (yalms per second). 0 = also people standing still.</summary>
    public float TrackMinSpeed = 1.5f;
    /// <summary>Chance of noticing someone who qualifies (0-1).</summary>
    public float TrackChance = 0.7f;
    /// <summary>Watch someone this long (seconds), picked at random between the two.</summary>
    public float TrackHoldMin = 2f;
    public float TrackHoldMax = 4f;
    /// <summary>Don't notice the same person again for this long (seconds).</summary>
    public float TrackCooldown = 60f;
    /// <summary>After watching someone, look elsewhere at least this long before the next person (seconds), picked at random up to twice it.</summary>
    public float TrackRest = 2f;

    /// <summary>0: quick jumps like real eyes. 1: slow, soft movements.</summary>
    public float Smoothness = 0.75f;

    /// <summary>Minions can catch the eye too.</summary>
    public bool TrackMinions = true;

    /// <summary>The head turns a little with big glances too, not only toward people watched.</summary>
    public bool HeadWithGlances;

    /// <summary>Tell Slappy &amp; Grabby (the fork's testing build) where your eyes are, so your pairs see it.</summary>
    public bool SendToSlappy = true;

    /// <summary>(Test) Turn the eyes again after the game's own update in the same frame (its look-at sets the eyes there).</summary>
    public bool EyesAfterGame;

    /// <summary>(Test) Write the eyes into every pose copy the face has, not only the first.</summary>
    public bool EyesAllPoses;

    /// <summary>(Diagnostics) Log which eye bones the game moves (target someone and walk around them).</summary>
    public bool WatchEyeBones;
    /// <summary>Prefer people who are moving (they catch the eye first).</summary>
    public bool PreferMoving = true;
    /// <summary>Also notice NPCs, not just players.</summary>
    public bool TrackNpcs;

    // Head and neck following who the eyes watch.
    public bool HeadFollow = true;
    /// <summary>The eyes turn on their own up to this far left/right (degrees); only past it does the head turn.</summary>
    public float EyesAloneSide = 15f;
    /// <summary>The eyes turn on their own up to this far up/down (degrees); only past it does the head turn.</summary>
    public float EyesAloneUpDown = 8f;
    /// <summary>How much of the turn past that the head does (0-1); the eyes do the rest.</summary>
    public float HeadShare = 0.5f;
    /// <summary>Furthest the head turns left/right (degrees).</summary>
    public float HeadMaxSide = 15f;
    /// <summary>Furthest the head turns up/down (degrees).</summary>
    public float HeadMaxUpDown = 6f;
    /// <summary>How quickly the head turns (1 = natural).</summary>
    public float HeadSpeed = 0.7f;

    /// <summary>Pause while in combat.</summary>
    public bool PauseInCombat = true;

    // The living face: small moments made of the face's own expressions (FaceLife).
    public bool FaceOn = true;
    /// <summary>How alive the face is overall (0 nothing - 1 very): how big and how often.</summary>
    public float FaceAmount = 0.35f;
    /// <summary>Each area's own amount (0 nothing - 1 very active).</summary>
    public float FaceLids = 0.5f;
    public float FaceBrows = 0.5f;
    public float FaceMouth = 0.5f;
    public float FaceCheeks = 0.4f;
    public float FaceJaw = 0.3f;
    public float FaceNose = 0.15f;
    /// <summary>Allow one-sided moments (a smirk). Off: left and right always mirror each other.</summary>
    public bool FaceOneSided;
    /// <summary>Face areas Customize+ edits on a character are never moved (its look stays as made).</summary>
    public bool RespectCustomizePlus = true;
    // (first person only: the camera turns toward where your eyes look - off by default)
    public bool CameraLookOn = false;
    public float CameraLookStrength = 0.5f;
    public bool CameraHideSelf = false;   // (first person: your own character isn't drawn on your screen - client side only)

    /// <summary>The style buttons: 0 subtle, 1 natural, 2 lively. Only the movement settings change.</summary>
    public void ApplyStyle(int style)
    {
        this.Style = style;
        this.Track = true;
        this.HeadFollow = true;
        this.PreferMoving = true;
        this.TrackMinSpeed = 1.5f;
        this.TrackField = 80f;
        this.EyesAloneSide = 15f;
        this.EyesAloneUpDown = 8f;
        switch (style)
        {
            case 0: // subtle: small, slow, calm
                this.Amount = 0.8f; this.Busyness = 0.7f; this.GlanceChance = 0.08f; this.MaxSide = 20f; this.MaxUpDown = 10f;
                this.Smoothness = 0.75f; this.TrackRange = 10f; this.TrackChance = 0.7f;
                this.TrackHoldMin = 2f; this.TrackHoldMax = 4f; this.TrackCooldown = 60f; this.TrackRest = 2f;
                this.HeadShare = 0.5f; this.HeadMaxSide = 15f; this.HeadMaxUpDown = 6f; this.HeadSpeed = 0.7f; this.HeadWithGlances = false;
                this.FaceAmount = 0.35f;
                break;
            case 1: // natural
                this.Amount = 1f; this.Busyness = 1f; this.GlanceChance = 0.12f; this.MaxSide = 24f; this.MaxUpDown = 12f;
                this.Smoothness = 0.55f; this.TrackRange = 12f; this.TrackChance = 0.85f;
                this.TrackHoldMin = 1.5f; this.TrackHoldMax = 3.5f; this.TrackCooldown = 60f; this.TrackRest = 1.2f;
                this.HeadShare = 0.65f; this.HeadMaxSide = 20f; this.HeadMaxUpDown = 8f; this.HeadSpeed = 0.9f; this.HeadWithGlances = true;
                this.FaceAmount = 0.55f;
                break;
            default: // lively: curious, looks around a lot
                this.Amount = 1.25f; this.Busyness = 1.4f; this.GlanceChance = 0.25f; this.MaxSide = 30f; this.MaxUpDown = 15f;
                this.Smoothness = 0.35f; this.TrackRange = 16f; this.TrackChance = 0.95f;
                this.TrackHoldMin = 1f; this.TrackHoldMax = 3f; this.TrackCooldown = 45f; this.TrackRest = 0.6f;
                this.HeadShare = 0.8f; this.HeadMaxSide = 26f; this.HeadMaxUpDown = 10f; this.HeadSpeed = 1.2f; this.HeadWithGlances = true;
                this.FaceAmount = 0.8f;
                break;
        }
    }

    public void Clamp()
    {
        if (this.Slots == null || this.Slots.Length != 4)
        {
            var old = this.Slots ?? Array.Empty<PresetSlot?>();
            this.Slots = new PresetSlot?[4];
            Array.Copy(old, this.Slots, Math.Min(old.Length, 4));
        }

        this.OthersRange = Math.Clamp(this.OthersRange, 3f, 50f);
        this.Amount = Math.Clamp(this.Amount, 0f, 3f);
        this.Busyness = Math.Clamp(this.Busyness, 0.2f, 4f);
        this.GlanceChance = Math.Clamp(this.GlanceChance, 0f, 0.6f);
        this.MaxSide = Math.Clamp(this.MaxSide, 5f, 40f);
        this.MaxUpDown = Math.Clamp(this.MaxUpDown, 3f, 30f);
        this.TrackRange = Math.Clamp(this.TrackRange, 2f, 30f);
        this.TrackField = Math.Clamp(this.TrackField, 20f, 120f);
        this.TrackMinSpeed = Math.Clamp(this.TrackMinSpeed, 0f, 10f);
        this.TrackChance = Math.Clamp(this.TrackChance, 0f, 1f);
        this.TrackHoldMin = Math.Clamp(this.TrackHoldMin, 0.3f, 20f);
        this.TrackHoldMax = Math.Clamp(this.TrackHoldMax, this.TrackHoldMin, 30f);
        this.TrackCooldown = Math.Clamp(this.TrackCooldown, 0f, 120f);
        this.TrackRest = Math.Clamp(this.TrackRest, 0f, 20f);
        this.Smoothness = Math.Clamp(this.Smoothness, 0f, 1f);
        this.LookBackSeconds = Math.Clamp(this.LookBackSeconds, 2f, 120f);
        // (old troubleshooting tests, no longer in the window: always off)
        this.EyesAfterGame = false;
        this.EyesAllPoses = false;
        this.HeadShare = Math.Clamp(this.HeadShare, 0f, 1f);
        this.EyesAloneSide = Math.Clamp(this.EyesAloneSide, 0f, 40f);
        this.EyesAloneUpDown = Math.Clamp(this.EyesAloneUpDown, 0f, 30f);
        this.HeadMaxSide = Math.Clamp(this.HeadMaxSide, 0f, 60f);
        this.HeadMaxUpDown = Math.Clamp(this.HeadMaxUpDown, 0f, 30f);
        this.HeadSpeed = Math.Clamp(this.HeadSpeed, 0.2f, 4f);
        this.FaceAmount = Math.Clamp(this.FaceAmount, 0f, 1f);
        this.FaceLids = Math.Clamp(this.FaceLids, 0f, 1f);
        this.FaceBrows = Math.Clamp(this.FaceBrows, 0f, 1f);
        this.FaceMouth = Math.Clamp(this.FaceMouth, 0f, 1f);
        this.FaceCheeks = Math.Clamp(this.FaceCheeks, 0f, 1f);
        this.FaceJaw = Math.Clamp(this.FaceJaw, 0f, 1f);
        this.FaceNose = Math.Clamp(this.FaceNose, 0f, 1f);
    }

    private static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(1);
    private DateTime? saveAt;

    public void Save()
    {
        this.saveAt = null;
        Plugin.PluginInterface.SavePluginConfig(this);
    }

    /// <summary>Saved once it has been left alone for a second: a slider being dragged changes every frame, and saving waits for the disk.</summary>
    public void SaveSoon() => this.saveAt = DateTime.UtcNow + SaveDelay;

    /// <summary>Writes what <see cref="SaveSoon"/> asked for, when it is due or <paramref name="now"/>.</summary>
    public void SaveIfDue(bool now = false)
    {
        if (this.saveAt is { } at && (now || DateTime.UtcNow >= at))
            this.Save();
    }

    /// <summary>Four saved setups, named (null: empty).</summary>
    public PresetSlot?[] Slots = new PresetSlot?[4];

    /// <summary>Not saved in a slot: on/off, whose eyes, where it runs, troubleshooting.</summary>
    private static readonly System.Collections.Generic.HashSet<string> NotInSlots = new()
    {
        nameof(Enabled), nameof(Me), nameof(OtherPlayers), nameof(Npcs), nameof(OthersRange), nameof(InGpose), nameof(InDuty),
        nameof(PauseInCombat), nameof(SendToSlappy), nameof(EyesAfterGame), nameof(EyesAllPoses), nameof(WatchEyeBones),
        nameof(Style), nameof(Slots),
    };

    private static System.Collections.Generic.IEnumerable<System.Reflection.FieldInfo> SlotFields()
    {
        foreach (var f in typeof(Configuration).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            if (!NotInSlots.Contains(f.Name) && (f.FieldType == typeof(float) || f.FieldType == typeof(bool)))
                yield return f;
    }

    public PresetSlot Snapshot(string name)
    {
        var slot = new PresetSlot { Name = name };
        foreach (var f in SlotFields())
        {
            if (f.FieldType == typeof(float))
                slot.Floats[f.Name] = (float)f.GetValue(this)!;
            else
                slot.Bools[f.Name] = (bool)f.GetValue(this)!;
        }

        return slot;
    }

    public void Apply(PresetSlot slot)
    {
        foreach (var f in SlotFields())
        {
            if (f.FieldType == typeof(float) && slot.Floats.TryGetValue(f.Name, out var v))
                f.SetValue(this, v);
            else if (f.FieldType == typeof(bool) && slot.Bools.TryGetValue(f.Name, out var b))
                f.SetValue(this, b);
        }

        this.Style = -1;
        this.Clamp();
    }
}

[Serializable]
public sealed class PresetSlot
{
    public string Name = string.Empty;
    public System.Collections.Generic.Dictionary<string, float> Floats = new();
    public System.Collections.Generic.Dictionary<string, bool> Bools = new();
}
