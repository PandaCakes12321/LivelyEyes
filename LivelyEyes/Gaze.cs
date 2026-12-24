using System;
using System.Collections.Generic;
using System.Numerics;

namespace LivelyEyes;

/// <summary>
/// One character's gaze, as angles from where the head faces: X = side (degrees), Y = up (degrees).
/// Real eyes hold still (fixate), then jump (saccade) in a few hundredths of a second, with a slight drift
/// in between. While someone walks past, the eyes jump to them, follow them smoothly and catch up with
/// small jumps when they fall behind, then lose interest.
/// </summary>
public sealed class Gaze
{
    private readonly Random rng;

    // Current gaze and the jump in progress.
    private Vector2 now;
    private Vector2 jumpFrom;
    private Vector2 jumpTo;
    private float jumpTime;
    private float jumpLength;
    private bool jumping;

    private float untilNextJump;
    private float driftPhase;

    // Following someone.
    private ulong watching;
    private float watchLeft;
    private float reactLeft;
    private float restLeft;
    private readonly Dictionary<ulong, float> cooldowns = new();

    public Gaze(int seed)
    {
        this.rng = new Random(seed);
        this.untilNextJump = (float)this.rng.NextDouble() * 1.5f;
        this.driftPhase = (float)this.rng.NextDouble() * 100f;
    }

    /// <summary>Last time this character was updated (for dropping ones that left).</summary>
    public long LastSeen { get; set; }

    /// <summary>Who is being followed (0: nobody).</summary>
    public ulong Watching => this.watching;

    /// <summary>Looking at your target: held as long as it's targeted.</summary>
    public bool Locked { get; private set; }

    /// <summary>(Log) how fast the person offered this frame was moving.</summary>
    public float OfferSpeed { get; set; }

    /// <summary>The person offered has you targeted: always noticed.</summary>
    public bool OfferTargetsMe { get; set; }

    public void Lock(ulong id)
    {
        if (!this.Locked || this.watching != id)
        {
            this.watching = id;
            this.reactLeft = 0.15f;
            this.lostFor = 0f;
            this.Locked = true;
        }

        this.watchLeft = 1000f;
    }

    public void Unlock(Configuration c)
    {
        this.Locked = false;
        this.StopWatching(c);
    }

    public bool IsOnCooldown(ulong id) => this.cooldowns.ContainsKey(id);

    /// <summary>
    /// Advance by <paramref name="dt"/> seconds. <paramref name="watchedAngles"/> = where the watched person is
    /// (side, up in degrees from the head), or null if not watching / they're gone.
    /// <paramref name="offer"/> = a newly noticed person and where they are, if any.
    /// Returns the gaze to show.
    /// </summary>
    public Vector2 Update(float dt, Configuration c, Vector2? watchedAngles, (ulong Id, Vector2 Angles)? offer)
    {
        dt = Math.Clamp(dt, 0f, 0.1f);
        var limit = new Vector2(c.MaxSide, c.MaxUpDown);
        // Smoothness: real eyes jump in a few hundredths of a second; smoother = slower, softer jumps.
        this.slow = 1f + c.Smoothness * 6f;

        this.TickCooldowns(dt);

        // Someone new caught our eye: react after a human-like delay (not right after looking away from someone).
        if (this.restLeft > 0f)
            this.restLeft -= dt;
        if (this.watching == 0 && this.restLeft <= 0f && offer is { } o && c.Track)
        {
            if (this.OfferTargetsMe || this.rng.NextDouble() < c.TrackChance)
            {
                if (this.Logs)
                    FileLog.Write($"tracking: watching someone {o.Angles.X:0}deg side, {o.Angles.Y:0}deg up, {(this.OfferSpeed > 0.8f ? $"moving {this.OfferSpeed:0.0} y/s" : "standing")}{(this.OfferTargetsMe ? ", has me targeted" : string.Empty)}");
                this.watching = o.Id;
                this.lostFor = 0f;
                this.reactLeft = Lerp(0.12f, 0.3f, (float)this.rng.NextDouble());
                this.watchLeft = Lerp(c.TrackHoldMin, c.TrackHoldMax, (float)this.rng.NextDouble());
            }
            else
            {
                this.cooldowns[o.Id] = MathF.Max(c.TrackCooldown, 45f); // ignored them this time
            }
        }

        if (this.watching != 0)
        {
            this.watchLeft -= dt;
            // (not found for a moment - e.g. the very frame we started, before they're looked up - isn't gone yet)
            this.lostFor = watchedAngles == null ? this.lostFor + dt : 0f;
            var gone = !this.Locked && (this.lostFor > 0.5f || this.watchLeft <= 0f)
                || (!this.Locked && watchedAngles is { } seen
                    && (MathF.Abs(seen.X) > limit.X * 1.6f + (c.HeadFollow ? c.HeadMaxSide : 0f) || MathF.Abs(seen.Y) > limit.Y * 2.2f + (c.HeadFollow ? c.HeadMaxUpDown : 0f)));
            if (gone)
            {
                if (this.Logs)
                    FileLog.Write($"tracking: stopped ({(this.watchLeft <= 0f ? "looked long enough" : watchedAngles == null ? "out of sight or range" : "too far to the side")})");
                this.StopWatching(c);
            }
            else if (watchedAngles == null)
            {
                // (waiting to find them again: the eyes hold still)
            }
            else if (this.reactLeft > 0f)
            {
                this.reactLeft -= dt;
                if (this.reactLeft <= 0f)
                    this.StartJump(Clamp(watchedAngles!.Value, limit));
            }
            else if (!this.jumping)
            {
                // Smooth pursuit; a catch-up jump when they get too far ahead.
                var want = Clamp(watchedAngles!.Value, limit);
                var error = want - this.now;
                if (error.Length() > 5f)
                    this.StartJump(want);
                else
                    this.now += error * (1f - MathF.Exp(-dt * 9f));
            }
        }
        else if (!this.jumping)
        {
            this.untilNextJump -= dt;
            if (this.untilNextJump <= 0f)
                this.StartJump(this.PickIdleTarget(c, limit));
        }

        if (this.jumping)
        {
            this.jumpTime += dt;
            var t = Math.Clamp(this.jumpTime / this.jumpLength, 0f, 1f);
            // Fast start, soft landing, like a real saccade.
            var e = 1f - (1f - t) * (1f - t) * (1f - t);
            this.now = Vector2.Lerp(this.jumpFrom, this.jumpTo, e);
            if (t >= 1f)
            {
                this.jumping = false;
                this.untilNextJump = this.PickHold(c);
            }
        }

        // Slight drift while holding still.
        this.driftPhase += dt;
        var amount = c.Amount;
        var drift = new Vector2(
            (MathF.Sin(this.driftPhase * 1.3f) + MathF.Sin(this.driftPhase * 2.9f + 1.7f)) * 0.18f,
            (MathF.Sin(this.driftPhase * 1.1f + 0.4f) + MathF.Sin(this.driftPhase * 3.3f)) * 0.12f) * amount;

        // A last soft follow, so nothing ever snaps.
        var shown = Clamp(this.now + drift, limit);
        this.Target = Clamp(this.now, limit);   // (without the drift: the head mustn't follow the eyes' tiny wobble)
        this.smoothed = this.hasSmoothed
            ? this.smoothed + (shown - this.smoothed) * (1f - MathF.Exp(-dt * (40f - 34f * c.Smoothness)))
            : shown;
        this.hasSmoothed = true;
        return this.smoothed;
    }

