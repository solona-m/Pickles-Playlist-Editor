using System;
using System.Collections.Generic;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>Cut: A fades to its bar line and B starts on its downbeat; B's span is only the de-click ramp.</summary>
    internal enum TransitionMode { BeatMatched, Cut, Crossfade }

    internal enum TransitionReason { Matched, KeyClashShortened, BarPhaseUncertain, BeatMatchOff, TempoTooFar, BeatUnclear, TooShort }

    /// <summary>DrumsFirst defaults off so callers keep the classic overlap; the pane's checkbox defaults on.</summary>
    internal sealed record BlendOptions(int Bars = 16, bool BeatMatch = true, bool BassSwap = true, bool DrumsFirst = false);

    /// <summary>Beat k is at FirstBeatSec + k·60/Bpm; beats k ≡ DownbeatOffset (mod 4) are downbeats.</summary>
    internal readonly record struct BeatGridResult(double Bpm, double FirstBeatSec, int DownbeatOffset, bool DownbeatAmbiguous,
        double Confidence, bool IsConfident)
    {
        public double BeatSec(long k) => FirstBeatSec + k * 60.0 / Bpm;
    }

    internal sealed record TrackAnalysis(string Name, int SampleRate, long TotalFrames,
        double ContentStartSec, double ContentEndSec, double PhraseStartSec, double PhraseEndSec,
        double LoudnessLufs, double SamplePeakDb, string? CamelotCode, BeatGridResult? Head, BeatGridResult? Tail)
    {
        /// <summary>A long silence split the song and only its longest part is used.</summary>
        public bool Shortened { get; init; }
    }

    /// <summary>The raw (native tempo) stretch of a track. Source and output frames are at the plan's rate.</summary>
    internal sealed record TrackSpan(int Track, double GainDb, long SoloSrcStart, long SoloSrcEnd, long SoloOutStart);

    /// <summary>
    /// One overlap. A is From (outgoing), B is To. BeatOutOffsets has Bars·4+1 entries for a beat-matched pair
    /// (output frame of each A beat, relative to OutStart) and is empty for a crossfade.
    /// DrumSwapBeat: beat where A's drums leave and B's rest enters; null = classic overlap.
    /// </summary>
    internal sealed record TransitionPlan(int From, int To, TransitionMode Mode, TransitionReason Reason, int Bars, bool BarPhaseUncertain,
        long OutStart, long OutFrames, long ASrcStart, long ASrcEnd, long BSrcStart, long BSrcEnd,
        double TempoFrom, double TempoTo, double BTempoMultiplier, IReadOnlyList<long> BeatOutOffsets, int? BassSwapBeat,
        int? DrumSwapBeat = null, StemMoves Moves = default, StemMoves AutoMoves = default)
    {
        /// <summary>What the stems engine plays: the explicit moves, with Auto stems taking the job's Auto pick.</summary>
        public StemMoves Rendered => Moves.Resolve(AutoMoves);
    }

    internal sealed record BlendPlan(int SampleRate, IReadOnlyList<TrackSpan> Tracks, IReadOnlyList<TransitionPlan> Transitions, long TotalFrames);

    internal sealed record BlendSource(string DisplayName, string PlaylistName, string ScdRel);

    /// <summary>AiStems: separate beat-matched transitions with HTDemucs (falls back to the standard engine).</summary>
    /// <summary>Handovers: per-pair length and stem choices keyed by <see cref="BlendJob.PairKey"/>; missing pairs use the defaults.</summary>
    internal sealed record BlendRequest(string Name, IReadOnlyList<BlendSource> Sources, BlendOptions Options, bool AiStems = false)
    {
        public IReadOnlyDictionary<(string From, string To), Handover>? Handovers { get; init; }
    }

    /// <summary>One handover's choices: its own length (null = the pane's) and its stem moves.</summary>
    internal readonly record struct Handover(int? Bars, StemMoves Moves)
    {
        public bool IsDefault => Bars == null && Moves.IsAuto;
    }

    /// <summary>"Other" is the residual; the UI calls it Melody.</summary>
    internal enum Stem { Drums, Bass, Vocals, Other }

    /// <summary>How one stem hands over in a stems transition. Cuts sit on a bar line of the transition (A's grid).</summary>
    internal enum StemMove { Auto, Fade, CutAtStart, CutAtQuarter, CutAtHalf, CutAtThreeQuarters, CutAtEnd,
        EchoAtStart, EchoAtQuarter, EchoAtHalf, EchoAtThreeQuarters, EchoAtEnd }

    internal enum StemMoveKind { Auto, Fade, Cut, Echo }

    /// <summary>A move's kind and point (0..4 = start, ¼, ½, ¾, end; -1 for Auto and Fade), and the pad cycle.</summary>
    internal static class StemMoveInfo
    {
        public static StemMoveKind Kind(StemMove m) => m switch
        {
            StemMove.Auto => StemMoveKind.Auto,
            StemMove.Fade => StemMoveKind.Fade,
            >= StemMove.EchoAtStart => StemMoveKind.Echo,
            _ => StemMoveKind.Cut,
        };

        public static int Point(StemMove m) => Kind(m) switch
        {
            StemMoveKind.Cut => m - StemMove.CutAtStart,
            StemMoveKind.Echo => m - StemMove.EchoAtStart,
            _ => -1,
        };

        public static StemMove Make(StemMoveKind kind, int point) => kind switch
        {
            StemMoveKind.Fade => StemMove.Fade,
            StemMoveKind.Cut => StemMove.CutAtStart + Math.Clamp(point, 0, 4),
            StemMoveKind.Echo => StemMove.EchoAtStart + Math.Clamp(point, 0, 4),
            _ => StemMove.Auto,
        };

        /// <summary>Auto → Fade → Cut halfway → Echo at the same point → Auto.</summary>
        public static StemMove Next(StemMove m) => Kind(m) switch
        {
            StemMoveKind.Auto => StemMove.Fade,
            StemMoveKind.Fade => StemMove.CutAtHalf,
            StemMoveKind.Cut => Make(StemMoveKind.Echo, Point(m)),
            _ => StemMove.Auto,
        };

        public static StemMove WithPoint(StemMove m, int point) => Kind(m) is StemMoveKind.Cut or StemMoveKind.Echo ? Make(Kind(m), point) : m;
    }

    /// <summary>One transition's stem choices; default is all Auto (today's schedule).</summary>
    internal readonly record struct StemMoves(StemMove Drums, StemMove Bass, StemMove Vocals, StemMove Other)
    {
        public bool IsAuto => Drums == StemMove.Auto && Bass == StemMove.Auto && Vocals == StemMove.Auto && Other == StemMove.Auto;

        public StemMove this[Stem s] => s switch { Stem.Drums => Drums, Stem.Bass => Bass, Stem.Vocals => Vocals, _ => Other };

        public StemMoves With(Stem s, StemMove m) => s switch
        {
            Stem.Drums => this with { Drums = m },
            Stem.Bass => this with { Bass = m },
            Stem.Vocals => this with { Vocals = m },
            _ => this with { Other = m },
        };

        /// <summary>Each Auto stem takes <paramref name="auto"/>'s move.</summary>
        public StemMoves Resolve(StemMoves auto) => new(
            Drums == StemMove.Auto ? auto.Drums : Drums, Bass == StemMove.Auto ? auto.Bass : Bass,
            Vocals == StemMove.Auto ? auto.Vocals : Vocals, Other == StemMove.Auto ? auto.Other : Other);

        /// <summary>The non-Auto stems, in Drums, Bass, Vocals, Other order.</summary>
        public IEnumerable<(Stem Stem, StemMove Move)> Custom
        {
            get
            {
                foreach (var s in Enum.GetValues<Stem>())
                    if (this[s] != StemMove.Auto) yield return (s, this[s]);
            }
        }
    }

    internal enum BlendPhase { Preparing, Analysing, Separating, Rendering, Saving }

    /// <summary>Why a blend used standard transitions instead of AI stems.</summary>
    internal enum StemsFallback { None, Declined, DownloadCancelled, DownloadFailed, NotAvailableYet, LowDiskDownload, LowDiskTemp, LowMemory, ModelLoadFailed, SeparationFailed }

    /// <summary>The resolver's answer: a ready model, or why not. Silent: the summary leaves the reason out.</summary>
    internal sealed record StemsRequest(string? ModelPath, StemsFallback Fallback, bool Silent = false);

    /// <summary>A transition's stem files (plan-rate source frames [From, To)); a null file means no partial weights.</summary>
    internal sealed record TransitionStems(string? AFile, long AFrom, long ATo, string? BFile, long BFrom, long BTo);

    /// <summary>Waiting: blocked on the library read gate (another pass holds it). Eta: Separating's time left, once known.</summary>
    internal sealed record BlendProgress(BlendPhase Phase, int Done, int Total, int Percent, bool CanCancel, bool Waiting = false, TimeSpan? Eta = null);

    /// <summary>Why a song was left out; the UI words the first two, Unreadable shows the error.</summary>
    internal enum BlendSkipReason { Unreadable, OutsideMod, Silent, TooShort }

    internal enum BlendNameError { None, Empty, Invalid, TrailingDot, TooLong, Taken }

    internal sealed class BlendTooLongException : InvalidOperationException
    {
        public TimeSpan Length { get; }
        public BlendTooLongException(TimeSpan length) : base($"The mix would be {length:h\\:mm\\:ss} long; the limit is 1 hour.") => Length = length;
    }

    internal sealed class BlendNotEnoughSongsException : InvalidOperationException
    {
        public IReadOnlyList<(string Name, BlendSkipReason Reason, string Error)> Skipped { get; }
        public BlendNotEnoughSongsException(IReadOnlyList<(string Name, BlendSkipReason Reason, string Error)> skipped)
            : base("Fewer than 2 of the selected songs could be read.") => Skipped = skipped;
    }

    internal sealed class BlendTrackTooShortException : InvalidOperationException
    {
        public string Track { get; }
        /// <summary>The track's place in the planned list; -1 when unknown.</summary>
        public int Index { get; }
        public BlendTrackTooShortException(string track, int index = -1) : base($"'{track}' is too short to blend.") => (Track, Index) = (track, index);
    }

    internal sealed class BlendNoDiskSpaceException : System.IO.IOException
    {
        public long NeededBytes { get; }
        public BlendNoDiskSpaceException(long needed) : base($"Not enough free disk space for the mix ({needed / (1024 * 1024)} MB needed).") => NeededBytes = needed;
    }
}

namespace Pickles_Playlist_Editor
{
    /// <summary>Per-call import overrides. Defaults behave exactly like an ordinary import.</summary>
    public sealed record ImportOptions(string? SongName = null, bool TrimSilence = true, bool MeasureEnergy = true)
    {
        /// <summary>A rendered blend: the user's name, no second silence trim, no import-time energy pass.</summary>
        public static ImportOptions ForBlend(string name) => new(name, false, false);
    }
}
