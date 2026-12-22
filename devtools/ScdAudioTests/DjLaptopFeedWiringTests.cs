using System.Xml.Linq;
using Xunit;

namespace ScdAudioTests;

/// <summary>The laptop feed switch is wired into the Pictures dialog, its strings and the README.</summary>
public class DjLaptopFeedWiringTests
{
    private static string Src(string rel) =>
        File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), rel)).Replace("\r\n", "\n");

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

    private static string Dialog => Src("ui/TexturesDialog.xaml.cs");

    private static int At(string text, string needle)
    {
        int i = text.IndexOf(needle, StringComparison.Ordinal);
        Assert.True(i >= 0, "not found: " + needle);
        return i;
    }

    private static readonly string[] Locales = { "en-US", "de-DE", "es-ES", "fr-FR", "nl-NL", "sv-SE", "zh-Hans" };

    [Fact] // [AC-v6-laptop-feed-4]
    public void Wiring_CardLineAndRestore()
    {
        string src = Dialog;
        Assert.Contains("if (card.Key == \"v6laptop\" && card.FeedOff) text += \"\\n\" + AppStrings.TexturesLaptopFeedOff;",
            Method(src, "private static string StateText("));
        Assert.Contains("card.Key == \"v6laptop\" && card.FeedOff", Method(src, "private static bool CanRestore("));
        Assert.Contains("DjBoothEffects.Status(", Method(src, "private async Task UseModAsync("));

        // Read before the redraw loop, so the first apply already shows the line.
        string apply = Method(src, "private async Task ApplyAsync(");
        Assert.True(At(apply, "await ReadBoothAsync();") < At(apply, "foreach (var card in _cards.Values)"));
        Assert.Contains("await ReadBoothAsync();", apply[At(apply, "finally")..]);

        string restore = Method(src, "private async Task RestoreAsync(");
        string fin = restore[restore.LastIndexOf("finally", StringComparison.Ordinal)..];
        Assert.True(At(fin, "await ReadBoothAsync();") < At(fin, "await RefreshCardAsync(c);"));

        // Every FeedOff that is not a reset comes from a booth status read off disk.
        var sets = System.Text.RegularExpressions.Regex.Matches(src, @"FeedOff = (?!false;)([^\n]*)");
        Assert.NotEmpty(sets);
        Assert.All(sets, m => Assert.StartsWith("booth is {", m.Groups[1].Value));
        Assert.Contains("_booth = v6 == null ? null : await Task.Run(() => DjBoothEffects.Status(v6));",
            Method(src, "private async Task ReadBoothAsync("));
    }

    [Fact] // [AC-v6-laptop-feed-7] [EDGE-v6-laptop-feed-19]
    public void Wiring_TableRescanAfterFeedWrites()
    {
        string src = Dialog;
        string apply = Method(src, "private async Task ApplyAsync(");
        Assert.True(At(apply, "DjLaptopFeed.Hide(target)") < At(apply, "if (feed.Written > 0) await RescanTableAsync(_cards[\"table\"]);"));
        Assert.Contains("if (results.Keys.Any(c => c.Key == \"laptop\")) await RescanTableAsync(_cards[\"laptop\"]);", apply);

        string restore = Method(src, "private async Task RestoreAsync(");
        Assert.True(At(restore, "DjLaptopFeed.Restore(target)") < At(restore, "if (feedWritten > 0) await RescanTableAsync(_cards[\"table\"]);"));
        Assert.Contains("if (feedFiles > 0) DjTextures.Reload(_modFolder);", restore);
    }

    [Fact] // [AC-v6-laptop-feed-8]
    public void Strings_FeedKeysInAllLocales()
    {
        foreach (string locale in Locales)
        {
            var doc = XDocument.Parse(Src($"Strings/{locale}/Resources.resw"));
            string Value(string key) => doc.Root!.Elements("data").Single(d => (string?)d.Attribute("name") == key).Element("value")!.Value;
            Assert.False(string.IsNullOrWhiteSpace(Value("Textures_LaptopFeedOff")), locale);
            string failed = Value("Textures_LaptopFeedFailed");
            Assert.Contains("{0}", failed);
            Assert.Contains("{1}", failed);
        }
        Assert.Contains("TexturesLaptopFeedOff => _r.GetString(\"Textures_LaptopFeedOff\")", Src("ui/AppStrings.cs"));
        Assert.Contains("The mod plays an animated feed over the laptop screen on its Venue Setup stages and Street Sessions booths", Src("README.md"));
        Assert.DoesNotContain("AppStrings", Src("Utils/DjLaptopFeed.cs"));
    }

    [Fact] // [EDGE-v6-laptop-feed-14]
    public void Wiring_FeedRestoreNotGatedOnCustomised()
    {
        string restore = Method(Dialog, "private async Task RestoreAsync(");
        int customised = At(restore, "if (restored && target.IsCustomised)");
        int feed = At(restore, "if (restored && card.Key == \"v6laptop\")");
        Assert.True(customised < feed);
        Assert.True(At(restore, "DjTextures.Restore(target, out message);") < feed);
        Assert.True(feed < At(restore, "DjLaptopFeed.Restore(target)"));
    }

    [Fact] // [EDGE-v6-laptop-feed-11] [EDGE-v6-laptop-feed-17]
    public void Wiring_FeedThrowIsANote()
    {
        foreach (var (method, call) in new[] { ("private async Task ApplyAsync(", "DjLaptopFeed.Hide(target)"), ("private async Task RestoreAsync(", "DjLaptopFeed.Restore(target)") })
        {
            string body = Method(Dialog, method);
            int at = At(body, call);
            int open = body.LastIndexOf("try", at, StringComparison.Ordinal);
            int katch = body.IndexOf("catch (Exception ex)", at, StringComparison.Ordinal);
            Assert.True(open >= 0 && katch > at, method);
            Assert.Contains("notes.Add(AppStrings.TexturesLaptopFeedFailed(target.Relative, ex.Message));", body[katch..(katch + 300)]);
        }
    }

    [Fact] // [EDGE-v6-laptop-feed-15]
    public void Wiring_FeedOnlyForV6Laptop()
    {
        string src = Dialog;
        string apply = Method(src, "private async Task ApplyAsync(");
        Assert.True(At(apply, "if (card.Key == \"v6laptop\")") < At(apply, "DjLaptopFeed.Hide(target)"));
        string load = Method(src, "private async Task UseModAsync(");
        Assert.True(At(load, "found.FirstOrDefault(t => t.Surface.Key == \"v6laptop\")") < At(load, "DjBoothEffects.Status("));
        Assert.Contains("var booth = v6 != null ? DjBoothEffects.Status(v6) : null;", load);
    }

    [Fact] // [EDGE-v6-laptop-feed-16]
    public void Wiring_HideOnlyAfterApplySucceeded()
    {
        string apply = Method(Dialog, "private async Task ApplyAsync(");
        int fails = At(apply, "if (!applied)");
        int hide = At(apply, "DjLaptopFeed.Hide(target)");
        Assert.True(At(apply, "DjTextures.Apply(target, picture, fit") < fails);
        Assert.True(fails < hide);
        Assert.Contains("continue;", apply[fails..hide]);
    }

    [Fact] // [EDGE-v6-laptop-feed-21]
    public void Wiring_FeedOffResetOnLoad()
    {
        string src = Dialog;
        string load = Method(src, "private async Task UseModAsync(");
        int reset = At(load, "card.FeedOff = false;");
        int assign = At(load, "ApplyBooth(booth);");
        Assert.True(reset < assign);
        Assert.DoesNotContain("FeedOff = false", load[assign..]);
        Assert.Contains("card.FeedOff = false;", Method(src, "private void ShowPicker("));
    }

    [Fact] // [EDGE-v6-laptop-feed-26]
    public void Wiring_MissingTargetLogsOnly()
    {
        string load = Method(Dialog, "private async Task UseModAsync(");
        int has = At(load, "if (v6Laptop == null && DjLaptopFeed.HasState(folder))");
        Assert.Contains("Logger.LogWarn(", load[has..(has + 200)]);
        Assert.DoesNotContain("DjLaptopFeed.Restore", load);
        Assert.DoesNotContain("DjLaptopFeed.Hide", load);
    }
}
