// Copyright © 2017-2026 QL-Win Contributors
//
// This file is part of QuickLook program.
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <http://www.gnu.org/licenses/>.

using System;
using System.IO;
using System.IO.Compression;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace QuickLook.Plugin.BlendViewer;

/// <summary>
/// Reads the embedded preview image out of a Blender <c>.blend</c> file.
///
/// A .blend file starts with a 12-byte header: the ASCII magic "BLENDER", a pointer-size
/// char ('_' = 32-bit, '-' = 64-bit), an endianness char ('v' = little, 'V' = big) and a
/// 3-char version. It is then a sequence of file-blocks, each introduced by a "BHead":
/// a 4-char code, a 4-byte data length, an old pointer (4 or 8 bytes), and two 4-byte ints.
/// When saved with "Save Preview Images" on, Blender writes a <c>TEST</c> block near the
/// very start (right after the <c>REND</c> block(s), before <c>GLOB</c>) whose data is
/// width (int), height (int) and then width*height RGBA pixels.
///
/// Modern Blender (3.0+) compresses the whole file with Zstandard by default; older files
/// used gzip, and some are uncompressed. We detect the wrapper from the first bytes and
/// decode just enough of the (decompressed) stream to reach the preview.
/// </summary>
internal static class BlendThumbnail
{
    // The preview always lives in the first few header blocks, so we never need to
    // decompress more than a little of the stream. This bounds work on huge files.
    private const long MaxScanBytes = 8L * 1024 * 1024;

    // A sane upper bound on the embedded preview's dimensions (Blender uses 128, some
    // builds 256); rejects garbage that would otherwise allocate absurd buffers.
    private const int MaxDimension = 2048;

    public static BitmapSource TryExtract(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);

            var magic = ReadN(fs, 4);
            if (magic == null)
                return null;
            fs.Position = 0;

            // gzip: 1F 8B
            if (magic[0] == 0x1F && magic[1] == 0x8B)
            {
                using var gz = new GZipStream(fs, CompressionMode.Decompress);
                return Parse(gz);
            }

            // Zstandard frame: 28 B5 2F FD
            if (magic[0] == 0x28 && magic[1] == 0xB5 && magic[2] == 0x2F && magic[3] == 0xFD)
            {
                using var zs = new ZstdSharp.DecompressionStream(fs);
                return Parse(zs);
            }