    private float slow = 1f;
    private float lostFor;
    private Vector2 smoothed;
    private bool hasSmoothed;

    /// <summary>Where the eyes are headed (side, up degrees, from the head's forward) before the last soft follow.</summary>
    public Vector2 Target { get; private set; }

    /// <summary>Write tracking decisions to LivelyEyes.log (your own eyes).</summary>
    public bool Logs { get; set; }

    private void StopWatching(Configuration c)
    {
        if (this.watching != 0)
            this.cooldowns[this.watching] = MathF.Max(c.TrackCooldown, 45f);
        this.watching = 0;
        this.reactLeft = 0f;
        this.restLeft = c.TrackRest * (1f + (float)this.rng.NextDouble());
        // Look back toward the middle after watching someone.
        var back = new Vector2(this.Gauss() * c.MaxSide * 0.15f, this.Gauss() * c.MaxUpDown * 0.15f) * c.Amount;
        this.StartJump(Clamp(back, new Vector2(c.MaxSide, c.MaxUpDown)));
    }

    private void TickCooldowns(float dt)
    {
        if (this.cooldowns.Count == 0)
            return;
        foreach (var key in new List<ulong>(this.cooldowns.Keys))
        {
            var left = this.cooldowns[key] - dt;
            if (left <= 0f)
                this.cooldowns.Remove(key);
            else
                this.cooldowns[key] = left;
        }
    }

    private Vector2 PickIdleTarget(Configuration c, Vector2 limit)
    {
        var amount = c.Amount;
        var r = this.rng.NextDouble();
        Vector2 target;
        if (r < c.GlanceChance)
        {
            // A real glance off to one side, then the next jump usually comes back.
            var side = this.rng.NextDouble() < 0.5 ? -1f : 1f;
            target = new Vector2(side * Lerp(0.55f, 0.9f, (float)this.rng.NextDouble()) * limit.X,
                this.Gauss() * limit.Y * 0.35f);
        }
        else if (r < c.GlanceChance + 0.5)
        {
            // Small correction near where we already look.
            target = this.now + new Vector2(this.Gauss() * 2.2f, this.Gauss() * 1.4f) * amount;
            // Drift back toward the middle over time.
            target *= 0.85f;
        }
        else
        {
            // A new spot somewhere near the middle (mostly sideways, eyes look around more than up/down).
            target = new Vector2(this.Gauss() * limit.X * 0.22f, this.Gauss() * limit.Y * 0.2f) * amount;
        }

        return Clamp(target, limit);
    }

    private float PickHold(Configuration c)
    {
        if (this.watching != 0)
            return 0.2f;
        // Fixations: mostly a fraction of a second to a couple of seconds (log-normal).
        var hold = MathF.Exp(MathF.Log(0.9f) + this.Gauss() * 0.55f) / c.Busyness;
        return Math.Clamp(hold, 0.15f, 6f);
    }

    private void StartJump(Vector2 to)
    {
        var size = Vector2.Distance(this.now, to);
        if (size < 0.05f)
        {
            this.jumping = false;
            return;
        }

        this.jumpFrom = this.now;
        this.jumpTo = to;
        this.jumpTime = 0f;
        // Bigger jumps take a little longer: about 20 ms + 2.5 ms per degree.
        this.jumpLength = (0.02f + 0.0025f * size) * this.slow;
        this.jumping = true;
    }

    private float Gauss()
    {
        var u1 = 1.0 - this.rng.NextDouble();
        var u2 = this.rng.NextDouble();
        return (float)(Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2));
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    /// <summary>Keep the gaze inside an ellipse (eyes reach less far diagonally).</summary>
    private static Vector2 Clamp(Vector2 v, Vector2 limit)
    {
        if (!float.IsFinite(v.X) || !float.IsFinite(v.Y))
            return Vector2.Zero;
        var n = new Vector2(v.X / limit.X, v.Y / limit.Y);
        var len = n.Length();
        return len > 1f ? v / len : v;
    }
}
