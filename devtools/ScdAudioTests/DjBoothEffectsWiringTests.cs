using System.Text.RegularExpressions;
using System.Xml.Linq;
using Pickles_Playlist_Editor.Utils;
using Pickles_Playlist_Editor.Utils.Tex;
using Xunit;

namespace ScdAudioTests;

/// <summary>V6 animations are wired into the Pictures dialog, the picture loader, the strings and the README.</summary>
public class DjBoothEffectsWiringTests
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

    private static int At(string text, string needle, int from = 0)
    {
        int i = text.IndexOf(needle, from, StringComparison.Ordinal);
        Assert.True(i >= 0, "not found: " + needle);
        return i;
    }

    private static string Dialog => Src("ui/TexturesDialog.xaml.cs");
    private static string Apply => Method(Dialog, "private async Task ApplyAsync(");
    private static string Restore => Method(Dialog, "private async Task RestoreAsync(");

    private static readonly string[] Locales = { "en-US", "de-DE", "es-ES", "fr-FR", "nl-NL", "sv-SE", "zh-Hans" };

    [Fact] // [AC-v6-screen-atlas-3] [AC-v6-screen-atlas-4]
    public void Wiring_V6CardsAnimate()
    {
        string preview = Method(Dialog, "private async Task RefreshPreviewAsync(");
        Assert.True(At(preview, "target.Surface.V6 && card.PickedAnimation is") < At(preview, "card.Site is { } site"));
        string v6 = Method(Dialog, "private async Task RefreshV6AnimationPreviewAsync(");
        Assert.True(At(v6, "AtlasGrids.For(shape, frames.Count)") < At(v6, "TexAtlas.FitCells(frames, grid, fit)"));
        Assert.True(At(v6, "TexAtlas.Build(") < At(v6, "TexAtlas.ReadCell(atlas, grid, k"));
        Assert.Contains("PlayCard(card, previews, timeline, text);", v6);
        Assert.Contains("card.Key == \"screen\" ? AtlasGrids.Screen : AtlasGrids.Laptop", Dialog);
    }

    [Fact] // [AC-v6-screen-atlas-3] [AC-v6-screen-atlas-4]
    public void Wiring_V6WritesAfterApplied()
    {
        string apply = Apply;
        int fails = At(apply, "if (!applied)");
        Assert.Contains("continue;", apply[fails..At(apply, "written++;", fails)]);
        Assert.True(fails < At(apply, "DjBoothEffects.SetLaptop(target, LaptopLayerMode.Animated,"));
        Assert.True(fails < At(apply, "DjBoothEffects.SetScreen(target,"));
        Assert.True(At(apply, "var animation = card.PickedAnimation;") < At(apply, "card.PickedAnimation = null;", fails));
        Assert.Contains("TexAtlas.FitCells(frames, AtlasGrids.For(AtlasGrids.Laptop, frames.Count)!, fit)", apply);
        Assert.Contains("TexAtlas.FitCells(frames, AtlasGrids.For(AtlasGrids.Screen, frames.Count)!, fit)", apply);
    }

    [Fact] // [AC-v6-screen-atlas-5] [EDGE-v6-screen-atlas-1]
    public void Wiring_CapsThinWithNote()
    {
        string take = Method(Dialog, "private async Task TakePictureAsync(");
        Assert.Contains("v6 ? V6Shape(card).MaxFrames", take);
        Assert.Contains("long budget = v6 ? V6FramePixelBudget : long.MaxValue;", take);
        Assert.Contains("animation.Thinned ? \"\\n\" + AppStrings.TexturesAnimationCapped(frames.Count, animation.SourceFrameCount)",
            Method(Dialog, "private async Task RefreshV6AnimationPreviewAsync("));
    }

    [Fact] // [AC-v6-screen-atlas-5] [EDGE-v6-screen-atlas-1]
    public void FramePlan_ThinsToCaps()
    {
        foreach (var shape in new[] { AtlasGrids.Screen, AtlasGrids.Laptop })
        {
            var plan = FramePlan.Plan(Enumerable.Repeat(4, 300).ToList(), shape.MaxFrames);
            Assert.True(plan.Thinned);
            Assert.InRange(plan.KeptSourceIndices.Count, 2, shape.MaxFrames);
            Assert.NotNull(AtlasGrids.For(shape, plan.KeptSourceIndices.Count));
        }
    }

    [Fact] // [AC-v6-screen-atlas-5]
    public void TexAtlas_FitCells()
    {
        var grid = AtlasGrids.For(AtlasGrids.Laptop, 3)!;
        var frame = new BgraImage(200, 50);
        for (int p = 3; p < frame.Pixels.Length; p += 4) frame.Pixels[p] = 0;   // fully transparent
        var cells = TexAtlas.FitCells(new[] { frame, frame, frame }, grid, FitMode.Fill);
        Assert.Equal(3, cells.Count);
        Assert.All(cells, c =>
        {
            Assert.Equal(grid.CellWidth, c.Width);
            Assert.Equal(grid.CellHeight, c.Height);
            for (int p = 3; p < c.Pixels.Length; p += 4) Assert.Equal(255, c.Pixels[p]);
        });
    }

    [Fact] // plan delta: Pictures opens faster
    public void Wiring_OtherCardsLoadBeforeTheTableScan()
    {
        string dialog = File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "ui", "TexturesDialog.xaml.cs"));
        int open = dialog.IndexOf("private async Task UseModAsync", StringComparison.Ordinal);
        string use = dialog[open..dialog.IndexOf("private void ShowPicker", open, StringComparison.Ordinal)];
        int others = use.IndexOf("c.Key is not (\"table\" or \"laptop\"))) await RefreshCardAsync(card)", StringComparison.Ordinal);
        int scan = use.IndexOf("await RescanTableAsync(_cards[\"table\"])", StringComparison.Ordinal);
        Assert.True(others >= 0 && scan > others, "the V6 and still cards load before the table scan");
    }

    [Theory] // [AC-v6-screen-atlas-5]
    [InlineData(400, 100)]
    [InlineData(100, 400)]
    public void TexAtlas_FitCells_FillKeepsTheCentre(int width, int height)
    {
        // Red centre band along the long side's middle, blue ends outside the covered window.
        var grid = AtlasGrids.For(AtlasGrids.Laptop, 2)!;
        var frame = new BgraImage(width, height);
        bool wide = width > height;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int along = wide ? x : y, length = wide ? width : height;
                bool centre = Math.Abs(along - length / 2) < length / 20;
                bool end = along < length / 10 || along >= length - length / 10;
                int i = (y * width + x) * 4;
                frame.Pixels[i] = (byte)(end ? 255 : 0); frame.Pixels[i + 2] = (byte)(centre ? 255 : 0); frame.Pixels[i + 3] = 255;
            }
        var cell = TexAtlas.FitCells(new[] { frame }, grid, FitMode.Fill).Single();
        int Px(int x, int y, int c) => cell.Pixels[(y * cell.Width + x) * 4 + c];
        Assert.True(Px(cell.Width / 2, cell.Height / 2, 2) > 200, "centre is red");
        foreach (var (x, y) in new[] { (0, 0), (cell.Width - 1, 0), (0, cell.Height - 1), (cell.Width - 1, cell.Height - 1) })
            Assert.True(Px(x, y, 0) < 40, $"no blue end at {x},{y}");
    }

    [Fact] // [AC-v6-screen-atlas-5]
    public void TexAtlas_FitCells_NarrowFrameCropsFirst()
    {
        var grid = AtlasGrids.For(AtlasGrids.Screen, 2)!;
        var frame = new BgraImage(1, 2048);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var cell = TexAtlas.FitCells(new[] { frame }, grid, FitMode.Fill).Single();
        Assert.Equal((grid.CellWidth, grid.CellHeight), (cell.Width, cell.Height));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"{watch.Elapsed}");
    }

    [Fact] // [AC-v6-screen-atlas-6] [EDGE-v6-screen-atlas-21]
    public void Wiring_StillReplacesAnimation()
    {
        string apply = Apply;
        int screen = At(apply, "if (card.Key == \"screen\")");
        Assert.Contains("else booth = await Task.Run(() => DjBoothEffects.SetScreen(target, null, null));", apply[screen..]);
        int laptop = At(apply, "if (card.Key == \"v6laptop\")");
        Assert.True(At(apply, "bool hide = true;", laptop) < At(apply, "if (hide)", laptop));
        Assert.True(At(apply, "if (hide)", laptop) < At(apply, "DjLaptopFeed.Hide(target)", laptop));
    }

    [Fact] // [AC-v6-screen-atlas-7]
    public void Wiring_ScreenRemovalUngated()
    {
        string restore = Restore;
        int gate = At(restore, "if (restored && card.Key == \"screen\")");
        Assert.True(gate < At(restore, "DjBoothEffects.SetScreen(target, null, null)", gate));
        Assert.DoesNotContain("Animated", restore[gate..At(restore, "DjBoothEffects.SetScreen(target, null, null)", gate)]);
        Assert.Contains("|| card.Key is \"v6laptop\" or \"screen\" && card.Animated;", Method(Dialog, "private static bool CanRestore("));
    }

    [Fact] // [AC-v6-screen-atlas-7]
    public void Wiring_LaptopRestoreFailureText()
    {
        string restore = Restore;
        Assert.True(At(restore, "bool laptopWasAnimated = _cards[\"v6laptop\"].Animated;") < At(restore, "DjLaptopFeed.Restore(target)"));
        Assert.Contains("laptopWasAnimated\n                                ? AppStrings.TexturesV6EffectFailed(f.File, f.Error)\n                                : AppStrings.TexturesLaptopFeedFailed(f.File, f.Error)", restore);
        Assert.Contains("notes.Add(AppStrings.TexturesLaptopFeedFailed(target.Relative, ex.Message));", restore);
    }

    [Fact] // [AC-v6-screen-atlas-9]
    public void Wiring_TableRescanAfterBoothWrites()
    {
        string apply = Apply;
        Assert.Equal(2, Regex.Matches(apply, Regex.Escape("if (booth.Written > 0) await RescanTableAsync(_cards[\"table\"]);")).Count);
        Assert.Contains("feedFiles += screen.Written;", Restore);
    }

    [Fact] // [AC-v6-screen-atlas-10]
    public void Strings_V6AtlasKeys()
    {
        var keys = new Dictionary<string, string[]>
        {
            ["Textures_AnimScreenStill"] = Array.Empty<string>(),
            ["Textures_V6Animated"] = new[] { "{0}", "{1:0.0}" },
            ["Textures_V6ProbeInstalled"] = Array.Empty<string>(),
            ["Textures_V6EffectFailed"] = new[] { "{0}", "{1}" },
        };
        foreach (string locale in Locales)
        {
            var values = XDocument.Parse(Src($"Strings/{locale}/Resources.resw")).Descendants("data")
                .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value"));
            Assert.False(values.ContainsKey("Textures_AnimStillOnly"), locale);
            foreach (var (key, holes) in keys)
            {
                Assert.False(string.IsNullOrWhiteSpace(values.GetValueOrDefault(key)), $"{locale} is missing {key}");
                Assert.All(holes, h => Assert.Contains(h, values[key]!));
            }
            if (locale == "en-US") Assert.Contains("if it is still enabled", values["Textures_V6ProbeInstalled"]);
        }
        string strings = Src("ui/AppStrings.cs");
        foreach (string key in keys.Keys) Assert.Contains($"\"{key}\"", strings);

        string readme = Src("README.md");
        Assert.Contains("112", readme);
        Assert.Contains("64 on the big screen", readme);
        Assert.Contains("still pictures replace the animation", readme);
        Assert.DoesNotContain("take still pictures only", readme);
        Assert.DoesNotContain("applying a picture switches it off", readme);
        Assert.Contains("The mod plays an animated feed over the laptop screen on its Venue Setup stages and Street Sessions booths", readme);
    }

    [Fact] // [EDGE-v6-screen-atlas-2]
    public void Wiring_SingleFrameIsStill()
    {
        string take = Method(Dialog, "private async Task TakePictureAsync(");
        Assert.Contains("card.PickedAnimation = loaded.Frames != null ? loaded : null;", take);
        Assert.Contains("card.PickedAnimation is { Frames: { } v6Frames, Timeline: { } v6Timeline }", Method(Dialog, "private async Task RefreshPreviewAsync("));
        Assert.Contains("if (animation is { Frames: { } frames, Timeline: { } timeline })", Apply);
    }

    [Fact] // [EDGE-v6-screen-atlas-6]
    public void Wiring_NoTargetNoAtlas()
    {
        Assert.StartsWith("if (card.Target is not { } target || card.Picked is not { } picture) return;",
            Method(Dialog, "private async Task RefreshPreviewAsync(").Split('{', 2)[1].TrimStart());
        Assert.Contains("var pending = _cards.Values.Where(c => c.HasPending && c.Target != null).ToList();", Apply);
    }

    [Fact] // [EDGE-v6-screen-atlas-10]
    public void Wiring_LayerFailuresAreNotes()
    {
        string apply = Apply;
        Assert.Contains("notes.AddRange(booth.Failures.Select(f => AppStrings.TexturesV6EffectFailed(f.File, f.Error)));", apply);
        Assert.DoesNotContain("failures.Add(AppStrings.TexturesV6EffectFailed", apply);
        Assert.Contains("notes.Add(AppStrings.TexturesV6EffectFailed(target.Relative, ex.Message));", apply);
    }

    [Fact] // [EDGE-v6-screen-atlas-16]
    public void Wiring_RefusalFallsBackToStill()
    {
        string v6 = Method(Dialog, "private async Task RefreshV6AnimationPreviewAsync(");
        int none = At(v6, "if (previews == null)");
        Assert.True(At(v6, "card.PickedAnimation = null;", none) < At(v6, "await RefreshPreviewAsync(card);", none));
        Assert.Contains("AppStrings.TexturesAnimationScreenStill : AppStrings.TexturesAnimationLaptopStill", v6[none..]);
    }

    [Fact] // [EDGE-v6-screen-atlas-16] [EDGE-v6-screen-atlas-31]
    public void Wiring_ScreenRefusalRemovesLayer()
    {
        string apply = Apply;
        int screen = At(apply, "if (card.Key == \"screen\")");
        int refused = At(apply, "if (booth.Refusal != null)", screen);
        int remove = At(apply, "DjBoothEffects.SetScreen(target, null, null)", refused);
        Assert.True(remove < At(apply, "notes.Add(AppStrings.TexturesAnimationScreenStill);", refused));
    }

    [Fact] // [EDGE-v6-screen-atlas-42]
    public void Wiring_LaptopRefusalHides()
    {
        string apply = Apply;
        int laptop = At(apply, "if (card.Key == \"v6laptop\")");
        int refused = At(apply, "if (booth.Refusal != null)", laptop);
        Assert.True(At(apply, "notes.Add(AppStrings.TexturesAnimationLaptopStill);", refused) < At(apply, "else hide = false;", refused));
        Assert.True(At(apply, "else hide = false;", refused) < At(apply, "DjLaptopFeed.Hide(target)", refused));
    }

    [Fact] // [EDGE-v6-screen-atlas-20]
    public void Wiring_TooLargeStaysStill()
    {
        string take = Method(Dialog, "private async Task TakePictureAsync(");
        Assert.Contains("PictureNote.TooLarge => AppStrings.TexturesAnimationTooLarge,", take);
        Assert.Contains("Note = PictureNote.TooLarge,", Src("Utils/PictureLoader.cs"));
    }

    [Fact] // [EDGE-v6-screen-atlas-23]
    public void Wiring_V6StateFromOneStatusCall()
    {
        string load = Method(Dialog, "private async Task UseModAsync(");
        Assert.Single(Regex.Matches(load, Regex.Escape("DjBoothEffects.Status(")));
        Assert.DoesNotContain("DjLaptopFeed.HiddenCount", Dialog);
        Assert.True(At(load, "card.Animated = false;") < At(load, "ApplyBooth(booth);"));
        Assert.Contains("card.Animated = false;", Method(Dialog, "private void ShowPicker("));
    }

    [Fact] // [EDGE-v6-screen-atlas-37]
    public void ProbeInstalled_Noted()
    {
        string root = Path.Combine(Path.GetTempPath(), "probe-beside-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "DJ Pickles"));
            Assert.False(DjBoothEffects.ProbeInstalledBeside(root));
            Assert.False(DjBoothEffects.ProbeInstalledBeside(null));
            Assert.False(DjBoothEffects.ProbeInstalledBeside(Path.Combine(root, "missing")));
            Directory.CreateDirectory(Path.Combine(root, "PPE V6 atlas probe"));
            File.WriteAllText(Path.Combine(root, "PPE V6 atlas probe", "ppe-v6-probe.txt"), "probe");
            Assert.True(DjBoothEffects.ProbeInstalledBeside(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
        string apply = Apply;
        Assert.True(At(apply, "await ReadBoothAsync();") < At(apply, "notes.Add(AppStrings.TexturesV6ProbeInstalled);"));
    }

    [Fact] // [EDGE-v6-screen-atlas-41]
    public void Wiring_LoadNormalisesPath()
    {
        string load = Method(Src("Utils/PictureLoader.cs"), "public static async Task<LoadedPicture?> LoadAsync(");
        Assert.StartsWith("path = Path.GetFullPath(path);",
            Regex.Replace(load.Split('{', 2)[1], @"^\s*(//[^\n]*\n\s*)*", string.Empty));
    }

    [Fact] // [EDGE-v6-screen-atlas-9]
    public void Wiring_CollisionSeamOnlyInTests()
    {
        string root = RuntimeTargetTests.RepoRoot();
        foreach (string dir in new[] { "ui", "Utils" })
            foreach (string file in Directory.GetFiles(Path.Combine(root, dir), "*.cs", SearchOption.AllDirectories))
                Assert.DoesNotMatch(@"BeforeCollisionCheck\s*[+\-]?=[^=]", File.ReadAllText(file));
    }

    [Fact] // [AC-v6-screen-atlas-4] [AC-v6-screen-atlas-7]
    public void Wiring_NoEditGroupsInBoothEffects()
    {
        string engine = Src("Utils/DjBoothEffects.cs");
        Assert.DoesNotContain("EditGroups", engine);
        Assert.Contains("PenumbraManifest.ApplyKeyEdits(", engine);
    }

    [Fact] // [EDGE-v6-screen-atlas-16]
    public void Wiring_ScreenExceptionRemovesLayer()
    {
        string apply = Apply;
        int screen = At(apply, "if (card.Key == \"screen\")");
        int caught = At(apply, "Logger.LogWarn(\"Updating the V6 screen animation failed", screen);
        int removed = At(apply, "var removed = await Task.Run(() => DjBoothEffects.SetScreen(target, null, null));", caught);
        Assert.True(removed < At(apply, "notes.AddRange(removed.Failures.Select(f => AppStrings.TexturesV6EffectFailed(f.File, f.Error)));", removed));
        Assert.True(removed < At(apply, "if (removed.Written > 0) await RescanTableAsync(_cards[\"table\"]);", removed));
    }

    [Fact] // [EDGE-v6-screen-atlas-43]
    public void Wiring_FeedOffLineOnlyWithoutAnimation()
    {
        string booth = Method(Dialog, "private void ApplyBooth(");
        Assert.Contains("laptop.FeedOff = booth is { Hidden: > 0, LaptopAnimated: 0 };", booth);
        Assert.Contains("laptop.Animated = booth is { LaptopAnimated: > 0 };", booth);
        Assert.Contains("_cards[\"screen\"].Animated = booth is { ScreenAnimated: > 0 };", booth);
        string state = Method(Dialog, "private static string StateText(");
        Assert.Contains("if (card.Animated && shown is { } a) text += \"\\n\" + AppStrings.TexturesV6Animated(a.Frames, a.Seconds);", state);
    }
}
