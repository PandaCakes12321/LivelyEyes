using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace LivelyEyes.Windows;

public sealed class ConfigWindow : Window
{
    private static readonly Vector4 WarnColor = new(1f, 0.55f, 0.35f, 1f);
    private static readonly string[] StyleNames = { "Subtle", "Natural", "Lively" };
    private static readonly string[] StyleTips =
    {
        "Small, slow and calm. Watches people walking by for 2-4 s; the head only turns toward people.",
        "Everyday eyes: small looks around, people noticed for 1.5-3.5 s, the head joins bigger glances.",
        "Curious: looks around a lot, notices more people, quicker eyes.",
    };

    private readonly Plugin plugin;

    public ConfigWindow(Plugin plugin)
        : base("LivelyEyes###LivelyEyesConfig")
    {
        this.plugin = plugin;
        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(380f, 260f),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
        this.Size = new Vector2(440f, 420f);
        this.SizeCondition = ImGuiCond.FirstUseEver;
    }

    private Configuration C => this.plugin.Configuration;

    public override void Draw()
    {
        if (this.plugin.Driver.Problem is { } problem)
            ImGui.TextColored(WarnColor, problem);

        var changed = false;
        var enabled = this.C.Enabled;
        if (ImGui.Checkbox("On", ref enabled))
            this.plugin.SetEnabled(enabled);
        ImGui.SameLine();
        ImGui.TextDisabled(this.plugin.Driver.Status);

        // ---------------------------------------------------------------- simple
        ImGui.Spacing();
        ImGui.TextUnformatted("Style");
        for (var i = 0; i < StyleNames.Length; i++)
        {
            if (i > 0)
                ImGui.SameLine();
            var picked = this.C.Style == i;
            if (picked)
                ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetColorU32(ImGuiCol.ButtonActive));
            if (ImGui.Button(StyleNames[i], new Vector2(90f, 0f)))
            {
                this.C.ApplyStyle(i);
                changed = true;
            }

            if (picked)
                ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(StyleTips[i]);
        }

        if (this.C.Style < 0)
        {
            ImGui.SameLine();
            ImGui.TextDisabled("(custom)");
        }

        changed |= this.DrawSlots();

