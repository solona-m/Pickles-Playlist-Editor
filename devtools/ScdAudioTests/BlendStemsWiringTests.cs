using System.Text.RegularExpressions;
using Xunit;

namespace ScdAudioTests;

/// <summary>Source-level wiring of Blend's AI stems (UI code can't run headless here).</summary>
public class BlendStemsWiringTests
{
    private static string Root() => RuntimeTargetTests.RepoRoot();
    private static string Src(string rel) => File.ReadAllText(Path.Combine(Root(), rel)).Replace("\r\n", "\n");

    internal static string Method(string src, string signature)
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

    internal static int At(string s, string needle, int from = 0)
    {
        int i = s.IndexOf(needle, from, StringComparison.Ordinal);
        Assert.True(i >= 0, "not found: " + needle);
        return i;
    }

    [Fact] // [AC-blend-ai-stems-10]
    public void Licence_ShippedAndNoticed()
    {
        string lic = Src("licenses/Demucs-MIT.txt");
        Assert.StartsWith("MIT License", lic);
        Assert.Contains("Copyright (c) Meta Platforms, Inc. and affiliates.", lic);
        Assert.Contains(@"<None Include=""licenses\*.txt"" CopyToOutputDirectory=""PreserveNewest"" />", Src("Pickles Playlist Editor.csproj"));
        string notices = Src("THIRD-PARTY-NOTICES.md");
        Assert.Contains("## HTDemucs model (downloaded only when Blend separates stems)", notices);
        Assert.Contains("licenses/Demucs-MIT.txt", notices);
        Assert.Contains("8726e21a993978c7ba086d3872e7608d7d5bfca646ca4aca459ffda844faa8b4", notices);
        string check = Src("devtools/CheckBuildOutput.ps1");
        Assert.Contains("'Demucs-MIT.txt'", check);
        Assert.Contains("no model files in payload", check);
        string notes = Src("devtools/aiscan/release-notes.md");
        Assert.Contains("## HTDemucs model (`htdemucs.onnx`, tag `aiscan-v2`)", notes);
        Assert.Contains("Copyright (c) Meta Platforms, Inc. and affiliates.", notes);
        Assert.Contains("--title \"AI assets ($env:TAG)\"", Src(".github/workflows/upload-aiscan.yml"));
    }

    [Fact] // [AC-blend-ai-stems-10]
    public void ExportScript_PinsAndTolerances()
    {
        string s = Src("devtools/aiscan/export_htdemucs.py");
        Assert.Contains("https://dl.fbaipublicfiles.com/demucs/hybrid_transformer/955717e8-8726e21a.th", s);
        Assert.Contains("check_hash=True", s);
        Assert.Contains("set_fastpath_enabled(False)", s);
        Assert.Contains("opset_version=17", s);
        Assert.Contains("d_spec > 5e-4 or d_time > 1e-4", s);
        Assert.Contains("DEMUCS_VERSION = \"4.1.0\"", s);
        Assert.Contains("from demucs.states import load_model", s);
        Assert.Contains("input_names=[\"mix\", \"spec\"], output_names=[\"time\", \"spec_out\"]", s);
        Assert.Matches(new Regex(@"out \* std\)\.numpy\(\)"), Src("devtools/aiscan/make_stems_reference.py")); // no +mean on stems
    }

    [Fact] // [AC-blend-ai-stems-2] [EDGE-blend-ai-stems-43]
    public void DefaultOn_SettingAndCheckbox()
    {
        string settings = Src("Settings.cs");
        Assert.Contains("internal const bool BlendAiStemsDefault = true;", settings);
        Assert.Contains("ParseFlag(Registry.CurrentUser.OpenSubKey(s_subKey)?.GetValue(\"BlendAiStems\"), BlendAiStemsDefault)", settings);
        Assert.Contains("catch { return BlendAiStemsDefault; }", settings);
        Assert.Matches(@"x:Name=""BlendAiStemsCheckBox""[^>]*IsChecked=""True""", Src("ui/MainWindow.xaml"));
        Assert.True(Pickles_Playlist_Editor.Settings.ParseFlag(null, Pickles_Playlist_Editor.Settings.BlendAiStemsDefault));
        Assert.True(Pickles_Playlist_Editor.Settings.ParseFlag("garbage", Pickles_Playlist_Editor.Settings.BlendAiStemsDefault));
        Assert.False(Pickles_Playlist_Editor.Settings.ParseFlag(0, Pickles_Playlist_Editor.Settings.BlendAiStemsDefault));
    }

