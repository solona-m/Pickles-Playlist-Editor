using System.Text;
using Newtonsoft.Json.Linq;
using Pickles_Playlist_Editor.Utils;
using Pickles_Playlist_Editor.Utils.Tmb;

namespace ScdAudioTests;

/// <summary>One item of a synthetic track.</summary>
internal sealed record WingItem(string Magic, string Path = "", float Seed = 1)
{
    public static implicit operator WingItem(string effect) => new("C012", effect);
}

/// <summary>Canonical timelines with a real actor, tracks and pools, and a small mod with shared wings.</summary>
internal static class DanceWingFixtures
{
    public const string Wing = "vfx/pickles18.avfx";
    public const string Scroller = "vfx/pickles20.avfx";
    public static readonly string[] Dj = { "vfx/a1.avfx", "vfx/a2.avfx", "vfx/a3.avfx", "vfx/pickles17.avfx", "vfx/pickles19.avfx", Scroller };
    public static HashSet<string> DjSet() => new(Dj, StringComparer.OrdinalIgnoreCase);

    public static string Loop(string race) => $"chara/human/{race}/animation/a0001/bt_common/emote/dance_male_loop.pap";
    public static string Start(string race) => $"chara/human/{race}/animation/a0001/bt_common/emote/dance_male_start.pap";

    public static WingItem[] Anim => new WingItem[] { new("C009", "cbem_custom") };
    public static WingItem[][] Block => new[] { new WingItem[] { Dj[0], Dj[1], Dj[2] }, new WingItem[] { Dj[3], Dj[4], Dj[5] } };
    /// <summary>The block as V6.587 had it: wings inside the last track.</summary>
    public static WingItem[][] OldBlock(string wing = Wing) =>
        new[] { Block[0], new WingItem[] { Dj[3], new("C012", wing, 9), Dj[4], Dj[5] } };

    public static byte[] Clean() => Tmb(Block.Prepend(Anim).ToArray());
    public static byte[] Old() => Tmb(OldBlock().Prepend(Anim).ToArray());

    private static readonly Dictionary<string, (int Size, int Path)> Shapes = new()
    {
        ["C009"] = (24, 12), ["C010"] = (40, 24), ["C012"] = (72, 12), ["C063"] = (32, 12), ["C173"] = (68, 12), ["C042"] = (20, -1),
    };

    public static byte[] Tmb(params WingItem[][] tracks)
    {
        var entries = new List<byte[]>();
        var fixups = new List<(int Entry, int Field, int Section, byte[] Data)>();
        short id = 1;
        byte[] Entry(string magic, int size, bool hasId = true)
        {
            var e = new byte[size];
            Encoding.ASCII.GetBytes(magic).CopyTo(e, 0);
            BitConverter.GetBytes(size).CopyTo(e, 4);
            if (hasId) BitConverter.GetBytes(id++).CopyTo(e, 8);
            entries.Add(e);
            return e;
        }
        void List(byte[] e, int field, int count, IEnumerable<short> ids)
        {
            BitConverter.GetBytes(ids.Count()).CopyTo(e, 8 + count);
            fixups.Add((entries.IndexOf(e), field, 1, ids.SelectMany(BitConverter.GetBytes).ToArray()));
        }

        BitConverter.GetBytes((short)180).CopyTo(Entry("TMDH", 16), 12);
        var tmpp = Entry("TMPP", 12, hasId: false);
        fixups.Add((entries.IndexOf(tmpp), 0, 2, Encoding.Latin1.GetBytes("face\0")));
        var tmal = Entry("TMAL", 16, hasId: false);
        short actor = id;
        var tmac = Entry("TMAC", 28);
        List(tmal, 0, 4, new[] { actor });
        var trackIds = tracks.Select((_, i) => (short)(id + i)).ToArray();
        List(tmac, 12, 16, trackIds);
        short item = (short)(id + tracks.Length);
        foreach (var track in tracks)
        {
            List(Entry("TMTR", 24), 4, 8, track.Select((_, i) => (short)(item + i)).ToArray());
            item += (short)track.Length;
        }
        foreach (var it in tracks.SelectMany(t => t))
        {
            var (size, path) = Shapes[it.Magic];
            var e = Entry(it.Magic, size);
            if (path < 0) { BitConverter.GetBytes(0x01020304).CopyTo(e, 16); continue; }
            int at = entries.IndexOf(e);
            if (it.Magic == "C012")
                for (int f = 0; f < 4; f++)
                {
                    BitConverter.GetBytes(3).CopyTo(e, 8 + 28 + f * 8);
                    fixups.Add((at, 24 + f * 8, 0, Enumerable.Range(0, 3).SelectMany(n => BitConverter.GetBytes(it.Seed + f + n / 10f)).ToArray()));
                }
            fixups.Add((at, path, 2, Encoding.Latin1.GetBytes(it.Path + "\0")));
        }

        var starts = new List<int>();
        int cursor = 12;
        foreach (var e in entries) { starts.Add(cursor); cursor += e.Length; }
        var pool = new List<byte>();
        var strings = new Dictionary<string, int>();
        foreach (var (entry, field, section, data) in fixups.OrderBy(f => f.Section))
        {
            int target = cursor + pool.Count;
            if (section == 2 && !strings.TryAdd(Convert.ToHexString(data), target)) target = strings[Convert.ToHexString(data)];
            else pool.AddRange(data);
            BitConverter.GetBytes(target - starts[entry] - 8).CopyTo(entries[entry], 8 + field);
        }
        return Encoding.ASCII.GetBytes("TMLB").Concat(BitConverter.GetBytes(cursor + pool.Count)).Concat(BitConverter.GetBytes(entries.Count))
            .Concat(entries.SelectMany(e => e)).Concat(pool).ToArray();
    }

