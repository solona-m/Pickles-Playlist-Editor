using Microsoft.Windows.ApplicationModel.Resources;

namespace Pickles_Playlist_Editor
{
    internal static class AppStrings
    {
        private static readonly ResourceLoader _r = new ResourceLoader();

        public static string Btn_Yes => _r.GetString("Btn_Yes");
        public static string Btn_No => _r.GetString("Btn_No");
        public static string Btn_Install => _r.GetString("Btn_Install");
        public static string Btn_Later => _r.GetString("Btn_Later");
        public static string Dlg_Error => _r.GetString("Dlg_Error");
        public static string Dlg_NoPlaylist_Title => _r.GetString("Dlg_NoPlaylist_Title");
        public static string Dlg_NoPlaylist_Content => _r.GetString("Dlg_NoPlaylist_Content");
        public static string Dlg_ConfirmDelete_Title => _r.GetString("Dlg_ConfirmDelete_Title");
        public static string Dlg_ConfirmDelete_Content => _r.GetString("Dlg_ConfirmDelete_Content");
        public static string Dlg_NonEmptyPlaylist_Title => _r.GetString("Dlg_NonEmptyPlaylist_Title");
        public static string Dlg_NonEmptyPlaylist_Content => _r.GetString("Dlg_NonEmptyPlaylist_Content");
        public static string Dlg_UpdateAvailable_Title => _r.GetString("Dlg_UpdateAvailable_Title");
        public static string Dlg_ExtractAudio_Title => _r.GetString("Dlg_ExtractAudio_Title");
        public static string Dlg_ExtractAudio_NoSongs => _r.GetString("Dlg_ExtractAudio_NoSongs");
        public static string Summary_ExtractAudio => _r.GetString("Summary_ExtractAudio");
        public static string Dlg_NormalizeAudio_Title => _r.GetString("Dlg_NormalizeAudio_Title");
        public static string Dlg_NoSongs => _r.GetString("Dlg_NoSongs");
        public static string Summary_NormalizeAudio => _r.GetString("Summary_NormalizeAudio");
        public static string Dlg_IncreaseVolume_Title => _r.GetString("Dlg_IncreaseVolume_Title");
        public static string Summary_IncreaseVolume => _r.GetString("Summary_IncreaseVolume");
        public static string Dlg_Equalizer_Title => _r.GetString("Dlg_Equalizer_Title");
        public static string Dlg_ApplyEQ_Title => _r.GetString("Dlg_ApplyEQ_Title");
        public static string Summary_ApplyEQ => _r.GetString("Summary_ApplyEQ");
        public static string Prog_ImportingSongs => _r.GetString("Prog_ImportingSongs");
        public static string Dlg_FileNotFound_Title => _r.GetString("Dlg_FileNotFound_Title");
        public static string Dlg_EnterYouTubeUrl => _r.GetString("Dlg_EnterYouTubeUrl");
        public static string Dlg_UnsupportedUrl => _r.GetString("Dlg_UnsupportedUrl");
        public static string Prog_PreparingDownload => _r.GetString("Prog_PreparingDownload");
        public static string Prog_PostProcessingAudio => _r.GetString("Prog_PostProcessingAudio");
        public static string Prog_Done => _r.GetString("Prog_Done");
        public static string YT_DefaultPlaylist => _r.GetString("YT_DefaultPlaylist");
        public static string SC_DefaultPlaylist => _r.GetString("SC_DefaultPlaylist");
        public static string URL_DefaultPlaylist => _r.GetString("URL_DefaultPlaylist");
        public static string Dlg_YTNoCookies => _r.GetString("Dlg_YTNoCookies");
        public static string Dlg_SCGeoBlocked => _r.GetString("Dlg_SCGeoBlocked");
        public static string Dlg_SCPaidTrack => _r.GetString("Dlg_SCPaidTrack");

        // YouTube match for SoundCloud tracks that aren't downloadable there.
        public static string Dlg_YouTubeFallback_Title => _r.GetString("Dlg_YouTubeFallback_Title");
        public static string YTFallback_NoneFound => _r.GetString("YTFallback_NoneFound");
        public static string Dlg_YTTimedOut => _r.GetString("Dlg_YTTimedOut");
        public static string Dlg_YTTimedOut_Title => _r.GetString("Dlg_YTTimedOut_Title");
        public static TimedOutReportFormats TimedOutFormats() => new(
            _r.GetString("YTTimedOut_SkippedHeader"),
            _r.GetString("YTTimedOut_StoppedEarly"),
            _r.GetString("YTTimedOut_TrackNumber"),
            _r.GetString("YTFallback_More"));
        public static string YouTubeFallbackSearching(string title, int current, int total) =>
            string.Format(_r.GetString("Prog_YouTubeFallbackSearching"), title, current, total);
        public static FallbackReportFormats FallbackFormats() => new(
            _r.GetString("YTFallback_SubstitutedHeader"),
            _r.GetString("YTFallback_SubstitutedEntry"),
            _r.GetString("YTFallback_SkippedHeader"),
            _r.GetString("YTFallback_SkippedEntry"),
            _r.GetString("YTFallback_More"),
            new System.Collections.Generic.Dictionary<Tools.FallbackSkipReason, string>
            {
                [Tools.FallbackSkipReason.NoConfidentMatch] = _r.GetString("YTFallback_Reason_NoMatch"),
                [Tools.FallbackSkipReason.NoDetails] = _r.GetString("YTFallback_Reason_NoDetails"),
                [Tools.FallbackSkipReason.SearchFailed] = _r.GetString("YTFallback_Reason_SearchFailed"),
                [Tools.FallbackSkipReason.DownloadFailed] = _r.GetString("YTFallback_Reason_DownloadFailed"),
                [Tools.FallbackSkipReason.SoundCloudRateLimited] = _r.GetString("YTFallback_Reason_RateLimited"),
                [Tools.FallbackSkipReason.YouTubeBlocked] = _r.GetString("YTFallback_Reason_YouTubeBlocked"),
                [Tools.FallbackSkipReason.TooMany] = string.Format(_r.GetString("YTFallback_Reason_TooMany"), Tools.YtDlpService.MaxFallbackTracks),
            });
        // Spotify and CSV playlist import
        public static string Spotify_DefaultPlaylist => _r.GetString("Spotify_DefaultPlaylist");
        public static string Dlg_SpotifyUnsupportedLink => _r.GetString("Dlg_SpotifyUnsupportedLink");
        public static string Prog_ReadingSpotify => _r.GetString("Prog_ReadingSpotify");
        public static string Prog_Stopping => _r.GetString("Prog_Stopping");
        public static string TrackListSearching(string title, int current, int total) =>
            string.Format(_r.GetString("Prog_TrackListSearching"), title, current, total);
        public static string CsvSelected(string file, int count) => string.Format(_r.GetString("Csv_Selected"), file, count);
        public static string Dlg_TrackList_Title => _r.GetString("Dlg_TrackList_Title");
        public static TrackListReportFormats TrackListFormats() => new(
            _r.GetString("TrackList_Summary"),
            _r.GetString("TrackList_Truncated"),
            _r.GetString("TrackList_AddedToExisting"),
            new FallbackReportFormats(
                _r.GetString("TrackList_MatchedHeader"),
                _r.GetString("YTFallback_SubstitutedEntry"),
                _r.GetString("TrackList_SkippedHeader"),
                _r.GetString("YTFallback_SkippedEntry"),
                _r.GetString("YTFallback_More"),
                new System.Collections.Generic.Dictionary<Tools.FallbackSkipReason, string>
                {
                    [Tools.FallbackSkipReason.NoConfidentMatch] = _r.GetString("YTFallback_Reason_NoMatch"),
                    [Tools.FallbackSkipReason.NoDetails] = _r.GetString("TrackList_Reason_NoDetails"),
                    [Tools.FallbackSkipReason.SearchFailed] = _r.GetString("YTFallback_Reason_SearchFailed"),
                    [Tools.FallbackSkipReason.DownloadFailed] = _r.GetString("YTFallback_Reason_DownloadFailed"),
                    [Tools.FallbackSkipReason.YouTubeBlocked] = _r.GetString("YTFallback_Reason_YouTubeBlocked"),
                    [Tools.FallbackSkipReason.TooMany] = string.Format(_r.GetString("TrackList_Reason_TooMany"), Tools.YtDlpService.MaxTrackListTracks),
                    [Tools.FallbackSkipReason.Stopped] = _r.GetString("TrackList_Reason_Stopped"),
                }));
        public static string Dlg_SCNotFound => _r.GetString("Dlg_SCNotFound");
        public static string Dlg_SCRateLimited => _r.GetString("Dlg_SCRateLimited");
        public static string Prog_ExtractingAudio => _r.GetString("Prog_ExtractingAudio");
        public static string Prog_NormalizingAudio => _r.GetString("Prog_NormalizingAudio");
        public static string Prog_WaitingForLibraryScan => _r.GetString("Prog_WaitingForLibraryScan");
        public static string Prog_IncreasingVolume => _r.GetString("Prog_IncreasingVolume");
        public static string Prog_ApplyingEQSettings => _r.GetString("Prog_ApplyingEQSettings");
        public static string Menu_ExtractAudio => _r.GetString("Menu_ExtractAudio");
        public static string Menu_NormalizeAudio => _r.GetString("Menu_NormalizeAudio");
        public static string Menu_IncreaseVolume => _r.GetString("Menu_IncreaseVolume");
        public static string Menu_Rename => _r.GetString("Menu_Rename");
        public static string Dlg_OrganizeLibrary_Title => _r.GetString("Dlg_OrganizeLibrary_Title");
        public static string Dlg_OrganizeLibrary_Content => _r.GetString("Dlg_OrganizeLibrary_Content");
        public static string Dlg_RepairLibrary_Title => _r.GetString("Dlg_RepairLibrary_Title");
        public static string Dlg_RepairLibrary_Content => _r.GetString("Dlg_RepairLibrary_Content");

