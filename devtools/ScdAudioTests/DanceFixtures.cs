using System.Text;
using Newtonsoft.Json.Linq;
using Pickles_Playlist_Editor.Utils.Avfx;

namespace ScdAudioTests;

/// <summary>Synthetic .pap / .avfx bytes and Penumbra mod folders for the dance tests.</summary>
internal static class DanceFixtures
{
    /// <summary>A one-animation .pap whose timeline holds the given effect entries (C012 or C173).</summary>
    public static byte[] SyntheticPap(short modelId, params (string Magic, string Path)[] effects)
    {
        var pap = new List<byte>();
        pap.AddRange(Encoding.ASCII.GetBytes("pap "));
        pap.AddRange(BitConverter.GetBytes(0x00020001));
        pap.AddRange(BitConverter.GetBytes((short)1));
        pap.AddRange(BitConverter.GetBytes(modelId));
        pap.Add(0); pap.Add(0);
        int info = 0x1A, havok = info + 40;
        pap.AddRange(BitConverter.GetBytes(info));
        pap.AddRange(BitConverter.GetBytes(havok));
        pap.AddRange(BitConverter.GetBytes(havok));
        var name = new byte[40];
        Encoding.ASCII.GetBytes("cbem_dance_male_2lp").CopyTo(name, 0);
        pap.AddRange(name);
        pap.AddRange(Tmb(effects));
        return pap.ToArray();
    }

    /// <summary>A TMLB holding only effect entries, each string pointing into a pool after them.</summary>
    public static byte[] Tmb(params (string Magic, string Path)[] effects)
    {
        int entriesEnd = 12 + effects.Sum(e => e.Magic == "C012" ? 72 : 68);
        var pool = new List<byte>();
        var entries = new List<byte>();
        short id = 1;
        foreach (var (magic, path) in effects)
        {
            int size = magic == "C012" ? 72 : 68;
            int at = 12 + entries.Count;
            var entry = new byte[size];
            Encoding.ASCII.GetBytes(magic).CopyTo(entry, 0);
            BitConverter.GetBytes(size).CopyTo(entry, 4);
            BitConverter.GetBytes(id++).CopyTo(entry, 8);
            int body = at + 8;
            int target = entriesEnd + pool.Count;
            BitConverter.GetBytes(target - body).CopyTo(entry, 8 + 12);
            if (magic == "C012")
                foreach (int field in new[] { 24, 32, 40, 48 })
                    BitConverter.GetBytes(target - body).CopyTo(entry, 8 + field);
            entries.AddRange(entry);
            pool.AddRange(Encoding.ASCII.GetBytes(path));
            pool.Add(0);
            while (pool.Count % 4 != 0) pool.Add(0);
        }
        var tmb = new List<byte>();
        tmb.AddRange(Encoding.ASCII.GetBytes("TMLB"));
        tmb.AddRange(BitConverter.GetBytes(12 + entries.Count + pool.Count));
        tmb.AddRange(BitConverter.GetBytes(effects.Length));
        tmb.AddRange(entries);
        tmb.AddRange(pool);
        return tmb.ToArray();
    }

    /// <summary>
    /// An AVFX with Tex chunks, extra path strings in a leaf, and optionally a sound. <paramref name="sound"/> is a
    /// top-level SdNm with no SdNo, which can't be stripped; <paramref name="emitters"/> are real Emit containers.
    /// </summary>
    public static byte[] Avfx(IEnumerable<string>? tex = null, IEnumerable<string>? raw = null, string? sound = null,
        IEnumerable<AvfxChunk>? emitters = null)
    {
        var children = new List<AvfxChunk> { AvfxChunk.Leaf("Ver", BitConverter.GetBytes(0x20110913)) };
        foreach (string t in tex ?? Array.Empty<string>()) children.Add(AvfxChunk.Leaf("Tex", AvfxChunk.TextBytes(t)));
        foreach (string r in raw ?? Array.Empty<string>()) children.Add(AvfxChunk.Leaf("Modl", AvfxChunk.TextBytes(r)));
        if (sound != null) children.Add(AvfxChunk.Leaf("SdNm", AvfxChunk.TextBytes(sound)));
        children.AddRange(emitters ?? Array.Empty<AvfxChunk>());
        return AvfxChunk.Container("AVFX", children).ToBytes();
    }

    /// <summary>An emitter: a sound name if given, then SdNo if <paramref name="soundNo"/> is set.</summary>
    public static AvfxChunk Emitter(string? sound = null, int? soundNo = 0, params AvfxChunk[] extra)
    {
        var children = new List<AvfxChunk> { AvfxChunk.Leaf("EVT", BitConverter.GetBytes(1)) };
        children.AddRange(extra);
        if (sound != null) children.Add(AvfxChunk.Leaf("SdNm", AvfxChunk.TextBytes(sound)));
        if (soundNo != null) children.Add(AvfxChunk.Leaf("SdNo", BitConverter.GetBytes(soundNo.Value)));
        return AvfxChunk.Container("Emit", children);
    }

    /// <summary>A strippable loud effect: one emitter requesting a sound, one silent.</summary>
    public static byte[] LoudAvfx(string sound = "sound/ocn/firedance.scd", IEnumerable<string>? raw = null) =>
        Avfx(raw: raw, emitters: new[] { Emitter(sound), Emitter(soundNo: -1) });

    /// <summary>
    /// A v4 mod folder: DefaultData plus groups of options. Each file entry is (game path, relative, bytes);
    /// bytes null means listed but not written.
    /// </summary>
    public static string WriteMod(string root, (string Game, string Rel, byte[]? Bytes)[]? defaultData,
        params (string Group, string Option, (string Game, string Rel, byte[]? Bytes)[] Files)[] options)
    {
        Directory.CreateDirectory(root);
        JObject Files(IEnumerable<(string Game, string Rel, byte[]? Bytes)> files)
        {
            var o = new JObject();
            foreach (var (game, rel, bytes) in files)
            {
                o[game] = rel;
                if (bytes == null) continue;
                string full = Path.Combine(root, rel.Replace('/', '\\'));
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllBytes(full, bytes);
            }
            return o;
        }
        var groups = new JArray();
        foreach (var byGroup in options.GroupBy(o => o.Group))
            groups.Add(new JObject
            {
                ["Name"] = byGroup.Key,
                ["Type"] = "Single",
                ["Options"] = new JArray(byGroup.Select(o => new JObject
                {
                    ["Id"] = Guid.NewGuid().ToString(),
                    ["Name"] = o.Option,
                    ["Files"] = Files(o.Files),
                })),
            });
        var meta = new JObject
        {
            ["FileVersion"] = 4,
            ["Name"] = Path.GetFileName(root),
            ["DefaultData"] = new JObject { ["Files"] = Files(defaultData ?? Array.Empty<(string, string, byte[]?)>()) },
            ["Groups"] = groups,
        };
        File.WriteAllText(Path.Combine(root, "meta.json"), meta.ToString());
        return root;
    }
}
