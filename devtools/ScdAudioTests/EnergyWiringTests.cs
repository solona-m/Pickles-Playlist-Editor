using System.Text.RegularExpressions;
using Xunit;

namespace ScdAudioTests;

/// <summary>Source-level pins for the energy wiring (the UI and Settings paths read the registry, so they aren't run).</summary>
public sealed class EnergyWiringTests
{
    private static string Src(string rel) => File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), rel)).Replace("\r\n", "\n");

    private static string Method(string src, string signature)
    {
        int i = src.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(i >= 0, "not found: " + signature);
        int open = src.IndexOf('{', i), depth = 0;
        for (int j = open; j < src.Length; j++)
        {
            if (src[j] == '{') depth++;
            else if (src[j] == '}' && --depth == 0) return src[i..(j + 1)];
        }
        return src[i..];
    }

    private static int At(string s, string needle, int from = 0)
    {
        int i = s.IndexOf(needle, from, StringComparison.Ordinal);
        Assert.True(i >= 0, "not found: " + needle);
        return i;
    }

    [Theory] // [EDGE-energy-score-11]
    [InlineData("Library.cs", 1)]
    [InlineData("Playlist.cs", 3)]
    [InlineData("ui/MainWindow.DragDrop.cs", 2)]
    public void Migrations_EnergyAtEverySite(string file, int sites)
    {
        var lines = Src(file).Split('\n');
        int found = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            if (!lines[i].Contains("SongTagCache.Default.UpdateCacheForSCD(")) continue;
            found++;
            var args = Regex.Match(lines[i], @"UpdateCacheForSCD\((.*)\);").Groups[1].Value;
            Assert.Contains($"EnergyDetector.UpdateCacheForSCD({args});", lines[i + 1]);
        }
        Assert.Equal(sites, found);
    }

    [Fact] // [EDGE-energy-score-12] [EDGE-energy-score-37]
    public void Forget_AfterWriteRewriteAndDelete()
    {
        foreach (var (file, count) in new[] { ("Playlist.cs", 2), ("ui/MainWindowCore.cs", 1) })
        {
            var lines = Src(file).Split('\n');
            int found = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                if (!lines[i].Contains("SongTagCache.Default.Forget(")) continue;
                found++;
                var args = Regex.Match(lines[i], @"Forget\((.*)\);").Groups[1].Value;
                Assert.Contains($"EnergyDetector.Forget({args});", lines[i + 1]);
            }
            Assert.Equal(count, found);
        }
        string menu = Src("ui/MainWindow.ContextMenu.cs");
        foreach (var helper in new[] { "private static void NormalizeSongAudio", "private static void ApplyEqualizerSettingsToSongAudio" })
        {
            string body = Method(menu, helper);
            Assert.Contains("ReplaceSongAudio(fullScdPath, ogg);", body);
        }
        string replace = Method(menu, "private static void ReplaceSongAudio(");
        Assert.True(At(replace, "scd.Write(w);") < At(replace, "EnergyDetector.Forget(fullScdPath);"));
    }

    [Fact] // [EDGE-energy-score-37]
    public void RewriteLoops_TakeGate_Closable_ShowWaiting()
    {
        string menu = Src("ui/MainWindow.ContextMenu.cs");
        foreach (var (method, helper) in new[] { ("private async void NormalizeAudioMenuItem_Click", "NormalizeSongAudio(option, modRoot)"),
                                                 ("private async Task ApplyEqualizerSettingsToTargetsAsync", "ApplyEqualizerSettingsToSongAudio(option, filterChain, modRoot)") })
        {
            string body = Method(menu, method);
            int free = At(body, "LibraryReadGate.Shared.IsFree");
            int waiting = At(body, "SetProgressBarText(AppStrings.Prog_WaitingForLibraryScan)");
            int enter = At(body, "try { LibraryReadGate.Shared.Enter(_closingCts.Token, \"rewrite\"); }");
            int cancel = At(body, "catch (OperationCanceledException) { cancelled = true; break; }");
            int call = At(body, helper);
            int exit = At(body, "LibraryReadGate.Shared.Exit();");
            Assert.True(free < waiting && waiting < enter && enter < cancel && cancel < call && call < exit, method);
            Assert.Contains("finally", body[call..exit]);
            int ret = At(body, "if (cancelled) return;");
            Assert.True(exit < ret && ret < At(body, "RecomputePlaylistDurations();") && ret < At(body, "ShowOperationSummary("), method);
        }
        // Normalize sets its text once before the loop, so it is restored after a wait.
        string normalize = Method(menu, "private async void NormalizeAudioMenuItem_Click");
        int enterN = At(normalize, "LibraryReadGate.Shared.Enter(");
        Assert.True(enterN < At(normalize, "if (waited) SetProgressBarText(AppStrings.Prog_NormalizingAudio);", enterN));
        // The menu click only opens the dialog; the loop lives in ApplyEqualizerSettingsToTargetsAsync.
        Assert.Matches(@"ApplyEqSettingsMenuItem_Click\(object sender, object e\)\s*\{\s*await OpenEqualizerWorkflowAsync\(\);\s*\}", menu);
    }

    [Fact] // [EDGE-energy-score-16]
    public void GetFromSCD_ChecksTokenBeforeStore()
    {
        string det = Src("Utils/EnergyDetector.cs");
        string core = Method(det, "internal static EnergyCached GetOrAnalyse");
        Assert.True(At(core, "analyse()") < At(core, "ct.ThrowIfCancellationRequested();") && At(core, "ct.ThrowIfCancellationRequested();") < At(core, "store("));
        string get = Method(det, "internal static EnergyCached GetFromSCD");
        Assert.Contains("EnergyOggAnalysis.Analyze(p, ct)", get);
        Assert.Contains("), ct);", get);
        string ogg = Src("Tools/EnergyOggAnalysis.cs");
        Assert.True(At(ogg, "ct.ThrowIfCancellationRequested();") < At(ogg, "reader.Read(buffer"));
    }

    [Fact] // [AC-energy-score-1] [EDGE-energy-score-17]
    public void Import_AllThreeCallersBuildContext_ApplyBeforeSave()
    {
        string pl = Src("Playlist.cs");
        string create = Method(pl, "public static void Create(");
        Assert.True(At(create, "var energy = EnergyContext();") < At(create, "AddFiles(playlistName, group, file, referenced, energy);"));
        Assert.True(At(create, "AddFiles(playlistName, group, file, referenced, energy);") < At(create, "ApplyEnergyTags(energy);")
            && At(create, "ApplyEnergyTags(energy);") < At(create, "group.Upsert();"));
        foreach (var (sig, call) in new[] {
            ("public void Add(string[] fileNames", "AddFiles(Name, this, file, referenced, options?.MeasureEnergy == false ? null : energy, expectedModRoot, options);"),
            ("public void Insert(string[] fileNames", "AddFiles(Name, this, file, referenced, energy);") })
        {
            string m = Method(pl, sig);
            Assert.True(At(m, "var energy = EnergyContext();") < At(m, call), sig);
            Assert.True(At(m, "ApplyEnergyTags(energy);") < At(m, "Save();"), sig);
        }
        Assert.Equal(3, Regex.Matches(pl, @"AddFiles\(").Count - 1); // the three callers plus the definition
        string addFiles = Method(pl, "static Option AddFiles(");
        Assert.True(At(addFiles, "OptionStatsNaming.UpdateName(opt, bpm, key, duration);") < At(addFiles, "EnergyDetector.GetFromSCD(targetRelative, CancellationToken.None)"));
        Assert.Contains("catch { energy.Failed(opt, id); }", addFiles);
        Assert.Contains("try { energy.ApplyTags(OptionStatsNaming.Parts.FromSettings()); }", Method(pl, "private static void ApplyEnergyTags("));
    }

    [Fact] // [AC-energy-score-2] [EDGE-energy-score-1]
    public void StatsPass_EnergyWired()
    {
        string stats = Src("ui/MainWindow.Stats.cs");
        Assert.Contains("&& EnergyDetector.TryGetCached(rel).IsDone;", Method(stats, "private static bool HasAllStats("));
        Assert.Contains("(Func<string, CancellationToken, bool>)DetectOne", stats);
        string apply = Method(stats, "private async Task<(int Renamed, int Saved, int KeptHandPlaced, EnergyLibraryState? Energy)> ApplyStatsNamesAsync(");
        Assert.True(At(apply, "Playlists.Values.Where(pl => pl.Options != null).SelectMany(pl => pl.Options).ToList()") < At(apply, "await Task.Run("), "library read on the UI thread");
        Assert.DoesNotContain("SongTargets", apply); // no per-song registry reads
        // Only songs the run actually tried can leave the coverage total.
        string run = Method(stats, "private async Task RunStatsPassAsync");
        Assert.Contains("skipped = s.Skipped;", run);
        Assert.Contains("EnergyLibrary.TriedFailures(failed, skipped));", run);
        Assert.Contains("EnergyLibrary.FromCaches(library, modRoot, baseline, tried)", apply);
        Assert.Contains("CachedOf(rel) with { Energy = state.ScoreOf(", apply);
        Assert.Contains("StatsRename.ExpectedNamesWithCounts(", apply);
    }

    [Fact] // [AC-energy-score-2] [EDGE-energy-score-36]
    public void StatsSummary_ReportsCoverage()
    {
        string stats = Src("ui/MainWindow.Stats.cs");
        string run = Method(stats, "private async Task RunStatsPassAsync");
        Assert.Contains("EnergySummaryNotes(energyState, rerankEnergy ? keptHandPlaced : 0, Settings.ShowEnergyInName)", run);
        Assert.Contains("targets.Count - failedSongs.Count, targets.Count, errors, notes);", run);
        string notes = Method(stats, "internal static List<string> EnergySummaryNotes(");
        Assert.Contains("AppStrings.RerankLibraryTooSmall(", notes);
        Assert.Contains("AppStrings.RerankNeedsCoverage(state.Cached, state.Total - state.Excluded)", notes);
        Assert.Contains("if (notes is { Count: > 0 }) content += ", Src("ui/MainWindow.cs"));
    }

    [Fact] // [AC-energy-score-4] [EDGE-energy-score-38] [EDGE-energy-score-18] [EDGE-energy-score-2]
    public void Rerank_MenuChecksAndMode()
    {
        string click = Method(Src("ui/MainWindow.Energy.cs"), "private async void RerankEnergyMenuItem_Click");
        int running = At(click, "if (_statsGate.IsRunning)"), none = At(click, "AppStrings.Dlg_NoSongs"),
            off = At(click, "if (!Settings.ShowEnergyInName)"), confirm = At(click, "AppStrings.RerankEnergyConfirm(targets.Count)"),
            start = At(click, "StartStatsRun(targets, StatsPassKind.Manual, rerankEnergy: true)");
        Assert.True(running < none && none < off && off < confirm && confirm < start);
        Assert.Contains("if (confirm != ContentDialogResult.Primary) return;", click);
        string menu = Src("ui/MainWindow.ContextMenu.cs");
        Assert.Equal(2, Regex.Matches(menu, @"updateMetadata\.Click \+= UpdateMetadataMenuItem_Click;").Count);
        Assert.Contains("if (Settings.ShowEnergyInName && _statsGate.TryBegin(StatsPassKind.Manual, out var rerank))",
            Src("ui/MainWindow.UpdateMetadata.cs"));
        string run = Method(Src("ui/MainWindow.Stats.cs"), "private async Task RunStatsPassAsync");
        Assert.Contains("var mode = rerankEnergy ? StatsRenameMode.RerankEnergy", run);
        Assert.Contains("if (!rerankEnergy && Settings.AiScoreEnabled) await RunAiScorePhaseAsync(targets);", run);
    }

    private static readonly string[] Langs = ["de-DE", "en-US", "es-ES", "fr-FR", "nl-NL", "sv-SE", "zh-Hans"];

    [Fact] // [AC-energy-score-5]
    public void Settings_EnergyCheckbox_WiredAndLocalised()
    {
        Assert.Contains("x:Name=\"ShowEnergyInNameCheckBox\" x:Uid=\"ShowEnergyInNameCheckBox\"", Src("ui/SettingsDialog.xaml"));
        string dlg = Src("ui/SettingsDialog.xaml.cs");
        Assert.Contains("ShowEnergyInNameCheckBox.IsChecked = Settings.ShowEnergyInName;", dlg);
        Assert.Contains("|| Settings.ShowEnergyInName != (ShowEnergyInNameCheckBox.IsChecked == true);", dlg);
        Assert.Contains("Settings.ShowEnergyInName = ShowEnergyInNameCheckBox.IsChecked == true;", dlg);
        Assert.Contains("ToolTipService.SetToolTip(ShowEnergyInNameCheckBox, AppStrings.Get(\"ShowEnergyInName_Tip\"));", dlg);
        Assert.Contains("ReadNameFlag(\"ShowEnergyInName\")", Src("Settings.cs"));
        Assert.Contains("Settings.ShowEnergyInName)", Src("Utils/OptionStatsNaming.cs"));
        foreach (var lang in Langs)
        {
            string resw = Src($"Strings/{lang}/Resources.resw");
            foreach (var key in new[] { "ShowEnergyInNameCheckBox.Content", "ShowEnergyInName_Tip", "Prog_WaitingForLibraryScan", "Menu_RerankEnergy",
                         "Dlg_RerankEnergy_Title", "Dlg_RerankEnergy_Content", "Summary_RerankEnergy", "Rerank_KeptHandPlaced",
                         "Rerank_NeedsCoverage", "Rerank_LibraryTooSmall", "Rerank_EnergyOff" })
                Assert.True(resw.Contains($"<data name=\"{key}\""), $"{lang}: {key}");
        }
    }

    [Fact] // [AC-energy-score-5]
    public void RefreshStatNames_PassesEnergyAddOnly()
    {
        string refresh = Method(Src("Library.cs"), "public static List<string> RefreshStatNames()");
        Assert.True(At(refresh, "EnergyLibrary.FromCaches(") < At(refresh, "foreach (var playlist in all.Values)"), "one ranking per pass");
        Assert.Contains("energy?.ScoreOf(AiScoreCache.Key(Path.Combine(modRoot, rel))),", refresh);
        // The energy UpdateName overload only adds a tag (EnergyNamingTests.AddOnly_HandTagSurvives).
        Assert.Contains("option.Name = b + (HasEnergy(b) ? \"\" : EnergyPart(energy, parts))", Src("Utils/OptionStatsNaming.cs"));
    }
}