        // Shown when the configured folder isn't a readable Penumbra mod at all — not for a mod that
        // simply has no playlists yet, and not for one in Penumbra's older layout, which is supported.
        public static string Dlg_ModFolderUnreadable_Title => _r.GetString("Dlg_ModFolderUnreadable_Title");

        public static string ModFolderUnreadableMessage(string modName) =>
            string.Format(_r.GetString("Dlg_ModFolderUnreadable_Content"), modName);
        public static string Menu_ManageEQ => _r.GetString("Menu_ManageEQ");
        public static string Menu_ComputeStats => _r.GetString("Menu_ComputeStats");
        // Backfill tags from folder
        public static string Menu_BackfillTags => _r.GetString("Menu_BackfillTags");
        public static string Menu_RenameFromTags => _r.GetString("Menu_RenameFromTags");
        public static string Menu_LookUpArtists => _r.GetString("Menu_LookUpArtists");
        public static string Summary_LookUpArtists => _r.GetString("Summary_LookUpArtists");
        public static string Menu_MoveToPlaylist => _r.GetString("Menu_MoveToPlaylist");
        public static string Summary_BackfillTags => _r.GetString("Summary_BackfillTags");
        public static string Backfill_PickFolder => _r.GetString("Backfill_PickFolder");
        public static string Prog_BackfillPreparing => _r.GetString("Prog_BackfillPreparing");
        public static string ProgBackfillScanning(int files) => string.Format(_r.GetString("Prog_BackfillScanning"), files);
        public static string ProgBackfillReading(int done, int total) => string.Format(_r.GetString("Prog_BackfillReading"), done, total);
        public static string Backfill_AlreadyRunning => _r.GetString("Backfill_AlreadyRunning");
        public static string Backfill_NothingToFill => _r.GetString("Backfill_NothingToFill");
        // AI-likelihood score
        public static string Get(string key) => _r.GetString(key);
        public static string AiScoreHint(long mb) => string.Format(_r.GetString("AiScore_Hint"), mb);
        public static string AiScore_Consent_Title => _r.GetString("AiScore_Consent_Title");
        public static string AiScoreConsent(long mb, string folder, string sources) => string.Format(_r.GetString("AiScore_Consent_Content"), mb, folder, sources);
        public static string AiScoreRedownload(long mb) => string.Format(_r.GetString("AiScore_Redownload_Content"), mb);
        public static string AiScore_Btn_Download => _r.GetString("AiScore_Btn_Download");
        public static string AiScore_Downloading_Title => _r.GetString("AiScore_Downloading_Title");
        public static string AiScoreProgress(string file, int index, int count, long mbDone, long mbTotal) =>
            string.Format(_r.GetString("AiScore_Progress"), file, index, count, mbDone, mbTotal);
        public static string AiScore_Checking => _r.GetString("AiScore_Checking");
        public static string AiScore_Cancelling => _r.GetString("AiScore_Cancelling");
        public static string AiScoreDownloadFailed(string reason) => string.Format(_r.GetString("AiScore_DownloadFailed"), reason);
        public static string AiScoreLowDisk(long mb, string folder) => string.Format(_r.GetString("AiScore_LowDisk"), mb, folder);
        public static string AiScore_Ready => _r.GetString("AiScore_Ready");
        public static string AiScoreRuntimeFailed(string reason) => string.Format(_r.GetString("AiScore_RuntimeFailed"), reason);
        public static string AiScoreSummary(int scored, int noScore, int failed, int cached) =>
            string.Format(_r.GetString("AiScore_Summary"), scored, noScore, failed, cached);
        public static string AiScore_SummarySkipped => _r.GetString("AiScore_SummarySkipped");
        public static string Summary_AiScore => _r.GetString("Summary_AiScore");
        public static string Stems_Title => _r.GetString("Stems_Title");
        public static string Stems_Consent_Title => _r.GetString("Stems_Consent_Title");
        public static string StemsConsent(long mb, string folder, string sources) => string.Format(_r.GetString("Stems_Consent_Content"), mb, folder, sources);
        public static string Stems_Downloading_Title => _r.GetString("Stems_Downloading_Title");
        public static string StemsDownloadFailed(string reason) => string.Format(_r.GetString("Stems_DownloadFailed"), reason);
        public static string StemsLowDisk(long mb, string folder) => string.Format(_r.GetString("Stems_LowDisk"), mb, folder);
        public static string Stems_NotFound => _r.GetString("Stems_NotFound");
        public static string BlendAiStemsTip(long mb) => string.Format(_r.GetString("BlendAiStems_Tip"), mb);
        public static string BlendSeparating(int i, int n) => string.Format(_r.GetString("Prog_BlendSeparating"), i, n);
        public static string BlendSeparatingEta(int i, int n, string left) => string.Format(_r.GetString("Prog_BlendSeparatingEta"), i, n, left);
        public static string BlendAiStems(string reason) => string.Format(_r.GetString("Blend_AiStems"), reason);
        public static string BlendStemName(Pickles_Playlist_Editor.Utils.Blend.Stem s) => _r.GetString(BlendStemsText.StemKey(s));
        public static string BlendMoveName(Pickles_Playlist_Editor.Utils.Blend.StemMove m, int bars) => string.Format(_r.GetString(BlendStemsText.MoveKey(m)), BlendStemsText.BarNumber(m, bars));
        public static string BlendAutoAs(string move) => string.Format(_r.GetString("BlendMove_AutoAs"), move);
        public static string BlendKindName(Pickles_Playlist_Editor.Utils.Blend.StemMoveKind k) => k switch
        {
            Pickles_Playlist_Editor.Utils.Blend.StemMoveKind.Cut => _r.GetString("BlendKind_Cut"),
            Pickles_Playlist_Editor.Utils.Blend.StemMoveKind.Echo => _r.GetString("BlendKind_Echo"),
            Pickles_Playlist_Editor.Utils.Blend.StemMoveKind.Fade => _r.GetString("BlendMove_Fade"),
            _ => _r.GetString("BlendMove_Auto"),
        };
        public static string Blend_BarStart => _r.GetString("Blend_BarStart");
        public static string Blend_BarEnd => _r.GetString("Blend_BarEnd");
        public static string BlendLength_Default => _r.GetString("BlendLength_Default");
        public static string BlendLengthButtonName(string length) => string.Format(_r.GetString("Blend_LengthButtonName"), length);
        public static string BlendLengthDefault(int bars) => string.Format(_r.GetString("Blend_LengthDefault"), bars);
        public static string BlendHandoverRow(string length, string stems) => string.Format(_r.GetString("Blend_HandoverRow"), length, stems);
        public static string BlendPadName(string stem, string move) => string.Format(_r.GetString("Blend_PadName"), stem, move);
        public static string BlendStemsRow(string moves) => string.Format(_r.GetString("Blend_StemsRow"), moves);
        public static string BlendStemMoveItem(string stem, string move) => string.Format(_r.GetString("Blend_StemMoveItem"), stem, move);
        public static string BlendStemsRowName(string from, string to, string moves) => string.Format(_r.GetString("Blend_StemsRowName"), from, to, moves);
        public static string BlendStemsTitle(string from, string to) => string.Format(_r.GetString("Blend_StemsTitle"), from, to);
        public static string BlendQueue_Stems => _r.GetString("BlendQueue_Stems");
        public static string BlendStemMoves(string reason, string moves) => string.Format(_r.GetString("Blend_StemMoves"), reason, moves);
        public static string BlendStemMovesUnused(string reason) => string.Format(_r.GetString("Blend_StemMovesUnused"), reason);
        public static string BlendStemsFallback(string reason) => string.Format(_r.GetString("Blend_StemsFallback"), reason);
        public static string StemsReason(string key) => _r.GetString(key);
        public static string ProgAiScoring(int done, int total) => string.Format(_r.GetString("Prog_AiScoring"), done, total);
        public static string Prog_ComputingStats => _r.GetString("Prog_ComputingStats");
        public static string ProgComputingStats(int done, int total) => string.Format(_r.GetString("Prog_ComputingStatsCount"), done, total);
        public static string ProgSortAnalysing(int done, int total) => string.Format(_r.GetString("Prog_SortAnalysingCount"), done, total);
        public static string Sort_Cancelled => _r.GetString("Sort_Cancelled");
        public static string SortSongsNotAnalysed(int count) => string.Format(_r.GetString("Sort_SongsNotAnalysed"), count);
        public static string Prog_StatsWaitingToApply => _r.GetString("Prog_StatsWaitingToApply");
        public static string StatsAnalyseFailed(string song) => string.Format(_r.GetString("Stats_AnalyseFailed"), song);
        public static string Summary_ComputeStats => _r.GetString("Summary_ComputeStats");
        public static string Prog_ConvertingToStereo => _r.GetString("Prog_ConvertingToStereo");
        public static string Tree_PlaylistsRoot => _r.GetString("Tree_PlaylistsRoot");
        public static string Dlg_RestartRequired_Title => _r.GetString("Dlg_RestartRequired_Title");
        public static string Dlg_RestartRequired_Content => _r.GetString("Dlg_RestartRequired_Content");

