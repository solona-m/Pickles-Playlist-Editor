using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Pickles_Playlist_Editor.Utils.Tex
{
    /// <summary>
    /// GIF frames on one 1024x1024 BC7 texture, one grid cell each. Every mip of a cell is shrunk from
    /// that cell alone, so no block ever mixes two frames.
    /// </summary>
    internal static class TexAtlas
    {
        private const int SurfaceTableOffset = 0x1C;
        private const int MaxMips = 13;

        /// <summary>The atlas, with the donor's header patched to size, format and mips; null with a reason.</summary>
        public static byte[]? Build(byte[] donorTexture, AtlasGrid grid, IReadOnlyList<BgraImage> cells,
            out string error, TexFormat format = TexFormat.Bc7)
        {
            var donor = TexHeader.TryRead(donorTexture, out error);
            if (donor == null) return null;
            if (donor.Depth > 1 || donorTexture[15] > 1) { error = "Volume and array textures cannot donate a header."; return null; }
            var codec = BlockCodec.For(format, out error);
            if (codec == null) return null;
            if (cells.Count < 1 || cells.Count > grid.Capacity)
            {
                error = $"{cells.Count} frames do not fit a {grid.Columns}x{grid.Rows} grid.";
                return null;
            }
            foreach (var cell in cells)
                if (cell.Width != grid.CellWidth || cell.Height != grid.CellHeight)
                {
                    error = $"A frame is {cell.Width}x{cell.Height}, not the {grid.CellWidth}x{grid.CellHeight} cell.";
                    return null;
                }

            int levels = AtlasGrids.MipLevels(grid), side = AtlasGrid.Side, bytes = codec.BlockBytes;
            var offsets = new int[levels];
            int total = TexHeader.Size;
            for (int l = 0; l < levels; l++)
            {
                offsets[l] = total;
                total += (side >> l) / 4 * ((side >> l) / 4) * bytes;
            }

            var result = new byte[total];
            Array.Copy(donorTexture, result, TexHeader.Size);
            BitConverter.GetBytes((uint)format).CopyTo(result, 4);
            BitConverter.GetBytes((ushort)side).CopyTo(result, 8);
            BitConverter.GetBytes((ushort)side).CopyTo(result, 10);
            BitConverter.GetBytes((ushort)1).CopyTo(result, 12);
            result[14] = (byte)levels;
            result[15] = 0;
            for (int i = 0; i < 3; i++)
            {
                uint lod = BitConverter.ToUInt32(donorTexture, 0x10 + i * 4);
                BitConverter.GetBytes(Math.Min(lod, (uint)(levels - 1))).CopyTo(result, 0x10 + i * 4);
            }
            for (int l = 0; l < MaxMips; l++)
                BitConverter.GetBytes(l < levels ? offsets[l] : 0).CopyTo(result, SurfaceTableOffset + l * 4);

            for (int l = 0; l < levels; l++)
            {
                int levelSide = side >> l, across = levelSide / 4;
                var canvas = new BgraImage(levelSide, levelSide);
                for (int k = 0; k < cells.Count; k++)
                {
                    var rect = grid.Cell(k);
                    var image = l == 0 ? cells[k] : ImageOps.Resize(cells[k], rect.Width >> l, rect.Height >> l);
                    Blit(image, canvas, rect.X >> l, rect.Y >> l);
                }
                Encode(canvas, codec, result, offsets[l], across);
            }

            if (TexHeader.TryRead(result, out error) is not { } check || check.MipCount != levels)
            {
                error = "The atlas header does not read back: " + error;
                return null;
            }
            error = string.Empty;
            return result;
        }

        /// <summary>Cell k at mip 0, decoded.</summary>
        public static BgraImage? ReadCell(byte[] atlas, AtlasGrid grid, int k, out string error)
        {
            var header = TexHeader.TryRead(atlas, out error);
            if (header == null) return null;
            var codec = BlockCodec.For(header.Format, out error);
            if (codec == null) return null;
            var rect = grid.Cell(k);
            if (header.Width < rect.X + rect.Width || header.Height < rect.Y + rect.Height
                || (long)header.MipOffsets[0] + header.MipByteLength(0, codec.BlockBytes) > atlas.Length)
            {
                error = "The atlas is smaller than its grid.";
                return null;
            }

            var image = new BgraImage(rect.Width, rect.Height);
            Span<byte> tile = stackalloc byte[64];
            int across = header.BlocksAcross(0);
            for (int by = 0; by < rect.Height / 4; by++)
                for (int bx = 0; bx < rect.Width / 4; bx++)
                {
                    int offset = header.MipOffsets[0] + ((rect.Y / 4 + by) * across + rect.X / 4 + bx) * codec.BlockBytes;
                    codec.DecodeBlock(atlas.AsSpan(offset, codec.BlockBytes), tile);
                    for (int ty = 0; ty < 4; ty++)
                        tile.Slice(ty * 16, 16).CopyTo(image.Pixels.AsSpan(((by * 4 + ty) * rect.Width + bx * 4) * 4, 16));
                }
            return image;
        }

        /// <summary>Each frame fitted to the grid's cell and made opaque: what the preview and Apply both encode.</summary>
        public static List<BgraImage> FitCells(IReadOnlyList<BgraImage> frames, AtlasGrid grid, FitMode fit)
        {
            var cells = new List<BgraImage>(frames.Count);
            foreach (var frame in frames) cells.Add(Opaque(FitCell(frame, grid.CellWidth, grid.CellHeight, fit)));
            return cells;
        }

        // Fill crops the source before resampling, so a very narrow frame is never scaled up whole.
        private static BgraImage FitCell(BgraImage frame, int width, int height, FitMode fit)
        {
            if (fit != FitMode.Fill) return ImageOps.FitTo(frame, width, height, fit);
            double cover = Math.Max((double)width / frame.Width, (double)height / frame.Height);
            int cropWidth = Math.Clamp((int)Math.Round(width / cover), 1, frame.Width);
            int cropHeight = Math.Clamp((int)Math.Round(height / cover), 1, frame.Height);
            var window = ImageOps.Crop(frame, (frame.Width - cropWidth) / 2, (frame.Height - cropHeight) / 2, cropWidth, cropHeight);
            return ImageOps.Resize(window, width, height);
        }

        /// <summary>Straight alpha flattened onto black: the screens draw opaque.</summary>
        public static BgraImage Opaque(BgraImage source)
        {
            var result = ImageOps.FlattenOntoBlack(source);
            for (int i = 3; i < result.Pixels.Length; i += 4) result.Pixels[i] = 255;
            return result;
        }

        private static void Blit(BgraImage source, BgraImage canvas, int x, int y)
        {
            for (int row = 0; row < source.Height; row++)
                Buffer.BlockCopy(source.Pixels, row * source.Stride, canvas.Pixels, ((y + row) * canvas.Width + x) * 4, source.Stride);
        }

        private static void Encode(BgraImage canvas, IBlockCodec codec, byte[] result, int offset, int across)
        {
            int bytes = codec.BlockBytes;
            Parallel.For(0, canvas.Height / 4, by =>
            {
                Span<byte> tile = stackalloc byte[64];
                for (int bx = 0; bx < across; bx++)
                {
                    for (int ty = 0; ty < 4; ty++)
                        canvas.Pixels.AsSpan(((by * 4 + ty) * canvas.Width + bx * 4) * 4, 16).CopyTo(tile.Slice(ty * 16, 16));
                    codec.EncodeBlock(tile, result.AsSpan(offset + (by * across + bx) * bytes, bytes));
                }
            });
        }
    }
}
