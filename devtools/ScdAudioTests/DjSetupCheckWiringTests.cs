using Xunit;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ScdAudioTests;

// The DJ setup check's triggers, prompts and dialog hints, at source level (WinUI can't be driven here).
public class DjSetupCheckWiringTests
{
    private static string Root() => RuntimeTargetTests.RepoRoot();
    private static string Src(string rel) => File.ReadAllText(Path.Combine(Root(), rel)).Replace("\r\n", "\n");
    private static string Host() => Src("ui/MainWindow.DjSetupCheck.cs");
    private static string Main() => Src("ui/MainWindow.cs");
    private static string Settings() => Src("ui/SettingsDialog.xaml.cs");
    private static string SoundPath() => Src("ui/SoundPathDialog.xaml.cs");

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

    private static void Before(string s, string first, string second) =>
        Assert.True(At(s, first) < At(s, second), $"'{first}' should come before '{second}'");

    // [AC-dj-setup-check-10] [EDGE-dj-setup-check-13]
    [Fact]
    public void OpenSettingsAsync_CapturesSteppedAsideRightAfterShowAsync_ChecksLast()
    {
        string m = Method(Main(), "private async Task OpenSettingsAsync()");
        int show = At(m, "await dialog.ShowAsync();");
        int capture = At(m, "bool steppedAside = dialog.SteppedAside;");
        Assert.DoesNotContain("await", m[(show + "await dialog.ShowAsync();".Length)..capture]);
        int check = At(m, "await CheckDjSetupAsync(DjSetupTrigger.Settings)");
        Assert.True(check > At(m, "CheckForUpdatesAsync()"));
        Assert.Contains("if (!steppedAside)", m[..check]);
    }

    // [AC-dj-setup-check-10] [EDGE-dj-setup-check-13] [EDGE-dj-setup-check-30] [EDGE-dj-setup-check-10] [EDGE-dj-setup-check-54]
    [Fact]
    public void EditSoundPath_FlagBeforeHide_UnionsDialogAndOutcomeRenamedFrom_CheckWithFinishedScan_UnconditionalDisplayRefresh_TailCheckOnlyIfNotSteppedAgain()
    {
        string m = Method(Settings(), "private async void EditSoundPathButton_Click");
        Before(m, "SteppedAside = true;", "Hide();");
        Before(m, "_renamedFrom.UnionWith(dialog.RenamedFrom);", "CheckDjSetupAsync(DjSetupTrigger.SoundPath, _renamedFrom, dialog.FinishedScan)");
        Before(m, "CheckDjSetupAsync(DjSetupTrigger.SoundPath", "_renamedFrom.UnionWith(outcome.RenamedFrom);");
        Before(m, "_renamedFrom.UnionWith(outcome.RenamedFrom);", "RefreshBaselineScdDisplay();");
        Assert.DoesNotMatch(@"if \([^)]*\)\s*RefreshBaselineScdDisplay\(\);", m);
        Before(m, "SteppedAside = false;", "await this.ShowAsync();");
        Before(m, "await this.ShowAsync();", "again = SteppedAside;");
        Before(m, "CheckForUpdatesAsync()", "if (!again)");
        Assert.Contains("await App.MainWindow.CheckDjSetupAsync(DjSetupTrigger.Settings, _renamedFrom)", m[At(m, "if (!again)")..]);
    }

    // [AC-dj-setup-check-10]
    [Fact]
    public void SoundCloud_SameFlagAndTailCheck()
    {
        string m = Method(Settings(), "private async void SoundCloudSignInButton_Click");
        Before(m, "SteppedAside = true;", "Hide();");
        Before(m, "SteppedAside = false;", "await this.ShowAsync();");
        Before(m, "again = SteppedAside;", "if (!again)");
        Assert.Contains("await App.MainWindow.CheckDjSetupAsync(DjSetupTrigger.Settings, _renamedFrom)", m[At(m, "if (!again)")..]);
    }

    // [EDGE-dj-setup-check-33] [EDGE-dj-setup-check-53]
    [Fact]
    public void ConvertToStereo_BusyAndSteppedAsideBeforeHide_ClearedInFinallyOrOnEnqueueFailure()
    {
        string m = Method(Settings(), "private void ConvertToStereoButton_Click");
        Before(m, "StereoConversionRunning = true;", "this.Hide();");
        Before(m, "SteppedAside = true;", "this.Hide();");
        int fin = At(m, "finally");
        Assert.Contains("StereoConversionRunning = false;", m[fin..]);
        Assert.Contains("if (!queued) App.MainWindow.StereoConversionRunning = false;", m);
        Assert.Contains("!StereoConversionRunning", Method(Host(), "private bool CanApplyDjSetupFix()"));
    }