        // ---- merge playlists ----------------------------------------------------------------
        public static string Prog_Merging => _r.GetString("Prog_Merging");
        public static string Dlg_MergeComplete_Title => _r.GetString("Dlg_MergeComplete_Title");
        public static string MergeSummaryNone => _r.GetString("Merge_SummaryNone");

        public static string MergeTargetHeader(string target) =>
            string.Format(_r.GetString("Merge_TargetHeader"), target);
        public static string MergeSourceEntry(string playlist, int songs) =>
            string.Format(_r.GetString(songs == 1 ? "Merge_SourceEntryOne" : "Merge_SourceEntry"),
                playlist, songs);
        public static string MergeSummary(int songs, int playlists, string target) =>
            string.Format(_r.GetString(playlists == 1 ? "Merge_SummaryOne" : "Merge_Summary"),
                songs, playlists, target);
        public static string MergeDiscardWarning(int count, string names) =>
            string.Format(_r.GetString(count == 1 ? "Merge_DiscardWarningOne" : "Merge_DiscardWarning"),
                count, names);
        public static string MergeCompleteWithDiscards(int moved, string target, int discarded) =>
            string.Format(_r.GetString("Merge_CompleteWithDiscards"), moved, target, discarded);
        public static string ErrorMerge(string error) =>
            string.Format(_r.GetString("Error_Merge"), error);

        // ---- sound path rename ----
        // ---- dances -------------------------------------------------------------------------
        public static string Dlg_Dances_Title => _r.GetString("Dlg_Dances_Title");
        public static string Prog_AddingDance => _r.GetString("Prog_AddingDance");
        public static string DanceScanRunning => _r.GetString("Dances_ScanRunning");
        public static string DanceModNoneFound => _r.GetString("Dances_NoModsFound");
        public static string DanceModLegacyLayout => _r.GetString("Dances_LegacyLayout");
        public static string DanceCannotAdd => _r.GetString("Dances_CannotAdd");
        public static string AddDanceAction => _r.GetString("Dances_AddAction");
        public static string Btn_Cancel => _r.GetString("Btn_Cancel");
        public static string Btn_Close => _r.GetString("Btn_Close");
        public static string DanceNoBundle => _r.GetString("Dances_NoBundle");

