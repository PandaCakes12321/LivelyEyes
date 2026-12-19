using System;
using System.Collections.Generic;
using System.Numerics;

namespace LivelyEyes;

/// <summary>
/// One character's living face: now and then a small "moment" - a hint of a smile, a lifted brow, lids relaxing, lips
/// pressing - each made only of that face's own expressions (as the game's animators made them), a little of them,
/// eased in, held, eased out. Never single bones on their own, and left and right always mirror each other (unless
/// one-sided moments are allowed), so a mouth can't pull two ways at once.
/// </summary>
public sealed class FaceLife
{
    /// <summary>A kind of moment: which expressions, how much of them (at liveliness 1), which areas, how long it's held.</summary>
    private sealed record Recipe(string Name, (string Shape, float Weight)[] Shapes, FaceArea[] Areas, float Least, float Most,
                                 float HoldLeast, float HoldMost, float Chance, bool OneSided = false);

    private static readonly FaceArea[] All = { FaceArea.Lids, FaceArea.Brows, FaceArea.Mouth, FaceArea.Cheeks, FaceArea.Jaw, FaceArea.Nose };

    private static readonly Recipe[] Recipes =
    {
        new("hint of a smile", new[] { ("smile", 1f) }, new[] { FaceArea.Mouth, FaceArea.Cheeks, FaceArea.Lids }, 0.12f, 0.25f, 1.5f, 4f, 3f),
        new("soft smile", new[] { ("happysmile", 1f) }, new[] { FaceArea.Mouth, FaceArea.Cheeks, FaceArea.Lids }, 0.1f, 0.2f, 1.5f, 3.5f, 1.5f),
        new("lips press", new[] { ("f_umm", 1f) }, new[] { FaceArea.Mouth, FaceArea.Jaw }, 0.15f, 0.3f, 0.8f, 2f, 1.5f),
        new("mouth rests open", new[] { ("lip_nor1", 1f) }, new[] { FaceArea.Mouth, FaceArea.Jaw }, 0.12f, 0.25f, 1.5f, 4f, 1.5f),
        new("brows lift", new[] { ("surprised", 1f) }, new[] { FaceArea.Brows, FaceArea.Lids }, 0.12f, 0.28f, 0.6f, 1.5f, 1.5f),
        new("inner brows", new[] { ("worry", 1f) }, new[] { FaceArea.Brows }, 0.12f, 0.25f, 1f, 2.5f, 1f),
        new("thinking", new[] { ("doubtful", 0.6f), ("f_umm", 0.4f) }, new[] { FaceArea.Brows, FaceArea.Mouth }, 0.12f, 0.25f, 1f, 2.5f, 1f),
        new("lids relax", new[] { ("blink1", 1f) }, new[] { FaceArea.Lids }, 0.12f, 0.25f, 2f, 5f, 2f),
        new("cheeks lift", new[] { ("happysmile", 1f) }, new[] { FaceArea.Cheeks }, 0.15f, 0.3f, 1f, 2.5f, 0.8f),
        new("nose", new[] { ("spewing", 1f) }, new[] { FaceArea.Nose }, 0.2f, 0.4f, 0.4f, 1f, 0.3f),
        new("smirk", new[] { ("wrysmile_cl", 1f) }, new[] { FaceArea.Mouth, FaceArea.Cheeks }, 0.12f, 0.25f, 1f, 2.5f, 0.8f, OneSided: true),
    };

    private static readonly Recipe Noticed = Recipes[4];   // (brows lift: someone new caught the eye)
    private static readonly Recipe Warm = new("warm", new[] { ("smile", 1f) }, new[] { FaceArea.Mouth, FaceArea.Cheeks }, 0.08f, 0.08f, 0, 0, 0);

    private sealed class Moment
    {
        public required Recipe Recipe;
        public float Peak, Attack, Hold, Release, T;
        public float Value => this.T < this.Attack ? Smooth(this.T / this.Attack)
            : this.T < this.Attack + this.Hold ? 1f
            : 1f - Smooth((this.T - this.Attack - this.Hold) / this.Release);
        public bool Done => this.T >= this.Attack + this.Hold + this.Release;
    }

    private readonly List<Moment> moments = new();
    private readonly Random random;
    private float nextIn = 2f;
    private float free = 1f;          // (1: the game isn't making a face - 0: it is, we stay out of it)
    private float quietFor;
    private float calm = float.NaN;   // (the lowest the game's face has been from neutral lately - its own resting offset)
    private float warm;
    private ulong lastWatching;

