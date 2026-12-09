using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace ScdAudioTests;

// Settings in sections with dividers, and the music-mod picker (WinUI can't be driven here).
public class SettingsSectionsWiringTests
{
    private static string Root() => RuntimeTargetTests.RepoRoot();
    private static string Src(string rel) => File.ReadAllText(Path.Combine(Root(), rel)).Replace("\r\n", "\n");
    private static string Code() => Src("ui/SettingsDialog.xaml.cs");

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

    // Block-bodied: the first '{' after the signature is the body, not something inside an expression.
    private static string Block(string src, string signature)
    {
        string m = Method(src, signature);
        Assert.StartsWith(signature, m);
        Assert.DoesNotContain("=>", m[..m.IndexOf('{')]);
        return m;
    }

    private static int At(string s, string needle, int from = 0)
    {
        int i = s.IndexOf(needle, from, StringComparison.Ordinal);
        Assert.True(i >= 0, "not found: " + needle);
        return i;
    }

    private static int Count(string s, string needle) => (s.Length - s.Replace(needle, "").Length) / needle.Length;

    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace P = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    private static XElement Outer() =>
        XDocument.Parse(Src("ui/SettingsDialog.xaml")).Root!.Element(P + "ScrollViewer")!.Element(P + "StackPanel")!;

    private static List<XElement> Sections() => Outer().Elements(P + "StackPanel").ToList();

    private static string? Uid(XElement e) => (string?)e.Attribute(X + "Uid");

    private static readonly string[] HeaderOrder =
    [
        "SettingsSection_Library", "SettingsSection_Playback", "SongNameDetailsLabel", "BlendSettingsLabel",
        "AiScoreLabel", "SettingsSection_Downloads", "SettingsSection_Maintenance", "UpdateChannelLabel", "SettingsSection_General",
    ];

    [Fact] // [AC-settings-sections-mod-picker-1]
    public void Xaml_SectionsInOrderWithDividers()
    {
        var sections = Sections();
        Assert.Equal(HeaderOrder, sections.Select(s => Uid(s.Elements().First())));
        foreach (var s in sections)
            Assert.Equal("{StaticResource SettingsSectionHeaderStyle}", (string?)s.Elements().First().Attribute("Style"));

        var kids = Outer().Elements().ToList();
        var dividers = kids.Where(k => (string?)k.Attribute("Style") == "{StaticResource SettingsDividerStyle}").ToList();
        Assert.Equal(8, dividers.Count);
        Assert.Equal(17, kids.Count); // section, divider, section, …
        for (int i = 0; i < kids.Count; i++)
            Assert.Equal(i % 2 == 0 ? P + "StackPanel" : P + "Border", kids[i].Name);

        string xaml = Src("ui/SettingsDialog.xaml");
        Assert.Contains("<Style x:Key=\"SettingsSectionHeaderStyle\" TargetType=\"TextBlock\" BasedOn=\"{StaticResource SubtitleTextBlockStyle}\"/>", xaml);
        Assert.Contains("<Setter Property=\"Background\" Value=\"{ThemeResource DividerStrokeColorDefaultBrush}\"/>", xaml);
    }

