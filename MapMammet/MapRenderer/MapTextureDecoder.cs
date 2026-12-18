using System;
using System.Buffers.Binary;
using System.Threading.Tasks;
using Dalamud.Utility;
using Lumina.Data.Files;

namespace MapMammet.MapRenderer;

/// <summary>
/// An RGBA32 image decoded from a map texture.
/// </summary>
public sealed record RgbaImage(byte[] Pixels, int Width, int Height);

/// <summary>
/// CPU-side decoding and blending for map textures.
///
/// Map foregrounds (ui/map/.../xxx_m.tex) and their parchment backgrounds (xxx_m_m.tex / m_m.tex) are BC1 (DXT1).
/// BC1 has a 1-bit alpha mode: when color0 &lt;= color1 the fourth palette entry is fully transparent.
/// The GPU honours that, but Lumina's GetRgbaImageData() decodes it as opaque black, which is why maps that
/// Mappy blends on the CPU used to show a solid black map (e.g. Lavender Beds) or a black border around
/// dungeon maps. This decoder follows the GPU rules instead, and handles any texture size so that
/// HD map texture mods (e.g. 4096x4096) no longer break the hard-coded 2048x2048 assumptions.
/// </summary>
public static class MapTextureDecoder
{
    public static RgbaImage Decode(TexFile file)
    {
        int width = file.Header.Width;
        int height = file.Header.Height;

        if (file.Header.Format is TexFile.TextureFormat.BC1 && TryDecodeBc1(file.TextureBuffer.RawData, width, height) is { } bc1) {
            return new RgbaImage(bc1, width, height);
        }

        var pixels = file.GetRgbaImageData();
        var expected = width * height * 4;

        if (pixels.Length < expected) {
            throw new InvalidOperationException($"Decoded texture is {pixels.Length} bytes, expected {expected} for {width}x{height}");
        }

        return new RgbaImage(pixels, width, height);
    }

    /// <summary>
    /// Multiplies foreground and background like the native map does. Output takes the foreground's size;
    /// the background is resampled if its size differs (texture mods).
    /// Both opaque: per-channel bg*fg/255. Only one opaque: that one. Neither: fully transparent.
    /// </summary>
    public static RgbaImage Blend(RgbaImage background, RgbaImage foreground)
    {
        var bg = Resize(background, foreground.Width, foreground.Height);
        var fg = foreground.Pixels;
        var result = new byte[fg.Length];

        Parallel.For(0, foreground.Height, y => {
            var rowStart = y * foreground.Width * 4;
            var rowEnd = rowStart + foreground.Width * 4;

            for (var i = rowStart; i < rowEnd; i += 4) {
                var bgOpaque = bg.Pixels[i + 3] is not 0;
                var fgOpaque = fg[i + 3] is not 0;

                if (bgOpaque && fgOpaque) {
                    result[i + 0] = (byte)(bg.Pixels[i + 0] * fg[i + 0] / 255);
                    result[i + 1] = (byte)(bg.Pixels[i + 1] * fg[i + 1] / 255);
                    result[i + 2] = (byte)(bg.Pixels[i + 2] * fg[i + 2] / 255);
                    result[i + 3] = Math.Max(bg.Pixels[i + 3], fg[i + 3]);
                }
                else if (fgOpaque) {
                    Buffer.BlockCopy(fg, i, result, i, 4);
                }
                else if (bgOpaque) {
                    Buffer.BlockCopy(bg.Pixels, i, result, i, 4);
                }
                // else: leave (0,0,0,0)
            }
        });

        return new RgbaImage(result, foreground.Width, foreground.Height);
    }

    /// <summary>
    /// Nearest-neighbour resample. Returns the input unchanged if it is already the requested size.
    /// </summary>
    public static RgbaImage Resize(RgbaImage source, int width, int height)
    {
        if (source.Width == width && source.Height == height) return source;

        var result = new byte[width * height * 4];

        Parallel.For(0, height, y => {
            var sourceY = (int)((long)y * source.Height / height);

            for (var x = 0; x < width; x++) {
                var sourceX = (int)((long)x * source.Width / width);
                Buffer.BlockCopy(source.Pixels, (sourceX + sourceY * source.Width) * 4, result, (x + y * width) * 4, 4);
            }
        });

        return new RgbaImage(result, width, height);
    }

    private static byte[]? TryDecodeBc1(byte[] raw, int width, int height)
    {
        if (width <= 0 || height <= 0) return null;

        var blocksWide = (width + 3) / 4;
        var blocksHigh = (height + 3) / 4;

        // Mip 0 is stored first in the texture buffer.
        if (raw.Length < blocksWide * blocksHigh * 8) return null;

        var result = new byte[width * height * 4];

        Parallel.For(0, blocksHigh, blockY => {
            Span<byte> palette = stackalloc byte[16];

            for (var blockX = 0; blockX < blocksWide; blockX++) {
                var block = raw.AsSpan((blockY * blocksWide + blockX) * 8, 8);
                var color0 = BinaryPrimitives.ReadUInt16LittleEndian(block);
                var color1 = BinaryPrimitives.ReadUInt16LittleEndian(block[2..]);
                var indices = BinaryPrimitives.ReadUInt32LittleEndian(block[4..]);

                Expand565(color0, palette[..4]);
                Expand565(color1, palette.Slice(4, 4));

                for (var channel = 0; channel < 3; channel++) {
                    int c0 = palette[channel];
                    int c1 = palette[4 + channel];

                    if (color0 > color1) {
                        palette[8 + channel] = (byte)((2 * c0 + c1 + 1) / 3);
                        palette[12 + channel] = (byte)((c0 + 2 * c1 + 1) / 3);
                    }
                    else {
                        palette[8 + channel] = (byte)((c0 + c1) / 2);
                        palette[12 + channel] = 0;
                    }
                }

                palette[11] = byte.MaxValue;
                palette[15] = color0 > color1 ? byte.MaxValue : (byte)0;

                for (var pixel = 0; pixel < 16; pixel++) {
                    var x = blockX * 4 + (pixel & 3);
                    var y = blockY * 4 + (pixel >> 2);
                    if (x >= width || y >= height) continue;

                    var entry = (int)((indices >> (pixel * 2)) & 3) * 4;
                    palette.Slice(entry, 4).CopyTo(result.AsSpan((x + y * width) * 4, 4));
                }
            }
        });

        return result;
    }

    private static void Expand565(ushort color, Span<byte> rgba)
    {
        var r = (color >> 11) & 0x1F;
        var g = (color >> 5) & 0x3F;
        var b = color & 0x1F;

        rgba[0] = (byte)((r << 3) | (r >> 2));
        rgba[1] = (byte)((g << 2) | (g >> 4));
        rgba[2] = (byte)((b << 3) | (b >> 2));
        rgba[3] = byte.MaxValue;
    }
}