    public string Last { get; private set; } = "-";
    public bool GameBusy { get; private set; }

    public FaceLife(int seed) => this.random = new Random(seed);

    private static float Smooth(float x) { x = Math.Clamp(x, 0f, 1f); return x * x * (3f - 2f * x); }
    private float Rand(float a, float b) => a + ((float)this.random.NextDouble() * (b - a));

    public static float AreaWeight(Configuration c, FaceArea area) => area switch
    {
        FaceArea.Lids => c.FaceLids,
        FaceArea.Brows => c.FaceBrows,
        FaceArea.Mouth => c.FaceMouth,
        FaceArea.Cheeks => MathF.Max(c.FaceCheeks, c.FaceMouth * 0.5f),   // (a smile lifts the cheeks a little whatever)
        FaceArea.Jaw => c.FaceJaw,
        _ => c.FaceNose,
    };

    /// <summary>A frame on: moments start and end; the game's own face (its strength from neutral) keeps us out of the way.</summary>
    public void Step(float dt, Configuration c, FaceEntry face, ulong watching, bool locked, float gameScore)
    {
        // (the game making a face - an emote, talking, another plugin: we fade straight out, back only once it's been calm a moment)
        if (!float.IsFinite(this.calm) || gameScore < this.calm)
            this.calm = gameScore;
        else
            this.calm = MathF.Min(this.calm + (dt * 2f), gameScore);
        var busy = gameScore - this.calm > MathF.Max(face.Typical * 0.15f, 12f);
        this.GameBusy = busy;
        this.quietFor = busy ? 0f : this.quietFor + dt;
        var wantFree = this.quietFor > 0.4f ? 1f : 0f;
        this.free += (wantFree - this.free) * (1f - MathF.Exp(-dt * (wantFree < this.free ? 12f : 2f)));

        var lively = Math.Clamp(c.FaceAmount, 0f, 1f);
        foreach (var m in this.moments)
            m.T += dt;
        this.moments.RemoveAll(m => m.Done);

        // someone new caught the eye: often, brows lift a little
        if (watching != 0 && watching != this.lastWatching && c.FaceBrows > 0f && this.random.NextDouble() < 0.5)
            this.Start(Noticed, lively);
        this.lastWatching = watching;
        // looking at your target: a little warmer, while it lasts
        this.warm += ((locked ? 1f : 0f) - this.warm) * (1f - MathF.Exp(-dt * 1.5f));

        this.nextIn -= dt;
        if (this.nextIn > 0f || lively <= 0f)
            return;
        this.nextIn = (10f + ((1.6f - 10f) * lively)) * Rand(0.6f, 1.4f);
        if (this.moments.Count >= 2)
            return;
        // (a moment picked by how lively its areas are set)
        var total = 0f;
        var chances = new float[Recipes.Length];
        for (var i = 0; i < Recipes.Length; i++)
        {
            var r = Recipes[i];
            if (r.OneSided && !c.FaceOneSided)
                continue;
            if (!HasShapes(face, r))
                continue;
            var most = 0f;
            foreach (var a in r.Areas)
                most = MathF.Max(most, AreaWeight(c, a));
            chances[i] = r.Chance * most;
            total += chances[i];
        }

        if (total <= 0f)
            return;
        var pick = Rand(0f, total);
        for (var i = 0; i < Recipes.Length; i++)
        {
            pick -= chances[i];
            if (pick > 0f || chances[i] <= 0f)
                continue;
            this.Start(Recipes[i], lively);
            break;
        }
    }

    private static bool HasShapes(FaceEntry face, Recipe r)
    {
        foreach (var (s, _) in r.Shapes)
            if (!face.Shapes.ContainsKey(s))
                return false;
        return true;
    }

    private void Start(Recipe r, float lively)
    {
        this.moments.Add(new Moment
        {
            Recipe = r,
            Peak = Rand(r.Least, r.Most),
            Attack = Rand(0.35f, 0.8f),
            Hold = Rand(r.HoldLeast, r.HoldMost) * (1.2f - (lively * 0.4f)),
            Release = Rand(0.6f, 1.3f),
        });
        this.Last = r.Name;
    }