        public static string DanceCount(int count) =>
            string.Format(_r.GetString(count == 1 ? "Dances_CountOne" : "Dances_Count"), count);
        public static string DanceCountFiltered(int shown, int total) =>
            string.Format(_r.GetString("Dances_CountFiltered"), shown, total);
        public static string DanceGroupOption(string group, int dances) =>
            string.Format(_r.GetString(dances == 1 ? "Dances_GroupOptionOne" : "Dances_GroupOption"),
                group, dances);
        public static string DanceModFound(int count) =>
            string.Format(_r.GetString(count == 1 ? "Dances_ModsFoundOne" : "Dances_ModsFound"), count);
        public static string DanceModNoGroup(string mod) =>
            string.Format(_r.GetString("Dances_NoGroup"), mod, DanceGroupName);
        /// <summary>
        /// Only mods already set up for a DJ are offered, so the row says what the mod IS rather
        /// than repeating a qualifier that is true of every entry in the list.
        /// </summary>
        public static string DanceModCandidate(string mod, int dances) =>
            string.Format(_r.GetString(dances == 1 ? "Dances_CandidateOne" : "Dances_Candidate"),
                mod, dances);
        public static string DanceModNonePrepped(int count) =>
            string.Format(_r.GetString("Dances_NonePrepped"), count);
        public static string DanceSourcesFound(int mods, int dances) =>
            string.Format(_r.GetString("Dances_SourcesFound"), mods, dances);
        public static string DanceBundle(int tracks, int effects) =>
            string.Format(_r.GetString("Dances_Bundle"), tracks, effects);
        public static string AddDancePreview(string oldName, string newName, int sounds, int tracks, int effects) =>
            string.Format(_r.GetString("Dances_AddPreview"), oldName, newName, sounds, tracks, effects);
        public static string AddDanceFiles(int files, int paths, double megabytes) =>
            string.Format(_r.GetString(files == 1 ? "Dances_AddFilesOne" : "Dances_AddFiles"),
                files, paths, megabytes);
        public static string Dances_CheckingEffects => _r.GetString("Dances_CheckingEffects");
        public static string DanceWingsIncomplete => _r.GetString("Dances_WingsIncomplete");
        public static string DanceWingsChecking => _r.GetString("Dances_WingsChecking");
        public static string DanceWingsNone => _r.GetString("Dances_WingsNone");
        public static string DanceWingsConfirm(string dances) =>
            string.Format(_r.GetString("Dances_WingsConfirm"), dances);
        public static string DanceWingsBlocked(string dances) =>
            string.Format(_r.GetString("Dances_WingsBlocked"), dances);
        public static string DanceWingsRepaired(int count, string backup) =>
            string.Format(_r.GetString(count == 1 ? "Dances_WingsRepairedOne" : "Dances_WingsRepaired"), count, backup);
        public static string DanceEffectsTooBig(double megabytes, long limit) =>
            string.Format(_r.GetString("Dances_EffectsTooBig"), megabytes, limit);
        public static string AddDanceEffects(int files, double megabytes) =>
            string.Format(_r.GetString(files == 1 ? "Dances_AddEffectsOne" : "Dances_AddEffects"), files, megabytes);
        public static string AddDanceBodies(int bodies) =>
            string.Format(_r.GetString(bodies == 1 ? "Dances_AddBodiesOne" : "Dances_AddBodies"), bodies);
        public static string AddDanceDone(string dance) =>
            string.Format(_r.GetString("Dances_AddDone"), dance);

        /// <summary>
        /// The group name is Penumbra data, not UI text: it must match what is in the mod, so it is
        /// deliberately NOT translated.
        /// </summary>
        private const string DanceGroupName = Utils.DanceMod.DancesGroupName;

        public static string Dlg_SoundPath_Title => _r.GetString("Dlg_SoundPath_Title");
        public static string Prog_RenamingSoundPath => _r.GetString("Prog_RenamingSoundPath");
        public static string SoundPathConfirmFooter => _r.GetString("SoundPath_ConfirmFooter");
        public static string SoundPathNoMod => _r.GetString("SoundPath_NoMod");

        public static string SoundPathNameUnusable => _r.GetString("SoundPath_NameUnusable");

        // Phrased in DJ-NAME characters, not path characters. The bucket is a whole-path limit, and
        // quoting it next to a box labelled "your DJ name" reads as demanding a 16-letter name.
        public static string SoundPathEnterName(int maxName) =>
            string.Format(_r.GetString("SoundPath_EnterName"), maxName);
        public static string SoundPathPreview(string path) =>
            string.Format(_r.GetString("SoundPath_Preview"), path);
        public static string SoundPathPreviewPadded(string path, int minName) =>
            string.Format(_r.GetString("SoundPath_PreviewPadded"), path, minName);
        public static string SoundPathCompanionHeader(string oldPath) =>
            string.Format(_r.GetString("SoundPath_CompanionHeader"), oldPath);
        public static string SoundPathCompanion(string name, int count) =>
            string.Format(_r.GetString("SoundPath_Companion"), name, count);
        public static string SoundPathCompanionHasSongs(string name) =>
            string.Format(_r.GetString("SoundPath_CompanionHasSongs"), name);
        public static string SoundPathConfirmHeader(string oldPath, string newPath) =>
            string.Format(_r.GetString("SoundPath_ConfirmHeader"), oldPath, newPath);
        public static string SoundPathConfirmCounts(string mod, int effects, int songs) =>
            string.Format(_r.GetString("SoundPath_ConfirmCounts"), mod, effects, songs);
        public static string SoundPathConfirmCompanion(string name, int effects) =>
            string.Format(_r.GetString("SoundPath_ConfirmCompanion"), name, effects);
        public static string SoundPathConfirmSuspects(int count) =>
            string.Format(_r.GetString("SoundPath_ConfirmSuspects"), count);
        public static string SoundPathDone(string newPath, int effects, int songs) =>
            string.Format(_r.GetString("SoundPath_Done"), newPath, effects, songs);
        public static string SoundPathDoneCompanions(string names) =>
            string.Format(_r.GetString("SoundPath_DoneCompanions"), names);
        public static string SoundPathBackup(string folder) =>
            string.Format(_r.GetString("SoundPath_Backup"), folder);
        public static string SoundPathKeyOnlyWarning(int count, string oldPath, string newPath) =>
            string.Format(_r.GetString("SoundPath_KeyOnlyWarning"), count, oldPath, newPath);
        public static string Prog_RepointingSoundPath => _r.GetString("Prog_RepointingSoundPath");
        public static string SoundPathRepointEmpty => _r.GetString("SoundPath_RepointEmpty");
        public static string SoundPathRepointScanning => _r.GetString("SoundPath_RepointScanning");
        public static string SoundPathRepointHeader(string saved) =>
            string.Format(_r.GetString("SoundPath_RepointHeader"), saved);
        public static string SoundPathRepointRow(string name, string paths, int count) =>
            string.Format(_r.GetString("SoundPath_RepointRow"), name, paths, count);
        public static string SoundPathRepointOwnsSounds(string name, string paths, int count) =>
            string.Format(_r.GetString("SoundPath_RepointOwnsSounds"), name, paths, count);
        public static string SoundPathRepointAnimation(string name, string paths, int count) =>
            string.Format(_r.GetString("SoundPath_RepointAnimation"), name, paths, count);
        public static string SoundPathRepointLength(string name, string paths, int count, string saved) =>
            string.Format(_r.GetString("SoundPath_RepointLength"), name, paths, count, saved);
        public static string SoundPathRepointButton(string saved) =>
            string.Format(_r.GetString("SoundPath_RepointButton"), saved);
        public static string SoundPathRepointConfirmHeader(string saved) =>
            string.Format(_r.GetString("SoundPath_RepointConfirmHeader"), saved);
        public static string SoundPathRepointNotSupplied(string mod, string path) =>
            string.Format(_r.GetString("SoundPath_RepointNotSupplied"), mod, path);
        public static string SoundPathRepointDone(int effects, string path, string names) =>
            string.Format(_r.GetString("SoundPath_RepointDone"), effects, path, names);
        public static string ModCheckListSummaryNone(int found) =>
            string.Format(_r.GetString("ModCheckList_SummaryNone"), found);
        public static string ModCheckListSummary(int ticked, int found) =>
            string.Format(_r.GetString("ModCheckList_Summary"), ticked, found);

