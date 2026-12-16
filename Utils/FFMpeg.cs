using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Linq;

namespace Pickles_Playlist_Editor.Utils
{
    internal static class FFMpeg
    {
        // One encode: padding and (optionally) normalization share the same filter chain.
        // Tags are dropped: large ones (e.g. Serato DJ data) bloat the Vorbis header and play silent in game.
        // Only a cleaned, byte-capped title, artist and album go back in, through an ffmetadata file; comment-type
        // tags are read into SongTagCache instead (#20). The loop tags ImportOgg reads are carried over.
        // allowTrimSilence=false: the caller has already trimmed (a blend), so skip the whole-stream areverse pass.
        public static void ConvertToOgg(string sourcePath, string oggName, bool normalize, bool allowTrimSilence = true)
        {
            // Padding goes last, or Trim Silence strips it straight back off.
            string filter = "apad=pad_dur=5";
            if (normalize) filter = BuildNormalizeFilter(sourcePath, allowTrimSilence) + "," + filter;
            filter = StereoCap + "," + filter;
            var fields = SourceFields(sourcePath);
            var (input, map, tagFile) = TagInputArgs(fields);
            try
            {
                Run($"-i \"{sourcePath}\"{input} -vn -map_metadata -1{map}{LoopTagArgs(fields)} -acodec libvorbis -f ogg -q:a 7 -af \"{filter}\" \"{oggName}\"");
            }
            finally
            {
                if (tagFile != null) try { File.Delete(tagFile); } catch { }
            }
        }

        // The source's global tags, read once per encode; a failed read only costs the tags.
        private static IReadOnlyList<KeyValuePair<string, string>> SourceFields(string sourcePath)
        {
            try { return ReadFfMetadata(sourcePath); }
            catch (Exception ex)
            {
                Logger.LogWarn("Could not read tags from '{File}': {Error}", Path.GetFileName(sourcePath), ex.Message);
                return [];
            }
        }

        /// <summary>The ffmetadata input and map for the cleaned title/artist/album, or empty when there are none.</summary>
        internal static (string Input, string Map, string? TempFile) TagInputArgs(IReadOnlyList<KeyValuePair<string, string>> fields)
        {
            var embed = SongTagNaming.ForEmbed(Tools.SourceTagReader.FromFields(fields));
            var pairs = EmbedPairs(embed);
            if (pairs.Count == 0) return ("", "", null);
            string tmp = WriteMetaFile(pairs, "pickles-tags-");
            return ($" -f ffmetadata -i \"{tmp}\"", " -map_metadata 1", tmp);
        }

        private static List<KeyValuePair<string, string>> EmbedPairs(SongTags embed)
        {
            var pairs = new List<KeyValuePair<string, string>>();
            if (embed.Title.Length > 0) pairs.Add(new("TITLE", embed.Title));
            if (embed.Artist.Length > 0) pairs.Add(new("ARTIST", embed.Artist));
            if (embed.Album.Length > 0) pairs.Add(new("ALBUM", embed.Album));
            return pairs;
        }

        private static string WriteMetaFile(IEnumerable<KeyValuePair<string, string>> pairs, string prefix)
        {
            string tmp = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(tmp, FfMetadata.Write(pairs), new System.Text.UTF8Encoding(false));
            return tmp;
        }

        /// <summary>An ogg's own Vorbis comments (stream metadata), bounded at 15 s. Throws on failure.</summary>
        internal static IReadOnlyList<KeyValuePair<string, string>> ReadOggComments(string ogg)
        {
            string meta = Path.Combine(Path.GetTempPath(), "pickles-meta-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                Run($"-y -i \"{ogg}\" -map_metadata 0:s:a:0 -f ffmetadata \"{meta}\"", TimeSpan.FromSeconds(15));
                return FfMetadata.ParseGlobal(File.ReadAllText(meta, System.Text.Encoding.UTF8));
            }
            finally
            {
                try { File.Delete(meta); } catch { }
            }
        }