            return Parse(fs);
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource Parse(Stream s)
    {
        var head = ReadN(s, 12);
        if (head == null)
            return null;

        if (head[0] != 'B' || head[1] != 'L' || head[2] != 'E' || head[3] != 'N'
            || head[4] != 'D' || head[5] != 'E' || head[6] != 'R')
            return null;

        bool big;
        int bheadLen;   // size of a block header (BHead)
        int lenOffset;  // where the data length sits inside the BHead
        int lenSize;    // 4 or 8 bytes

        var p7 = head[7];
        if (p7 == (byte)'_' || p7 == (byte)'-')
        {
            // Classic header (12 bytes): "BLENDER", pointer-size ('_' = 32-bit, '-' = 64-bit),
            // endianness ('v'/'V'), 3-char version. BHead = code(4), len(4), old-pointer,
            // SDNA index(4), count(4).
            var is64 = p7 == (byte)'-';
            big = head[8] == (byte)'V';
            bheadLen = 4 + 4 + (is64 ? 8 : 4) + 4 + 4; // 20 or 24
            lenOffset = 4;
            lenSize = 4;
        }
        else
        {
            // New header (Blender 4.4+/5.x), 17 bytes total, e.g. "BLENDER17-01v0503".
            // Always little-endian and 64-bit. Each BHead is 32 bytes with an 8-byte data
            // length at offset 16; the block's data starts at offset 32.
            if (ReadN(s, 5) == null) // consume the 5 header bytes beyond the first 12
                return null;
            big = false;
            bheadLen = 32;
            lenOffset = 16;
            lenSize = 8;
        }

        long scanned = 0;
        while (scanned < MaxScanBytes)
        {
            var bh = ReadN(s, bheadLen);
            if (bh == null)
                return null;
            scanned += bheadLen;

            var dataLen = lenSize == 8
                ? ReadInt64(bh, lenOffset, big)
                : (uint)ReadInt32(bh, lenOffset, big);
            if (dataLen < 0 || dataLen > int.MaxValue)
                return null;

            // TEST = the thumbnail block.
            if (bh[0] == 'T' && bh[1] == 'E' && bh[2] == 'S' && bh[3] == 'T')
            {
                var data = ReadN(s, (int)dataLen);
                if (data == null || data.Length < 8)
                    return null;

                var w = ReadInt32(data, 0, big);
                var h = ReadInt32(data, 4, big);
                if (w <= 0 || h <= 0 || w > MaxDimension || h > MaxDimension)
                    return null;

                long need = (long)w * h * 4;
                if (8 + need > data.Length)
                    return null;

                return BuildBitmap(data, 8, w, h);
            }

            // The preview is always written before GLOB; once we are past the header
            // region (or at the end marker) there is nothing more to look for.
            if ((bh[0] == 'G' && bh[1] == 'L' && bh[2] == 'O' && bh[3] == 'B')
                || (bh[0] == 'E' && bh[1] == 'N' && bh[2] == 'D' && bh[3] == 'B'))
                return null;

            Skip(s, (int)dataLen);
            scanned += dataLen;
        }

        return null;
    }

    /// <summary>
    /// Builds a BGRA32 <see cref="BitmapSource"/> from Blender's RGBA pixels. Blender stores
    /// the preview bottom-up (OpenGL convention), so rows are flipped vertically here.
    /// </summary>
    private static BitmapSource BuildBitmap(byte[] data, int offset, int w, int h)
    {
        var stride = w * 4;
        var pixels = new byte[stride * h];

        for (var row = 0; row < h; row++)
        {
            var srcRow = offset + (h - 1 - row) * stride;
            var dstRow = row * stride;

            for (var x = 0; x < w; x++)
            {
                var sp = srcRow + x * 4;
                var dp = dstRow + x * 4;

                pixels[dp + 0] = data[sp + 2]; // B
                pixels[dp + 1] = data[sp + 1]; // G
                pixels[dp + 2] = data[sp + 0]; // R
                pixels[dp + 3] = data[sp + 3]; // A
            }
        }

        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>Reads exactly <paramref name="n"/> bytes, or returns null at EOF.</summary>
    private static byte[] ReadN(Stream s, int n)
    {
        var buf = new byte[n];
        var off = 0;
        while (off < n)
        {
            var r = s.Read(buf, off, n - off);
            if (r <= 0)
                return null;
            off += r;
        }
        return buf;
    }

    private static void Skip(Stream s, int n)
    {
        if (n <= 0)
            return;

        if (s.CanSeek)
        {
            s.Seek(n, SeekOrigin.Current);
            return;
        }

        var tmp = new byte[Math.Min(n, 64 * 1024)];
        var left = n;
        while (left > 0)
        {
            var r = s.Read(tmp, 0, Math.Min(left, tmp.Length));
            if (r <= 0)
                break;
            left -= r;
        }
    }

    private static int ReadInt32(byte[] b, int o, bool big)
    {
        return big
            ? (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3]
            : b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24);
    }

    private static long ReadInt64(byte[] b, int o, bool big)
    {
        uint lo, hi;
        if (big)
        {
            hi = (uint)ReadInt32(b, o, true);
            lo = (uint)ReadInt32(b, o + 4, true);
        }
        else
        {
            lo = (uint)ReadInt32(b, o, false);
            hi = (uint)ReadInt32(b, o + 4, false);
        }
        return (long)(((ulong)hi << 32) | lo);
    }
}
