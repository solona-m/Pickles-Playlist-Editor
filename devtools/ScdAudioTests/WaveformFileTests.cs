using System.Text;
using System.Text.Json;
using Pickles_Playlist_Editor.Tools;
using Xunit;

namespace ScdAudioTests;

public sealed class WaveformFileTests
{
    private static string Arr(int n, string v = "7") => "[" + string.Join(",", Enumerable.Repeat(v, n)) + "]";

    private static string Doc(string format = "\"pickles-waveform\"", string version = "1", string rate = "44100",
        string frames = "10584000", string? peak = null, string? rms = null, string extra = "") =>
        $"{{\"format\":{format},\"version\":{version},\"sampleRate\":{rate},\"frames\":{frames},\"peak\":{peak ?? Arr(1024)},\"rms\":{rms ?? Arr(1024)}{extra}}}";

    [Fact] // [AC-song-waveform-1] [EDGE-song-waveform-30]
    public void Serialize_ShapeMatchesContract()
    {
        var peak = Enumerable.Range(0, 1024).Select(i => (byte)(i % 256)).ToArray();
        var rms = Enumerable.Range(0, 1024).Select(i => (byte)(255 - i % 256)).ToArray();
        var env = new WaveformEnvelope(44100, 10_000_000_000L, peak, rms);
        byte[] bytes = WaveformFile.Serialize(env);
        Assert.Equal((byte)'{', bytes[0]);
        using var doc = JsonDocument.Parse(bytes);
        Assert.Equal(new[] { "format", "version", "sampleRate", "frames", "peak", "rms" },
            doc.RootElement.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(JsonValueKind.Array, doc.RootElement.GetProperty("peak").ValueKind);
        Assert.All(doc.RootElement.GetProperty("rms").EnumerateArray(), e => Assert.Equal(JsonValueKind.Number, e.ValueKind));
        Assert.Equal(1, doc.RootElement.GetProperty("version").GetInt32());
        var back = WaveformFile.TryParse(bytes)!;
        Assert.Equal(env.Frames, back.Frames);
        Assert.Equal(peak, back.Peak);
        Assert.Equal(rms, back.Rms);
        Assert.InRange(bytes.Length, 1, WaveformFile.MaxBytes);
    }

    public static TheoryData<string> Invalid() => new()
    {
        Doc(format: "\"Pickles-Waveform\""),
        Doc(format: "1"),
        Doc(version: "2"), Doc(version: "\"1\""), Doc(version: "1.0"),
        Doc(rate: "0"), Doc(rate: "-1"), Doc(rate: "44100.5"),
        Doc(frames: "0"), Doc(frames: "-3"),
        Doc(rms: Arr(1023)),
        Doc(peak: Arr(15), rms: Arr(15)),
        Doc(peak: Arr(8193), rms: Arr(8193)),
        Doc(peak: "[256" + Arr(1023)[0..^1].Replace("[", ",") + "]"),
        Doc(peak: Arr(1024, "-1")), Doc(peak: Arr(1024, "1.5")), Doc(peak: Arr(1024, "\"3\"")),
        Doc(peak: "\"AAEC\""),
        Doc(extra: ",\"peak\":" + Arr(1024)),
        "{\"format\":\"pickles-waveform\",\"version\":1}",
        "{\"format\":",
        "[1,2,3]",
    };

    [Theory] // [AC-song-waveform-9] [EDGE-song-waveform-24]
    [MemberData(nameof(Invalid))]
    public void TryParse_RejectsInvalid(string json) => Assert.Null(WaveformFile.TryParse(Encoding.UTF8.GetBytes(json)));

    [Fact] // [AC-song-waveform-9] [EDGE-song-waveform-24]
    public void TryParse_AcceptsExtrasEdgesAndBom()
    {
        Assert.NotNull(WaveformFile.TryParse(Encoding.UTF8.GetBytes(Doc(extra: ",\"note\":{\"a\":1}"))));
        Assert.NotNull(WaveformFile.TryParse(Encoding.UTF8.GetBytes(Doc(peak: Arr(16), rms: Arr(16)))));
        Assert.NotNull(WaveformFile.TryParse(Encoding.UTF8.GetBytes(Doc(peak: Arr(8192, "1"), rms: Arr(8192, "1")))));
        var bom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(Doc())).ToArray();
        Assert.NotNull(WaveformFile.TryParse(bom));
    }

    [Fact] // [AC-song-waveform-9] [EDGE-song-waveform-24]
    public void TryRead_SizeCap()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wf-file-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string big = Path.Combine(dir, "big.json");
            string json = Doc(extra: ",\"pad\":\"" + new string('x', 65536) + "\"");
            File.WriteAllText(big, json);
            Assert.Null(WaveformFile.TryParse(Encoding.UTF8.GetBytes(json)));
            Assert.Null(WaveformFile.TryRead(big));
            string ok = Path.Combine(dir, "ok.json");
            File.WriteAllText(ok, Doc());
            Assert.NotNull(WaveformFile.TryRead(ok));
            Assert.Null(WaveformFile.TryRead(Path.Combine(dir, "missing.json")));
        }
        finally { Directory.Delete(dir, true); }
    }
}
