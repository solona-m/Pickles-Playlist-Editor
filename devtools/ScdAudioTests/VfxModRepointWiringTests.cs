using Xunit;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ScdAudioTests;

// The repoint section and the searchable mod picker, at source level (WinUI can't be driven here).
public class VfxModRepointWiringTests
{
    private static string Root() => RuntimeTargetTests.RepoRoot();
    private static string Src(string rel) => File.ReadAllText(Path.Combine(Root(), rel)).Replace("\r\n", "\n");
    private static string Dialog() => Src("ui/SoundPathDialog.xaml.cs");
    private static string DialogXaml() => Src("ui/SoundPathDialog.xaml");
    private static string Picker() => Src("ui/ModCheckList.xaml.cs");
    private static string PickerXaml() => Src("ui/ModCheckList.xaml");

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

    // The body of the last `finally` in a method.
    private static string FinallyOf(string method)
    {
        int f = method.LastIndexOf("finally", StringComparison.Ordinal);
        Assert.True(f >= 0, "no finally");
        return Method(method[f..], "finally");
    }

    // [AC-vfx-mod-repoint-6] [EDGE-vfx-mod-repoint-24]
    [Fact]
    public void ModCheckList_Xaml_DropDownFlyoutSearchList()
    {
        string x = PickerXaml();
        int drop = At(x, "<DropDownButton");
        int flyout = At(x, "<Flyout x:Name=\"PickerFlyout\"", drop);
        int search = At(x, "x:Name=\"SearchBox\"", flyout);
        Assert.Contains("x:Uid=\"ModCheckListSearchBox\"", x);
        Assert.Contains("PreviewKeyDown=\"SearchBox_KeyDown\"", x);
        int list = At(x, "x:Name=\"RowsList\"", search);
        Assert.Contains("SelectionMode=\"None\"", x);
        Assert.Matches("RowsList\"[^>]*MaxHeight=\"\\d+\"", x);
        At(x, "x:DataType=\"utils:ModCheckRow\"", list);
        Assert.Contains("IsChecked=\"{x:Bind IsChecked, Mode=TwoWay}\"", x);
        Assert.Contains("IsEnabled=\"{x:Bind Selectable}\"", x);
        Assert.Contains("Content=\"{x:Bind Label}\"", x);
        Assert.Contains("xmlns:utils=\"using:Pickles_Playlist_Editor.Utils\"", x);
        Assert.DoesNotContain("{Binding", x);
        Assert.Contains("x:Name=\"NoMatchText\"", x);
    }

    // [AC-vfx-mod-repoint-7]
    [Fact]
    public void ModCheckList_SearchTextChanged_UsesStateVisible()
    {
        string c = Picker();
        Assert.Contains("ApplyFilter()", Method(c, "private void SearchBox_TextChanged("));
        Assert.Contains("ItemsSource = _state.Visible(SearchBox.Text)", Method(c, "private void ApplyFilter("));
        Assert.Contains("TickedNames.Count", Method(c, "private void UpdateSummary("));
    }

    // [AC-vfx-mod-repoint-6]
    [Fact]
    public void ModCheckList_TickedChanged_RefreshesSummaryThenReraises()
    {
        string ctor = Method(Picker(), "public ModCheckList(");
        int sub = At(ctor, "_state.TickedChanged +=");
        int summary = At(ctor, "UpdateSummary()", sub);
        At(ctor, "TickedChanged?.Invoke(", summary);
    }

    // [EDGE-vfx-mod-repoint-31]
    [Fact]
    public void ModCheckList_SearchKeyDown_EnterHandled_EscapeHidesFlyout()
    {
        string m = Method(Picker(), "private void SearchBox_KeyDown(");
        int enter = At(m, "VirtualKey.Enter");
        At(m, "e.Handled = true", enter);
        int esc = At(m, "VirtualKey.Escape");
        int hide = At(m, "PickerFlyout.Hide()", esc);
        At(m, "e.Handled = true", hide);
    }

