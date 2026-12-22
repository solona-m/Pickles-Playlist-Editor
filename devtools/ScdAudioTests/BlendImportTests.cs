using NVorbis;
using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Utils;
using Xunit;

namespace ScdAudioTests;

public sealed class BlendImportTests : IDisposable
{
    private readonly AdpcmScdFixture fx = new();

    public void Dispose() => fx.Dispose();

    private static string Root() => RuntimeTargetTests.RepoRoot();
    private static string Src(string rel) => File.ReadAllText(Path.Combine(Root(), rel)).Replace("\r\n", "\n");

    private static string Method(string src, string signature)
    {
        int i = src.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(i >= 0, "not found: " + signature);
        int open = src.IndexOf('{', i), depth = 0;
        for (int j = open; j < src.Length; j++)
        {
            if (src[j] == '{') depth++;
            else if (src[j] == '}' && --depth == 0) return src[i..(j + 1)];
        }
        return src[i..];
    }

    private static int Count(string s, string needle) => (s.Length - s.Replace(needle, "").Length) / needle.Length;

    [Fact] // [AC-dj-blend-8] [EDGE-dj-blend-33]
    public void BlendImport_NoTrim_OneEncode()
    {
        const string f = "loudnorm=I=-5";
        Assert.Equal(f, FFMpeg.WithTrim(f, false));
        string trimmed = FFMpeg.WithTrim(f, true);
        Assert.StartsWith("silenceremove=", trimmed);
        Assert.EndsWith("," + f, trimmed);

        string ffmpeg = Src("Utils/FFMpeg.cs");
        string convert = Method(ffmpeg, "public static void ConvertToOgg(");
        Assert.Equal(1, Count(convert, "Run("));
        Assert.Equal(1, Count(convert, "libvorbis"));
        Assert.Contains("BuildNormalizeFilter(sourcePath, allowTrimSilence)", convert);
        string build = Method(ffmpeg, "private static string BuildNormalizeFilter(");
        Assert.Contains("-f null -", build);
        Assert.Contains("WithTrim(filter, allowTrimSilence && Settings.TrimSilence)", build);

        // ForBlend is threaded Playlist → ScdFile.Import → ImportWav → ConvertWavToOgg → ConvertToOgg.
        Assert.Equal(new ImportOptions("Mix", false, false), ImportOptions.ForBlend("Mix"));
        Assert.Contains("ScdFile.Import(file, options?.TrimSilence ?? true)", Src("Playlist.cs"));
        Assert.Matches(@"ImportWav\([^)]*trimSilence\)", Src("ScdFormat/ScdFile.cs"));
        Assert.Matches(@"ConvertWavToOgg\([^)]*trimSilence\s*\)", Src("ScdFormat/Music/Data/ScdVorbis.cs"));
        Assert.Contains("FFMpeg.ConvertToOgg(wavPath, oggName, normalize, trimSilence);", Src("ScdFormat/Utils/ScdUtils.cs"));
    }

    [Fact] // [AC-dj-blend-8] [EDGE-dj-blend-33]
    public void BlendImport_NoTrim_KeepsLeadSilence()
    {
        var t = new BlendTrack { Bpm = 128, Seconds = 6, LeadSilenceSec = 2 };
        string wav = t.WriteWav(fx.Dir);
        double input = new NAudio.Wave.WaveFileReader(wav).Using(r => r.TotalTime.TotalSeconds);
        string ogg = fx.PathFor("out.ogg");
        FFMpeg.ConvertToOgg(wav, ogg, normalize: true, allowTrimSilence: false);
        using (var vr = new VorbisReader(ogg))
            Assert.InRange(vr.TotalTime.TotalSeconds, input + 5 - 0.15, input + 5 + 0.15);
        // Not vacuous: with the user's Trim Silence on, the same call allowing a trim drops the 2 s lead.
        if (Settings.TrimSilence)
        {
            string trimmed = fx.PathFor("trimmed.ogg");
            FFMpeg.ConvertToOgg(wav, trimmed, normalize: true, allowTrimSilence: true);
            using var tr = new VorbisReader(trimmed);
            Assert.True(tr.TotalTime.TotalSeconds < input + 5 - 1.5, $"{tr.TotalTime.TotalSeconds:0.00} s");
        }
    }

    [Fact] // [EDGE-dj-blend-5] [AC-name-from-tags-5]
    public void BlendImport_SongNameOverride_AvoidDeviceName()
    {
        string add = Method(Src("Playlist.cs"), "static Option AddFiles(");
        Assert.Contains("string filenameroot = ImportOptionName(options?.SongName, Settings.NameSongsFromTags,", add);
        Assert.Contains("options?.SongName is { } named ? AvoidDeviceName(SanitizeFileName(named)) : ImportScdStem(file)", add);
    }
}

internal static class DisposableExtensions
{
    public static TResult Using<T, TResult>(this T disposable, Func<T, TResult> f) where T : IDisposable
    {
        using (disposable) return f(disposable);
    }
}
