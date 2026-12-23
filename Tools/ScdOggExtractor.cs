using System;
using System.IO;
using Pickles_Playlist_Editor.Utils;
using VfxEditor.ScdFormat;
using VfxEditor.ScdFormat.Music.Data;

namespace Pickles_Playlist_Editor.Tools {
    public static class ScdOggExtractor {
        /// <summary>
        /// Extracts the specified audio entry from an SCD as an OGG file (Vorbis as stored, ADPCM transcoded).
        /// </summary>
        /// <param name="scdPath">Path to the .scd file (or another audio file path accepted by ScdFile.Import).</param>
        /// <param name="outOggPath">Destination .ogg path to write.</param>
        /// <param name="audioIndex">Index of the audio entry to extract (default 0).</param>
        public static void ExtractOgg(string scdPath, string outOggPath, int audioIndex = 0) {
            if (string.IsNullOrWhiteSpace(scdPath)) throw new ArgumentNullException(nameof(scdPath));
            if (string.IsNullOrWhiteSpace(outOggPath)) throw new ArgumentNullException(nameof(outOggPath));
            if (!File.Exists(scdPath)) throw new FileNotFoundException("SCD file not found", scdPath);

            // Work from a copy so the SCD in the mod folder is never held open. The copy is
            // always deleted afterwards: the previous version used Path.GetTempFileName()
            // and leaked two files per playback, and GetTempFileName throws once 65535
            // tmp files have accumulated — a "crash on play" that only hits heavy users.
            string temppath = Path.Combine(Path.GetTempPath(),
                $"pickles-scd-{Guid.NewGuid():N}.scd");
            try {
                File.Copy(scdPath, temppath, true);

                ExtractEntry(ScdFile.Import(temppath), outOggPath, audioIndex, null, false);
            }
            finally {
                try { if (File.Exists(temppath)) File.Delete(temppath); } catch { }
            }
        }

        private static void ExtractEntry(ScdFile scd, string outOggPath, int audioIndex, Func<TimeSpan>? transcodeTimeLeft, bool quietFfmpegLog) {
            if (scd.Audio == null || scd.Audio.Count == 0) throw new InvalidOperationException("No audio entries in SCD.");

            if (audioIndex < 0 || audioIndex >= scd.Audio.Count) throw new ArgumentOutOfRangeException(nameof(audioIndex));

            WriteEntryAsOgg(scd.Audio[audioIndex], outOggPath, transcodeTimeLeft, quietFfmpegLog);
        }

        /// <summary>
        /// Like <see cref="WithExtractedOgg"/>, but from a private copy the caller owns and deletes. A copy that isn't a
        /// readable SCD throws InvalidDataException. The transcode is capped at <paramref name="transcodeTimeLeft"/>.
        /// </summary>
        internal static T WithExtractedOggFromCopy<T>(string copyPath, Func<string, T> use, Func<TimeSpan>? transcodeTimeLeft = null,
            bool quietFfmpegLog = false) {
            ScdFile scd;
            try { scd = ScdFile.Import(copyPath); }
            catch (Exception ex) when (ex is EndOfStreamException or ArgumentException or IndexOutOfRangeException or OverflowException
                or InvalidCastException or NullReferenceException or OutOfMemoryException) {
                throw new InvalidDataException("not a readable SCD", ex);
            }
            string oggPath = Path.Combine(Path.GetTempPath(), $"pickles-ogg-{Guid.NewGuid():N}.ogg");
            try {
                ExtractEntry(scd, oggPath, 0, transcodeTimeLeft, quietFfmpegLog);
                CapSurround(oggPath, transcodeTimeLeft, quietFfmpegLog);
                return use(oggPath);
            }
            finally {
                try { if (File.Exists(oggPath)) File.Delete(oggPath); } catch { }
            }
        }

        internal static void WriteEntryAsOgg(ScdAudioEntry entry, string outOggPath, Func<TimeSpan>? transcodeTimeLeft = null,
            bool quietFfmpegLog = false) {
            switch (entry.Data) {
                case ScdVorbis vorbis:
                    if (vorbis.Data == null || vorbis.Data.Length == 0) {
                        throw new InvalidOperationException("Vorbis data is empty.");
                    }
                    CreateParentDirectory(outOggPath);
                    File.WriteAllBytes(outOggPath, vorbis.Data);
                    break;
                case ScdAdpcm adpcm:
                    TranscodeAdpcm(adpcm, entry, outOggPath, transcodeTimeLeft, quietFfmpegLog);
                    break;
                case null when entry.DataLength == 0:
                    throw new InvalidOperationException("This track has no audio data.");
                default:
                    throw new InvalidOperationException(
                        $"This track's audio format ({entry.Format}) isn't supported; only Vorbis and ADPCM can be played or extracted.");
            }
        }

