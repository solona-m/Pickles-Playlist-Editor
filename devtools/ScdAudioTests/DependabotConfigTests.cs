using System.Text.RegularExpressions;
using Xunit;

namespace ScdAudioTests;

// #17: the Windows App SDK is never proposed by Dependabot, so it can't auto-merge unchecked.
public class DependabotConfigTests
{
    private static string Root() => RuntimeTargetTests.RepoRoot();
    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Root() }.Concat(parts).ToArray())).Replace("\r\n", "\n");
    private static string Config() => Read(".github", "dependabot.yml");

    private static string Block(string config, string ecosystem)
    {
        int start = config.IndexOf("  - package-ecosystem: " + ecosystem, StringComparison.Ordinal);
        Assert.True(start >= 0, ecosystem);
        int next = config.IndexOf("\n  - package-ecosystem:", start + 1, StringComparison.Ordinal);
        return next < 0 ? config[start..] : config[start..next];
    }

    private static List<string> IgnoredNames(string block) =>
        Regex.Matches(block, "- dependency-name: \"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();

    private static bool Glob(string name, string pattern) => Regex.IsMatch(name, "^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$");

    [Fact] // [AC-gh-18-29-17-known-issues-8]
    public void Dependabot_IgnoresWindowsAppSdk()
    {
        string nuget = Block(Config(), "nuget");
        var m = Regex.Match(nuget, "- dependency-name: \"Microsoft\\.WindowsAppSDK\\*\"\n(?<rest>(?:[^\n]*\n){0,2})");
        Assert.True(m.Success);
        Assert.DoesNotContain("versions:", m.Groups["rest"].Value);
        Assert.DoesNotContain("update-types:", m.Groups["rest"].Value);
        string csproj = Read("Pickles Playlist Editor.csproj");
        var sdkRefs = Regex.Matches(csproj, "PackageReference Include=\"(Microsoft\\.WindowsAppSDK[^\"]*)\"").Select(x => x.Groups[1].Value).ToList();
        Assert.NotEmpty(sdkRefs);
        Assert.All(sdkRefs, r => Assert.True(Glob(r, "Microsoft.WindowsAppSDK*"), r));
    }

    [Fact] // [AC-gh-18-29-17-known-issues-8]
    public void Dependabot_OtherPackagesUnchanged()
    {
        string config = Config();
        string nuget = Block(config, "nuget");
        Assert.Equal(new[] { "Velopack", "Microsoft.WindowsAppSDK*" }, IgnoredNames(nuget));
        Assert.Contains("nuget-minor-patch:", nuget);
        Assert.Contains("target-branch: \"test\"", nuget);
        foreach (var d in new[] { "\"/\"", "\"/devtools/ScdAudioTests\"", "\"/devtools/TexHarness\"", "\"/devtools/AnimHarness\"", "\"/devtools/TmbHarness\"" })
            Assert.Contains("- " + d, nuget);
        Assert.DoesNotContain("ignore:", Block(config, "github-actions"));
        string automerge = Read(".github", "workflows", "dependabot-automerge.yml");
        Assert.Contains("if: github.event.pull_request.user.login == 'dependabot[bot]' && contains(fromJSON('[\"version-update:semver-minor\", \"version-update:semver-patch\"]'), needs.meta.outputs.update-type)", automerge);
        Assert.Contains("Velopack and the Windows App SDK are not proposed at all", automerge);
    }

    [Fact] // [EDGE-gh-18-29-17-known-issues-20]
    public void Dependabot_DefaultBranchNoteKept()
    {
        Assert.Contains("GitHub reads this file from the DEFAULT branch only", Config());
    }
}
