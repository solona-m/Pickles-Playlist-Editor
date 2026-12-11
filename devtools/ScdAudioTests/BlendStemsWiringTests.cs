using System.Text.RegularExpressions;
using Xunit;

namespace ScdAudioTests;

/// <summary>Source-level wiring of Blend's AI stems (UI code can't run headless here).</summary>
public class BlendStemsWiringTests
{
    private static string Root() => RuntimeTargetTests.RepoRoot();
    private static string Src(string rel) => File.ReadAllText(Path.Combine(Root(), rel)).Replace("\r\n", "\n");

    internal static string Method(string src, string signature)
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

    internal static int At(string s, string needle, int from = 0)
    {
        int i = s.IndexOf(needle, from, StringComparison.Ordinal);
        Assert.True(i >= 0, "not found: " + needle);
        return i;
    }

    [Fact] // [AC-blend-ai-stems-10]
    public void Licence_ShippedAndNoticed()
    {
        string lic = Src("licenses/Demucs-MIT.txt");
        Assert.StartsWith("MIT License", lic);
        Assert.Contains("Copyright (c) Meta Platforms, Inc. and affiliates.", lic);
        Assert.Contains(@"<None Include=""licenses\*.txt"" CopyToOutputDirectory=""PreserveNewest"" />", Src("Pickles Playlist Editor.csproj"));
        string notices = Src("THIRD-PARTY-NOTICES.md");
        Assert.Contains("## HTDemucs model (downloaded only when Blend uses AI stems)", notices);
        Assert.Contains("licenses/Demucs-MIT.txt", notices);
        Assert.Contains("8726e21a993978c7ba086d3872e7608d7d5bfca646ca4aca459ffda844faa8b4", notices);
        string check = Src("devtools/CheckBuildOutput.ps1");
        Assert.Contains("'Demucs-MIT.txt'", check);
        Assert.Contains("no model files in payload", check);
        string notes = Src("devtools/aiscan/release-notes.md");
        Assert.Contains("## HTDemucs model (`htdemucs.onnx`, tag `aiscan-v2`)", notes);
        Assert.Contains("Copyright (c) Meta Platforms, Inc. and affiliates.", notes);
        Assert.Contains("--title \"AI assets ($env:TAG)\"", Src(".github/workflows/upload-aiscan.yml"));
    }

    [Fact] // [AC-blend-ai-stems-10]
    public void ExportScript_PinsAndTolerances()
    {
        string s = Src("devtools/aiscan/export_htdemucs.py");
        Assert.Contains("https://dl.fbaipublicfiles.com/demucs/hybrid_transformer/955717e8-8726e21a.th", s);
        Assert.Contains("check_hash=True", s);
        Assert.Contains("set_fastpath_enabled(False)", s);
        Assert.Contains("opset_version=17", s);
        Assert.Contains("d_spec > 5e-4 or d_time > 1e-4", s);
        Assert.Contains("DEMUCS_VERSION = \"4.1.0\"", s);
        Assert.Contains("from demucs.states import load_model", s);
        Assert.Contains("input_names=[\"mix\", \"spec\"], output_names=[\"time\", \"spec_out\"]", s);
        Assert.Matches(new Regex(@"out \* std\)\.numpy\(\)"), Src("devtools/aiscan/make_stems_reference.py")); // no +mean on stems
    }
}
