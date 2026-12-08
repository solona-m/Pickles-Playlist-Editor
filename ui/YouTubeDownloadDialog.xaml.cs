using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Pickles_Playlist_Editor.Tools;
using Pickles_Playlist_Editor.Utils;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Pickles_Playlist_Editor
{
    public sealed class YouTubeDownloadResult
    {
        public List<string> DownloadedFiles { get; set; } = new();
        public bool IsPlaylist { get; init; }
        public string Title { get; init; } = string.Empty;
        public string? TargetPlaylistName { get; init; }
        /// <summary>Which site the links came from, used to name an auto-created playlist.</summary>
        public MediaService Service { get; init; }
        /// <summary>SoundCloud tracks that weren't downloadable there, and what the YouTube match did for each.</summary>
        public List<FallbackTrackResult> Fallbacks { get; init; } = new();
        /// <summary>A Spotify page or CSV: every track was looked up on YouTube.</summary>
        public bool IsTrackList { get; init; }
        public bool IsList { get; init; }
        public int? TruncatedAt { get; init; }
        /// <summary>Tracks of a link set that stopped responding and were skipped.</summary>
        public List<TimedOutTrack> TimedOut { get; init; } = new();
        public bool StoppedEarly { get; init; }
    }

    public sealed partial class YouTubeDownloadDialog : ContentDialog
    {
        internal const string ExportifyUrl = "https://exportify.net";

        public YouTubeDownloadResult? DownloadResult { get; private set; }

        private ImportTrackList? _csvList;
        private CsvImportError? _csvError;
        private string? _autoModeKey;
        private bool _running;
        private bool _trackListRun;
        private bool _urlRun;
        private volatile bool _stopRequested;
        private CancellationTokenSource? _stopCts;

        public YouTubeDownloadDialog() : this(null)
        {
        }

        public YouTubeDownloadDialog(string? preferredPlaylistName)
        {
            this.InitializeComponent();
            LoadTargetPlaylists(preferredPlaylistName);
            UpdateTargetPlaylistState();
        }

        private void LoadTargetPlaylists(string? preferredPlaylistName)
        {
            var playlistNames = Playlist.GetAll().Keys.OrderBy(x => x).ToList();
            TargetPlaylistComboBox.ItemsSource = playlistNames;

            if (!string.IsNullOrWhiteSpace(preferredPlaylistName) && playlistNames.Contains(preferredPlaylistName))
                TargetPlaylistComboBox.SelectedItem = preferredPlaylistName;
            else if (playlistNames.Count > 0)
                TargetPlaylistComboBox.SelectedIndex = 0;
        }

        private void ModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateTargetPlaylistState();
        }

        private void UpdateTargetPlaylistState()
        {
            if (TargetPlaylistComboBox == null || ModeComboBox == null)
                return;

            // Playlist mode always creates a brand-new playlist, so selecting a target is disabled.
            TargetPlaylistComboBox.IsEnabled = ModeComboBox.SelectedIndex != 1;
        }

        // A list usually belongs in its own playlist; switch once per list so the user can switch back.
        private void SwitchToPlaylistOnce(string key)
        {
            if (_autoModeKey == key) return;
            _autoModeKey = key;
            ModeComboBox.SelectedIndex = 1;
        }

        private void UrlTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            // Picking a CSV clears this box itself, which must not drop the CSV it just picked.
            if (string.IsNullOrWhiteSpace(UrlTextBox.Text)) return;
            _csvList = null;
            _csvError = null;
            CsvFileLabel.Visibility = Visibility.Collapsed;
            if (SpotifyLinkParser.TryParse(UrlTextBox.Text, out var link) && link!.Kind != SpotifyLinkKind.Track)
                SwitchToPlaylistOnce($"{link.Kind}:{link.Id}");
        }

        private async void ImportCsvButton_Click(object sender, RoutedEventArgs e)
        {
            var path = await App.MainWindow.PickSingleFileFromAsync(DownloadsFolder.Resolve(), ".csv");
            if (path == null) return;

            var parsed = await Task.Run(() => PlaylistCsvParser.ParseFile(path));
            if (_running) return;
            _csvList = parsed.List;
            _csvError = parsed.Error == CsvImportError.None ? null : parsed.Error;
            UrlTextBox.Text = "";
            StatusLabel.Text = string.Empty;
            CsvFileLabel.Text = _csvList != null
                ? AppStrings.CsvSelected(Path.GetFileName(path), _csvList.Tracks.Count)
                : AppStrings.Get(PlaylistCsvParser.MessageKey(parsed.Error));
            CsvFileLabel.Visibility = Visibility.Visible;
            if (_csvList != null) SwitchToPlaylistOnce("csv:" + path);
        }

        private void OpenExportifyLink_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo(ExportifyUrl) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Logger.LogWarn("Could not open Exportify: {Error}", ex.Message);
            }
        }

        private void TrackListStopButton_Click(object sender, RoutedEventArgs e)
        {
            RequestStop();
        }

        private void RequestStop()
        {
            if (_stopRequested) return;
            _stopRequested = true;
            TrackListStopButton.IsEnabled = false;
            StatusLabel.Text = AppStrings.Prog_Stopping;
            // Cancel runs the process kills synchronously; keep them off the UI thread.
            var cts = _stopCts;
            if (cts != null) _ = Task.Run(() => { try { cts.Cancel(); } catch (Exception) { } });
        }

        private void Dialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args)
        {
            // Closing mid-run would orphan the download; it stops at once instead.
            if (!_running) return;
            args.Cancel = true;
            if (_trackListRun || _urlRun) RequestStop();
        }

        private void SetInputsLocked(bool locked)
        {
            UrlTextBox.IsEnabled = !locked;
            ImportCsvButton.IsEnabled = !locked;
            ModeComboBox.IsEnabled = !locked;
            if (locked) TargetPlaylistComboBox.IsEnabled = false;
            else UpdateTargetPlaylistState();
        }

        private async void DownloadButton_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            if (_csvError is { } csvError)
            {
                args.Cancel = true;
                StatusLabel.Text = AppStrings.Get(PlaylistCsvParser.MessageKey(csvError));
                return;
            }

            bool csv = _csvList != null;
            string url = string.Empty;
            var service = MediaService.Unknown;
            SpotifyLink? spotify = null;
            if (!csv)
            {
                if (SpotifyLinkParser.IsSpotifyUri(UrlTextBox.Text))
                {
                    args.Cancel = true;
                    StatusLabel.Text = AppStrings.Dlg_SpotifyUnsupportedLink;
                    return;
                }
                if (!MediaUrlInfo.TryValidate(UrlTextBox.Text, out url))
                {
                    args.Cancel = true;
                    StatusLabel.Text = string.IsNullOrWhiteSpace(UrlTextBox.Text)
                        ? AppStrings.Dlg_EnterYouTubeUrl
                        : AppStrings.Dlg_UnsupportedUrl;
                    return;
                }
                service = MediaUrlInfo.Classify(url);
                if (service == MediaService.Spotify && !SpotifyLinkParser.TryParse(url, out spotify))
                {
                    args.Cancel = true;
                    StatusLabel.Text = AppStrings.Dlg_SpotifyUnsupportedLink;
                    return;
                }
            }

            // Read once, before anything awaits: the boxes are locked from here on.
            var mode = ModeComboBox.SelectedIndex == 1 ? YtDownloadMode.Playlist : YtDownloadMode.Single;
            var target = TargetPlaylistComboBox.SelectedItem as string;

            var deferral = args.GetDeferral();
            DownloadResult = null;
            _running = true;
            _stopRequested = false;
            var ct = (_stopCts = new CancellationTokenSource()).Token;
            SetInputsLocked(true);
            IsPrimaryButtonEnabled = false;
            StatusLabel.Text = AppStrings.Prog_PreparingDownload;
            ProgressBar1.Value = 5;

            try
            {
                if (csv)
                {
                    if (await RunTrackListAsync(() => Task.FromResult<ImportTrackList?>(_csvList), mode, target, MediaService.Unknown, ct))
                    { args.Cancel = true; IsPrimaryButtonEnabled = true; SetInputsLocked(false); }
                }
                else if (spotify != null)
                {
                    var link = spotify;
                    if (await RunTrackListAsync(() => FetchSpotifyAsync(link, ct), mode, target, MediaService.Spotify, ct))
                    { args.Cancel = true; IsPrimaryButtonEnabled = true; SetInputsLocked(false); }
                }
                else
                {
                    var tempDir = NewTempDir();
                    _urlRun = true;
                    TrackListStopButton.Visibility = Visibility.Visible;
                    TrackListStopButton.IsEnabled = true;
                    try
                    {
                        // The update itself is never cancelled; a stop only stops waiting for it.
                        await YtDlpService.EnsureUpToDateAsync().WaitAsync(ct);
                        var progress = CreateProgress(trackList: false);
                        var dlResult = await YtDlpService.DownloadAudioAsync(url, tempDir, mode,
                            p => ((IProgress<YtDlpProgressInfo>)progress).Report(p), ct);
                        if (_stopRequested) throw new OperationCanceledException();

                        DownloadResult = new YouTubeDownloadResult
                        {
                            DownloadedFiles = dlResult.DownloadedFiles,
                            IsPlaylist = dlResult.IsPlaylist,
                            Title = dlResult.Title ?? string.Empty,
                            TargetPlaylistName = mode == YtDownloadMode.Single ? target : null,
                            Service = service,
                            Fallbacks = dlResult.Fallbacks,
                            TimedOut = dlResult.TimedOut,
                            StoppedEarly = dlResult.StoppedEarly,
                        };
                        // Post-processing can't be stopped; Close waits for it.
                        _urlRun = false;
                        TrackListStopButton.Visibility = Visibility.Collapsed;
                        await PostProcessAsync();
                    }
                    catch (Exception stopped) when (_stopRequested && _urlRun)
                    {
                        // Stopped: nothing is imported and the dialog closes.
                        DownloadResult = null;
                        Logger.LogInfo("Link import stopped ({Type})", stopped.GetType().Name);
                    }
                    catch (Exception ex)
                    {
                        DownloadResult = null;
                        StatusLabel.Text = ex is TimeoutException or OperationCanceledException ? AppStrings.Dlg_YTTimedOut : YtDlpService.ClassifyFailure(ex.Message, service) switch
                        {
                            DownloadFailureKind.YouTubeCookiesExpired =>
                                "This video requires YouTube sign-in, but the saved cookies have expired. Re-export cookies using the VRCVideoCacher browser extension.",
                            DownloadFailureKind.YouTubeNeedsCookies => AppStrings.Dlg_YTNoCookies,
                            DownloadFailureKind.SoundCloudGeoBlocked => AppStrings.Dlg_SCGeoBlocked,
                            DownloadFailureKind.SoundCloudPaidOrProtected => AppStrings.Dlg_SCPaidTrack,
                            DownloadFailureKind.SoundCloudNotFound => AppStrings.Dlg_SCNotFound,
                            DownloadFailureKind.SoundCloudRateLimited => AppStrings.Dlg_SCRateLimited,
                            _ => AppStrings.YTDownloadFailed(ex.Message),
                        };
                        if (ex is YtDlpDownloadException { Fallbacks.Count: > 0 })
                            StatusLabel.Text += " " + AppStrings.YTFallback_NoneFound;
                        IsPrimaryButtonEnabled = true;
                        SetInputsLocked(false);
                        args.Cancel = true;
                    }
                    finally
                    {
                        _urlRun = false;
                        TrackListStopButton.Visibility = Visibility.Collapsed;
                        if (DownloadResult == null)
                            await YtDlpService.DeleteDirectoryAsync(tempDir);
                    }
                }
            }
            finally
            {
                _running = false;
                _stopCts = null; // not disposed: no timer or handle, and a pooled Cancel may still be running
                deferral.Complete();
            }
        }

        private async Task<ImportTrackList?> FetchSpotifyAsync(SpotifyLink link, CancellationToken ct)
        {
            StatusLabel.Text = AppStrings.Prog_ReadingSpotify;
            using var client = new SpotifyEmbedClient();
            var result = await client.FetchAsync(link, ct);
            if (result.Status == SpotifyFetchStatus.Ok) return result.List;
            if (_stopRequested) return null;
            StatusLabel.Text = AppStrings.Get(SpotifyEmbedClient.MessageKey(result.Status));
            return null;
        }

        /// <summary>Runs a Spotify or CSV import. True keeps the dialog open (nothing to import, error shown).</summary>
        private async Task<bool> RunTrackListAsync(Func<Task<ImportTrackList?>> loadList, YtDownloadMode mode, string? target, MediaService service,
            CancellationToken ct)
        {
            _trackListRun = true;
            TrackListStopButton.Visibility = Visibility.Visible;
            TrackListStopButton.IsEnabled = true;
            string? tempDir = null;
            try
            {
                var list = await loadList();
                if (_stopRequested) return false;
                if (list == null) return true;

                // The update itself is never cancelled; a stop only stops waiting for it.
                await YtDlpService.EnsureUpToDateAsync().WaitAsync(ct);
                if (_stopRequested) return false;

                tempDir = NewTempDir();
                var progress = CreateProgress(trackList: true);
                var dlResult = await YtDlpService.DownloadTrackListAsync(list, tempDir,
                    p => ((IProgress<YtDlpProgressInfo>)progress).Report(p), ct);

                DownloadResult = new YouTubeDownloadResult
                {
                    DownloadedFiles = dlResult.DownloadedFiles,
                    IsPlaylist = list.IsList && mode == YtDownloadMode.Playlist,
                    Title = list.Title,
                    TargetPlaylistName = mode == YtDownloadMode.Single ? target : null,
                    Service = service,
                    Fallbacks = dlResult.Fallbacks,
                    IsTrackList = true,
                    IsList = list.IsList,
                    TruncatedAt = list.TruncatedAt,
                };
                // Post-processing can't be stopped; Close waits for it.
                _trackListRun = false;
                TrackListStopButton.Visibility = Visibility.Collapsed;
                await PostProcessAsync();
                return false;
            }
            catch (YtDlpDownloadException ex)
            {
                if (_stopRequested) return false;
                StatusLabel.Text = AppStrings.Get(YtDlpService.NoneImportedMessageKey(ex.Fallbacks));
                return true;
            }
            catch (Exception stopped) when (_stopRequested && _trackListRun)
            {
                // Anything thrown after Stop, before post-processing, closes quietly.
                Logger.LogInfo("Playlist import stopped ({Type})", stopped.GetType().Name);
                return false;
            }
            catch (Exception ex)
            {
                DownloadResult = null;
                Logger.LogWarn("Playlist import failed: {Error}", ex.Message);
                StatusLabel.Text = AppStrings.YTDownloadFailed(ex.Message);
                return true;
            }
            finally
            {
                _trackListRun = false;
                TrackListStopButton.Visibility = Visibility.Collapsed;
                if (DownloadResult == null && tempDir != null)
                    await YtDlpService.DeleteDirectoryAsync(tempDir);
            }
        }

        private static string NewTempDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "pickles-ytdlp", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private Progress<YtDlpProgressInfo> CreateProgress(bool trackList) => new(info =>
        {
            if (info.FallbackTitle != null && !trackList)
            {
                if (!_stopRequested)
                    StatusLabel.Text = AppStrings.YouTubeFallbackSearching(info.FallbackTitle, info.Current, info.Total);
                return;
            }
            if (!_stopRequested)
                StatusLabel.Text = info.FallbackTitle != null
                    ? AppStrings.TrackListSearching(info.FallbackTitle, info.Current, info.Total)
                    : $"{info.Stage} {info.Current}/{info.Total}";
            int baseProgress = 10, maxProgress = 60;
            double stageProgress = (info.Current - 1) / (double)Math.Max(1, info.Total);
            if (info.Percent.HasValue)
                stageProgress += (info.Percent.Value / 100.0) / Math.Max(1, info.Total);
            var percent = baseProgress + (int)Math.Round(stageProgress * (maxProgress - baseProgress));
            ProgressBar1.Value = Math.Clamp(percent, 0, 100);
        });

        private async Task PostProcessAsync()
        {
            if (DownloadResult == null) return;
            ProgressBar1.Value = 60;
            StatusLabel.Text = AppStrings.Prog_PostProcessingAudio;

            if (Settings.NormalizeVolume)
            {
                var processed = new List<string>();
                foreach (var file in DownloadResult.DownloadedFiles)
                {
                    StatusLabel.Text = AppStrings.PostProcessingFile(Path.GetFileName(file));
                    await Task.Run(() => FFMpeg.StripVideo(file));
                    processed.Add(file);
                    ProgressBar1.Value = Math.Clamp(ProgressBar1.Value + 5, 60, 95);
                }
                DownloadResult.DownloadedFiles = processed;
            }

            ProgressBar1.Value = 100;
            StatusLabel.Text = AppStrings.Prog_Done;
        }
    }
}
