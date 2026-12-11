using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Pickles_Playlist_Editor.Tools
{
    /// <summary>The v1 envelope file: the writer's serialiser and the shared, strict reader for untrusted files.</summary>
    internal static class WaveformFile
    {
        public const string Format = "pickles-waveform";
        public const int Version = 1;
        public const int MaxBytes = 65536;
        public const int MinBuckets = 16;
        public const int MaxBuckets = 8192;

        /// <summary>UTF-8 without BOM, properties in contract order, peak and rms as integer arrays.</summary>
        public static byte[] Serialize(WaveformEnvelope env)
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteString("format", Format);
                w.WriteNumber("version", Version);
                w.WriteNumber("sampleRate", env.SampleRate);
                w.WriteNumber("frames", env.Frames);
                WriteArray(w, "peak", env.Peak);
                WriteArray(w, "rms", env.Rms);
                w.WriteEndObject();
            }
            return ms.ToArray();
        }

        private static void WriteArray(Utf8JsonWriter w, string name, byte[] values)
        {
            w.WriteStartArray(name);
            foreach (byte b in values) w.WriteNumberValue(b); // never a byte[] overload: that writes base64
            w.WriteEndArray();
        }

        /// <returns>The envelope, or null when any contract rule fails.</returns>
        public static WaveformEnvelope? TryParse(ReadOnlySpan<byte> utf8)
        {
            if (utf8.Length > MaxBytes) return null;
            if (utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF) utf8 = utf8[3..];
            try
            {
                using var doc = JsonDocument.Parse(utf8.ToArray(), new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 4 });
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return null;
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var p in root.EnumerateObject())
                    if (!seen.Add(p.Name)) return null;
                if (!root.TryGetProperty("format", out var f) || f.ValueKind != JsonValueKind.String || f.GetString() != Format) return null;
                if (!root.TryGetProperty("version", out var v) || v.ValueKind != JsonValueKind.Number
                    || !IsInteger(v) || !v.TryGetInt32(out int ver) || ver != Version) return null;
                if (!root.TryGetProperty("sampleRate", out var sr) || sr.ValueKind != JsonValueKind.Number
                    || !IsInteger(sr) || !sr.TryGetInt32(out int rate) || rate <= 0) return null;
                if (!root.TryGetProperty("frames", out var fr) || fr.ValueKind != JsonValueKind.Number
                    || !IsInteger(fr) || !fr.TryGetInt64(out long frames) || frames <= 0) return null;
                var peak = ReadArray(root, "peak");
                var rms = ReadArray(root, "rms");
                if (peak == null || rms == null || peak.Length != rms.Length) return null;
                return new WaveformEnvelope(rate, frames, peak, rms);
            }
            catch (JsonException) { return null; }
            catch (ArgumentException) { return null; }
        }

        // "1.0" and "1e0" are not integers in the contract's sense.
        private static bool IsInteger(JsonElement e)
        {
            string raw = e.GetRawText();
            foreach (char c in raw)
                if (c is '.' or 'e' or 'E') return false;
            return true;
        }

        private static byte[]? ReadArray(JsonElement root, string name)
        {
            if (!root.TryGetProperty(name, out var a) || a.ValueKind != JsonValueKind.Array) return null;
            int n = a.GetArrayLength();
            if (n < MinBuckets || n > MaxBuckets) return null;
            var result = new byte[n];
            int i = 0;
            foreach (var e in a.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Number || !IsInteger(e) || !e.TryGetInt32(out int x) || x < 0 || x > 255) return null;
                result[i++] = (byte)x;
            }
            return result;
        }

        /// <summary>Reads and validates a file; null when missing, too large, unreadable or invalid. Never throws.</summary>
        public static WaveformEnvelope? TryRead(string path)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length > MaxBytes) return null;
                var buffer = new byte[MaxBytes + 1];
                int total = 0, read;
                while (total < buffer.Length && (read = fs.Read(buffer, total, buffer.Length - total)) > 0) total += read;
                if (total > MaxBytes) return null;
                return TryParse(buffer.AsSpan(0, total));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { return null; }
        }
    }
}
