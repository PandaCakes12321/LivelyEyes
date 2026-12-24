using System;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Control;

namespace LivelyEyes;

/// <summary>
/// First person only: the camera turns a part of the way to where your eyes look - so to whoever they're on.
/// Off in third person. What it added is taken back out when it stops (or you leave first person).
/// </summary>
public sealed class CameraLook
{
    // (the camera's distance at first person: the zoom in to your head; a third-person camera is well past this)
    private const float FirstPersonDistance = 0.05f;
    private const float Deg = MathF.PI / 180f;

    private readonly Plugin plugin;
    private Vector2 smoothed;   // (where the eyes' turn is eased to, degrees)
    private Vector2 applied;    // (what has been added to the camera so far, radians)
    private long nextLog;
    private nint hiddenOwner;   // (the character we've hidden on our own screen - put back when no longer hidden)

    /// <summary>Shows or hides your own character on your screen only.</summary>
    private void SetSelfVisible(bool visible)
    {
        if (visible) {
            if (hiddenOwner != 0 && SetDrawVisible(hiddenOwner, true)) { }
            hiddenOwner = 0;
            return;
        }
        if (hiddenOwner != 0) return;
        var me = Plugin.Objects.LocalPlayer?.Address ?? 0;
        if (me == 0) return;
        if (SetDrawVisible(me, false)) hiddenOwner = me;
    }

    private static unsafe bool SetDrawVisible(nint actor, bool visible)
    {
        var draw = ((FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)actor)->GameObject.DrawObject;
        if (draw == null || draw->Object.GetObjectType() != FFXIVClientStructs.FFXIV.Client.Graphics.Scene.ObjectType.CharacterBase) return false;
        ((FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CharacterBase*)draw)->IsVisible = visible;
        return true;
    }

    /// <summary>True in first person (whether or not the camera follow is on).</summary>
    public bool FirstPerson { get; private set; }

    public CameraLook(Plugin plugin) => this.plugin = plugin;

    public unsafe void Update(float dt)
    {
        var c = plugin.Configuration;
        var manager = CameraManager.Instance();
        var cam = manager == null ? null : manager->GetActiveCamera();
        if (cam == null) {
            FirstPerson = false;
            SetSelfVisible(true);
            if (c.CameraLookOn && Environment.TickCount64 >= nextLog) { nextLog = Environment.TickCount64 + 2000; FileLog.Write("camera: no active camera"); }
            smoothed = Vector2.Zero; applied = Vector2.Zero; return;
        }

        // (first person: the camera in control mode 0 and zoom mode 0 - from the readings in LivelyEyes.log; third person is 1 and 1)
        FirstPerson = (int)cam->ControlMode == 0 && (int)cam->ZoomMode == 0;
        var firstPerson = c.CameraLookOn && FirstPerson;
        // (optional: your own character is not drawn in first person - client side only, nobody else is affected)
        SetSelfVisible(!(c.CameraHideSelf && c.CameraLookOn && FirstPerson));
        if (c.CameraLookOn && Environment.TickCount64 >= nextLog) {
            nextLog = Environment.TickCount64 + 2000;
            FileLog.Write($"camera: distance {cam->Distance:0.000} min {cam->MinDistance:0.000} max {cam->MaxDistance:0.000} control {(int)cam->ControlMode} zoom {(int)cam->ZoomMode} dirH {cam->DirH:0.000} dirV {cam->DirV:0.000} first-person {firstPerson} eyes {plugin.Driver.MeAngles.X:0.0},{plugin.Driver.MeAngles.Y:0.0}");
        }
        if (!firstPerson) {
            // (not in first person, or off: give back what was added, so the view is as the game left it)
            if (applied != Vector2.Zero) {
                cam->DirH -= applied.X;
                cam->DirV += applied.Y;
                applied = Vector2.Zero;
            }
            smoothed = Vector2.Zero;
            return;
        }

        // (your eyes plus your head: the eyes alone only go so far to the side - the head turns the rest to someone)
        var gaze = plugin.Driver.MyGaze;
        var look = plugin.Driver.MeAngles + (gaze.HasValue ? gaze.Value.Head : Vector2.Zero);
        var eyes = look * Math.Clamp(c.CameraLookStrength, 0f, 1f);
        var ease = 1f - MathF.Exp(-MathF.Max(dt, 0f) * 4f);
        smoothed += (eyes - smoothed) * ease;
        var want = new Vector2(smoothed.X * Deg, smoothed.Y * Deg);
        var step = want - applied;
        cam->DirH += step.X;
        cam->DirV += step.Y;
        applied = want;
    }
}
