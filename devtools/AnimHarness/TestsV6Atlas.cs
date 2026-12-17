using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using Pickles_Playlist_Editor.Utils.Avfx;
using Pickles_Playlist_Editor.Utils.Tex;

namespace AnimHarness;

internal static partial class Program
{
    private const string V6Street = @"street\street_01.avfx";

    private static void RegisterV6Atlas()
    {
        Add("V6Probe_WritesProbeMod", "v6probe AC-v6-screen-atlas-1", V6ProbeWritesProbeMod);
        Add("V6Probe_NeverWritesV6Mod", "v6probe AC-v6-screen-atlas-2", V6ProbeNeverWritesV6Mod);
        Add("V6Probe_UsesPristineForHiddenFeed", "v6probe AC-v6-screen-atlas-2 EDGE-v6-screen-atlas-18", V6ProbeUsesPristine);
        Add("V6Probe_ResolvesActiveEffects", "v6probe AC-v6-screen-atlas-1", V6ProbeResolves);
        Add("V6Probe_Option7Refusals", "v6probe EDGE-v6-screen-atlas-25", V6ProbeOption7Refusals);
    }

    private static string V6Root => V6AtlasProbe.DefaultV6;

    private static void RequireV6()
    {
        if (!Directory.Exists(V6Root)) throw new SkipException("the V6.45 mod is not installed here");
    }

    private static string V6Temp() => Path.Combine(Path.GetTempPath(), "AnimHarness", "v6probe-" + Guid.NewGuid().ToString("N")[..8]);

    private static (string Desk, string Display) V6Relatives()
    {
        var meta = JObject.Parse(File.ReadAllText(Path.Combine(V6Root, "meta.json")));
        string Find(string gamePath) => meta["Groups"]!.OfType<JObject>().SelectMany(g => g["Options"]!.OfType<JObject>())
            .Select(o => (string?)o["Files"]?[gamePath]).First(r => r != null)!;
        return (Find(V6AtlasProbe.Desk), Find(V6AtlasProbe.Display));
    }

    private static V6AtlasProbe.Options V6Options(string output, string? backup = null)
    {
        var (desk, display) = V6Relatives();
        return new V6AtlasProbe.Options(output, V6Root, null,
            backup ?? Path.Combine(Fixtures.AppBackups, "textures", Path.GetFileName(V6Root), "laptop-feed"), null, desk, display, V6Street);
    }

