using Pickles_Playlist_Editor.Utils.Tex;
using Xunit;

namespace ScdAudioTests;

/// <summary>The atlas grid rule and the BC7 atlas writer for animated V6 screens.</summary>
public sealed class V6AtlasGridTests
{
    // (first frames, last frames, cell w, cell h, columns, rows, mips, inset)
    private static readonly (int From, int To, int W, int H, int C, int R, int Mips, double Inset)[] ScreenTable =
    {
        (2, 16, 512, 128, 2, 8, 3, 2), (17, 18, 448, 112, 2, 9, 3, 2), (19, 20, 384, 96, 2, 10, 3, 2),
        (21, 22, 352, 88, 2, 11, 2, 1), (23, 36, 320, 80, 3, 12, 3, 2), (37, 42, 288, 72, 3, 14, 2, 1),
        (43, 64, 256, 64, 4, 16, 3, 2),
    };

    private static readonly (int From, int To, int W, int H, int C, int R, int Mips, double Inset)[] LaptopTable =
    {
        (2, 6, 512, 288, 2, 3, 3, 2), (7, 8, 384, 216, 2, 4, 2, 1), (9, 28, 256, 144, 4, 7, 3, 2),
        (29, 112, 128, 72, 8, 14, 2, 1),
    };

    [Fact] // [AC-v6-screen-atlas-5]
    public void Grid_ScreenTable() => CheckTable(AtlasGrids.Screen, ScreenTable);

    [Fact] // [AC-v6-screen-atlas-5]
    public void Grid_LaptopTable() => CheckTable(AtlasGrids.Laptop, LaptopTable);

    private static void CheckTable(AtlasShape shape, (int From, int To, int W, int H, int C, int R, int Mips, double Inset)[] table)
    {
        Assert.Null(AtlasGrids.For(shape, 1));
        Assert.Null(AtlasGrids.For(shape, shape.MaxFrames + 1));
        foreach (var row in table)
            for (int n = row.From; n <= row.To; n++)
            {
                var g = AtlasGrids.For(shape, n);
                Assert.NotNull(g);
                Assert.Equal((row.W, row.H, row.C, row.R), (g!.CellWidth, g.CellHeight, g.Columns, g.Rows));
                Assert.Equal(row.Mips, AtlasGrids.MipLevels(g));
                Assert.Equal(row.Inset, AtlasGrids.InsetTexels(g));
            }
        Assert.Equal(shape.MaxFrames, table[^1].To);
    }

    [Fact] // [AC-v6-screen-atlas-5] [EDGE-v6-screen-atlas-2]
    public void Grid_Invariants()
    {
        foreach (var shape in new[] { AtlasGrids.Screen, AtlasGrids.Laptop })
            for (int n = 2; n <= shape.MaxFrames; n++)
            {
                var g = AtlasGrids.For(shape, n)!;
                Assert.True(g.CellWidth % 8 == 0 && g.CellHeight % 8 == 0 && g.CellWidth <= 512);
                Assert.True(g.Columns * g.CellWidth <= 1024 && g.Rows * g.CellHeight <= 1024 && g.Capacity >= n);
                int mips = AtlasGrids.MipLevels(g);
                Assert.InRange(mips, 2, 3);
                Assert.Equal(0.5 * (1 << (mips - 1)), AtlasGrids.InsetTexels(g));
                int m = g.CellWidth / shape.UnitWidth;
                Assert.Equal(0, m % 2);
                for (int bigger = m + 2; bigger <= shape.MaxMultiple && shape.UnitWidth * bigger <= 512; bigger += 2)
                    Assert.True((1024 / (shape.UnitWidth * bigger)) * (1024 / (shape.UnitHeight * bigger)) < n);
            }
    }