    // Every name/uid the dialog had, the handler it had, and the section it now lives in.
    private static readonly (string Id, string Section, string? Handler)[] Kept =
    [
        ("ModDirLabel", "SettingsSection_Library", null), ("DirectoryPathTextBox", "SettingsSection_Library", "TextChanged=DirectoryPathTextBox_TextChanged"),
        ("BrowseModDirButton", "SettingsSection_Library", "Click=BrowseButton_Click"), ("BaselineScdLabel", "SettingsSection_Library", null),
        ("BaselineScdValueText", "SettingsSection_Library", null), ("EditSoundPathButton", "SettingsSection_Library", "Click=EditSoundPathButton_Click"),
        ("AutoReloadCheckBox", "SettingsSection_Library", null),
        ("ScdVolumePercentageLabel", "SettingsSection_Playback", null), ("ScdVolumePercentageBox", "SettingsSection_Playback", null),
        ("NormalizationLoudnessLabel", "SettingsSection_Playback", null), ("NormalizationLoudnessBox", "SettingsSection_Playback", null),
        ("NormalizeVolumeCheckBox", "SettingsSection_Playback", null), ("BusNumberLabel", "SettingsSection_Playback", null),
        ("BusNumberComboBox", "SettingsSection_Playback", null), ("BusNumberItem_BGM", "SettingsSection_Playback", null),
        ("BusNumberItem_SoundEffect", "SettingsSection_Playback", null), ("BusNumberItem_Voice", "SettingsSection_Playback", null),
        ("BusNumberItem_System", "SettingsSection_Playback", null), ("BusNumberItem_Ambient", "SettingsSection_Playback", null),
        ("LoopSongsCheckBox", "SettingsSection_Playback", null), ("ScdVersionShiftCheckBox", "SettingsSection_Playback", null),
        ("FadeWithDistanceCheckBox", "SettingsSection_Playback", null), ("FadeBackgroundMusicCheckBox", "SettingsSection_Playback", null),
        ("ShowBpmInNameCheckBox", "SongNameDetailsLabel", null), ("ShowKeyInNameCheckBox", "SongNameDetailsLabel", null),
        ("ShowCamelotInNameCheckBox", "SongNameDetailsLabel", null), ("ShowLengthInNameCheckBox", "SongNameDetailsLabel", null),
        ("ShowEnergyInNameCheckBox", "SongNameDetailsLabel", null),
        ("BlendFilterOnAddCheckBox", "BlendSettingsLabel", "Click=BlendFilterOnAddCheckBox_Click"), ("BlendExpandOnAddCheckBox", "BlendSettingsLabel", null),
        ("AiScoreCheckBox", "AiScoreLabel", null), ("AiScoreHintText", "AiScoreLabel", null),
        ("YtCookiesLabel", "SettingsSection_Downloads", null), ("CookieStatusText", "SettingsSection_Downloads", null),
        ("ClearCookiesButton", "SettingsSection_Downloads", "Click=ClearCookiesButton_Click"), ("SoundCloudAccountLabel", "SettingsSection_Downloads", null),
        ("SoundCloudStatusText", "SettingsSection_Downloads", null), ("SoundCloudSignInButton", "SettingsSection_Downloads", "Click=SoundCloudSignInButton_Click"),
        ("SoundCloudSignOutButton", "SettingsSection_Downloads", "Click=SoundCloudSignOutButton_Click"),
        ("BackupsLabel", "SettingsSection_Maintenance", null), ("BackupComboBox", "SettingsSection_Maintenance", "SelectionChanged=BackupComboBox_SelectionChanged"),
        ("LoadBackupButton", "SettingsSection_Maintenance", "Click=LoadBackupButton_Click"), ("BackupsHintText", "SettingsSection_Maintenance", null),
        ("BackupsHint", "SettingsSection_Maintenance", null), ("OpenBackupsButton", "SettingsSection_Maintenance", "Click=OpenBackupsButton_Click"),
        ("OrganizeLibraryButton", "SettingsSection_Maintenance", "Click=OrganizeLibraryButton_Click"),
        ("RepairLibraryButton", "SettingsSection_Maintenance", "Click=RepairLibraryButton_Click"),
        ("ConvertToStereoButton", "SettingsSection_Maintenance", "Click=ConvertToStereoButton_Click"),
        ("UpdateChannelComboBox", "UpdateChannelLabel", null), ("UpdateChannelItem_Stable", "UpdateChannelLabel", null),
        ("UpdateChannelItem_Testing", "UpdateChannelLabel", null), ("UpdateChannelHint", "UpdateChannelLabel", null),
        ("LanguageLabel", "SettingsSection_General", null), ("LanguageComboBox", "SettingsSection_General", null),
        ("LanguageItem_System", "SettingsSection_General", null), ("BackgroundImageLabel", "SettingsSection_General", null),
        ("BackgroundImageTextBox", "SettingsSection_General", null), ("BrowseBackgroundButton", "SettingsSection_General", "Click=BrowseBackgroundButton_Click"),
    ];