        private static void TranscodeAdpcm(ScdAdpcm adpcm, ScdAudioEntry entry, string outOggPath, Func<TimeSpan>? timeLeft, bool quietLog) {
            if (adpcm.Data == null || adpcm.Data.Length == 0) throw new InvalidOperationException("ADPCM data is empty.");

            CreateParentDirectory(outOggPath);
            string wavPath = Path.Combine(Path.GetTempPath(), $"pickles-adpcm-{Guid.NewGuid():N}.wav");
            try {
                File.WriteAllBytes(wavPath, AdpcmWav.Build(adpcm.WaveHeader, adpcm.Data));

                long? loopStart = null, loopEnd = null;
                if (entry.LoopEnd > 0) {
                    loopStart = AdpcmWav.BytesToSamples(adpcm.WaveHeader, entry.LoopStart);
                    loopEnd = AdpcmWav.BytesToSamples(adpcm.WaveHeader, entry.LoopEnd);
                }

                var limit = FFMpeg.TranscodeTimeoutFor(AdpcmWav.Duration(adpcm.WaveHeader, adpcm.Data.Length));
                if (timeLeft != null) {
                    var left = timeLeft();
                    if (left < limit) limit = left > TimeSpan.FromMilliseconds(1) ? left : TimeSpan.FromMilliseconds(1);
                }
                try {
                    FFMpeg.TranscodeToOgg(wavPath, outOggPath, loopStart, loopEnd, limit, quietLog);
                }
                catch (Exception ex) when (ex is InvalidOperationException or TimeoutException) {
                    try { if (File.Exists(outOggPath)) File.Delete(outOggPath); } catch { }
                    throw new InvalidOperationException("Couldn't convert this ADPCM track: " + ex.Message, ex);
                }
            }
            finally {
                try { if (File.Exists(wavPath)) File.Delete(wavPath); } catch { }
            }
        }

        private static void CapSurround(string oggPath, Func<TimeSpan>? timeLeft = null, bool quietFfmpegLog = false) {
            if (!IsSurround(oggPath, out var length)) return;
            var limit = FFMpeg.TranscodeTimeoutFor(length);
            if (timeLeft != null) {
                var left = timeLeft();
                if (left < limit) limit = left > TimeSpan.FromMilliseconds(1) ? left : TimeSpan.FromMilliseconds(1);
            }
            try { FFMpeg.CapToStereo(oggPath, limit, quietFfmpegLog); }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException) {
                throw new InvalidOperationException("Couldn't convert this surround track: " + ex.Message, ex);
            }
        }

        // An unreadable file is not surround: whoever decodes it reports the real error.
        private static bool IsSurround(string oggPath, out TimeSpan length) {
            length = TimeSpan.Zero;
            try {
                using var probe = new NVorbis.VorbisReader(oggPath);
                length = probe.TotalTime;
                return probe.Channels > 2;
            }
            catch { return false; }
        }

        private static void CreateParentDirectory(string path) {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        }

        /// <summary>
        /// Extracts to a temp .ogg unique to this call, hands its path to <paramref name="use"/>, then deletes it.
        /// More than 2 channels come out as stereo: the callers decode with NVorbis, which reads those as noise.
        /// Unique because an ADPCM transcode takes seconds, and a shared name lets concurrent callers collide.
        /// </summary>
        public static T WithExtractedOgg<T>(string scdPath, Func<string, T> use, int audioIndex = 0) {
            string oggPath = Path.Combine(Path.GetTempPath(), $"pickles-ogg-{Guid.NewGuid():N}.ogg");
            try {
                ExtractOgg(scdPath, oggPath, audioIndex);
                CapSurround(oggPath);
                return use(oggPath);
            }
            finally {
                try { if (File.Exists(oggPath)) File.Delete(oggPath); } catch { }
            }
        }

