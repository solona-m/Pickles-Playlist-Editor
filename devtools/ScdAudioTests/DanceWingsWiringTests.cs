using System.Xml.Linq;
using Xunit;

namespace ScdAudioTests;

// The dialog can't be run here, so its wiring is checked in the source.
public sealed class DanceWingsWiringTests
{
    private static string Src(string rel) => File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), rel)).Replace("\r\n", "\n");

    private static string Method(string text, string signature)
    {
        int start = text.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, "not found: " + signature);
        int depth = 0;
        for (int i = text.IndexOf('{', start); ; i++)
            if (text[i] == '{') depth++;
            else if (text[i] == '}' && --depth == 0) return text[start..(i + 1)];
    }

    private static int At(string s, string needle)
    {
        int i = s.IndexOf(needle, StringComparison.Ordinal);
        Assert.True(i >= 0, "not found: " + needle);
        return i;
    }

    private static string Dialog => Src("ui/DancesDialog.xaml.cs");
    private static string Refresh => Method(Dialog, "private void RefreshDances()");
    private static string Click => Method(Dialog, "private async void CheckWingsButton_Click(");
    private static string Buttons => Method(Dialog, "private void UpdateDanceButtons()");

    [Fact] // [AC-dance-shared-wings-5] [AC-dance-shared-wings-6] [EDGE-dance-shared-wings-7]
    public void Dialog_ButtonAndWarningConditions()
    {
        Assert.Contains("_wings.Mode == WingMode.Shared && _djStrings.Count > 0", Buttons);
        Assert.DoesNotContain("CheckWingsButton.Visibility = _bundle", Buttons);
        Assert.True(At(Refresh, "if (_wings.Problem.Length > 0)") < At(Refresh, "AppStrings.DanceWingsIncomplete"));
        Assert.Contains("else (_bundle, _djStrings) = DanceMod.LoadBundle(", Refresh);
        string xaml = Src("ui/DancesDialog.xaml");
        int button = At(xaml, "x:Name=\"CheckWingsButton\"");
        Assert.Contains("Visibility=\"Collapsed\"", xaml[button..xaml.IndexOf("/>", button, StringComparison.Ordinal)]);
    }

    [Fact] // [EDGE-dance-shared-wings-7]
    public void Dialog_NullBundle_ShowsLoadSharedBundleProblem()
    {
        Assert.Contains("if (_wings.KeepOut) (_bundle, _djStrings, problem) = DanceMod.LoadSharedBundle(", Refresh); // [AC-dance-shared-wings-6]
        Assert.Contains("StatusText.Text = _bundle == null ? problem", Refresh);
    }

    [Fact] // [AC-dance-shared-wings-7] [EDGE-dance-shared-wings-27]
    public void Dialog_ApplyOnlyAfterYes_StaleScanDropped()
    {
        int scan = At(Click, "DanceWingRepair.Scan("), stale = At(Click, "if (_group != group || !IsLoaded) return;");
        int yes = At(Click, "YesNo) != 6) return;"), apply = At(Click, "DanceWingRepair.Apply(");
        Assert.True(scan < stale && stale < yes && yes < apply);
        Assert.True(apply < At(Click, "RefreshDances();")); // [AC-dance-shared-wings-10]
        Assert.Equal(2, Dialog.Split("DanceWingRepair.").Length - 1);
        Assert.True(At(Click, "foreach (var dance in found)") < yes); // every name is logged before the question
        Assert.Contains("StatusText.Text = status;", Click[At(Click, "catch (Exception ex)")..]);
    }

    [Fact] // [AC-dance-shared-wings-10]
    public void Dialog_RefreshReadsManifestOnceAndReloadsBundle()
    {
        Assert.Equal(1, Refresh.Split("PenumbraMeta.Read(").Length - 1);
        Assert.Contains("_group.Format == ModFormat.V3 ? null : PenumbraMeta.Read(_group.ModRoot)", Refresh);
        Assert.Contains("DanceMod.ReadDances(_group, root)", Refresh);
        Assert.Contains("DanceWings.Detect(_group, root)", Refresh);
        Assert.DoesNotContain("_djStrings.Clear", Dialog);
        Assert.Contains("_carryCache, ct, wings)", Method(Dialog, "private async Task BuildAddPlanAsync("));
    }

    [Fact] // [EDGE-dance-shared-wings-30]
    public void Dialog_FailedAdd_RefreshesPreviewAfterDances()
    {
        string add = Method(Dialog, "private async Task AddSelectedDanceAsync(");
        Assert.True(At(add, "RefreshDances();") < At(add, "if (!result.Succeeded) RefreshAddPreview();"));
    }

    [Fact] // [EDGE-dance-shared-wings-33]
    public void Dialog_WingBusy_GuardsBothButtonsAndSecondClick()
    {
        Assert.StartsWith("if (_wingBusy", Click[(Click.IndexOf('{') + 1)..].TrimStart());
        Assert.Contains("AddDanceButton.IsEnabled = _bundle != null && !_wingBusy;", Buttons);
        Assert.Contains("CheckWingsButton.IsEnabled = !_wingBusy;", Buttons);
        Assert.Contains("UpdateDanceButtons();", Refresh);
        Assert.Equal(1, Dialog.Split("AddDanceButton.IsEnabled").Length - 1);
        Assert.Contains("_wingBusy = false;", Click[At(Click, "finally")..]);
    }

    [Fact] // [EDGE-dance-shared-wings-25]
    public void CrashRepairAndWingRepairShareLock()
    {
        Assert.Contains("lock (AnimationGate)", Method(Src("Utils/DanceModWrites.cs"), "private static RepairOutcome CleanBrokenDances("));
        string apply = Method(Src("Utils/DanceWingRepair.cs"), "public static WingRepairResult Apply(");
        Assert.True(At(apply, "lock (DanceModWrites.AnimationGate)") < At(apply, "PenumbraMeta.Read("));
    }

    [Fact] // [EDGE-dance-shared-wings-3]
    public void WingGroupsUnderOtherIdentifier_Logged() =>
        Assert.True(At(Src("Utils/DanceWings.cs"), "identifier != ModIdentifier") < At(Src("Utils/DanceWings.cs"), "Logger.LogWarn("));

    [Fact] // [AC-dance-shared-wings-7]
    public void WingStrings_PresentInEveryLocale()
    {
        var dirs = Directory.GetDirectories(Path.Combine(RuntimeTargetTests.RepoRoot(), "Strings"));
        Assert.Equal(7, dirs.Length);
        foreach (string d in dirs)
        {
            var text = XDocument.Load(Path.Combine(d, "Resources.resw")).Root!.Elements("data")
                .ToDictionary(e => (string)e.Attribute("name")!, e => (string)e.Element("value")!);
            foreach (string name in new[] { "CheckWingsButton.Content", "Dances_WingsIncomplete", "Dances_WingsChecking", "Dances_WingsNone" })
                Assert.NotEmpty(text[name]);
            foreach (string name in new[] { "Dances_WingsConfirm", "Dances_WingsBlocked" }) Assert.Contains("{0}", text[name]);
            foreach (string name in new[] { "Dances_WingsRepaired", "Dances_WingsRepairedOne" }) Assert.Contains("{1}", text[name]);
        }
    }
}