    [Fact] // [EDGE-blend-ai-stems-42]
    public void Checkbox_PersistedSetting()
    {
        string ui = Src("ui/MainWindow.BlendStems.cs");
        Assert.Contains("BlendAiStemsCheckBox.IsChecked = Settings.BlendAiStems;", Method(ui, "private void InitBlendStems()"));
        string changed = Method(ui, "private void BlendAiStems_Changed(");
        Assert.Contains("if (_initStems || !_blendPaneReady) return;", changed);
        Assert.Contains("bool on = BlendAiStemsCheckBox.IsChecked == true;", changed);
        Assert.Contains("Settings.BlendAiStems = on;", changed);
        Assert.Matches(@"Checked=""BlendAiStems_Changed"" Unchecked=""BlendAiStems_Changed""", Src("ui/MainWindow.xaml"));
        Assert.Contains("InitBlendStems();", Method(Src("ui/MainWindow.BlendQueue.cs"), "private void InitBlendPane()"));
    }

    [Fact] // [AC-blend-ai-stems-2]
    public void DoBlend_CreatesResolverBeforeTaskRun_PassesAiStems()
    {
        string go = Method(Src("ui/MainWindow.Blend.cs"), "private async Task DoBlendAsync(BlendRequest request)");
        int create = At(go, "var stems = request.AiStems ? CreateStemsResolver() : null;");
        Assert.True(create < At(go, "await Task.Run(() => BlendJob.Run(request, modRoot, progress, cts.Token, resolveStems: stems == null ? null : stems.Resolve))"));
        Assert.Contains("BlendPhase.Separating => StemsProgressText(p),", go);
        Assert.Contains("BlendOptionsFromPane(), BlendAiStemsCheckBox.IsChecked == true)", Src("ui/MainWindow.BlendQueue.cs"));
        string resolver = Method(Src("ui/MainWindow.BlendStems.cs"), "private StemsResolver CreateStemsResolver()");
        foreach (var need in new[] { "StemThreading.Memory().Total", "ThreadPriorityScope.BelowNormal()", "service.IsReady()", "queue.TryEnqueue(",
                     "new ContentDialogOptInUi(() => this.Content.XamlRoot, ShowGatedAsync, AiAssetKind.Stems)", "AiAssets.Stems", "SetBusyOverlayVisible", "ApplyStemsOutcome" })
            Assert.Contains(need, resolver);
        Assert.Contains("new AiAssetDownloadService(AiAssets.Stems)", Src("ui/MainWindow.BlendStems.cs"));
        Assert.Contains("_stemAssets?.Dispose();", Method(Src("ui/MainWindow.AiScore.cs"), "private void DisposeAiScore()"));
    }

    [Fact] // [AC-blend-ai-stems-3] [EDGE-blend-ai-stems-56]
    public void Summary_FallbackLineUsesReasonKey_UnlessSilent()
    {
        string ui = Src("ui/MainWindow.BlendStems.cs");
        string append = Method(ui, "private static void AppendStemsFallback(");
        Assert.Contains("if (render.StemsFallback == StemsFallback.None || render.StemsFallbackSilent) return;", append);
        Assert.Contains("AppStrings.BlendStemsFallback(StemsReasonText(render.StemsFallback))", append);
        Assert.Contains("AppStrings.StemsReason(BlendStemsText.ReasonKey(f))", ui);
        Assert.Contains("AppendStemsFallback(sb, render);", Method(Src("ui/MainWindow.Blend.cs"), "private static string Summary("));
    }

    [Fact] // [AC-blend-ai-stems-9]
    public void Summary_MarksStemTransitions()
    {
        string summary = Method(Src("ui/MainWindow.Blend.cs"), "private static string Summary(");
        Assert.True(At(summary, "int i = 0;") < At(summary, "foreach (var (from, to, t) in render.Transitions)"));
        Assert.Contains("if (render.StemTransitions.Contains(i++)) reason = AppStrings.BlendAiStems(reason);", summary);
        Assert.True(At(summary, "AppStrings.BlendDrumsFirst(reason)") < At(summary, "AppStrings.BlendAiStems(reason)"));
    }

    [Fact] // [EDGE-blend-ai-stems-38]
    public void OrtTelemetryOffBeforeSession()
    {
        string model = Src("Tools/HtDemucsModel.cs");
        int off = At(model, "OrtSetup.EnsureTelemetryOff();");
        Assert.True(off < At(model, "new SessionOptions"));
        Assert.True(off < At(model, "new InferenceSession("));
    }
}