    public static byte[] Pap(byte[] timeline)
    {
        byte[] pap = DanceFixtures.SyntheticPap(101);
        return PapFile.Parse(pap).WithTimeline(timeline);
    }

    public static int Count(byte[] timeline, string path) => DancePap_Paths(timeline).Count(p => p.Equals(path, StringComparison.OrdinalIgnoreCase));

    public static List<string> DancePap_Paths(byte[] timeline)
    {
        var layout = TmbBinary.Walk(timeline);
        return layout.Entries.Where(e => TmbTrackBundle.IsEffectEntry(e.Magic))
            .Select(e => TmbBinary.ResolveString(layout, e, e.Fields[0])).ToList();
    }

    public static byte[] TimelineOf(string path) => PapFile.Parse(File.ReadAllBytes(path)).GetTimeline();

    public static TmbTrackBundle Bundle()
    {
        var layout = TmbBinary.Walk(Clean());
        return TmbTrackBundle.Extract(layout, TmbTrackBundle.FindDjTracks(layout, DjSet()));
    }

    // ---- a mod with 2x2x2 wing fits ----

    public static readonly Guid[] Heights = { G(1), G(2) }, Depths = { G(3), G(4) }, Scales = { G(5), G(6) };
    private static Guid G(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    /// <summary>A V6.588-like mod; <paramref name="dances"/> are the option files (game path, relative, bytes).</summary>
    public static JObject WriteMod(string root, Action<JObject>? edit = null,
        params (string Name, (string Game, string Rel, byte[]? Bytes)[] Files)[] dances)
    {
        Directory.CreateDirectory(Path.Combine(root, "fit"));
        void Put(string rel, byte[]? bytes)
        {
            if (bytes == null || rel.Contains("..")) return;
            string full = Path.Combine(root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, bytes);
        }
        JObject Option(Guid id, string name, params (string, string)[] files) => new()
        {
            ["Name"] = name, ["Id"] = id.ToString(), ["Files"] = new JObject(files.Select(f => new JProperty(f.Item1, f.Item2))),
        };
        JObject Group(Guid id, string name, params JObject[] options) => new()
        {
            ["Name"] = name, ["Id"] = id.ToString(), ["Type"] = "Single", ["DefaultSettings"] = 0, ["Options"] = new JArray(options),
        };
        JObject Setting(Guid id) => new() { ["Type"] = "Setting", ["Setting"] = id.ToString() };
        JObject Not(Guid id) => new() { ["Type"] = "Not", ["Condition"] = Setting(id) };

        var danceGroup = Group(new Guid("3bb6e0a6-9c63-512f-9079-2cda8bcf36b1"), "V5 Dances");
        foreach (var (name, files) in dances)
        {
            ((JArray)danceGroup["Options"]!).Add(Option(Guid.NewGuid(), name, files.Select(f => (f.Game, f.Rel)).ToArray()));
            foreach (var f in files) Put(f.Rel, f.Bytes);
        }
        danceGroup["DefaultSettings"] = Math.Max(0, dances.Length - 1);
        Put("wings\\w.avfx", DanceFixtures.Avfx());
        var groups = new JArray(danceGroup,
            Group(DanceWings.WingsGroup, "V6 Wings", Option(DanceWings.WingsOff, "Off"), Option(G(9), "Rainbow", (Wing, "wings\\w.avfx"))),
            Group(DanceWings.HeightGroup, "v6 Wing Height", Heights.Select(h => Option(h, "h")).ToArray()),
            Group(DanceWings.DepthGroup, "v6 Wing Depth", Depths.Select(h => Option(h, "d")).ToArray()),
            Group(DanceWings.ScaleGroup, "v6 Wing Scale", Scales.Select(h => Option(h, "s")).ToArray()));
        foreach (var h in Heights) foreach (var d in Depths) foreach (var s in Scales)
        {
            string rel = $"fit\\{h.ToString()[^1]}{d.ToString()[^1]}{s.ToString()[^1]}.tmb";
            Put(rel, new byte[] { 1 });
            var fit = Group(Guid.NewGuid(), "Wing fit", Option(Guid.NewGuid(), "Apply", (DanceWings.SharedTimeline, rel)));
            fit["Condition"] = new JObject { ["Type"] = "And", ["Conditions"] = new JArray(Not(DanceWings.WingsOff), Setting(h), Setting(d), Setting(s)) };
            groups.Add(fit);
        }
        var meta = new JObject
        {
            ["FileVersion"] = 4, ["Name"] = "Wings", ["Identifier"] = DanceWings.ModIdentifier.ToString(),
            ["DefaultData"] = new JObject { ["Files"] = new JObject(Dj.Select(p => new JProperty(p, "fx\\" + Path.GetFileName(p)))) },
            ["Groups"] = groups,
        };
        foreach (string p in Dj) Put("fx\\" + Path.GetFileName(p), DanceFixtures.Avfx());
        edit?.Invoke(meta);
        File.WriteAllText(Path.Combine(root, "meta.json"), meta.ToString());
        return meta;
    }

    public static JObject GroupOf(JObject meta, Guid id) => meta["Groups"]!.OfType<JObject>().First(g => (string?)g["Id"] == id.ToString());
    public static JObject[] Fits(JObject meta) => meta["Groups"]!.OfType<JObject>().Where(g => (string?)g["Name"] == "Wing fit").ToArray();

    public static DanceGroupRef GroupRef(string root) => new() { ModRoot = root, ModName = Path.GetFileName(root), Format = ModFormat.V4, Name = "V5 Dances" };

    /// <summary>Every file under a folder with its bytes, to prove nothing changed.</summary>
    public static string Snapshot(string root) => string.Join("\n", Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .OrderBy(f => f, StringComparer.Ordinal).Select(f => f + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))));
}