    // [AC-vfx-mod-repoint-6] [AC-vfx-mod-repoint-9]
    [Fact]
    public void Dialog_Xaml_BothSelectionsArePickers()
    {
        string x = DialogXaml();
        Assert.Contains("xmlns:local=\"using:Pickles_Playlist_Editor\"", x);
        Assert.Matches("<local:ModCheckList x:Name=\"CompanionModsPicker\"", x);
        Assert.Matches("<local:ModCheckList x:Name=\"RepointModsPicker\"", x);
        Assert.DoesNotContain("CompanionModsPanel", x);
        Assert.DoesNotContain("CompanionModsPanel", Dialog());

        int hint = At(x, "x:Uid=\"SoundPathKeyHint\"");
        int divider = At(x, "<Border Height=\"1\"", hint);
        int section = At(x, "x:Name=\"RepointSection\"", divider);
        int divider2 = At(x, "<Border Height=\"1\"", section);
        At(x, "x:Uid=\"SoundPathHeaderLabel\"", divider2);

        Assert.Contains("CompanionModsPicker.TickedNames", Method(Dialog(), "private List<string> SelectedCompanionNames("));
    }

    // [AC-vfx-mod-repoint-2]
    [Fact]
    public void RepointButton_NoDjName()
    {
        string update = Method(Dialog(), "private void UpdateChangeButton(");
        string click = Method(Dialog(), "private async Task<(bool Ok, bool Attempted)> RepointTickedAsync(");
        foreach (string body in new[] { update, click })
        {
            Assert.DoesNotContain("DjNameTextBox", body);
            Assert.DoesNotContain("CandidateSoundPath", body);
        }
        Assert.Contains("SavedBaselinePath", click);
        // Ticked mods alone enable Change sound path; a DJ name is only needed to rename.
        Assert.Contains("(_renameReady || RepointModsPicker.TickedNames.Count > 0)", update);
    }

    // [EDGE-vfx-mod-repoint-23]
    [Fact]
    public void Repoint_UsesSavedKeyNotTextBox()
    {
        foreach (string sig in new[] { "private void QueueRepointScan(", "private void ShowRepointMods(",
                     "private async Task<(bool Ok, bool Attempted)> RepointTickedAsync(" })
            Assert.DoesNotContain("BaselineScdTextBox.Text", Method(Dialog(), sig));
    }

    // [AC-vfx-mod-repoint-8]
    [Fact]
    public void QueueRepointScan_OffThreadCachedAndTimed()
    {
        string repoint = Method(Dialog(), "private void QueueRepointScan(");
        foreach (string s in new[] { "Task.Run", "_repointGate.TryStart(", "CandidatePathsFor(saved)", "Stopwatch", "Logger.LogInfo" })
            Assert.Contains(s, repoint);
        Assert.Contains("Settings.StockBaselineScdKeys", Dialog()[Dialog().IndexOf("private IReadOnlyList<string> CandidatePathsFor(", StringComparison.Ordinal)..]);
        string companion = Method(Dialog(), "private void QueueCompanionScan(");
        foreach (string s in new[] { "Task.Run", "_companionGate.TryStart(", "Stopwatch", "Logger.LogInfo" })
            Assert.Contains(s, companion);
    }

    // [AC-vfx-mod-repoint-8] [EDGE-vfx-mod-repoint-29]
    [Fact]
    public void ScanCompletion_DiscardsStaleAndRequeues()
    {
        foreach (var (sig, gate) in new[] { ("private void QueueRepointScan(", "_repointGate"), ("private void QueueCompanionScan(", "_companionGate") })
        {
            string m = Method(Dialog(), sig);
            int enqueue = At(m, "DispatcherQueue.TryEnqueue(");
            int complete = At(m, gate + ".Complete(", enqueue);
            At(m, "if (current)", complete);
            At(m, gate + ".TakeRescanWanted()", complete);
            At(m, sig.Replace("private void ", "")[..^1] + "()", complete);
        }
        Assert.DoesNotContain("_companionScanKey", Dialog());
        Assert.DoesNotContain("_companionScanRunning", Dialog());
    }

    // [AC-vfx-mod-repoint-8] [EDGE-vfx-mod-repoint-25]
    [Fact]
    public void AfterRepointOrRename_BothScansRequeued()
    {
        foreach (string sig in new[] { "private async Task<(bool Ok, bool Attempted)> RenameAsync(", "private async Task<(bool Ok, bool Attempted)> RepointTickedAsync(" })
            At(Method(Dialog(), sig), "Task.Run(", At(Method(Dialog(), sig), "attempted = true"));
        {
            string fin = FinallyOf(Method(Dialog(), "private async Task<bool> RunChangeAsync("));
            int guard = At(fin, "if (attempted)");
            int a = At(fin, "_repointGate.Invalidate()", guard);
            At(fin, "_companionGate.Invalidate()", guard);
            At(fin, "QueueRepointScan()", a);
            At(fin, "QueueCompanionScan()", a);
        }
    }

