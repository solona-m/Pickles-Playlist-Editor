using Pickles_Playlist_Editor.Utils.Blend;
using Xunit;
using Xunit.Abstractions;

namespace ScdAudioTests;

public sealed class BlendStretcherTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "scd-audio-tests", "stretch-" + Guid.NewGuid().ToString("N"));
    private readonly ITestOutputHelper _out;

    public BlendStretcherTests(ITestOutputHelper output) { _out = output; Directory.CreateDirectory(_dir); }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Explore_Offsets()
    {
        var track = new BlendTrack { Bpm = 120, Seconds = 30, FirstBeatSec = 1.0, AccentDownbeat = false };
        string wav = track.WriteWav(_dir);
        foreach (double f in new[] { 0.92, 1.0, 1.08 })
        {
            using var src = AudioSource.Open(wav, 44100);
            var st = new TempoStretcher(44100);
            long start = (long)Math.Round(track.BeatTimes[10] * 44100);
            st.Begin(src, start, f);
            var buf = new float[44100 * 4 * 2];
            st.Read(buf);
            var on = BlendWav.ToneOnsets(buf, 44100, 1000);
            _out.WriteLine($"f={f} onsets: " + string.Join(", ", on.Take(5).Select(t => (t * 1000).ToString("0.0"))) + " expected step " + (500 / f).ToString("0.0"));
        }
        // reference raw
        using (var src = AudioSource.Open(wav, 44100))
        {
            long start = (long)Math.Round(track.BeatTimes[10] * 44100);
            var buf = new float[44100 * 4 * 2];
            src.ReadAt(start, buf);
            var on = BlendWav.ToneOnsets(buf, 44100, 1000);
            _out.WriteLine("raw onsets: " + string.Join(", ", on.Take(5).Select(t => (t * 1000).ToString("0.0"))));
        }
    }
}
