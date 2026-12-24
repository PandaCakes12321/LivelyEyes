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

    public CameraLook(Plugin plugin) => this.plugin = plugin;

    public unsafe void Update(float dt)
    {
        var c = plugin.Configuration;
        var manager = CameraManager.Instance();
        var cam = manager == null ? null : manager->GetActiveCamera();
        if (cam == null) { smoothed = Vector2.Zero; applied = Vector2.Zero; return; }

        var firstPerson = c.CameraLookOn && cam->Distance <= FirstPersonDistance;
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

        var eyes = plugin.Driver.MeAngles * Math.Clamp(c.CameraLookStrength, 0f, 1f);
        var ease = 1f - MathF.Exp(-MathF.Max(dt, 0f) * 4f);
        smoothed += (eyes - smoothed) * ease;
        var want = new Vector2(smoothed.X * Deg, smoothed.Y * Deg);
        var step = want - applied;
        cam->DirH += step.X;
        cam->DirV += step.Y;
        applied = want;
    }
}
