using System.Collections.Generic;
using System.Linq;
using System.Text;
using Pickles_Playlist_Editor.Tools;

namespace Pickles_Playlist_Editor
{
    /// <summary>Localized templates for the YouTube match report; passed in so the report stays testable.</summary>
    internal sealed record FallbackReportFormats(string SubstitutedHeader, string SubstitutedEntry, string SkippedHeader,
        string SkippedEntry, string More, IReadOnlyDictionary<FallbackSkipReason, string> Reasons);

    /// <summary>Templates for the Spotify/CSV import report: summary {0} of {1}, truncation {0}, existing playlist {0}.</summary>
    internal sealed record TrackListReportFormats(string Summary, string Truncated, string AddedToExisting, FallbackReportFormats Lists);

    /// <summary>Templates for the skipped-tracks report: header, stopped-early line, "Track {0}", "…and {0} more".</summary>
    internal sealed record TimedOutReportFormats(string Header, string StoppedEarly, string TrackNumber, string More);

    internal static class FallbackReportText
    {
        internal const int MaxPerSection = 15;

        public static string Compose(IReadOnlyList<FallbackTrackResult> results, FallbackReportFormats f, int maxPerSection = MaxPerSection)
        {
            var sb = new StringBuilder();
            var used = results.Where(r => r.Substituted).ToList();
            var left = results.Where(r => !r.Substituted).ToList();

            if (used.Count > 0)
            {
                sb.AppendLine(f.SubstitutedHeader);
                foreach (var r in used.Take(maxPerSection))
                    sb.AppendLine(string.Format(f.SubstitutedEntry, r.SoundCloudTitle, r.YouTubeTitle));
                if (used.Count > maxPerSection) sb.AppendLine(string.Format(f.More, used.Count - maxPerSection));
            }

            if (left.Count > 0)
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.AppendLine(f.SkippedHeader);
                foreach (var r in left.Take(maxPerSection))
                    sb.AppendLine(string.Format(f.SkippedEntry, r.SoundCloudTitle,
                        f.Reasons.TryGetValue(r.Reason, out var reason) ? reason : r.Reason.ToString()));
                if (left.Count > maxPerSection) sb.AppendLine(string.Format(f.More, left.Count - maxPerSection));
            }

            return sb.ToString().TrimEnd();
        }

        /// <summary>Link-set tracks that stopped responding; empty when there is nothing to say.</summary>
        public static string ComposeTimedOut(IReadOnlyList<TimedOutTrack> tracks, bool stoppedEarly, TimedOutReportFormats f, int maxPerSection = MaxPerSection)
        {
            var sb = new StringBuilder();
            if (tracks.Count > 0)
            {
                sb.AppendLine(f.Header);
                foreach (var t in tracks.Take(maxPerSection))
                    sb.AppendLine("• " + (string.IsNullOrWhiteSpace(t.Title) ? string.Format(f.TrackNumber, t.Index) : t.Title));
                if (tracks.Count > maxPerSection) sb.AppendLine(string.Format(f.More, tracks.Count - maxPerSection));
            }
            if (stoppedEarly)
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.AppendLine(f.StoppedEarly);
            }
            return sb.ToString().TrimEnd();
        }

        /// <summary>Every track is listed: the report is the user's only check on which upload was used.</summary>
        public static string ComposeTrackList(IReadOnlyList<FallbackTrackResult> results, int? truncatedAt, string? addedToExisting, TrackListReportFormats f)
        {
            var sb = new StringBuilder();
            sb.AppendLine(string.Format(f.Summary, results.Count(r => r.Substituted), results.Count));
            if (truncatedAt is { } limit) sb.AppendLine(string.Format(f.Truncated, limit));
            if (addedToExisting != null) sb.AppendLine(string.Format(f.AddedToExisting, addedToExisting));
            sb.AppendLine();
            // Tracks over the cap are one line, not thousands.
            var overCap = results.Where(r => r.Reason == FallbackSkipReason.TooMany).ToList();
            sb.Append(Compose(results.Where(r => r.Reason != FallbackSkipReason.TooMany).ToList(), f.Lists, int.MaxValue));
            if (overCap.Count > 0)
            {
                string reason = f.Lists.Reasons.TryGetValue(FallbackSkipReason.TooMany, out var r) ? r : nameof(FallbackSkipReason.TooMany);
                sb.AppendLine().AppendLine().Append(string.Format(f.Lists.SkippedEntry, string.Format(f.Lists.More, overCap.Count), reason));
            }
            return sb.ToString().TrimEnd();
        }
    }
}