    // [AC-vfx-mod-repoint-8]
    [Fact]
    public void ScanGate_DocumentsUiThreadOnly()
    {
        var lines = Src("Utils/ScanGate.cs").Split('\n');
        int cls = Array.FindIndex(lines, l => l.Contains("internal sealed class ScanGate"));
        Assert.True(cls > 0);
        Assert.Contains("UI-thread only", lines[cls - 1]);
    }

    // [AC-vfx-mod-repoint-4]
    [Fact]
    public void FailureMessage_CarriesWarningsAndBackup()
    {
        foreach (string sig in new[] { "private async Task<(bool Ok, bool Attempted)> RenameAsync(", "private async Task<(bool Ok, bool Attempted)> RepointTickedAsync(" })
            Assert.Contains("BuildFailureText(result)", Method(Dialog(), sig));
        string text = Method(Dialog(), "internal static string BuildFailureText(");
        Assert.Contains("result.Warnings", text);
        Assert.Contains("SoundPathBackup(result.BackupFolder)", text);
    }

    // [AC-vfx-mod-repoint-9] [EDGE-vfx-mod-repoint-30]
    [Fact]
    public void SharedBusyFlag_DisablesBothButtons()
    {
        foreach (string sig in new[] { "private async Task<bool> RunChangeAsync(" })
        {
            string m = Method(Dialog(), sig);
            Assert.True(At(m, "_soundPathBusy = true") < At(m, "await "));
            string fin = FinallyOf(m);
            Assert.Contains("_soundPathBusy = false", fin);
            Assert.Contains("UpdateChangeButton()", fin);
            Assert.Contains("RefreshSoundPathPreview()", fin);
        }
        Assert.Contains("private async void ChangeSoundPathButton_Click(object sender, RoutedEventArgs e) => await RunChangeAsync();", Dialog());
        Assert.Contains("!_soundPathBusy", Method(Dialog(), "private void UpdateChangeButton("));
        Assert.Contains("UpdateChangeButton()", Method(Dialog(), "private void RefreshSoundPathPreview("));
    }

    // [EDGE-vfx-mod-repoint-10]
    [Fact]
    public void ShowRepointMods_HiddenWithoutModOrKey()
    {
        string m = Method(Dialog(), "private void QueueRepointScan(");
        int check = At(m, "!Directory.Exists(root)");
        At(m, "string.IsNullOrWhiteSpace(saved)");
        int collapse = At(m, "RepointSection.Visibility = Visibility.Collapsed", check);
        At(m, "return;", collapse);
        Assert.True(collapse < At(m, "TryStart("));
    }

    // [AC-vfx-mod-repoint-5]
    [Fact]
    public void ConfirmText_IncludesCompanionsSuspectsNotSupplied()
    {
        string confirm = Method(Dialog(), "internal static string BuildRepointConfirmText(");
        Assert.Contains("SoundPathConfirmCompanion", confirm);
        Assert.Contains("SoundPathConfirmSuspects", confirm);
        int guard = At(confirm, "!plan.TargetSupplied");
        At(confirm, "SoundPathRepointNotSupplied", guard);
        Assert.Contains("SoundPathConfirmFooter", confirm);

        string result = Method(Dialog(), "internal static string BuildRepointResultText(");
        Assert.Contains("SoundPathRepointDone", result);
        Assert.Contains("SoundPathBackup", result);
    }

    // [AC-vfx-mod-repoint-4] [AC-vfx-mod-repoint-9]
    [Fact]
    public void Apply_And_ApplyRepoint_ShareHelpers()
    {
        string rename = Src("Utils/SoundPathRename.cs");
        string repoint = Src("Utils/SoundPathRepoint.cs");
        string apply = Method(rename, "public static SoundPathRenameResult Apply(");
        string applyRepoint = Method(repoint, "public static SoundPathRenameResult ApplyRepoint(");
        foreach (string body in new[] { apply, applyRepoint })
        {
            Assert.Contains("BackUp(", body);
            Assert.Contains("PatchAllOrRestore(", body);
        }
        Assert.Contains("ReloadMods(", applyRepoint);
        Assert.Contains("ReloadMods(", Method(rename, "private static void Reload("));
        Assert.Matches(@"PatchAllOrRestore\([^;]*(beforeWrite: null|, null\))", apply);
        Assert.DoesNotContain("File.Copy(", repoint);
        Assert.DoesNotContain("AvfxSoundPath.Patch(", repoint);
    }

