using Pickles_Playlist_Editor.Tools;
using Pickles_Playlist_Editor.Utils;
using Xunit;

namespace ScdAudioTests;

[Collection("ffmpeg")]
public sealed class EnergyDetectorTests : IDisposable
{
    private readonly AudioFixtures _fx = new();

    public EnergyDetectorTests() => Environment.CurrentDirectory = AppContext.BaseDirectory;

    public void Dispose() => _fx.Dispose();

    private static readonly EnergyFeatures F = new(-12.5, 3.25, 2100.125, 0.0625, 6.5, 11.75);

    private string Ffmpeg(string name, string args)
    {
        string path = Path.Combine(_fx.Dir, name + "-" + Guid.NewGuid().ToString("N") + ".ogg");
        AdpcmScdFixture.RunFfmpeg(args.Replace("{out}", "\"" + path + "\""));
        return path;
    }

    [Fact] // [AC-energy-score-2] [EDGE-energy-score-13]
    public void CacheFormat_ThreeStates()
    {
        var round = EnergyFeatures.Parse(F.Format());
        Assert.Equal(EnergyCacheState.Features, round.State);
        Assert.Equal(F, round.Features);
        Assert.Equal(EnergyCacheState.Silent, EnergyFeatures.Parse("e1|silent").State);
        Assert.True(EnergyFeatures.Parse("e1|silent").IsDone);
        foreach (var bad in new[] { null, "", "e0|silent", "e2|-12|3|2000|0.1|6|12", "e1|-12|3", "e1|x|3|2000|0.1|6|12", "e1|NaN|3|2000|0.1|6|12" })
        {
            Assert.Equal(EnergyCacheState.NotCached, EnergyFeatures.Parse(bad).State);
            Assert.False(EnergyFeatures.Parse(bad).IsDone);
        }
        Assert.StartsWith("e1|", F.Format());
        Assert.Equal("e1|silent", EnergyFeatures.SilentText);
    }

    [Fact] // [EDGE-energy-score-1]
    public void SilentCached_NotReanalysed()
    {
        int analysed = 0, stored = 0;
        var r = EnergyDetector.GetOrAnalyse("k", _ => EnergyFeatures.Parse("e1|silent"), () => { analysed++; return F; },
            (_, _) => stored++, CancellationToken.None);
        Assert.Equal(EnergyCacheState.Silent, r.State);
        Assert.Equal(0, analysed);
        Assert.Equal(0, stored);

        // A silent analysis is stored as such and is done from then on.
        var store = new Dictionary<string, string>();
        var first = EnergyDetector.GetOrAnalyse("k", k => EnergyFeatures.Parse(store.GetValueOrDefault(k)), () => { analysed++; return null; },
            (k, v) => store[k] = v, CancellationToken.None);
        Assert.Equal(EnergyCacheState.Silent, first.State);
        Assert.Equal("e1|silent", store["k"]);
        EnergyDetector.GetOrAnalyse("k", k => EnergyFeatures.Parse(store.GetValueOrDefault(k)), () => { analysed++; return F; },
            (k, v) => store[k] = v, CancellationToken.None);
        Assert.Equal(1, analysed);
    }

    [Fact] // [EDGE-energy-score-15] [EDGE-energy-score-40]
    public void GetOrAnalyse_FailureStoresNothing()
    {
        int stored = 0;
        Assert.Throws<InvalidDataException>(() => EnergyDetector.GetOrAnalyse("k", _ => EnergyCached.NotCached,
            () => throw new InvalidDataException("no audio decoded"), (_, _) => stored++, CancellationToken.None));
        Assert.Equal(0, stored);
    }

    [Fact] // [EDGE-energy-score-16]
    public void GetOrAnalyse_CancelledBeforeStore_StoresNothing()
    {
        using var cts = new CancellationTokenSource();
        int stored = 0;
        Assert.Throws<OperationCanceledException>(() => EnergyDetector.GetOrAnalyse("k", _ => EnergyCached.NotCached,
            () => { cts.Cancel(); return F; }, (_, _) => stored++, cts.Token));
        Assert.Equal(0, stored);

        var r = EnergyDetector.GetOrAnalyse("k", _ => EnergyCached.NotCached, () => F, (_, _) => stored++, CancellationToken.None);
        Assert.Equal(1, stored);
        Assert.Equal(F, r.Features);
    }

    [Fact] // [AC-energy-score-1] [EDGE-energy-score-1]
    public void OggAnalysis_ClickOggs_AndSilence()
    {
        var slow = EnergyOggAnalysis.Analyze(_fx.MakeClickOgg(90, 40), CancellationToken.None);
        var fast = EnergyOggAnalysis.Analyze(_fx.MakeClickOgg(150, 40), CancellationToken.None);
        Assert.NotNull(slow);
        Assert.NotNull(fast);
        Assert.True(fast!.Value.OnsetsPerSec > slow!.Value.OnsetsPerSec);
        Assert.InRange(slow.Value.OnsetsPerSec, 1.5 * 0.85, 1.5 * 1.15);
        Assert.Null(EnergyOggAnalysis.Analyze(_fx.MakeSilenceOgg(10), CancellationToken.None));
    }