    [Fact] // [AC-settings-sections-mod-picker-1]
    public void Xaml_EveryExistingNameAndUidKept()
    {
        var sections = Sections();
        foreach (var (id, section, handler) in Kept)
        {
            var owner = sections.Single(s => Uid(s.Elements().First()) == section);
            var el = owner.Descendants().SingleOrDefault(e => Uid(e) == id || (string?)e.Attribute(X + "Name") == id);
            Assert.True(el != null, $"{id} not in {section}");
            if (handler != null)
            {
                var parts = handler.Split('=');
                Assert.Equal(parts[1], (string?)el!.Attribute(parts[0]));
            }
        }
        var root = XDocument.Parse(Src("ui/SettingsDialog.xaml")).Root!;
        Assert.Equal("SettingsDlg", Uid(root));
        Assert.Equal("OkButton_Click", (string?)root.Attribute("PrimaryButtonClick"));
    }

    [Fact] // [AC-settings-sections-mod-picker-2] [AC-settings-sections-mod-picker-3]
    public void Xaml_ModPickerBesideBrowse()
    {
        var library = Sections()[0];
        var picker = library.Descendants(P + "ComboBox").Single(e => (string?)e.Attribute(X + "Name") == "ModPickerComboBox");
        Assert.Equal("ModPickerComboBox", Uid(picker));
        Assert.Equal("ModPickerComboBox_SelectionChanged", (string?)picker.Attribute("SelectionChanged"));
        Assert.Equal("False", (string?)picker.Attribute("IsEnabled"));
        var grid = picker.Parent!;
        Assert.Equal(P + "Grid", grid.Name);
        Assert.Contains(grid.Elements(), e => Uid(e) == "BrowseModDirButton");
        var next = (XElement)grid.NextNode!;
        Assert.Equal("DirectoryPathTextBox", (string?)next.Attribute(X + "Name"));
    }

    [Fact] // [AC-settings-sections-mod-picker-3] [EDGE-settings-sections-mod-picker-26] [EDGE-settings-sections-mod-picker-17]
    public void Code_ScanOffUiThreadWithLoadingState()
    {
        string code = Code();
        string ctor = Method(code, "public SettingsDialog()");
        Assert.Contains("this.Loaded += async (_, _) => await RefreshModCandidatesAsync();", ctor);
        Assert.DoesNotContain("MusicModScan", ctor);
        string refresh = Block(code, "private async Task RefreshModCandidatesAsync()");
        int guard = At(refresh, "if (_modScan == null)");
        int loading = At(refresh, "AppStrings.ModPicker_Loading");
        int scan = At(refresh, "Task.Run(() => Utils.MusicModScan.FindCandidates(");
        Assert.True(guard < loading && loading < scan && scan < At(refresh, "await _modScan"));
    }

    [Fact] // [EDGE-settings-sections-mod-picker-1] [EDGE-settings-sections-mod-picker-2]
    public void Code_RefreshWrappedWhole()
    {
        string refresh = Block(Code(), "private async Task RefreshModCandidatesAsync()");
        string body = refresh[(refresh.IndexOf('{') + 1)..].TrimStart();
        Assert.StartsWith("try", body);
        int tryAt = At(refresh, "try");
        int catchAt = refresh.LastIndexOf("catch (Exception ex)", StringComparison.Ordinal);
        Assert.True(catchAt > 0);
        string handler = refresh[catchAt..];
        Assert.Contains("LogWarn(\"Could not list music mods", handler);
        Assert.Contains("AppStrings.ModPicker_None", handler);
        int none = At(refresh, "else SetModPickerItems(new(), new List<string> { AppStrings.ModPicker_None }, false, 0);");
        Assert.True(At(refresh, "if (found.Count > 0) SetModPickerItems(found,") < none && none < catchAt);
        foreach (var s in new[] { "await _modScan", "FirstRunPreselect(", "SyncModPicker();", "RefreshBaselineScdDisplay();" })
        {
            int i = At(refresh, s);
            Assert.True(tryAt < i && i < catchAt, s);
        }
    }