        ImGui.Spacing();
        if (ImGui.BeginTabBar("##livelyeyestabs"))
        {
            if (ImGui.BeginTabItem("Eyes"))
            {
                ImGui.Spacing();
                changed |= ImGui.Checkbox("Follow people walking by", ref this.C.Track);
                changed |= ImGui.Checkbox("Head turns a little too", ref this.C.HeadFollow);
                changed |= ImGui.Checkbox("Look at my target (only them)", ref this.C.LookAtTarget);
                changed |= ImGui.Checkbox("Look back at people who target me", ref this.C.LookBackAtTargeters);
                changed |= ImGui.Checkbox("Camera follows my eyes (first person only)", ref this.C.CameraLookOn);
                if (this.C.CameraLookOn)
                    changed |= ImGui.Checkbox("Hide my own character in first person (only on my screen)", ref this.C.CameraHideSelf);
                if (this.C.CameraLookOn)
                    changed |= ImGui.SliderFloat("##cameralookstrength", ref this.C.CameraLookStrength, 0f, 1f, "how far %.2f");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Someone nearby targets you: your eyes go to them first.\nOnly in the first seconds after they target you - someone who keeps you targeted\nisn't looked at again until they untarget you and target you again.");
                if (this.C.LookBackAtTargeters)
                {
                    ImGui.SameLine();
                    ImGui.SetNextItemWidth(110f);
                    if (ImGui.SliderFloat("##lookback", ref this.C.LookBackSeconds, 2f, 60f, "for %.0f s"))
                        changed = true;
                }
                changed |= ImGui.Checkbox("Minions catch my eye", ref this.C.TrackMinions);
                ImGui.Spacing();
                changed |= ImGui.Checkbox("Slappy & Grabby pairs see my eyes", ref this.C.SendToSlappy);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Needs Slappy & Grabby's testing build, for you and for them.\nPairs on other Slappy versions see nothing different.");
                if (this.C.SendToSlappy)
                {
                    ImGui.SameLine();
                    ImGui.TextDisabled(this.plugin.SlappyLinked switch
                    {
                        true => "(connected)",
                        false => "(Slappy not loaded / not the testing build)",
                        _ => "(waiting)",
                    });
                }

                // ---------------------------------------------------------------- advanced
                ImGui.Spacing();
                if (ImGui.CollapsingHeader("Advanced"))
                {
                    var custom = false;
                    ImGui.Indent();
                    if (ImGui.TreeNode("Whose eyes"))
                    {
                        changed |= ImGui.Checkbox("Mine", ref this.C.Me);
                        changed |= ImGui.Checkbox("Other players near me (on my screen only)", ref this.C.OtherPlayers);
                        changed |= ImGui.Checkbox("NPCs near me (on my screen only)", ref this.C.Npcs);
                        if (this.C.OtherPlayers || this.C.Npcs)
                            changed |= Slider("Near = within (yalms)", ref this.C.OthersRange, 3f, 50f, "%.0f");
                        ImGui.TreePop();
                    }

                    if (ImGui.TreeNode("Little movements"))
                    {
                        custom |= Slider("Size of the jumps", ref this.C.Amount, 0f, 3f, "%.2fx", "1 = natural. 0 = only a slight drift.");
                        custom |= Slider("How often", ref this.C.Busyness, 0.2f, 4f, "%.2fx", "1 = natural (a jump about every second).");
                        custom |= SliderPercent("Bigger glances", ref this.C.GlanceChance, 0f, 0.6f, "Share of jumps that are a real glance to one side.");
                        custom |= Slider("Eyes furthest left/right", ref this.C.MaxSide, 5f, 40f, "%.0f°");
                        custom |= Slider("Eyes furthest up/down", ref this.C.MaxUpDown, 3f, 30f, "%.0f°");
                        custom |= SliderPercent("Smoothness", ref this.C.Smoothness, 0f, 1f, "0% = quick jumps like real eyes; 100% = slow, soft movements.");
                        ImGui.TreePop();
                    }

                    if (ImGui.TreeNode("Following people"))
                    {
                        custom |= Slider("Bubble size (yalms)", ref this.C.TrackRange, 2f, 30f, "%.1f", "People inside this distance can catch your eye.");
                        custom |= Slider("In front, within", ref this.C.TrackField, 20f, 120f, "%.0f° each side");
                        custom |= Slider("Only if moving faster than", ref this.C.TrackMinSpeed, 0f, 10f, "%.1f y/s", "0 = people standing still too.");
                        custom |= ImGui.Checkbox("Moving people always first", ref this.C.PreferMoving);
                        custom |= SliderPercent("Chance to notice", ref this.C.TrackChance, 0f, 1f);
                        custom |= Slider("Watch at least (s)", ref this.C.TrackHoldMin, 0.3f, 20f, "%.1f");
                        custom |= Slider("Watch at most (s)", ref this.C.TrackHoldMax, 0.3f, 30f, "%.1f");
                        custom |= Slider("Then ignore them for (s)", ref this.C.TrackCooldown, 0f, 120f, "%.0f");
                        custom |= Slider("Look elsewhere before the next (s)", ref this.C.TrackRest, 0f, 20f, "%.1f");
                        custom |= ImGui.Checkbox("NPCs catch my eye too", ref this.C.TrackNpcs);
                        ImGui.TreePop();
                    }

                    if (ImGui.TreeNode("Head"))
                    {
                        custom |= Slider("Eyes alone up to left/right", ref this.C.EyesAloneSide, 0f, 40f, "%.0f°", "Further than this to the side: the head turns for the rest.");
                        custom |= Slider("Eyes alone up to up/down", ref this.C.EyesAloneUpDown, 0f, 30f, "%.0f°");
                        custom |= SliderPercent("How much the head turns past that", ref this.C.HeadShare, 0f, 1f);
                        custom |= Slider("Head furthest left/right", ref this.C.HeadMaxSide, 0f, 60f, "%.0f°");
                        custom |= Slider("Head furthest up/down", ref this.C.HeadMaxUpDown, 0f, 30f, "%.0f°");
                        custom |= Slider("Head speed", ref this.C.HeadSpeed, 0.2f, 4f, "%.2fx");
                        custom |= ImGui.Checkbox("Head joins big glances too", ref this.C.HeadWithGlances);
                        ImGui.TreePop();
                    }

                    if (ImGui.TreeNode("Troubleshooting"))
                    {
                        var d = this.plugin.Driver;
                        ImGui.TextUnformatted($"My eyes: {d.MeStatus}");
                        ImGui.TextDisabled($"Gaze now: {d.MeAngles.X:0.0}° side, {d.MeAngles.Y:0.0}° up");
                        var swing = d.TestSwing;
                        if (ImGui.Checkbox("Test swing (eyes sweep left and right)", ref swing))
                            d.TestSwing = swing;
                        changed |= ImGui.Checkbox("Watch which eye bones the game moves (log)", ref this.C.WatchEyeBones);
                        if (ImGui.Button("Open log folder"))
                            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{FileLog.Path}\"");
                        ImGui.TreePop();
                    }

                    ImGui.Unindent();
                    if (custom)
                    {
                        this.C.Style = -1;
                        changed = true;
                    }
                }

                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("Face"))
            {
                changed |= this.DrawFace();
                ImGui.EndTabItem();
            }

