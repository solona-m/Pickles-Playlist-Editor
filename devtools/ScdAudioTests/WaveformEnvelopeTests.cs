using Pickles_Playlist_Editor.Tools;
using Xunit;

namespace ScdAudioTests;

public sealed class WaveformEnvelopeTests
{
    private sealed class FakeSource(float[] samples, int channels, long declared, Action? onRead = null) : IWaveformSource
    {
        private int _pos;
        public int Channels => channels;
        public int SampleRate => 44100;
        public long DeclaredFrames => declared;
        public int Read(float[] buffer, int offset, int count)
        {
            onRead?.Invoke();
            int n = Math.Min(count, samples.Length - _pos);
            Array.Copy(samples, _pos, buffer, offset, n);
            _pos += n;
            return n;
        }
        public void Dispose() { }
    }

    private static WaveformEnvelope Build(float[] interleaved, int channels, int chunkFrames)
    {
        long frames = interleaved.Length / channels;
        var b = new WaveformEnvelopeBuilder(channels, 44100, frames);
        for (int i = 0; i < interleaved.Length; i += chunkFrames * channels)
            b.Add(interleaved.AsSpan(i, Math.Min(chunkFrames * channels, interleaved.Length - i)));
        return b.Finish();
    }

    private static float[] Sine(int frames, double amp) =>
        Enumerable.Range(0, frames).Select(n => (float)(amp * Math.Sin(2 * Math.PI * 441 * n / 44100.0))).ToArray();

    [Theory] // [EDGE-song-waveform-2]
    [InlineData(1030)]
    [InlineData(5000)]
    public void BucketBoundaries_Impulses(int F)
    {
        const int N = 1024;
        foreach (int i in new[] { 0, 1, 5, 511, 1022, 1023 })
        {
            long start = (long)i * F / N, end = (long)(i + 1) * F / N;
            foreach (long k in new[] { start, end - 1 })
            {
                var s = new float[F];
                s[k] = 1f;
                var env = Build(s, 1, 4096);
                for (int b = 0; b < N; b++)
                {
                    bool inside = (long)b * F / N <= k && k < (long)(b + 1) * F / N;
                    Assert.Equal(inside ? 255 : 0, env.Peak[b]);
                }
            }
        }
        var noise = Enumerable.Range(0, F).Select(n => (float)Math.Sin(n * 0.37) * 0.8f).ToArray();
        var whole = Build(noise, 1, 4096);
        foreach (int chunk in new[] { 1, 7 })
        {
            var e = Build(noise, 1, chunk);
            Assert.Equal(whole.Peak, e.Peak);
            Assert.Equal(whole.Rms, e.Rms);
        }
    }

    [Fact] // [EDGE-song-waveform-2]
    public void Quantisation_SyntheticSignals()
    {
        const int F = 1024 * 100 * 2;
        var silence = Build(new float[F], 1, 4096);
        Assert.All(silence.Peak, p => Assert.Equal(0, p));
        Assert.All(silence.Rms, p => Assert.Equal(0, p));

        var square = Build(Enumerable.Range(0, F).Select(n => n % 2 == 0 ? 1f : -1f).ToArray(), 1, 4096);
        Assert.All(square.Peak, p => Assert.Equal(255, p));
        Assert.All(square.Rms, p => Assert.Equal(255, p));

        var sine = Build(Sine(F, 0.5), 1, 4096);
        Assert.All(sine.Peak, p => Assert.Equal(128, p));
        Assert.All(sine.Rms, p => Assert.Equal(90, p));

        Assert.Equal(128, WaveformEnvelopeBuilder.Quantise(127.5 / 255));
        Assert.Equal(255, WaveformEnvelopeBuilder.Quantise(1.7));
        Assert.Equal(0, WaveformEnvelopeBuilder.Quantise(-0.2));
    }

    [Fact] // [EDGE-song-waveform-17]
    public void Stereo_AllChannels()
    {
        const int F = 1024 * 100 * 2;
        var right = Sine(F, 0.5);
        var stereo = new float[F * 2];
        for (int n = 0; n < F; n++) stereo[2 * n + 1] = right[n];
        var env = Build(stereo, 2, 4096);
        Assert.All(env.Peak, p => Assert.Equal(128, p));
        Assert.All(env.Rms, p => Assert.Equal(64, p));
        Assert.Equal(Build(right, 1, 4096).Rms, Build(right, 1, 333).Rms);
    }

    [Fact] // [AC-song-waveform-6] [EDGE-song-waveform-1]
    public void ShortStream_NoEnvelope()
    {
        var s = new float[1023];
        Assert.Null(WaveformDecode.FromSource(() => new FakeSource(s, 1, 1023), CancellationToken.None));
        Assert.Null(WaveformDecode.FromSource(() => new FakeSource(s, 1, 5000), CancellationToken.None));
    }

    [Theory] // [EDGE-song-waveform-15]
    [InlineData(2000, 3000)]
    [InlineData(3000, 2000)]
    [InlineData(500, 3000)]
    public void DeclaredFramesMismatch_SecondPass(long declared, int actual)
    {
        int opens = 0;
        var s = Enumerable.Range(0, actual).Select(n => n == actual - 1 ? 1f : 0f).ToArray();
        var env = WaveformDecode.FromSource(() => { opens++; return new FakeSource(s, 1, declared); }, CancellationToken.None);
        Assert.NotNull(env);
        Assert.Equal(actual, env!.Frames);
        Assert.Equal(2, opens);
        Assert.Equal(255, env.Peak[1023]); // the last frame lands in the last bucket
    }

    [Fact] // [EDGE-song-waveform-15]
    public void DeclaredFramesMismatch_Twice_Throws()
    {
        int opens = 0;
        Assert.Throws<InvalidDataException>(() => WaveformDecode.FromSource(() =>
        {
            opens++;
            return new FakeSource(new float[opens == 1 ? 3000 : 4000], 1, 2000);
        }, CancellationToken.None));
    }

    [Fact] // [AC-song-waveform-6] [EDGE-song-waveform-4]
    public void Decode_CancelledMidStream_Throws()
    {
        using var cts = new CancellationTokenSource();
        int reads = 0;
        var s = new float[100_000];
        Assert.ThrowsAny<OperationCanceledException>(() => WaveformDecode.FromSource(
            () => new FakeSource(s, 1, s.Length, () => { if (++reads == 3) cts.Cancel(); }), cts.Token));
    }
}