    // [AC-dj-setup-check-7] [EDGE-dj-setup-check-39]
    [Fact]
    public void Startup_ChecksAfterAiIntro_NotOnFirstRun_DeepPhaseUnawaited()
    {
        string loaded = Main();
        int first = At(loaded, "_ = SetupThenAiIntroAsync();");
        int startup = At(loaded, "_ = StartupIntroThenDjSetupAsync();", first);
        Assert.Contains("else", loaded[first..startup]);

        string s = Method(Host(), "private async Task StartupIntroThenDjSetupAsync()");
        Before(s, "await MaybeShowAiScoreIntroAsync();", "await CheckDjSetupAsync(DjSetupTrigger.Startup);");

        string check = Method(Host(), "internal async Task<DjSetupOutcome> CheckDjSetupAsync");
        Assert.Contains("_ = RunDjDeepPhaseAsync(", check);
        Assert.DoesNotContain("await RunDjDeepPhaseAsync", check);
    }

    // [AC-dj-setup-check-10] [EDGE-dj-setup-check-31] [EDGE-dj-setup-check-52]
    [Fact]
    public void HostShow_DefaultButtonNone_OpenedFocusesSecondaryOrContent_ShowGatedAsync_CtRegisterHides()
    {
        string build = Method(Host(), "private ContentDialog BuildDjSetupDialog");
        Assert.Contains("DefaultButton = ContentDialogButton.None", build);
        string opened = build[At(build, "dialog.Opened +=")..];
        Before(opened, "if (ct.IsCancellationRequested) { dialog.Hide(); return; }", "content.Focus(FocusState.Programmatic)");
        Assert.Contains("IsTabStop = true", build); // the text, so a stray Enter or Space is neither Yes nor No

        string show = Method(Host(), "public async Task<DjSetupAnswer> ShowAsync");
        Assert.Contains("ct.Register(", show);
        Assert.Contains("dialog.Hide()", show);
        Assert.Contains("await w.ShowGatedAsync(dialog)", show);
        Assert.Contains("return DjSetupAnswer.Unanswered", show);
    }

    // [AC-dj-setup-check-10]
    [Fact]
    public void Writes_OnlyInHostApply()
    {
        string host = Host();
        string fix = Method(host, "private async Task<bool> ApplyDjSetupFixAsync");
        string repoint = Method(host, "private async Task<bool> ApplyDjRepointAsync");
        string apply = fix + repoint;
        string rest = host.Replace(fix, string.Empty).Replace(repoint, string.Empty);
        foreach (string write in new[] { "Settings.BaselineScdKey =", "CommitModFolder(", "ApplyRepoint(" })
        {
            Assert.Contains(write, apply);
            Assert.DoesNotContain(write, rest);
        }
        foreach (string file in new[] { "Utils/DjSetupCheck.cs", "Utils/DjSetupFlow.cs", "Utils/DjSetupScanCache.cs" })
        {
            string src = Src(file);
            Assert.DoesNotContain("Settings.", src);
            Assert.DoesNotContain("ApplyRepoint(", src);
            Assert.DoesNotContain("WriteAllBytes", src);
        }
    }

    // [EDGE-dj-setup-check-17]
    [Fact]
    public void Gates_PromptUsesIsQuietForApply_ApplyAddsLongJobFlags_WaitingNoticeViaShowStatusNotice()
    {
        string host = Host();
        Assert.Contains("private bool CanPromptDjSetup() => IsQuietForApply();", host);
        string apply = host[At(host, "private bool CanApplyDjSetupFix()")..At(host, "/// <summary>Startup:")];
        foreach (string flag in new[] { "IsQuietForApply()", "_backfillRunning", "_artistLookupRunning", "_tagRenameRunning",
                     "_sortAnalysisRunning", "_blendSaving", "_queueSaving", "StereoConversionRunning" })
            Assert.Contains(flag, apply);
        string wait = Method(host, "public async Task WaitApplyGateAsync");
        Before(wait, "ShowStatusNotice(AppStrings.DjSetup_WaitingToApply)", "PollAsync(");
        Assert.Contains("PollAsync(() => !w.CanPromptDjSetup(), ct)", Method(host, "public Task WaitPromptGateAsync"));
    }

