using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace LivelyEyes;

/// <summary>The face areas the sliders move.</summary>
public enum FaceArea { Lids, Brows, Mouth, Cheeks, Jaw, Nose }

/// <summary>One of a face's own shapes (an expression, a talking mouth, the blink): each bone's change from the neutral face.</summary>
public sealed class FaceShape
{
    public required string Kind;
    public required int[] Bones;          // (into FaceEntry.Bones)
    public required Vector3[] Moves;      // (local, metres)
    public required Quaternion[] Turns;   // (local, from neutral)
}

/// <summary>Everything measured for one face (race + face number) from the game's own animations.</summary>
public sealed class FaceEntry
{
    public required string Key;
    public required string[] Bones;
    public required FaceArea[] Areas;
    public required int[] Partner;                     // (its other side's bone, -1: none)
    public required Vector3[] MirrorFlip;              // (how its position flips to the other side)
    public required Dictionary<int, (Vector3 At, Quaternion Turn)> Neutral;
    public required Dictionary<string, FaceShape> Shapes;
    public required float Typical;                     // (a usual expression's strength - telling when the game makes a face)
    public required float[] MostDegrees;               // (each bone's furthest turn in the face's own expressions)
    public required float[] MostMetres;                // (...and furthest move)
    public required bool Lalafell;                     // (a Lalafell face: small, and easily bent too far - kept much tighter)
}

/// <summary>
/// The table of every race's and face's expressions, measured once with FaceTableGen from the game's own animations
/// and shipped in the plugin (FaceTable.json.gz). Loaded in the background at start.
/// </summary>
public static class FaceTable
{
    private static Dictionary<string, FaceEntry>? faces;
    private static readonly Dictionary<string, FaceEntry?> found = new();
    private static readonly Regex KeyPattern = new(@"c(\d{4})f(\d{4})", RegexOptions.Compiled);

    public static bool Ready => faces != null;
    public static string? Problem { get; private set; }

    public static void LoadInBackground() => Task.Run(() =>
    {
        try
        {
            faces = Load();
            FileLog.Write($"face table: {faces.Count} faces");
        }
        catch (Exception ex)
        {
            Problem = "The face table couldn't be read - the face stays as the game has it.";
            FileLog.Error(ex, "face table");
        }
    });

    public static FaceArea? AreaOf(string name)
    {
        // (the usual rig: j_f_*; a newer one on a few faces: j_* - the same parts, without the f_)
        if (!name.StartsWith("j_", StringComparison.Ordinal) || name is "j_kao" or "j_kubi" or "j_face" or "j_f_face")
            return null;
        if (name.Contains("eye") || name.Contains("bero"))
            return null;
        if (name.Contains("mab") || name.Contains("memoto")) return FaceArea.Lids;
        if (name.Contains("mayu") || name.Contains("miken")) return FaceArea.Brows;
        if (name.Contains("lip") || name.Contains("haguki")) return FaceArea.Mouth;
        if (name.Contains("hoho")) return FaceArea.Cheeks;
        if (name.Contains("ago")) return FaceArea.Jaw;
        if (name.Contains("hana")) return FaceArea.Nose;
        return null;
    }

    /// <summary>
    /// The face for a loaded face skeleton's file (c1401f0002 in its name): that face - or, one without its own
    /// expressions, another face of the same race, of its base clan, then the first there is.
    /// </summary>
    public static FaceEntry? Find(string skeletonFile)
    {
        if (faces == null)
            return null;
        lock (found)
        {
            if (found.TryGetValue(skeletonFile, out var known))
                return known;
            FaceEntry? entry = null;
            var m = KeyPattern.Match(skeletonFile);
            if (m.Success)
            {
                var race = "c" + m.Groups[1].Value;
                var key = race + "f" + m.Groups[2].Value;
                if (!faces.TryGetValue(key, out entry))
                {
                    entry = FirstOf(race) ?? FirstOf(race[..3] + "01") ?? FirstOf("c0101");
                    FileLog.Write($"face table: {key} has no expressions of its own - using {entry?.Key ?? "none"}");
                }
            }

            found[skeletonFile] = entry;
            return entry;
        }
    }

    private static FaceEntry? FirstOf(string race)
    {
        FaceEntry? best = null;
        foreach (var (key, entry) in faces!)
            if (key.StartsWith(race, StringComparison.Ordinal) && (best == null || string.CompareOrdinal(key, best.Key) < 0))
                best = entry;
        return best;
    }

