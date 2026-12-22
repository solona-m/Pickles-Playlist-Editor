using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using Pickles_Playlist_Editor.Utils;
using Pickles_Playlist_Editor.Utils.Avfx;
using Pickles_Playlist_Editor.Utils.Tex;

namespace AnimHarness;

/// <summary>
/// Writes "PPE V6 atlas probe", a Penumbra mod that overrides the user's current V6 stage and booth
/// effects with atlas-stepping variants of the laptop feed and the big screen. Reads the V6 mod,
/// the app's backups and Penumbra's config; writes only the output folder.
/// </summary>
internal static class V6AtlasProbe
{
    public const string Marker = "ppe-v6-probe.txt";
    public const string Prefix = "vfx/ppe_v6_probe/";
    public const string DefaultV6 = @"E:\Penumbradt\DJ Pickles Base DJ Mod for All V6.45";
    public const string Desk = "vfx/pickles22.avfx", Display = "vfx/pickles28.avfx", Street = "vfx/pickles23.avfx";
    public const string LaptopPath = "vfx/dj_display/black_laptop.atex", ScreenPath = "vfx/dj_display/custom_screen.atex";
    public static readonly TexRect LaptopPicture = new(1108, 840, 816, 460);

    public const string DeleteReminder = "Delete this mod folder after the in-game check: it overrides the stage effects above priority 999.";

    private static readonly string[] Slots = { Desk, Display, Street };
    private static readonly Regex Hex64 = new(@"\A[0-9A-Fa-f]{64}\z");

    internal sealed record Options(string Out, string V6, string? Gif, string Backup, string? Collection,
        string? DeskRel, string? DisplayRel, string? StreetRel, string? Penumbra = null);

    private const string FlagHint = " Pass --collection <collection .json>, or --desk/--display/--street with the effects' relative paths.";

    internal sealed record Variant(string Name, string Description);

    public static readonly Variant[] Variants =
    {
        new("0 Off", "The shipped effects."),
        new("1 Grid", "8x8 coordinate grid; Scl 1, Scr 0."),
        new("1p Grid half", "The grid at Scl 0.5."),
        new("2a Cell 5", "Cell 5 under H+0.5, pivot 0."),
        new("2b Cell 5 pivot", "Cell 5 under H+0.5, pivot -0.5."),
        new("2c Cell 5 flipped", "Cell 5 under H+0.5, V flipped."),
        new("2d Cell 5 half", "Cell 5 under 0.5x+0.5."),
        new("3 Step 1 s", "Numbered cells, one per second, step keys."),
        new("3b Step paired", "As 3 with paired keys."),
        new("4 Max frames", "112 laptop and 64 screen frames, 0.1 s each."),
        new("5 Your GIF", "The --gif file."),
        new("6 Laptop RMT 4", "As 3, laptop feed drawn with render mode 4."),
        new("7 Full laptop", "As 3, laptop feed quad stretched to the whole picture."),
    };

    public static readonly V6UvMap[] CellMaps =
    {
        V6UvMap.Pinned,
        new(new(1, 0.5, -0.5), new(1, 0.5, -0.5)),
        new(new(1, 0.5, 0), new(-1, 0.5, 0)),
        new(new(0.5, 0.5, 0), new(0.5, 0.5, 0)),
    };