    // [EDGE-dj-setup-check-30]
    [Fact]
    public void SoundPathTrigger_NeverWaits_SkipsWhenGatesClosed()
    {
        string host = Host();
        Assert.Contains("trigger == DjSetupTrigger.SoundPath && (!CanPromptDjSetup() || !CanApplyDjSetupFix())",
            Method(host, "internal async Task<DjSetupOutcome> CheckDjSetupAsync"));
        Assert.Contains("trigger == DjSetupTrigger.SoundPath ||", Method(host, "public Task WaitPromptGateAsync"));
        Assert.Contains("trigger == DjSetupTrigger.SoundPath ||", Method(host, "public async Task WaitApplyGateAsync"));
        string check = Method(host, "internal async Task<DjSetupOutcome> CheckDjSetupAsync");
        Assert.Contains("EffectsFromDialogScan(", check);
        // The deep phase (with D) is only for the other triggers.
        Assert.True(At(check, "else if (!ct.IsCancellationRequested") < At(check, "RunDjDeepPhaseAsync("));
    }

    // [AC-dj-setup-check-1] [EDGE-dj-setup-check-24]
    [Fact]
    public void ModSwitchFix_CommitsKeyReloadContinuesAiBackup()
    {
        string m = Method(Host(), "private async Task<bool> ApplyDjSetupFixAsync");
        string a = m[At(m, "case DjSetupIssueKind.ModHasNoSongs")..At(m, "case DjSetupIssueKind.KeyNotUsedBySongs")];
        Before(a, "SettingsDialog.CommitModFolder(mod.FullPath);", "Settings.BaselineScdKey = issue.KeyToSave;");
        Before(a, "Settings.BaselineScdKey = issue.KeyToSave;", "LoadPlaylists();");
        Before(a, "LoadPlaylists();", "ContinueAiScoreAfterSettings(libraryFresh: true);");
        Assert.Contains("VersionBackup.TryCaptureOnBoot();", a);
        Assert.Contains("internal static void CommitModFolder(", Settings());
        Assert.Contains("if (outcome.Changed) DirectoryPathTextBox.Text = Utils.PenumbraMeta.ModRoot;", Settings());
    }

    // [AC-dj-setup-check-6] [EDGE-dj-setup-check-15] [EDGE-dj-setup-check-16] [EDGE-dj-setup-check-55]
    [Fact]
    public void RepointFix_RebuildsWithIssueTargetCandidates_SuspectsConfirm_ErrorsShown_ProgressCleared_Forget()
    {
        string m = Method(Host(), "private async Task<bool> ApplyDjRepointAsync");
        Assert.Contains("BuildRepointPlan(root, modName, issue.Target, issue.CandidatePaths, folders)", m);
        string stale = m[At(m, "if (!plan.CanApply)")..At(m, "if (plan.SuspectFiles.Count > 0)")];
        Before(stale, "ForgetAll();", "plan.Errors");
        Assert.Contains("return false;", stale);
        string suspects = m[At(m, "if (plan.SuspectFiles.Count > 0)")..At(m, "SetProgressBarText")];
        Assert.Contains("BuildRepointConfirmText(plan)", suspects);
        Assert.Contains("!= ContentDialogResult.Primary) return false;", suspects);
        string fin = m[At(m, "finally")..];
        Before(fin, "ClearProgressDisplay();", "ForgetAll();");
        Assert.Contains("BuildFailureText(result)", m);
        Assert.Contains("BuildRepointResultText(plan, result)", m);
    }

    // [AC-dj-setup-check-12] [EDGE-dj-setup-check-36] [EDGE-dj-setup-check-51]
    [Fact]
    public void SoundPathDialog_PreTicksByFolderFirstFillOnly_ScanAndRepointTickedPlanShareCandidatePathsFor()
    {
        string src = SoundPath();
        string show = Method(src, "private void ShowRepointMods");
        Before(show, "RepointModsPicker.Tick(_preTicked);", "_preTicked = null;");
        Assert.Contains("var candidates = CandidatePathsFor(saved);", Method(src, "private void QueueRepointScan()"));
        Assert.Contains("var candidates = CandidatePathsFor(saved);", Method(src, "private async Task<(bool Ok, bool Attempted)> RepointTickedAsync"));
        Assert.DoesNotContain("CandidatePaths(Settings.StockBaselineScdKeys, saved)", src);
        Assert.Contains("issue.Mods.Select(m => m.Folder).ToList(), issue.CandidatePaths", Host());
        // Ticking a blocked row is ignored by the row itself.
        Assert.Contains("bool next = value && Selectable;", Src("Utils/ModCheckState.cs"));
    }

