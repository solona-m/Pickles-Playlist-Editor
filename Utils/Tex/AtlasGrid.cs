using System;

namespace Pickles_Playlist_Editor.Utils.Tex
{
    /// <summary>A screen's cell shape: cells are (UnitWidth·m) x (UnitHeight·m) for an even m.</summary>
    internal sealed record AtlasShape(int UnitWidth, int UnitHeight, int MaxMultiple, int MaxFrames);

    /// <summary>GIF frames laid out row-major on one Side x Side canvas.</summary>
    internal sealed record AtlasGrid(int Columns, int Rows, int CellWidth, int CellHeight)
    {
        public const int Side = 1024;

        public int Capacity => Columns * Rows;

        public TexRect Cell(int k) => new(k % Columns * CellWidth, k / Columns * CellHeight, CellWidth, CellHeight);
    }

    internal static class AtlasGrids
    {
        // Cells stay at most 512 wide; the canvas never passes 1024 a side.
        public static readonly AtlasShape Screen = new(16, 4, MaxMultiple: 32, MaxFrames: 64);
        public static readonly AtlasShape Laptop = new(64, 36, MaxMultiple: 8, MaxFrames: 112);   // provisional until the phase-1 delta

        /// <summary>The largest even multiple whose grid holds the frames; null below 2 or past the cap.</summary>
        public static AtlasGrid? For(AtlasShape shape, int frames)
        {
            if (frames < 2 || frames > shape.MaxFrames) return null;
            for (int m = shape.MaxMultiple & ~1; m >= 2; m -= 2)
            {
                int w = shape.UnitWidth * m, h = shape.UnitHeight * m;
                if (w > 512 || w > AtlasGrid.Side || h > AtlasGrid.Side) continue;
                var grid = new AtlasGrid(AtlasGrid.Side / w, AtlasGrid.Side / h, w, h);
                if (grid.Capacity >= frames) return grid;
            }
            return null;
        }

        /// <summary>Mip levels whose cells stay on whole blocks, at most 3.</summary>
        public static int MipLevels(AtlasGrid g)
        {
            int levels = 0;
            while (levels < 3 && g.CellWidth % (4 << levels) == 0 && g.CellHeight % (4 << levels) == 0) levels++;
            return Math.Max(1, levels);
        }

        /// <summary>Half a texel at the last mip level, in mip-0 texels.</summary>
        public static double InsetTexels(AtlasGrid g) => 0.5 * (1 << (MipLevels(g) - 1));
    }
}