    [Fact] // [EDGE-settings-sections-mod-picker-28] [EDGE-settings-sections-mod-picker-14] [AC-settings-sections-mod-picker-4]
    public void Code_PickerWritesGuarded()
    {
        string code = Code();
        string set = Block(code, "private void SetModPickerItems(");
        string sync = Block(code, "private void SyncModPicker()");
        var writes = new Regex(@"ModPickerComboBox\.(ItemsSource|SelectedIndex)\s*=(?!=)");
        int inMethods = writes.Matches(set).Count + writes.Matches(sync).Count;
        Assert.Equal(writes.Matches(code).Count, inMethods);

        foreach (var m in new[] { set, sync })
        {
            int on = At(m, "_syncingModPicker = true;");
            var hits = writes.Matches(m);
            Assert.True(on < hits[0].Index);
            Assert.True(hits[^1].Index < At(m, "finally { _syncingModPicker = false; }"));
        }
        Assert.True(At(set, "ModPickerComboBox.SelectedIndex = -1;") < At(set, "_modCandidates = candidates;")
            && At(set, "_modCandidates = candidates;") < At(set, "ModPickerComboBox.ItemsSource ="));
        Assert.Equal(2, Count(code, "_modCandidates = ")); // the field initializer, and SetModPickerItems
        Assert.Contains("private List<Utils.MusicModCandidate> _modCandidates = new();", code);

        string changed = Block(code, "private void ModPickerComboBox_SelectionChanged(");
        int write = At(changed, "DirectoryPathTextBox.Text =");
        Assert.True(At(changed, "if (_syncingModPicker) return;") < write);
        Assert.True(At(changed, "if (i < 0 || i >= _modCandidates.Count) return;") < write);
        Assert.Contains("Utils.MusicModScan.SameFolder(", sync);
        Assert.Contains("_modCandidates.FindIndex(", sync);
        Assert.DoesNotContain("DirectoryPathTextBox.Text =", sync);
    }

    [Fact] // [AC-settings-sections-mod-picker-5] [EDGE-settings-sections-mod-picker-16] [EDGE-settings-sections-mod-picker-17] [EDGE-settings-sections-mod-picker-32]
    public void Code_PreselectOnceViaPureRule()
    {
        string code = Code();
        string refresh = Block(code, "private async Task RefreshModCandidatesAsync()");
        int done = At(refresh, "_modPreselectDone = true;");
        int rule = At(refresh, "Utils.MusicModScan.FirstRunPreselect(Settings.SavedModName, DirectoryPathTextBox.Text, _initialModFolderText, IsModFolder(DirectoryPathTextBox.Text), found)");
        Assert.True(At(refresh, "if (!_modPreselectDone)") < done && done < rule);
        Assert.Contains("if (pick != null) DirectoryPathTextBox.Text = pick;", refresh);
        string ctor = Method(code, "public SettingsDialog()");
        Assert.True(At(ctor, "_initialModFolderText = DirectoryPathTextBox.Text") > At(ctor, "DirectoryPathTextBox.Text ="));
    }

