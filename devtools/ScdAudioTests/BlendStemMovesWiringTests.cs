using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace ScdAudioTests;

/// <summary>Stem moves wiring: the transition panel, its handlers and strings, read as source (the user clicks the UI through).</summary>
public sealed class BlendStemMovesWiringTests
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

    private static string Moves() => Src("ui/MainWindow.BlendStemMoves.cs");
    private static string Pads() => Src("ui/MainWindow.BlendStemPads.cs");
    private static string Pane() => Src("ui/MainWindow.BlendQueue.cs");
    private static string Blend() => Src("ui/MainWindow.Blend.cs");
    private static string Xaml() => Src("ui/MainWindow.xaml");
    private static string Renderer() => Src("Utils/Blend/BlendRenderer.cs");

    private static string Flyout()
    {
        string x = Xaml();
        int i = At(x, "<Flyout x:Name=\"BlendStemsFlyout\"");
        return x[i..(At(x, "</Flyout>", i) + 9)];
    }

    [Fact] // [AC-blend-stem-moves-2]
    public void Pads_RealButtonsWithNames()
    {
        string f = Flyout(), pads = Pads();
        foreach (var s in new[] { "Drums", "Bass", "Vocals", "Other" })
        {
            Assert.Contains($"<Button x:Name=\"BlendPad{s}\" Click=\"BlendStemPad_Click\" MinWidth=\"88\" MinHeight=\"44\"/>", f);
            Assert.True(At(f, $"x:Name=\"BlendPad{s}\"") < At(f, $"x:Name=\"BlendPad{s}Strip\""), s + ": strip under its pad");
        }
        string init = Method(pads, "private void InitBlendStemPads()");
        Assert.Contains("new ToggleButton { Tag = p, MinWidth = 44, MinHeight = 44 }", init);
        Assert.Contains("b.Click += BlendStemBar_Click;", init);
        string paint = Method(pads, "private void RefreshBlendStemPads(StemMoves moves, StemMoves auto, int bars, int autoBars)");
        Assert.Contains("AutomationProperties.SetName(pad, AppStrings.BlendPadName(", paint);
        Assert.Contains("AutomationProperties.SetName(t, AppStrings.BlendPadName(", paint);
        Assert.Contains("BlendStemsText.PadBrushKey(kind)", paint);
        Assert.Contains("pad.Background = b;", paint);
        Assert.Contains("pad.ClearValue(Control.BackgroundProperty);", paint);
        Assert.Contains("strip.Visibility = kind is StemMoveKind.Cut or StemMoveKind.Echo ? Visibility.Visible : Visibility.Collapsed;", paint); // [EDGE-blend-stem-moves-30]
        Assert.Contains("t.IsChecked = p == StemMoveInfo.Point(m);", paint);
    }

    [Fact] // [AC-blend-stem-moves-1]
    public void Flyout_Layout()
    {
        string x = Xaml(), f = Flyout();
        int row = At(x, "<Button Click=\"BlendStemsButton_Click\"");
        string button = x[row..At(x, "</Button>", row)];
        Assert.Contains("Visibility=\"{x:Bind HasNext, Mode=OneWay}\"", button);
        Assert.Contains("AutomationProperties.Name=\"{x:Bind StemsName, Mode=OneWay}\"", button);
        Assert.Contains("<TextBlock Text=\"{x:Bind StemsText, Mode=OneWay}\" TextWrapping=\"Wrap\"/>", button); // long rows wrap in the 340 px pane
        int stems = At(x, "<MenuFlyoutItem Tag=\"Stems\" Click=\"BlendRowMenuItem_Click\"");
        Assert.True(At(x, "Tag=\"MoveDown\"") < stems && stems < At(x, "Tag=\"Remove\""));
        Assert.Contains("OpenBlendStems(item, anchor);", Method(Moves(), "private void BlendStemsButton_Click("));
        Assert.Contains("BlendStemsFlyout.ShowAt(anchor);", Method(Moves(), "private void OpenBlendStems("));
        string[] order = { "x:Name=\"BlendStemsTitle\"", "x:Uid=\"BlendStemsLengthLabel\"", "x:Name=\"BlendLenDefault\"", "x:Name=\"BlendLen64\"",
            "x:Name=\"BlendStemsPadsViewButton\"", "x:Name=\"BlendStemsListViewButton\"", "x:Name=\"BlendStemsPadsPanel\"", "x:Name=\"BlendPadDrums\"",
            "x:Name=\"BlendPadBass\"", "x:Name=\"BlendPadVocals\"", "x:Name=\"BlendPadOther\"", "x:Name=\"BlendStemsListPanel\"",
            "x:Name=\"BlendStemsResetButton\"", "x:Name=\"BlendStemsHint\"" };
        for (int i = 1; i < order.Length; i++) Assert.True(At(f, order[i - 1]) < At(f, order[i]), order[i - 1] + " before " + order[i]);
        Assert.Contains("TextWrapping=\"Wrap\"", f[At(f, "x:Name=\"BlendStemsHint\"")..]);
    }

    [Fact] // [AC-blend-stem-moves-2] [EDGE-blend-stem-moves-29]
    public void Flyout_LengthViewListAndWidth()
    {
        string f = Flyout();
        Assert.Contains("<Setter Property=\"MaxWidth\" Value=\"400\"/>", f);
        foreach (var (name, tag) in new[] { ("BlendLenDefault", "0"), ("BlendLen8", "8"), ("BlendLen16", "16"), ("BlendLen32", "32"), ("BlendLen64", "64") })
            Assert.Matches($"<ToggleButton x:Name=\"{name}\" Tag=\"{tag}\"[^>]*Click=\"BlendStemsLength_Click\" MinWidth=\"44\" MinHeight=\"44\"/>", f);
        Assert.Contains("x:Name=\"BlendStemsPadsViewButton\" x:Uid=\"BlendStemsPadsViewButton\"", f);
        Assert.Contains("x:Name=\"BlendStemsListViewButton\" x:Uid=\"BlendStemsListViewButton\"", f);
        Assert.Equal(2, Regex.Matches(f, "Click=\"BlendStemsView_Click\" MinWidth=\"64\" MinHeight=\"44\"").Count);
        foreach (var s in new[] { "Drums", "Bass", "Vocals", "Other" })
            Assert.True(At(f, "x:Name=\"BlendStemsListPanel\"") < At(f, $"x:Name=\"BlendStem{s}Box\""));
        Assert.True(At(f, "x:Name=\"BlendStemsTitle\"") < At(f, "BlendStemsLengthLabel") && At(f, "BlendStemsLengthLabel") < At(f, "BlendStemsPadsPanel")
            && At(f, "BlendStemsPadsPanel") < At(f, "BlendStemsListPanel") && At(f, "BlendStemsListPanel") < At(f, "BlendStemsResetButton"));
        Assert.Contains("x:Name=\"BlendStemsHint\" x:Uid=\"BlendStemsHint\"", f);
    }

    [Fact] // [AC-blend-stem-moves-1] [EDGE-blend-stem-moves-29]
    public void ViewSwitch_Persisted()
    {
        string m = Moves(), settings = Src("Settings.cs");
        Assert.Contains("internal const bool BlendStemsPadsDefault = true;", settings);
        Assert.Contains("ParseFlag(Registry.CurrentUser.OpenSubKey(s_subKey)?.GetValue(\"BlendStemsPads\"), BlendStemsPadsDefault)", settings);
        Assert.Contains("catch { return BlendStemsPadsDefault; }", settings);
        string view = Method(m, "private void BlendStemsView_Click(");
        Assert.True(At(view, "Settings.BlendStemsPads = sender == BlendStemsPadsViewButton;") < At(view, "ApplyBlendStemsView();"));
        string apply = Method(m, "private void ApplyBlendStemsView()");
        Assert.Contains("bool pads = Settings.BlendStemsPads;", apply);
        Assert.Contains("BlendStemsPadsPanel.Visibility = pads ? Visibility.Visible : Visibility.Collapsed;", apply);
        Assert.Contains("BlendStemsListPanel.Visibility = pads ? Visibility.Collapsed : Visibility.Visible;", apply);
        Assert.Contains("ApplyBlendStemsView();", Method(m, "private void InitBlendStemMoves()"));
    }

    [Fact] // [EDGE-blend-stem-moves-11] [EDGE-blend-stem-moves-32]
    public void Handlers_RepaintUnlessStale()
    {
        string m = Moves(), p = Pads();
        foreach (var (src, sig) in new[] { (p, "private void BlendStemPad_Click("), (p, "private void BlendStemBar_Click("), (m, "private void BlendStemsLength_Click("),
                     (m, "private void BlendStemsView_Click("), (m, "private void BlendStemsResetButton_Click("), (m, "private void BlendStemBox_Changed(") })
        {
            string body = Method(src, sig);
            Assert.True(At(body, "if (ApplyHandover(") < At(body, "RefreshBlendStemsPanel();"), sig);
        }
        string apply = Method(m, "private bool ApplyHandover(Handover h)");
        Assert.Contains("if (_blendStemsTarget is not { } target || !StemsTargetCurrent()) { BlendStemsFlyout.Hide(); return false; }", apply);
        Assert.True(At(apply, "_blendQueue.SetHandoverAfter(target, h);") < At(apply, "return true;"));
        Assert.DoesNotContain("RefreshBlendStemsPanel", apply);
    }

    [Fact] // [EDGE-blend-stem-moves-11]
    public void StalePanel_Hides()
    {
        string m = Moves();
        Assert.Contains("_blendQueue.Changed += CloseBlendStemsIfStale;", Method(m, "private void InitBlendStemMoves()"));
        Assert.Contains("if (BlendStemsFlyout.IsOpen) return; // reopened on another row", Method(m, "private void BlendStemsFlyout_Closed("));
        Assert.Contains("if (_blendStemsTarget != null && !StemsTargetCurrent()) BlendStemsFlyout.Hide();", Method(m, "private void CloseBlendStemsIfStale()"));
        string cur = m[At(m, "private bool StemsTargetCurrent()")..];
        Assert.Contains("BlendJob.PairKeyComparer.Instance.Equals(p, open)", cur[..At(cur, ";")]);
    }

    [Fact] // [EDGE-blend-stem-moves-1] [EDGE-blend-stem-moves-10]
    public void RunGuards()
    {
        string m = Moves();
        Assert.Contains("if (_blendRunning || _blendQueue.PairAfter(item) is not { } pair) return;", Method(m, "private void OpenBlendStems("));
        Assert.Contains("if (_fillingStemBoxes || !_blendPaneReady || _blendRunning) return false;", Method(m, "private bool ApplyHandover("));
        Assert.Contains("if (_blendRunning) BlendStemsFlyout.Hide();", Method(Pane(), "private void RefreshBlendGate("));
        Assert.Contains("_blendQueue.HasNext(_blendRowTarget) && !_blendRunning", Pane());
    }

    [Fact] // [EDGE-blend-stem-moves-12]
    public void Repaint_Guarded()
    {
        string paint = Method(Moves(), "private void RefreshBlendStemsPanel()");
        int on = At(paint, "_fillingStemBoxes = true;");
        Assert.True(on < At(paint, "box.SelectedIndex =") && on < At(paint, "RefreshBlendStemPads(h.Moves, auto, bars, autoBars);"));
        Assert.Contains("finally { _fillingStemBoxes = false; }", paint);
        Assert.Contains("if (_fillingStemBoxes) return;", Method(Moves(), "private void BlendStemBox_Changed("));
        Assert.True(At(paint, "box.SelectedIndex = -1;") < At(paint, "box.SelectedIndex = (int)h.Moves[stem];")); // [EDGE-blend-stem-moves-31] relabels the closed box
    }

    [Fact] // [AC-blend-stem-moves-13] [EDGE-blend-stem-moves-26] [EDGE-blend-stem-moves-31]
    public void Labels_FollowEffectiveLength()
    {
        string m = Moves();
        Assert.Contains("private int EffectiveBars(Handover h) => h.Bars ?? BlendOptionsFromPane().Bars;", m);
        string paint = Method(m, "private void RefreshBlendStemsPanel()");
        Assert.Contains("int bars = EffectiveBars(h);", paint);
        Assert.Contains("AppStrings.BlendMoveName((StemMove)it.Tag, bars)", paint);
        string rows = Method(m, "private void RefreshBlendStemsRows()");
        Assert.Contains("AppStrings.BlendHandoverRow(", rows);
        Assert.Contains("h.Bars == null ? AppStrings.BlendLengthDefault(paneBars) : AppStrings.BlendBars(bars)", rows);
        string refresh = Method(Pane(), "private void RefreshBlendPane()");
        Assert.Contains("foreach (var item in _blendQueue.Items)", refresh);
        Assert.Contains("RefreshBlendStemsRows();", refresh);
        Assert.Contains("RefreshBlendStemsPanel();", Method(Pane(), "private void BlendOptions_Changed("));
    }

    [Fact] // [AC-blend-stem-moves-6]
    public void Go_PassesHandoverSnapshot()
    {
        Assert.Contains("BlendOptionsFromPane(), BlendAiStemsCheckBox.IsChecked == true) { Handovers = _blendQueue.Handovers() }", Pane());
        string models = Src("Utils/Blend/BlendModels.cs");
        Assert.Contains("record BlendRequest(string Name, IReadOnlyList<BlendSource> Sources, BlendOptions Options, bool AiStems = false)", models);
        Assert.Contains("Handovers { get; init; }", models);
    }

    [Fact] // [AC-blend-stem-moves-9]
    public void BlendIt_Unchanged()
    {
        string it = Src("ui/MainWindow.BlendIt.cs");
        Assert.Contains("new BlendRequest(mixName, group, options, stems), modRoot", it);
        Assert.DoesNotContain("Handovers", it);
        Assert.DoesNotContain("PairBars", it);
    }

    [Fact] // [AC-blend-stem-moves-12]
    public void PaneBars64()
    {
        Assert.Contains("private static readonly int[] BarChoices = { 8, 16, 32, 64 };", Pane());
        Assert.Contains("private const int DefaultBars = 32;", Pane());
        Assert.Contains("internal static readonly int[] HandoverBars = { 8, 16, 32, 64 };", Src("Utils/Blend/BlendPreview.cs"));
        Assert.Contains("BlendPreview.EstimateLength(durations, bpms, BlendOptionsFromPane(), _blendQueue.PairBars())", Pane()); // [AC-blend-stem-moves-7]
    }

    [Fact] // [AC-blend-stem-moves-8]
    public void Summary_PlannedBarLabels()
    {
        string s = Method(Blend(), "private static string Summary(string songName, BlendRender render)");
        int ai = At(s, "AppStrings.BlendAiStems(reason);");
        Assert.True(ai < At(s, "render.StemTransitions.Contains(i - 1)"));
        Assert.True(ai < At(s, "RenderedMovesText(t.Moves, t.AutoMoves, t.Bars)"));
        Assert.Contains("AppStrings.BlendStemMovesUnused(reason)", s);
    }

    [Fact] // [AC-blend-stem-moves-5] [AC-blend-stem-moves-11]
    public void Emit_TailOrder()
    {
        string emit = Method(Renderer(), "private void Emit(Span<float> stereo)");
        int tails = At(emit, "if (_tails.Count > 0) MixTails(stereo);");
        Assert.True(tails < At(emit, "_emitted += stereo.Length / 2;"));
        Assert.True(At(emit, "_emitted += stereo.Length / 2;") < At(emit, "WriteLimited("));
        string mix = Method(Renderer(), "private void MixTails(Span<float> stereo)");
        Assert.Contains("long from = _emitted, to = _emitted + stereo.Length / 2;", mix);
    }

    [Fact] // [EDGE-blend-stem-moves-20]
    public void EchoStartSend_BoundsChecked()
    {
        string r = Renderer();
        string send = Method(r, "private static float[] EchoSend(");
        Assert.Contains("if (si < 0 || si >= buf8.Length / 8) continue;", send);
        string stems = Method(r, "private void BeatMatchedStems(");
        Assert.Contains("if (beat == 0) AddEcho(t, 0, EchoSend(sA, -lag, (int)extraA, stem, ga));", stems);
        Assert.Equal(1, Regex.Matches(r, "AddEcho\\(t, 0,").Count); // only on the stems engine
    }

    [Fact] // [EDGE-blend-stem-moves-17]
    public void Blend_KeepsQueueAndChoices()
    {
        string b = Blend();
        Assert.DoesNotContain("_blendQueue.Clear", b);
        Assert.DoesNotContain("SetHandoverAfter", b);
    }

    private static readonly string[] Langs = { "de-DE", "en-US", "es-ES", "fr-FR", "nl-NL", "sv-SE", "zh-Hans" };

    private static readonly string[] Keys =
    {
        "BlendStem_Drums", "BlendStem_Bass", "BlendStem_Vocals", "BlendStem_Other", "BlendMove_Auto", "BlendMove_Fade", "BlendMove_CutAtStart",
        "BlendMove_CutAtEnd", "Blend_StemsRow", "Blend_StemMoveItem", "Blend_StemsTitle", "BlendStemsResetButton.Content", "Blend_StemMoves",
        "Blend_StemMovesUnused", "Blend_StemsRowName", "BlendQueue_Stems", "BlendStemsHint.Text", "BlendMove_CutAtBar", "BlendMove_EchoAtStart",
        "BlendMove_EchoAtBar", "BlendMove_EchoAtEnd", "BlendKind_Cut", "BlendKind_Echo", "Blend_BarStart", "Blend_BarEnd", "BlendStemsLengthLabel.Text",
        "BlendLength_Default", "Blend_LengthButtonName", "Blend_LengthDefault", "BlendStemsPadsViewButton.Content", "BlendStemsListViewButton.Content",
        "Blend_HandoverRow", "Blend_PadName",
    };

    private static Dictionary<string, string> Resw(string lang) =>
        XDocument.Load(Path.Combine(RuntimeTargetTests.RepoRoot(), "Strings", lang, "Resources.resw")).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

    private static string[] Holes(string v) => Regex.Matches(v, @"\{\d\}").Select(x => x.Value).OrderBy(x => x).ToArray();

    [Fact] // [AC-blend-stem-moves-10]
    public void Strings_AllLanguages()
    {
        Assert.Equal(33, Keys.Length);
        var en = Resw("en-US");
        foreach (var lang in Langs)
        {
            var d = Resw(lang);
            foreach (var k in Keys)
            {
                Assert.True(d.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v), $"{lang} {k}");
                Assert.Equal(Holes(en[k]), Holes(v!));
            }
            foreach (var gone in new[] { "BlendMove_CutAtQuarter", "BlendMove_CutAtHalf", "BlendMove_CutAtThreeQuarters" })
                Assert.False(d.ContainsKey(gone), $"{lang} {gone}");
        }
        foreach (var (k, v) in new[]
        {
            ("BlendStem_Other", "Melody"), ("BlendMove_CutAtBar", "Cut at bar {0}"), ("BlendMove_EchoAtStart", "Echo out at the start"),
            ("BlendMove_EchoAtBar", "Echo out at bar {0}"), ("BlendMove_EchoAtEnd", "Echo out at the end"), ("BlendKind_Cut", "Cut"), ("BlendKind_Echo", "Echo"),
            ("Blend_BarStart", "start"), ("Blend_BarEnd", "end"), ("BlendStemsLengthLabel.Text", "Length"), ("BlendLength_Default", "Default"),
            ("Blend_LengthButtonName", "Transition length: {0}"), ("Blend_LengthDefault", "{0} bars (default)"), ("BlendStemsPadsViewButton.Content", "Pads"),
            ("BlendStemsListViewButton.Content", "List"), ("Blend_HandoverRow", "{0} · {1}"), ("Blend_PadName", "{0}: {1}"),
            ("Blend_StemsRowName", "Transition from {0} into {1}: {2}"), ("BlendQueue_Stems", "Transition to the next song…"),
        })
            Assert.Equal(v, en[k]);
        Assert.Contains("Stem choices apply only to beat-matched transitions, and only when Separate stems is on.", en["BlendStemsHint.Text"]);
        foreach (var m in Enum.GetValues<Pickles_Playlist_Editor.Utils.Blend.StemMove>())
            Assert.True(en.ContainsKey(Pickles_Playlist_Editor.BlendStemsText.MoveKey(m)), m.ToString());
        foreach (var s in Enum.GetValues<Pickles_Playlist_Editor.Utils.Blend.Stem>())
            Assert.True(en.ContainsKey(Pickles_Playlist_Editor.BlendStemsText.StemKey(s)), s.ToString());
        string app = Src("ui/AppStrings.cs");
        foreach (var a in new[] { "BlendMoveName(", "BlendKindName(", "BlendHandoverRow(", "BlendLengthDefault(", "BlendLengthButtonName(", "BlendPadName(",
                     "Blend_BarStart =>", "Blend_BarEnd =>", "BlendLength_Default =>" })
            Assert.Contains("public static string " + a, app);
    }
}