    /// <summary>
    /// This frame's change from the game's face, bone by bone (the table's bones): what the moments add up to, in each
    /// area as much as its slider - mirrored left to right. False: nothing to add.
    /// </summary>
    public bool Blend(Configuration c, FaceEntry face, Vector3[] moves, Quaternion[] turns, bool[] any, HashSet<FaceArea>? leftAlone = null)
    {
        Array.Clear(moves);
        Array.Fill(turns, Quaternion.Identity);
        Array.Clear(any);
        var overall = Math.Clamp(c.FaceAmount, 0f, 1f) * 1.4f * this.free;
        if (overall <= 0.001f)
            return false;
        var some = false;
        void Add(Recipe r, float amount)
        {
            if (amount <= 0.0005f)
                return;
            foreach (var (shapeName, shapeWeight) in r.Shapes)
            {
                if (!face.Shapes.TryGetValue(shapeName, out var shape))
                    continue;
                for (var k = 0; k < shape.Bones.Length; k++)
                {
                    var bone = shape.Bones[k];
                    var area = face.Areas[bone];
                    if (Array.IndexOf(r.Areas, area) < 0 || (leftAlone != null && leftAlone.Contains(area)))
                        continue;
                    var w = Math.Min(amount * shapeWeight * AreaWeight(c, area) * 1.6f * (face.Lalafell ? 0.6f : 1f), face.Lalafell ? 0.35f : 0.6f);
                    if (w <= 0f)
                        continue;
                    moves[bone] += shape.Moves[k] * w;
                    turns[bone] = Quaternion.Normalize(Quaternion.Slerp(Quaternion.Identity, shape.Turns[k], w) * turns[bone]);
                    any[bone] = true;
                    some = true;
                }
            }
        }

        foreach (var m in this.moments)
            Add(m.Recipe, m.Value * m.Peak * overall);
        Add(Warm, this.warm * Warm.Least * overall);
        if (!some)
            return false;

        // left and right the same, mirrored (the one-sided moments allowed: as they are)
        if (!c.FaceOneSided)
        {
            for (var b = 0; b < face.Bones.Length; b++)
            {
                var p = face.Partner[b];
                if (p < 0 || p < b || !(any[b] || any[p]))
                    continue;
                var f = face.MirrorFlip[b];
                var mid = (moves[b] + (moves[p] * f)) * 0.5f;
                var midTurn = Quaternion.Normalize(Quaternion.Slerp(turns[b], Mirror(turns[p], f), 0.5f));
                moves[b] = mid;
                moves[p] = mid * f;
                turns[b] = midTurn;
                turns[p] = Mirror(midTurn, f);
                any[b] = any[p] = true;
            }
        }

        // hard limits, bone by bone: never past a share of the furthest that bone goes in the face's own expressions,
        // nor past a fixed most - both much tighter on a Lalafell face (small, and bent too far easily). Both sides of a
        // pair have the same range: still mirrored after.
        var share = face.Lalafell ? 0.2f : 0.4f;
        var hardDegrees = face.Lalafell ? 6f : 14f;
        var hardMetres = face.Lalafell ? 0.003f : 0.008f;
        for (var b = 0; b < face.Bones.Length; b++)
        {
            if (!any[b])
                continue;
            var mostDegrees = MathF.Min(face.MostDegrees[b] * share, hardDegrees);
            var mostMetres = MathF.Min(face.MostMetres[b] * share, hardMetres);
            var degrees = 2f * MathF.Acos(Math.Clamp(MathF.Abs(turns[b].W), 0f, 1f)) * 180f / MathF.PI;
            if (degrees > mostDegrees)
                turns[b] = mostDegrees <= 0.01f ? Quaternion.Identity : Quaternion.Normalize(Quaternion.Slerp(Quaternion.Identity, turns[b], mostDegrees / degrees));
            var metres = moves[b].Length();
            if (metres > mostMetres)
                moves[b] = mostMetres <= 1e-6f ? Vector3.Zero : moves[b] * (mostMetres / metres);
        }

        return true;
    }

    /// <summary>A turn seen from the other side: its axis flips the way positions do, signed by whether that's a mirror.</summary>
    private static Quaternion Mirror(Quaternion q, Vector3 f)
    {
        var det = f.X * f.Y * f.Z;
        return new Quaternion(det * f.X * q.X, det * f.Y * q.Y, det * f.Z * q.Z, q.W);
    }
}