    [Theory] // [AC-v6-screen-atlas-5]
    [InlineData(true, 2)]
    [InlineData(true, 64)]
    [InlineData(false, 2)]
    [InlineData(false, 112)]
    public void TexAtlas_Bc7_1024(bool screen, int frames)
    {
        var grid = AtlasGrids.For(screen ? AtlasGrids.Screen : AtlasGrids.Laptop, frames)!;
        var cells = Cells(grid, frames);
        byte[] atlas = TexAtlas.Build(Donor(), grid, cells, out string error)!;
        Assert.True(atlas != null, error);

        var header = TexHeader.TryRead(atlas, out error);
        Assert.NotNull(header);
        Assert.Equal((TexFormat.Bc7, 1024, 1024, AtlasGrids.MipLevels(grid)), (header!.Format, header.Width, header.Height, header.MipCount));

        for (int k = 0; k < frames; k += Math.Max(1, frames / 7))
        {
            var back = TexAtlas.ReadCell(atlas, grid, k, out error)!;
            Assert.True(Psnr(cells[k], back) > 30, $"cell {k}");
        }

        // One changed cell changes no other cell's blocks at any level.
        var changed = cells.ToList();
        changed[1] = Solid(grid.CellWidth, grid.CellHeight, 250, 10, 10);
        byte[] other = TexAtlas.Build(Donor(), grid, changed, out error)!;
        for (int level = 0; level < header.MipCount; level++)
            for (int k = 0; k < frames; k++)
            {
                if (k == 1) continue;
                var r = grid.Cell(k);
                int across = (1024 >> level) / 4;
                for (int by = (r.Y >> level) / 4; by < ((r.Y + r.Height) >> level) / 4; by++)
                {
                    int start = header.MipOffsets[level] + (by * across + (r.X >> level) / 4) * 16;
                    int length = (r.Width >> level) / 4 * 16;
                    Assert.True(atlas.AsSpan(start, length).SequenceEqual(other.AsSpan(start, length)), $"level {level} cell {k}");
                }
            }
    }

    [Fact] // [EDGE-v6-screen-atlas-3]
    public void TexAtlas_TransparentFlattened()
    {
        var clear = new BgraImage(8, 8);
        for (int i = 0; i < clear.Pixels.Length; i += 4) { clear.Pixels[i + 2] = 200; clear.Pixels[i + 3] = 0; }
        var opaque = TexAtlas.Opaque(clear);
        for (int i = 0; i < opaque.Pixels.Length; i += 4)
            Assert.Equal((0, 0, 0, 255), (opaque.Pixels[i], opaque.Pixels[i + 1], opaque.Pixels[i + 2], opaque.Pixels[i + 3]));
    }

    [Fact] // [EDGE-v6-screen-atlas-16]
    public void TexAtlas_BadDonor_Refuses()
    {
        var grid = AtlasGrids.For(AtlasGrids.Screen, 2)!;
        Assert.Null(TexAtlas.Build(new byte[40], grid, Cells(grid, 2), out string error));
        Assert.False(string.IsNullOrEmpty(error));
        Assert.Null(TexAtlas.Build(Donor(), grid, new[] { Solid(8, 8, 1, 2, 3), Solid(8, 8, 1, 2, 3) }, out error));
    }

    internal static byte[] Donor()
    {
        // A 4x4 BC7 texture header the way the game writes them.
        var bytes = new byte[80 + 16];
        BitConverter.GetBytes(0x00800000u).CopyTo(bytes, 0);
        BitConverter.GetBytes((uint)TexFormat.Bc7).CopyTo(bytes, 4);
        BitConverter.GetBytes((ushort)4).CopyTo(bytes, 8);
        BitConverter.GetBytes((ushort)4).CopyTo(bytes, 10);
        BitConverter.GetBytes((ushort)1).CopyTo(bytes, 12);
        bytes[14] = 1;
        BitConverter.GetBytes(80).CopyTo(bytes, 0x1C);
        return bytes;
    }

    internal static List<BgraImage> Cells(AtlasGrid grid, int frames) =>
        Enumerable.Range(0, frames).Select(k =>
        {
            var img = new BgraImage(grid.CellWidth, grid.CellHeight);
            for (int y = 0; y < img.Height; y++)
                for (int x = 0; x < img.Width; x++)
                {
                    int i = (y * img.Width + x) * 4;
                    img.Pixels[i] = (byte)(k * 37 % 256);
                    img.Pixels[i + 1] = (byte)(x * 255 / img.Width);
                    img.Pixels[i + 2] = (byte)(y * 255 / img.Height);
                    img.Pixels[i + 3] = 255;
                }
            return img;
        }).ToList();

    private static BgraImage Solid(int w, int h, byte r, byte g, byte b)
    {
        var img = new BgraImage(w, h);
        for (int i = 0; i < img.Pixels.Length; i += 4) { img.Pixels[i] = b; img.Pixels[i + 1] = g; img.Pixels[i + 2] = r; img.Pixels[i + 3] = 255; }
        return img;
    }

    private static double Psnr(BgraImage a, BgraImage b)
    {
        double sum = 0;
        for (int i = 0; i < a.Pixels.Length; i++) { double d = a.Pixels[i] - b.Pixels[i]; sum += d * d; }
        double mse = sum / a.Pixels.Length;
        return mse == 0 ? 99 : 10 * Math.Log10(255.0 * 255.0 / mse);
    }
}
