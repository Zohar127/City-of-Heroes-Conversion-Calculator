namespace CohConverter.Core.Icons;

/// <summary>Decoded image: tightly packed, non-premultiplied RGBA bytes.</summary>
public sealed record RgbaImage(int Width, int Height, byte[] Pixels);

/// <summary>
/// Decodes a CoH ".texture" file: a small header (with the visible width and height) followed by a DDS image,
/// usually padded to a power of two. Supports uncompressed 32/24-bit DDS and DXT1/DXT3/DXT5.
/// </summary>
public static class TextureDecoder
{
    public static RgbaImage? Decode(byte[] tex)
    {
        if (tex.Length < 16) return null;
        var headerSize = BitConverter.ToInt32(tex, 0);
        var visibleW = BitConverter.ToInt32(tex, 8);
        var visibleH = BitConverter.ToInt32(tex, 12);
        if (headerSize <= 0 || headerSize + 128 > tex.Length) return null;
        if (tex[headerSize] != 'D' || tex[headerSize + 1] != 'D' || tex[headerSize + 2] != 'S') return null;

        var full = DecodeDds(tex.AsSpan(headerSize));
        if (full is null) return null;
        var w = visibleW > 0 && visibleW <= full.Width ? visibleW : full.Width;
        var h = visibleH > 0 && visibleH <= full.Height ? visibleH : full.Height;
        return w == full.Width && h == full.Height ? full : Crop(full, w, h);
    }

    private static RgbaImage Crop(RgbaImage img, int w, int h)
    {
        var px = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
            Buffer.BlockCopy(img.Pixels, y * img.Width * 4, px, y * w * 4, w * 4);
        return new RgbaImage(w, h, px);
    }

    public static RgbaImage? DecodeDds(ReadOnlySpan<byte> dds)
    {
        if (dds.Length < 128) return null;
        var height = BitConverter.ToInt32(dds[12..]);
        var width = BitConverter.ToInt32(dds[16..]);
        var pfFlags = BitConverter.ToUInt32(dds[80..]);
        var fourCC = System.Text.Encoding.ASCII.GetString(dds.Slice(84, 4));
        var bits = BitConverter.ToInt32(dds[88..]);
        var rMask = BitConverter.ToUInt32(dds[92..]);
        var gMask = BitConverter.ToUInt32(dds[96..]);
        var bMask = BitConverter.ToUInt32(dds[100..]);
        var aMask = BitConverter.ToUInt32(dds[104..]);
        if (width <= 0 || height <= 0 || width > 4096 || height > 4096) return null;
        var data = dds[128..];
        var px = new byte[width * height * 4];

        if ((pfFlags & 0x4) != 0)
        {
            switch (fourCC)
            {
                case "DXT1": DecodeBlocks(data, width, height, px, 8, DecodeDxt1Block); break;
                case "DXT3": DecodeBlocks(data, width, height, px, 16, DecodeDxt3Block); break;
                case "DXT5": DecodeBlocks(data, width, height, px, 16, DecodeDxt5Block); break;
                default: return null;
            }
            return new RgbaImage(width, height, px);
        }

        if (bits is not (32 or 24)) return null;
        var bpp = bits / 8;
        var hasAlpha = (pfFlags & 0x1) != 0 && aMask != 0;
        if (data.Length < width * height * bpp) return null;
        for (var i = 0; i < width * height; i++)
        {
            uint v = data[i * bpp] | (uint)data[i * bpp + 1] << 8 | (uint)data[i * bpp + 2] << 16;
            if (bpp == 4) v |= (uint)data[i * bpp + 3] << 24;
            px[i * 4] = Channel(v, rMask);
            px[i * 4 + 1] = Channel(v, gMask);
            px[i * 4 + 2] = Channel(v, bMask);
            px[i * 4 + 3] = hasAlpha ? Channel(v, aMask) : (byte)255;
        }
        return new RgbaImage(width, height, px);
    }

    private static byte Channel(uint v, uint mask)
    {
        if (mask == 0) return 0;
        var shift = System.Numerics.BitOperations.TrailingZeroCount(mask);
        var max = mask >> shift;
        var c = (v & mask) >> shift;
        return (byte)(max == 255 ? c : c * 255 / max);
    }