    // [AC-vfx-mod-repoint-11]
    [Fact]
    public void RowLabels_ShowCount()
    {
        string show = Method(Dialog(), "private void ShowRepointMods(");
        foreach (string accessor in new[] { "SoundPathRepointRow(", "SoundPathRepointOwnsSounds(", "SoundPathRepointAnimation(", "SoundPathRepointLength(" })
        {
            int call = At(show, accessor);
            int end = show.IndexOf(')', call);
            Assert.Contains("RefCount", show[call..(end + 1)]);
        }
        Assert.Contains("Count =", show);
        Assert.Contains("Count =", Method(Dialog(), "private void ShowCompanions("));
        Assert.Contains("ModCheckOrder.Sort(", Method(Src("Utils/ModCheckState.cs"), "public void SetRows("));
        Assert.Contains("ModCheckOrder.Sort(", Method(Src("Utils/SoundPathRepoint.cs"), "public static List<RepointMod> FindRepointMods("));
    }

    private static readonly string[] Locales = { "en-US", "de-DE", "es-ES", "fr-FR", "nl-NL", "sv-SE", "zh-Hans" };

    private static readonly string[] UidKeys =
    {
        "RepointSectionLabel.Text", "RepointHint.Text", "ModCheckListSearchBox.PlaceholderText", "ModCheckListNoMatch.Text",
    };

    private static readonly (string Key, string Accessor)[] CodeKeys =
    {
        ("SoundPath_RepointHeader", "SoundPathRepointHeader"),
        ("SoundPath_RepointEmpty", "SoundPathRepointEmpty"),
        ("SoundPath_RepointRow", "SoundPathRepointRow"),
        ("SoundPath_RepointOwnsSounds", "SoundPathRepointOwnsSounds"),
        ("SoundPath_RepointAnimation", "SoundPathRepointAnimation"),
        ("SoundPath_RepointLength", "SoundPathRepointLength"),
        ("SoundPath_RepointButton", "SoundPathRepointButton"),
        ("SoundPath_RepointConfirmHeader", "SoundPathRepointConfirmHeader"),
        ("SoundPath_RepointNotSupplied", "SoundPathRepointNotSupplied"),
        ("SoundPath_RepointDone", "SoundPathRepointDone"),
        ("Prog_RepointingSoundPath", "Prog_RepointingSoundPath"),
        ("ModCheckList_SummaryNone", "ModCheckListSummaryNone"),
        ("ModCheckList_Summary", "ModCheckListSummary"),
    };

    private static Dictionary<string, string> Resw(string loc) =>
        XDocument.Load(Path.Combine(Root(), "Strings", loc, "Resources.resw")).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? string.Empty);

    private static string[] Placeholders(string s) =>
        Regex.Matches(s, @"\{\d+\}").Select(m => m.Value).Distinct().OrderBy(v => v).ToArray();

    // [AC-vfx-mod-repoint-10] [AC-vfx-mod-repoint-11]
    [Fact]
    public void NewStrings_AllLocales()
    {
        var en = Resw("en-US");
        var keys = UidKeys.Concat(CodeKeys.Select(k => k.Key)).ToArray();
        foreach (string loc in Locales)
        {
            var r = Resw(loc);
            foreach (string key in keys)
            {
                Assert.True(r.TryGetValue(key, out string? v) && !string.IsNullOrWhiteSpace(v), $"{loc}: {key}");
                Assert.Equal(Placeholders(en[key]), Placeholders(v!));
            }
            Assert.False(r.ContainsKey("SoundPath_RepointHasSongs"), loc);
            foreach (string key in new[] { "SoundPath_RepointRow", "SoundPath_RepointOwnsSounds", "SoundPath_RepointAnimation", "SoundPath_RepointLength" })
                Assert.Contains("{2}", r[key]);
        }
        Assert.Contains("sound files of its own", en["SoundPath_RepointOwnsSounds"]);
        Assert.Contains("Search", en["RepointHint.Text"]);

        string strings = Src("ui/AppStrings.cs");
        foreach (var (key, accessor) in CodeKeys)
        {
            Assert.Contains($"\"{key}\"", strings);
            Assert.Matches($@"public static string {Regex.Escape(accessor)}\b", strings);
        }
    }
}
