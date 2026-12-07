using System.Globalization;
using System.Text;

namespace Pickles_Playlist_Editor.Tools;

internal enum CsvImportError { None, NoTitleColumn, NoDurationColumn, NoTracks, Unreadable }

internal sealed record CsvImportResult(CsvImportError Error, ImportTrackList? List);

/// <summary>
/// Reads a playlist CSV (Exportify, or any exporter whose headers use the aliases below) into a track list.
/// Columns are found by header name, so their order and any extra columns don't matter.
/// </summary>
internal static class PlaylistCsvParser
{
    private static readonly string[] TitleHeaders = { "Track Name", "Title", "Name" };
    private static readonly string[] ArtistHeaders = { "Artist Name(s)", "Artist Name", "Artist", "Artists" };
    // (header, value is milliseconds)
    private static readonly (string Header, bool Ms)[] DurationHeaders = { ("Duration (ms)", true), ("Track Duration (ms)", true), ("Duration", false) };

    public static CsvImportResult ParseFile(string path)
    {
        byte[] bytes;
        try { bytes = File.ReadAllBytes(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return new(CsvImportError.Unreadable, null);
        }
        return Parse(DecodeBytes(bytes), Path.GetFileNameWithoutExtension(path));
    }

    /// <summary>A byte-order mark wins; otherwise UTF-8 if the bytes are valid UTF-8, else Windows-1252 (Excel's "CSV" on Western Windows).</summary>
    internal static string DecodeBytes(byte[] bytes)
    {
        if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0 && bytes[3] == 0) return Encoding.UTF32.GetString(bytes, 4, bytes.Length - 4);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(1252).GetString(bytes);
        }
    }

    public static CsvImportResult Parse(string text, string playlistName)
    {
        var rows = ReadRows(text);
        if (rows.Count == 0) return new(CsvImportError.NoTitleColumn, null);

        var header = rows[0].Select(h => h.Trim()).ToArray();
        int title = Find(header, TitleHeaders);
        if (title < 0) return new(CsvImportError.NoTitleColumn, null);
        int artist = Find(header, ArtistHeaders);
        // Only Exportify's "Artist Name(s)" joins artists with commas (escaping "\," inside names).
        bool commaJoined = artist >= 0 && header[artist].Equals("Artist Name(s)", StringComparison.OrdinalIgnoreCase);
        int duration = -1;
        bool ms = false;
        foreach (var (h, isMs) in DurationHeaders)
        {
            duration = Find(header, new[] { h });
            if (duration >= 0) { ms = isMs; break; }
        }
        if (duration < 0) return new(CsvImportError.NoDurationColumn, null);

        var tracks = new List<ImportTrack>();
        foreach (var row in rows.Skip(1))
        {
            string Cell(int i) => i >= 0 && i < row.Length ? row[i] : string.Empty;
            string name = Cell(title).Trim();
            if (name.Length == 0) continue;
            tracks.Add(new ImportTrack(tracks.Count + 1, name, FirstArtist(Cell(artist), commaJoined), ParseDuration(Cell(duration), ms)));
        }

        if (tracks.Count == 0) return new(CsvImportError.NoTracks, null);
        return new(CsvImportError.None, new ImportTrackList(playlistName, tracks, true, null));
    }

    private static int Find(string[] header, string[] aliases)
    {
        foreach (var alias in aliases)
        {
            int i = Array.FindIndex(header, h => h.Equals(alias, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) return i;
        }
        return -1;
    }

    /// <summary>RFC 4180 records with the delimiter taken from the header line. Lenient: an unclosed quote runs to the end.</summary>
    internal static List<string[]> ReadRows(string text)
    {
        if (text.StartsWith('\uFEFF')) text = text[1..];
        char delimiter = DetectDelimiter(text);
        // Excel's "sep=;" first line names the delimiter.
        string lead = text.TrimStart();
        if (lead.StartsWith("sep=", StringComparison.OrdinalIgnoreCase) && lead.Length > 4 && lead[4] is not ('\r' or '\n'))
        {
            delimiter = lead[4];
            int eol = lead.IndexOfAny(new[] { '\r', '\n' });
            text = eol < 0 ? string.Empty : lead[eol..];
        }

        var rows = new List<string[]>();
        var fields = new List<string>();
        var field = new StringBuilder();
        bool quoted = false, wasQuoted = false;

        void EndField()
        {
            fields.Add(wasQuoted ? field.ToString() : field.ToString().Trim());
            field.Clear();
            wasQuoted = false;
        }
        void EndRow()
        {
            EndField();
            if (fields.Any(f => f.Trim().Length > 0)) rows.Add(fields.ToArray());
            fields.Clear();
        }

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quoted)
            {
                if (c != '"') field.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else quoted = false;
            }
            else if (c == '"' && field.ToString().Trim().Length == 0)
            {
                field.Clear();
                quoted = wasQuoted = true;
            }
            else if (c == delimiter) EndField();
            else if (c == '\r' || c == '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                EndRow();
            }
            else field.Append(c);
        }
        if (field.Length > 0 || fields.Count > 0) EndRow();
        return rows;
    }

    private static char DetectDelimiter(string text)
    {
        int comma = 0, semicolon = 0, tab = 0;
        bool quoted = false;
        // The header is the first non-blank line.
        foreach (char c in text.TrimStart(' ', '\t', '\r', '\n'))
        {
            if (c == '"') quoted = !quoted;
            else if (quoted) continue;
            else if (c == '\r' || c == '\n') break;
            else if (c == ',') comma++;
            else if (c == ';') semicolon++;
            else if (c == '\t') tab++;
        }
        if (semicolon > comma && semicolon >= tab) return ';';
        if (tab > comma && tab > semicolon) return '\t';
        return ',';
    }

    /// <summary>Seconds, or null when missing or not a positive length. Without an "(ms)" header, numbers below 10000 are seconds.</summary>
    internal static double? ParseDuration(string? value, bool headerIsMs)
    {
        string s = value?.Trim() ?? string.Empty;
        if (s.Length == 0) return null;

        double seconds;
        if (s.Contains(':'))
        {
            var parts = s.Split(':');
            if (parts.Length is < 2 or > 3) return null;
            seconds = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                double part;
                if (i == parts.Length - 1)
                {
                    if (!double.TryParse(parts[i], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out part)) return null;
                }
                else if (int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out var whole)) part = whole;
                else return null;
                seconds = seconds * 60 + part;
            }
        }
        else
        {
            if (!double.TryParse(s, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)) return null;
            seconds = headerIsMs || n >= 10000 ? n / 1000.0 : n;
        }
        return seconds > 0 && double.IsFinite(seconds) ? seconds : null;
    }

    // First credited artist; "\," is an escaped comma inside a name.
    private static string? FirstArtist(string cell, bool commaJoined)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < cell.Length; i++)
        {
            char c = cell[i];
            if (c == '\\' && i + 1 < cell.Length && cell[i + 1] == ',') { sb.Append(','); i++; }
            else if (c == ';' || (c == ',' && commaJoined)) break;
            else sb.Append(c);
        }
        string artist = sb.ToString().Trim();
        return artist.Length == 0 ? null : artist;
    }

    public static string MessageKey(CsvImportError error) => error switch
    {
        CsvImportError.NoTitleColumn => "Csv_NoTitleColumn",
        CsvImportError.NoDurationColumn => "Csv_NoDurationColumn",
        CsvImportError.NoTracks => "Dlg_TrackListEmpty",
        _ => "Csv_ReadFailed",
    };
}
