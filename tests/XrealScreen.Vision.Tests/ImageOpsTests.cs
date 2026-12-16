using XrealScreen.Vision.Hands;

namespace XrealScreen.Vision.Tests;

public class ImageOpsTests
{
    [Fact]
    public void Blur_ConstantImage_StaysConstant_AndSkipsRowPadding()
    {
        const int w = 6, h = 4, stride = 8;
        var src = new byte[stride * h];
        for (int y = 0; y < h; y++)
        {
            Array.Fill(src, (byte)80, y * stride, w);
            Array.Fill(src, (byte)255, y * stride + w, stride - w); // padding must not leak in
        }

        var dst = new float[w * h];
        ImageOps.Blur3x3(src, w, h, stride, dst);

        Assert.All(dst, v => Assert.Equal(80f, v, 4));
    }

    [Fact]
    public void Blur_SinglePixel_Spreads1_2_1()
    {
        const int w = 5, h = 5;
        var src = new byte[w * h];
        src[2 * w + 2] = 160;
        var dst = new float[w * h];

        ImageOps.Blur3x3(src, w, h, w, dst);

        Assert.Equal(40f, dst[2 * w + 2], 4);   // 160 * 2/4 * 2/4
        Assert.Equal(20f, dst[2 * w + 1], 4);   // 160 * 1/4 * 2/4
        Assert.Equal(10f, dst[1 * w + 1], 4);   // 160 * 1/4 * 1/4
    }

    [Theory]
    [InlineData(2, 2, 2)]
    [InlineData(5, 3, 8)]
    [InlineData(67, 9, 70)] // not a multiple of the vector width
    [InlineData(1280, 720, 1280)] // the colour camera
    [InlineData(504, 378, 512)] // the grayscale feed (stride > width)
    public void Blur_EqualsAPlain3x3Blur_Exactly(int w, int h, int stride)
    {
        var rnd = new Random(w * 31 + h);
        var src = new byte[stride * h];
        rnd.NextBytes(src);
        var dst = new float[w * h];

        ImageOps.Blur3x3(src, w, h, stride, dst);

        int[] k = [1, 2, 1];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int sum = 0;
                for (int dy = -1; dy <= 1; dy++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int sx = Math.Clamp(x + dx, 0, w - 1), sy = Math.Clamp(y + dy, 0, h - 1);
                        sum += k[dx + 1] * k[dy + 1] * src[sy * stride + sx];
                    }
                }

                Assert.Equal(sum / 16f, dst[y * w + x]);
            }
        }
    }

    [Fact]
    public void SampleToTensor_AxisAlignedRegion_CopiesPixelsAsRgb01()
    {
        const int w = 4, h = 4;
        var image = new float[w * h];
        for (int i = 0; i < image.Length; i++)
        {
            image[i] = i * 10;
        }

        var tensor = new float[4 * 4 * 3];
        ImageOps.SampleToTensor(image, w, h, new RotatedRect(2, 2, 4, 0), 4, tensor);

        Assert.Equal(image[1 * w + 2] / 255f, tensor[(1 * 4 + 2) * 3], 4);
        Assert.Equal(tensor[0], tensor[1]);
        Assert.Equal(tensor[0], tensor[2]);
    }

    [Fact]
    public void SampleToTensor_OutsideTheImage_IsBlack()
    {
        var image = new float[4 * 4];
        Array.Fill(image, 255f);
        var tensor = new float[4 * 4 * 3];

        ImageOps.SampleToTensor(image, 4, 4, new RotatedRect(100, 100, 4, 0), 4, tensor);

        Assert.All(tensor, v => Assert.Equal(0f, v));
    }

    [Fact]
    public void SampleToTensor_Rotated90_TurnsTheImage()
    {
        // a bright column at x = 3 (right edge); rotated by +90° the crop's top row looks along it
        const int w = 4, h = 4;
        var image = new float[w * h];
        for (int y = 0; y < h; y++)
        {
            image[y * w + 3] = 255;
        }

        var tensor = new float[4 * 4 * 3];
        ImageOps.SampleToTensor(image, w, h, new RotatedRect(2, 2, 4, MathF.PI / 2), 4, tensor);

        // with +90° the crop's top row (v = 0) lies on the image's right column
        float topRowMean = Enumerable.Range(0, 4).Average(u => tensor[u * 3]);
        float bottomRowMean = Enumerable.Range(0, 4).Average(u => tensor[(3 * 4 + u) * 3]);
        Assert.True(topRowMean > bottomRowMean);
    }
}
