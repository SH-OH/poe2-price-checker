namespace Poe2PriceChecker.Core.Rewards;

/// <summary>밝기만 담은 그림. 왼쪽 위부터 한 줄씩, 0(검정)부터 255(흰색)까지.</summary>
public sealed record GrayImage(int Width, int Height, byte[] Pixels)
{
    public byte this[int x, int y] => Pixels[y * Width + x];

    /// <summary>화면에서 읽은 32비트(파랑, 초록, 빨강, 안 씀) 그림을 밝기로 바꾼다.</summary>
    public static GrayImage FromBgr32(int width, int height, byte[] bgr)
    {
        var pixels = new byte[width * height];
        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i] = (byte)((bgr[i * 4] * 29 + bgr[i * 4 + 1] * 150 + bgr[i * 4 + 2] * 77) >> 8);
        }

        return new GrayImage(width, height, pixels);
    }

    public GrayImage Crop(PixelBox box)
    {
        var pixels = new byte[box.Width * box.Height];
        for (var y = 0; y < box.Height; y++)
        {
            Array.Copy(Pixels, (box.Top + y) * Width + box.Left, pixels, y * box.Width, box.Width);
        }

        return new GrayImage(box.Width, box.Height, pixels);
    }

    /// <summary>크기를 바꾼다. 줄일 때는 겹치는 픽셀을 평균 내고, 늘릴 때는 부드럽게 잇는다.</summary>
    public GrayImage Resize(int width, int height) => Shrink(width, height) is { } small ? small : Enlarge(width, height);

    private GrayImage? Shrink(int width, int height)
    {
        if (width > Width || height > Height)
        {
            return null;
        }

        var pixels = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            int top = y * Height / height, bottom = Math.Max(top + 1, (y + 1) * Height / height);
            for (var x = 0; x < width; x++)
            {
                int left = x * Width / width, right = Math.Max(left + 1, (x + 1) * Width / width);
                var sum = 0;
                for (var row = top; row < bottom; row++)
                {
                    for (var column = left; column < right; column++)
                    {
                        sum += Pixels[row * Width + column];
                    }
                }

                pixels[y * width + x] = (byte)(sum / ((bottom - top) * (right - left)));
            }
        }

        return new GrayImage(width, height, pixels);
    }

    private GrayImage Enlarge(int width, int height)
    {
        // 가로로 늘린 뒤 세로로 늘린다. 네 점을 잇는 곡선(Catmull-Rom)이라 글자 가장자리가 덜 뭉개진다.
        var wide = new float[width * Height];
        for (var x = 0; x < width; x++)
        {
            var (start, weights) = Curve(x, width, Width);
            for (var y = 0; y < Height; y++)
            {
                var value = 0f;
                for (var i = 0; i < 4; i++)
                {
                    value += weights[i] * Pixels[y * Width + Math.Clamp(start + i, 0, Width - 1)];
                }

                wide[y * width + x] = value;
            }
        }

        var pixels = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            var (start, weights) = Curve(y, height, Height);
            for (var x = 0; x < width; x++)
            {
                var value = 0f;
                for (var i = 0; i < 4; i++)
                {
                    value += weights[i] * wide[Math.Clamp(start + i, 0, Height - 1) * width + x];
                }

                pixels[y * width + x] = (byte)Math.Clamp(value + 0.5f, 0, 255);
            }
        }

        return new GrayImage(width, height, pixels);
    }

    private static (int Start, float[] Weights) Curve(int target, int targetSize, int sourceSize)
    {
        var position = (target + 0.5f) * sourceSize / targetSize - 0.5f;
        var floor = (int)MathF.Floor(position);
        var t = position - floor;
        return (floor - 1,
        [
            ((-0.5f * t + 1) * t - 0.5f) * t,
            (1.5f * t - 2.5f) * t * t + 1,
            ((-1.5f * t + 2) * t + 0.5f) * t,
            (0.5f * t - 0.5f) * t * t,
        ]);
    }
}

/// <summary>그림 안의 네모. Right와 Bottom은 들어가지 않는다.</summary>
public readonly record struct PixelBox(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;

    public PixelBox Offset(int x, int y) => new(Left + x, Top + y, Right + x, Bottom + y);
}
