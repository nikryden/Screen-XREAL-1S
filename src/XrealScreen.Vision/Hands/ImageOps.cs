using System.Numerics;

namespace XrealScreen.Vision.Hands;

/// <summary>Image preparation for the hand models (grayscale in, RGB float tensors out).</summary>
internal static class ImageOps
{
    /// <summary>
    /// 3×3 Gaussian blur (1-2-1) of an 8-bit grayscale image into <paramref name="dst"/> (width × height floats).
    /// The Eye image is too sharp/noisy for the models without it (hand test 2026-10-29).
    /// </summary>
    public static void Blur3x3(ReadOnlySpan<byte> src, int width, int height, int stride, Span<float> dst)
    {
        if (dst.Length < width * height)
        {
            throw new ArgumentException("Destination is too small.", nameof(dst));
        }

        if (width < 2 || height < 2)
        {
            throw new ArgumentException("Image must be at least 2×2.");
        }

        // integer sums (horizontal 1-2-1 per row, then vertical 1-2-1 of three row sums, at most 16 × 255) are exact,
        // so the result equals the float version; SIMD on both passes (1280×720: ~7 ms scalar → ~1 ms, 2026-12-03)
        ushort[] above = new ushort[width], row = new ushort[width], below = new ushort[width];
        HorizontalRow(src[..width], row);
        row.CopyTo(above); // the row above row 0 repeats row 0
        for (int y = 0; y < height; y++)
        {
            bool last = y + 1 == height;
            if (!last)
            {
                HorizontalRow(src.Slice((y + 1) * stride, width), below);
            }

            VerticalRow(above, row, last ? row : below, dst.Slice(y * width, width)); // the last row repeats itself below
            (above, row, below) = (row, below, above);
        }
    }

    /// <summary>1-2-1 of one 8-bit row into sums (edges repeat the border pixel).</summary>
    private static void HorizontalRow(ReadOnlySpan<byte> line, Span<ushort> sums)
    {
        int w = line.Length;
        sums[0] = (ushort)(3 * line[0] + line[1]);
        int x = 1;
        int step = Vector<byte>.Count;
        for (; x + step + 1 <= w; x += step)
        {
            Vector.Widen(new Vector<byte>(line.Slice(x - 1)), out var l0, out var l1);
            Vector.Widen(new Vector<byte>(line.Slice(x)), out var m0, out var m1);
            Vector.Widen(new Vector<byte>(line.Slice(x + 1)), out var r0, out var r1);
            (l0 + m0 + m0 + r0).CopyTo(sums.Slice(x));
            (l1 + m1 + m1 + r1).CopyTo(sums.Slice(x + Vector<ushort>.Count));
        }

        for (; x < w - 1; x++)
        {
            sums[x] = (ushort)(line[x - 1] + 2 * line[x] + line[x + 1]);
        }

        sums[w - 1] = (ushort)(line[w - 2] + 3 * line[w - 1]);
    }

    /// <summary>1-2-1 of three row sums, divided by 16, into floats.</summary>
    private static void VerticalRow(ReadOnlySpan<ushort> above, ReadOnlySpan<ushort> row, ReadOnlySpan<ushort> below, Span<float> dst)
    {
        int w = dst.Length;
        int x = 0;
        int step = Vector<ushort>.Count;
        var sixteenth = new Vector<float>(1f / 16);
        for (; x + step <= w; x += step)
        {
            var r = new Vector<ushort>(row.Slice(x));
            var sum = new Vector<ushort>(above.Slice(x)) + r + r + new Vector<ushort>(below.Slice(x));
            Vector.Widen(sum, out var lo, out var hi);
            (Vector.ConvertToSingle(lo) * sixteenth).CopyTo(dst.Slice(x));
            (Vector.ConvertToSingle(hi) * sixteenth).CopyTo(dst.Slice(x + Vector<uint>.Count));
        }

        for (; x < w; x++)
        {
            dst[x] = (above[x] + 2 * row[x] + below[x]) / 16f;
        }
    }

    /// <summary>
    /// Samples the square <paramref name="roi"/> of a grayscale float image into an NHWC RGB tensor of
    /// <paramref name="size"/>² pixels with values 0..1 (bilinear, black outside the image).
    /// </summary>
    public static void SampleToTensor(ReadOnlySpan<float> image, int width, int height, RotatedRect roi, int size, Span<float> tensor)
    {
        if (tensor.Length < size * size * 3)
        {
            throw new ArgumentException("Tensor is too small.", nameof(tensor));
        }

        float c = MathF.Cos(roi.Rotation);
        float s = MathF.Sin(roi.Rotation);
        for (int v = 0; v < size; v++)
        {
            float ny = ((v + 0.5f) / size - 0.5f) * roi.Size;
            for (int u = 0; u < size; u++)
            {
                float nx = ((u + 0.5f) / size - 0.5f) * roi.Size;
                float x = roi.CenterX + nx * c - ny * s - 0.5f;
                float y = roi.CenterY + nx * s + ny * c - 0.5f;
                float value = Bilinear(image, width, height, x, y) / 255f;
                int o = (v * size + u) * 3;
                tensor[o] = value;
                tensor[o + 1] = value;
                tensor[o + 2] = value;
            }
        }
    }

    private static float Bilinear(ReadOnlySpan<float> image, int width, int height, float x, float y)
    {
        int x0 = (int)MathF.Floor(x);
        int y0 = (int)MathF.Floor(y);
        float fx = x - x0;
        float fy = y - y0;
        return Pixel(image, width, height, x0, y0) * (1 - fx) * (1 - fy)
             + Pixel(image, width, height, x0 + 1, y0) * fx * (1 - fy)
             + Pixel(image, width, height, x0, y0 + 1) * (1 - fx) * fy
             + Pixel(image, width, height, x0 + 1, y0 + 1) * fx * fy;
    }

    private static float Pixel(ReadOnlySpan<float> image, int width, int height, int x, int y) =>
        (uint)x < (uint)width && (uint)y < (uint)height ? image[y * width + x] : 0f;
}