    private static void V6ProbeWritesProbeMod()
    {
        RequireV6();
        string output = V6Temp();
        try
        {
            var o = V6Options(output);
            Check(V6AtlasProbe.Write(o, TextWriter.Null) == 0, "the probe writes");
            var group = JObject.Parse(File.ReadAllText(Path.Combine(output, "group_001_probe.json")));
            var options = group["Options"]!.OfType<JObject>().ToList();
            var names = options.Select(x => ((string)x["Name"]!).Split(' ')[0]).ToList();
            Check(names.SequenceEqual(new[] { "0", "1", "1p", "2a", "2b", "2c", "2d", "3", "3b", "4", "6", "7" }),
                "options 0-7 without 5: " + string.Join(",", names));
            Check(File.Exists(Path.Combine(output, V6AtlasProbe.Marker)), "the marker is written");

            foreach (var option in options.Skip(1))
            {
                var files = (JObject)option["Files"]!;
                foreach (string slot in new[] { V6AtlasProbe.Desk, V6AtlasProbe.Display, V6AtlasProbe.Street })
                    Check(files[slot] != null, $"{option["Name"]} maps {slot}");
                Check(files.Properties().All(p => p.Name.StartsWith("vfx/pickles") || p.Name.StartsWith(V6AtlasProbe.Prefix)),
                    $"{option["Name"]} maps only effects and probe textures");
            }

            // Option 3: same particles, one more texture per animated surface.
            var three = (JObject)options[7]["Files"]!;
            foreach (var (slot, rel, added) in new[] { (V6AtlasProbe.Desk, o.DeskRel!, 1), (V6AtlasProbe.Display, o.DisplayRel!, 1), (V6AtlasProbe.Street, o.StreetRel!, 2) })
            {
                var shipped = AvfxChunk.Parse(V6AtlasProbe.ShippedBytes(o, rel));
                var built = AvfxChunk.Parse(File.ReadAllBytes(Path.Combine(output, (string)three[slot]!)));
                Check(built.All("Ptcl").Count() == shipped.All("Ptcl").Count(), $"option 3 {slot} keeps its particles");
                Check(built.All("Tex").Count() == shipped.All("Tex").Count() + added, $"option 3 {slot} gains {added} texture(s)");
            }

            // 2a-2d: each laptop feed's Scr equals its map's value for cell 5.
            var tier = AtlasGrids.For(AtlasGrids.Laptop, 28)!;
            for (int v = 0; v < 4; v++)
            {
                var street = AvfxChunk.Parse(File.ReadAllBytes(Path.Combine(output, (string)options[3 + v]["Files"]![V6AtlasProbe.Street]!)));
                var shipped = V6AtlasProbe.ShippedBytes(o, o.StreetRel!);
                int feed = AvfxLaptopFeed.FeedQuads(shipped, p => !p.EndsWith("black_laptop.atex")).Single();
                var particle = street.All("Ptcl").ElementAt(feed);
                var bounds = AvfxUvSteps.ModelUvBounds(street, particle)!.Value;
                var layer = new AtlasLayer("", tier, Fixtures.Timeline(6));
                var (_, scr) = AvfxUvSteps.Steps(layer, bounds.U0, bounds.U1, V6AtlasProbe.CellMaps[v].U, horizontal: true);
                float written = ScrX(particle)[0].Value;
                Check(Math.Abs(written - scr[5]) < 1e-6, $"2{(char)('a' + v)} Scr X {written} = cell 5 {scr[5]}");
            }

            // 3 steps on type-2 keys; 3b holds each frame on paired type-1 keys.
            var stepped = ScrX(FeedParticle(output, options[7], o));
            var paired = ScrX(FeedParticle(output, options[8], o));
            Check(stepped.Take(stepped.Count - 1).All(k => k.Type == 2), "option 3 uses step keys");
            Check(paired.All(k => k.Type == 1) && paired.Count > stepped.Count, "option 3b uses paired keys");
        }
        finally { try { Directory.Delete(output, true); } catch { } }
    }

    private static AvfxChunk FeedParticle(string output, JObject option, V6AtlasProbe.Options o)
    {
        var street = AvfxChunk.Parse(File.ReadAllBytes(Path.Combine(output, (string)option["Files"]![V6AtlasProbe.Street]!)));
        int feed = AvfxLaptopFeed.FeedQuads(V6AtlasProbe.ShippedBytes(o, o.StreetRel!), p => !p.EndsWith("black_laptop.atex")).Single();
        return street.All("Ptcl").ElementAt(feed);
    }

    private static List<(int Time, int Type, float Value)> ScrX(AvfxChunk particle)
    {
        var scr = AvfxUvSteps.ReadUvSt(particle.Child("UvSt")!.Data!).Single(c => c.Name == "Scr");
        var keys = scr.Child("X")!.Child("Keys")!.Data!;
        return Enumerable.Range(0, keys.Length / 16).Select(i => ((int)BitConverter.ToUInt16(keys, i * 16),
            (int)BitConverter.ToUInt16(keys, i * 16 + 2), BitConverter.ToSingle(keys, i * 16 + 12))).ToList();
    }