    private delegate void BlockDecoder(ReadOnlySpan<byte> block, Span<byte> rgba16);

    private static void DecodeBlocks(ReadOnlySpan<byte> data, int width, int height, byte[] px, int blockBytes, BlockDecoder dec)
    {
        var bw = (width + 3) / 4;
        var bh = (height + 3) / 4;
        Span<byte> block = stackalloc byte[64];
        for (var by = 0; by < bh; by++)
        for (var bx = 0; bx < bw; bx++)
        {
            var off = (by * bw + bx) * blockBytes;
            if (off + blockBytes > data.Length) return;
            dec(data.Slice(off, blockBytes), block);
            for (var y = 0; y < 4; y++)
            for (var x = 0; x < 4; x++)
            {
                var px0 = bx * 4 + x;
                var py0 = by * 4 + y;
                if (px0 >= width || py0 >= height) continue;
                var d = (py0 * width + px0) * 4;
                var s = (y * 4 + x) * 4;
                px[d] = block[s];
                px[d + 1] = block[s + 1];
                px[d + 2] = block[s + 2];
                px[d + 3] = block[s + 3];
            }
        }
    }

    private static void ColorBlock(ReadOnlySpan<byte> b, Span<byte> outRgba, bool dxt1)
    {
        var c0 = (ushort)(b[0] | b[1] << 8);
        var c1 = (ushort)(b[2] | b[3] << 8);
        Span<byte> pal = stackalloc byte[16];
        Rgb565(c0, pal[..4]);
        Rgb565(c1, pal.Slice(4, 4));
        if (!dxt1 || c0 > c1)
        {
            for (var i = 0; i < 3; i++)
            {
                pal[8 + i] = (byte)((2 * pal[i] + pal[4 + i]) / 3);
                pal[12 + i] = (byte)((pal[i] + 2 * pal[4 + i]) / 3);
            }
            pal[11] = pal[15] = 255;
        }
        else
        {
            for (var i = 0; i < 3; i++) pal[8 + i] = (byte)((pal[i] + pal[4 + i]) / 2);
            pal[11] = 255;
            pal[12] = pal[13] = pal[14] = pal[15] = 0;
        }
        var idx = (uint)(b[4] | b[5] << 8 | b[6] << 16 | b[7] << 24);
        for (var i = 0; i < 16; i++)
        {
            var c = (int)((idx >> (2 * i)) & 3);
            pal.Slice(c * 4, 4).CopyTo(outRgba.Slice(i * 4, 4));
        }
    }

    private static void Rgb565(ushort c, Span<byte> o)
    {
        o[0] = (byte)(((c >> 11) & 31) * 255 / 31);
        o[1] = (byte)(((c >> 5) & 63) * 255 / 63);
        o[2] = (byte)((c & 31) * 255 / 31);
        o[3] = 255;
    }

    private static void DecodeDxt1Block(ReadOnlySpan<byte> b, Span<byte> o) => ColorBlock(b, o, true);

    private static void DecodeDxt3Block(ReadOnlySpan<byte> b, Span<byte> o)
    {
        ColorBlock(b[8..], o, false);
        for (var i = 0; i < 16; i++)
        {
            var a = (b[i / 2] >> (4 * (i % 2))) & 0xF;
            o[i * 4 + 3] = (byte)(a * 17);
        }
    }

    private static void DecodeDxt5Block(ReadOnlySpan<byte> b, Span<byte> o)
    {
        ColorBlock(b[8..], o, false);
        int a0 = b[0], a1 = b[1];
        Span<byte> pal = stackalloc byte[8];
        pal[0] = (byte)a0;
        pal[1] = (byte)a1;
        if (a0 > a1)
            for (var i = 1; i < 7; i++) pal[i + 1] = (byte)(((7 - i) * a0 + i * a1) / 7);
        else
        {
            for (var i = 1; i < 5; i++) pal[i + 1] = (byte)(((5 - i) * a0 + i * a1) / 5);
            pal[6] = 0;
            pal[7] = 255;
        }
        ulong bitsA = 0;
        for (var i = 0; i < 6; i++) bitsA |= (ulong)b[2 + i] << (8 * i);
        for (var i = 0; i < 16; i++) o[i * 4 + 3] = pal[(int)((bitsA >> (3 * i)) & 7)];
    }
}