        public static string ErrorAddingSongs(string msg) => string.Format(_r.GetString("Dlg_ErrorAddingSongs"), msg);
        public static string ErrorDeletion(string msg) => string.Format(_r.GetString("Dlg_ErrorDeletion"), msg);
        public static string UpdateAvailableContent(string version) => string.Format(_r.GetString("Dlg_UpdateAvailable_Content"), version);
        public static string NormalizeConfirm(int count) => string.Format(_r.GetString("Dlg_NormalizeConfirm"), count);
        public static string ApplyEQConfirm(int count) => string.Format(_r.GetString("Dlg_ApplyEQConfirm"), count);
        public static string Menu_RerankEnergy => _r.GetString("Menu_RerankEnergy");
        public static string RerankEnergyConfirm(int count) => string.Format(_r.GetString("Dlg_RerankEnergy_Content"), count);
        public static string RerankKeptHandPlaced(int count) => string.Format(_r.GetString("Rerank_KeptHandPlaced"), count);
        public static string RerankNeedsCoverage(int cached, int needed) => string.Format(_r.GetString("Rerank_NeedsCoverage"), cached, needed);
        public static string RerankLibraryTooSmall(int ranked) => string.Format(_r.GetString("Rerank_LibraryTooSmall"), ranked);
        public static string ApplyingEQ(int current, int total) => string.Format(_r.GetString("Prog_ApplyingEQ"), current, total);
        public static string FileNotFoundContent(string path) => string.Format(_r.GetString("Dlg_FileNotFound_Content"), path);
        public static string ErrorFileDrop(string msg) => string.Format(_r.GetString("Dlg_ErrorFileDrop"), msg);
        public static string ErrorDragDrop(string msg) => string.Format(_r.GetString("Dlg_ErrorDragDrop"), msg);
        public static string ErrorMoveSongs(string msg) => string.Format(_r.GetString("Dlg_ErrorMoveSongs"), msg);
        public static string Filter_WheelTooltip => _r.GetString("Filter_WheelTooltip");
        public static string FilterChipKey(string code) => string.Format(_r.GetString("Filter_ChipKey"), code);
        public static string Filter_Wheel => _r.GetString("Filter_Wheel");
        public static string FilterChipBpm(int min, int max, bool halfDouble) =>
            string.Format(_r.GetString(halfDouble ? "Filter_ChipBpmHalfDouble" : "Filter_ChipBpm"), min, max);
        public static string FilterChipEnergy(int min, int max) => string.Format(_r.GetString("Filter_ChipEnergy"), min, max);
        public static string Filter_BpmMinName => _r.GetString("Filter_BpmMinName");
        public static string Filter_BpmMaxName => _r.GetString("Filter_BpmMaxName");
        public static string Filter_EnergyMinName => _r.GetString("Filter_EnergyMinName");
        public static string Filter_EnergyMaxName => _r.GetString("Filter_EnergyMaxName");
        public static string FilterChipRemove(string what) => string.Format(_r.GetString("Filter_ChipRemove"), what);
        public static string FilterMinThumb(int value) => string.Format(_r.GetString("Filter_MinThumb"), value);
        public static string FilterMaxThumb(int value) => string.Format(_r.GetString("Filter_MaxThumb"), value);
        public static string FilterEnergyMinThumb(int value) => string.Format(_r.GetString("Filter_EnergyMinThumb"), value);
        public static string FilterEnergyMaxThumb(int value) => string.Format(_r.GetString("Filter_EnergyMaxThumb"), value);
        public static string MovedHiddenBySearch(int count, string playlist) => string.Format(_r.GetString("Status_MovedHiddenBySearch"), count, playlist);
        public static string PostProcessingFile(string file) => string.Format(_r.GetString("Prog_PostProcessingFile"), file);
        public static string YTDownloadFailed(string msg) => string.Format(_r.GetString("Dlg_YTDownloadFailed"), msg);
        public static string YTAddFailed(string msg) => string.Format(_r.GetString("Dlg_YTAddFailed"), msg);
        public static string ErrorLoadingSong(string song, string playlist, string msg) => string.Format(_r.GetString("Dlg_ErrorLoadingSong"), song, playlist, msg);
        public static string ErrorLoadingPlaylists(string msg) => string.Format(_r.GetString("Dlg_ErrorLoadingPlaylists"), msg);
        public static string Processed(int success, int total) => string.Format(_r.GetString("Dlg_Processed"), success, total);
        public static string ProcessedErrors(string errors) => string.Format(_r.GetString("Dlg_ProcessedErrors"), errors);
        public static string AndMore(int count) => string.Format(_r.GetString("Dlg_AndMore"), count);

        // ---- backups ----------------------------------------------------------------------------
        public static string Backup_Loading => _r.GetString("Backup_Loading");
        public static string Backup_None => _r.GetString("Backup_None");
        public static string Backup_IncompatibleSuffix => _r.GetString("Backup_IncompatibleSuffix");
        public static string Dlg_LoadBackup_Title => _r.GetString("Dlg_LoadBackup_Title");
        public static string Dlg_LoadBackup_DoneTitle => _r.GetString("Dlg_LoadBackup_DoneTitle");

        /// <summary>
        /// One line in the backups dropdown. Deliberately "(s)" rather than separate singular forms:
        /// the counts are meant to be compared against the "Loaded N playlist(s), M song(s)" line in
        /// the log, which is how a user identifies the copy from before a loss.
        /// </summary>
        public static string BackupEntry(string when, int playlists, int songs) =>
            string.Format(_r.GetString("Backup_EntryFormat"), when, playlists, songs);
        public static string BackupVersionSuffix(string version) =>
            string.Format(_r.GetString("Backup_VersionSuffix"), version);
        public static string LoadBackupConfirm(string entry, string modName) =>
            string.Format(_r.GetString("Dlg_LoadBackup_Content"), entry, modName);
        public static string LoadBackupFailed(string message) =>
            string.Format(_r.GetString("Dlg_LoadBackup_Failed"), message);

        // ---- mod folder notices -----------------------------------------------------------------
        public static string Revert_Title => _r.GetString("Revert_Title");
        public static string Revert_UndoAction => _r.GetString("Revert_UndoAction");
        public static string Revert_NoBackup => _r.GetString("Revert_NoBackup");
        public static string Reload_PausedTitle => _r.GetString("Reload_PausedTitle");