    [Fact] // [AC-settings-sections-mod-picker-5] [EDGE-settings-sections-mod-picker-22] [EDGE-settings-sections-mod-picker-23]
    public void Code_NoPersistOutsideOkOrEdit()
    {
        string code = Code();
        string[] sigs =
        [
            "private async Task RefreshModCandidatesAsync()", "private void SetModPickerItems(", "private void SyncModPicker()",
            "private void ModPickerComboBox_SelectionChanged(", "private void DirectoryPathTextBox_TextChanged(",
            "private void QueueSoundPathLookup(", "private void RefreshBaselineScdDisplay(",
        ];
        foreach (var sig in sigs)
        {
            string m = Block(code, sig);
            foreach (var bad in new[] { "Settings.ModName =", "Settings.PenumbraLocation =", "Settings.BaselineScdKey =", "CommitModFolder" })
                Assert.DoesNotContain(bad, m);
        }
        Assert.Equal(2, Count(code, "CommitModFolderAndSoundPath(") - 1); // the definition, plus OK and Edit
        string commit = Block(code, "private void CommitModFolderAndSoundPath(");
        Assert.Equal(2, Count(code, "CommitModFolder(")); // its definition, and the call inside CommitModFolderAndSoundPath
        Assert.Equal(1, Count(commit, "CommitModFolder(modFolder);"));
    }

    [Fact] // [AC-settings-sections-mod-picker-6] [AC-settings-sections-mod-picker-7] [EDGE-settings-sections-mod-picker-15] [EDGE-settings-sections-mod-picker-20] [EDGE-settings-sections-mod-picker-30]
    public void Code_CommitWritesSoundPathOnlyOnSwitch()
    {
        string code = Code();
        string commit = Block(code, "private void CommitModFolderAndSoundPath(");
        int pending = At(commit, "PendingSoundPath(computeIfMissing: true)");
        int folder = At(commit, "CommitModFolder(modFolder);");
        int guard = At(commit, "if (soundPath != null)");
        Assert.True(pending < folder && folder < guard && guard < At(commit, "Settings.BaselineScdKey = soundPath;"));

        string pend = Block(code, "private string? PendingSoundPath(");
        int notFolder = At(pend, "if (!IsModFolder(box)) return null;");
        int inspect = At(pend, "Utils.MusicModScan.Inspect(folder)");
        Assert.True(notFolder < At(pend, "current = CurrentModFolder();") && notFolder < inspect);
        Assert.True(At(pend, "if (!computeIfMissing) return null;") < inspect); // a miss at OK or Edit is read now
        Assert.Contains("return Utils.MusicModScan.SoundPathToSave(folder, current, path);", pend);
        Assert.True(At(commit, "string? old = soundPath != null ? Settings.BaselineScdKey : null;") < folder);
        Assert.Contains("_savedScdDisplay = null;", commit);
        string current = Block(code, "private static string? CurrentModFolder()");
        Assert.Contains("Settings.ModName", current);
        Assert.DoesNotContain("SavedModName", current);
        Assert.Contains("CommitModFolderAndSoundPath(DirectoryPathTextBox.Text);", Method(code, "private void OkButton_Click("));
    }

    [Fact] // [AC-settings-sections-mod-picker-6]
    public void Code_PendingShownInSoundPathLine()
    {
        string code = Code();
        string show = Block(code, "private void RefreshBaselineScdDisplay(");
        Assert.Contains("AppStrings.BaselineScdPending(", show);
        Assert.Contains("_savedScdDisplay ??= Utils.PenumbraMeta.NormalizeScdKey(Settings.BaselineScdKey)", show);
        string edit = Method(code, "private async void EditSoundPathButton_Click(");
        Assert.True(At(edit, "_savedScdDisplay = null;", At(edit, "new SoundPathDialog(modRoot)")) < At(edit, "RefreshBaselineScdDisplay();", At(edit, "new SoundPathDialog(modRoot)")));
        string changed = Block(code, "private void DirectoryPathTextBox_TextChanged(");
        Assert.Contains("RefreshBaselineScdDisplay(", changed);
        Assert.Contains("QueueSoundPathLookup(", changed);
        Assert.Equal(1, Count(changed, "CurrentModFolder()")); // once per keystroke
        Assert.True(At(changed, "if (!IsModFolder(DirectoryPathTextBox.Text))") < At(changed, "CurrentModFolder()"));
        string lookup = Block(code, "private void QueueSoundPathLookup(");
        Assert.Contains("Task.Run(() =>", lookup);
        Assert.Contains("Utils.MusicModScan.Inspect(", lookup);
        Assert.Contains("DispatcherQueue.TryEnqueue", lookup);
    }

