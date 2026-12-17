using System.Xml.Linq;
using Xunit;

namespace ScdAudioTests;

/// <summary>The V6 booth cards are wired into the Pictures dialog, its strings and the README.</summary>
public class DjTextureV6WiringTests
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

    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static XElement Named(XDocument doc, string name) =>
        doc.Descendants().Single(e => (string?)e.Attribute(X + "Name") == name);

    private static readonly string[] Locales = { "en-US", "de-DE", "es-ES", "fr-FR", "nl-NL", "sv-SE", "zh-Hans" };

    private static readonly string[] Keys =
    {
        "V6SectionTitle.Text", "ScreenCardTitle.Text", "V6LaptopCardTitle.Text",
        "FitFill4.Content", "FitWhole4.Content", "FitStretch4.Content",
        "FitFill5.Content", "FitWhole5.Content", "FitStretch5.Content",
        "ChooseScreenPictureButton.Content", "RestoreScreenPictureButton.Content",
        "ChooseV6LaptopPictureButton.Content", "RestoreV6LaptopPictureButton.Content",
        "Textures_OptionNeeded", "Textures_ScreenAlreadySquashed",
    };

    [Fact] // [AC-v6-booth-pictures-1]
    public void Wiring_XamlHasV6Cards()
    {
        var doc = XDocument.Parse(Src("ui/TexturesDialog.xaml"));
        var section = Named(doc, "V6Section");
        Assert.Equal("Collapsed", (string?)section.Attribute("Visibility"));
        foreach (var (prefix, key) in new[] { ("Screen", "screen"), ("V6Laptop", "v6laptop") })
        {
            foreach (string part in new[] { "DropTarget", "Preview", "State", "Fit", "Choose", "Restore" })
                Assert.Contains(section.Descendants(), e => (string?)e.Attribute(X + "Name") == prefix + part);
            var drop = Named(doc, prefix + "DropTarget");
            Assert.Equal(key, (string?)drop.Attribute("Tag"));
            Assert.Equal("Preview_Drop", (string?)drop.Attribute("Drop"));
            Assert.Equal("Preview_DragOver", (string?)drop.Attribute("DragOver"));
            Assert.Equal("Choose_Click", (string?)Named(doc, prefix + "Choose").Attribute("Click"));
            Assert.Equal("Restore_Click", (string?)Named(doc, prefix + "Restore").Attribute("Click"));
            Assert.Equal(key, (string?)Named(doc, prefix + "Fit").Attribute("Tag"));
        }
        Assert.Equal("Collapsed", (string?)Named(doc, "ScreenOptionNote").Attribute("Visibility"));

        var uids = doc.Descendants().Select(e => (string?)e.Attribute(X + "Uid")).Where(u => u != null).ToHashSet();
        foreach (string key in Keys.Where(k => k.Contains('.')))
            Assert.Contains(key[..key.IndexOf('.')], uids);
    }

    [Fact] // [AC-v6-booth-pictures-1] [AC-v6-booth-pictures-4]
    public void Wiring_DialogRegistersAndShows()
    {
        string cs = Src("ui/TexturesDialog.xaml.cs");
        Assert.Contains("_cards[\"screen\"] = new Card", cs);
        Assert.Contains("_cards[\"v6laptop\"] = new Card", cs);
        string load = Method(cs, "private async Task UseModAsync(");
        Assert.Contains("V6Section.Visibility = DjTextureScan.ShowsV6Booth(targets, problems)", load);
        Assert.Contains("_cards[\"screen\"].Target?.RequiredOption is { } required", load);
        Assert.Contains("AppStrings.TexturesOptionNeeded(required.Group, required.Option)", load);
    }

    [Fact] // [EDGE-v6-booth-pictures-17]
    public void Wiring_SquashHint()
    {
        var doc = XDocument.Parse(Src("ui/TexturesDialog.xaml"));
        Assert.Equal("Collapsed", (string?)Named(doc, "ScreenSquashHint").Attribute("Visibility"));

        string cs = Src("ui/TexturesDialog.xaml.cs");
        Assert.Contains("UpdateSquashHint(card);", Method(cs, "private async Task TakePictureAsync("));
        Assert.Contains("UpdateSquashHint(card);", Method(cs, "private async void Fit_SelectionChanged("));
        string update = Method(cs, "private void UpdateSquashHint(");
        Assert.Contains("SelectedFit(card) != FitMode.Stretch", update);
        Assert.Contains("LooksPreSquashed(picked.Width, picked.Height)", update);
        Assert.Contains("AppStrings.TexturesScreenAlreadySquashed", Method(cs, "private void ShowSquashHint("));

        // Reset on every load, after the busy guard and before any card gets its target.
        string load = Method(cs, "private async Task UseModAsync(");
        int guard = load.IndexOf("if (_busy) return;", StringComparison.Ordinal);
        int hint = load.IndexOf("ScreenSquashHint.Visibility = Visibility.Collapsed;", StringComparison.Ordinal);
        int note = load.IndexOf("ScreenOptionNote.Visibility = Visibility.Collapsed;", StringComparison.Ordinal);
        int assign = load.IndexOf("card.Target = ", StringComparison.Ordinal);
        Assert.True(guard >= 0 && hint > guard && note > guard && hint < assign && note < assign);
        Assert.Contains("if (card.Key == \"screen\") ShowSquashHint(false);", Method(cs, "private async void Restore_Click("));
        string show = Method(cs, "private void ShowCard(");
        Assert.Contains("if (card.Key == \"screen\") ShowSquashHint(false);", show);
        Assert.Contains("if (card.Key == \"screen\" && !card.HasPending) ShowSquashHint(false);", show);
        Assert.True(load.IndexOf("ScreenOptionNote.Visibility = Visibility.Visible;", StringComparison.Ordinal)
                    > load.IndexOf("RequiredOption is { } required", StringComparison.Ordinal));
    }

    [Fact] // [EDGE-v6-booth-pictures-19]
    public void Wiring_StatusOutsideScroll()
    {
        var doc = XDocument.Parse(Src("ui/TexturesDialog.xaml"));
        var status = Named(doc, "StatusText");
        Assert.DoesNotContain(status.Ancestors(), a => a.Name.LocalName == "ScrollViewer");
        Assert.Equal("ContentDialog", status.Ancestors().Last().Name.LocalName);
        var scroll = doc.Descendants().Single(e => e.Name.LocalName == "ScrollViewer");
        Assert.Equal("560", (string?)scroll.Attribute("MaxHeight"));
    }

    [Fact] // [AC-v6-screen-atlas-3] [AC-v6-screen-atlas-4] [AC-v6-screen-atlas-10]
    public void Wiring_V6AnimateNotStillOnly()
    {
        string src = Src("ui/TexturesDialog.xaml.cs");
        string take = Method(src, "private async Task TakePictureAsync(");
        Assert.Contains("bool animate = (table || laptop) && card.View?.AnimationAllowed == true || v6;", take);
        Assert.Contains("int maxFrames = v6 ? V6Shape(card).MaxFrames :", take);
        Assert.Contains("PictureLoader.LoadAsync(path, animate, maxFrames, null, budget)", take);
        Assert.DoesNotContain("TexturesAnimationStillOnly", src);
        Assert.DoesNotContain("TexturesAnimationStillOnly", Src("ui/AppStrings.cs"));
        foreach (string locale in Locales)
            Assert.DoesNotContain("Textures_AnimStillOnly", Src($"Strings/{locale}/Resources.resw"));
    }

    [Fact] // [EDGE-v6-booth-pictures-13]
    public void Wiring_RescanGuard()
    {
        string rescan = Method(Src("ui/TexturesDialog.xaml.cs"), "private async Task RescanTableAsync(");
        string body = rescan[(rescan.IndexOf('{') + 1)..].TrimStart();
        Assert.StartsWith("if (card.Key is not (\"table\" or \"laptop\")) return;", body);
    }

    [Fact] // [AC-v6-booth-pictures-5]
    public void Wiring_FitTextUsesShownSize()
    {
        string cs = Src("ui/TexturesDialog.xaml.cs");
        Assert.Contains("target.Surface.DescribeFit(picture.Width, picture.Height, fit)", Method(cs, "private async Task RefreshPreviewAsync("));
        Assert.Contains("ShownWidth", Method(cs, "private static string StateText("));
    }

    [Fact] // [AC-v6-booth-pictures-9]
    public void Strings_V6KeysInAllLocales()
    {
        foreach (string locale in Locales)
        {
            var doc = XDocument.Parse(Src($"Strings/{locale}/Resources.resw"));
            var values = doc.Descendants("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value"));
            foreach (string key in Keys)
                Assert.False(string.IsNullOrWhiteSpace(values.GetValueOrDefault(key)), $"{locale} is missing {key}");
        }
        string readme = Src("README.md");
        Assert.Contains("v6 Custom Screen", readme);
        Assert.Contains("V6 laptop screen", readme);
        Assert.Contains("11 of the 15 Street Sessions", readme);
    }

    [Fact] // [AC-v6-booth-pictures-4]
    public void Strings_OptionNeededMentionsReplacement()
    {
        foreach (string locale in Locales)
        {
            var doc = XDocument.Parse(Src($"Strings/{locale}/Resources.resw"));
            string value = doc.Descendants("data").Single(d => (string?)d.Attribute("name") == "Textures_OptionNeeded").Element("value")!.Value;
            Assert.Contains("{0}", value);
            Assert.Contains("{1}", value);
        }
        var en = XDocument.Parse(Src("Strings/en-US/Resources.resw"));
        Assert.Contains("replaces the animated front screens",
            en.Descendants("data").Single(d => (string?)d.Attribute("name") == "Textures_OptionNeeded").Element("value")!.Value);
    }
}