        /// <summary>
        /// The counts are the point, and they are deliberately the same ones the log line and the
        /// backups dropdown report — including VFX groups, which the tree filters out — so a user can
        /// match what they are told against both.
        /// </summary>
        public static string RevertMessage(int wasPlaylists, int wasSongs, string when,
            int nowPlaylists, int nowSongs) =>
            string.Format(_r.GetString("Revert_Message"),
                wasPlaylists, wasSongs, when, nowPlaylists, nowSongs);
        public static string RevertRestored(int playlists, int songs) =>
            string.Format(_r.GetString("Revert_Restored"), playlists, songs);
        public static string RevertRestoreFailed(string message) =>
            string.Format(_r.GetString("Revert_RestoreFailed"), message);
        public static string ReloadPausedMessage(int failures, int minutes) =>
            string.Format(_r.GetString("Reload_PausedMessage"), failures, minutes);

        // ---- table pictures -------------------------------------------------------------------
        public static string Dlg_Textures_Title => _r.GetString("Dlg_Textures_Title");
        public static string Textures_Apply => _r.GetString("Textures_Apply");
        public static string Textures_NotInThisMod => _r.GetString("Textures_NotInThisMod");
        public static string Textures_ScanRunning => _r.GetString("Textures_ScanRunning");
        public static string Textures_NoModsFound => _r.GetString("Textures_NoModsFound");
        public static string Textures_PickTitle => _r.GetString("Textures_PickTitle");
        public static string Textures_DropCaption => _r.GetString("Textures_DropCaption");
        public static string Textures_Composing => _r.GetString("Textures_Composing");
        public static string Textures_Applying => _r.GetString("Textures_Applying");
        public static string Textures_Restoring => _r.GetString("Textures_Restoring");
        public static string Textures_Restored => _r.GetString("Textures_Restored");
        public static string Textures_ConfirmRestore => _r.GetString("Textures_ConfirmRestore");

        public static string TextureModNoPictures(string mod) =>
            string.Format(_r.GetString("Textures_ModNoPictures"), mod);
        public static string ModPicker_Loading => _r.GetString("ModPicker_Loading");
        public static string ModPicker_None => _r.GetString("ModPicker_None");
        public static string ModPickerCandidate(string mod, int songs) =>
            string.Format(_r.GetString(songs == 1 ? "ModPicker_CandidateOne" : "ModPicker_Candidate"), mod, songs);
        public static string BaselineScdPending(string path) => string.Format(_r.GetString("BaselineScd_Pending"), path);

        // DJ setup check
        public static string Btn_OK => _r.GetString("Btn_OK");
        public static string DjSetup_Title => _r.GetString("DjSetup_Title");
        public static string DjSetup_MoreInSettings => _r.GetString("DjSetup_MoreInSettings");
        public static string DjSetup_Choose => _r.GetString("DjSetup_Choose");
        public static string DjSetup_Checking => _r.GetString("DjSetup_Checking");
        public static string DjSetup_WaitingToApply => _r.GetString("DjSetup_WaitingToApply");
        public static string DjSetupNoSongs(bool vfx, string mod, string suggested, int songs) =>
            string.Format(_r.GetString(vfx ? "DjSetup_NoSongsVfx" : "DjSetup_NoSongs"), mod, suggested, songs);
        public static string DjSetupPathChange(string oldPath, string newPath) => string.Format(_r.GetString("DjSetup_PathChange"), oldPath, newPath);
        public static string DjSetupNoSongsNone(string mod) => string.Format(_r.GetString("DjSetup_NoSongsNone"), mod);
        public static string DjSetupKeyNotUsed(string key, string mod, string suggested) =>
            string.Format(_r.GetString("DjSetup_KeyNotUsed"), key, mod, suggested);
        public static string DjSetupRepoint(string target, string list) => string.Format(_r.GetString("DjSetup_Repoint"), target, list);
        public static string DjSetupRepointLine(string name, string version, string paths) =>
            version.Length > 0
                ? string.Format(_r.GetString("DjSetup_RepointLineVersion"), name, version, paths)
                : string.Format(_r.GetString("DjSetup_RepointLine"), name, paths);
        public static string DjSetupNothingFound(string key) => string.Format(_r.GetString("DjSetup_NothingFound"), key);
        public static string Settings_ModNoSongsVfx => _r.GetString("Settings_ModNoSongsVfx");
        public static string Settings_ModNoSongs => _r.GetString("Settings_ModNoSongs");
        public static string Settings_IsPenumbraRoot => _r.GetString("Settings_IsPenumbraRoot");
        public static string SettingsInsideMod(string mod) => string.Format(_r.GetString("Settings_InsideMod"), mod);
        public static string SettingsUseMod(string mod) => string.Format(_r.GetString("Settings_UseMod"), mod);
        public static string SoundPathKeyNotUsed(string typed, string suggested) =>
            string.Format(_r.GetString("SoundPath_KeyNotUsed"), typed, suggested);
        public static string SoundPathUsePath(string path) => string.Format(_r.GetString("SoundPath_UsePath"), path);
        public static string SoundPathPendingDjName(string path) => string.Format(_r.GetString("SoundPath_PendingDjName"), path);
        public static string SoundPathPendingTicked(int count) => string.Format(_r.GetString("SoundPath_PendingTicked"), count);
        public static string SoundPath_PendingFooter => _r.GetString("SoundPath_PendingFooter");
        public static string SoundPathRenameNoSongs(string mod) => string.Format(_r.GetString("SoundPath_RenameNoSongs"), mod);
        public static string TextureModCandidate(string mod, int pictures) =>
            string.Format(_r.GetString(pictures == 1 ? "Textures_CandidateOne" : "Textures_Candidate"),
                mod, pictures);
        public static string TextureModsFound(int count) =>
            string.Format(_r.GetString(count == 1 ? "Textures_ModsFoundOne" : "Textures_ModsFound"), count);
        public static string TexturesUnreadable(string file) =>
            string.Format(_r.GetString("Textures_Unreadable"), file);

        /// <summary>
        /// Says the size the picture will be USED at, not the size of the file chosen.
        ///
        /// These panels are small — the table is 440 across — and a user who has just picked a 4000
        /// pixel photograph has no other way to find out why it looks softer in game than on screen.
        /// </summary>
        public static string TexturesShipped(int width, int height) =>
            string.Format(_r.GetString("Textures_Shipped"), width, height);
        public static string TexturesYours(int width, int height) =>
            string.Format(_r.GetString("Textures_Yours"), width, height);
        public static string TexturesPending(string file) =>
            string.Format(_r.GetString("Textures_Pending"), file);

        /// <summary>
        /// What the chosen fit is doing, in words and a number.
        ///
        /// Worth spelling out because the three fits can look identical: on a panel whose shape is
        /// close to the picture's, Whole leaves a few percent of black against an already black
        /// card, and the control reads as doing nothing at all.
        /// </summary>
        public static string TexturesFitEffect(Utils.Tex.FitEffect effect) => effect.Kind switch
        {
            Utils.Tex.FitEffectKind.Cropped =>
                string.Format(_r.GetString("Textures_FitCropped"), effect.Percent),
            Utils.Tex.FitEffectKind.Letterboxed =>
                string.Format(_r.GetString("Textures_FitLetterboxed"), effect.Percent),
            Utils.Tex.FitEffectKind.Squashed =>
                string.Format(_r.GetString("Textures_FitSquashed"), effect.Percent),
            _ => _r.GetString("Textures_FitExact"),
        };
        public static string TexturesApplied(int count) =>
            string.Format(_r.GetString(count == 1 ? "Textures_AppliedOne" : "Textures_Applied"), count);