            ImGui.EndTabBar();
        }

        ImGui.Spacing();
        ImGui.TextUnformatted("Also on in");
        changed |= ImGui.Checkbox("Group Pose", ref this.C.InGpose);
        ImGui.SameLine();
        changed |= ImGui.Checkbox("Duties", ref this.C.InDuty);
        ImGui.SameLine();
        var inCombat = !this.C.PauseInCombat;
        if (ImGui.Checkbox("Combat", ref inCombat))
        {
            this.C.PauseInCombat = !inCombat;
            changed = true;
        }


        if (changed)
        {
            this.C.Clamp();
            this.C.SaveSoon();
        }
    }

    // ---------------------------------------------------------------- the face tab

    private static readonly (string Name, string Tip)[] FaceParts =
    {
        ("Eyes (lids)", "Lids relaxing a little, a wider look when the brows lift. The game's blinking always carries on."),
        ("Brows", "Small lifts, the inner brows now and then - and when someone catches your eye."),
        ("Lips", "A hint of a smile, lips pressing, resting a little apart."),
        ("Jaw", "The mouth resting slightly open."),
        ("Cheeks", "Lifting with a smile (they always follow the lips a little)."),
        ("Nose", "A rare small flare."),
    };

    private ref float FacePart(int i)
    {
        switch (i)
        {
            case 0: return ref this.C.FaceLids;
            case 1: return ref this.C.FaceBrows;
            case 2: return ref this.C.FaceMouth;
            case 3: return ref this.C.FaceJaw;
            case 4: return ref this.C.FaceCheeks;
            default: return ref this.C.FaceNose;
        }
    }

    /// <summary>The face: on, how alive overall, and each part's own strength.</summary>
    private bool DrawFace()
    {
        var changed = false;
        changed |= ImGui.Checkbox("Face moves a little too", ref this.C.FaceOn);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Small moments now and then, made only of your face's own expressions (from the game's\nanimations for your race and face), left and right always matching. Stays out of the way\nwhile the game makes a face itself (emotes, talking). Lalafell faces are kept extra gentle.");
        ImGui.BeginDisabled(!this.C.FaceOn);
        var custom = false;
        ImGui.Spacing();
        custom |= SliderPercent("Alive overall", ref this.C.FaceAmount, 0f, 1f, "How big and how often, for the whole face. 0% = still, 100% = very lively.");
        ImGui.Spacing();
        ImGui.TextUnformatted("Strength of each part");
        ImGui.TextDisabled("0% = never moves, 100% = very active.");
        for (var i = 0; i < FaceParts.Length; i++)
            custom |= SliderPercent(FaceParts[i].Name, ref this.FacePart(i), 0f, 1f, FaceParts[i].Tip);
        ImGui.Spacing();
        custom |= ImGui.Checkbox("Allow one-sided moments (a smirk)", ref this.C.FaceOneSided);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Off: left and right always mirror each other exactly.");
        custom |= ImGui.Checkbox("Leave Customize+ face edits alone", ref this.C.RespectCustomizePlus);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("A face area your Customize+ profile edits (lids, lips, brows...) is never moved here,\nso the look you made stays exactly as made. Asked from Customize+ itself, per character.");
        ImGui.EndDisabled();
        ImGui.Spacing();
        ImGui.TextDisabled($"My face: {this.plugin.Driver.MeFace}");
        if (custom)
        {
            this.C.Style = -1;
            changed = true;
        }

        return changed;
    }

    // ---------------------------------------------------------------- the 4 saved setups

    private int askSlot = -1;
    private bool askOverwrite;
    private string askName = string.Empty;

    /// <summary>Empty slot: click to save into it. Filled: click to use it; "Save" under it overwrites it (asked first).</summary>
    private bool DrawSlots()
    {
        var changed = false;
        var slots = this.C.Slots;
        ImGui.Spacing();
        ImGui.TextUnformatted("My setups");
        const float width = 96f;
        ImGui.BeginGroup();
        for (var i = 0; i < slots.Length; i++)
        {
            if (i > 0)
                ImGui.SameLine();
            ImGui.BeginGroup();
            var slot = slots[i];
            var label = slot == null ? $"Empty {i + 1}" : (string.IsNullOrWhiteSpace(slot.Name) ? $"Setup {i + 1}" : slot.Name);
            if (slot == null)
                ImGui.PushStyleColor(ImGuiCol.Text, ImGui.GetColorU32(ImGuiCol.TextDisabled));
            if (ImGui.Button($"{label}###slot{i}", new Vector2(width, 0f)))
            {
                if (slot == null)
                    this.Ask(i, false, $"Setup {i + 1}");
                else
                {
                    this.C.Apply(slot);
                    changed = true;
                }
            }

            if (slot == null)
                ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(slot == null ? "Empty: click to save your current settings here." : $"Click to use \"{label}\".");

            if (slot != null)
            {
                if (ImGui.SmallButton($"Save###save{i}"))
                    this.Ask(i, true, slot.Name);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip($"Overwrite \"{label}\" with your current settings.");
            }
            else
            {
                ImGui.Dummy(new Vector2(width, ImGui.GetFrameHeight() * 0.8f));
            }

            ImGui.EndGroup();
        }

        ImGui.EndGroup();

        // The question: save into an empty slot, or overwrite one.
        if (this.askSlot >= 0)
            ImGui.OpenPopup("###LivelyEyesSlotAsk");
        var open = true;
        if (ImGui.BeginPopupModal(this.askOverwrite ? $"Overwrite slot {this.askSlot + 1}?###LivelyEyesSlotAsk" : $"Save to slot {this.askSlot + 1}?###LivelyEyesSlotAsk",
                ref open, ImGuiWindowFlags.AlwaysAutoResize))
        {
            var i = this.askSlot;
            if (this.askOverwrite)
                ImGui.TextUnformatted($"Are you sure? Slot {i + 1} gets your current settings instead of what it has now.");
            else
                ImGui.TextUnformatted($"Save your current settings to slot {i + 1}?");
            ImGui.SetNextItemWidth(220f);
            ImGui.InputText("Name", ref this.askName, 24);

            if (ImGui.Button(this.askOverwrite ? "Yes" : "Save", new Vector2(90f, 0f)) && i >= 0 && i < this.C.Slots.Length)
            {
                this.C.Slots[i] = this.C.Snapshot(this.askName.Trim());
                changed = true;
                this.askSlot = -1;
                ImGui.CloseCurrentPopup();
            }

            ImGui.SameLine();
            if (ImGui.Button("No", new Vector2(90f, 0f)))
            {
                this.askSlot = -1;
                ImGui.CloseCurrentPopup();
            }

            ImGui.EndPopup();
        }

        if (!open)
            this.askSlot = -1;
        return changed;
    }

    private void Ask(int slot, bool overwrite, string name)
    {
        this.askSlot = slot;
        this.askOverwrite = overwrite;
        this.askName = name ?? string.Empty;
    }

    private static bool Slider(string label, ref float value, float min, float max, string format, string? tip = null)
    {
        ImGui.SetNextItemWidth(200f);
        var changed = ImGui.SliderFloat(label, ref value, min, max, format);
        if (tip != null && ImGui.IsItemHovered())
            ImGui.SetTooltip(tip);
        return changed;
    }

    private static bool SliderPercent(string label, ref float value, float min, float max, string? tip = null)
    {
        var percent = value * 100f;
        var changed = Slider(label, ref percent, min * 100f, max * 100f, "%.0f%%", tip);
        if (changed)
            value = percent / 100f;
        return changed;
    }
}
