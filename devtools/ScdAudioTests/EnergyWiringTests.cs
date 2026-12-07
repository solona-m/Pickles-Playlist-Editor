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
            Assert.True(At(body, "scd.Write(w);") < At(body, "EnergyDetector.Forget(fullScdPath);"), helper);
        }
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
}