        /// <summary>
        /// Rewrites an ogg's title/artist/album without re-encoding: those keys are replaced only by non-empty values,
        /// every other comment (loop points, comment) is kept, and ffmpeg's encoder comment is written fresh.
        /// </summary>
        internal static void RewriteOggTags(string ogg, SongTags embed)
        {
            var add = EmbedPairs(embed);
            var replaced = new HashSet<string>(add.Select(p => p.Key), StringComparer.OrdinalIgnoreCase) { "encoder" };
            var merged = ReadOggComments(ogg).Where(f => !replaced.Contains(f.Key.Trim())).Concat(add).ToList();
            string meta = WriteMetaFile(merged, "pickles-tags-");
            string dir = Path.GetDirectoryName(ogg) ?? Path.GetTempPath();
            string output = Path.Combine(dir, Path.GetFileNameWithoutExtension(ogg) + ".tags-" + Guid.NewGuid().ToString("N") + ".ogg");
            try
            {
                Run($"-y -i \"{ogg}\" -f ffmetadata -i \"{meta}\" -map 0:a:0 -c:a copy -map_metadata -1 -map_metadata 1 \"{output}\"", TranscodeTimeout);
                File.Move(output, ogg, true);
            }
            finally
            {
                try { File.Delete(meta); } catch { }
                try { if (File.Exists(output)) File.Delete(output); } catch { }
            }
        }

        // Plain transcode to Vorbis: no padding or normalization, so it plays what the game plays.
        // -y: the destination may already exist.
        public static void TranscodeToOgg(string sourcePath, string oggName, long? loopStartSamples, long? loopEndSamples, TimeSpan? timeout = null,
            bool quietLog = false)
        {
            string loopArgs = "";
            if (loopStartSamples.HasValue) loopArgs += $" -metadata LoopStart={loopStartSamples.Value}";
            if (loopEndSamples.HasValue) loopArgs += $" -metadata LoopEnd={loopEndSamples.Value}";
            Run($"-y -i \"{sourcePath}\" -vn -map_metadata -1{loopArgs} -acodec libvorbis -f ogg -q:a 7 \"{oggName}\"", timeout ?? TranscodeTimeout, quietLog: quietLog);
        }

        // First stage of every encode that feeds the game file: >2 channels become stereo without clipping; mono stays mono.
        internal const string StereoCap = "aresample=rematrix_maxval=1,aformat=channel_layouts=mono|stereo";

        internal static readonly TimeSpan TranscodeTimeout = TimeSpan.FromMinutes(2);

        /// <summary>The floor, or twice the track's length for long tracks, so a hung ffmpeg is killed but a long one isn't.</summary>
        internal static TimeSpan TranscodeTimeoutFor(TimeSpan? length) =>
            length is { } d && d + d > TranscodeTimeout ? d + d : TranscodeTimeout;

        // " -metadata LoopStart=N -metadata LoopEnd=N" for whichever the source has, else "".
        private static string LoopTagArgs(IReadOnlyList<KeyValuePair<string, string>> fields)
        {
            try
            {
                string args = "";
                foreach (var (rawKey, rawValue) in fields)
                {
                    string key = rawKey.Trim();
                    if (!long.TryParse(rawValue.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long samples))
                        continue;
                    if (key.Equals("LoopStart", StringComparison.OrdinalIgnoreCase))
                        args += $" -metadata LoopStart={samples}";
                    else if (key.Equals("LoopEnd", StringComparison.OrdinalIgnoreCase))
                        args += $" -metadata LoopEnd={samples}";
                }
                return args;
            }
            catch (Exception ex)
            {
                Logger.LogWarn("Could not read loop tags: {Error}", ex.Message);
                return "";
            }
        }

