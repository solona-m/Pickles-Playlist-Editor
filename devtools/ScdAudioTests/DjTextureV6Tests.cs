using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Utils;
using Pickles_Playlist_Editor.Utils.Tex;
using Xunit;

namespace ScdAudioTests;

/// <summary>The V6 booth pictures: the big screen (v6 Custom Screen) and the V6 laptop screen.</summary>
public sealed class DjTextureV6Tests : IDisposable
{
    private const string RealV643 = @"E:\Penumbradt\DJ Pickles Base DJ Mod for All V6.43";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "dj-v6-" + Guid.NewGuid().ToString("N"));
    private readonly string _mod;
    private readonly string _modName = "v6test-" + Guid.NewGuid().ToString("N");

    public DjTextureV6Tests()
    {
        _mod = Path.Combine(_root, _modName);
        Directory.CreateDirectory(_mod);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
        try
        {
            string backups = Path.Combine(Playlist.BackupDir, "textures", PenumbraMeta.SnapshotFolderNameForMod(_modName));
            if (Directory.Exists(backups)) Directory.Delete(backups, recursive: true);
        }
        catch { }
    }

    // ---- fixtures ----------------------------------------------------------------------------

    private static DjTextureSurface Surface(string key) => DjTextureScan.Surfaces.Single(s => s.Key == key);

    /// <summary>A valid .atex: every block is the same tile, the whole mip chain down to 1x1 or a fixed count.</summary>
    internal static byte[] Atex(int width, int height, TexFormat format, byte b, byte g, byte r, byte a, int mips = 0)
    {
        var codec = BlockCodec.For(format, out _)!;
        var tile = new byte[64];
        for (int i = 0; i < 64; i += 4) { tile[i] = b; tile[i + 1] = g; tile[i + 2] = r; tile[i + 3] = a; }
        var block = new byte[codec.BlockBytes];
        codec.EncodeBlock(tile, block);

        if (mips == 0) mips = 1 + (int)Math.Log2(Math.Max(width, height));
        var offsets = new List<int>();
        var body = new List<byte>();
        for (int level = 0; level < mips; level++)
        {
            offsets.Add(TexHeader.Size + body.Count);
            int bw = Math.Max(1, ((width >> level) + 3) / 4), bh = Math.Max(1, ((height >> level) + 3) / 4);
            for (int k = 0; k < bw * bh; k++) body.AddRange(block);
        }

        var header = new byte[TexHeader.Size];
        BitConverter.GetBytes(0x800000u).CopyTo(header, 0);
        BitConverter.GetBytes((uint)format).CopyTo(header, 4);
        BitConverter.GetBytes((ushort)width).CopyTo(header, 8);
        BitConverter.GetBytes((ushort)height).CopyTo(header, 10);
        BitConverter.GetBytes((ushort)1).CopyTo(header, 12);
        header[14] = (byte)mips;
        for (int i = 0; i < offsets.Count; i++) BitConverter.GetBytes((uint)offsets[i]).CopyTo(header, 0x1C + i * 4);
        return header.Concat(body).ToArray();
    }

    private static byte[] Screen(byte alpha = 32, TexFormat format = TexFormat.Bc7) => Atex(2048, 1024, format, 200, 200, 200, alpha, 9);
    private static byte[] Laptop() => Atex(2048, 2048, TexFormat.Bc7, 20, 30, 40, 255, 9);
    private static byte[] Off() => Atex(256, 64, TexFormat.Bc7, 0, 0, 0, 0, 9);

    private void Put(string relative, byte[] bytes)
    {
        string full = Path.Combine(_mod, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, bytes);
    }

    /// <summary>A v4 meta.json; each option is (group, name, files).</summary>
    private void Meta(params (string Group, string Option, (string Game, string Disk)[] Files)[] options)
    {
        string Esc(string v) => v.Replace("\\", "\\\\");
        var groups = options.GroupBy(o => o.Group).Select(g =>
            $"{{\"Name\":\"{g.Key}\",\"Type\":\"Single\",\"Options\":[" + string.Join(",", g.Select(o =>
                $"{{\"Name\":\"{o.Option}\",\"Files\":{{" + string.Join(",", o.Files.Select(f => $"\"{f.Game}\":\"{Esc(f.Disk)}\"")) + "}}")) + "]}");
        File.WriteAllText(Path.Combine(_mod, "meta.json"),
            "{\"FileVersion\":4,\"Name\":\"V6 test\",\"Groups\":[" + string.Join(",", groups) + "]}");
    }

    private const string ScreenGame = "vfx/dj_display/custom_screen.atex";
    private const string LaptopGame = "vfx/dj_display/black_laptop.atex";

    private void V6Mod()
    {
        Put(@"venue lasers\screen_off.atex", Off());
        Put(@"venue lasers\custom_screen.atex", Screen());
        Put(@"venue lasers\matte_black_laptop.atex", Laptop());
        Meta(("v6 Custom Screen", "Off", new[] { (ScreenGame, @"venue lasers\screen_off.atex") }),
             ("v6 Custom Screen", "On", new[] { (ScreenGame, @"venue lasers\custom_screen.atex") }),
             ("v6 Venue Setup", "Blue Scissor", new[] { (LaptopGame, @"venue lasers\matte_black_laptop.atex") }));
    }

    private static BgraImage Solid(int w, int h, byte b, byte g, byte r, byte a = 255)
    {
        var image = new BgraImage(w, h);
        for (int i = 0; i < image.Pixels.Length; i += 4)
        { image.Pixels[i] = b; image.Pixels[i + 1] = g; image.Pixels[i + 2] = r; image.Pixels[i + 3] = a; }
        return image;
    }

    private static int LowestAlpha(byte[] file, out int mipsChecked)
    {
        var header = TexHeader.TryRead(file, out _)!;
        var codec = BlockCodec.For(header.Format, out _)!;
        var tile = new byte[64];
        int lowest = 255;
        mipsChecked = 0;
        for (int level = 0; level < header.MipCount; level++)
        {
            if (header.MipWidth(level) < 4 || header.MipHeight(level) < 4) continue;
            mipsChecked++;
            int blocks = header.BlocksAcross(level) * header.BlocksDown(level);
            for (int k = 0; k < blocks; k++)
            {
                codec.DecodeBlock(file.AsSpan(header.MipOffsets[level] + k * codec.BlockBytes, codec.BlockBytes), tile);
                for (int i = 3; i < 64; i += 4) lowest = Math.Min(lowest, tile[i]);
            }
        }
        return lowest;
    }

    // ---- Locate --------------------------------------------------------------------------------

    [Fact] // [AC-v6-booth-pictures-2] [EDGE-v6-booth-pictures-1]
    public void Locate_ScreenPicksOnOverOff()
    {
        V6Mod();
        var found = DjTextureScan.Locate(_mod, _modName, out var problems);
        var screen = Assert.Single(found, t => t.Surface.Key == "screen");
        Assert.Equal(@"venue lasers\custom_screen.atex", screen.Relative);
        Assert.Equal("v6 Custom Screen", screen.OptionGroup);
        Assert.Equal("On", screen.OptionName);
        Assert.DoesNotContain(problems, p => p.Surface.Key == "screen");
    }

    [Fact] // [EDGE-v6-booth-pictures-2]
    public void Locate_AllCandidatesFail_ReportsDiskNamedReason()
    {
        Put(@"venue lasers\screen_off.atex", Off());
        Meta(("v6 Custom Screen", "Off", new[] { (ScreenGame, @"venue lasers\screen_off.atex") }),
             ("v6 Custom Screen", "On", new[] { (ScreenGame, @"venue lasers\custom_screen.atex") }));
        var found = DjTextureScan.Locate(_mod, _modName, out var problems);
        Assert.DoesNotContain(found, t => t.Surface.Key == "screen");
        var problem = Assert.Single(problems, p => p.Surface.Key == "screen");
        Assert.Contains("custom_screen.atex", problem.Reason);
        Assert.Contains("not there", problem.Reason);
        Assert.False(problem.Unreferenced);
        Assert.True(DjTextureScan.ShowsV6Booth(found, problems));
    }

    [Fact] // [EDGE-v6-booth-pictures-2]
    public void Locate_NoDiskNameMatch_ReportsFirstReason()
    {
        Put(@"venue lasers\screen_off.atex", Off());
        Meta(("v6 Custom Screen", "Off", new[] { (ScreenGame, @"venue lasers\screen_off.atex") }));
        var found = DjTextureScan.Locate(_mod, _modName, out var problems);
        Assert.DoesNotContain(found, t => t.Surface.Key == "screen");
        var problem = Assert.Single(problems, p => p.Surface.Key == "screen");
        Assert.Contains("256x64", problem.Reason);
        Assert.False(problem.Unreferenced);
        Assert.True(DjTextureScan.ShowsV6Booth(found, problems));
    }

    [Fact] // [AC-v6-booth-pictures-8] [EDGE-v6-booth-pictures-3]
    public void Locate_FirstVerifyingUnchangedForV5()
    {
        Put(@"common\4\eq55.atex", Atex(1024, 1024, TexFormat.Bc7, 1, 2, 3, 255, 1));
        Put(@"common\7\eq3.atex", Atex(4096, 4096, TexFormat.Bc7, 1, 2, 3, 255, 1));
        Put(@"diamond\eq55.atex", Atex(1024, 1024, TexFormat.Bc7, 9, 9, 9, 255, 1));
        Put(@"diamond\eq3.atex", Atex(4096, 4096, TexFormat.Bc7, 9, 9, 9, 255, 1));
        Meta(("V5 DJ Table", "Lala", new[] { ("vfx/atex/eq55.atex", @"common\4\eq55.atex"), ("vfx/atex/eq3.atex", @"common\7\eq3.atex") }),
             ("V5 DJ Table", "Small - Diamond", new[] { ("vfx/atex/eq55.atex", @"diamond\eq55.atex"), ("vfx/atex/eq3.atex", @"diamond\eq3.atex") }));
        var found = DjTextureScan.Locate(_mod, _modName, out var problems);
        Assert.Equal(@"common\4\eq55.atex", found.Single(t => t.Surface.Key == "table").Relative);
        Assert.Equal(@"common\7\eq3.atex", found.Single(t => t.Surface.Key == "laptop").Relative);
        Assert.Equal(@"common\7\eq3.atex", found.Single(t => t.Surface.Key == "lidlogo").Relative);
        Assert.False(DjTextureScan.ShowsV6Booth(found, problems));
    }

    [Fact] // [EDGE-v6-booth-pictures-4]
    public void Locate_SkipsOutsideCandidate()
    {
        string victim = Path.Combine(_root, "Victim");
        Directory.CreateDirectory(victim);
        byte[] victimBytes = Screen();
        File.WriteAllBytes(Path.Combine(victim, "custom_screen.atex"), victimBytes);
        Put(@"venue lasers\custom_screen.atex", Screen());
        Meta(("v6 Custom Screen", "Evil", new[] { (ScreenGame, @"..\Victim\custom_screen.atex") }),
             ("v6 Custom Screen", "On", new[] { (ScreenGame, @"venue lasers\custom_screen.atex") }));
        var target = DjTextures.Locate(_mod, _modName, out _).Single(t => t.Surface.Key == "screen");
        Assert.Equal(@"venue lasers\custom_screen.atex", target.Relative);
        Assert.True(DjTextures.Apply(target, Solid(400, 100, 1, 2, 3), FitMode.Fill, out _, out string error), error);
        Assert.Equal(victimBytes, File.ReadAllBytes(Path.Combine(victim, "custom_screen.atex")));
    }

    [Fact] // [EDGE-v6-booth-pictures-16]
    public void Locate_V6IgnoresOtherGamePaths()
    {
        Put("custom_screen.atex", Screen());
        Put(@"x\black_laptop.atex", Laptop());
        Meta(("Other", "A", new[] { ("vfx/other/custom_screen.atex", "custom_screen.atex"), ("vfx/other/thing.atex", @"x\black_laptop.atex") }));
        var found = DjTextureScan.Locate(_mod, _modName, out var problems);
        Assert.DoesNotContain(found, t => t.Surface.V6);
        Assert.All(problems.Where(p => p.Surface.V6), p => Assert.True(p.Unreferenced));
        Assert.False(DjTextureScan.ShowsV6Booth(found, problems));
        Assert.Empty(DjTextureScan.FindCandidates(_root, null));
    }

    [Fact] // [EDGE-v6-booth-pictures-11]
    public void Locate_DuplicateMappingsOneTarget()
    {
        Put(@"venue lasers\matte_black_laptop.atex", Laptop());
        Meta(Enumerable.Range(1, 48).Select(i =>
            ("v6 Venue Setup", "Stage " + i, new[] { (LaptopGame, @"venue lasers\matte_black_laptop.atex") })).ToArray());
        var found = DjTextureScan.Locate(_mod, _modName, out _);
        Assert.Single(found, t => t.Surface.Key == "v6laptop");
    }

    [Fact] // [EDGE-v6-booth-pictures-12]
    public void FindCandidates_V6OnlyPack()
    {
        V6Mod();
        var candidate = Assert.Single(DjTextureScan.FindCandidates(_root, null));
        Assert.Equal(2, candidate.SurfaceCount);
        DjTextureScan.Locate(_mod, _modName, out var problems);
        foreach (string key in new[] { "table", "laptop", "lidlogo" })
            Assert.True(problems.Single(p => p.Surface.Key == key).Unreferenced);
    }

    [Fact] // [AC-v6-booth-pictures-8] [EDGE-v6-booth-pictures-15]
    public void ShowsV6Booth_FalseWithoutV6()
    {
        Put(@"common\4\eq55.atex", Atex(1024, 1024, TexFormat.Bc3, 1, 2, 3, 255, 1));
        Meta(("DJ Table", "Small", new[] { ("vfx/atex/eq55.atex", @"common\4\eq55.atex") }));
        var found = DjTextureScan.Locate(_mod, _modName, out var problems);
        Assert.Single(found);
        Assert.All(problems.Where(p => p.Surface.V6), p => Assert.True(p.Unreferenced));
        Assert.False(DjTextureScan.ShowsV6Booth(found, problems));
    }

    [Fact] // [AC-v6-booth-pictures-4]
    public void RequiredOption_OnlyForScreen()
    {
        V6Mod();
        var found = DjTextureScan.Locate(_mod, _modName, out _);
        Assert.Equal(("v6 Custom Screen", "On"), found.Single(t => t.Surface.Key == "screen").RequiredOption);
        Assert.Null(found.Single(t => t.Surface.Key == "v6laptop").RequiredOption);
        var fromDefault = new DjTextureTarget { Surface = Surface("screen"), ModName = "m", FullPath = "x", Relative = "x" };
        Assert.Null(fromDefault.RequiredOption);
    }

    // ---- fit, shape and opacity ------------------------------------------------------------------

    [Fact] // [AC-v6-booth-pictures-2] [AC-v6-booth-pictures-5]
    public void Screen_FitsAt4to1_StoresAt2to1()
    {
        var picture = new BgraImage(800, 200);
        for (int y = 0; y < 200; y++)
            for (int x = 0; x < 800; x++)
            {
                int i = (y * 800 + x) * 4;
                picture.Pixels[i + (x < 400 ? 2 : 0)] = 255;   // red left, blue right
                picture.Pixels[i + 3] = 255;
            }
        var stored = Surface("screen").ToTextureSpace(picture, FitMode.Fill);
        Assert.Equal((2048, 1024), (stored.Width, stored.Height));
        Assert.True(stored.Pixels[(512 * 2048 + 10) * 4 + 2] > 200 && stored.Pixels[(512 * 2048 + 10) * 4] < 50, "left edge stays red");
        Assert.True(stored.Pixels[(512 * 2048 + 2037) * 4] > 200 && stored.Pixels[(512 * 2048 + 2037) * 4 + 2] < 50, "right edge stays blue");

        var s = Surface("screen");
        Assert.Equal(FitEffectKind.Exact, ImageOps.DescribeFit(800, 200, s.ShownWidth, s.ShownHeight, FitMode.Fill).Kind);
        Assert.Equal(new FitEffect(FitEffectKind.Cropped, 50), ImageOps.DescribeFit(2048, 1024, s.ShownWidth, s.ShownHeight, FitMode.Fill));
    }

    [Fact] // [AC-v6-booth-pictures-5]
    public void Screen_LetterboxAndCropMatchDescribeFit()
    {
        var s = Surface("screen");
        // A square picture shown whole on a 4:1 screen: 512 of 2048 shown columns, so stored columns 768..1279.
        var whole = s.ToTextureSpace(Solid(600, 600, 0, 255, 0), FitMode.Fit);
        Assert.Equal((2048, 1024), (whole.Width, whole.Height));
        foreach (int x in new[] { 10, 760, 1290, 2040 })
            for (int y = 0; y < 1024; y += 511)
            {
                int i = (y * 2048 + x) * 4;
                Assert.True(whole.Pixels[i + 1] < 8 && whole.Pixels[i + 3] == 255, $"black bar at {x},{y}");
            }
        foreach (int x in new[] { 775, 1024, 1272 })
            Assert.True(whole.Pixels[(512 * 2048 + x) * 4 + 1] > 240, $"picture at {x}");
        Assert.Equal(new FitEffect(FitEffectKind.Letterboxed, 75), ImageOps.DescribeFit(600, 600, s.ShownWidth, s.ShownHeight, FitMode.Fit));

        // A 16:9 picture filled onto 4:1 loses its top and bottom; a red band in the top tenth must be gone.
        var picture = Solid(1600, 900, 255, 0, 0);
        for (int i = 0; i < 1600 * 90 * 4; i += 4) { picture.Pixels[i] = 0; picture.Pixels[i + 2] = 255; }
        var filled = s.ToTextureSpace(picture, FitMode.Fill);
        for (int i = 0; i < filled.Pixels.Length; i += 4 * 97) Assert.True(filled.Pixels[i + 2] < 8, "top band cropped away");
        Assert.Equal(FitEffectKind.Cropped, ImageOps.DescribeFit(1600, 900, s.ShownWidth, s.ShownHeight, FitMode.Fill).Kind);
    }

    [Fact] // [AC-v6-booth-pictures-2] [EDGE-v6-booth-pictures-20]
    public void Screen_KeepsFullVerticalDetail()
    {
        var picture = new BgraImage(4096, 1024);
        for (int y = 0; y < 1024; y++)
            for (int x = 0; x < 4096; x++)
            {
                int i = (y * 4096 + x) * 4;
                picture.Pixels[i + 2] = (byte)(y & 255);
                picture.Pixels[i + 1] = (byte)((y >> 8) * 64);
                picture.Pixels[i + 3] = 255;
            }
        foreach (var mode in new[] { FitMode.Fill, FitMode.Fit, FitMode.Stretch })
        {
            var stored = Surface("screen").ToTextureSpace(picture, mode);
            var rows = new HashSet<int>();
            for (int y = 0; y < stored.Height; y++)
            {
                int i = (y * stored.Width + 1024) * 4;
                rows.Add(stored.Pixels[i + 2] | stored.Pixels[i + 1] << 8);
            }
            Assert.Equal(1024, rows.Count);
        }
    }

    [Fact] // [AC-v6-booth-pictures-2] [EDGE-v6-booth-pictures-5]
    public void Screen_ApplyIsOpaqueAtEveryMip()
    {
        V6Mod();
        byte[] off = File.ReadAllBytes(Path.Combine(_mod, @"venue lasers\screen_off.atex"));
        var target = DjTextures.Locate(_mod, _modName, out _).Single(t => t.Surface.Key == "screen");
        var picture = Solid(400, 100, 0, 0, 255);
        for (int i = 0; i < picture.Pixels.Length / 2; i += 4) picture.Pixels[i + 3] = 0;   // top half transparent

        Assert.True(DjTextures.Apply(target, picture, FitMode.Fill, out var written, out string error), error);
        byte[] file = File.ReadAllBytes(target.FullPath);
        Assert.True(LowestAlpha(file, out int mips) >= 254);
        Assert.Equal(9, mips);
        var header = TexHeader.TryRead(file, out _)!;
        Assert.Equal((8, 4), (header.MipWidth(8), header.MipHeight(8)));

        var top = TexPaste.ReadRect(file, new TexRect(1000, 100, 4, 4), out _)!;
        Assert.True(top.Pixels[2] < 8, "transparent picture area comes out black");
        Assert.Equal(off, File.ReadAllBytes(Path.Combine(_mod, @"venue lasers\screen_off.atex")));
        Assert.Equal((2048, 512), (written!.Width, written.Height));
    }

    [Fact] // [AC-v6-booth-pictures-5]
    public void Screen_PreviewMatchesApply()
    {
        V6Mod();
        var target = DjTextures.Locate(_mod, _modName, out _).Single(t => t.Surface.Key == "screen");
        string before = Convert.ToHexString(File.ReadAllBytes(target.FullPath));
        var picture = Solid(400, 100, 30, 120, 220);

        var preview = DjTextures.Preview(target, picture, FitMode.Fill, out string error)!;
        Assert.NotNull(preview);
        Assert.Equal(before, Convert.ToHexString(File.ReadAllBytes(target.FullPath)));

        Assert.True(DjTextures.Apply(target, picture, FitMode.Fill, out var written, out error), error);
        Assert.Equal(preview.Pixels, written!.Pixels);
    }

    [Fact] // [EDGE-v6-booth-pictures-18]
    public void Screen_ReadCurrentFlattensMask()
    {
        V6Mod();
        var target = DjTextures.Locate(_mod, _modName, out _).Single(t => t.Surface.Key == "screen");
        byte[] masked = TexPaste.PasteRect(Atex(2048, 1024, TexFormat.Bc7, 255, 255, 255, 0, 9), new TexRect(1024, 0, 1024, 1024),
            Solid(1024, 1024, 255, 255, 255), out _, replaceAlpha: true)!;
        File.WriteAllBytes(target.FullPath, masked);
        DjTextures.Forget();

        var shown = DjTextures.ReadCurrent(target, out string error)!;
        Assert.NotNull(shown);
        Assert.Equal((2048, 512), (shown.Width, shown.Height));
        int left = (256 * 2048 + 100) * 4, right = (256 * 2048 + 1900) * 4;
        // BC7 mode 6 stores alpha 0 as 0 or 1, so "black" is within a step of zero.
        Assert.True(shown.Pixels[left] <= 2 && shown.Pixels[left + 1] <= 2 && shown.Pixels[left + 2] <= 2);
        Assert.Equal(255, shown.Pixels[left + 3]);
        Assert.True(shown.Pixels[right] > 240 && shown.Pixels[right + 3] == 255);
    }

    [Fact] // [EDGE-v6-booth-pictures-17]
    public void Screen_LooksPreSquashed()
    {
        var screen = Surface("screen");
        Assert.True(screen.LooksPreSquashed(2048, 1024));
        Assert.True(screen.LooksPreSquashed(1000, 500));
        Assert.False(screen.LooksPreSquashed(4096, 1024));
        Assert.False(screen.LooksPreSquashed(1920, 1080));
        Assert.False(screen.LooksPreSquashed(2049, 1024));
        foreach (var other in DjTextureScan.Surfaces.Where(s => s.Key != "screen"))
        {
            Assert.False(other.LooksPreSquashed(other.UprightWidth, other.UprightHeight));
            Assert.False(other.LooksPreSquashed(2048, 1024));
        }
    }

    [Fact] // [EDGE-v6-booth-pictures-17]
    public void Screen_PreSquashedStretchDescribedAsExact()
    {
        var screen = Surface("screen");
        Assert.Equal(new FitEffect(FitEffectKind.Exact, 0), screen.DescribeFit(2048, 1024, FitMode.Stretch));
        Assert.Equal(new FitEffect(FitEffectKind.Exact, 0), screen.DescribeFit(4096, 1024, FitMode.Stretch));
        Assert.Equal(FitEffectKind.Squashed, screen.DescribeFit(1920, 1080, FitMode.Stretch).Kind);
        Assert.Equal(new FitEffect(FitEffectKind.Cropped, 50), screen.DescribeFit(2048, 1024, FitMode.Fill));
        var laptop = Surface("v6laptop");
        Assert.Equal(ImageOps.DescribeFit(2048, 1024, laptop.ShownWidth, laptop.ShownHeight, FitMode.Stretch),
                     laptop.DescribeFit(2048, 1024, FitMode.Stretch));
    }

    [Fact] // [AC-v6-booth-pictures-4]
    public void RequiredOption_NullForUnnamedOption()
    {
        var target = new DjTextureTarget { Surface = Surface("screen"), ModName = "m", FullPath = "x", Relative = "x",
            OptionGroup = "Screens", OptionName = "" };
        Assert.Null(target.RequiredOption);
    }

    // ---- paste, restore and state ----------------------------------------------------------------

    [Fact] // [EDGE-v6-booth-pictures-21]
    public void TexPaste_ScreenPasteDeterministic()
    {
        byte[] file = Screen();
        var content = Surface("screen").ToTextureSpace(Solid(300, 80, 10, 200, 90), FitMode.Fill);
        var a = TexPaste.RoundTripRect(file, Surface("screen").Rect, content, out _, replaceAlpha: true)!;
        var b = TexPaste.RoundTripRect(file, Surface("screen").Rect, content, out _, replaceAlpha: true)!;
        Assert.Equal(a.Pixels, b.Pixels);
        Assert.Equal(TexPaste.PasteRect(file, Surface("screen").Rect, content, out _, replaceAlpha: true),
                     TexPaste.PasteRect(file, Surface("screen").Rect, content, out _, replaceAlpha: true));
    }

    [Fact] // [AC-v6-booth-pictures-3] [EDGE-v6-booth-pictures-6]
    public void V6Laptop_PasteOnlyTouchesRect()
    {
        V6Mod();
        var target = DjTextures.Locate(_mod, _modName, out _).Single(t => t.Surface.Key == "v6laptop");
        byte[] original = File.ReadAllBytes(target.FullPath);
        var picture = Solid(800, 450, 0, 0, 255, 0);   // fully transparent: the texture's alpha must survive

        Assert.True(DjTextures.Apply(target, picture, FitMode.Fill, out _, out string error), error);
        byte[] pasted = File.ReadAllBytes(target.FullPath);
        var rect = target.Surface.Rect;
        int across = 2048 / 4;
        for (int by = 0; by < 512; by++)
            for (int bx = 0; bx < across; bx++)
            {
                bool touches = bx * 4 < rect.Right && bx * 4 + 4 > rect.X && by * 4 < rect.Bottom && by * 4 + 4 > rect.Y;
                if (touches) continue;
                int at = TexHeader.Size + (by * across + bx) * 16;
                Assert.True(original.AsSpan(at, 16).SequenceEqual(pasted.AsSpan(at, 16)), $"block {bx},{by} changed");
            }
        var inside = TexPaste.ReadRect(pasted, rect, out _)!;
        Assert.True(inside.Pixels[3] >= 254 && inside.Pixels[2] > 200, "red picture, laptop's own opaque alpha");
    }

    [Fact] // [AC-v6-booth-pictures-6]
    public void V6_RestoreIsByteExact()
    {
        V6Mod();
        foreach (string key in new[] { "screen", "v6laptop" })
        {
            var target = DjTextures.Locate(_mod, _modName, out _).Single(t => t.Surface.Key == key);
            byte[] original = File.ReadAllBytes(target.FullPath);
            Assert.True(DjTextures.Apply(target, Solid(640, 360, 1, 2, 3), FitMode.Fill, out _, out string error), error);
            Assert.NotEqual(original, File.ReadAllBytes(target.FullPath));
            Assert.True(DjTextures.Restore(target, out error), error);
            Assert.Equal(original, File.ReadAllBytes(target.FullPath));
            Assert.False(DjTextures.Locate(_mod, _modName, out _).Single(t => t.Surface.Key == key).IsCustomised);
        }
    }

    [Fact] // [EDGE-v6-booth-pictures-7]
    public void Screen_AcceptsBc3_RejectsOtherSize()
    {
        V6Mod();
        Put(@"venue lasers\custom_screen.atex", Screen(255, TexFormat.Bc3));
        Assert.Single(DjTextureScan.Locate(_mod, _modName, out _), t => t.Surface.Key == "screen");

        Put(@"venue lasers\custom_screen.atex", Atex(1024, 512, TexFormat.Bc7, 1, 1, 1, 255, 1));
        var found = DjTextureScan.Locate(_mod, _modName, out var problems);
        Assert.DoesNotContain(found, t => t.Surface.Key == "screen");
        Assert.Contains("1024x512", problems.Single(p => p.Surface.Key == "screen").Reason);
    }

    [Fact] // [EDGE-v6-booth-pictures-8]
    public void Screen_ModUpdateRebaselines()
    {
        V6Mod();
        var target = DjTextures.Locate(_mod, _modName, out _).Single(t => t.Surface.Key == "screen");
        Assert.True(DjTextures.Apply(target, Solid(400, 100, 5, 5, 5), FitMode.Fill, out _, out string error), error);

        byte[] updated = Screen(77);
        File.WriteAllBytes(target.FullPath, updated);
        DjTextures.Forget();
        target = DjTextures.Locate(_mod, _modName, out _).Single(t => t.Surface.Key == "screen");
        Assert.False(target.IsCustomised);

        Assert.True(DjTextures.Apply(target, Solid(400, 100, 9, 9, 9), FitMode.Fill, out _, out error), error);
        Assert.True(DjTextures.Restore(target, out error), error);
        Assert.Equal(updated, File.ReadAllBytes(target.FullPath));
    }

    [Fact] // [EDGE-v6-booth-pictures-9]
    public void V6_StateFoldersDistinct_NoLegacyMigration()
    {
        V6Mod();
        foreach (var target in DjTextures.Locate(_mod, _modName, out _).Where(t => t.Surface.V6))
            Assert.True(DjTextures.Apply(target, Solid(320, 180, 1, 1, 1), FitMode.Fill, out _, out string error), error);

        string folder = Path.Combine(Playlist.BackupDir, "textures", PenumbraMeta.SnapshotFolderNameForMod(_modName));
        var names = Directory.GetDirectories(folder).Select(Path.GetFileName).ToList();
        Assert.Contains("venue lasers-custom_screen.atex", names);
        Assert.Contains("venue lasers-matte_black_laptop.atex", names);
        Assert.DoesNotContain("screen", names);
        Assert.DoesNotContain("v6laptop", names);
    }

    // ---- the real V6.43 pack (skipped when absent) -----------------------------------------------

    [SkippableFact] // [AC-v6-booth-pictures-1] [AC-v6-booth-pictures-2] [AC-v6-booth-pictures-3] [AC-v6-booth-pictures-8] [EDGE-v6-booth-pictures-14]
    public void RealV643_LocatesAllFive()
    {
        Skip.IfNot(Directory.Exists(RealV643), "the V6.43 mod is not installed here");
        var found = DjTextureScan.Locate(RealV643, "real", out var problems);
        Assert.Equal(@"common\4\eq55.atex", found.Single(t => t.Surface.Key == "table").Relative);
        Assert.Equal(@"common\7\eq3.atex", found.Single(t => t.Surface.Key == "laptop").Relative);
        Assert.Equal(@"common\7\eq3.atex", found.Single(t => t.Surface.Key == "lidlogo").Relative);
        var screen = found.Single(t => t.Surface.Key == "screen");
        Assert.Equal(@"venue lasers\custom_screen.atex", screen.Relative);
        Assert.Equal(("v6 Custom Screen", "On"), screen.RequiredOption);
        Assert.Equal(@"venue lasers\matte_black_laptop.atex", found.Single(t => t.Surface.Key == "v6laptop").Relative);
        Assert.DoesNotContain(problems, p => p.Surface.V6);
        Assert.True(DjTextureScan.ShowsV6Booth(found, problems));
    }

    [SkippableFact] // [AC-v6-booth-pictures-2] [AC-v6-booth-pictures-6]
    public void RealV643_ScreenApplyRestoreOnCopy()
    {
        Skip.IfNot(Directory.Exists(RealV643), "the V6.43 mod is not installed here");
        File.Copy(Path.Combine(RealV643, "meta.json"), Path.Combine(_mod, "meta.json"));
        foreach (string file in new[] { @"venue lasers\custom_screen.atex", @"venue lasers\screen_off.atex", @"venue lasers\matte_black_laptop.atex" })
            Put(file, File.ReadAllBytes(Path.Combine(RealV643, file)));

        var target = DjTextures.Locate(_mod, _modName, out _).Single(t => t.Surface.Key == "screen");
        byte[] original = File.ReadAllBytes(target.FullPath);
        Assert.True(DjTextures.Apply(target, Solid(800, 200, 40, 90, 200, 128), FitMode.Fill, out _, out string error), error);
        Assert.True(LowestAlpha(File.ReadAllBytes(target.FullPath), out _) >= 254);
        Assert.True(DjTextures.Restore(target, out error), error);
        Assert.Equal(original, File.ReadAllBytes(target.FullPath));
    }
}