        // ---- animated table ---------------------------------------------------------------------
        public static string TexturesAnimationPending(string file, int frames, double seconds, long megabytes) =>
            string.Format(_r.GetString("Textures_AnimPending"), file, frames, seconds, megabytes);
        public static string TexturesAnimationCapped(int kept, int source) =>
            string.Format(_r.GetString("Textures_AnimCapped"), kept, source);
        public static string TexturesAnimationTooLarge => _r.GetString("Textures_AnimTooLarge");
        public static string TexturesAnimationTrimmed(int seconds) =>
            string.Format(_r.GetString("Textures_AnimTrimmed"), seconds);
        public static string TexturesAnimationTableOnly => _r.GetString("Textures_AnimTableOnly");
        public static string TexturesAnimationScreenStill => _r.GetString("Textures_AnimScreenStill");
        public static string TexturesV6Animated(int frames, double seconds) =>
            string.Format(_r.GetString("Textures_V6Animated"), frames, seconds);
        public static string TexturesV6ProbeInstalled => _r.GetString("Textures_V6ProbeInstalled");
        public static string TexturesV6EffectFailed(string file, string error) =>
            string.Format(_r.GetString("Textures_V6EffectFailed"), file, error);
        public static string TexturesScreenAlreadySquashed => _r.GetString("Textures_ScreenAlreadySquashed");
        public static string TexturesOptionNeeded(string group, string option) =>
            string.Format(_r.GetString("Textures_OptionNeeded"), group, option);
        public static string TexturesLaptopFeedOff => _r.GetString("Textures_LaptopFeedOff");
        public static string TexturesLaptopFeedFailed(string file, string error) =>
            string.Format(_r.GetString("Textures_LaptopFeedFailed"), file, error);
        public static string TexturesYourAnimation(int frames) =>
            string.Format(_r.GetString("Textures_YourAnimation"), frames);
        public static string TexturesAuthorAnimation(int frames) =>
            string.Format(_r.GetString("Textures_AuthorAnimation"), frames);
        public static string TexturesAnimationOrphaned => _r.GetString("Textures_AnimOrphaned");
        public static string TexturesAnimationInterrupted => _r.GetString("Textures_AnimInterrupted");
        public static string TexturesAnimationUnsupported(string reason) =>
            string.Format(_r.GetString("Textures_AnimUnsupported"), reason);
        public static string TexturesAnimationScanFailed(string error) =>
            string.Format(_r.GetString("Textures_AnimScanFailed"), error);
        public static string TexturesEncodingFrame(int frame, int count) =>
            string.Format(_r.GetString("Textures_EncodingFrame"), frame, count);
        public static string Textures_ConfirmRestoreAnimation => _r.GetString("Textures_ConfirmRestoreAnimation");
        public static string Textures_ConfirmRestoreLaptopAnimation => _r.GetString("Textures_ConfirmRestoreLaptopAnimation");
        public static string Textures_ConfirmRestoreAllAnimations => _r.GetString("Textures_ConfirmRestoreAllAnimations");
        public static string TexturesAnimationLaptopStill => _r.GetString("Textures_AnimLaptopStill");

        /// <summary>True for the sentence the core writes when one animation could not be kept beside the other.</summary>
        public static bool IsLayerNotKept(string text)
        {
            var parts = _r.GetString("Anim_LayerNotKept").Split("{0}");
            return parts.Length == 2 && text.StartsWith(parts[0], StringComparison.Ordinal) && text.EndsWith(parts[1], StringComparison.Ordinal);
        }

        /// <summary>The sentence for a message from the animation core.</summary>
        public static string TexturesAnimationMessage(Utils.AnimationMessage message, string arg) =>
            message == Utils.AnimationMessage.Orphaned
                ? TexturesAnimationOrphaned
                : string.Format(_r.GetString("Anim_" + message), arg);
        // ─── Blend ───
        public static string Menu_AddToBlend => _r.GetString("Menu_AddToBlend");
        public static string BlendPane_Close => _r.GetString("BlendPane_Close");
        public static string BlendQueue_FilterCompatible => _r.GetString("BlendQueue_FilterCompatible");
        public static string BlendQueueFilterCompatibleHint(int percent) => string.Format(_r.GetString("BlendQueue_FilterCompatibleHint"), percent);
        public static string BlendQueue_FilterCompatibleBlocked => _r.GetString("BlendQueue_FilterCompatibleBlocked");
        public static string BlendQueue_MoveUp => _r.GetString("BlendQueue_MoveUp");
        public static string BlendQueue_MoveDown => _r.GetString("BlendQueue_MoveDown");
        public static string BlendQueue_Remove => _r.GetString("BlendQueue_Remove");
        public static string BlendQueue_ListName => _r.GetString("BlendQueue_ListName");
        public static string BlendQueue_FileMissing => _r.GetString("BlendQueue_FileMissing");
        public static string Blend_AlreadyQueued => _r.GetString("Blend_AlreadyQueued");
        public static string BlendFilterNoStats(string song) => string.Format(_r.GetString("Blend_FilterNoStats"), song);
        public static string Blend_QueueClearedModChanged => _r.GetString("Blend_QueueClearedModChanged");
        public static string BlendBars(int bars) => string.Format(_r.GetString("Blend_Bars"), bars);
        public static string BlendTrackEntry(int n, string name) => string.Format(_r.GetString("Blend_TrackEntry"), n, name);
        public static string BlendTrackStats(string bpm, string key) => string.Format(_r.GetString("Blend_TrackStats"), bpm, key);
        public static string BlendEstimatedLength(string length) => string.Format(_r.GetString("Blend_EstimatedLength"), length);
        public static string BlendTooLong(string length) => string.Format(_r.GetString("Blend_TooLong"), length);
        public static string Blend_NameEmpty => _r.GetString("Blend_NameEmpty");
        public static string BlendNameInvalid(string chars) => string.Format(_r.GetString("Blend_NameInvalid"), chars);
        public static string Blend_NameTrailingDot => _r.GetString("Blend_NameTrailingDot");
        public static string BlendNameTooLong(int max) => string.Format(_r.GetString("Blend_NameTooLong"), max);
        public static string BlendNameTaken(string name) => string.Format(_r.GetString("Blend_NameTaken"), name);
        public static string ProgBlendPreparing(int done, int total) => string.Format(_r.GetString("Prog_BlendPreparing"), done, total);
        public static string ProgBlendAnalysing(int done, int total) => string.Format(_r.GetString("Prog_BlendAnalysing"), done, total);
        public static string Prog_BlendRendering => _r.GetString("Prog_BlendRendering");
        public static string Prog_BlendSaving => _r.GetString("Prog_BlendSaving");
        public static string Dlg_BlendComplete_Title => _r.GetString("Dlg_BlendComplete_Title");
        public static string BlendComplete(string song, string playlist) => string.Format(_r.GetString("Blend_Complete"), song, playlist);
        public static string BlendTransitionLine(string from, string to, string how) => string.Format(_r.GetString("Blend_TransitionLine"), from, to, how);
        public static string BlendDrumsFirst(string reason) => string.Format(_r.GetString("Blend_DrumsFirst"), reason);
        public static string BlendDrumsFirst_Tip => _r.GetString("BlendDrumsFirst_Tip");
        public static string Blend_SkippedHeader => _r.GetString("Blend_SkippedHeader");
        public static string Blend_Cancelled => _r.GetString("Blend_Cancelled");
        public static string Blend_WaitSaving => _r.GetString("Blend_WaitSaving");
        public static string BlendSavedHidden(string song) => string.Format(_r.GetString("Blend_SavedHidden"), song);
        public static string ErrorBlend(string error) => string.Format(_r.GetString("Error_Blend"), error);