    [Fact] // [EDGE-energy-score-4]
    public void OggAnalysis_NeverSeeks()
    {
        // Seeking first made NVorbis spin forever in Read on some real songs; the intro is decoded and dropped instead.
        string src = File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "Tools/EnergyOggAnalysis.cs"));
        Assert.DoesNotContain("CurrentTime", src);
        Assert.DoesNotContain("Seek", src);
        Assert.DoesNotContain(".Position =", src);
    }

    [Fact] // [EDGE-energy-score-4]
    public void OggAnalysis_SkipsIntroToBody()
    {
        // A loud intro (first 8 s of 60) is outside the 15–85% body, so it must not lift the loudness.
        string withIntro = Ffmpeg("intro", "-y -v error -f lavfi -i \"aevalsrc='if(lt(t,8),0.9*sin(2*PI*440*t),if(lt(mod(t,0.5),0.03),0.2*sin(2*PI*1000*t),0))':s=44100:d=60\" -ac 2 -c:a libvorbis -q:a 5 {out}");
        string plain = Ffmpeg("plain", "-y -v error -f lavfi -i \"aevalsrc='if(lt(mod(t,0.5),0.03),0.2*sin(2*PI*1000*t),0)':s=44100:d=60\" -ac 2 -c:a libvorbis -q:a 5 {out}");
        var a = EnergyOggAnalysis.Analyze(withIntro, CancellationToken.None)!.Value;
        var b = EnergyOggAnalysis.Analyze(plain, CancellationToken.None)!.Value;
        Assert.InRange(a.Lufs - b.Lufs, -1.0, 1.0);
    }

    [Fact] // [EDGE-energy-score-16]
    public void OggAnalysis_HonoursCancellation()
    {
        string ogg = _fx.MakeClickOgg(120, 20);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => EnergyOggAnalysis.Analyze(ogg, cts.Token));
    }

    [Fact] // [EDGE-energy-score-40]
    public void OggAnalysis_ZeroFrames_Throws()
    {
        string empty = Ffmpeg("empty", "-y -v error -f lavfi -i anullsrc=r=44100:cl=stereo -t 0 -c:a libvorbis {out}");
        var ex = Assert.Throws<InvalidDataException>(() => EnergyOggAnalysis.Analyze(empty, CancellationToken.None));
        Assert.Contains("no audio decoded", ex.Message);
    }

    [Fact] // [EDGE-energy-score-15]
    public void OggAnalysis_Unreadable_Throws_Detector_ReturnsNotCached()
    {
        string junk = Path.Combine(_fx.Dir, "junk.ogg");
        File.WriteAllBytes(junk, Enumerable.Range(0, 4096).Select(i => (byte)(i * 37)).ToArray());
        Assert.ThrowsAny<Exception>(() => EnergyOggAnalysis.Analyze(junk, CancellationToken.None));

        // GetFromSCD reads Settings (the registry), so its failure handling is checked at source level.
        string src = File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "Utils/EnergyDetector.cs")).Replace("\r\n", "\n");
        int get = src.IndexOf("internal static EnergyCached GetFromSCD", StringComparison.Ordinal);
        string body = src[get..src.IndexOf("private static EnergyCached Lookup", get, StringComparison.Ordinal)];
        Assert.Contains("catch (OperationCanceledException) { throw; }", body);
        Assert.Contains("return EnergyCached.NotCached;", body[body.IndexOf("catch (Exception ex)", StringComparison.Ordinal)..]);
    }

    [Fact] // [EDGE-energy-score-14]
    public void CacheFile_OpenOrRecreate_ReplacesCorruptFile()
    {
        string path = Path.Combine(_fx.Dir, "energy_cache_corrupt.dat");
        File.WriteAllBytes(path, new byte[] { 0xFF, 0x00, 0x13, 0x37, 0x42 });
        var d = EnergyCacheFile.OpenOrRecreate(path);
        Assert.NotNull(d);
        d!["k"] = "e1|silent";
        Assert.Equal("e1|silent", d["k"]);
    }

    [Fact] // [EDGE-energy-score-11] [EDGE-energy-score-41]
    public void Move_NormalisedKeys()
    {
        var store = new Dictionary<string, string> { [AiScoreCache.Key(@"C:\M\a.scd")] = "e1|silent" };
        string? Get(string k) => store.TryGetValue(k, out var v) ? v : null;

        // Case-only and separator-only moves are the same key: the entry stays.
        Assert.False(EnergyDetector.Move(@"C:\M\a.scd", "c:/m/A.SCD", Get, (k, v) => store[k] = v, k => store.Remove(k)));
        Assert.Equal("e1|silent", Get(AiScoreCache.Key(@"C:\M\a.scd")));

        Assert.True(EnergyDetector.Move("C:/M/a.scd", @"C:\M\b.scd", Get, (k, v) => store[k] = v, k => store.Remove(k)));
        Assert.Null(Get(AiScoreCache.Key(@"C:\M\a.scd")));
        Assert.Equal("e1|silent", Get(AiScoreCache.Key(@"C:\M\b.scd")));
        Assert.False(EnergyDetector.Move(@"C:\M\missing.scd", @"C:\M\c.scd", Get, (k, v) => store[k] = v, k => store.Remove(k)));
    }
}