    private static Dictionary<string, FaceEntry> Load()
    {
        using var stream = typeof(FaceTable).Assembly.GetManifestResourceStream("LivelyEyes.FaceTable.json.gz")
            ?? throw new InvalidOperationException("FaceTable.json.gz not in the plugin");
        using var gz = new GZipStream(stream, CompressionMode.Decompress);
        using var doc = JsonDocument.Parse(gz);
        var root = doc.RootElement;
        var mirror = new Dictionary<string, Vector3>();
        foreach (var p in root.GetProperty("Mirror").EnumerateObject())
        {
            var a = p.Value;
            mirror[p.Name] = new Vector3(a[0].GetSingle(), a[1].GetSingle(), a[2].GetSingle());
        }

        var result = new Dictionary<string, FaceEntry>();
        foreach (var f in root.GetProperty("Faces").EnumerateObject())
        {
            var bones = new List<string>();
            foreach (var b in f.Value.GetProperty("B").EnumerateArray())
                bones.Add(b.GetString() ?? string.Empty);
            var names = bones.ToArray();
            var index = new Dictionary<string, int>();
            for (var i = 0; i < names.Length; i++)
                index[names[i]] = i;
            var areas = new FaceArea[names.Length];
            var partner = new int[names.Length];
            var flip = new Vector3[names.Length];
            for (var i = 0; i < names.Length; i++)
            {
                areas[i] = AreaOf(names[i]) ?? FaceArea.Mouth;
                partner[i] = -1;
                flip[i] = new Vector3(1, 1, -1);
                var n = names[i];
                var other = n.EndsWith("_l", StringComparison.Ordinal) ? n[..^2] + "_r" : n.EndsWith("_r", StringComparison.Ordinal) ? n[..^2] + "_l" : null;
                if (other != null && index.TryGetValue(other, out var o))
                    partner[i] = o;
                var left = n.EndsWith("_r", StringComparison.Ordinal) ? other : n;
                if (left != null && mirror.TryGetValue(left, out var m))
                    flip[i] = m;
            }

            var neutral = new Dictionary<int, (Vector3, Quaternion)>();
            foreach (var d in f.Value.GetProperty("N").EnumerateArray())
            {
                var (bone, at, turn) = Row(d);
                neutral[bone] = (at, turn);
            }

            var shapes = new Dictionary<string, FaceShape>();
            foreach (var e in f.Value.GetProperty("E").EnumerateObject())
            {
                var rows = new List<(int, Vector3, Quaternion)>();
                foreach (var d in e.Value.GetProperty("D").EnumerateArray())
                    rows.Add(Row(d));
                shapes[e.Name] = new FaceShape
                {
                    Kind = e.Value.GetProperty("K").GetString() ?? "face",
                    Bones = rows.ConvertAll(r => r.Item1).ToArray(),
                    Moves = rows.ConvertAll(r => r.Item2).ToArray(),
                    Turns = rows.ConvertAll(r => r.Item3).ToArray(),
                };
            }

            var mostDegrees = new float[names.Length];
            var mostMetres = new float[names.Length];
            if (f.Value.TryGetProperty("R", out var ranges))
            {
                var k = 0;
                foreach (var r in ranges.EnumerateArray())
                {
                    if (k >= names.Length)
                        break;
                    mostDegrees[k] = r[0].GetSingle();
                    mostMetres[k] = r[1].GetSingle() / 100f;
                    k++;
                }
            }

            result[f.Name] = new FaceEntry
            {
                MostDegrees = mostDegrees, MostMetres = mostMetres,
                Lalafell = f.Name.StartsWith("c11", StringComparison.Ordinal) || f.Name.StartsWith("c12", StringComparison.Ordinal),
                Key = f.Name, Bones = names, Areas = areas, Partner = partner, MirrorFlip = flip,
                Neutral = neutral, Shapes = shapes, Typical = f.Value.GetProperty("T").GetSingle(),
            };
        }

        return result;
    }

    private static (int Bone, Vector3 At, Quaternion Turn) Row(JsonElement d) =>
        (d[0].GetInt32(),
         new Vector3(d[1].GetSingle(), d[2].GetSingle(), d[3].GetSingle()),
         Quaternion.Normalize(new Quaternion(d[4].GetSingle(), d[5].GetSingle(), d[6].GetSingle(), d[7].GetSingle())));
}
