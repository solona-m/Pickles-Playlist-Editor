using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Pickles_Playlist_Editor
{
    public sealed partial class SettingsDialog : ContentDialog
    {
        private bool _loading = true;

        // Mod picker: filled once per dialog off the UI thread; nothing is saved before OK or Edit.
        private List<Utils.MusicModCandidate> _modCandidates = new();
        private Task<List<Utils.MusicModCandidate>>? _modScan;
        private readonly Dictionary<string, string> _soundPathByFolder = new(StringComparer.OrdinalIgnoreCase);
        private bool _syncingModPicker, _modPreselectDone;
        private string _initialModFolderText = string.Empty;
        private string? _savedScdDisplay; // cached: Settings.BaselineScdKey can list the Penumbra root

        /// <summary>Set while this dialog has hidden itself for another one and will reopen; the caller skips its closing check.</summary>
        internal bool SteppedAside { get; private set; }

        // Paths the sound path editor renamed the mod away from this session.
        private readonly HashSet<string> _renamedFrom = new(StringComparer.OrdinalIgnoreCase);

        private int _modHintGeneration;
        private string? _modHintUseFolder;

        public SettingsDialog()
        {
            this.InitializeComponent();

            try
            {
                if (!string.IsNullOrWhiteSpace(Settings.ModName))
                {
                    DirectoryPathTextBox.Text = Path.Combine(
                        Settings.PenumbraLocation ?? string.Empty,
                        Settings.ModName ?? string.Empty);
                }
                _initialModFolderText = DirectoryPathTextBox.Text ?? string.Empty;
                RefreshBaselineScdDisplay();
                BackgroundImageTextBox.Text = Settings.BackgroundImagePath;
                ScdVolumePercentageBox.Value = Settings.ScdVolumePercentage;
                NormalizationLoudnessBox.Value = Settings.NormalizationLoudness;
                LoopSongsCheckBox.IsChecked = Settings.LoopSongs;
                NormalizeVolumeCheckBox.IsChecked = Settings.NormalizeVolume;
                ScdVersionShiftCheckBox.IsChecked = Settings.ScdVersionShift;
                FadeWithDistanceCheckBox.IsChecked = Settings.FadeWithDistance;
                AutoReloadCheckBox.IsChecked = Settings.AutoReloadMod;
                FadeBackgroundMusicCheckBox.IsChecked = Settings.FadeBackgroundMusic;
                NameFromTagsCheckBox.IsChecked = Settings.NameSongsFromTags;
                ToolTipService.SetToolTip(NameFromTagsCheckBox, AppStrings.Get("NameFromTags_Tip"));
                ShowBpmInNameCheckBox.IsChecked = Settings.ShowBpmInName;
                ShowKeyInNameCheckBox.IsChecked = Settings.ShowKeyInName;
                ShowCamelotInNameCheckBox.IsChecked = Settings.ShowCamelotInName;
                ShowLengthInNameCheckBox.IsChecked = Settings.ShowLengthInName;
                ShowEnergyInNameCheckBox.IsChecked = Settings.ShowEnergyInName;
                ToolTipService.SetToolTip(ShowEnergyInNameCheckBox, AppStrings.Get("ShowEnergyInName_Tip"));
                AiScoreCheckBox.IsChecked = Settings.AiScoreEnabled;
                AiScoreHintText.Text = AppStrings.AiScoreHint(AiScoreText.DownloadMb);
                BusNumberComboBox.SelectedIndex = BusNumberToIndex(Settings.BusNumber);
                SelectCurrentLanguage();
                UpdateCookieStatus();
                UpdateSoundCloudStatus();
            }
            catch (Exception e) {
                Console.WriteLine(e.ToString());
            }

            // Deliberately outside the block above. That block starts with Settings.ModName, which
            // reaches Penumbra over IPC and can throw — and its catch would then skip every
            // remaining initializer, leaving this dropdown blank. A blank dropdown that OK still
            // acts on is how a tester gets silently moved off test builds, so it is initialized on
            // its own and cannot be collateral damage from an unrelated failure.
            try
            {
                SelectCurrentUpdateChannel();
            }
            catch (Exception e)
            {
                Utils.Logger.LogWarn("Could not preselect the update channel: {Error}", e.Message);
            }

            // Enumerating backups parses every group file of every saved set, so it cannot run here —
            // the constructor is on the UI thread and the dialog would not paint until it finished.
            // Loaded fires with the controls already up, which is what lets the dropdown show its own
            // "loading" state instead of the dialog appearing frozen.
            this.Loaded += async (_, _) => await RefreshBackupsAsync();
            this.Loaded += async (_, _) => await RefreshModCandidatesAsync();

            // Outside the block above too: these getters never throw, and a skipped load would let OK overwrite them.
            BlendFilterOnAddCheckBox.IsChecked = Settings.BlendFilterOnAdd;
            BlendExpandOnAddCheckBox.IsChecked = Settings.BlendExpandOnAdd;
            BlendItGroupSizeBox.Value = Settings.BlendItGroupSize;
            SyncBlendExpandEnabled();

            _loading = false;
            ValidateFields();
        }

        private void BlendFilterOnAddCheckBox_Click(object sender, RoutedEventArgs e) => SyncBlendExpandEnabled();

        private void SyncBlendExpandEnabled() => BlendExpandOnAddCheckBox.IsEnabled = BlendFilterOnAddCheckBox.IsChecked == true;

        private void ValidateFields()
        {
            // The sound path is no longer checked here: SoundPathDialog owns it, and validates it
            // far more thoroughly than an EndsWith(".scd") ever did.
            IsPrimaryButtonEnabled = IsModFolder(DirectoryPathTextBox.Text);
        }

        /// <summary>
        /// The text box's path, spelled the one way both OK and the sound-path editor read it.
        ///
        /// Trimming here rather than at each call site is what keeps the two in step: with the
        /// whitespace trim on one path only, a pasted path with a stray space made OK stay disabled
        /// while the editor happily committed the same folder.
        /// </summary>
        private static string CleanPath(string? raw) =>
            (raw ?? string.Empty).Trim().TrimEnd('\\', '/');

        /// <summary>
        /// Whether this path is a Penumbra mod folder — the one bar OK and the sound-path editor
        /// both measure against, so the editor can never be handed a folder OK would refuse.
        /// </summary>
        private static bool IsModFolder(string? path)
        {
            string clean = CleanPath(path);
            if (clean.Length == 0) return false;
            try
            {
                return Directory.Exists(clean)
                    && File.Exists(Path.Combine(clean, Utils.PenumbraMeta.MetaFile));
            }
            catch
            {
                return false; // unparseable as a path at all
            }
        }

        /// <summary>
        /// Saves the mod folder as the two halves the rest of the app reads it in.
        ///
        /// Shared by OK and the sound-path editor so there is one spelling of that split. Both
        /// setters forget cached state only on a REAL change, so committing the same folder twice
        /// costs nothing.
        /// </summary>
        internal static void CommitModFolder(string modFolder)
        {
            string path = CleanPath(modFolder);
            string modName = Path.GetFileName(path);
            string penLocation = path.Length > modName.Length
                ? path[..^modName.Length]
                : path + Path.DirectorySeparatorChar;
            Settings.ModName = modName;
            Settings.PenumbraLocation = penLocation;
        }

        // ---- sound path ------------------------------------------------------------------------

        private void RefreshBaselineScdDisplay(string? current = null, bool currentKnown = false)
        {
            string? pending = PendingSoundPath(false, current, currentKnown);
            BaselineScdValueText.Text = pending != null
                ? AppStrings.BaselineScdPending(pending)
                : _savedScdDisplay ??= Utils.PenumbraMeta.NormalizeScdKey(Settings.BaselineScdKey);
        }

        // ---- mod picker ------------------------------------------------------------------------

        private async Task RefreshModCandidatesAsync()
        {
            try
            {
                if (_modScan == null)
                {
                    SetModPickerItems(new(), new List<string> { AppStrings.ModPicker_Loading }, false, 0);
                    string root = Settings.PenumbraLocation ?? string.Empty;
                    _modScan = Task.Run(() => Utils.MusicModScan.FindCandidates(root));
                }
                var found = await _modScan;

                foreach (var c in found)
                    _soundPathByFolder[CleanPath(c.FullPath)] = c.SoundPath;
                if (found.Count > 0) SetModPickerItems(found, ModPickerLabels(found), true, -1);
                else SetModPickerItems(new(), new List<string> { AppStrings.ModPicker_None }, false, 0);

                // Only an untouched first-run box with no working guess gets the top mod; saved on OK.
                if (!_modPreselectDone)
                {
                    _modPreselectDone = true;
                    string? pick = Utils.MusicModScan.FirstRunPreselect(Settings.SavedModName, DirectoryPathTextBox.Text, _initialModFolderText, IsModFolder(DirectoryPathTextBox.Text), found);
                    if (pick != null) DirectoryPathTextBox.Text = pick;
                }
                SyncModPicker();
                RefreshBaselineScdDisplay();
                QueueModHint(); // a saved VFX mod shows its hint on open, now with a suggestion
            }
            catch (Exception ex)
            {
                Utils.Logger.LogWarn("Could not list music mods: {Error}", ex.Message);
                try { SetModPickerItems(new(), new List<string> { AppStrings.ModPicker_None }, false, 0); } catch { }
            }
        }

        // The folder is added only to tell apart mods that share a name; long labels get cut off.
        private static List<string> ModPickerLabels(List<Utils.MusicModCandidate> found)
        {
            var shared = found.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)
                .Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return found.Select(c => AppStrings.ModPickerCandidate(shared.Contains(c.Name) ? $"{c.Name} ({c.Folder})" : c.Name, c.SongCount)).ToList();
        }

        // Every programmatic write goes through here or SyncModPicker, so SelectionChanged can't echo it into the box.
        private void SetModPickerItems(List<Utils.MusicModCandidate> candidates, List<string> labels, bool enabled, int selectedIndex)
        {
            _syncingModPicker = true;
            try
            {
                ModPickerComboBox.SelectedIndex = -1;
                _modCandidates = candidates;
                ModPickerComboBox.ItemsSource = labels;
                ModPickerComboBox.SelectedIndex = selectedIndex;
                ModPickerComboBox.IsEnabled = enabled;
            }
            finally { _syncingModPicker = false; }
        }

        private void SyncModPicker()
        {
            if (_modCandidates.Count == 0) return; // a placeholder is showing
            _syncingModPicker = true;
            try
            {
                ModPickerComboBox.SelectedIndex = _modCandidates.FindIndex(c => Utils.MusicModScan.SameFolder(c.FullPath, DirectoryPathTextBox.Text));
            }
            finally { _syncingModPicker = false; }
        }

        private void ModPickerComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingModPicker) return;
            int i = ModPickerComboBox.SelectedIndex;
            if (i < 0 || i >= _modCandidates.Count) return;
            DirectoryPathTextBox.Text = _modCandidates[i].FullPath;
        }

        // The folder the app reads and writes now: the saved mod or this run's guess.
        private static string? CurrentModFolder()
        {
            string? mod = Settings.ModName;
            return string.IsNullOrWhiteSpace(mod) ? null : Path.Combine(Settings.PenumbraLocation ?? string.Empty, mod);
        }

        private void QueueSoundPathLookup(string text, string? current)
        {
            if (!IsModFolder(text)) return;
            string folder = CleanPath(text);
            if (Utils.MusicModScan.SameFolder(folder, current) || _soundPathByFolder.ContainsKey(folder)) return;
            _ = Task.Run(() =>
            {
                string path;
                try { path = Utils.MusicModScan.Inspect(folder)?.SoundPath ?? string.Empty; }
                catch (Exception ex)
                {
                    Utils.Logger.LogWarn("Could not read the picked mod's sound path: {Error}", ex.Message);
                    path = string.Empty;
                }
                DispatcherQueue.TryEnqueue(() =>
                {
                    _soundPathByFolder[folder] = path;
                    if (Utils.MusicModScan.SameFolder(DirectoryPathTextBox.Text, folder)) RefreshBaselineScdDisplay();
                });
            });
        }

        /// <summary>The picked mod's most-used sound path, when OK would switch mods; else null.</summary>
        private string? PendingSoundPath(bool computeIfMissing, string? current = null, bool currentKnown = false)
        {
            string box = DirectoryPathTextBox.Text;
            if (!IsModFolder(box)) return null;
            if (!currentKnown) current = CurrentModFolder();
            string folder = CleanPath(box);
            if (Utils.MusicModScan.SameFolder(folder, current)) return null;
            if (!_soundPathByFolder.TryGetValue(folder, out var path))
            {
                if (!computeIfMissing) return null;
                path = Utils.MusicModScan.Inspect(folder)?.SoundPath ?? string.Empty;
                _soundPathByFolder[folder] = path;
            }
            return Utils.MusicModScan.SoundPathToSave(folder, current, path);
        }

        /// <summary>OK and Edit: saves the folder, then the picked mod's sound path when this switched mods.</summary>
        private void CommitModFolderAndSoundPath(string modFolder)
        {
            string? soundPath = PendingSoundPath(computeIfMissing: true);
            string? old = soundPath != null ? Settings.BaselineScdKey : null;
            CommitModFolder(modFolder);
            _savedScdDisplay = null;
            if (soundPath != null)
            {
                Utils.Logger.LogInfo("Settings: sound path set to '{Path}' for the picked mod (was '{Old}').", soundPath, old);
                Settings.BaselineScdKey = soundPath;
            }
        }

        /// <summary>
        /// Opens the sound-path editor.
        ///
        /// The path, the picker and the rename all moved into their own dialog: the rename needs a
        /// preview, a live length check and a companion-mod list, which is more than a Settings row
        /// can carry — and the key and the rename are dangerous to confuse, so they belong side by
        /// side rather than one of them buried in a list of toggles.
        ///
        /// WinUI allows one ContentDialog at a time, so Settings steps aside and comes back, the same
        /// dance <see cref="SoundCloudSignInButton_Click"/> does. XamlRoot is captured first because
        /// it is not reliable to read after Hide().
        ///
        /// The mod folder is saved BEFORE the editor opens rather than waiting for OK. Everything in
        /// there — the picker, the prefilled key, the rename — is about one specific mod, and the
        /// rename half reads that mod from Settings, so opening it on an uncommitted folder pointed
        /// the two halves at different mods and showed the user the wrong one's paths. Committing is
        /// not the surprise it looks like: this dialog's caller reloads the library when it closes
        /// whether or not OK was pressed.
        ///
        /// A box holding something that is NOT a mod folder — a half-typed path, a parent directory,
        /// or the empty box of a first run — falls back to the configured mod rather than being
        /// passed along uncommitted. Handing the editor a folder Settings never saved is what let the
        /// two halves disagree: the editor would describe one folder while the rename planned against
        /// another, and a rename is not an operation to run on a mod the user was not looking at.
        /// </summary>
        private async void EditSoundPathButton_Click(object sender, RoutedEventArgs e)
        {
            var xamlRoot = this.XamlRoot;
            string typed = DirectoryPathTextBox.Text;
            if (IsModFolder(typed))
                CommitModFolderAndSoundPath(typed);

            // Read AFTER the commit, so this is the folder the rename half will resolve to as well.
            string modRoot = Utils.PenumbraMeta.ModRoot;

            SteppedAside = true;
            Hide();

            try
            {
                var dialog = new SoundPathDialog(modRoot) { XamlRoot = xamlRoot };
                await dialog.ShowAsync();
                _renamedFrom.UnionWith(dialog.RenamedFrom);

                // Check the result now, while Settings is still out of the way; reuses the editor's own scan.
                var outcome = await App.MainWindow.CheckDjSetupAsync(DjSetupTrigger.SoundPath, _renamedFrom, dialog.FinishedScan);
                _renamedFrom.UnionWith(outcome.RenamedFrom);
                if (outcome.Changed) DirectoryPathTextBox.Text = Utils.PenumbraMeta.ModRoot;
            }
            catch (Exception ex)
            {
                Utils.Logger.LogError("Could not open the sound path editor: {Error}", ex.Message);
            }

            _savedScdDisplay = null; // the editor may have renamed the key
            RefreshBaselineScdDisplay();

            bool again = false;
            try
            {
                SteppedAside = false;
                await this.ShowAsync();
                again = SteppedAside; // stepped aside once more: that pass runs the closing check
            }
            catch (Exception ex)
            {
                // Reopening is a convenience; whatever the editor did is already saved.
                Utils.Logger.LogWarn("Could not reopen Settings after editing the sound path: {Error}", ex.Message);
            }

            // That reopen was a second ShowAsync, so OpenSettingsAsync already returned when Hide()
            // completed the first one. A channel change made in this second pass is ours to act on.
            // Same reasoning as the channel flag: OpenSettingsAsync already read and acted on
            // these when Hide() completed the first ShowAsync, so a change made in this second
            // pass is ours to apply.
            await App.MainWindow.ApplyAiScoreSettingAsync(this);

            if (NamingOptionsChanged)
                await App.MainWindow.ApplyNamingOptionsAsync();
            App.MainWindow.ContinueAiScoreAfterSettings(libraryFresh: NamingOptionsChanged);

            if (UpdateChannelChanged)
                await App.MainWindow.CheckForUpdatesAsync();

            if (!again)
                await App.MainWindow.CheckDjSetupAsync(DjSetupTrigger.Settings, _renamedFrom);
        }

        private void BrowseButton_Click(object sender, RoutedEventArgs e)
        {
            using var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Select Penumbra mod directory",
                UseDescriptionForTitle = true,
                SelectedPath = Directory.Exists(DirectoryPathTextBox.Text) ? DirectoryPathTextBox.Text : string.Empty
            };

            if (dialog.ShowDialog(GetOwnerWindow()) != System.Windows.Forms.DialogResult.OK)
                return;

            DirectoryPathTextBox.Text = dialog.SelectedPath;
            ValidateFields();
        }

        private void BrowseBackgroundButton_Click(object sender, RoutedEventArgs e)
        {
            using var dialog = new System.Windows.Forms.OpenFileDialog
            {
                Title = "Select background image",
                Filter = "Image files (*.png;*.jpg;*.jpeg;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif|All files (*.*)|*.*",
                CheckFileExists = true,
                Multiselect = false,
                InitialDirectory = GetExistingParentDirectory(BackgroundImageTextBox.Text)
            };

            if (dialog.ShowDialog(GetOwnerWindow()) == System.Windows.Forms.DialogResult.OK)
                BackgroundImageTextBox.Text = dialog.FileName;
        }

        private static string GetExistingDirectory(string? path) =>
            !string.IsNullOrWhiteSpace(path) && Directory.Exists(path) ? path : string.Empty;

        private static string GetExistingParentDirectory(string? path)
        {
            try
            {
                return GetExistingDirectory(Path.GetDirectoryName(path ?? string.Empty));
            }
            catch
            {
                return string.Empty;
            }
        }

        private static System.Windows.Forms.IWin32Window GetOwnerWindow()
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
            return new Win32Window(hwnd);
        }

        private sealed class Win32Window(IntPtr handle) : System.Windows.Forms.IWin32Window
        {
            public IntPtr Handle { get; } = handle;
        }

        private void DirectoryPathTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ValidateFields();
            if (_loading) return;
            SyncModPicker();
            QueueModHint();
            if (!IsModFolder(DirectoryPathTextBox.Text)) { RefreshBaselineScdDisplay(); return; }
            string? current = CurrentModFolder(); // once per keystroke: ModName can list the Penumbra root
            RefreshBaselineScdDisplay(current, true);
            QueueSoundPathLookup(DirectoryPathTextBox.Text, current);
        }

        /// <summary>
        /// Warns under the mod box when it holds a mod with no songs (often the effects mod), a folder
        /// inside a mod, or the Penumbra folder itself, with a button for the likely right one. Off the UI thread.
        /// </summary>
        private void QueueModHint()
        {
            int generation = ++_modHintGeneration;
            string box = CleanPath(DirectoryPathTextBox.Text);
            string root = Settings.PenumbraLocation ?? string.Empty;
            var scan = _modScan;
            string savedKey = Utils.PenumbraMeta.NormalizeScdKey(Settings.BaselineScdKey);
            _ = Task.Run(async () =>
            {
                Utils.ModHint? hint = null;
                try
                {
                    bool isMod = IsModFolder(box);
                    Utils.ModReadState? state = isMod ? Utils.DjSetupCheck.ReadModStrict(box) : null;
                    bool needsSuggestion = state == Utils.ModReadState.NoSongs || Utils.MusicModScan.SameFolder(box, root);
                    Utils.MusicModCandidate? suggested = null;
                    if (needsSuggestion && scan != null)
                        suggested = Utils.DjSetupCheck.SuggestMusicMod(await scan, savedKey, box,
                            c => Utils.PenumbraMeta.CollectScdKeys(c.FullPath)).Mod;
                    hint = Utils.DjSetupCheck.ModHintFor(box, root, isMod, state,
                        state == Utils.ModReadState.NoSongs && Utils.DjSetupCheck.LooksLikeVfxMod(box), suggested);
                }
                catch (Exception ex)
                {
                    Utils.Logger.LogWarn("Could not check the picked mod: {Error}", ex.Message);
                }
                DispatcherQueue.TryEnqueue(() => { if (generation == _modHintGeneration) ShowModHint(hint); });
            });
        }

        private void ShowModHint(Utils.ModHint? hint)
        {
            ModFolderHintPanel.Visibility = hint == null ? Visibility.Collapsed : Visibility.Visible;
            if (hint == null) return;
            ModFolderHintText.Text = hint.Kind switch
            {
                Utils.ModHintKind.NoSongsVfx => AppStrings.Settings_ModNoSongsVfx,
                Utils.ModHintKind.NoSongs => AppStrings.Settings_ModNoSongs,
                Utils.ModHintKind.InsideMod => AppStrings.SettingsInsideMod(hint.UseName ?? string.Empty),
                _ => AppStrings.Settings_IsPenumbraRoot,
            };
            _modHintUseFolder = hint.UseFolder;
            UseSuggestedModButton.Visibility = hint.UseFolder == null ? Visibility.Collapsed : Visibility.Visible;
            if (hint.UseFolder != null) UseSuggestedModButton.Content = AppStrings.SettingsUseMod(hint.UseName ?? hint.UseFolder);
        }

        private void UseSuggestedModButton_Click(object sender, RoutedEventArgs e)
        {
            if (_modHintUseFolder != null) DirectoryPathTextBox.Text = _modHintUseFolder;
        }

        // Bus 1 (Unknown) is intentionally excluded from the UI.
        // ComboBox indices: 0=BGM(0), 1=SoundEffect(2), 2=Voice(3), 3=System(4), 4=Ambient(5)
        private static readonly int[] IndexToBusMap = [16, 2, 3, 4, 5];

        private static int BusNumberToIndex(int busNumber) {
            int idx = System.Array.IndexOf(IndexToBusMap, busNumber);
            return idx >= 0 ? idx : 0;
        }

        private static int IndexToBusNumber(int index) =>
            (index >= 0 && index < IndexToBusMap.Length) ? IndexToBusMap[index] : 0;

        // Selects the ComboBox item whose Tag matches the saved language tag
        // (falls back to "System Default" at index 0).
        private void SelectCurrentLanguage()
        {
            string current = Settings.Language ?? string.Empty;
            foreach (var obj in LanguageComboBox.Items)
            {
                if (obj is ComboBoxItem item
                    && string.Equals((item.Tag as string) ?? string.Empty, current, StringComparison.OrdinalIgnoreCase))
                {
                    LanguageComboBox.SelectedItem = item;
                    return;
                }
            }
            LanguageComboBox.SelectedIndex = 0;
        }

        private string SelectedLanguageTag =>
            (LanguageComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;

        // Selects the ComboBox item whose Tag matches the saved channel. Settings.UpdateChannel
        // always answers "stable" or "testing" — never empty — so a miss can only mean the XAML
        // tags and the setting have drifted apart. The fallback matches by tag, not by position:
        // index 0 only happens to be the stable item today. If even that misses, the dropdown is
        // left unselected on purpose — SelectedUpdateChannel then reads null and OK leaves the
        // stored channel alone, which is safer than guessing on the user's behalf.
        private void SelectCurrentUpdateChannel()
        {
            UpdateChannelComboBox.SelectedItem =
                FindChannelItem(Settings.UpdateChannel) ?? FindChannelItem(Settings.UpdateChannelStable);
        }

        private ComboBoxItem? FindChannelItem(string channel) =>
            UpdateChannelComboBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals(item.Tag as string, channel, StringComparison.OrdinalIgnoreCase));

        // Null when the dropdown holds no selection — which means initialization failed, not that
        // the user chose stable. Callers must treat null as "leave the stored channel alone";
        // defaulting it to stable here would quietly unsubscribe a tester from test builds.
        private string? SelectedUpdateChannel =>
            (UpdateChannelComboBox.SelectedItem as ComboBoxItem)?.Tag as string;

        /// <summary>
        /// True when OK changed the update channel. The caller that owns this dialog
        /// (<see cref="MainWindow.OpenSettingsAsync"/>) reads it once the dialog has actually
        /// closed and re-checks for updates then — see the comment there for why it cannot be
        /// done from inside the OK handler.
        /// </summary>
        internal bool UpdateChannelChanged { get; private set; }

        /// <summary>
        /// True when OK changed which stats appear in song names, so every song's name needs
        /// rewriting. Read by <see cref="MainWindow.OpenSettingsAsync"/> after the dialog closes.
        /// </summary>
        internal bool NamingOptionsChanged { get; private set; }

        /// <summary>Ticked while off: the opt-in (consent, download) runs once the dialog has closed.</summary>
        internal bool AiScoreOptInRequested { get; private set; }

        internal bool AiScoreChanged { get; private set; }

        private void UpdateCookieStatus()
        {
            var status = Pickles_Playlist_Editor.Tools.YtDlpService.GetCookieStatus();
            CookieStatusText.Text = status switch
            {
                Pickles_Playlist_Editor.Tools.CookieStatus.Valid =>
                    "Cookies found. Age-restricted YouTube downloads are enabled.",
                Pickles_Playlist_Editor.Tools.CookieStatus.Expired =>
                    "Cookies found but they appear to be expired. Re-export cookies using the VRCVideoCacher browser extension.",
                Pickles_Playlist_Editor.Tools.CookieStatus.Invalid =>
                    "Cookies found but could not be read. Re-export cookies using the VRCVideoCacher browser extension.",
                _ => "No cookies found. Use the VRCVideoCacher browser extension to send cookies.",
            };
            ClearCookiesButton.IsEnabled = Pickles_Playlist_Editor.Tools.YtDlpService.HasCookies;
        }

        private void ClearCookiesButton_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
        {
            Pickles_Playlist_Editor.Tools.YtDlpService.ClearCookies();
            UpdateCookieStatus();
        }

        private void UpdateSoundCloudStatus()
        {
            bool signedIn = Pickles_Playlist_Editor.Tools.YtDlpService.HasSoundCloudSignIn;
            SoundCloudStatusText.Text = signedIn
                ? "Signed in. Tracks the artist marked as downloadable will come through at original quality instead of a 128kbps copy. Note that Go+ tracks protected with DRM still cannot be downloaded."
                : "Not signed in. Public tracks still download normally; signing in adds original-quality downloads and private tracks you have access to.";
            SoundCloudSignInButton.IsEnabled = !signedIn;
            SoundCloudSignOutButton.IsEnabled = signedIn;
        }

        private async void SoundCloudSignInButton_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
        {
            if (!SoundCloudLoginDialog.IsWebViewRuntimeAvailable())
            {
                SoundCloudStatusText.Text = "Signing in needs the Microsoft Edge WebView2 runtime, which isn't installed. Get it from https://developer.microsoft.com/microsoft-edge/webview2/ and then try again.";
                return;
            }

            // WinUI only allows one ContentDialog open at a time, so Settings has to step
            // aside for the login window and come back afterwards. Without the reopen the
            // user is dumped back to the main window with no confirmation that signing in
            // worked. Capture XamlRoot first — it isn't reliable to read after Hide().
            var xamlRoot = this.XamlRoot;
            SteppedAside = true;
            Hide();

            try
            {
                var login = new SoundCloudLoginDialog { XamlRoot = xamlRoot };
                await login.ShowAsync();
            }
            catch (Exception ex)
            {
                Utils.Logger.LogError("SoundCloud sign-in window failed: {Error}", ex.Message);
            }

            UpdateSoundCloudStatus();

            bool again = false;
            try
            {
                SteppedAside = false;
                await this.ShowAsync();
                again = SteppedAside;
            }
            catch (Exception ex)
            {
                // Reopening is a convenience; the sign-in itself already took effect.
                Utils.Logger.LogWarn("Could not reopen Settings after sign-in: {Error}", ex.Message);
            }

            // That reopen was a second ShowAsync, so OpenSettingsAsync already returned and read
            // UpdateChannelChanged back when Hide() completed the first one. A channel change made
            // in this second pass is ours to act on. The dialog is closed by now, so the update
            // prompt has the field to itself.
            // Same reasoning as the channel flag: OpenSettingsAsync already read and acted on
            // these when Hide() completed the first ShowAsync, so a change made in this second
            // pass is ours to apply.
            await App.MainWindow.ApplyAiScoreSettingAsync(this);

            if (NamingOptionsChanged)
                await App.MainWindow.ApplyNamingOptionsAsync();
            App.MainWindow.ContinueAiScoreAfterSettings(libraryFresh: NamingOptionsChanged);

            if (UpdateChannelChanged)
                await App.MainWindow.CheckForUpdatesAsync();

            if (!again)
                await App.MainWindow.CheckDjSetupAsync(DjSetupTrigger.Settings, _renamedFrom);
        }

        private void SoundCloudSignOutButton_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
        {
            Pickles_Playlist_Editor.Tools.YtDlpService.ClearSoundCloudSignIn();
            UpdateSoundCloudStatus();
        }

        private void OkButton_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            CommitModFolderAndSoundPath(DirectoryPathTextBox.Text);
            // A mod switch also saves the new mod's most-used sound path; renaming it stays with SoundPathDialog.
            Settings.BackgroundImagePath = BackgroundImageTextBox.Text.Trim();
            Settings.ScdVolumePercentage = (int)ScdVolumePercentageBox.Value;
            Settings.NormalizationLoudness = (int)NormalizationLoudnessBox.Value;
            Settings.LoopSongs = LoopSongsCheckBox.IsChecked == true;
            Settings.NormalizeVolume = NormalizeVolumeCheckBox.IsChecked == true;
            Settings.ScdVersionShift = ScdVersionShiftCheckBox.IsChecked == true;
            Settings.FadeWithDistance = FadeWithDistanceCheckBox.IsChecked == true;
            Settings.AutoReloadMod = AutoReloadCheckBox.IsChecked == true;
            Settings.FadeBackgroundMusic = FadeBackgroundMusicCheckBox.IsChecked == true;
            Settings.BlendFilterOnAdd = BlendFilterOnAddCheckBox.IsChecked == true;
            Settings.BlendExpandOnAdd = BlendExpandOnAddCheckBox.IsChecked == true;
            if (!double.IsNaN(BlendItGroupSizeBox.Value)) Settings.BlendItGroupSize = (int)Math.Clamp(Math.Round(BlendItGroupSizeBox.Value), 2, 10);
            Settings.BusNumber = IndexToBusNumber(BusNumberComboBox.SelectedIndex);

            // Every song's name has to be rewritten when these change, which is a write across the
            // whole library — too slow for a PrimaryButtonClick handler. Flagged here, run by the
            // caller once the dialog is down.
            NamingOptionsChanged =
                Settings.ShowBpmInName != (ShowBpmInNameCheckBox.IsChecked == true)
                || Settings.ShowKeyInName != (ShowKeyInNameCheckBox.IsChecked == true)
                || Settings.ShowCamelotInName != (ShowCamelotInNameCheckBox.IsChecked == true)
                || Settings.ShowLengthInName != (ShowLengthInNameCheckBox.IsChecked == true)
                || Settings.ShowEnergyInName != (ShowEnergyInNameCheckBox.IsChecked == true);

            Settings.NameSongsFromTags = NameFromTagsCheckBox.IsChecked == true; // new imports only: no library rename
            Settings.ShowBpmInName = ShowBpmInNameCheckBox.IsChecked == true;
            Settings.ShowKeyInName = ShowKeyInNameCheckBox.IsChecked == true;
            Settings.ShowCamelotInName = ShowCamelotInNameCheckBox.IsChecked == true;
            Settings.ShowLengthInName = ShowLengthInNameCheckBox.IsChecked == true;
            Settings.ShowEnergyInName = ShowEnergyInNameCheckBox.IsChecked == true;

            // Unticking turns the AI score off at once (files and cache are kept); ticking only asks,
            // since turning it on needs a download that can't run inside this dialog.
            bool aiWanted = AiScoreCheckBox.IsChecked == true, aiOn = Settings.AiScoreEnabled;
            AiScoreOptInRequested = aiWanted && !aiOn;
            AiScoreChanged = aiWanted != aiOn;
            if (!aiWanted && aiOn) Settings.AiScoreEnabled = false;

            // Written only on a real change. With nothing stored, Settings.UpdateChannel derives
            // the channel from the running build, and that derived state is worth preserving: a
            // tester who opens Settings for some unrelated reason and clicks OK would otherwise be
            // pinned to "testing" forever, instead of rejoining main releases on their own when the
            // matching stable version ships.
            string? newChannel = SelectedUpdateChannel;
            if (newChannel != null
                && !string.Equals(newChannel, Settings.UpdateChannel, StringComparison.OrdinalIgnoreCase))
            {
                Settings.UpdateChannel = newChannel;
                UpdateChannelChanged = true;
                Utils.Logger.LogInfo("Settings: update channel set to '{Channel}'.", Settings.UpdateChannel);
            }

            string newLanguage = SelectedLanguageTag;
            bool languageChanged = !string.Equals(newLanguage, Settings.Language ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            Settings.Language = newLanguage;
            if (languageChanged)
            {
                try
                {
                    Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = newLanguage;
                }
                catch { }
                PromptRestartForLanguage();
            }
        }

        private void PromptRestartForLanguage()
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
            int result = MessageBox(hwnd,
                AppStrings.Dlg_RestartRequired_Content,
                AppStrings.Dlg_RestartRequired_Title,
                0x00000004 | 0x00000040); // MB_YESNO | MB_ICONINFORMATION
            if (result != 6) // not IDYES
                return;

            App.MainWindow.PrepareForExit(); // this exit skips AppWindow.Closing
            try
            {
                Microsoft.Windows.AppLifecycle.AppInstance.Restart(string.Empty);
                App.MainWindow.ResumeAfterAbortedExit(); // Restart returned: still running
            }
            catch
            {
                // Fall back to a manual relaunch if the lifecycle restart is unavailable.
                try
                {
                    string exe = Environment.ProcessPath;
                    if (!string.IsNullOrEmpty(exe))
                        System.Diagnostics.Process.Start(exe);
                }
                catch { }
                Microsoft.UI.Xaml.Application.Current.Exit();
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int MessageBox(IntPtr hWnd, string text, string caption, uint type);

        private void RepairLibraryButton_Click(object sender, RoutedEventArgs e)
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
            int result = MessageBox(hwnd,
                AppStrings.Dlg_RepairLibrary_Content,
                AppStrings.Dlg_RepairLibrary_Title,
                0x00000001 | 0x00000030); // MB_OKCANCEL | MB_ICONWARNING
            if (result != 1) // IDOK
                return;

            Library.Repair();
        }

        private void ConvertToStereoButton_Click(object sender, RoutedEventArgs e)
        {
            // Set before Hide(), so the closing DJ setup check can't apply a fix under the rewrite.
            App.MainWindow.StereoConversionRunning = true;
            SteppedAside = true;
            this.Hide();
            bool queued = App.MainWindow.DispatcherQueue.TryEnqueue(async () =>
            {
                List<string> errors = null;
                try
                {
                    App.MainWindow.SetProgressBarText(AppStrings.Prog_ConvertingToStereo);
                    await Task.Run(() => { errors = Library.ConvertToStereo(App.MainWindow.SetProgressBarPercent); });
                    App.MainWindow.ClearProgressDisplay();
                }
                finally
                {
                    App.MainWindow.StereoConversionRunning = false;
                }

                if (errors != null && errors.Count > 0)
                {
                    var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
                    string msg = $"{errors.Count} file(s) could not be updated:\n\n" + string.Join("\n", errors.Take(10));
                    if (errors.Count > 10) msg += $"\n...and {errors.Count - 10} more.";
                    MessageBox(hwnd, msg, "Reapply Preferences — Errors", 0x00000030); // MB_ICONWARNING
                }
            });
            if (!queued) App.MainWindow.StereoConversionRunning = false;
        }

        // ---- backups ---------------------------------------------------------------------------

        // Parallel to the dropdown's items by index. The ComboBox holds display strings rather than
        // the entries themselves so that the "loading" and "none" placeholders can occupy it without
        // being selectable as backups — the index is then only a real backup when it lands in here.
        private List<Utils.BackupCatalog.BackupEntry> _backups = new();

        private async Task RefreshBackupsAsync()
        {
            _backups = new List<Utils.BackupCatalog.BackupEntry>();
            BackupComboBox.ItemsSource = new List<string> { AppStrings.Backup_Loading };
            BackupComboBox.SelectedIndex = 0;
            BackupComboBox.IsEnabled = false;
            LoadBackupButton.IsEnabled = false;

            List<Utils.BackupCatalog.BackupEntry> found;
            try
            {
                found = await Task.Run(() => Utils.BackupCatalog.List());
            }
            catch (Exception ex)
            {
                // A dropdown that cannot be filled is not worth taking the Settings dialog down over,
                // and BackupCatalog already guards each source individually — reaching here means
                // something broader, which the log is the right place for.
                Utils.Logger.LogWarn("Could not list backups: {Error}", ex.Message);
                found = new List<Utils.BackupCatalog.BackupEntry>();
            }

            _backups = found;
            BackupComboBox.ItemsSource = found.Count > 0
                ? found.Select(DescribeBackup).ToList()
                : new List<string> { AppStrings.Backup_None };
            BackupComboBox.SelectedIndex = 0;
            BackupComboBox.IsEnabled = found.Count > 0;
        }

        /// <summary>
        /// One dropdown line. The two counts are the entire point: they are what someone whose
        /// library was replaced compares against the "Loaded N playlist(s), M song(s)" line in the log
        /// to find the copy from before the loss. A list of bare timestamps would not be choosable.
        /// </summary>
        private static string DescribeBackup(Utils.BackupCatalog.BackupEntry entry)
        {
            string text = AppStrings.BackupEntry(
                entry.TakenAt.ToString("g", System.Globalization.CultureInfo.CurrentCulture),
                entry.PlaylistCount,
                entry.SongCount);

            if (entry.Source == Utils.BackupCatalog.BackupSource.Version
                && !string.IsNullOrWhiteSpace(entry.VersionLabel))
                text += AppStrings.BackupVersionSuffix(entry.VersionLabel);

            if (!entry.Compatible)
                text += AppStrings.Backup_IncompatibleSuffix;

            return text;
        }

        private void BackupComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            int index = BackupComboBox.SelectedIndex;
            LoadBackupButton.IsEnabled = index >= 0 && index < _backups.Count;
        }

        private async void LoadBackupButton_Click(object sender, RoutedEventArgs e)
        {
            int index = BackupComboBox.SelectedIndex;
            if (index < 0 || index >= _backups.Count)
                return;   // a placeholder is selected, not a backup

            var entry = _backups[index];
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);

            if (entry.UnrestorableReason != null)
            {
                // The catalog's own words, not one fixed sentence: "wrong layout" and "this folder
                // cannot be read well enough to tell" are different problems with different ways out,
                // and the second one needs to point at the manual route. Resolved when the list was
                // built, so this costs no disk access on the UI thread.
                MessageBox(hwnd,
                    entry.UnrestorableReason,
                    AppStrings.Dlg_LoadBackup_Title,
                    0x00000030); // MB_ICONWARNING
                return;
            }

            int result = MessageBox(hwnd,
                AppStrings.LoadBackupConfirm(DescribeBackup(entry), Settings.ModName ?? string.Empty),
                AppStrings.Dlg_LoadBackup_Title,
                0x00000001 | 0x00000030); // MB_OKCANCEL | MB_ICONWARNING
            if (result != 1) // IDOK
                return;

            // Locked down for the duration. The confirmation above is modal, but it returns before
            // the restore begins and the await below hands the UI thread back — so without this, a
            // second click (or an impatient double-click) starts a second restore whose "undo"
            // snapshot is a capture of the first one part-way through. RefreshBackupsAsync at the end
            // restores both control states on every path.
            LoadBackupButton.IsEnabled = false;
            BackupComboBox.IsEnabled = false;

            try
            {
                List<string>? log = null;
                try
                {
                    await Task.Run(() => { log = Utils.BackupCatalog.Restore(entry); });
                }
                finally
                {
                    // The tree is showing the library that was just replaced — and on a failure
                    // part-way through it is showing one that no longer matches disk at all, which is
                    // precisely when a stale tree misleads: the user would see their old playlists
                    // listed and believe nothing had happened.
                    App.MainWindow.LoadPlaylists();
                }

                MessageBox(hwnd,
                    string.Join("\n", log ?? new List<string>()),
                    AppStrings.Dlg_LoadBackup_DoneTitle,
                    0x00000040); // MB_ICONINFORMATION
            }
            catch (Exception ex)
            {
                Utils.Logger.LogError("Loading backup '{Path}' failed: {Error}", entry.Path, ex);
                MessageBox(hwnd,
                    AppStrings.LoadBackupFailed(ex.Message),
                    AppStrings.Dlg_Error,
                    0x00000010); // MB_ICONERROR
            }

            // Whether it worked or not, the list has moved: a successful restore snapshots the folder
            // it replaced, so the undo is now the newest entry and the user must be able to reach it
            // without reopening Settings.
            await RefreshBackupsAsync();
        }

        // Anything the dropdown above cannot do is a manual copy, so the folder has to be reachable —
        // it lives under %LOCALAPPDATA% where nobody would find it unaided.
        //
        // Opens the backup root, not VersionBackup.VersionsRoot. That subfolder holds one copy per app
        // version and is refreshed on every boot, so it is the LEAST likely of the three to still have
        // a pre-incident copy; opening it alone hid the per-write snapshots — the ones that actually
        // survive a mod folder being replaced — from someone digging by hand.
        private void OpenBackupsButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string path = Playlist.BackupDir;
                Directory.CreateDirectory(path);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path)
                {
                    UseShellExecute = true,
                });
            }
            catch (Exception ex)
            {
                Utils.Logger.LogWarn("Could not open the backups folder: {Error}", ex.Message);
            }
        }

        private void OrganizeLibraryButton_Click(object sender, RoutedEventArgs e)
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
            int result = MessageBox(hwnd,
                AppStrings.Dlg_OrganizeLibrary_Content,
                AppStrings.Dlg_OrganizeLibrary_Title,
                0x00000001 | 0x00000030); // MB_OKCANCEL | MB_ICONWARNING
            if (result != 1) // IDOK
                return;

            Library.Cleanup();
        }
    }
}
