using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;

namespace Pickles_Playlist_Editor.Tools
{
    /// <summary>A song's Chromaprint fingerprint and its length in whole seconds, as AcoustID wants them.</summary>
    internal readonly record struct Fingerprint(int Duration, string Value);

    /// <summary>The bundled Chromaprint fpcalc.exe, run once per song.</summary>
    internal static class Fpcalc
    {
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(120);

        public static string ExePath => Path.Combine(AppContext.BaseDirectory, "fpcalc.exe");

        public static bool Available => File.Exists(ExePath);

        /// <summary>The fingerprint of an SCD's audio, from a temporary Ogg the extractor deletes.</summary>
        public static Fingerprint OfScd(string scdPath, CancellationToken ct) =>
            ScdOggExtractor.WithExtractedOgg(scdPath, ogg => Run(ogg, ct));

        /// <summary>Runs fpcalc -json on an audio file. Killed on cancel or after the timeout; a failure throws.</summary>
        public static Fingerprint Run(string audioPath, CancellationToken ct, TimeSpan? timeout = null)
        {
            ct.ThrowIfCancellationRequested();
            var psi = new ProcessStartInfo(ExePath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("-json");
            psi.ArgumentList.Add(audioPath);
            using var process = Process.Start(psi) ?? throw new InvalidOperationException("fpcalc did not start");
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
            using (ct.Register(() => Kill(process)))
            {
                if (!process.WaitForExit(timeout ?? DefaultTimeout))
                {
                    Kill(process);
                    process.WaitForExit(5000); // let go of the audio file before the caller deletes it
                    throw new TimeoutException("fpcalc took too long");
                }
                process.WaitForExit(); // the output readers finish
            }
            ct.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
            {
                string err = stderr.Result.Trim();
                throw new InvalidOperationException("fpcalc failed: " + (err.Length > 200 ? err[^200..] : err));
            }
            return Parse(stdout.Result) ?? throw new InvalidDataException("fpcalc gave no fingerprint");
        }

        private static void Kill(Process p)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
        }

        /// <summary>fpcalc's JSON, or null. The duration rounds half to even, as the proven script did.</summary>
        public static Fingerprint? Parse(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("duration", out var d) || !d.TryGetDouble(out double seconds)
                    || !root.TryGetProperty("fingerprint", out var f) || f.ValueKind != JsonValueKind.String) return null;
                string value = f.GetString() ?? "";
                if (value.Length == 0 || seconds <= 0 || double.IsNaN(seconds) || seconds > int.MaxValue) return null;
                return new Fingerprint((int)Math.Round(seconds, MidpointRounding.ToEven), value);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
        }
    }
}