    // [EDGE-dj-setup-check-30]
    [Fact]
    public void SoundPathDialog_FinishedScanSetWhenCurrent_ClearedOnAttemptedWrite_Forget()
    {
        string src = SoundPath();
        string scan = Method(src, "private void QueueRepointScan()");
        string current = scan[At(scan, "if (current)")..];
        Assert.Contains("FinishedScan = new Utils.DjSetupDialogScan(saved, root, found);", current[..At(current, "if (!current ||")]);
        string run = Method(src, "private async Task<bool> RunChangeAsync()");
        string fin = run[At(run, "finally")..];
        Before(fin, "if (attempted)", "FinishedScan = null;");
        Assert.Contains("DjSetupScanCache.Default.Forget(names.Select(", Method(src, "private async Task<(bool Ok, bool Attempted)> RepointTickedAsync"));
        // A rename forgets only the companions it touched, never the whole cache.
        string rename = Method(src, "private async Task<(bool Ok, bool Attempted)> RenameAsync");
        Assert.Contains("DjSetupScanCache.Default.Forget(selected.Select(", rename);
        Assert.DoesNotContain("Forget()", src);
    }

    // [AC-dj-setup-check-5] [EDGE-dj-setup-check-50]
    [Fact]
    public void SoundPathDialog_RepointSuccessUnticksRows_GuardIgnoresRepointedMods()
    {
        string src = SoundPath();
        string repoint = Method(src, "private async Task<(bool Ok, bool Attempted)> RepointTickedAsync");
        Before(repoint, "if (!result.Succeeded)", "RepointModsPicker.Untick(");
        Assert.Contains("RepointedMods.AddRange(", repoint);
        Assert.Contains("!RepointedMods.Contains(n, StringComparer.OrdinalIgnoreCase)", Method(src, "private int AskPendingChanges()"));
        Assert.Contains("internal void Untick(", Src("ui/ModCheckList.xaml.cs"));
    }

    private static XElement Named(string xamlRel, string name)
    {
        var doc = XDocument.Parse(Src(xamlRel));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        return doc.Descendants().Single(e => (string?)e.Attribute(x + "Name") == name);
    }

    // [AC-dj-setup-check-2] [EDGE-dj-setup-check-19]
    [Fact]
    public void SettingsXaml_HintPanel_UseButtonSetsBoxOnly_LookupIncludesCurrentFolder()
    {
        Assert.Equal("Collapsed", (string?)Named("ui/SettingsDialog.xaml", "ModFolderHintPanel").Attribute("Visibility"));
        Named("ui/SettingsDialog.xaml", "ModFolderHintText");
        Assert.Equal("UseSuggestedModButton_Click", (string?)Named("ui/SettingsDialog.xaml", "UseSuggestedModButton").Attribute("Click"));

        string click = Method(Settings(), "private void UseSuggestedModButton_Click");
        Assert.Contains("DirectoryPathTextBox.Text = _modHintUseFolder;", click);
        Assert.DoesNotContain("Settings.", click);
        Assert.DoesNotContain("Commit", click);

        // Typing anything still works: the hint never touches validation.
        Assert.DoesNotContain("ModFolderHint", Method(Settings(), "private void ValidateFields()"));
        Assert.Contains("QueueModHint();", Method(Settings(), "private void DirectoryPathTextBox_TextChanged"));
        Assert.Contains("QueueModHint();", Method(Settings(), "private async Task RefreshModCandidatesAsync()")); // a saved VFX mod on open
    }

    // [AC-dj-setup-check-4] [EDGE-dj-setup-check-20]
    [Fact]
    public void SoundPathXaml_KeyHint_UseButtonSetsBoxOnly()
    {
        Assert.Equal("Collapsed", (string?)Named("ui/SoundPathDialog.xaml", "KeyHintPanel").Attribute("Visibility"));
        Assert.Equal("UseSuggestedKeyButton_Click", (string?)Named("ui/SoundPathDialog.xaml", "UseSuggestedKeyButton").Attribute("Click"));
        string click = Method(SoundPath(), "private void UseSuggestedKeyButton_Click");
        Assert.Contains("BaselineScdTextBox.Text = _modMostUsedKey;", click);
        Assert.DoesNotContain("Settings.", click);

        string hint = Method(SoundPath(), "private void RefreshKeyHint()");
        Assert.Contains("_modKeys is { Count: > 0 }", hint); // a mod with no songs: no hint
        Assert.Contains("NormalizeScdKey(BaselineScdTextBox.Text)", hint);
    }