        /// <summary>
        /// Like <see cref="WithExtractedOgg"/>, but without re-encoding: Vorbis comes out as its stored OGG, ADPCM as
        /// a WAV of its own data. For analysis that decodes the file itself (the AI score); temp files are always deleted.
        /// </summary>
        public static T WithExtractedAudioForAnalysis<T>(string scdPath, Func<string, T> use, int audioIndex = 0) {
            if (string.IsNullOrWhiteSpace(scdPath)) throw new ArgumentNullException(nameof(scdPath));
            if (!File.Exists(scdPath)) throw new FileNotFoundException("SCD file not found", scdPath);
            string copy = Path.Combine(Path.GetTempPath(), $"pickles-scd-{Guid.NewGuid():N}.scd");
            string? audio = null;
            try {
                File.Copy(scdPath, copy, true);
                var scd = ScdFile.Import(copy);
                if (scd.Audio == null || scd.Audio.Count == 0) throw new InvalidOperationException("No audio entries in SCD.");
                if (audioIndex < 0 || audioIndex >= scd.Audio.Count) throw new ArgumentOutOfRangeException(nameof(audioIndex));
                var entry = scd.Audio[audioIndex];
                if (entry.Data is ScdAdpcm adpcm) {
                    if (adpcm.Data == null || adpcm.Data.Length == 0) throw new InvalidOperationException("ADPCM data is empty.");
                    audio = Path.Combine(Path.GetTempPath(), $"pickles-adpcm-{Guid.NewGuid():N}.wav");
                    File.WriteAllBytes(audio, AdpcmWav.Build(adpcm.WaveHeader, adpcm.Data));
                }
                else {
                    audio = Path.Combine(Path.GetTempPath(), $"pickles-ogg-{Guid.NewGuid():N}.ogg");
                    WriteEntryAsOgg(entry, audio); // Vorbis only: anything else throws before a transcode
                }
                return use(audio);
            }
            finally {
                try { if (File.Exists(copy)) File.Delete(copy); } catch { }
                try { if (audio != null && File.Exists(audio)) File.Delete(audio); } catch { }
            }
        }

        /// <summary>
        /// Writes the first audio entry for decoding, with no lossy step: Vorbis as its stored bytes (<c>destNoExt.ogg</c>),
        /// ADPCM decoded to 16-bit PCM by ffmpeg (<c>destNoExt.wav</c>). Vorbis with more than 2 channels becomes a stereo
        /// WAV and sets <paramref name="surround"/>. Returns the path; throws for any other format.
        /// </summary>
        internal static string ExtractForDecode(string scdPath, string destNoExt) => ExtractForDecode(scdPath, destNoExt, out _);

        internal static string ExtractForDecode(string scdPath, string destNoExt, out bool surround) {
            surround = false;
            if (string.IsNullOrWhiteSpace(scdPath)) throw new ArgumentNullException(nameof(scdPath));
            if (!File.Exists(scdPath)) throw new FileNotFoundException("SCD file not found", scdPath);
            string copy = destNoExt + ".scd";
            string? adpcmWav = null;
            try {
                CreateParentDirectory(copy);
                File.Copy(scdPath, copy, true);
                var scd = ScdFile.Import(copy);
                if (scd.Audio == null || scd.Audio.Count == 0) throw new InvalidOperationException("No audio entries in SCD.");
                var entry = scd.Audio[0];
                if (entry.Data is ScdAdpcm adpcm) {
                    if (adpcm.Data == null || adpcm.Data.Length == 0) throw new InvalidOperationException("ADPCM data is empty.");
                    adpcmWav = destNoExt + ".adpcm.wav";
                    File.WriteAllBytes(adpcmWav, AdpcmWav.Build(adpcm.WaveHeader, adpcm.Data));
                    string pcm = destNoExt + ".wav";
                    FFMpeg.DecodeToWav(adpcmWav, pcm, FFMpeg.TranscodeTimeoutFor(AdpcmWav.Duration(adpcm.WaveHeader, adpcm.Data.Length)));
                    return pcm;
                }
                string ogg = destNoExt + ".ogg";
                WriteEntryAsOgg(entry, ogg); // Vorbis only: anything else throws before a transcode
                if (IsSurround(ogg, out var length)) {
                    surround = true;
                    string stereo = destNoExt + ".wav";
                    FFMpeg.DecodeToStereoWav(ogg, stereo, FFMpeg.TranscodeTimeoutFor(length));
                    try { File.Delete(ogg); } catch { }
                    return stereo;
                }
                return ogg;
            }
            finally {
                try { if (File.Exists(copy)) File.Delete(copy); } catch { }
                try { if (adpcmWav != null && File.Exists(adpcmWav)) File.Delete(adpcmWav); } catch { }
            }
        }

        /// <summary>
        /// Returns the OGG bytes for the specified audio entry: Vorbis exactly as stored, whatever its channels.
        /// </summary>
        public static byte[] GetOggBytes(string scdPath, int audioIndex = 0) {
            string oggPath = Path.Combine(Path.GetTempPath(), $"pickles-ogg-{Guid.NewGuid():N}.ogg");
            try {
                ExtractOgg(scdPath, oggPath, audioIndex);
                return File.ReadAllBytes(oggPath);
            }
            finally {
                try { if (File.Exists(oggPath)) File.Delete(oggPath); } catch { }
            }
        }
    }
}
