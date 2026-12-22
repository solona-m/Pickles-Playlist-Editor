using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Pickles_Playlist_Editor.Utils;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Pickles_Playlist_Editor
{
    internal enum DjSetupTrigger { Startup, Settings, SoundPath }

    public sealed partial class MainWindow
    {
        private readonly DjSetupRuns _djRuns = new();

        /// <summary>Set around Reapply Preferences, which rewrites every song; no DJ setup fix runs meanwhile.</summary>
        internal bool StereoConversionRunning { get; set; }

        private bool CanPromptDjSetup() => IsQuietForApply();

        private bool CanApplyDjSetupFix() => IsQuietForApply() && !_backfillRunning && !_artistLookupRunning
            && !_tagRenameRunning && !_sortAnalysisRunning && !_blendSaving && !_queueSaving && !StereoConversionRunning;

        /// <summary>Startup: the AI intro first, then the DJ setup check in the background.</summary>
        private async Task StartupIntroThenDjSetupAsync()
        {
            try
            {
                await MaybeShowAiScoreIntroAsync();
                await CheckDjSetupAsync(DjSetupTrigger.Startup);
            }
            catch (Exception ex)
            {
                Logger.LogWarn("Startup DJ setup check failed: {Error}", ex.Message);
            }
        }

        /// <summary>
        /// Looks for DJ setup mistakes and offers fixes. Returns after the quick checks (wrong mod, wrong path);
        /// the effects scan runs on afterwards for Startup and Settings. A newer user-triggered check cancels this one.
        /// </summary>
        internal async Task<DjSetupOutcome> CheckDjSetupAsync(DjSetupTrigger trigger,
            IReadOnlyCollection<string>? renamedFrom = null, DjSetupDialogScan? finished = null)
        {
            var (seq, ct) = _djRuns.Start(trigger != DjSetupTrigger.Startup, _closingCts.Token);
            bool deepStarted = false;
            try
            {
                var input = SnapshotDjInput(renamedFrom ?? Array.Empty<string>());
                if (input == null) return DjSetupOutcome.None;
                if (trigger == DjSetupTrigger.SoundPath && (!CanPromptDjSetup() || !CanApplyDjSetupFix()))
                    return DjSetupOutcome.None; // Settings reopens now; its tail check covers it

                var host = new DjSetupHost(this, trigger);
                IReadOnlyList<DjSetupIssue> quick;
                if (trigger == DjSetupTrigger.SoundPath) SetProgressBarText(AppStrings.DjSetup_Checking);
                try { quick = await Task.Run(() => DjSetupCheck.Evaluate(input, host.ReadDismissed(), DjSetupScope.Quick, null, ct).Issues, ct); }
                finally { if (trigger == DjSetupTrigger.SoundPath) ClearProgressDisplay(); }

                var outcome = await DjSetupFlow.RunAsync(input, quick, host, ct);
                var renamed = new HashSet<string>(outcome.RenamedFrom, StringComparer.OrdinalIgnoreCase);
                bool changed = outcome.Changed;

                if (trigger == DjSetupTrigger.SoundPath)
                {
                    var now = SnapshotDjInput(input.ExtraOldPaths.Concat(renamed).ToList());
                    if (finished != null && now != null && !ct.IsCancellationRequested)
                    {
                        var effects = DjSetupCheck.EffectsFromDialogScan(now, finished, host.ReadDismissed());
                        var more = await DjSetupFlow.RunAsync(now, effects, host, ct);
                        renamed.UnionWith(more.RenamedFrom);
                        changed |= more.Changed;
                    }
                }
                else if (!ct.IsCancellationRequested && SnapshotDjInput(input.ExtraOldPaths.Concat(renamed).ToList()) is { } deepInput)
                {
                    deepStarted = true;
                    _ = RunDjDeepPhaseAsync(deepInput, host, seq, ct); // unawaited: never holds up Settings or the AI intro
                }
                return new DjSetupOutcome(changed, renamed.ToList());
            }
            catch (OperationCanceledException)
            {
                return DjSetupOutcome.None;
            }
            catch (Exception ex)
            {
                Logger.LogWarn("DJ setup check failed: {Error}", ex.Message);
                return DjSetupOutcome.None;
            }
            finally
            {
                if (!deepStarted) _djRuns.End(seq);
            }
        }

        private async Task RunDjDeepPhaseAsync(DjSetupInput input, DjSetupHost host, int seq, CancellationToken ct)
        {
            try
            {
                var found = await Task.Run(() => DjSetupCheck.Evaluate(input, host.ReadDismissed(), DjSetupScope.Deep, DjSetupScanCache.Default, ct), ct);
                await DjSetupFlow.RunAsync(input, found.Issues, host, ct);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Logger.LogWarn("DJ setup effects check failed: {Error}", ex.Message);
            }
            finally
            {
                _djRuns.End(seq);
            }
        }

        private static DjSetupInput? SnapshotDjInput(IReadOnlyCollection<string> extraOldPaths)
        {
            try
            {
                string root = Settings.PenumbraLocation ?? string.Empty, mod = Settings.ModName ?? string.Empty;
                if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(mod)) return null;
                return new DjSetupInput(root, mod, PenumbraMeta.NormalizeScdKey(Settings.BaselineScdKey),
                    Settings.StockBaselineScdKeys, extraOldPaths.ToList(), Settings.DanceModName ?? string.Empty);
            }
            catch (Exception ex)
            {
                Logger.LogWarn("DJ setup check: could not read the settings: {Error}", ex.Message);
                return null;
            }
        }

        // ---- the host: prompts, gates and the only place a fix writes anything ----------------------

        private sealed class DjSetupHost(MainWindow w, DjSetupTrigger trigger) : IDjSetupHost
        {
            public IReadOnlySet<string> ReadDismissed() =>
                Settings.DjSetupDismissed.ToHashSet(StringComparer.OrdinalIgnoreCase);

            public void RecordDismissed(IEnumerable<string> keys) =>
                Settings.DjSetupDismissed = DjSetupCheck.AddDismissed(Settings.DjSetupDismissed, keys);

            public DjSetupInput Snapshot(IReadOnlyCollection<string> extraOldPaths) =>
                SnapshotDjInput(extraOldPaths) ?? new DjSetupInput("", "", "", Settings.StockBaselineScdKeys, extraOldPaths, "");

            public bool StillCurrent(DjSetupInput input)
            {
                try { return DjSetupCheck.StillCurrent(input, Settings.PenumbraLocation, Settings.ModName, Settings.BaselineScdKey); }
                catch { return false; }
            }

            public bool Recheck(DjSetupIssue issue, DjSetupInput input) => DjSetupCheck.Recheck(issue, input);

            public Task WaitPromptGateAsync(CancellationToken ct) =>
                trigger == DjSetupTrigger.SoundPath || w.CanPromptDjSetup() ? Task.CompletedTask : PollAsync(() => !w.CanPromptDjSetup(), ct);

            public async Task WaitApplyGateAsync(CancellationToken ct)
            {
                if (trigger == DjSetupTrigger.SoundPath || w.CanApplyDjSetupFix()) return;
                w.ShowStatusNotice(AppStrings.DjSetup_WaitingToApply);
                await PollAsync(() => !w.CanApplyDjSetupFix(), ct);
            }

            public Task<IReadOnlyList<DjSetupIssue>> ReevaluateAsync(DjSetupInput input, CancellationToken ct) =>
                Task.Run(() => DjSetupCheck.Evaluate(input, ReadDismissed(), DjSetupScope.Quick, null, ct).Issues, ct);

            public async Task<DjSetupAnswer> ShowAsync(DjSetupIssue issue, CancellationToken ct)
            {
                bool choose = false;
                var dialog = w.BuildDjSetupDialog(DjSetupText(issue), issue.HasFix,
                    issue.Kind == DjSetupIssueKind.EffectsAskForOtherPath ? () => choose = true : null, ct);
                using var reg = ct.Register(() => w.DispatcherQueue.TryEnqueue(() => dialog.Hide()));
                var result = await w.ShowGatedAsync(dialog);
                if (ct.IsCancellationRequested) return DjSetupAnswer.Unanswered;
                return result switch
                {
                    ContentDialogResult.Primary => issue.HasFix ? DjSetupAnswer.Yes : DjSetupAnswer.Acknowledged,
                    ContentDialogResult.Secondary => DjSetupAnswer.No,
                    _ => choose ? DjSetupAnswer.Choose : DjSetupAnswer.Unanswered,
                };
            }

            public Task<bool> ApplyAsync(DjSetupIssue issue, CancellationToken ct) => w.ApplyDjSetupFixAsync(issue);

            public async Task<DjChooseResult> ChooseAsync(DjSetupIssue issue, CancellationToken ct)
            {
                var dialog = new SoundPathDialog(PenumbraMeta.ModRoot, issue.Mods.Select(m => m.Folder).ToList(), issue.CandidatePaths)
                {
                    XamlRoot = w.Content.XamlRoot,
                };
                await w.ShowGatedAsync(dialog);
                if (dialog.RenamedFrom.Count > 0) w.LoadPlaylists(); // the rename re-keyed every song
                return new DjChooseResult(dialog.AppliedChange, dialog.RepointedMods, dialog.RenamedFrom);
            }
        }

        private static string DjSetupText(DjSetupIssue issue)
        {
            string modName = Path.GetFileName(issue.ModFolder.TrimEnd('\\', '/'));
            switch (issue.Kind)
            {
                case DjSetupIssueKind.ModHasNoSongs:
                    if (issue.SuggestedMod is not { } s) return AppStrings.DjSetupNoSongsNone(modName);
                    string text = AppStrings.DjSetupNoSongs(issue.LooksLikeVfx, modName, s.Name, s.SongCount);
                    if (!string.Equals(issue.KeyToSave, issue.SavedKey, StringComparison.OrdinalIgnoreCase))
                        text += "\n\n" + AppStrings.DjSetupPathChange(issue.SavedKey, issue.KeyToSave);
                    if (issue.OtherCandidates > 0) text += "\n\n" + AppStrings.DjSetup_MoreInSettings;
                    return text;
                case DjSetupIssueKind.KeyNotUsedBySongs:
                    return AppStrings.DjSetupKeyNotUsed(issue.SavedKey, modName, issue.SuggestedKey);
                case DjSetupIssueKind.EffectsAskForOtherPath:
                    string list = string.Join("\n", issue.Mods.Select(m =>
                        AppStrings.DjSetupRepointLine(m.DisplayName, m.Version, string.Join(", ", m.RequestedPaths))));
                    return AppStrings.DjSetupRepoint(issue.Target, list);
                default:
                    return AppStrings.DjSetupNothingFound(issue.SavedKey);
            }
        }

        /// <summary>
        /// A prompt with no default button and focus on No, so an Enter or Space meant for something else
        /// can't confirm it. <paramref name="onChoose"/> adds the "Choose…" link, which closes the prompt.
        /// </summary>
        private ContentDialog BuildDjSetupDialog(string text, bool yesNo, Action? onChoose, CancellationToken ct)
        {
            var panel = new StackPanel { Spacing = 8 };
            panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
            var content = new ScrollViewer { Content = panel, IsTabStop = true, MaxHeight = 420 };
            var dialog = new ContentDialog
            {
                Title = AppStrings.DjSetup_Title,
                Content = content,
                PrimaryButtonText = yesNo ? AppStrings.Btn_Yes : AppStrings.Btn_OK,
                SecondaryButtonText = yesNo ? AppStrings.Btn_No : string.Empty,
                DefaultButton = ContentDialogButton.None,
                XamlRoot = this.Content.XamlRoot,
            };
            if (onChoose != null)
            {
                var link = new HyperlinkButton { Content = AppStrings.DjSetup_Choose, Padding = new Thickness(0) };
                link.Click += (_, _) => { onChoose(); dialog.Hide(); };
                panel.Children.Add(link);
            }
            dialog.Opened += (_, _) =>
            {
                if (ct.IsCancellationRequested) { dialog.Hide(); return; }
                Control target = (yesNo ? FindNamed<Button>(dialog, "SecondaryButton") : null) ?? (Control)content;
                target.Focus(FocusState.Programmatic);
            };
            return dialog;
        }

        private static T? FindNamed<T>(DependencyObject parent, string name) where T : FrameworkElement
        {
            int n = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < n; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T t && t.Name == name) return t;
                if (FindNamed<T>(child, name) is { } found) return found;
            }
            return null;
        }

        private async Task ShowDjSetupMessageAsync(string text)
        {
            await ShowGatedAsync(BuildDjSetupDialog(text, yesNo: false, onChoose: null, CancellationToken.None));
        }

        /// <summary>Applies a fix the user said Yes to. The only DJ setup code that writes settings or files.</summary>
        private async Task<bool> ApplyDjSetupFixAsync(DjSetupIssue issue)
        {
            switch (issue.Kind)
            {
                case DjSetupIssueKind.ModHasNoSongs when issue.SuggestedMod is { } mod:
                    Logger.LogInfo("DJ setup: switching the mod from '{Old}' to '{New}', sound path '{Key}'.",
                        issue.ModFolder, mod.FullPath, issue.KeyToSave);
                    SettingsDialog.CommitModFolder(mod.FullPath);
                    if (issue.KeyToSave.Length > 0) Settings.BaselineScdKey = issue.KeyToSave;
                    LoadPlaylists();
                    ContinueAiScoreAfterSettings(libraryFresh: true);
                    VersionBackup.TryCaptureOnBoot();
                    return true;

                case DjSetupIssueKind.KeyNotUsedBySongs when issue.SuggestedKey.Length > 0:
                    Logger.LogInfo("DJ setup: sound path set to '{Key}' (was '{Old}').", issue.SuggestedKey, issue.SavedKey);
                    Settings.BaselineScdKey = issue.SuggestedKey;
                    LoadPlaylists();
                    return true;

                case DjSetupIssueKind.EffectsAskForOtherPath:
                    return await ApplyDjRepointAsync(issue);

                default:
                    return false;
            }
        }

        private async Task<bool> ApplyDjRepointAsync(DjSetupIssue issue)
        {
            string root = Settings.PenumbraLocation ?? string.Empty, modName = Settings.ModName ?? string.Empty;
            var folders = issue.Mods.Select(m => m.Folder).ToList();
            void ForgetAll() { foreach (string f in folders) DjSetupScanCache.Default.Forget(Path.Combine(root, f)); }

            RepointPlan plan;
            try { plan = await Task.Run(() => SoundPathRepoint.BuildRepointPlan(root, modName, issue.Target, issue.CandidatePaths, folders)); }
            catch (Exception ex)
            {
                Logger.LogError("DJ setup repoint: planning failed: {Error}", ex);
                await ShowDjSetupMessageAsync(ex.Message);
                return false;
            }
            if (!plan.CanApply)
            {
                ForgetAll(); // the scan was out of date
                await ShowDjSetupMessageAsync(string.Join("\n\n", plan.Errors));
                return false;
            }
            if (plan.SuspectFiles.Count > 0)
            {
                var confirm = BuildDjSetupDialog(SoundPathDialog.BuildRepointConfirmText(plan), yesNo: true, onChoose: null, CancellationToken.None);
                if (await ShowGatedAsync(confirm) != ContentDialogResult.Primary) return false;
            }

            SoundPathRenameResult result;
            SetProgressBarText(AppStrings.Prog_RepointingSoundPath);
            try { result = await Task.Run(() => SoundPathRepoint.ApplyRepoint(plan)); }
            catch (Exception ex)
            {
                Logger.LogError("DJ setup repoint failed: {Error}", ex);
                result = new SoundPathRenameResult { Error = ex.Message };
            }
            finally
            {
                ClearProgressDisplay();
                ForgetAll();
            }
            await ShowDjSetupMessageAsync(result.Succeeded
                ? SoundPathDialog.BuildRepointResultText(plan, result)
                : SoundPathDialog.BuildFailureText(result));
            return result.Succeeded;
        }
    }
}
