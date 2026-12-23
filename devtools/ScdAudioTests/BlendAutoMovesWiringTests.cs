using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace ScdAudioTests;

/// <summary>Auto picks wiring: the job stamps them, the panel shows them, the summary lists them (read as source).</summary>
public sealed class BlendAutoMovesWiringTests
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

    // An expression-bodied member: from its signature to the first ';' at the end of a line.
    private static string Expr(string src, string signature)
    {
        int i = src.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(i >= 0, "not found: " + signature);
        return src[i..(src.IndexOf(";\n", i, StringComparison.Ordinal) + 1)];
    }

    private static int At(string s, string needle, int from = 0)
    {
        int i = s.IndexOf(needle, from, StringComparison.Ordinal);
        Assert.True(i >= 0, "not found: " + needle);
        return i;
    }

    private static string Moves() => Src("ui/MainWindow.BlendStemMoves.cs");
    private static string Pads() => Src("ui/MainWindow.BlendStemPads.cs");
    private static string Job() => Src("Utils/Blend/BlendJob.cs");

    [Fact] // [AC-blend-auto-moves-7]
    public void Run_AlwaysResolvesAuto()
    {
        string run = Job();
        Assert.Contains("basePlan = BlendPlanner.Plan(", run);
        Assert.Contains("ApplyAuto(ApplyMoves(basePlan, choices)", run);
        Assert.Contains("AutoContexts(analysed.Select(x => (x.Src, x.Bpm, x.A.CamelotCode)).ToList(), req.Options)", run);
        Assert.Contains("analysed.Add((x.Src, x.Path, a, x.Bpm));", run);
        Assert.Contains("_moves = t.Rendered;", Src("Utils/Blend/StemWeights.cs"));
    }

    [Fact] // [AC-blend-auto-moves-7] [EDGE-blend-auto-moves-18]
    public void UiAndJob_CallTheSameBuilder()
    {
        string ui = Method(Moves(), "private AutoContext? AutoContextAfter(BlendQueueItem item)");
        foreach (var line in new[]
        {
            "int i = _blendQueue.Items.IndexOf(item);",
            "if (i < 0 || i + 1 >= _blendQueue.Items.Count) return null;",
            "var next = _blendQueue.Items[i + 1];",
            "var (bpmA, keyA) = CachedStats(item);",
            "var (bpmB, keyB) = CachedStats(next);",
            "return StemAuto.For(item.Source, next.Source, (bpmA, Camelot.Code(keyA)), (bpmB, Camelot.Code(keyB)), BlendOptionsFromPane());",
        })
            Assert.Contains(line, ui);
        Assert.Contains("using Pickles_Playlist_Editor.Utils;", Moves());
        Assert.Contains("StemAuto.For(songs[i].Src, songs[i + 1].Src, (songs[i].Bpm, songs[i].Camelot), (songs[i + 1].Bpm, songs[i + 1].Camelot), o)",
            Method(Job(), "internal static IReadOnlyList<AutoContext> AutoContexts("));
        Assert.Contains("BlendJob.PairKey(from, to)", Src("Utils/Blend/StemAuto.cs"));
        Assert.Contains("BPMDetector.TryGetCachedBpmAt(full), KeyDetector.TryGetCachedKeyAt(full)", Src("ui/MainWindow.BlendQueue.cs"));
        Assert.Contains("BPMDetector.TryGetCachedBpmAt(cacheKey), Camelot.Code(KeyDetector.TryGetCachedKeyAt(cacheKey))", Job());
    }

    [Fact] // [AC-blend-auto-moves-1] [EDGE-blend-auto-moves-11] [EDGE-blend-auto-moves-12] [EDGE-blend-auto-moves-19]
    public void Panel_ListAndPadsShowAutoPick()
    {
        string paint = Method(Moves(), "private void RefreshBlendStemsPanel()");
        foreach (var line in new[]
        {
            "var ctx = AutoContextAfter(target);",
            "var auto = ctx is { } c ? StemAuto.Pick(c) : default;",
            "int bars = EffectiveBars(h);",
            "int autoBars = BlendStemsText.PanelBars(bars, ctx?.Key ?? KeyRelation.Unknown);",
            "it.Content = (StemMove)it.Tag == StemMove.Auto ? AutoLabel(auto[stem], autoBars) : AppStrings.BlendMoveName((StemMove)it.Tag, bars);",
            "RefreshBlendStemPads(h.Moves, auto, bars, autoBars);",
        })
            Assert.Contains(line, paint);
        string pads = Method(Pads(), "private void RefreshBlendStemPads(StemMoves moves, StemMoves auto, int bars, int autoBars)");
        Assert.Contains("kind == StemMoveKind.Auto ? AutoLabel(auto[stem], autoBars) : AppStrings.BlendKindName(kind)", pads);
        Assert.Contains("TextWrapping = TextWrapping.Wrap", pads);
        Assert.Contains("AppStrings.BlendPadName(AppStrings.BlendStemName(stem), MoveLabel(m, auto[stem], bars, autoBars))", pads);
        Assert.Contains("BlendStemsText.StripBars(bars)", pads);
        Assert.Contains("pad.HorizontalAlignment = HorizontalAlignment.Stretch;", Method(Pads(), "private void InitBlendStemPads()"));
        string open = Method(Moves(), "private void OpenBlendStems(");
        Assert.True(At(open, "RefreshBlendStemsPanel();") < At(open, "BlendStemsFlyout.ShowAt(anchor);"));
        Assert.Contains("if (ApplyHandover(default)) RefreshBlendStemsPanel();", Method(Moves(), "private void BlendStemsResetButton_Click("));
    }

    [Fact] // [AC-blend-auto-moves-1] [EDGE-blend-auto-moves-14]
    public void MoveLabel_PrefixOnlyWhenPicked()
    {
        string auto = Expr(Moves(), "private static string AutoLabel(StemMove auto, int autoBars)");
        Assert.Contains("auto == StemMove.Auto", auto);
        Assert.Contains("? AppStrings.BlendMoveName(StemMove.Auto, autoBars) : AppStrings.BlendAutoAs(AppStrings.BlendMoveName(auto, autoBars))", auto);
        string move = Expr(Moves(), "private static string MoveLabel(StemMove chosen, StemMove auto, int bars, int autoBars)");
        Assert.Contains("chosen == StemMove.Auto ? AutoLabel(auto, autoBars) : AppStrings.BlendMoveName(chosen, bars)", move);
        Assert.Contains("return null;", Method(Moves(), "private AutoContext? AutoContextAfter(BlendQueueItem item)"));
        Assert.Contains("public static string BlendAutoAs(string move) => string.Format(_r.GetString(\"BlendMove_AutoAs\"), move);", Src("ui/AppStrings.cs"));
    }

    [Fact] // [AC-blend-auto-moves-1] [EDGE-blend-auto-moves-22]
    public void Rows_KeepCustomOnlyText()
    {
        string rows = Method(Moves(), "private void RefreshBlendStemsRows()");
        Assert.Contains("AppStrings.BlendStemsRow(StemMovesText(h.Moves, bars))", rows);
        Assert.DoesNotContain("AutoContextAfter(", rows);
        Assert.DoesNotContain("RenderedMovesText(", rows);
        Assert.DoesNotContain("RefreshBlendStemsPanel(", rows);
        Assert.Contains("private static string StemMovesText(StemMoves m, int bars) => m.IsAuto ? AppStrings.BlendMoveName(StemMove.Auto, bars)", Moves());
    }

    [Fact] // [AC-blend-auto-moves-9]
    public void Summary_ListsRenderedMoves()
    {
        string s = Method(Src("ui/MainWindow.Blend.cs"), "private static string Summary(string songName, BlendRender render)");
        int a = At(s, "if (render.StemTransitions.Contains(i - 1)) reason = AppStrings.BlendStemMoves(reason, RenderedMovesText(t.Moves, t.AutoMoves, t.Bars));");
        Assert.True(a < At(s, "else if (!t.Moves.IsAuto) reason = AppStrings.BlendStemMovesUnused(reason);"));
        string text = Expr(Moves(), "private static string RenderedMovesText(StemMoves chosen, StemMoves auto, int bars)");
        Assert.Contains("Enum.GetValues<Stem>()", text);
        Assert.Contains("MoveLabel(chosen[s], auto[s], bars, bars)", text);
    }

    private static readonly string[] Langs = { "de-DE", "en-US", "es-ES", "fr-FR", "nl-NL", "sv-SE", "zh-Hans" };

    private static Dictionary<string, string> Resw(string lang) =>
        XDocument.Load(Path.Combine(RuntimeTargetTests.RepoRoot(), "Strings", lang, "Resources.resw")).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

    private static string[] Holes(string v) => Regex.Matches(v, @"\{\d\}").Select(x => x.Value).OrderBy(x => x).ToArray();

    [Fact] // [AC-blend-auto-moves-10] [EDGE-blend-auto-moves-20]
    public void Strings_AutoAs_AllLanguages()
    {
        var en = Resw("en-US");
        foreach (var lang in Langs)
        {
            var d = Resw(lang);
            foreach (var k in new[] { "BlendMove_AutoAs", "BlendDrumsFirst_Tip", "BlendStemsHint.Text" })
                Assert.True(d.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v), $"{lang} {k}");
            Assert.Equal(Holes(en["BlendMove_AutoAs"]), Holes(d["BlendMove_AutoAs"]));
        }
        Assert.Equal("Auto · {0}", en["BlendMove_AutoAs"]);
        Assert.Equal("On beat-matched transitions, the next song's drums come in ahead of its vocals, and ahead of its bass when Swap basslines is on.", en["BlendDrumsFirst_Tip"]);
        Assert.Contains("Auto picks a move from the two songs' keys and tempos, Drums first and Swap basslines, and shows it.", en["BlendStemsHint.Text"]);
        Assert.Contains("Stem choices apply only to beat-matched transitions, and only when Separate stems is on.", en["BlendStemsHint.Text"]);
    }
}
