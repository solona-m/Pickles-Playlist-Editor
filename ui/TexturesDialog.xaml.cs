using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Pickles_Playlist_Editor.Utils;
using Pickles_Playlist_Editor.Utils.Tex;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace Pickles_Playlist_Editor
{
    /// <summary>
    /// Putting your own pictures on the DJ table and the laptop screen.
    ///
    /// A separate dialog rather than a page of Settings for the reason the dances dialog is one: it
    /// edits the VFX mod, not the music mod the rest of the app writes to, and that is worth stating
    /// on screen rather than leaving to be inferred.
    ///
    /// The important promise this surface makes is that nothing is written until Apply. Choosing a
    /// picture composites it and shows the real, compressed result in the preview; only Apply and
    /// Restore touch the mod. WinUI allows one ContentDialog at a time, so confirmations here are
    /// Win32 message boxes, as they are everywhere else in this app.
    /// </summary>
    public sealed partial class TexturesDialog : ContentDialog
    {
        /// <summary>One surface on screen: its controls, what it shows now, and what is pending.</summary>
        private sealed class Card
        {
            public required string Key { get; init; }
            public required Image Preview { get; init; }
            public required TextBlock State { get; init; }
            public required ComboBox Fit { get; init; }
            public required Button Choose { get; init; }
            public required Button Restore { get; init; }

            public DjTextureTarget? Target { get; set; }

            /// <summary>Why this surface is not editable in the chosen mod, when it is not.</summary>
            public string? Problem { get; set; }

            /// <summary>The picture the user chose, at its own size, before any fitting.</summary>
            public BgraImage? Picked { get; set; }

            public string PickedName { get; set; } = string.Empty;

            /// <summary>The chosen GIF's frames and timing, when it is an animation.</summary>
            public LoadedPicture? PickedAnimation { get; set; }

            /// <summary>Why the chosen picture was taken as a still, when that needs saying.</summary>
            public string? PickedNote { get; set; }

            public bool HasPending => Picked != null;

            /// <summary>V6 laptop only: this app has the animated feed over the laptop switched off.</summary>
            public bool FeedOff { get; set; }

            /// <summary>V6 laptop and big screen: this app's animation is on at least one effect.</summary>
            public bool Animated { get; set; }

            // Table and laptop cards, set only by RescanTableAsync: the last scan of the effect they share.
            public DjTableAnimationSite? Site { get; set; }
            public AnimationStatus? Animation { get; set; }
            public TableCardView? View { get; set; }
            public string? ScanError { get; set; }

            public FramePlayer? Player { get; set; }
        }

        private readonly Dictionary<string, Card> _cards = new(StringComparer.OrdinalIgnoreCase);
        private List<DjTextureModCandidate> _candidates = new();
        private string _modFolder = string.Empty;

        // All of a V6 animation's frames together, before they are fitted to the atlas cells.
        private const long V6FramePixelBudget = 16_777_216;
        private BoothStatus? _booth;

        /// <summary>True while a composite or a write is in flight, so a second click cannot start one.</summary>
        private bool _busy;

        /// <summary>
        /// False until the constructor has finished wiring everything up.
        ///
        /// Guards the SelectionChanged handlers. A control that raises one while the XAML is still
        /// being parsed reaches handlers whose other controls do not exist yet, and WinUI reports the
        /// resulting null reference only as "XAML parsing failed" with no inner detail at all.
        /// </summary>
        private bool _ready;

        /// <summary>Set once the dialog has closed, so a late redraw never starts playback.</summary>
        private bool _closed;

        public TexturesDialog()
        {
            this.InitializeComponent();

            _cards["table"] = new Card
            {
                Key = "table",
                Preview = TablePreview,
                State = TableState,
                Fit = TableFit,
                Choose = TableChoose,
                Restore = TableRestore,
            };
            _cards["laptop"] = new Card
            {
                Key = "laptop",
                Preview = LaptopPreview,
                State = LaptopState,
                Fit = LaptopFit,
                Choose = LaptopChoose,
                Restore = LaptopRestore,
            };
            _cards["lidlogo"] = new Card
            {
                Key = "lidlogo",
                Preview = LidPreview,
                State = LidState,
                Fit = LidFit,
                Choose = LidChoose,
                Restore = LidRestore,
            };
            _cards["screen"] = new Card
            {
                Key = "screen",
                Preview = ScreenPreview,
                State = ScreenState,
                Fit = ScreenFit,
                Choose = ScreenChoose,
                Restore = ScreenRestore,
            };
            _cards["v6laptop"] = new Card
            {
                Key = "v6laptop",
                Preview = V6LaptopPreview,
                State = V6LaptopState,
                Fit = V6LaptopFit,
                Choose = V6LaptopChoose,
                Restore = V6LaptopRestore,
            };

            PrimaryButtonText = AppStrings.Textures_Apply;
            IsPrimaryButtonEnabled = false;

            foreach (var card in _cards.Values)
            {
                card.Fit.SelectedIndex = 0;   // Fill
                card.Player = new FramePlayer(card.Preview);
            }
            AnimationText.Format = AppStrings.TexturesAnimationMessage;
            Closed += (_, _) =>
            {
                _closed = true;
                foreach (var card in _cards.Values) card.Player?.Stop();
            };
            _ready = true;

            LoadMod();
        }

        // ---- choosing the mod --------------------------------------------------------------------

        private void LoadMod()
        {
            string penumbra = Settings.PenumbraLocation ?? string.Empty;
            string? folder = DjModMemory.PicturesOpening(penumbra, Settings.DjMods);
            if (folder == null)
            {
                ShowPicker();
                return;
            }

            Start(() => UseModAsync(folder, picked: false), "Loading the table pictures");
        }

        /// <summary>
        /// Points the dialog at a mod and draws both cards from it.
        ///
        /// The reads are off the UI thread because they are not small: the laptop atlas is 22 MB, and
        /// working out whether it is still the file this app wrote means hashing all of it. Done
        /// inline, opening the dialog froze the window for as long as that took.
        /// </summary>
        private async Task UseModAsync(string folder, bool picked)
        {
            if (_busy) return;

            string penumbra = Settings.PenumbraLocation ?? string.Empty;
            string root = Path.Combine(penumbra, folder);

            // Busy for the whole load, not just the scan. This is the slowest thing the dialog does
            // — deciding whether a surface is still the file we wrote means hashing 22 MB, and then
            // both previews are read and decoded — and the cards become visible partway through. A
            // click on the finished card while the other was still loading used to interleave with
            // this method's own enable and disable writes.
            SetBusy(true);
            try
            {
                List<DjTextureTarget> targets;
                List<DjTextureProblem> problems;
                string displayName;
                BoothStatus? booth;
                try
                {
                    (targets, problems, displayName, booth) = await Task.Run(() =>
                    {
                        // Pointing somewhere new: any cached baseline belongs to the old mod.
                        DjTextures.Forget();
                        var found = DjTextures.Locate(root, folder, out var reasons);
                        var v6Laptop = found.FirstOrDefault(t => t.Surface.Key == "v6laptop");
                        var v6 = v6Laptop ?? found.FirstOrDefault(t => t.Surface.V6);
                        var booth = v6 != null ? DjBoothEffects.Status(v6) : null;
                        if (v6Laptop == null && DjLaptopFeed.HasState(folder))
                            Logger.LogWarn("{Mod} has the laptop feed switched off but no V6 laptop to restore it from.", folder);
                        return (found, reasons, PenumbraOptions.DisplayName(root), booth);
                    });
                }
                catch (Exception ex)
                {
                    Logger.LogWarn("Reading textures from {Mod} failed: {Error}", folder, ex.Message);
                    SetBusy(false);
                    // In the header: ShowPicker rewrites the status line straight away.
                    ModText.Text = ex.Message;
                    ShowPicker();
                    return;
                }

                if (targets.Count == 0)
                {
                    // Not an error on its own: most VFX mods are not this one. The picker says so.
                    SetBusy(false);
                    ModText.Text = AppStrings.TextureModNoPictures(displayName);
                    ShowPicker();
                    return;
                }

                ScreenSquashHint.Visibility = Visibility.Collapsed;
                ScreenSquashHint.Text = string.Empty;
                ScreenOptionNote.Visibility = Visibility.Collapsed;
                ScreenOptionNote.Text = string.Empty;

                _modFolder = folder;
                DjModMemory.PicturesLoaded(Settings.DjMods, folder, picked, targets.Count);
                ModText.Text = displayName;
                PickerSection.Visibility = Visibility.Collapsed;
                CardsSection.Visibility = Visibility.Visible;
                StatusText.Text = string.Empty;

                foreach (var card in _cards.Values)
                {
                    card.Target = targets.FirstOrDefault(t =>
                        string.Equals(t.Surface.Key, card.Key, StringComparison.OrdinalIgnoreCase));
                    card.Problem = card.Target != null ? null
                        : problems.FirstOrDefault(p =>
                            string.Equals(p.Surface.Key, card.Key, StringComparison.OrdinalIgnoreCase))?.Reason
                          ?? AppStrings.Textures_NotInThisMod;
                    card.Picked = null;
                    card.PickedName = string.Empty;
                    card.PickedAnimation = null;
                    card.FeedOff = false;
                    card.Animated = false;
                }
                _booth = booth;
                ApplyBooth(booth);
                V6Section.Visibility = DjTextureScan.ShowsV6Booth(targets, problems) ? Visibility.Visible : Visibility.Collapsed;
                // The big screen only shows while the option that maps it is on, and the app cannot switch it.
                if (_cards["screen"].Target?.RequiredOption is { } required)
                {
                    ScreenOptionNote.Text = AppStrings.TexturesOptionNeeded(required.Group, required.Option);
                    ScreenOptionNote.Visibility = Visibility.Visible;
                }
                // The other cards first: the table and laptop wait on a scan of every effect file.
                foreach (var card in _cards.Values.Where(c => c.Key is not ("table" or "laptop"))) await RefreshCardAsync(card);
                // The laptop is animated through the table's effect files, so both scan together.
                await RescanTableAsync(_cards["table"]);
                foreach (var card in _cards.Values.Where(c => c.Key is "table" or "laptop")) await RefreshCardAsync(card);
            }
            finally
            {
                // In a finally so a failure drawing a card cannot leave the dialog permanently busy.
                SetBusy(false);
            }
        }

        /// <summary>
        /// Goes back to choosing a mod, abandoning anything picked for the one on screen.
        ///
        /// Clearing the pending pictures is the point, not tidiness. The Apply button lives in the
        /// dialog footer and stays visible while the picker is up, so leaving a choice pending here
        /// would leave an enabled Apply pointing at the mod the user has just navigated away from —
        /// one click from writing to a mod they are no longer looking at.
        /// </summary>
        private void ShowPicker()
        {
            foreach (var card in _cards.Values)
            {
                card.Picked = null;
                card.PickedName = string.Empty;
                card.PickedAnimation = null;
                card.FeedOff = false;
                card.Animated = false;
                card.Player?.Stop();
            }
            UpdateApplyButton();

            CardsSection.Visibility = Visibility.Collapsed;
            PickerSection.Visibility = Visibility.Visible;
            StatusText.Text = AppStrings.Textures_ScanRunning;

            string penumbra = Settings.PenumbraLocation ?? string.Empty;
            string preferred = DjModMemory.PicturesPreferred(Settings.DjMods);

            _ = Task.Run(() =>
            {
                List<DjTextureModCandidate> found;
                try
                {
                    found = DjTextures.FindCandidates(penumbra, preferred);
                }
                catch (Exception ex)
                {
                    Logger.LogWarn("Texture mod scan failed: {Error}", ex.Message);
                    found = new List<DjTextureModCandidate>();
                }

                DispatcherQueue.TryEnqueue(() =>
                {
                    _candidates = found;
                    CandidateList.Items.Clear();
                    foreach (var candidate in found)
                        CandidateList.Items.Add(
                            AppStrings.TextureModCandidate(candidate.Name, candidate.SurfaceCount));

                    StatusText.Text = found.Count == 0
                        ? AppStrings.Textures_NoModsFound
                        : AppStrings.TextureModsFound(found.Count);
                });
            });
        }

        private void CandidateList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_ready || _busy) return;
            int at = CandidateList.SelectedIndex;
            if (at < 0 || at >= _candidates.Count) return;

            // Remembered as PicturesModName once it loads, never as DanceModName.
            Start(() => UseModAsync(_candidates[at].Folder, picked: true), "Loading the table pictures");
        }

        private void ChangeModButton_Click(object sender, RoutedEventArgs e)
        {
            if (!_busy) ShowPicker();
        }

        // ---- picking a picture -------------------------------------------------------------------

        private void Choose_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || sender is not FrameworkElement { Tag: string key }) return;
            if (!_cards.TryGetValue(key, out var card) || card.Target == null || !CanChoose(card)) return;

            using var dialog = new System.Windows.Forms.OpenFileDialog
            {
                Title = AppStrings.Textures_PickTitle,
                Filter = PictureLoader.PickerFilter,
                CheckFileExists = true,
                Multiselect = false,
            };

            if (dialog.ShowDialog(new Win32Window(OwnerWindow())) != System.Windows.Forms.DialogResult.OK)
                return;

            Start(() => TakePictureAsync(card, dialog.FileName), "Reading the chosen picture");
        }

        private void Preview_DragOver(object sender, DragEventArgs e)
        {
            if (_busy || sender is not FrameworkElement { Tag: string key }) return;
            if (!_cards.TryGetValue(key, out var card) || card.Target == null || !CanChoose(card)) return;
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;

            e.AcceptedOperation = DataPackageOperation.Copy;

            // Absent for some drag sources, and reaching through it unchecked turns a drag from one
            // of them into a crash rather than a drop that simply has no caption.
            if (e.DragUIOverride != null) e.DragUIOverride.Caption = AppStrings.Textures_DropCaption;
        }

        private async void Preview_Drop(object sender, DragEventArgs e)
        {
            if (_busy || sender is not FrameworkElement { Tag: string key }) return;
            if (!_cards.TryGetValue(key, out var card) || card.Target == null || !CanChoose(card)) return;

            try
            {
                if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;

                var items = await e.DataView.GetStorageItemsAsync();
                var dropped = items.FirstOrDefault();
                if (dropped == null) return;

                // DragOver already showed the copy cursor, so saying nothing here reads as the drop
                // having silently failed. A folder is the common way to land in this branch.
                if (dropped is not StorageFile file)
                {
                    StatusText.Text = AppStrings.TexturesUnreadable(dropped.Name);
                    return;
                }

                await TakePictureAsync(card, file.Path);
            }
            catch (Exception ex)
            {
                Logger.LogWarn("Dropping a picture failed: {Error}", ex.Message);
                StatusText.Text = ex.Message;
            }
        }

        /// <summary>Loads the picture, then shows what it would look like on the surface.</summary>
        private async Task TakePictureAsync(Card card, string path)
        {
            try
            {
                bool table = card.Key == "table", laptop = card.Key == "laptop";
                bool v6 = card.Target?.Surface.V6 == true;
                bool animate = (table || laptop) && card.View?.AnimationAllowed == true || v6;
                int capacity = card.Site is not { } site ? 0 : laptop ? site.LaptopCapacity : site.Capacity;
                int maxFrames = v6 ? V6Shape(card).MaxFrames : capacity > 0 ? capacity : FramePlan.MaxFrames;
                long budget = v6 ? V6FramePixelBudget : long.MaxValue;

                // Decoding a long GIF composites every frame, so it stays off the UI thread.
                LoadedPicture? loaded;
                SetBusy(true);
                StatusText.Text = AppStrings.Textures_Composing;
                try
                {
                    loaded = await Task.Run(() => PictureLoader.LoadAsync(path, animate, maxFrames, null, budget));
                }
                finally
                {
                    SetBusy(false);
                }
                StatusText.Text = string.Empty;
                if (loaded == null)
                {
                    StatusText.Text = AppStrings.TexturesUnreadable(Path.GetFileName(path));
                    return;
                }

                card.Picked = loaded.Still;
                card.PickedName = Path.GetFileName(path);
                card.PickedAnimation = loaded.Frames != null ? loaded : null;
                card.PickedNote = loaded.Note switch
                {
                    PictureNote.TooLarge => AppStrings.TexturesAnimationTooLarge,
                    PictureNote.Capped when loaded.Frames == null => AppStrings.TexturesAnimationCapped(1, loaded.SourceFrameCount),
                    PictureNote.TableOnly when table && card.Animation?.Reason is { } reason =>
                        AppStrings.TexturesAnimationUnsupported(reason),
                    PictureNote.TableOnly when table && card.View?.StateKey == TableText.ScanFailed =>
                        AppStrings.TexturesAnimationScanFailed(card.ScanError ?? string.Empty),
                    PictureNote.TableOnly when laptop && card.Site != null => AppStrings.TexturesAnimationLaptopStill,
                    PictureNote.TableOnly => AppStrings.TexturesAnimationTableOnly,
                    _ => null,
                };
                UpdateSquashHint(card);
                await RefreshPreviewAsync(card);
                UpdateApplyButton();
            }
            catch (Exception ex)
            {
                Logger.LogWarn("Reading '{File}' failed: {Error}", path, ex.Message);
                StatusText.Text = AppStrings.TexturesUnreadable(Path.GetFileName(path));
            }
        }

        private async void Fit_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_ready || sender is not FrameworkElement { Tag: string key }) return;
            if (!_cards.TryGetValue(key, out var card) || !card.HasPending) return;

            UpdateSquashHint(card);
            await RefreshPreviewAsync(card);
        }

        // ---- previewing and applying ---------------------------------------------------------------

        /// <summary>
        /// Shows the pending picture as the game would draw it.
        ///
        /// The composite runs off the UI thread because it is a real paste into a real texture — the
        /// laptop atlas is 22 MB — and it is the compressed result that goes on screen rather than
        /// the picture as chosen. A photograph that turns to mush at panel size should look like mush
        /// here, before it reaches the game.
        /// </summary>
        private async Task RefreshPreviewAsync(Card card)
        {
            if (card.Target is not { } target || card.Picked is not { } picture) return;
            if (target.Surface.V6 && card.PickedAnimation is { Frames: { } v6Frames, Timeline: { } v6Timeline } v6Animation)
            {
                await RefreshV6AnimationPreviewAsync(card, target, v6Animation, v6Frames, v6Timeline);
                return;
            }
            if (card.PickedAnimation is { Frames: { } frames, Timeline: { } timeline } animation && card.Site is { } site)
            {
                await RefreshAnimationPreviewAsync(card, target, site, animation, frames, timeline);
                return;
            }

            card.Player?.Stop();
            var fit = SelectedFit(card);
            SetBusy(true);
            StatusText.Text = AppStrings.Textures_Composing;

            BgraImage? preview;
            string error;
            try
            {
                (preview, error) = await Task.Run(() =>
                {
                    var result = DjTextures.Preview(target, picture, fit, out string message);
                    return (result, message);
                });
            }
            finally
            {
                // In a finally throughout this dialog: a throw that skipped the release would leave
                // every control greyed out for the rest of the visit with no way back.
                SetBusy(false);
            }

            if (preview == null)
            {
                card.Picked = null;
                await RefreshCardAsync(card);
                StatusText.Text = error;
                UpdateApplyButton();
                return;
            }

            StatusText.Text = string.Empty;
            card.Preview.Source = ToBitmap(preview);
            // SetBusy ran above with Picked already set, so Restore has picked up its second
            // job: with a picture pending but unwritten, that button cancels the choice rather
            // than undoing anything on disk.
            var effect = target.Surface.DescribeFit(picture.Width, picture.Height, fit);
            card.State.Text = AppStrings.TexturesPending(card.PickedName)
                + "\n" + AppStrings.TexturesFitEffect(effect)
                + (card.PickedNote is { } note ? "\n" + note : string.Empty);
        }

        /// <summary>Plays the pending animation as the game will draw it: every frame through the real encode.</summary>
        private async Task RefreshAnimationPreviewAsync(Card card, DjTextureTarget target, DjTableAnimationSite site,
            LoadedPicture animation, IReadOnlyList<BgraImage> frames, FrameTimeline timeline)
        {
            var fit = SelectedFit(card);
            SetBusy(true);
            StatusText.Text = AppStrings.Textures_Composing;

            bool laptop = card.Key == "laptop";
            List<BgraImage>? previews;
            AnimationSummary? summary;
            string? refusal;
            try
            {
                // The summary plans the overlay, so it stays off the UI thread too. The laptop has no
                // full-atlas route: a laptop the overlay refuses takes the first frame as a still.
                (previews, summary, refusal) = await Task.Run<(List<BgraImage>?, AnimationSummary?, string?)>(() =>
                {
                    byte[] atlas = File.ReadAllBytes(target.FullPath);
                    if (laptop)
                    {
                        string why = string.Empty;
                        try { if (AnimationLayers.PlanLaptop(site, atlas, out why) == null) return (null, null, why); }
                        catch (Exception ex) { return (null, null, "exception: " + ex.Message); }
                    }
                    return (DjTableAnimationCore.PreviewFrames(atlas, target.Surface, frames, fit),
                        DjTableAnimationCore.Summarise(site, frames.Count, timeline, animation.Thinned,
                            laptop ? AnimatedSurface.Laptop : AnimatedSurface.Table), null);
                });
            }
            finally
            {
                SetBusy(false);
            }

            if (previews == null || summary == null)
            {
                Logger.LogInfo("Laptop frames: first frame as a still ({Reason}).", refusal ?? string.Empty);
                card.PickedAnimation = null;
                card.PickedNote = AppStrings.TexturesAnimationLaptopStill;
                await RefreshPreviewAsync(card);
                return;
            }

            StatusText.Text = string.Empty;
            var effect = target.Surface.DescribeFit(frames[0].Width, frames[0].Height, fit);
            string text = AppStrings.TexturesAnimationPending(card.PickedName, summary.Frames, summary.Seconds,
                    (summary.AddedBytes + 524288) / 1048576)
                + (summary.CapNote ? "\n" + AppStrings.TexturesAnimationCapped(frames.Count, animation.SourceFrameCount) : string.Empty)
                + (animation.Trimmed ? "\n" + AppStrings.TexturesAnimationTrimmed(PictureLoader.MaxClipSeconds) : string.Empty)
                + "\n" + AppStrings.TexturesFitEffect(effect);
            PlayCard(card, previews, timeline, text);
        }

        private static AtlasShape V6Shape(Card card) => card.Key == "screen" ? AtlasGrids.Screen : AtlasGrids.Laptop;

        /// <summary>Plays a V6 animation as the game will draw it: every cell read back from the real atlas.</summary>
        private async Task RefreshV6AnimationPreviewAsync(Card card, DjTextureTarget target, LoadedPicture animation,
            IReadOnlyList<BgraImage> frames, FrameTimeline timeline)
        {
            var fit = SelectedFit(card);
            var shape = V6Shape(card);
            SetBusy(true);
            StatusText.Text = AppStrings.Textures_Composing;

            List<BgraImage>? previews;
            long bytes;
            string why;
            try
            {
                (previews, bytes, why) = await Task.Run<(List<BgraImage>?, long, string)>(() =>
                {
                    try
                    {
                        var grid = AtlasGrids.For(shape, frames.Count);
                        if (grid == null) return (null, 0, $"{frames.Count} frames do not fit the atlas.");
                        var cells = TexAtlas.FitCells(frames, grid, fit);
                        byte[]? atlas = TexAtlas.Build(File.ReadAllBytes(target.FullPath), grid, cells, out string error);
                        if (atlas == null) return (null, 0, error);
                        var shown = new List<BgraImage>();
                        for (int k = 0; k < cells.Count; k++)
                            shown.Add(TexAtlas.ReadCell(atlas, grid, k, out error) ?? throw new InvalidDataException(error));
                        return (shown, atlas.Length, string.Empty);
                    }
                    catch (Exception ex)
                    {
                        return (null, 0, ex.Message);
                    }
                });
            }
            finally
            {
                SetBusy(false);
            }

            if (previews == null)
            {
                Logger.LogInfo("V6 {Card} frames: first frame as a still ({Reason}).", card.Key, why);
                card.PickedAnimation = null;
                card.PickedNote = card.Key == "screen" ? AppStrings.TexturesAnimationScreenStill : AppStrings.TexturesAnimationLaptopStill;
                await RefreshPreviewAsync(card);
                return;
            }

            StatusText.Text = string.Empty;
            var effect = target.Surface.DescribeFit(frames[0].Width, frames[0].Height, fit);
            string text = AppStrings.TexturesAnimationPending(card.PickedName, frames.Count,
                    timeline.LoopTicks / (double)FramePlan.TicksPerSecond, (bytes + 524288) / 1048576)
                + (animation.Thinned ? "\n" + AppStrings.TexturesAnimationCapped(frames.Count, animation.SourceFrameCount) : string.Empty)
                + (animation.Trimmed ? "\n" + AppStrings.TexturesAnimationTrimmed(PictureLoader.MaxClipSeconds) : string.Empty)
                + "\n" + AppStrings.TexturesFitEffect(effect);
            PlayCard(card, previews, timeline, text);
        }

        private void PrimaryButton_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            // The dialog stays open: applying is not the end of the visit, and closing it would hide
            // the previews that are the only confirmation the right thing was written.
            args.Cancel = true;
            Start(ApplyAsync, "Writing the table pictures");
        }

        private async Task ApplyAsync()
        {
            var pending = _cards.Values.Where(c => c.HasPending && c.Target != null).ToList();
            if (_busy || pending.Count == 0) return;

            SetBusy(true);
            StatusText.Text = AppStrings.Textures_Applying;
            bool boothRead = false;

            try
            {
            var failures = new List<string>();
            var notes = new List<string>();
            var results = new Dictionary<Card, BgraImage?>();
            int written = 0;

            foreach (var card in pending)
            {
                var target = card.Target!;
                var picture = card.Picked!;
                var fit = SelectedFit(card);

                if (card.Key == "table" || card.Key == "laptop" && card.Site != null
                    && (card.PickedAnimation != null || card.View?.StillRoute == StillRoute.PasteThenRestore))
                {
                    // The table and laptop cards rescan after any write attempt and redraw from disk.
                    try
                    {
                        var (ok, warnings, error) = await ApplyTableAsync(card, target, picture, fit);
                        notes.AddRange(warnings);
                        if (!ok)
                        {
                            if (AppStrings.IsLayerNotKept(error)) await OfferRestoreAllAsync(card, error, null);
                            else failures.Add(error);
                            continue;
                        }
                        written++;
                        card.Picked = null;
                        card.PickedName = string.Empty;
                        card.PickedAnimation = null;
                    }
                    finally
                    {
                        await RescanTableAsync(card);
                    }
                    continue;
                }

                var (applied, image, message) = await Task.Run(() =>
                {
                    bool ok = DjTextures.Apply(target, picture, fit, out var result, out string error);
                    return (ok, result, error);
                });

                if (!applied)
                {
                    failures.Add(message);
                    continue;
                }

                written++;
                results[card] = image;
                var animation = card.PickedAnimation;
                card.Picked = null;
                card.PickedName = string.Empty;
                card.PickedAnimation = null;

                // The V6 stages and booths draw an animated feed over this laptop screen.
                if (card.Key == "v6laptop")
                {
                    // The picture is already written: an effect problem is a note, not a failed apply.
                    try
                    {
                        bool hide = true;
                        if (animation is { Frames: { } frames, Timeline: { } timeline })
                        {
                            var booth = await Task.Run(() => DjBoothEffects.SetLaptop(target, LaptopLayerMode.Animated,
                                TexAtlas.FitCells(frames, AtlasGrids.For(AtlasGrids.Laptop, frames.Count)!, fit), timeline));
                            notes.AddRange(booth.Failures.Select(f => AppStrings.TexturesV6EffectFailed(f.File, f.Error)));
                            if (booth.Refusal != null)
                            {
                                Logger.LogInfo("V6 laptop animation refused: {Reason}", booth.Refusal);
                                notes.Add(AppStrings.TexturesAnimationLaptopStill);
                            }
                            else hide = false;
                            if (booth.Written > 0) await RescanTableAsync(_cards["table"]);
                        }
                        if (hide)
                        {
                            var feed = await Task.Run(() => DjLaptopFeed.Hide(target));
                            notes.AddRange(feed.Failures.Select(f => AppStrings.TexturesLaptopFeedFailed(f.File, f.Error)));
                            if (feed.Hidden > 0) notes.Add(AppStrings.TexturesLaptopFeedOff);
                            // The table's effect files were just hashed by its scan; read them again.
                            if (feed.Written > 0) await RescanTableAsync(_cards["table"]);
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.LogWarn("Switching off the laptop feed failed: {Error}", ex.Message);
                        notes.Add(AppStrings.TexturesLaptopFeedFailed(target.Relative, ex.Message));
                    }
                }

                if (card.Key == "screen")
                {
                    try
                    {
                        BoothResult booth;
                        if (animation is { Frames: { } frames, Timeline: { } timeline })
                        {
                            booth = await Task.Run(() => DjBoothEffects.SetScreen(target,
                                TexAtlas.FitCells(frames, AtlasGrids.For(AtlasGrids.Screen, frames.Count)!, fit), timeline));
                            if (booth.Refusal != null)
                            {
                                Logger.LogInfo("V6 screen animation refused: {Reason}", booth.Refusal);
                                var removed = await Task.Run(() => DjBoothEffects.SetScreen(target, null, null));
                                notes.AddRange(removed.Failures.Select(f => AppStrings.TexturesV6EffectFailed(f.File, f.Error)));
                                if (removed.Written > 0) booth = booth with { Written = booth.Written + removed.Written };
                                notes.Add(AppStrings.TexturesAnimationScreenStill);
                            }
                        }
                        else booth = await Task.Run(() => DjBoothEffects.SetScreen(target, null, null));
                        notes.AddRange(booth.Failures.Select(f => AppStrings.TexturesV6EffectFailed(f.File, f.Error)));
                        if (booth.Written > 0) await RescanTableAsync(_cards["table"]);
                    }
                    catch (Exception ex)
                    {
                        Logger.LogWarn("Updating the V6 screen animation failed: {Error}", ex.Message);
                        notes.Add(AppStrings.TexturesV6EffectFailed(target.Relative, ex.Message));
                        // An old animation would otherwise keep covering the still just written.
                        try
                        {
                            var removed = await Task.Run(() => DjBoothEffects.SetScreen(target, null, null));
                            notes.AddRange(removed.Failures.Select(f => AppStrings.TexturesV6EffectFailed(f.File, f.Error)));
                            if (removed.Written > 0) await RescanTableAsync(_cards["table"]);
                        }
                        catch (Exception again) { Logger.LogWarn("Removing the V6 screen animation failed: {Error}", again.Message); }
                    }
                }
            }

            if (pending.Any(c => c.Target?.Surface.V6 == true))
            {
                await ReadBoothAsync();
                boothRead = true;
                if (await Task.Run(() => DjBoothEffects.ProbeInstalledBeside(Settings.PenumbraLocation))) notes.Add(AppStrings.TexturesV6ProbeInstalled);
            }

            if (written > 0) await Task.Run(() => DjTextures.Reload(_modFolder));
            // A laptop still changes what the laptop card offers, so read the shared effect again.
            if (results.Keys.Any(c => c.Key == "laptop")) await RescanTableAsync(_cards["laptop"]);

            // Written cards redraw from what the apply handed back; only the untouched ones are
            // worth a read from disk. A write that somehow could not be read back falls through to
            // the disk path rather than showing a blank card under a successful apply.
            foreach (var card in _cards.Values)
            {
                if (results.TryGetValue(card, out var image) && image != null) ShowCard(card, image, null);
                else await RefreshCardAsync(card);
            }

            // Released only now, so no button is enabled from the scan before this write.
            SetBusy(false);

            if (failures.Count > 0)
                MessageBox(OwnerWindow(), string.Join("\n\n", failures.Concat(notes).Distinct()),
                    AppStrings.Dlg_Textures_Title, 0x00000010); // MB_ICONERROR
            else
                StatusText.Text = string.Join("\n", notes.Distinct().Prepend(AppStrings.TexturesApplied(written)));
            }
            finally
            {
                // Backstop for a throw partway: the cards' Restore follows what is on disk.
                if (!boothRead && pending.Any(c => c.Target?.Surface.V6 == true)) await ReadBoothAsync();
                SetBusy(false);
            }
        }

        /// <summary>The table's or laptop's write, routed by what is on that surface now.</summary>
        private async Task<(bool Ok, IReadOnlyList<string> Warnings, string Error)> ApplyTableAsync(
            Card card, DjTextureTarget target, BgraImage picture, FitMode fit)
        {
            var site = card.Site;
            var animation = card.PickedAnimation;
            bool laptop = card.Key == "laptop";

            if (animation is { Frames: { } frames, Timeline: { } timeline } && site != null)
            {
                var progress = new Progress<int>(k => StatusText.Text = AppStrings.TexturesEncodingFrame(k, frames.Count));
                return await Task.Run(() =>
                {
                    if (laptop)
                    {
                        bool done = DjTableAnimation.ApplyLaptop(site, frames, timeline, fit, progress, out var lw, out string le, out bool fellBack);
                        if (done && fellBack) lw = lw.Append(AppStrings.TexturesAnimationLaptopStill).ToList();
                        return (done, lw, le);
                    }
                    bool ok = DjTableAnimation.Apply(site, frames, timeline, fit, progress, out var w, out string e);
                    return (ok, w, e);
                });
            }

            var route = card.View?.StillRoute ?? StillRoute.Existing;
            if (route == StillRoute.OneFrameAnimation && site != null)
            {
                return await Task.Run(() =>
                {
                    bool ok = DjTableAnimation.Apply(site, new[] { picture }, new FrameTimeline(new[] { 0 }, 1), fit,
                        null, out var w, out string e);
                    return (ok, w, e);
                });
            }

            if (route == StillRoute.PasteThenRestore && site != null)
            {
                return await Task.Run(() =>
                {
                    bool ok = DjTableAnimation.PasteThenRestore(site, laptop ? AnimatedSurface.Laptop : AnimatedSurface.Table,
                        picture, fit, out var w, out string e);
                    return (ok, w, e);
                });
            }

            return await Task.Run(() =>
            {
                bool ok = DjTextures.Apply(target, picture, fit, out _, out string e);
                return (ok, (IReadOnlyList<string>)Array.Empty<string>(), e);
            });
        }

        private async void Restore_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || sender is not FrameworkElement { Tag: string key }) return;
            if (!_cards.TryGetValue(key, out var card) || card.Target is not { } target) return;

            if (card.HasPending)
            {
                // Dropping an unapplied choice is not the same act as undoing a written one, and
                // doing both on one click would throw away work without saying so.
                card.Picked = null;
                card.PickedName = string.Empty;
                card.PickedAnimation = null;
                if (card.Key == "screen") ShowSquashHint(false);
                await RefreshCardAsync(card);
                UpdateApplyButton();
                return;
            }

            if (!CanRestore(card)) return;

            string confirm = AppStrings.Textures_ConfirmRestore;
            if (card.Key == "laptop" && card.Site is { } lapSite && DjTableAnimationCore.HasLayer(lapSite, AnimatedSurface.Laptop))
                confirm = AppStrings.Textures_ConfirmRestoreLaptopAnimation;
            else if (card.Key == "table" && card.View?.StateKey == TableText.ScanFailed)
                confirm = AppStrings.Textures_ConfirmRestoreAnimation;
            else if (card.Key == "table" && card.Site is { } site && DjTableAnimationCore.HasLayer(site, AnimatedSurface.Table))
                // Cleaning up an interrupted run takes the laptop's animation too.
                confirm = !DjTableAnimationCore.IsLive(site) && site.State?.Laptop != null
                    ? AppStrings.Textures_ConfirmRestoreAllAnimations
                    : AppStrings.Textures_ConfirmRestoreAnimation;
            const uint YesNo = 0x00000004 | 0x00000020;  // MB_YESNO | MB_ICONQUESTION
            if (MessageBox(OwnerWindow(), confirm, AppStrings.Dlg_Textures_Title, YesNo) != 6) // IDYES
                return;

            Start(() => RestoreAsync(card, target), "Restoring the shipped picture");
        }

        private async Task RestoreAsync(Card card, DjTextureTarget target)
        {
            SetBusy(true);
            StatusText.Text = AppStrings.Textures_Restoring;

            bool table = card.Key == "table";
            var surface = card.Key == "laptop" ? AnimatedSurface.Laptop : AnimatedSurface.Table;
            bool laptopWasAnimated = _cards["v6laptop"].Animated;
            try
            {
                // After a failed scan there is no site to act on: scan again, and write nothing if that fails too.
                if (table && card.Site == null && card.View?.StateKey == TableText.ScanFailed)
                {
                    await RescanTableAsync(card);
                    if (card.Site == null)
                    {
                        MessageBox(OwnerWindow(), AppStrings.TexturesAnimationScanFailed(card.ScanError ?? string.Empty),
                            AppStrings.Dlg_Textures_Title, 0x00000010);
                        return;
                    }
                }

                var site = card.Key is "table" or "laptop" ? card.Site : null;
                var (ok, error, warnings, feedWritten) = await Task.Run(() =>
                {
                    var notes = new List<string>();
                    string message = string.Empty;
                    bool restored = true;
                    int feedFiles = 0;
                    if (site != null && DjTableAnimationCore.HasLayer(site, surface))
                    {
                        restored = DjTableAnimation.Restore(site, surface, out var w, out message);
                        notes.AddRange(w);
                    }
                    if (restored && target.IsCustomised)
                    {
                        restored = DjTextures.Restore(target, out message);
                        if (restored) DjTextures.Reload(_modFolder);
                    }
                    // The feed comes back even when the picture is no longer ours.
                    if (restored && card.Key == "v6laptop")
                    {
                        try
                        {
                            var feed = DjLaptopFeed.Restore(target);
                            notes.AddRange(feed.Failures.Select(f => laptopWasAnimated
                                ? AppStrings.TexturesV6EffectFailed(f.File, f.Error)
                                : AppStrings.TexturesLaptopFeedFailed(f.File, f.Error)));
                            feedFiles = feed.Written;
                            if (feedFiles > 0) DjTextures.Reload(_modFolder);
                        }
                        catch (Exception ex)
                        {
                            Logger.LogWarn("Putting the laptop feed back failed: {Error}", ex.Message);
                            notes.Add(AppStrings.TexturesLaptopFeedFailed(target.Relative, ex.Message));
                        }
                    }
                    if (restored && card.Key == "screen")
                    {
                        try
                        {
                            var screen = DjBoothEffects.SetScreen(target, null, null);
                            notes.AddRange(screen.Failures.Select(f => AppStrings.TexturesV6EffectFailed(f.File, f.Error)));
                            feedFiles += screen.Written;
                            if (screen.Written > 0) DjTextures.Reload(_modFolder);
                        }
                        catch (Exception ex)
                        {
                            Logger.LogWarn("Removing the V6 screen animation failed: {Error}", ex.Message);
                            notes.Add(AppStrings.TexturesV6EffectFailed(target.Relative, ex.Message));
                        }
                    }
                    return (restored, message, notes, feedFiles);
                });
                if (feedWritten > 0) await RescanTableAsync(_cards["table"]);

                if (ok) StatusText.Text = string.Join("\n", warnings.Prepend(AppStrings.Textures_Restored));
                else if (site != null && AppStrings.IsLayerNotKept(error)) await OfferRestoreAllAsync(card, error, target);
                else MessageBox(OwnerWindow(), string.Join("\n\n", warnings.Prepend(error)), AppStrings.Dlg_Textures_Title, 0x00000010);
            }
            finally
            {
                await RescanTableAsync(card);
                if (card.Target?.Surface.V6 == true) await ReadBoothAsync();
                foreach (var c in _cards.Values.Where(c => c == card || c.Key is "table" or "laptop")) await RefreshCardAsync(c);
                SetBusy(false);
            }
        }

        /// <summary>
        /// The way out when one animation cannot be kept beside the other: remove both, if the user
        /// agrees, then the still of the card that asked.
        /// </summary>
        private async Task OfferRestoreAllAsync(Card card, string error, DjTextureTarget? still)
        {
            const uint YesNo = 0x00000004 | 0x00000030;  // MB_YESNO | MB_ICONWARNING
            if (card.Site is not { } site
                || MessageBox(OwnerWindow(), error + "\n\n" + AppStrings.Textures_ConfirmRestoreAllAnimations, AppStrings.Dlg_Textures_Title, YesNo) != 6)
                return;
            var (ok, message, warnings) = await Task.Run(() =>
            {
                bool done = DjTableAnimation.RestoreAll(site, out var w, out string e);
                if (done && still is { IsCustomised: true })
                {
                    done = DjTextures.Restore(still, out e);
                    if (done) DjTextures.Reload(_modFolder);
                }
                return (done, e, w);
            });
            if (ok) StatusText.Text = string.Join("\n", warnings.Prepend(AppStrings.Textures_Restored));
            else MessageBox(OwnerWindow(), message, AppStrings.Dlg_Textures_Title, 0x00000010);
        }

        // ---- drawing the cards ---------------------------------------------------------------------

        /// <summary>Draws the card from what is actually on the surface right now.</summary>
        private async Task RefreshCardAsync(Card card)
        {
            if (card.Target is not { } target)
            {
                ShowCard(card, null, null);
                return;
            }

            // The table and laptop play back what this app put on them, read from the frame files themselves.
            var layer = card.Site?.State is not { } state ? null
                : card.Key == "laptop" ? AnimationLayers.LaptopOf(state) : AnimationLayers.TableOf(state);
            var layerFrames = card.Site?.State is not { } st ? null : card.Key == "laptop" ? st.Laptop?.Frames : st.Frames;
            if (card.View?.StateKey is TableText.YourAnimation or TableText.YourStill
                && card.Site is { } site && layerFrames is { Count: > 0 })
            {
                var timeline = layer?.Timeline;
                var frameRect = layer?.FrameRect;
                var frames = await Task.Run(() => layerFrames.Select(f =>
                {
                    try
                    {
                        var bytes = File.ReadAllBytes(Path.Combine(site.ModRoot, f.Relative));
                        return DjTableAnimationCore.ReadFrame(bytes, frameRect, target.Surface);
                    }
                    catch
                    {
                        return null;
                    }
                }).ToList());

                if (frames.All(f => f != null))
                {
                    var images = frames.Select(f => f!).ToList();
                    if (card.View.StateKey == TableText.YourAnimation && timeline != null)
                        PlayCard(card, images, timeline, AppStrings.TexturesYourAnimation(images.Count));
                    else
                        ShowCard(card, images[0], null);
                    return;
                }
            }

            var (current, error) = await Task.Run(() =>
            {
                var image = DjTextures.ReadCurrent(target, out string message);
                return (image, message);
            });

            ShowCard(card, current, error);
        }

        /// <summary>
        /// Puts an already-known picture on the card.
        ///
        /// Split out so an apply does not have to read the file it has just written back off disk —
        /// 22 MB for the laptop, and the bytes were in memory a moment earlier.
        /// </summary>
        private void ShowCard(Card card, BgraImage? image, string? error)
        {
            if (card.Target is not { } target)
            {
                if (card.Key == "screen") ShowSquashHint(false);
                card.Preview.Source = null;
                card.State.Text = card.Problem ?? AppStrings.Textures_NotInThisMod;
                card.Choose.IsEnabled = false;
                card.Fit.IsEnabled = false;
                card.Restore.IsEnabled = false;
                return;
            }

            card.Player?.Stop();
            if (card.Key == "screen" && !card.HasPending) ShowSquashHint(false);
            card.Preview.Source = image == null ? null : ToBitmap(image);
            card.State.Text = image == null ? (error ?? string.Empty) : StateText(card, target, _booth);
            EnableCard(card);
        }

        /// <summary>Plays frames on the card, with the same controls a still would have.</summary>
        private void PlayCard(Card card, IReadOnlyList<BgraImage> frames, FrameTimeline timeline, string state)
        {
            if (!_closed) card.Player?.Play(frames.Select(ToBitmap).ToList(), timeline);
            card.State.Text = state + WarningsLine(card);
            EnableCard(card);
        }

        private void EnableCard(Card card)
        {
            card.Choose.IsEnabled = !_busy && CanChoose(card);
            card.Fit.IsEnabled = !_busy && CanChoose(card);
            card.Restore.IsEnabled = !_busy && CanRestore(card);
        }

        /// <summary>What the card says about what is on the surface; the table also says what is animating it.</summary>
        private static string StateText(Card card, DjTextureTarget target, BoothStatus? booth)
        {
            int w = target.Surface.ShownWidth, h = target.Surface.ShownHeight;
            string plain = target.IsCustomised ? AppStrings.TexturesYours(w, h) : AppStrings.TexturesShipped(w, h);

            string text = card.View?.StateKey switch
            {
                TableText.YourAnimation => AppStrings.TexturesYourAnimation(card.Animation?.Frames ?? 0),
                TableText.YourStill => AppStrings.TexturesYours(w, h),
                TableText.AuthorAnimation => plain + "\n" + AppStrings.TexturesAuthorAnimation(card.Site?.AuthorFrames ?? 0),
                TableText.Unsupported => plain + "\n" + AppStrings.TexturesAnimationUnsupported(card.Animation?.Reason ?? string.Empty),
                TableText.Interrupted => AppStrings.TexturesAnimationInterrupted,
                TableText.Orphaned => AppStrings.TexturesAnimationOrphaned,
                TableText.ScanFailed => AppStrings.TexturesAnimationScanFailed(card.ScanError ?? string.Empty),
                _ => plain,
            };
            if (card.Key == "v6laptop" && card.FeedOff) text += "\n" + AppStrings.TexturesLaptopFeedOff;
            var shown = card.Key == "screen" ? booth?.ScreenAnimation : booth?.LaptopAnimation;
            if (card.Animated && shown is { } a) text += "\n" + AppStrings.TexturesV6Animated(a.Frames, a.Seconds);
            return text + WarningsLine(card);
        }

        /// <summary>The V6 cards' Restore and state lines follow the booth's effects on disk.</summary>
        private void ApplyBooth(BoothStatus? booth)
        {
            var laptop = _cards["v6laptop"];
            laptop.FeedOff = booth is { Hidden: > 0, LaptopAnimated: 0 };
            laptop.Animated = booth is { LaptopAnimated: > 0 };
            _cards["screen"].Animated = booth is { ScreenAnimated: > 0 };
        }

        private async Task ReadBoothAsync()
        {
            var v6 = _cards["v6laptop"].Target ?? _cards["screen"].Target;
            _booth = v6 == null ? null : await Task.Run(() => DjBoothEffects.Status(v6));
            ApplyBooth(_booth);
        }

        private static string WarningsLine(Card card) =>
            card.Key == "table" && card.Site is { Warnings.Count: > 0 } site ? "\n" + string.Join("\n", site.Warnings) : string.Empty;

        private static bool CanChoose(Card card) => card.View?.TableChangeAllowed ?? true;

        // The laptop still is also read live, beside the rescan after a laptop write.
        private static bool CanRestore(Card card) =>
            card.HasPending || (card.View?.RestoreEnabled ?? card.Target?.IsCustomised ?? false)
            || card.Key == "laptop" && card.Target?.IsCustomised == true
            || card.Key == "v6laptop" && card.FeedOff
            || card.Key is "v6laptop" or "screen" && card.Animated;

        /// <summary>
        /// Reads the table effect again. The only place Site, Animation and View are set, so the
        /// card always describes what is on disk after a write.
        /// </summary>
        private async Task RescanTableAsync(Card card)
        {
            if (card.Key is not ("table" or "laptop")) return;
            var tableCard = _cards["table"];
            var laptopCard = _cards["laptop"];
            laptopCard.Site = null;
            laptopCard.Animation = null;
            laptopCard.View = null;
            if (tableCard.Target is not { } target)
            {
                tableCard.Site = null;
                tableCard.Animation = null;
                tableCard.View = null;
                return;
            }

            try
            {
                var laptop = laptopCard.Target;
                var (site, status) = await Task.Run(() =>
                {
                    var scanned = DjTableAnimation.Scan(target, laptop);
                    return (scanned, DjTableAnimationCore.Status(scanned));
                });
                tableCard.Site = site;
                tableCard.Animation = status;
                tableCard.ScanError = null;
                tableCard.View = TableCard.Describe(status, site.Mode, DjTableAnimationCore.HasLayer(site, AnimatedSurface.Table), target.IsCustomised);
                if (laptop != null)
                {
                    laptopCard.Site = site;
                    laptopCard.Animation = DjTableAnimationCore.Status(site, AnimatedSurface.Laptop);
                    laptopCard.View = LaptopCard.Describe(site, laptop.IsCustomised);
                }
            }
            catch (Exception ex)
            {
                Logger.LogWarn("Reading the table effect failed: {Error}", ex.Message);
                tableCard.Site = null;
                tableCard.Animation = null;
                tableCard.ScanError = ex.Message;
                tableCard.View = TableCard.ScanFailed(
                    DjAnimationScan.TryReadState(DjTableAnimation.StateFolderFor(target.ModName)) != null);
            }
        }

        // Shown for a 2:1 picture on the big screen until Stretch is chosen.
        private void UpdateSquashHint(Card card)
        {
            if (card.Key != "screen") return;
            ShowSquashHint(card.Picked is { } picked && SelectedFit(card) != FitMode.Stretch
                && card.Target?.Surface.LooksPreSquashed(picked.Width, picked.Height) == true);
        }

        private void ShowSquashHint(bool show)
        {
            ScreenSquashHint.Text = show ? AppStrings.TexturesScreenAlreadySquashed : string.Empty;
            ScreenSquashHint.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateApplyButton() =>
            IsPrimaryButtonEnabled = !_busy && _cards.Values.Any(c => c.HasPending && c.Target != null);

        /// <summary>
        /// Greys the controls out while a composite or a write is running.
        ///
        /// Control by control rather than on the section that holds them: a Panel has no IsEnabled,
        /// and wrapping the layout in something that does would put a second focus stop around
        /// content the user tabs through.
        ///
        /// The mod picker is in here too, not just the cards. Switching mods mid-write reassigns
        /// every target and the mod folder underneath the operation in flight, which ends with the
        /// reload going to the newly chosen mod while the one actually written never gets told.
        /// </summary>
        private void SetBusy(bool busy)
        {
            _busy = busy;
            ChangeModButton.IsEnabled = !busy;
            CandidateList.IsEnabled = !busy;

            foreach (var card in _cards.Values)
            {
                bool usable = !busy && card.Target != null;
                card.Choose.IsEnabled = usable && CanChoose(card);
                card.Fit.IsEnabled = usable && CanChoose(card);
                card.Restore.IsEnabled = usable && CanRestore(card);
            }
            UpdateApplyButton();
        }

        private static FitMode SelectedFit(Card card) => card.Fit.SelectedIndex switch
        {
            1 => FitMode.Fit,
            2 => FitMode.Stretch,
            _ => FitMode.Fill,
        };

        // ---- pixels in and out ---------------------------------------------------------------------

        private static WriteableBitmap ToBitmap(BgraImage image)
        {
            var bitmap = new WriteableBitmap(image.Width, image.Height);
            using (var stream = bitmap.PixelBuffer.AsStream())
                stream.Write(image.Pixels, 0, image.Pixels.Length);
            bitmap.Invalidate();
            return bitmap;
        }

        // ---- plumbing ------------------------------------------------------------------------------

        /// <summary>
        /// Starts work this dialog does not await, with somewhere for its failures to go.
        ///
        /// Every discarded task would otherwise be an unobserved fault: no log line, no message, and
        /// a button that simply does nothing when clicked. MainWindow says the same thing about the
        /// call that opens this dialog; these are the same hazard one level down.
        /// </summary>
        private void Start(Func<Task> work, string what)
        {
            _ = Observe(work, what);
        }

        private async Task Observe(Func<Task> work, string what)
        {
            try
            {
                await work();
            }
            catch (Exception ex)
            {
                Logger.LogError("{What} failed: {Error}", what, ex);

                // The dialog may already be gone, which is the one case where reporting must not
                // itself throw.
                try { StatusText.Text = ex.Message; } catch { }
            }
        }

        private static IntPtr OwnerWindow() =>
            WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);

        private sealed class Win32Window(IntPtr handle) : System.Windows.Forms.IWin32Window
        {
            public IntPtr Handle { get; } = handle;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int MessageBox(IntPtr hWnd, string text, string caption, uint type);
    }
}
