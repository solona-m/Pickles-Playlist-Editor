using Newtonsoft.Json.Linq;
using Pickles_Playlist_Editor.Utils.Avfx;
using Pickles_Playlist_Editor.Utils.Tex;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Pickles_Playlist_Editor.Utils
{
    internal enum LaptopLayerMode { None, Hidden, Animated }

    internal sealed record BoothResult(int Written, IReadOnlyList<(string File, string Error)> Failures, string? Refusal);

    internal sealed record BoothStatus(int Hidden, int LaptopAnimated, int ScreenAnimated,
        (int Frames, double Seconds)? LaptopAnimation, (int Frames, double Seconds)? ScreenAnimation,
        bool LaptopRecords, bool ScreenRecords)
    {
        public static readonly BoothStatus Empty = new(0, 0, 0, null, null, false, false);
    }

    /// <summary>
    /// The V6 booth effect files this app edits: each one is rebuilt from its pristine copy with two
    /// layers, the laptop (feed switched off, or stepping through a GIF atlas) and the big screen
    /// (stepping through its atlas). Same rules as <see cref="DjTextures"/>: a pristine copy outside
    /// the mod before the first edit, and never a write over a file this app did not write last.
    /// </summary>
    internal static class DjBoothEffects
    {
        public const string AtlasFolder = "ppe-v6-atlas";
        public const string AtlasGamePrefix = "vfx/ppe_v6_atlas/";

        private const string Laptop = "laptop", Screen = "screen";

        private static readonly Regex Hash = new(@"\A[0-9A-Fa-f]{64}\z", RegexOptions.CultureInvariant);
        private static readonly Regex AtlasRelative = new(@"^ppe-v6-atlas\\([0-9a-f]{8})_([0-9]{1,6})_(laptop|screen)\.atex\z",
            RegexOptions.CultureInvariant);
        private static readonly Regex AtlasName = new(@"\A[0-9a-f]{8}_([0-9]{1,6})_(laptop|screen)\.atex\z", RegexOptions.CultureInvariant);
        private static readonly byte[] OurPrefix = Encoding.ASCII.GetBytes(AtlasGamePrefix);

        /// <summary>Test seam: called with the planned atlas Relative before the collision check. Null in production.</summary>
        internal static Action<string>? BeforeCollisionCheck;

        // ---- records -----------------------------------------------------------------------------

        private sealed class Entry
        {
            public required string Relative { get; init; }
            public required string OriginalSha { get; init; }
            public required string AppliedSha { get; init; }
            public string? PriorSha { get; init; }
            public LaptopLayerMode Laptop { get; init; }
            public int? LaptopGen { get; init; }
            public int? ScreenGen { get; init; }
        }

        private sealed record AtlasKey(Guid? GroupId, string GroupName, string Option, string GamePath, string Value);

        private sealed record Atlas(string Kind, string GamePath, string Relative, string Sha, int Generation,
            int Columns, int Rows, int CellWidth, int CellHeight, IReadOnlyList<int> StartTicks, int LoopTicks,
            LaptopQuadShape? Reshape, IReadOnlyList<AtlasKey> Keys)
        {
            public AtlasGrid Grid => new(Columns, Rows, CellWidth, CellHeight);
            public AtlasLayer Layer => new(GamePath, Grid, new FrameTimeline(StartTicks, LoopTicks));
        }

        private sealed class Layers
        {
            public string? Token { get; set; }
            public LaptopLayerMode? LaptopMode { get; set; }
            public Atlas? LaptopLive { get; set; }
            public Atlas? ScreenLive { get; set; }
            public List<Atlas> Pending { get; } = new();
            public List<Atlas> Retired { get; } = new();

            public IEnumerable<Atlas> All() =>
                new[] { LaptopLive, ScreenLive }.OfType<Atlas>().Concat(Pending).Concat(Retired);
        }

        // ---- public API --------------------------------------------------------------------------

        public static string StateFolderFor(string modName) => DjLaptopFeed.StateFolderFor(modName);

        public static BoothResult SetLaptop(DjTextureTarget v6Laptop, LaptopLayerMode mode,
            IReadOnlyList<BgraImage>? cells = null, FrameTimeline? timeline = null)
        {
            var run = new Run(v6Laptop);
            if (mode == LaptopLayerMode.None && run.NothingToRemove(Laptop)) return new BoothResult(0, Array.Empty<(string, string)>(), null);
            if (run.Open() is { } missing) return new BoothResult(0, new[] { (v6Laptop.Relative, missing) }, missing);

            if (mode == LaptopLayerMode.Animated)
            {
                if (cells == null || timeline == null) throw new ArgumentException("An animated laptop needs its cells and timeline.");
                var reshape = AvfxLaptopFeed.ReshapeFor(run.StartSources(), run.LaptopGamePaths,
                    v6Laptop.Surface.Rect, v6Laptop.Surface.TextureWidth, out string why);
                if (reshape == null)
                {
                    Logger.LogWarn("Not animating the V6 laptop of {Mod}: {Why}", v6Laptop.ModName, why);
                    return new BoothResult(0, Array.Empty<(string, string)>(), why);
                }
                string? refusal = run.Publish(Laptop, v6Laptop, cells, timeline, reshape);
                if (refusal != null) return new BoothResult(0, Array.Empty<(string, string)>(), refusal);
            }
            else
            {
                run.RetireLive(Laptop);
                run.Layers.LaptopMode = mode;
            }

            run.Rebuild();
            run.Cleanup();
            return run.Finish();
        }

        public static BoothResult SetScreen(DjTextureTarget screen, IReadOnlyList<BgraImage>? cells, FrameTimeline? timeline)
        {
            var run = new Run(screen);
            if (cells == null && run.NothingToRemove(Screen)) return new BoothResult(0, Array.Empty<(string, string)>(), null);
            if (run.Open() is { } missing) return new BoothResult(0, new[] { (screen.Relative, missing) }, missing);

            if (cells != null)
            {
                if (timeline == null) throw new ArgumentException("An animated screen needs its timeline.");
                string? refusal = run.Publish(Screen, screen, cells, timeline, null);
                if (refusal != null) return new BoothResult(0, Array.Empty<(string, string)>(), refusal);
            }
            else run.RetireLive(Screen);

            run.Rebuild();
            run.Cleanup();
            return run.Finish();
        }

        /// <summary>One pass over the state. Never throws; an empty status on any error.</summary>
        public static BoothStatus Status(DjTextureTarget anyV6Target)
        {
            try
            {
                string root = DjTableAnimation.ModRoot(anyV6Target);
                string folder = StateFolderFor(anyV6Target.ModName);
                var state = ReadState(folder, out _);
                var layers = ReadLayers(folder, root, out _);
                int hidden = 0, laptop = 0, screen = 0;
                foreach (var e in state)
                {
                    string? full = ModPath.ResolveInside(root, e.Relative);
                    if (full == null || !File.Exists(full) || !Same(Sha(File.ReadAllBytes(full)), e.AppliedSha)) continue;
                    if (e.Laptop == LaptopLayerMode.Hidden) hidden++;
                    if (e.Laptop == LaptopLayerMode.Animated && e.LaptopGen != null) laptop++;
                    if (e.ScreenGen != null) screen++;
                }
                static (int, double)? Shown(Atlas? a) =>
                    a == null ? null : (a.StartTicks.Count, a.LoopTicks / (double)FramePlan.TicksPerSecond);
                return new BoothStatus(hidden, laptop, screen, Shown(layers.LaptopLive), Shown(layers.ScreenLive),
                    layers.All().Any(a => a.Kind == Laptop), layers.All().Any(a => a.Kind == Screen));
            }
            catch (Exception ex)
            {
                Logger.LogWarn("Reading the V6 booth state failed: {Error}", ex.Message);
                return BoothStatus.Empty;
            }
        }

        /// <summary>Whether the phase-1 probe mod sits in the Penumbra folder, where it would cover the animation. Never throws.</summary>
        public static bool ProbeInstalledBeside(string? penumbraRoot)
        {
            try
            {
                if (string.IsNullOrEmpty(penumbraRoot) || !Directory.Exists(penumbraRoot)) return false;
                foreach (string dir in Directory.EnumerateDirectories(penumbraRoot))
                    if (File.Exists(Path.Combine(dir, "ppe-v6-probe.txt")))
                    {
                        Logger.LogInfo("The V6 atlas probe is installed at {Folder}.", dir);
                        return true;
                    }
            }
            catch (Exception ex)
            {
                Logger.LogWarn("Looking for the V6 atlas probe failed: {Error}", ex.Message);
            }
            return false;
        }

        /// <summary>Whether any booth effect is on record for this mod. Never throws.</summary>
        public static bool HasState(string modName)
        {
            try { return ReadState(StateFolderFor(modName), out _).Count > 0; }
            catch { return false; }
        }

        // ---- one run -----------------------------------------------------------------------------

        private sealed class Run
        {
            private readonly DjTextureTarget _target;
            private readonly string _root, _folder;
            private readonly List<(string, string)> _failures = new();
            private List<Entry> _state = new();
            private List<ModOption> _options = new();
            private Func<string, bool> _covered = _ => false;
            private HashSet<string> _screenGamePaths = new(StringComparer.OrdinalIgnoreCase);
            private List<byte[]> _keepOut = new();
            private readonly List<byte[]> _stuck = new();
            private readonly HashSet<string> _unread = new(StringComparer.OrdinalIgnoreCase);
            // Copies this run may drop: its starting records' and the ones it wrote. Null keeps every copy.
            private HashSet<string>? _droppable;
            private int _written;

            public Layers Layers { get; private set; } = new();
            public IReadOnlyCollection<string> LaptopGamePaths { get; private set; } = Array.Empty<string>();

            public Run(DjTextureTarget target)
            {
                _target = target;
                _root = DjTableAnimation.ModRoot(target);
                _folder = StateFolderFor(target.ModName);
            }

            /// <summary>The fast path: both state files clean or absent, and no layer of this kind on record.</summary>
            public bool NothingToRemove(string kind)
            {
                var state = ReadState(_folder, out var stateRead);
                var layers = ReadLayers(_folder, _root, out var layersRead);
                if (stateRead != StateRead.Ok || layersRead != StateRead.Ok) return false;
                if (layers.All().Any(a => a.Kind == kind)) return false;
                if (kind == Laptop && layers.LaptopMode is { } mode && mode != LaptopLayerMode.None) return false;
                return kind == Screen
                    ? state.All(e => e.ScreenGen == null)
                    : state.All(e => e.Laptop == LaptopLayerMode.None);
            }

            /// <summary>Reads the state and the mod; the reason nothing can be changed, when a layer's picture is missing.</summary>
            public string? Open()
            {
                _state = ReadForWrite(_folder, out bool dropped);
                _droppable = dropped ? null : new HashSet<string>(_state.Select(e => e.OriginalSha), StringComparer.OrdinalIgnoreCase);
                var read = ReadLayers(_folder, _root, out var layersRead);
                if (layersRead == StateRead.Locked) throw new IOException("The V6 booth layer record could not be read.");
                if (layersRead == StateRead.Garbled)
                    File.Move(Path.Combine(_folder, "layers.json"),
                        Path.Combine(_folder, $"layers.json.bad-{DateTime.UtcNow:yyyyMMddHHmmssfff}"));
                Layers = read;
                Layers.LaptopMode ??= _state.Any(e => e.Laptop != LaptopLayerMode.None) ? LaptopLayerMode.Hidden : LaptopLayerMode.None;
                if (Layers.LaptopLive == null && Layers.LaptopMode == LaptopLayerMode.Animated) Layers.LaptopMode = LaptopLayerMode.Hidden;

                _options = PenumbraOptions.Read(_root);
                var located = DjTextureScan.Locate(_root, _target.ModName, out _);
                string? laptopRelative = _target.Surface.Key == "v6laptop" ? _target.Relative
                    : located.FirstOrDefault(t => t.Surface.Key == "v6laptop")?.Relative;
                string? screenRelative = _target.Surface.Key == "screen" ? _target.Relative
                    : located.FirstOrDefault(t => t.Surface.Key == "screen")?.Relative;
                if (laptopRelative != null)
                {
                    _covered = Coverage(_options, laptopRelative);
                    LaptopGamePaths = GamePathsOf(_options, laptopRelative);
                }
                if (screenRelative != null) _screenGamePaths = new(GamePathsOf(_options, screenRelative), StringComparer.OrdinalIgnoreCase);
                _keepOut = KeepOut(located, _options);

                // Rebuilding without a layer's picture would silently drop that layer from every file.
                if (screenRelative == null && Layers.All().Any(a => a.Kind == Screen))
                    return "The big screen picture is missing from this mod; no effect was changed.";
                if (laptopRelative == null && (Layers.LaptopMode != LaptopLayerMode.None || Layers.All().Any(a => a.Kind == Laptop)))
                    return "The V6 laptop picture is missing from this mod; no effect was changed.";
                return null;
            }

            // ---- publishing a generation ---------------------------------------------------------

            /// <summary>Plans, writes and keys a new generation, then makes it Live; the refusal reason otherwise.</summary>
            public string? Publish(string kind, DjTextureTarget target, IReadOnlyList<BgraImage> cells, FrameTimeline timeline,
                LaptopQuadShape? reshape)
            {
                var shape = kind == Laptop ? AtlasGrids.Laptop : AtlasGrids.Screen;
                var grid = AtlasGrids.For(shape, cells.Count);
                if (grid == null) return $"{cells.Count} frames do not fit the {kind} atlas.";
                if (timeline.StartTicks.Count != cells.Count) return "The frames and their timing do not match.";

                byte[]? atlas = TexAtlas.Build(File.ReadAllBytes(target.FullPath), grid, cells, out string error);
                if (atlas == null) return error;

                Layers.Token ??= DjTableAnimationCore.RandomToken();
                int generation = NextGeneration();
                string name = $"{Layers.Token}_{generation}_{kind}.atex";
                string relative = AtlasFolder + "\\" + name, gamePath = AtlasGamePrefix + name;
                var keys = PlanKeys(kind, target.Relative, gamePath, relative);
                if (keys.Count == 0) return "No option maps this picture.";

                BeforeCollisionCheck?.Invoke(relative);
                string? full = ModPath.ResolveInside(_root, relative);
                if (full == null) return "The atlas path is outside the mod.";
                if (File.Exists(full) || _options.Any(o => o.Files.ContainsKey(gamePath)))
                    return "The new atlas file or its mapping already exists.";

                var record = new Atlas(kind, gamePath, relative, Sha(atlas), generation, grid.Columns, grid.Rows, grid.CellWidth,
                    grid.CellHeight, timeline.StartTicks.ToArray(), timeline.LoopTicks, reshape, keys);

                Layers.Pending.Add(record);
                WriteLayers(_folder, Layers);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                    PenumbraMeta.AtomicWrite(full, atlas);
                    PenumbraManifest.ApplyKeyEdits(_root, _target.ModName,
                        keys.Select(k => new KeyEdit(k.GroupId, k.GroupName, k.Option, k.GamePath, k.Value, true)).ToList());
                }
                catch (Exception ex)
                {
                    Logger.LogWarn("Could not add the {Kind} atlas to {Mod}: {Error}", kind, _target.ModName, ex.Message);
                    try
                    {
                        if (File.Exists(full) && Same(Sha(File.ReadAllBytes(full)), record.Sha)) File.Delete(full);
                        DeleteFolderIfEmpty();
                        Layers.Pending.Remove(record);
                        WriteLayers(_folder, Layers);
                    }
                    catch (Exception cleanup)
                    {
                        Logger.LogWarn("Tidying the refused atlas failed: {Error}", cleanup.Message);
                    }
                    return ex.Message;
                }

                Layers.Pending.Remove(record);
                RetireLive(kind);
                if (kind == Laptop) { Layers.LaptopLive = record; Layers.LaptopMode = LaptopLayerMode.Animated; }
                else Layers.ScreenLive = record;
                WriteLayers(_folder, Layers);
                Logger.LogInfo("Added the {Kind} atlas {File} ({Frames} frames) to {Mod}.", kind, relative, cells.Count, _target.ModName);
                return null;
            }

            public void RetireLive(string kind)
            {
                var live = kind == Laptop ? Layers.LaptopLive : Layers.ScreenLive;
                if (live == null) return;
                Layers.Retired.Add(live);
                if (kind == Laptop) Layers.LaptopLive = null;
                else Layers.ScreenLive = null;
            }

            private int NextGeneration()
            {
                int highest = Layers.All().Select(a => a.Generation).DefaultIfEmpty(0).Max();
                string? folder = ModPath.ResolveInside(_root, AtlasFolder);
                if (folder != null && Directory.Exists(folder))
                    foreach (string file in Directory.GetFiles(folder))
                        if (AtlasName.Match(Path.GetFileName(file)) is { Success: true } m) highest = Math.Max(highest, int.Parse(m.Groups[1].Value));
                foreach (int g in PenumbraManifest.AtlasGenerationsInManifest(_root)) highest = Math.Max(highest, g);
                return highest + 1;
            }

            /// <summary>
            /// The laptop key goes where the laptop picture is mapped; the screen key goes into every option
            /// mapping the screen, pointing at the atlas where it maps our picture and at its own file elsewhere.
            /// </summary>
            private List<AtlasKey> PlanKeys(string kind, string pictureRelative, string gamePath, string atlasRelative)
            {
                var paths = GamePathsOf(_options, pictureRelative);
                var keys = new List<AtlasKey>();
                foreach (var option in _options.Where(o => !o.IsDefaultData && !o.IsCombination && o.GroupName.Length > 0))
                {
                    var mapped = option.Files.FirstOrDefault(f => paths.Contains(f.Key));
                    if (mapped.Key == null) continue;
                    bool ours = DjAnimationScan.SameRelative(mapped.Value, pictureRelative);
                    if (kind == Laptop && !ours) continue;
                    keys.Add(new AtlasKey(null, option.GroupName, option.Name, gamePath, ours ? atlasRelative : mapped.Value));
                }
                return keys;
            }

            // ---- rebuilding the effect files -----------------------------------------------------

            private sealed record Start(byte[] Bytes, string Sha, bool Ours, string CurrentSha, Entry? Entry);

            private IEnumerable<string> Candidates() => _options
                .SelectMany(o => o.Files.Where(f => f.Key.EndsWith(".avfx", StringComparison.OrdinalIgnoreCase)).Select(f => f.Value))
                .Concat(_state.Select(e => e.Relative))
                .GroupBy(ModPath.Key, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                .OrderBy(r => ModPath.Key(r), StringComparer.Ordinal)
                .ToList();

            /// <summary>Every candidate's starting bytes, for the reshape: unreadable files are skipped.</summary>
            public IEnumerable<(string Relative, byte[] Bytes)> StartSources()
            {
                foreach (string relative in Candidates())
                {
                    Start? start = null;
                    try { start = StartOf(relative, ModPath.ResolveInside(_root, relative), quiet: true, out _); }
                    catch { }
                    if (start != null) yield return (relative, start.Bytes);
                }
            }

            /// <summary>
            /// The bytes a file is rebuilt from: its pristine copy when it is ours, else the file. Null when
            /// there is nothing to touch; a file naming our atlas folder that is not ours is a failure.
            /// </summary>
            private Start? StartOf(string relative, string? full, bool quiet, out bool ours)
            {
                ours = false;
                if (full == null || !File.Exists(full)) return null;
                byte[] current;
                try { current = File.ReadAllBytes(full); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new UnreadableException(ex.Message); }
                string sha = Sha(current);
                var entry = Find(_state, relative);
                ours = entry != null && (Same(sha, entry.AppliedSha) || entry.PriorSha != null && Same(sha, entry.PriorSha));
                if (!Candidate(current)) return null;

                if (ours)
                {
                    string path = PristinePath(_folder, entry!.OriginalSha);
                    byte[]? pristine = File.Exists(path) ? File.ReadAllBytes(path) : null;
                    if (pristine == null || !Same(Sha(pristine), entry.OriginalSha))
                        throw new IOException("The backup of this effect is missing or damaged.");
                    return new Start(pristine, entry.OriginalSha, true, sha, entry);
                }
                if (AvfxLaptopFeed.ContainsLower(current, OurPrefix))
                {
                    if (quiet) return null;
                    throw new IOException("This effect changed since this app wrote it; reinstall the mod.");
                }
                return new Start(current, sha, false, sha, entry);
            }

            private bool Candidate(byte[] bytes) =>
                AvfxLaptopFeed.MayHold(bytes) && !_keepOut.Any(m => AvfxLaptopFeed.ContainsLower(bytes, m));

            public void Rebuild()
            {
                foreach (string relative in Candidates())
                {
                    try
                    {
                        string? full = ModPath.ResolveInside(_root, relative);
                        var entry = Find(_state, relative);
                        if (full == null || !File.Exists(full))
                        {
                            if (entry != null) _state.Remove(entry);
                            continue;
                        }
                        bool ours = false;
                        Start? start;
                        try { start = StartOf(relative, full, quiet: false, out ours); }
                        // An unreadable file may still be ours: its record, and the atlas it names, stay.
                        catch (UnreadableException)
                        {
                            _unread.Add(ModPath.Key(relative));
                            throw;
                        }
                        catch (Exception ex) when (!ours && entry != null)
                        {
                            _state.Remove(entry);
                            throw;
                        }
                        // A mod update or someone else's edit: the old record no longer applies.
                        if (!ours && entry != null) _state.Remove(entry);
                        if (start != null) RebuildOne(relative, full, start);
                    }
                    catch (Exception ex)
                    {
                        Logger.LogWarn("Updating the V6 booth effect {File} failed: {Error}", relative, ex.Message);
                        _failures.Add((relative, ex.Message));
                        KeepIfNamed(relative);
                    }
                }
            }

            private void RebuildOne(string relative, string full, Start start)
            {
                var (bytes, laptop, laptopGen, screenGen) = Build(relative, start.Bytes);
                string sha = Sha(bytes);

                if (Same(sha, start.CurrentSha))
                {
                    if (start.Entry is { } e && start.Ours && (e.Laptop != laptop || e.LaptopGen != laptopGen
                        || e.ScreenGen != screenGen || !Same(e.AppliedSha, start.CurrentSha)))
                        Replace(e, With(e, start.CurrentSha, null, laptop, laptopGen, screenGen));
                    return;
                }

                if (start.Ours && Same(sha, start.Sha))
                {
                    PenumbraMeta.AtomicWrite(full, start.Bytes);
                    _state.Remove(start.Entry!);
                    WriteState(_folder, _state);
                    _written++;
                    Logger.LogInfo("Put {File} of {Mod} back as shipped.", relative, _target.ModName);
                    return;
                }

                if (!start.Ours && KeepPristine(_folder, start.Bytes, start.Sha)) _droppable?.Add(start.Sha);
                var old = start.Ours ? start.Entry : null;
                var next = new Entry
                {
                    Relative = old?.Relative ?? ModPath.Key(relative), OriginalSha = start.Sha, AppliedSha = sha,
                    PriorSha = start.Ours ? start.CurrentSha : null, Laptop = laptop, LaptopGen = laptopGen, ScreenGen = screenGen,
                };
                // The record names the new bytes before they land; a failed write puts the old record back.
                if (old != null) _state[_state.IndexOf(old)] = next;
                else _state.Add(next);
                WriteState(_folder, _state);
                try
                {
                    PenumbraMeta.AtomicWrite(full, bytes);
                }
                catch
                {
                    if (old != null) _state[_state.IndexOf(next)] = old;
                    else _state.Remove(next);
                    WriteState(_folder, _state);
                    throw;
                }
                _written++;
                Logger.LogInfo("Updated the V6 booth layers in {File} of {Mod}.", relative, _target.ModName);
            }

            private void Replace(Entry old, Entry next)
            {
                _state[_state.IndexOf(old)] = next;
                WriteState(_folder, _state);
            }

            private static Entry With(Entry e, string applied, string? prior, LaptopLayerMode laptop, int? laptopGen, int? screenGen) => new()
            {
                Relative = e.Relative, OriginalSha = e.OriginalSha, AppliedSha = applied, PriorSha = prior,
                Laptop = laptop, LaptopGen = laptopGen, ScreenGen = screenGen,
            };

            /// <summary>Laptop layer first, then the screen; a layer this file refuses is left off it.</summary>
            private (byte[] Bytes, LaptopLayerMode Laptop, int? LaptopGen, int? ScreenGen) Build(string relative, byte[] start)
            {
                byte[] bytes = start;
                var laptop = LaptopLayerMode.None;
                int? laptopGen = null, screenGen = null;

                var mode = Layers.LaptopMode ?? LaptopLayerMode.None;
                if (mode == LaptopLayerMode.Animated && Layers.LaptopLive is { } live)
                {
                    var animated = AvfxLaptopFeed.Animate(bytes, _covered, live.Layer, V6UvMap.Pinned, live.Reshape, out string problem);
                    if (animated != null) { bytes = animated; laptop = LaptopLayerMode.Animated; laptopGen = live.Generation; }
                    else
                    {
                        if (AvfxLaptopFeed.FeedQuads(bytes, _covered).Count > 0)
                            Logger.LogInfo("Switching off the laptop feed in {File} instead of animating it: {Problem}", relative, problem);
                        mode = LaptopLayerMode.Hidden;
                    }
                }
                if (mode == LaptopLayerMode.Hidden && laptop == LaptopLayerMode.None
                    && AvfxLaptopFeed.Hide(bytes, _covered, out string why) is { } hidden)
                {
                    bytes = hidden;
                    laptop = LaptopLayerMode.Hidden;
                }

                if (Layers.ScreenLive is { } screen && _screenGamePaths.Count > 0)
                {
                    var animated = AvfxScreenAtlas.Animate(bytes, _screenGamePaths, screen.Layer, V6UvMap.Pinned, out string problem);
                    if (animated != null) { bytes = animated; screenGen = screen.Generation; }
                    else if (AvfxScreenAtlas.ScreenParticles(bytes, _screenGamePaths).Count > 0)
                        Logger.LogInfo("Left the big screen in {File} as it is: {Problem}", relative, problem);
                }
                return (bytes, laptop, laptopGen, screenGen);
            }

            // ---- cleanup -------------------------------------------------------------------------

            /// <summary>A file left as it is that still names an atlas keeps that atlas in use.</summary>
            private void KeepIfNamed(string relative)
            {
                try
                {
                    string? full = ModPath.ResolveInside(_root, relative);
                    if (full == null || !File.Exists(full)) return;
                    byte[] bytes = File.ReadAllBytes(full);
                    if (AvfxLaptopFeed.ContainsLower(bytes, OurPrefix)) _stuck.Add(bytes);
                }
                catch (Exception ex)
                {
                    Logger.LogWarn("Could not read {File} to see which atlas it names: {Error}", relative, ex.Message);
                }
            }

            private sealed class UnreadableException(string message) : IOException(message);

            /// <summary>Retired and stale generations no file uses any more: keys, then the file, then the record.</summary>
            public void Cleanup()
            {
                foreach (var record in Layers.Retired.Concat(Layers.Pending).ToList())
                {
                    bool used = _state.Any(e => record.Kind == Laptop ? e.LaptopGen == record.Generation : e.ScreenGen == record.Generation);
                    byte[] named = System.Text.Encoding.ASCII.GetBytes(record.GamePath.ToLowerInvariant());
                    if (used || _stuck.Any(b => AvfxLaptopFeed.ContainsLower(b, named))) continue;
                    try
                    {
                        PenumbraManifest.ApplyKeyEdits(_root, _target.ModName,
                            record.Keys.Select(k => new KeyEdit(k.GroupId, k.GroupName, k.Option, k.GamePath, k.Value, false)).ToList());
                    }
                    catch (Exception ex)
                    {
                        Logger.LogWarn("Could not remove the {Kind} atlas {File} from {Mod} yet: {Error}", record.Kind, record.Relative,
                            _target.ModName, ex.Message);
                        continue;
                    }
                    try
                    {
                        string? full = ModPath.ResolveInside(_root, record.Relative);
                        if (full != null && File.Exists(full))
                        {
                            if (Same(Sha(File.ReadAllBytes(full)), record.Sha)) File.Delete(full);
                            else Logger.LogWarn("Left the atlas {File}: it changed since this app wrote it.", record.Relative);
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.LogWarn("Deleting the atlas {File} failed: {Error}", record.Relative, ex.Message);
                    }
                    Layers.Retired.Remove(record);
                    Layers.Pending.Remove(record);
                    WriteLayers(_folder, Layers);
                }
                DeleteFolderIfEmpty();
            }

            private void DeleteFolderIfEmpty()
            {
                try
                {
                    string? folder = ModPath.ResolveInside(_root, AtlasFolder);
                    if (folder != null && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                        Directory.Delete(folder);
                }
                catch (Exception ex)
                {
                    Logger.LogWarn("Removing the empty atlas folder failed: {Error}", ex.Message);
                }
            }

            public BoothResult Finish()
            {
                for (int i = 0; i < _state.Count; i++)
                    // An unread file may still hold the prior bytes of a write that never finished.
                    if (_state[i].PriorSha != null && !_unread.Contains(ModPath.Key(_state[i].Relative))) _state[i] = With(_state[i], _state[i].AppliedSha, null, _state[i].Laptop, _state[i].LaptopGen, _state[i].ScreenGen);
                FinishState(_folder, _state, _droppable);
                try
                {
                    if (Directory.Exists(_folder)) WriteLayers(_folder, Layers);
                }
                catch (Exception ex)
                {
                    Logger.LogWarn("Writing the V6 booth layer record failed: {Error}", ex.Message);
                }
                return new BoothResult(_written, _failures, null);
            }
        }

        // ---- which files and which textures ------------------------------------------------------

        private static HashSet<string> GamePathsOf(List<ModOption> options, string relative) =>
            new(options.SelectMany(o => o.Files).Where(f => DjAnimationScan.SameRelative(f.Value, relative)).Select(f => f.Key),
                StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// A feed texture counts when a booth maps it together with the laptop file the picture is in,
        /// and no booth maps it with a different laptop file.
        /// </summary>
        private static Func<string, bool> Coverage(List<ModOption> options, string laptopRelative)
        {
            var laptopPaths = GamePathsOf(options, laptopRelative);
            var ours = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var others = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var option in options)
            {
                var laptops = option.Files.Where(f => laptopPaths.Contains(f.Key)).Select(f => f.Value).ToList();
                if (laptops.Count == 0) continue;
                bool mine = laptops.Any(v => DjAnimationScan.SameRelative(v, laptopRelative));
                bool theirs = laptops.Any(v => !DjAnimationScan.SameRelative(v, laptopRelative));
                foreach (string game in option.Files.Keys.Where(k => AvfxLaptopFeed.IsFeedTexture(k) && !laptopPaths.Contains(k)))
                {
                    if (mine) ours.Add(game);
                    if (theirs) others.Add(game);
                }
            }
            return tex => ours.Contains(tex) && !others.Contains(tex);
        }

        /// <summary>Game paths that mark an effect the table animation may own: never two backups for one file.</summary>
        private static List<byte[]> KeepOut(List<DjTextureTarget> located, List<ModOption> options)
        {
            var tables = located.Where(t => t.Surface.Key is "table" or "laptop").Select(t => t.Relative).ToList();
            return options.SelectMany(o => o.Files)
                .Where(f => tables.Any(r => DjAnimationScan.SameRelative(f.Value, r)))
                .Select(f => f.Key.ToLowerInvariant()).Append(AvfxTableAnimation.FramePrefix)
                .Distinct().Select(Encoding.ASCII.GetBytes).ToList();
        }

        // ---- state and pristine copies -----------------------------------------------------------

        private static Entry? Find(List<Entry> state, string relative) =>
            state.FirstOrDefault(e => string.Equals(ModPath.Key(e.Relative), ModPath.Key(relative), StringComparison.OrdinalIgnoreCase));

        /// <summary>True when this call wrote the copy.</summary>
        private static bool KeepPristine(string folder, byte[] bytes, string sha)
        {
            string path = PristinePath(folder, sha);
            if (File.Exists(path) && Same(Sha(File.ReadAllBytes(path)), sha)) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            PenumbraMeta.AtomicWrite(path, bytes);
            if (!Same(Sha(File.ReadAllBytes(path)), sha)) throw new IOException("The backup of this effect did not read back.");
            return true;
        }

        // Only ever called with a hash that passed the 64-hex check.
        private static string PristinePath(string folder, string sha) =>
            Path.Combine(folder, "pristine", sha.ToUpperInvariant() + ".avfx");

        private const string BadState = "state.json.bad";

        // Dirty: read, but a record that does not look like ours was dropped.
        private enum StateRead { Ok, Dirty, Garbled, Locked }

        /// <summary>
        /// Writes the state and drops the droppable copies no record needs any more. A copy no record
        /// names may be the only shipped copy of a file: it stays.
        /// </summary>
        private static void FinishState(string folder, List<Entry> state, HashSet<string>? droppable)
        {
            try
            {
                if (!Directory.Exists(folder)) return;
                WriteState(folder, state);
                // A state we could not read may still name these copies: keep every one of them.
                string pristine = Path.Combine(folder, "pristine");
                if (droppable == null || !Directory.Exists(pristine) || Directory.GetFiles(folder, BadState + "*").Length > 0) return;
                var keep = new HashSet<string>(state.Select(e => e.OriginalSha.ToUpperInvariant() + ".avfx"), StringComparer.OrdinalIgnoreCase);
                foreach (string file in Directory.GetFiles(pristine, "*.avfx"))
                {
                    string name = Path.GetFileName(file);
                    string sha = Path.GetFileNameWithoutExtension(name);
                    if (Hash.IsMatch(sha) && droppable.Contains(sha) && !keep.Contains(name)) File.Delete(file);
                }
            }
            catch (Exception ex)
            {
                Logger.LogWarn("Tidying the V6 booth backups failed: {Error}", ex.Message);
            }
        }

        /// <summary>
        /// The state for a run that writes. A locked file stops the run untouched; a garbled one is
        /// moved aside under its own name first, so nothing ever writes over it.
        /// </summary>
        private static List<Entry> ReadForWrite(string folder, out bool dropped)
        {
            var state = ReadState(folder, out var read);
            dropped = read == StateRead.Dirty;
            if (read == StateRead.Locked) throw new IOException("The laptop feed state could not be read.");
            if (read == StateRead.Garbled)
                File.Move(Path.Combine(folder, "state.json"),
                    Path.Combine(folder, $"{BadState}-{DateTime.UtcNow:yyyyMMddHHmmssfff}"));
            return state;
        }

        private static List<Entry> ReadState(string folder, out StateRead read)
        {
            read = StateRead.Ok;
            var result = new List<Entry>();
            string path = Path.Combine(folder, "state.json");
            try
            {
                if (!File.Exists(path)) return result;
                var files = JObject.Parse(File.ReadAllText(path, Encoding.UTF8))["Files"] as JArray;
                foreach (var node in files?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                {
                    string? relative = node["Relative"]?.ToString(), original = node["OriginalSha"]?.ToString(),
                        applied = node["AppliedSha"]?.ToString(), prior = node["PriorSha"]?.Type == JTokenType.String ? node["PriorSha"]!.ToString() : null;
                    if (string.IsNullOrWhiteSpace(relative) || original == null || applied == null
                        || !Hash.IsMatch(original) || !Hash.IsMatch(applied) || prior != null && !Hash.IsMatch(prior))
                    {
                        Logger.LogWarn("Dropped a V6 booth record that does not look like ours.");
                        read = StateRead.Dirty;
                        continue;
                    }
                    // A record from before the layers had no layer fields: it was a switched-off feed.
                    bool legacy = node["Laptop"] == null && node["LaptopGen"] == null && node["ScreenGen"] == null;
                    var laptop = legacy ? LaptopLayerMode.Hidden
                        : Enum.TryParse<LaptopLayerMode>(node["Laptop"]?.ToString(), out var m) && Enum.IsDefined(m) ? m : LaptopLayerMode.Hidden;
                    result.Add(new Entry
                    {
                        Relative = relative, OriginalSha = original, AppliedSha = applied, PriorSha = prior, Laptop = laptop,
                        LaptopGen = Generation(node["LaptopGen"]), ScreenGen = Generation(node["ScreenGen"]),
                    });
                }
            }
            catch (Exception ex)
            {
                read = ex is IOException or UnauthorizedAccessException ? StateRead.Locked : StateRead.Garbled;
                Logger.LogWarn("The V6 booth state could not be read: {Error}", ex.Message);
            }
            return result;
        }

        private static int? Generation(JToken? token) =>
            token?.Type == JTokenType.Integer && (long)token >= 1 && (long)token <= 999999 ? (int)(long)token : null;

        private static void WriteState(string folder, List<Entry> state)
        {
            Directory.CreateDirectory(folder);
            var node = new JObject
            {
                ["Files"] = new JArray(state.Select(e =>
                {
                    var o = new JObject
                    {
                        ["Relative"] = e.Relative,
                        ["OriginalSha"] = e.OriginalSha,
                        ["AppliedSha"] = e.AppliedSha,
                    };
                    if (e.PriorSha != null) o["PriorSha"] = e.PriorSha;
                    o["Laptop"] = e.Laptop.ToString();
                    o["LaptopGen"] = e.LaptopGen is { } l ? l : JValue.CreateNull();
                    o["ScreenGen"] = e.ScreenGen is { } s ? s : JValue.CreateNull();
                    return o;
                })),
            };
            PenumbraMeta.AtomicWrite(Path.Combine(folder, "state.json"), node.ToString());
        }

        // ---- layers.json -------------------------------------------------------------------------

        private static Layers ReadLayers(string folder, string root, out StateRead read)
        {
            read = StateRead.Ok;
            var layers = new Layers();
            string path = Path.Combine(folder, "layers.json");
            try
            {
                if (!File.Exists(path)) return layers;
                var node = JObject.Parse(File.ReadAllText(path, Encoding.UTF8));
                string? token = node["Token"]?.Type == JTokenType.String ? node["Token"]!.ToString() : null;
                layers.Token = token != null && Regex.IsMatch(token, @"\A[0-9a-f]{8}\z") ? token : null;
                if (Enum.TryParse<LaptopLayerMode>(node["Laptop"]?["Mode"]?.ToString(), out var mode) && Enum.IsDefined(mode))
                    layers.LaptopMode = mode;
                bool dropped = false;
                Atlas? Take(JToken? t, string? kind)
                {
                    if (t == null || t.Type == JTokenType.Null) return null;
                    var a = ReadAtlas(t, kind);
                    dropped |= a == null;
                    return a;
                }
                layers.LaptopLive = Take(node["Laptop"]?["Live"], Laptop);
                layers.ScreenLive = Take(node["Screen"]?["Live"], Screen);
                foreach (var a in (node["Pending"] as JArray ?? new JArray()).Select(t => Take(t, null)).OfType<Atlas>()) layers.Pending.Add(a);
                foreach (var a in (node["Retired"] as JArray ?? new JArray()).Select(t => Take(t, null)).OfType<Atlas>()) layers.Retired.Add(a);
                if (dropped) read = StateRead.Dirty;
            }
            catch (Exception ex)
            {
                read = ex is IOException or UnauthorizedAccessException ? StateRead.Locked : StateRead.Garbled;
                Logger.LogWarn("The V6 booth layer record could not be read: {Error}", ex.Message);
                return new Layers();
            }
            return layers;
        }

        /// <summary>A record we may act on, or null: nothing that fails a check is ever deleted or removed.</summary>
        private static Atlas? ReadAtlas(JToken? token, string? kind)
        {
            if (token is not JObject o) return null;
            try
            {
                string k = (string)o["Kind"]!, game = (string)o["GamePath"]!, relative = (string)o["Relative"]!, sha = (string)o["Sha"]!;
                int generation = (int)o["Generation"]!, columns = (int)o["Columns"]!, rows = (int)o["Rows"]!,
                    cellWidth = (int)o["CellWidth"]!, cellHeight = (int)o["CellHeight"]!, loop = (int)o["LoopTicks"]!;
                var starts = ((JArray)o["StartTicks"]!).Select(t => (int)t).ToArray();
                var m = AtlasRelative.Match(relative ?? string.Empty);
                bool ok = m.Success && k is Laptop or Screen && (kind == null || k == kind) && m.Groups[3].Value == k
                    && int.Parse(m.Groups[2].Value) == generation && game == AtlasGamePrefix + relative![(AtlasFolder.Length + 1)..]
                    && sha != null && Hash.IsMatch(sha)
                    && columns > 0 && rows > 0 && cellWidth > 0 && cellHeight > 0 && columns * cellWidth <= AtlasGrid.Side
                    && rows * cellHeight <= AtlasGrid.Side && starts.Length >= 2 && starts.Length <= columns * rows
                    && starts.Zip(starts.Skip(1)).All(p => p.First < p.Second) && starts[0] >= 0 && loop > starts[^1] && loop <= ushort.MaxValue;

                LaptopQuadShape? reshape = null;
                if (o["Reshape"] is JObject r)
                    reshape = new LaptopQuadShape((double)r["Left"]!, (double)r["Right"]!, (double)r["Bottom"]!, (double)r["Top"]!, (double)r["Depth"]!);
                if (k == Laptop) ok &= reshape != null && AvfxLaptopFeed.Holds(reshape);
                else ok &= reshape == null;

                var keys = new List<AtlasKey>();
                foreach (var key in (o["Keys"] as JArray ?? new JArray()).OfType<JObject>())
                {
                    string? keyGame = (string?)key["GamePath"], group = (string?)key["GroupName"], option = (string?)key["Option"], value = (string?)key["Value"];
                    Guid? id = Guid.TryParse((string?)key["GroupId"], out var g) ? g : null;
                    if (keyGame != game || group == null || option == null || string.IsNullOrEmpty(value)) { ok = false; break; }
                    keys.Add(new AtlasKey(id, group, option, keyGame, value));
                }
                if (!ok)
                {
                    Logger.LogWarn("Dropped a V6 atlas record that does not look like ours.");
                    return null;
                }
                return new Atlas(k, game, relative!, sha!, generation, columns, rows, cellWidth, cellHeight, starts, loop, reshape, keys);
            }
            catch
            {
                Logger.LogWarn("Dropped a V6 atlas record that does not read.");
                return null;
            }
        }

        private static void WriteLayers(string folder, Layers layers)
        {
            Directory.CreateDirectory(folder);
            static JToken Write(Atlas? a) => a == null ? JValue.CreateNull() : new JObject
            {
                ["Kind"] = a.Kind, ["GamePath"] = a.GamePath, ["Relative"] = a.Relative, ["Sha"] = a.Sha, ["Generation"] = a.Generation,
                ["Columns"] = a.Columns, ["Rows"] = a.Rows, ["CellWidth"] = a.CellWidth, ["CellHeight"] = a.CellHeight,
                ["StartTicks"] = new JArray(a.StartTicks), ["LoopTicks"] = a.LoopTicks,
                ["Reshape"] = a.Reshape is { } r
                    ? new JObject { ["Left"] = r.Left, ["Right"] = r.Right, ["Bottom"] = r.Bottom, ["Top"] = r.Top, ["Depth"] = r.Depth }
                    : JValue.CreateNull(),
                ["Keys"] = new JArray(a.Keys.Select(k => new JObject
                {
                    ["GroupId"] = k.GroupId?.ToString(), ["GroupName"] = k.GroupName, ["Option"] = k.Option,
                    ["GamePath"] = k.GamePath, ["Value"] = k.Value,
                })),
            };
            var node = new JObject
            {
                ["Token"] = layers.Token,
                ["Laptop"] = new JObject { ["Mode"] = (layers.LaptopMode ?? LaptopLayerMode.Hidden).ToString(), ["Live"] = Write(layers.LaptopLive) },
                ["Screen"] = new JObject { ["Live"] = Write(layers.ScreenLive) },
                ["Pending"] = new JArray(layers.Pending.Select(Write)),
                ["Retired"] = new JArray(layers.Retired.Select(Write)),
            };
            PenumbraMeta.AtomicWrite(Path.Combine(folder, "layers.json"), node.ToString());
        }

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    }
}