    [Fact] // [AC-settings-sections-mod-picker-8] [EDGE-settings-sections-mod-picker-21]
    public void Code_EditCommitsFolderAndSoundPathBeforeEditor()
    {
        string edit = Method(Code(), "private async void EditSoundPathButton_Click(");
        int commit = At(edit, "CommitModFolderAndSoundPath(typed);");
        int root = At(edit, "Utils.PenumbraMeta.ModRoot");
        Assert.True(commit < root && root < At(edit, "new SoundPathDialog(modRoot)"));
        Assert.Equal(1, Count(edit, "ApplyAiScoreSettingAsync(this)"));
    }

    [Fact] // [AC-settings-sections-mod-picker-9] [EDGE-settings-sections-mod-picker-27]
    public void Settings_StartupGuessUnchanged_SavedModNameNeverGuesses()
    {
        string s = Src("Settings.cs");
        Assert.Contains("GuessModName(defaultName, \"a built-in default name\")", s);
        Assert.Contains("[yue & lu's]", s);
        Assert.DoesNotContain("MusicModScan", s);
        string saved = Block(s, "internal static string? SavedModName");
        Assert.Contains("GetValue(\"ModName\")", saved);
        Assert.DoesNotContain("GuessModName", saved);
        Assert.DoesNotContain("s_guessedModName", saved);
    }

    [Fact] // [EDGE-settings-sections-mod-picker-24]
    public void Code_LabelShowsFolderOnlyForSharedNames()
    {
        string label = Block(Code(), "private static List<string> ModPickerLabels(");
        Assert.Contains("AppStrings.ModPickerCandidate(", label);
        Assert.Contains("shared.Contains(c.Name) ? $\"{c.Name} ({c.Folder})\" : c.Name", label);
        Assert.Contains("GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)", label);
    }

    [Fact] // [AC-settings-sections-mod-picker-10]
    public void Strings_AllLocalesHaveNewKeys()
    {
        string[] keys =
        [
            "SettingsSection_Library.Text", "SettingsSection_Playback.Text", "SettingsSection_Downloads.Text", "SettingsSection_Maintenance.Text",
            "SettingsSection_General.Text", "ModPickerComboBox.PlaceholderText", "ModPicker_Loading", "ModPicker_None",
            "ModPicker_Candidate", "ModPicker_CandidateOne", "BaselineScd_Pending",
        ];
        Dictionary<string, string> Load(string loc) => XDocument.Load(Path.Combine(Root(), "Strings", loc, "Resources.resw")).Root!
            .Elements("data").Where(d => keys.Contains((string?)d.Attribute("name"))).ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");
        Assert.Equal(7, Directory.GetDirectories(Path.Combine(Root(), "Strings")).Length);
        var en = Load("en-US");
        foreach (var loc in new[] { "en-US", "de-DE", "es-ES", "fr-FR", "nl-NL", "sv-SE", "zh-Hans" })
        {
            var t = Load(loc);
            foreach (var k in keys) Assert.False(string.IsNullOrWhiteSpace(t.GetValueOrDefault(k)), $"{loc} {k}");
            Assert.Contains("{0}", t["ModPicker_Candidate"]);
            Assert.Contains("{1}", t["ModPicker_Candidate"]);
            foreach (var k in new[] { "ModPicker_CandidateOne", "BaselineScd_Pending" })
            {
                Assert.Contains("{0}", t[k]);
                Assert.DoesNotContain("{1}", t[k]);
            }
            foreach (var k in keys.Take(8)) Assert.DoesNotContain("{", t[k]);
            if (loc != "en-US")
            {
                Assert.NotEqual(en["ModPicker_None"], t["ModPicker_None"]);
                Assert.NotEqual(en["BaselineScd_Pending"], t["BaselineScd_Pending"]);
            }
        }
    }
}