        // Load Queue (Cue-cumber)
        public static string CueQueueEntry(string name, int count, string date) => string.Format(_r.GetString("CueQueue_Entry"), name, count, date);
        public static string CueQueueFound(int found, int total) => string.Format(_r.GetString("CueQueue_Found"), found, total);
        public static string CueQueue_NameEmpty => _r.GetString("CueQueue_NameEmpty");
        public static string CueQueueNameInvalid(string chars) => string.Format(_r.GetString("CueQueue_NameInvalid"), chars);
        public static string CueQueueNameTaken(string name) => string.Format(_r.GetString("CueQueue_NameTaken"), name);
        public static string Dlg_CueQueue_Title => _r.GetString("Dlg_CueQueue_Title");
        public static string CueQueueNoQueues(string path) => string.Format(_r.GetString("CueQueue_NoQueues"), path);
        public static string CueQueueReadFailed(string path, string error) => string.Format(_r.GetString("CueQueue_ReadFailed"), path, error);
        public static string CueQueueNoneFound(string queue) => string.Format(_r.GetString("CueQueue_NoneFound"), queue);
        public static string CueQueueNoneCopied(string name) => string.Format(_r.GetString("CueQueue_NoneCopied"), name);
        public static string CueQueueCreated(string name, int added, int total) => string.Format(_r.GetString("CueQueue_Created"), name, added, total);
        public static string CueQueue_SkippedHeader => _r.GetString("CueQueue_SkippedHeader");
        public static string CueQueueSkipOtherMod(string mod) => string.Format(_r.GetString("CueQueue_SkipOtherMod"), mod);
        public static string CueQueue_SkipNotFound => _r.GetString("CueQueue_SkipNotFound");
        public static string CueQueue_SkipNoAudio => _r.GetString("CueQueue_SkipNoAudio");
        public static string CueQueue_SkipRepeat => _r.GetString("CueQueue_SkipRepeat");
        public static string CueQueueSkipCopyFailed(string error) => string.Format(_r.GetString("CueQueue_SkipCopyFailed"), error);
        public static string Prog_CueQueueCopying => _r.GetString("Prog_CueQueueCopying");
        public static string CueQueue_WaitSaving => _r.GetString("CueQueue_WaitSaving");
        public static string ErrorCueQueue(string error) => string.Format(_r.GetString("Error_CueQueue"), error);

        // Blend it
        public static string Menu_BlendIt => _r.GetString("Menu_BlendIt");
        public static string Dlg_BlendIt_Title => _r.GetString("Dlg_BlendIt_Title");
        public static string BlendItConfirm(int songs, string playlist, int size, int mixes, string target) => string.Format(_r.GetString("BlendIt_Confirm"), songs, playlist, size, mixes, target);
        public static string ProgBlendIt(int k, int m, string phase) => string.Format(_r.GetString("Prog_BlendIt"), k, m, phase);
        public static string BlendItDone(int saved, int total, string target) => string.Format(_r.GetString("BlendIt_Done"), saved, total, target);
        public static string BlendIt_FailedHeader => _r.GetString("BlendIt_FailedHeader");
        public static string BlendItGroupLine(string group, string reason) => string.Format(_r.GetString("BlendIt_GroupLine"), group, reason);
        public static string BlendItCancelled(int saved, int total) => string.Format(_r.GetString("BlendIt_Cancelled"), saved, total);
        public static string BlendIt_Busy => _r.GetString("BlendIt_Busy");
        public static string BlendIt_NoneSaved => _r.GetString("BlendIt_NoneSaved");
        public static string BlendItTargetTaken(string name) => string.Format(_r.GetString("BlendIt_TargetTaken"), name);
        public static string BlendItTooFew(string playlist) => string.Format(_r.GetString("BlendIt_TooFew"), playlist);
        public static string Blend_NotEnoughSongs => _r.GetString("Blend_NotEnoughSongs");
        public static string BlendNoDiskSpace(string needed) => string.Format(_r.GetString("Blend_NoDiskSpace"), needed);
        public static string Blend_BlendsNotPlaylist => _r.GetString("Blend_BlendsNotPlaylist");
        public static string Blend_SkipOutsideMod => _r.GetString("Blend_SkipOutsideMod");
        public static string Blend_SkipTooShort => _r.GetString("Blend_SkipTooShort");
        public static string BlendLongPause(string songs) => string.Format(_r.GetString("Blend_LongPause"), songs);
        public static string Blend_SkipSilent => _r.GetString("Blend_SkipSilent");
        public static string BlendTrackTooShort(string song) => string.Format(_r.GetString("Blend_TrackTooShort"), song);

        /// <summary>The transition's wording, with the bar-phase note added when another reason took the slot.</summary>
        public static string BlendReason(Utils.Blend.TransitionReason reason, int bars, bool barPhaseUncertain, Utils.Blend.TransitionMode mode)
        {
            string text = BlendReasonText(reason, bars, mode);
            return barPhaseUncertain && reason != Utils.Blend.TransitionReason.BarPhaseUncertain
                ? string.Format(_r.GetString("Blend_BarPhaseNote"), text) : text;
        }

        private static string BlendReasonText(Utils.Blend.TransitionReason reason, int bars, Utils.Blend.TransitionMode mode) => reason switch
        {
            Utils.Blend.TransitionReason.Matched => string.Format(_r.GetString("Blend_Reason_Matched"), bars),
            Utils.Blend.TransitionReason.KeyClashShortened => string.Format(_r.GetString("Blend_Reason_KeyClash"), bars),
            Utils.Blend.TransitionReason.BarPhaseUncertain => string.Format(_r.GetString("Blend_Reason_BarPhase"), bars),
            Utils.Blend.TransitionReason.TempoTooFar => _r.GetString("Blend_Reason_TempoFar"),
            Utils.Blend.TransitionReason.BeatUnclear => _r.GetString("Blend_Reason_BeatUnclear"),
            Utils.Blend.TransitionReason.TooShort => _r.GetString(mode == Utils.Blend.TransitionMode.Cut ? "Blend_Reason_CutTooShort" : "Blend_Reason_TooShort"),
            _ => _r.GetString("Blend_Reason_BeatMatchOff"),
        };
    }
}