    // [AC-dj-setup-check-5] [EDGE-dj-setup-check-21] [EDGE-dj-setup-check-36]
    [Fact]
    public void SoundPathOk_PendingChangesGuard_DjNameOrTicked_YesNoCancel_BeforeConfirmKeyChange()
    {
        string src = SoundPath();
        string ok = Method(src, "private async void OkButton_Click");
        Before(ok, "if (_soundPathBusy)", "AskPendingChanges()"); // a second OK mid-apply never closes it
        Before(ok, "AskPendingChanges()", "ConfirmBaselineKeyChange()");
        // Yes applies and keeps the dialog open: Cancel is set before the first await, then it returns.
        string yes = ok[At(ok, "if (pending == 6)")..At(ok, "ConfirmBaselineKeyChange()")];
        Before(yes, "args.Cancel = true;", "await RunChangeAsync();");
        Before(yes, "await RunChangeAsync();", "return;");
        Before(ok, "if (pending == 2)", "if (pending == 6)");
        string ask = Method(src, "private int AskPendingChanges()");
        Assert.Contains("if (_soundPathBusy) return 7;", ask);
        Assert.Contains("if (_renameReady)", ask);
        Assert.Contains("if (lines.Count == 0) return 7;", ask);
        Assert.Contains("0x00000003", ask); // MB_YESNOCANCEL
    }

    // [AC-dj-setup-check-5] [EDGE-dj-setup-check-42]
    [Fact]
    public void RenameAsync_WarnsWhenModHasNoSongs_BeforePlanning()
    {
        string m = Method(SoundPath(), "private async Task<(bool Ok, bool Attempted)> RenameAsync");
        Before(m, "DjSetupCheck.ReadModStrict(modRoot)) == Utils.ModReadState.NoSongs", "SoundPathRename.BuildPlan(");
        Assert.Contains("AppStrings.SoundPathRenameNoSongs(", m);
    }

    // [EDGE-dj-setup-check-22]
    [Fact]
    public void Settings_DjSetupDismissed_MultiString_TolerantRead()
    {
        string src = Src("Settings.cs");
        string prop = src[At(src, "internal static IReadOnlyList<string> DjSetupDismissed")..];
        prop = prop[..At(prop, "/// <summary>")];
        Assert.Contains("is string[] list", prop);
        Assert.Contains("RegistryValueKind.MultiString", prop);
        Assert.Contains("catch", prop);
        Assert.Contains("DjSetupCheck.AddDismissed(Settings.DjSetupDismissed, keys)", Host());
    }

    private static readonly string[] NewKeys =
    {
        "Btn_OK", "DjSetup_Title", "DjSetup_NoSongsVfx", "DjSetup_NoSongs", "DjSetup_PathChange", "DjSetup_NoSongsNone",
        "DjSetup_MoreInSettings", "DjSetup_KeyNotUsed", "DjSetup_Repoint", "DjSetup_RepointLine", "DjSetup_RepointLineVersion",
        "DjSetup_Choose", "DjSetup_NothingFound", "DjSetup_Checking", "DjSetup_WaitingToApply", "Settings_ModNoSongsVfx",
        "Settings_ModNoSongs", "Settings_InsideMod", "Settings_IsPenumbraRoot", "Settings_UseMod", "SoundPath_KeyNotUsed",
        "SoundPath_UsePath", "SoundPath_PendingDjName", "SoundPath_PendingTicked", "SoundPath_PendingFooter", "SoundPath_RenameNoSongs",
    };

    private static Dictionary<string, string> Resw(string locale) =>
        XDocument.Parse(Src($"Strings/{locale}/Resources.resw")).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? string.Empty);

    private static string Placeholders(string s) =>
        string.Join(",", Regex.Matches(s, @"\{\d+\}").Select(m => m.Value).Distinct().OrderBy(v => v));

    // [AC-dj-setup-check-11]
    [Fact]
    public void Resw_NewKeysInAllSevenLocales_IncludingBtnOK_PlaceholdersMatchEnUs()
    {
        var en = Resw("en-US");
        foreach (string locale in new[] { "en-US", "de-DE", "es-ES", "fr-FR", "nl-NL", "sv-SE", "zh-Hans" })
        {
            var map = Resw(locale);
            foreach (string key in NewKeys)
            {
                Assert.True(map.TryGetValue(key, out var value) && value.Trim().Length > 0, $"{locale} is missing {key}");
                Assert.Equal(Placeholders(en[key]), Placeholders(value!));
            }
        }
        Assert.Contains("public static string Btn_OK => _r.GetString(\"Btn_OK\");", Src("ui/AppStrings.cs"));
    }
}