    private static Dictionary<string, string> HashTree(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => f, f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))), StringComparer.OrdinalIgnoreCase);

    private static void V6ProbeNeverWritesV6Mod()
    {
        RequireV6();
        string output = V6Temp();
        try
        {
            var before = HashTree(V6Root);
            Check(V6AtlasProbe.Write(V6Options(output), TextWriter.Null) == 0, "the probe writes");
            var after = HashTree(V6Root);
            Check(before.Count == after.Count && before.All(kv => after.TryGetValue(kv.Key, out var h) && h == kv.Value),
                "every file under the V6 mod is unchanged");
            foreach (var tex in Directory.EnumerateFiles(output, "*.atex", SearchOption.AllDirectories))
            {
                var h = TexHeader.TryRead(File.ReadAllBytes(tex), out _);
                Check(h is { Format: TexFormat.Bc7, Width: 1024, Height: 1024 }, $"{Path.GetFileName(tex)} is BC7 1024x1024");
            }

            string inside = Path.Combine(V6Root, "probe-out-test");
            Check(Refused(() => V6AtlasProbe.Write(V6Options(inside), TextWriter.Null)) && !Directory.Exists(inside),
                "an output folder inside the V6 mod is refused");
        }
        finally { try { Directory.Delete(output, true); } catch { } }
    }

    private static bool Refused(Func<int> run)
    {
        try { run(); return false; }
        catch (V6AtlasProbe.ProbeRefused) { return true; }
    }

    private static void V6ProbeUsesPristine()
    {
        RequireV6();
        string root = V6Temp(), fakeV6 = Path.Combine(root, "v6"), backup = Path.Combine(root, "backup");
        try
        {
            byte[] shipped = V6AtlasProbe.ShippedBytes(V6Options(root), V6Street);
            byte[] hidden = AvfxLaptopFeed.Hide(shipped, p => !p.EndsWith("black_laptop.atex"), out string problem)
                ?? throw new InvalidDataException(problem);
            string original = Convert.ToHexString(SHA256.HashData(shipped)), applied = Convert.ToHexString(SHA256.HashData(hidden));
            Directory.CreateDirectory(Path.Combine(fakeV6, "street"));
            Directory.CreateDirectory(Path.Combine(backup, "pristine"));
            File.WriteAllBytes(Path.Combine(fakeV6, V6Street), hidden);
            File.WriteAllBytes(Path.Combine(backup, "pristine", original + ".avfx"), shipped);
            File.WriteAllText(Path.Combine(backup, "state.json"), new JObject
            {
                ["Files"] = new JArray { new JObject { ["Relative"] = V6Street, ["OriginalSha"] = original, ["AppliedSha"] = applied } },
            }.ToString());
            var o = new V6AtlasProbe.Options(Path.Combine(root, "out"), fakeV6, null, backup, null, null, null, V6Street);

            Check(V6AtlasProbe.ShippedBytes(o, V6Street).AsSpan().SequenceEqual(shipped), "a hidden feed reads as its pristine copy");

            File.WriteAllBytes(Path.Combine(fakeV6, V6Street), hidden.Concat(new byte[4]).ToArray());
            Check(Refused(() => { V6AtlasProbe.ShippedBytes(o, V6Street); return 0; }), "a third hash is refused");

            var marked = shipped.ToArray();
            "ppe_v6_atlas/"u8.CopyTo(marked.AsSpan(marked.Length - 20));
            File.WriteAllBytes(Path.Combine(fakeV6, V6Street), marked);
            Check(Refused(() => { V6AtlasProbe.ShippedBytes(o, V6Street); return 0; }), "an effect already carrying an atlas is refused");
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    private static void V6ProbeResolves()
    {
        string a = Guid.NewGuid().ToString(), b = Guid.NewGuid().ToString(), on = Guid.NewGuid().ToString();
        JObject Group(string name, string type, int priority, JObject? condition, params (string Id, string Name, string? Path, string? Rel)[] options) =>
            new()
            {
                ["Name"] = name, ["Type"] = type, ["Priority"] = priority, ["DefaultSettings"] = 0,
                ["Condition"] = condition,
                ["Options"] = new JArray(options.Select(x => new JObject
                {
                    ["Id"] = x.Id, ["Name"] = x.Name,
                    ["Files"] = x.Path == null ? new JObject() : new JObject { [x.Path] = x.Rel },
                })),
            };
        JObject Setting(string id) => new() { ["Type"] = "Setting", ["Setting"] = id };

        var meta = new JObject
        {
            ["Groups"] = new JArray
            {
                Group("Stage", "Single", 0, null, (a, "A", null, null), (b, "B", null, null)),
                Group("Lights", "Multi", 0, null, (Guid.NewGuid().ToString(), "Low", null, null), (on, "High", null, null)),
                Group("Desk A", "Single", 5, Setting(a), (Guid.NewGuid().ToString(), "Apply", V6AtlasProbe.Desk, "desk_a.avfx")),
                Group("Desk B", "Single", 5, new JObject { ["Type"] = "And", ["Conditions"] = new JArray { Setting(b), Setting(on) } },
                    (Guid.NewGuid().ToString(), "Apply", V6AtlasProbe.Desk, "desk_b.avfx")),
                Group("Display", "Single", 5, new JObject { ["Type"] = "Not", ["Condition"] = Setting(a) },
                    (Guid.NewGuid().ToString(), "Apply", V6AtlasProbe.Display, "display_not_a.avfx")),
            },
        };

        string Resolve(JObject settings, string slot)
        {
            var eval = new V6AtlasProbe.ConditionEvaluator(meta, settings);
            return eval.Winner(slot)?.Relative ?? "none";
        }
        Check(Resolve(new JObject { ["Stage"] = 0 }, V6AtlasProbe.Desk) == "desk_a.avfx", "stage A picks desk A");
        Check(Resolve(new JObject { ["Stage"] = 1, ["Lights"] = 2 }, V6AtlasProbe.Desk) == "desk_b.avfx", "stage B with High picks desk B");
        Check(Resolve(new JObject { ["Stage"] = 1, ["Lights"] = 1 }, V6AtlasProbe.Desk) == "none", "stage B without High has no desk");
        Check(Resolve(new JObject { ["Stage"] = 0 }, V6AtlasProbe.Display) == "none", "Not A hides the display on A");
        Check(Resolve(new JObject { ["Stage"] = 1 }, V6AtlasProbe.Display) == "display_not_a.avfx", "Not A shows the display on B");

        string dir = V6Temp();
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "collection.json"), new JObject
            {
                ["Name"] = "Test", ["Id"] = Guid.NewGuid().ToString(),
                ["Settings"] = new JObject { ["v6"] = new JObject { ["Settings"] = new JObject { ["Stage"] = 1, ["Lights"] = 2 } } },
            }.ToString());
            var o = new V6AtlasProbe.Options(Path.Combine(dir, "out"), Path.Combine(dir, "v6"), null, dir, Path.Combine(dir, "collection.json"),
                "override.avfx", null, null);
            var active = V6AtlasProbe.Resolve(o, meta, TextWriter.Null);
            Check(active.GetValueOrDefault(V6AtlasProbe.Desk) == "override.avfx", "--desk overrides the desk");
            Check(active.GetValueOrDefault(V6AtlasProbe.Display) == "display_not_a.avfx", "the collection file picks the display");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    private static void V6ProbeOption7Refusals()
    {
        RequireV6();
        byte[] street = File.ReadAllBytes(Path.Combine(V6Root, V6Street));
        var rect = V6AtlasProbe.LaptopPicture;
        Check(AvfxLaptopFeed.ScreenRect(street, V6AtlasProbe.LaptopPath, rect, 2048, out string why) != null && why == "H+0.5",
            $"the shipped laptop places the picture under H+0.5 ({why})");
        Check(AvfxLaptopFeed.ScreenRect(street, "vfx/none.atex", rect, 2048, out why) == null && why == AvfxLaptopFeed.NoLaptopParticle,
            "no laptop particle is refused");
        Check(AvfxLaptopFeed.ScreenRect(street, V6AtlasProbe.LaptopPath, new TexRect(0, 0, 2048, 2048), 2048, out why) == null,
            $"a rect spanning several UV islands is refused ({why})");
    }
}