        /// <summary>
        /// The source file's global tags, via ffmpeg's ffmetadata output. Bounded (15 s by default): a stuck read is killed,
        /// never left to stall an import. Throws on failure; callers decide how quietly.
        /// </summary>
        internal static IReadOnlyList<KeyValuePair<string, string>> ReadFfMetadata(string sourcePath, TimeSpan? timeout = null) =>
            ReadFfMetadataWithDuration(sourcePath, timeout).Fields;

        /// <summary>As <see cref="ReadFfMetadata"/>, plus the input's duration from the same run (null when ffmpeg can't tell).</summary>
        internal static (IReadOnlyList<KeyValuePair<string, string>> Fields, TimeSpan? Duration) ReadFfMetadataWithDuration(
            string sourcePath, TimeSpan? timeout = null, bool lowPriority = false)
        {
            string meta = Path.Combine(Path.GetTempPath(), "pickles-meta-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                string stderr = Run($"-y -i \"{sourcePath}\" -f ffmetadata \"{meta}\"", timeout ?? TimeSpan.FromSeconds(15), lowPriority);
                return (FfMetadata.ParseGlobal(File.ReadAllText(meta, System.Text.Encoding.UTF8)), ParseDuration(stderr));
            }
            finally
            {
                try { File.Delete(meta); } catch { }
            }
        }

        private static readonly System.Text.RegularExpressions.Regex s_duration =
            new(@"^[ \t]*Duration:[ \t]*(\d+):(\d\d):(\d\d(?:\.\d+)?)",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.Multiline);

        /// <summary>The first "Duration: HH:MM:SS.xx" line in ffmpeg's stderr (not a tag value); null for "N/A" or none.</summary>
        internal static TimeSpan? ParseDuration(string? stderr)
        {
            if (string.IsNullOrEmpty(stderr)) return null;
            var m = s_duration.Match(stderr);
            if (!m.Success) return null;
            double secs = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 3600
                + int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) * 60
                + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            return TimeSpan.FromSeconds(secs);
        }

        public static void StripVideo(string oggName)
        {
            string tmp = Path.Combine(Path.GetDirectoryName(oggName), "tmp_" + Path.GetFileName(oggName));
            Run("-i " + '"' + oggName + '"' + " -vn -codec:a libvorbis -q 7  " + '"' + tmp + '"');
            File.Move(tmp, oggName,true);
        }

        public static void NormalizeVolume(string oggName)
        {
            string tmp = Path.Combine(Path.GetDirectoryName(oggName), "tmp_" + Path.GetFileName(oggName));
            Run($"-i \"{oggName}\" -af \"{StereoCap},{BuildNormalizeFilter(oggName)}\" -acodec libvorbis -q:a 7 \"{tmp}\"");
            File.Move(tmp, oggName, true);
        }

        public static void CapToStereo(string oggName)
        {
            string tmp = Path.Combine(Path.GetDirectoryName(oggName), "tmp_" + Path.GetFileName(oggName));
            Run($"-y -i \"{oggName}\" -af \"{StereoCap}\" -vn -acodec libvorbis -q:a 7 \"{tmp}\"");
            File.Move(tmp, oggName, true);
        }

        /// <summary>Lossless PCM decode (for ADPCM sources a blend reads), bounded by <paramref name="timeout"/>.</summary>
        internal static void DecodeToWav(string src, string dst, TimeSpan timeout) =>
            Run($"-y -i \"{src}\" -vn -c:a pcm_s16le \"{dst}\"", timeout);

        /// <summary>As <see cref="DecodeToWav"/>, capped to stereo (playback of surround songs).</summary>
        internal static void DecodeToStereoWav(string src, string dst, TimeSpan timeout) =>
            Run($"-y -i \"{src}\" -vn -af \"{StereoCap}\" -c:a pcm_s16le \"{dst}\"", timeout);

        private static string BuildNormalizeFilter(string inputPath, bool allowTrimSilence = true)
        {
            var ci = CultureInfo.InvariantCulture;
            double targetLufs = Settings.NormalizationLoudnessLufs;
            double ceilingDb = Settings.NormalizationTruePeak;

            // Pass 1: measure the input's integrated loudness (LUFS). loudnorm with
            // print_format=json emits the measurements on stderr; we only need input_i.
            string measure = Run(
                $"-i \"{inputPath}\" -vn -af \"{StereoCap},loudnorm=I=-5:LRA=11:TP=-0.3:print_format=json\" -f null -");

            string filter;
            if (TryParseMeasuredLoudness(measure, out double inputI))
            {
                // Apply the exact gain to reach the target loudness, then let the limiter take
                // the overshoot off. The limiter only acts on what exceeds its ceiling, so
                // everything below is passed through untouched.
                //
                // There used to be an asoftclip=type=tanh stage in front of this, on the
                // understanding that its "threshold" was a knee it would clip above and leave
                // alone below. It is not. asoftclip is a waveshaper: it applies
                // threshold*tanh(x/threshold) to EVERY sample, so with the threshold this app
                // used the curve departed from unity at -16 dBFS, cost 0.9 dB at -6 dBFS and
                // 2.4 dB at the threshold itself. Measured against a clean reference on real
                // music it added 9.3 dB of distortion and swallowed 1.3 dB of the gain the
                // stage above had just applied; a 50 Hz tone peaking at -5 dBFS, which needs
                // no limiting at all, came out with 4% THD. Bass has the largest excursions,
                // so bass is what it wrecked most audibly.
                //
                // The "oversample stays at 1, any higher costs ~6 dB" note that used to sit
                // here was the same misunderstanding seen from the other end: oversampling was
                // not losing level, the waveshaper was.
                double gain = targetLufs - inputI;
                string g = gain.ToString("0.##", ci);
                string limit = Math.Pow(10, ceilingDb / 20.0).ToString("0.####", ci);
                filter = $"volume={g}dB,alimiter=limit={limit}:level=disabled";
            }
            else
            {
                // Measurement parsing failed (unexpected ffmpeg output) — fall back to
                // single-pass loudnorm so an export never crashes.
                string lufs = targetLufs.ToString("0.#", ci);
                string tp = ceilingDb.ToString("0.#", ci);
                filter = $"loudnorm=I={lufs}:LRA=11:TP={tp}";
            }

            return WithTrim(filter, allowTrimSilence && Settings.TrimSilence);
        }

        // Optionally strip leading and trailing digital silence. silenceremove only
        // trims from the front, so trailing silence is removed by reversing the
        // stream, trimming its (now-leading) tail, then reversing back. Done before
        // the gain stage so the audible content starts on sample zero.
        internal static string WithTrim(string filter, bool trim)
        {
            if (!trim) return filter;
            const string trimStage = "silenceremove=start_periods=1:start_duration=0:start_threshold=-50dB:detection=peak";
            return $"{trimStage},areverse,{trimStage},areverse,{filter}";
        }

        private static bool TryParseMeasuredLoudness(string ffmpegStderr, out double inputI)
        {
            inputI = 0;
            if (string.IsNullOrEmpty(ffmpegStderr)) return false;

            // The JSON block is printed at the end of stderr, after the normal log lines.
            int start = ffmpegStderr.LastIndexOf('{');
            int end = ffmpegStderr.LastIndexOf('}');
            if (start < 0 || end <= start) return false;

            try
            {
                using var doc = JsonDocument.Parse(ffmpegStderr.Substring(start, end - start + 1));
                string raw = doc.RootElement.GetProperty("input_i").GetString();
                return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out inputI)
                       && !double.IsInfinity(inputI);
            }
            catch
            {
                return false;
            }
        }

        public static void AdjustVolume(string oggName, int dbChange)
        {
            string tmp = Path.Combine(Path.GetDirectoryName(oggName), "tmp_" + Path.GetFileName(oggName));
            Run($"-i \"{oggName}\" -filter:a \"volume ={dbChange}dB\" \"{tmp}\"");
            File.Move(tmp, oggName, true);
        }

        public static void Equalize(string oggName, string filterChain)
        {
            string tmp = Path.Combine(Path.GetDirectoryName(oggName), "tmp_" + Path.GetFileName(oggName));
            Run($"-y -i \"{oggName}\" -af \"{StereoCap},{filterChain}\" -vn -acodec libvorbis -q:a 7 \"{tmp}\"");
            File.Move(tmp, oggName,true);
        }

        // quietLog: a failure logs only the exit code, not the args or output (they hold temp paths).
        private static string Run(string arguments, TimeSpan? timeout = null, bool lowPriority = false, bool quietLog = false)
        {
            using var process = new Process();
            process.StartInfo.FileName = "ffmpeg.exe";
            process.StartInfo.UseShellExecute = false;
            process.StartInfo.CreateNoWindow = true;
            process.StartInfo.RedirectStandardError = true;
            process.StartInfo.RedirectStandardOutput = false;
            process.StartInfo.Arguments = arguments;

            process.Start();
            if (lowPriority)
            {
                try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { } // already exited
            }
            string message;
            if (timeout is { } limit)
            {
                // Read stderr alongside, so a full pipe can't hold the wait; on expiry kill, wait, and let the caller clean up.
                var stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(limit))
                {
                    try { process.Kill(entireProcessTree: true); } catch { }
                    process.WaitForExit(TimeSpan.FromSeconds(5)); // bounded too, in case the kill failed
                    throw new TimeoutException($"ffmpeg did not finish within {limit.TotalSeconds:0} s");
                }
                message = stderr.GetAwaiter().GetResult();
            }
            else
            {
                message = process.StandardError.ReadToEnd();
                process.WaitForExit();
            }

            if (process.ExitCode != 0)
            {
                // The FULL stderr goes to the log, where it is worth having; the exception carries
                // only the tail. ffmpeg opens every run with ~25 lines of banner — version, build
                // flags, every bundled library — so throwing the whole thing pushed the one line
                // that explains the failure off the bottom of the dialog. A user reporting "the
                // equalizer is broken" would send back a screenshot of the build configuration.
                if (quietLog) Logger.LogError("ffmpeg exited {Code}", process.ExitCode);
                else Logger.LogError("ffmpeg exited {Code} for: ffmpeg {Args}\n{Output}",
                    process.ExitCode, arguments, message);
                throw new InvalidOperationException(Summarize(message));
            }

            return message;
        }

        /// <summary>
        /// The part of ffmpeg's stderr worth showing a user: the last few lines that are not banner
        /// or progress noise. Falls back to the raw tail when nothing matches, so an unrecognized
        /// failure still says something.
        /// </summary>
        private static string Summarize(string stderr)
        {
            if (string.IsNullOrWhiteSpace(stderr))
                return "ffmpeg failed without reporting a reason.";

            var lines = stderr
                .Split('\n')
                .Select(l => l.TrimEnd('\r', ' '))
                .Where(l => l.Length > 0)
                .ToList();

            // Everything up to and including the input/stream dump is context, not cause.
            var interesting = lines
                .Where(l => !l.StartsWith("ffmpeg version", StringComparison.Ordinal)
                         && !l.StartsWith("  built with", StringComparison.Ordinal)
                         && !l.StartsWith("  configuration:", StringComparison.Ordinal)
                         && !l.StartsWith("  lib", StringComparison.Ordinal)
                         && !l.StartsWith("Copyright (c)", StringComparison.Ordinal)
                         && !l.StartsWith("size=", StringComparison.Ordinal)
                         && !l.StartsWith("frame=", StringComparison.Ordinal))
                .ToList();

            if (interesting.Count == 0) interesting = lines;

            const int keep = 4;
            return string.Join("\n", interesting.Skip(Math.Max(0, interesting.Count - keep)));
        }
    }
}