    public static int Run(string[] args)
    {
        string? Value(string flag) { int i = Array.IndexOf(args, flag); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        string v6 = Value("--v6") ?? DefaultV6;
        var o = new Options(Value("--v6-atlas-probe")!, v6, Value("--gif"),
            Value("--backup") ?? Path.Combine(Fixtures.AppBackups, "textures", Path.GetFileName(v6.TrimEnd('\\', '/')), "laptop-feed"),
            Value("--collection"), Value("--desk"), Value("--display"), Value("--street"));
        try { return Write(o, Console.Out); }
        catch (ProbeRefused ex) { Console.WriteLine("Refusing: " + ex.Message); return 1; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or Newtonsoft.Json.JsonException)
        {
            Console.WriteLine("Refusing: " + ex.Message);
            return 1;
        }
    }

    internal sealed class ProbeRefused(string message) : Exception(message);

    /// <summary>Builds and writes the probe; throws <see cref="ProbeRefused"/> on any refusal.</summary>
    internal static int Write(Options o, TextWriter log)
    {
        if (!Directory.Exists(o.V6)) throw new ProbeRefused($"the V6 mod is not at {o.V6}.");
        string outFull = Path.GetFullPath(o.Out).TrimEnd('\\') + "\\", v6Full = Path.GetFullPath(o.V6).TrimEnd('\\') + "\\";
        if (outFull.StartsWith(v6Full, StringComparison.OrdinalIgnoreCase)) throw new ProbeRefused("the output folder is inside the V6 mod.");
        if (Directory.Exists(o.Out) && Directory.EnumerateFileSystemEntries(o.Out).Any() && !File.Exists(Path.Combine(o.Out, Marker)))
            throw new ProbeRefused($"{o.Out} is not empty and is not a probe folder.");

        var meta = JObject.Parse(File.ReadAllText(Path.Combine(o.V6, "meta.json")));
        var active = Resolve(o, meta, log);
        var read = new List<string> { "meta.json", MappedTexture(meta, LaptopPath), MappedTexture(meta, ScreenPath) };
        read.AddRange(active.Values);
        var hashes = read.Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(r => r, r => Hash(Path.Combine(o.V6, r)));
        foreach (var (rel, hash) in hashes) log.WriteLine($"  {hash[..16]} {rel}");

        var shipped = new Dictionary<string, byte[]>();
        foreach (var (slot, rel) in active) shipped[slot] = ShippedBytes(o, rel);

        byte[] laptopDonor = File.ReadAllBytes(Path.Combine(o.V6, read[1]));
        byte[] screenDonor = File.ReadAllBytes(Path.Combine(o.V6, read[2]));

        var built = BuildAll(o, active, shipped, laptopDonor, screenDonor, meta, log);

        string staging = o.Out.TrimEnd('\\', '/') + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        Directory.CreateDirectory(staging);
        try
        {
            WriteMod(staging, built);
            foreach (var tex in Directory.EnumerateFiles(staging, "*.atex", SearchOption.AllDirectories))
            {
                var h = TexHeader.TryRead(File.ReadAllBytes(tex), out _);
                if (h == null || h.Format != TexFormat.Bc7 || h.Width > 1024 || h.Height > 1024)
                    throw new InvalidDataException($"{Path.GetFileName(tex)} is not a BC7 texture of at most 1024.");
            }
            foreach (var (rel, hash) in hashes)
                if (Hash(Path.Combine(o.V6, rel)) != hash) throw new InvalidDataException($"{rel} changed in the V6 mod while the probe ran.");
            if (Directory.Exists(o.Out)) Directory.Delete(o.Out, true);
            string? parent = Path.GetDirectoryName(Path.GetFullPath(o.Out));
            if (parent != null) Directory.CreateDirectory(parent);
            Directory.Move(staging, o.Out);
        }
        catch
        {
            try { Directory.Delete(staging, true); } catch { }
            throw;
        }

        log.WriteLine($"Wrote {o.Out}");
        log.WriteLine("In Penumbra: enable \"PPE V6 atlas probe\" with priority above 999, set \"v6 Custom Screen\" On,");
        log.WriteLine("pick an option, then leave and re-enter the stage (or re-select the booth) so the effect reloads.");
        log.WriteLine(DeleteReminder);
        return 0;
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    // ---- which effects are live -------------------------------------------------------------------

    internal static Dictionary<string, string> Resolve(Options o, JObject meta, TextWriter log)
    {
        var result = new Dictionary<string, string>();
        foreach (var (slot, rel) in new[] { (Desk, o.DeskRel), (Display, o.DisplayRel), (Street, o.StreetRel) })
            if (rel != null) result[slot] = rel;
        if (result.Count == 3) return result;

        var settings = ReadSettings(o, Path.GetFileName(o.V6.TrimEnd('\\', '/')), log);
        var conditions = new ConditionEvaluator(meta, settings);
        foreach (var slot in Slots.Where(s => !result.ContainsKey(s)))
        {
            var best = conditions.Winner(slot);
            if (best != null) { result[slot] = best.Value.Relative; log.WriteLine($"{slot}: {best.Value.Group} -> {best.Value.Relative}"); }
            else log.WriteLine($"{slot}: not active");
        }
        if (result.Count == 0) throw new ProbeRefused("no V6 desk, display or street effect is active." + FlagHint);
        return result;
    }

    /// <summary>The mod's group settings in the chosen collection; null = every group at its default.</summary>
    private static JObject? ReadSettings(Options o, string modName, TextWriter log)
    {
        string? path = o.Collection;
        string penumbra = o.Penumbra ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XIVLauncher", "pluginConfigs", "Penumbra");
        if (path != null && !File.Exists(path)) throw new ProbeRefused($"the collection file {path} does not exist." + FlagHint);
        if (path == null)
        {
            string activeFile = Path.Combine(penumbra, "active_collections.json");
            if (!File.Exists(activeFile)) { log.WriteLine("No Penumbra config; using every group's default."); return null; }
            var active = JObject.Parse(File.ReadAllText(activeFile));
            string role = "Default", id;
            var individuals = (active["Individuals"] as JArray)?.OfType<JObject>().ToList() ?? new();
            if (individuals.Count == 1 && (string?)individuals[0]["Collection"] is { } own) { role = "individual"; id = own; }
            else if (active["Yourself"]?.Type == JTokenType.String) { role = "Yourself"; id = (string)active["Yourself"]!; }
            else id = (string?)active["Default"] ?? "";
            if (!Guid.TryParse(id, out _)) throw new ProbeRefused("active_collections.json names no collection." + FlagHint);
            path = Path.Combine(penumbra, "collections", id + ".json");
            log.WriteLine($"Collection: the {role} assignment.");
        }

        var seen = new HashSet<string>();
        while (path != null && File.Exists(path))
        {
            var collection = JObject.Parse(File.ReadAllText(path));
            log.WriteLine($"  {(string?)collection["Name"]} ({(string?)collection["Id"]})");
            if (collection["Settings"]?[modName]?["Settings"] is JObject found) return found;
            var parent = (collection["Inheritance"] as JArray)?.Select(t => (string?)t).FirstOrDefault(id => id != null && seen.Add(id));
            path = parent != null && Guid.TryParse(parent, out _) ? Path.Combine(penumbra, "collections", parent + ".json") : null;
        }
        log.WriteLine("The mod has no settings in that collection; using every group's default.");
        return null;
    }

    internal sealed class ConditionEvaluator
    {
        private readonly List<JObject> _groups;
        private readonly JObject? _settings;
        private readonly Dictionary<string, (JObject Group, int Index)> _options = new(StringComparer.OrdinalIgnoreCase);
        private readonly JObject? _default;

        public ConditionEvaluator(JObject meta, JObject? settings)
        {
            _groups = (meta["Groups"] as JArray)?.OfType<JObject>().ToList() ?? new();
            _settings = settings;
            _default = meta["DefaultData"] as JObject;
            foreach (var g in _groups)
            {
                int i = 0;
                foreach (var option in (g["Options"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                {
                    if ((string?)option["Id"] is { } id) _options[id] = (g, i);
                    i++;
                }
            }
        }

        public bool Selected(JObject group, int index)
        {
            long value = _settings?[(string?)group["Name"] ?? ""] is JValue v && v.Type == JTokenType.Integer
                ? v.Value<long>() : group["DefaultSettings"]?.Value<long>() ?? 0;
            return (string?)group["Type"] == "Multi" ? ((value >> index) & 1) == 1 : value == index;
        }

        public bool Holds(JToken? condition)
        {
            if (condition == null || condition.Type == JTokenType.Null) return true;
            var c = (JObject)condition;
            var parts = (c["Conditions"] as JArray)?.Select(Holds).ToList() ?? new List<bool>();
            return (string?)c["Type"] switch
            {
                "And" => parts.All(p => p),
                "Or" => parts.Any(p => p),
                "Not" => !(c["Condition"] != null ? Holds(c["Condition"]) : parts.Any(p => p)),
                "Setting" => _options.TryGetValue((string?)c["Setting"] ?? "", out var at) && Holds(at.Group["Condition"]) && Selected(at.Group, at.Index),
                var other => throw new ProbeRefused($"a condition of type {other} cannot be evaluated." + FlagHint),
            };
        }

        public (string Group, string Relative)? Winner(string gamePath)
        {
            (string, string)? best = null;
            int bestPriority = int.MinValue;
            if (_default?["Files"]?[gamePath] is JValue d) { best = ("DefaultData", (string)d!); }
            foreach (var g in _groups)
            {
                if (!Holds(g["Condition"])) continue;
                int priority = g["Priority"]?.Value<int>() ?? 0;
                int i = 0;
                foreach (var option in (g["Options"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                {
                    if (Selected(g, i) && option["Files"]?[gamePath] is JValue rel && priority >= bestPriority)
                    {
                        best = ($"{(string?)g["Name"]} / {(string?)option["Name"]}", (string)rel!);
                        bestPriority = priority;
                    }
                    i++;
                }
            }
            return best;
        }
    }

    private static string MappedTexture(JObject meta, string gamePath)
    {
        foreach (var g in (meta["Groups"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
            foreach (var option in (g["Options"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                if (option["Files"]?[gamePath] is JValue rel && !((string)rel!).Contains("screen_off", StringComparison.OrdinalIgnoreCase))
                    return (string)rel!;
        throw new ProbeRefused($"the mod maps no file to {gamePath}.");
    }

    // ---- shipped bytes ----------------------------------------------------------------------------

    /// <summary>The effect as shipped: the app's pristine copy when the app has edited it.</summary>
    internal static byte[] ShippedBytes(Options o, string relative)
    {
        string full = Path.Combine(o.V6, relative);
        if (!File.Exists(full)) throw new ProbeRefused($"{relative} is missing from the V6 mod.");
        byte[] current = File.ReadAllBytes(full);
        // An app atlas with no backup record cannot be undone here.
        byte[] Unrecorded() => AvfxLaptopFeed.ContainsLower(current, "ppe_v6_atlas/"u8.ToArray())
            ? throw new ProbeRefused($"{relative} already carries an app atlas; restore it first.") : current;

        string state = Path.Combine(o.Backup, "state.json");
        if (!File.Exists(state)) return Unrecorded();
        var entry = (JObject.Parse(File.ReadAllText(state))["Files"] as JArray)?.OfType<JObject>()
            .FirstOrDefault(e => string.Equals((string?)e["Relative"], relative, StringComparison.OrdinalIgnoreCase));
        if (entry == null) return Unrecorded();

        string original = (string?)entry["OriginalSha"] ?? "", applied = (string?)entry["AppliedSha"] ?? "";
        if (!Hex64.IsMatch(original) || !Hex64.IsMatch(applied)) throw new ProbeRefused($"the backup record for {relative} is damaged.");
        string sha = Convert.ToHexString(SHA256.HashData(current));
        if (sha.Equals(original, StringComparison.OrdinalIgnoreCase)) return Unrecorded();
        if (!sha.Equals(applied, StringComparison.OrdinalIgnoreCase))
            throw new ProbeRefused($"{relative} matches neither its shipped nor its app-edited hash.");
        byte[] pristine = File.ReadAllBytes(Path.Combine(o.Backup, "pristine", original.ToUpperInvariant() + ".avfx"));
        if (!Convert.ToHexString(SHA256.HashData(pristine)).Equals(original, StringComparison.OrdinalIgnoreCase))
            throw new ProbeRefused($"the backup of {relative} is damaged.");
        return pristine;
    }

    // ---- building ---------------------------------------------------------------------------------

    internal sealed record BuiltOption(Variant Variant, Dictionary<string, byte[]> Effects, Dictionary<string, byte[]> Textures);

    private static readonly Func<string, bool> Covered = path => !string.Equals(path, LaptopPath, StringComparison.OrdinalIgnoreCase);

    private static readonly HashSet<string> ScreenPaths = new(StringComparer.OrdinalIgnoreCase) { ScreenPath };

    internal static List<BuiltOption> BuildAll(Options o, Dictionary<string, string> active, Dictionary<string, byte[]> shipped,
        byte[] laptopDonor, byte[] screenDonor, JObject meta, TextWriter log)
    {
        var result = new List<BuiltOption> { new(Variants[0], new(), new()) };
        var laptopTier = AtlasGrids.For(AtlasGrids.Laptop, 28)!;
        var screenTier = AtlasGrids.For(AtlasGrids.Screen, 16)!;
        log.WriteLine($"Grids for 2-3: laptop {Describe(laptopTier)}, screen {Describe(screenTier)}.");

        // 1 / 1p: the whole canvas as a labelled grid, fixed UVs.
        byte[] laptopGrid = Atlas(laptopDonor, new AtlasGrid(8, 8, 128, 128), GridCells(), log);
        byte[] screenGrid = Atlas(screenDonor, new AtlasGrid(8, 8, 128, 128), GridCells(), log);
        foreach (var (variant, scale) in new[] { (Variants[1], 1f), (Variants[2], 0.5f) })
            result.Add(Fixed(variant, shipped, laptopGrid, screenGrid, (_, _) => (scale, scale, 0f, 0f)));

        // 2a-2d: cell 5 of the planned tier under each candidate map.
        byte[] laptopNumbers = Atlas(laptopDonor, laptopTier, Numbered(laptopTier, laptopTier.Capacity), log);
        byte[] screenNumbers = Atlas(screenDonor, screenTier, Numbered(screenTier, screenTier.Capacity), log);
        for (int v = 0; v < CellMaps.Length; v++)
        {
            var map = CellMaps[v];
            result.Add(Fixed(Variants[3 + v], shipped, laptopNumbers, screenNumbers, (laptop, bounds) =>
            {
                var layer = new AtlasLayer("", laptop ? laptopTier : screenTier, Fixtures.Timeline(6));
                var (sclU, scrU) = AvfxUvSteps.Steps(layer, bounds.U0, bounds.U1, map.U, horizontal: true);
                var (sclV, scrV) = AvfxUvSteps.Steps(layer, bounds.V0, bounds.V1, map.V, horizontal: false);
                return (sclU, sclV, scrU[5], scrV[5]);
            }));
        }

        // 3 / 3b / 6 / 7: numbered cells, one per second.
        var steps = Fixtures.Timeline(laptopTier.Capacity, 100, AtlasGrids.Laptop.MaxFrames);
        var screenSteps = Fixtures.Timeline(screenTier.Capacity, 100, AtlasGrids.Screen.MaxFrames);
        result.Add(Stepped(Variants[7], shipped, (laptopTier, steps, laptopNumbers), (screenTier, screenSteps, screenNumbers), false, null, 8));
        result.Add(Stepped(Variants[8], shipped, (laptopTier, steps, laptopNumbers), (screenTier, screenSteps, screenNumbers), true, null, 8));

        // 4: the caps.
        var laptopMax = AtlasGrids.For(AtlasGrids.Laptop, AtlasGrids.Laptop.MaxFrames)!;
        var screenMax = AtlasGrids.For(AtlasGrids.Screen, AtlasGrids.Screen.MaxFrames)!;
        log.WriteLine($"Grids for 4: laptop {Describe(laptopMax)}, screen {Describe(screenMax)}.");
        result.Add(Stepped(Variants[9], shipped,
            (laptopMax, Fixtures.Timeline(laptopMax.Capacity, 10, AtlasGrids.Laptop.MaxFrames), Atlas(laptopDonor, laptopMax, Numbered(laptopMax, laptopMax.Capacity), log)),
            (screenMax, Fixtures.Timeline(screenMax.Capacity, 10, AtlasGrids.Screen.MaxFrames), Atlas(screenDonor, screenMax, Numbered(screenMax, screenMax.Capacity), log)),
            false, null, 8));

        // 5: the user's GIF.
        if (o.Gif != null && File.Exists(o.Gif))
        {
            var laptopGif = GifLayer(o.Gif, AtlasGrids.Laptop, laptopDonor, log);
            var screenGif = GifLayer(o.Gif, AtlasGrids.Screen, screenDonor, log);
            if (laptopGif != null && screenGif != null)
                result.Add(Stepped(Variants[10], shipped, laptopGif.Value, screenGif.Value, false, null, 8));
        }
        else log.WriteLine("5 Your GIF: skipped (no --gif).");

        result.Add(Stepped(Variants[11], shipped, (laptopTier, steps, laptopNumbers), (screenTier, screenSteps, screenNumbers), false, null, 4));

        // 7: the laptop quad stretched to the picture, derived from the laptop mesh.
        var reshape = DeriveReshape(o, active, shipped, meta, log);
        if (reshape != null)
            result.Add(Stepped(Variants[12], shipped, (laptopTier, steps, laptopNumbers), (screenTier, screenSteps, screenNumbers), false, reshape, 8));

        foreach (var option in result)
            log.WriteLine($"{option.Variant.Name}: {string.Join(", ", option.Effects.Keys)}");
        return result;
    }

    private static string Describe(AtlasGrid g) =>
        $"{g.Columns}x{g.Rows} cells of {g.CellWidth}x{g.CellHeight}, {AtlasGrids.MipLevels(g)} mips";

    private static (AtlasGrid, FrameTimeline, byte[])? GifLayer(string gif, AtlasShape shape, byte[] donor, TextWriter log)
    {
        var picture = PictureLoader.LoadAsync(gif, true, shape.MaxFrames, null).GetAwaiter().GetResult();
        if (picture?.Frames is not { Count: >= 2 } frames || picture.Timeline == null)
        {
            log.WriteLine("5 Your GIF: not an animation; skipped.");
            return null;
        }
        var grid = AtlasGrids.For(shape, frames.Count)!;
        var cells = TexAtlas.FitCells(frames, grid, FitMode.Fill);
        log.WriteLine($"5 Your GIF: {frames.Count} frames on {grid.Columns}x{grid.Rows} cells of {grid.CellWidth}x{grid.CellHeight}.");
        return (grid, picture.Timeline, Atlas(donor, grid, cells, log));
    }

    private static LaptopQuadShape? DeriveReshape(Options o, Dictionary<string, string> active, Dictionary<string, byte[]> shipped,
        JObject meta, TextWriter log)
    {
        IEnumerable<(string Name, byte[] Bytes)> Sources()
        {
            if (shipped.TryGetValue(Street, out var street)) yield return (active[Street], street);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in (meta["Groups"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                foreach (var option in (g["Options"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                    foreach (var file in (option["Files"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
                        if (file.Name.EndsWith(".avfx") && (string?)file.Value is { } rel && seen.Add(rel)
                            && File.Exists(Path.Combine(o.V6, rel)) && File.ReadAllBytes(Path.Combine(o.V6, rel)) is var bytes
                            && AvfxLaptopFeed.ContainsLower(bytes, "black_laptop"u8.ToArray()))
                            yield return (rel, bytes);
        }

        foreach (var (name, bytes) in Sources())
        {
            var shape = AvfxLaptopFeed.ScreenRect(bytes, LaptopPath, LaptopPicture, 2048, out string why);
            if (shape == null && why == AvfxLaptopFeed.NoLaptopParticle) continue;
            if (shape == null) { log.WriteLine($"7 Full laptop: omitted ({name}: {why})"); return null; }
            log.WriteLine($"7 Full laptop: from {name} under {why}: X {shape.Left:0.####}..{shape.Right:0.####}, " +
                $"Y {shape.Bottom:0.####}..{shape.Top:0.####}, Z {shape.Depth:0.####}.");
            return shape;
        }
        log.WriteLine("7 Full laptop: omitted (no effect draws the laptop).");
        return null;
    }

    /// <summary>Every live effect with fixed UVs on the given atlases.</summary>
    private static BuiltOption Fixed(Variant variant, Dictionary<string, byte[]> shipped, byte[] laptopAtlas, byte[] screenAtlas,
        Func<bool, (double U0, double U1, double V0, double V1), (float SclU, float SclV, float ScrU, float ScrV)> values)
    {
        string laptopKey = TextureKey(variant, "laptop"), screenKey = TextureKey(variant, "screen");
        var effects = new Dictionary<string, byte[]>();
        bool usedLaptop = false, usedScreen = false;
        foreach (var (slot, bytes) in shipped)
        {
            var root = AvfxChunk.Parse(bytes);
            var particles = root.All("Ptcl").ToList();
            var feeds = AvfxLaptopFeed.FeedQuads(bytes, Covered);
            var screens = AvfxScreenAtlas.ScreenParticles(bytes, ScreenPaths);
            if (feeds.Count == 0 && screens.Count == 0) continue;
            foreach (var (list, laptop, key) in new[] { (feeds, true, laptopKey), (screens, false, screenKey) })
            {
                if (list.Count == 0) continue;
                int tex = AvfxUvSteps.AppendTexture(root, key);
                foreach (int i in list)
                {
                    var b = AvfxUvSteps.ModelUvBounds(root, particles[i]) ?? throw new InvalidDataException($"{slot}: particle {i} has no plain UV set.");
                    var v = values(laptop, b);
                    AvfxLaptopFeed.Retarget(particles[i], tex);
                    AvfxUvSteps.ApplyConstant(particles[i], v.SclU, v.SclV, v.ScrU, v.ScrV);
                }
                if (laptop) usedLaptop = true; else usedScreen = true;
            }
            effects[slot] = root.ToBytes();
        }
        var textures = new Dictionary<string, byte[]>();
        if (usedLaptop) textures[laptopKey] = laptopAtlas;
        if (usedScreen) textures[screenKey] = screenAtlas;
        return new BuiltOption(variant, effects, textures);
    }

    private static BuiltOption Stepped(Variant variant, Dictionary<string, byte[]> shipped,
        (AtlasGrid Grid, FrameTimeline Timeline, byte[] Atlas) laptop, (AtlasGrid Grid, FrameTimeline Timeline, byte[] Atlas) screen,
        bool paired, LaptopQuadShape? reshape, int laptopRmt)
    {
        string laptopKey = TextureKey(variant, "laptop"), screenKey = TextureKey(variant, "screen");
        var laptopLayer = new AtlasLayer(laptopKey, laptop.Grid, laptop.Timeline, paired);
        var screenLayer = new AtlasLayer(screenKey, screen.Grid, screen.Timeline, paired);
        var effects = new Dictionary<string, byte[]>();
        var textures = new Dictionary<string, byte[]>();
        foreach (var (slot, source) in shipped)
        {
            byte[] bytes = source;
            if (AvfxLaptopFeed.FeedQuads(bytes, Covered).Count > 0)
            {
                bytes = AvfxLaptopFeed.Animate(bytes, Covered, laptopLayer, V6UvMap.Pinned, reshape, out string problem)
                    ?? throw new InvalidDataException($"{variant.Name} {slot}: {problem}");
                if (laptopRmt != 8) bytes = SetFeedRmt(bytes, laptopRmt);
                textures[laptopKey] = laptop.Atlas;
            }
            if (AvfxScreenAtlas.ScreenParticles(bytes, ScreenPaths).Count > 0)
            {
                bytes = AvfxScreenAtlas.Animate(bytes, ScreenPaths, screenLayer, V6UvMap.Pinned, out string problem)
                    ?? throw new InvalidDataException($"{variant.Name} {slot}: {problem}");
                textures[screenKey] = screen.Atlas;
            }
            if (!ReferenceEquals(bytes, source)) effects[slot] = bytes;
        }
        return new BuiltOption(variant, effects, textures);
    }

    private static byte[] SetFeedRmt(byte[] avfx, int rmt)
    {
        var root = AvfxChunk.Parse(avfx);
        var particles = root.All("Ptcl").ToList();
        var textures = root.All("Tex").Select(t => t.Text()).ToList();
        foreach (var p in particles)
            if (AvfxTableAnimation.Tlst(p) is int t && t >= 0 && t < textures.Count && textures[t].StartsWith(Prefix) && textures[t].EndsWith("_laptop.atex"))
                p.SetInt("RMT", rmt);
        return root.ToBytes();
    }

    internal static string TextureKey(Variant variant, string kind) => $"{Prefix}{variant.Name.Split(' ')[0]}_{kind}.atex";

    internal static string Folder(Variant variant) => variant.Name.Split(' ')[0];

    private static byte[] Atlas(byte[] donor, AtlasGrid grid, IReadOnlyList<BgraImage> cells, TextWriter log) =>
        TexAtlas.Build(donor, grid, cells, out string error) ?? throw new InvalidDataException("Atlas: " + error);

    // ---- pictures ---------------------------------------------------------------------------------

    private static List<BgraImage> GridCells() =>
        Enumerable.Range(0, 64).Select(k => Card(128, 128, $"{k % 8}{k / 8}", Fixtures.CellColour(k % 8, k / 8))).ToList();

    internal static List<BgraImage> Numbered(AtlasGrid grid, int count) =>
        Enumerable.Range(0, count).Select(k => Card(grid.CellWidth, grid.CellHeight, k.ToString(),
            Fixtures.CellColour(k % grid.Columns, k / grid.Columns))).ToList();

    /// <summary>A cell: row colour, white border, a circle and a square, the label in big digits.</summary>
    internal static BgraImage Card(int w, int h, string label, (byte R, byte G, byte B) colour)
    {
        var img = new BgraImage(w, h);
        void Put(int x, int y, (byte R, byte G, byte B) c)
        {
            if (x < 0 || y < 0 || x >= w || y >= h) return;
            int i = (y * w + x) * 4;
            img.Pixels[i] = c.B; img.Pixels[i + 1] = c.G; img.Pixels[i + 2] = c.R; img.Pixels[i + 3] = 255;
        }
        var white = ((byte)255, (byte)255, (byte)255);
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) Put(x, y, colour);
        int border = Math.Max(2, Math.Min(w, h) / 32);
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
                if (x < border || y < border || x >= w - border || y >= h - border) Put(x, y, white);

        int r = Math.Min(w, h) / 5, cx = w - r - border * 3, cy = r + border * 3;
        for (int y = -r; y <= r; y++) for (int x = -r; x <= r; x++)
                if (Math.Abs(x * x + y * y - r * r) <= r) Put(cx + x, cy + y, white);
        for (int t = 0; t < 2 * r; t++)
        {
            Put(border * 3 + t, h - border * 3 - 2 * r, white); Put(border * 3 + t, h - border * 3, white);
            Put(border * 3, h - border * 3 - 2 * r + t, white); Put(border * 3 + 2 * r, h - border * 3 - 2 * r + t, white);
        }

        int scale = Math.Max(1, Math.Min(h * 5 / 10 / 7, w * 7 / 10 / (label.Length * 6)));
        int ox = (w - label.Length * 6 * scale) / 2, oy = (h - 7 * scale) / 2;
        for (int ch = 0; ch < label.Length; ch++)
        {
            var rows = GifWriter.Digits[label[ch] - '0'].Split(',');
            for (int y = 0; y < 7 * scale; y++)
                for (int x = 0; x < 5 * scale; x++)
                    if (rows[y / scale][x / scale] == '1') Put(ox + ch * 6 * scale + x, oy + y, white);
        }
        return img;
    }

    // ---- writing ----------------------------------------------------------------------------------

    private static void WriteMod(string staging, List<BuiltOption> options)
    {
        var json = new JArray();
        foreach (var option in options)
        {
            var files = new JObject();
            string folder = Folder(option.Variant);
            foreach (var (slot, bytes) in option.Effects)
            {
                string rel = $@"probe\{folder}\{Path.GetFileNameWithoutExtension(slot.Split('/')[^1])}.avfx";
                Write(Path.Combine(staging, rel), bytes);
                files[slot] = rel;
            }
            foreach (var (key, bytes) in option.Textures)
            {
                string rel = $@"probe\{folder}\{key.Split('/')[^1]}";
                Write(Path.Combine(staging, rel), bytes);
                files[key] = rel;
            }
            json.Add(new JObject
            {
                ["Name"] = option.Variant.Name, ["Description"] = option.Variant.Description, ["Image"] = "",
                ["Files"] = files, ["FileSwaps"] = new JObject(), ["Manipulations"] = new JArray(),
            });
        }

        File.WriteAllText(Path.Combine(staging, "meta.json"), new JObject
        {
            ["FileVersion"] = 3, ["Name"] = "PPE V6 atlas probe", ["Author"] = "Pickles Playlist Editor",
            ["Description"] = "In-game check for animated V6 laptop and big-screen pictures. Delete after use.", ["Version"] = "1",
            ["Website"] = "", ["Image"] = "", ["ModTags"] = new JArray(),
        }.ToString());
        File.WriteAllText(Path.Combine(staging, "default_mod.json"), new JObject
        {
            ["Version"] = 0, ["Files"] = new JObject(), ["FileSwaps"] = new JObject(), ["Manipulations"] = new JArray(),
        }.ToString());
        File.WriteAllText(Path.Combine(staging, "group_001_probe.json"), new JObject
        {
            ["Version"] = 0, ["Name"] = "Probe", ["Description"] = "", ["Image"] = "", ["Page"] = 0,
            ["Priority"] = 0, ["Type"] = "Single", ["DefaultSettings"] = 0, ["Options"] = json,
        }.ToString());
        File.WriteAllText(Path.Combine(staging, Marker), "Written by AnimHarness --v6-atlas-probe.\n");
    }

    private static void Write(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }
}
