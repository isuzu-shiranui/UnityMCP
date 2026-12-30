using System;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;

namespace UnityMCP.Editor.Handlers
{
    /// <summary>
    /// Loops over every pixel of a texture.
    /// </summary>
    /// <remarks>
    /// Two pixels are compared at a time as one <c>ulong</c>. Unity's Mono reports
    /// <c>System.Numerics.Vector&lt;T&gt;</c> as hardware accelerated and still runs it far slower than this.
    /// </remarks>
    internal static unsafe class PixelScan
    {
        /// <summary>What differs between two images of one size.</summary>
        internal sealed class Difference
        {
            public long Changed;
            public long SumDelta;
            public int MaxDelta;
            public int MinX = int.MaxValue;
            public int MinY = int.MaxValue;
            public int MaxX = -1;
            public int MaxY = -1;

            /// <summary>Changed pixels per grid cell, rows from the bottom.</summary>
            public int[] Cells;
        }

        public static Difference Compare(Texture2D a, Texture2D b, int threshold, int cells)
        {
            var width = a.width;
            var height = a.height;

            if (Raw(a, out var rawA, out var shift) && Raw(b, out var rawB, out var shiftB) && shift == shiftB)
            {
                return Compare(rawA, rawB, shift, width, height, threshold, cells);
            }

            fixed (Color32* pinnedA = a.GetPixels32(), pinnedB = b.GetPixels32())
            {
                return Compare((uint*)pinnedA, (uint*)pinnedB, 0, width, height, threshold, cells);
            }
        }

        private static Difference Compare(
            uint* a, uint* b, int shift, int width, int height, int threshold, int cells)
        {
            var found = new Difference { Cells = new int[cells * cells] };
            var cellOfColumn = new int[width];

            for (var x = 0; x < width; x++)
            {
                cellOfColumn[x] = x * cells / width;
            }

            // Two pixels, with the alpha of each masked out.
            var colour = 0x00FFFFFF00FFFFFFUL << shift;

            for (var y = 0; y < height; y++, a += width, b += width)
            {
                var cellRow = y * cells / height * cells;
                var x = 0;

                while (x < width)
                {
                    // A negative threshold counts equal pixels as changed, so they cannot be skipped.
                    if (threshold >= 0)
                    {
                        while (x + 1 < width && ((*(ulong*)(a + x) ^ *(ulong*)(b + x)) & colour) == 0)
                        {
                            x += 2;
                        }

                        if (x >= width)
                        {
                            break;
                        }
                    }

                    var pa = a[x] >> shift;
                    var pb = b[x] >> shift;
                    var delta = (int)(pa & 0xFF) - (int)(pb & 0xFF);
                    var green = (int)((pa >> 8) & 0xFF) - (int)((pb >> 8) & 0xFF);
                    var blue = (int)((pa >> 16) & 0xFF) - (int)((pb >> 16) & 0xFF);

                    if (delta < 0) delta = -delta;
                    if (green < 0) green = -green;
                    if (blue < 0) blue = -blue;
                    if (green > delta) delta = green;
                    if (blue > delta) delta = blue;

                    if (delta > threshold)
                    {
                        found.Changed++;
                        found.SumDelta += delta;
                        if (delta > found.MaxDelta) found.MaxDelta = delta;
                        if (x < found.MinX) found.MinX = x;
                        if (x > found.MaxX) found.MaxX = x;
                        if (y < found.MinY) found.MinY = y;
                        found.MaxY = y;
                        found.Cells[cellRow + cellOfColumn[x]]++;
                    }

                    x++;
                }
            }

            return found;
        }

        /// <summary>
        /// Scales one region of a texture, averaging when it shrinks and repeating pixels when it grows.
        /// </summary>
        public static Color32[] Scale(
            Texture2D source, int left, int bottom, int width, int height, int toWidth, int toHeight)
        {
            var stride = source.width;
            var first = ((long)bottom * stride) + left;

            if (Raw(source, out var raw, out var shift))
            {
                return Scale(raw + first, shift, stride, width, height, toWidth, toHeight);
            }

            fixed (Color32* pinned = source.GetPixels32())
            {
                return Scale((uint*)pinned + first, 0, stride, width, height, toWidth, toHeight);
            }
        }

        private static Color32[] Scale(
            uint* from, int shift, int stride, int width, int height, int toWidth, int toHeight)
        {
            var to = new Color32[toWidth * toHeight];
            var starts = new int[toWidth];
            var ends = new int[toWidth];

            for (var x = 0; x < toWidth; x++)
            {
                starts[x] = (int)((long)x * width / toWidth);
                ends[x] = Math.Max(starts[x] + 1, (int)((long)(x + 1) * width / toWidth));
            }

            for (var y = 0; y < toHeight; y++)
            {
                var y0 = (int)((long)y * height / toHeight);
                var y1 = Math.Max(y0 + 1, (int)((long)(y + 1) * height / toHeight));

                for (var x = 0; x < toWidth; x++)
                {
                    var x0 = starts[x];
                    var across = ends[x] - x0;
                    long r = 0, g = 0, b = 0;

                    for (var sy = y0; sy < y1; sy++)
                    {
                        var pixel = from + ((long)sy * stride) + x0;
                        var end = pixel + across;

                        for (; pixel < end; pixel++)
                        {
                            var value = *pixel >> shift;
                            r += value & 0xFF;
                            g += (value >> 8) & 0xFF;
                            b += (value >> 16) & 0xFF;
                        }
                    }

                    var count = (long)(y1 - y0) * across;
                    to[(y * toWidth) + x] = new Color32((byte)(r / count), (byte)(g / count), (byte)(b / count), 255);
                }
            }

            return to;
        }

        /// <summary>Sets every byte of a texture to 255, which is white in an 8-bit format.</summary>
        public static void FillWhite(Texture2D texture)
        {
            var data = texture.GetRawTextureData<byte>();
            UnsafeUtility.MemSet(NativeArrayUnsafeUtility.GetUnsafePtr(data), 0xFF, data.Length);
        }

        /// <summary>
        /// The texture's own pixels without a managed copy. Shifted right by <paramref name="shift"/>,
        /// each holds red, green and blue from the lowest byte up. Valid only while the texture is.
        /// </summary>
        private static bool Raw(Texture2D texture, out uint* pixels, out int shift)
        {
            var format = texture.format;
            pixels = null;
            // LoadImage replaces the texture's format, usually with ARGB32 for a PNG.
            shift = format == TextureFormat.ARGB32 ? 8 : 0;

            if (format != TextureFormat.ARGB32 && format != TextureFormat.RGBA32)
            {
                return false;
            }

            pixels = (uint*)NativeArrayUnsafeUtility.GetUnsafeReadOnlyPtr(texture.GetRawTextureData<uint>());
            return true;
        }
    }
}
