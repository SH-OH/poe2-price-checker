namespace Poe2PriceChecker.Core.Rewards;

/// <summary>글자 읽기. 한 줄짜리 그림을 받아 읽은 글을 돌려준다.</summary>
public interface ILineReader
{
    string ReadLine(GrayImage line);
}

/// <summary>화면에서 읽은 보상 한 줄. 무엇인지 알아보지 못했으면 Match가 null이다.</summary>
public sealed record RewardLine(PixelBox Box, string Text, RewardMatch? Match);

/// <summary>게임 화면 그림에서 보상 목록을 찾아 읽는다.</summary>
public static class RewardReader
{
    /// <summary>글자 읽기에 넘기는 한 줄의 높이. 여러 화면 크기로 시험해 가장 정확했던 값이다.</summary>
    private const int LineHeight = 64;

    /// <summary>글의 길이가 줄 높이의 몇 배까지인지.</summary>
    private const int MaxAspect = 16;

    /// <summary>모양만 비슷한 다른 화면일 수 있어서, 그럴듯한 묶음을 이만큼까지 읽어 본다.</summary>
    private const int MaxGroups = 4;

    /// <summary>한 번에 고를 수 있는 보상은 많아야 이 정도다.</summary>
    private const int MaxRows = 16;

    /// <summary>보상 목록을 찾아 위에서부터 돌려준다. 못 찾으면 빈 목록.</summary>
    /// <param name="screenHeight">화면 일부만 넘길 때 원래 화면의 높이.</param>
    public static IReadOnlyList<RewardLine> Read(GrayImage screen, ILineReader reader, RewardMatcher matcher, int? screenHeight = null)
    {
        IReadOnlyList<RewardLine> best = [];
        var bestCount = 0;
        foreach (var rows in RewardRowFinder.Find(screen, screenHeight).Take(MaxGroups))
        {
            var lines = ReadGroup(screen, rows, reader, matcher);
            var count = lines.Count(line => line.Match is not null);
            if (count > bestCount)
            {
                (best, bestCount) = (lines, count);
            }

            // 셋 이상 알아봤으면 보상 목록이 맞다. 다른 곳은 읽지 않는다.
            if (bestCount >= 3)
            {
                break;
            }
        }

        return best;
    }

    /// <summary>
    /// 사람이 직접 고른 자리를 읽는다. 양피지 띠가 뚜렷하지 않아도 글이 있는 줄을 찾아 읽는다.
    /// </summary>
    public static IReadOnlyList<RewardLine> ReadArea(GrayImage screen, PixelBox area, ILineReader reader, RewardMatcher matcher)
    {
        var part = screen.Crop(area);
        var lines = Read(part, reader, matcher, screen.Height);
        if (lines.Count == 0)
        {
            lines = TextRows(part, screen.Height).Select(row => ReadRow(part, row, reader, matcher)).Where(line => !IsNoise(line)).ToList();
        }

        return lines.Any(line => line.Match is not null)
            ? lines.Select(line => line with { Box = line.Box.Offset(area.Left, area.Top) }).ToList()
            : [];
    }

    /// <summary>글이 있는 줄. 글은 오른쪽에 붙어 있으므로 오른쪽 절반에서 바탕보다 훨씬 어두운 점이 있는 높이만 본다.</summary>
    private static IEnumerable<PixelBox> TextRows(GrayImage part, int screenHeight)
    {
        var start = -1;
        for (var y = 0; y <= part.Height; y++)
        {
            var ink = y < part.Height && HasText(part, y);
            if (ink && start < 0)
            {
                start = y;
            }
            else if (!ink && start >= 0)
            {
                var height = y - start;
                if (height >= screenHeight * 0.006 && height <= screenHeight * 0.03)
                {
                    // 글자 위아래로 양피지만큼 여유를 둔다.
                    var space = height * 2 / 3;
                    yield return new PixelBox(0, Math.Max(0, start - space), part.Width, Math.Min(part.Height, y + space));
                }

                start = -1;
            }
        }
    }

    private static bool HasText(GrayImage part, int y)
    {
        var line = part.Pixels.AsSpan(y * part.Width + part.Width / 2, part.Width - part.Width / 2).ToArray();
        var limit = line.Order().ElementAt(line.Length * 3 / 4) * 0.55;
        return line.Count(pixel => pixel < limit) >= 2;
    }

    /// <summary>
    /// 찾은 띠를 읽고, 같은 간격으로 위아래를 더 읽는다. 맨 위나 맨 아래 줄은 배경과 이어져 보여 띠로 찾지 못할 때가 있다.
    /// </summary>
    private static List<RewardLine> ReadGroup(GrayImage screen, IReadOnlyList<PixelBox> rows, ILineReader reader, RewardMatcher matcher)
    {
        // 줄마다 조금씩 다르게 찾은 좌우 끝과 높이를 가운데 값으로 맞춘다.
        int left = Median(rows.Select(row => row.Left)), right = Median(rows.Select(row => row.Right)), height = Median(rows.Select(row => row.Height));
        var pitch = (double)(rows[^1].Top - rows[0].Top) / (rows.Count - 1);
        var top = rows.Select((row, index) => (row.Top + row.Bottom - height) / 2.0 - index * pitch).Average();

        RewardLine? ReadAt(int index)
        {
            var start = (int)Math.Round(top + index * pitch);
            var box = new PixelBox(left, start, right, start + height);
            return box.Top >= 0 && box.Bottom <= screen.Height ? ReadRow(screen, box, reader, matcher) : null;
        }

        var lines = Enumerable.Range(0, rows.Count).Select(ReadAt).OfType<RewardLine>().ToList();
        if (!lines.Any(line => line.Match is not null))
        {
            return lines;
        }

        for (var index = -1; lines.Count < MaxRows && ReadAt(index) is { Match: not null } above; index--)
        {
            lines.Insert(0, above);
        }

        for (var index = rows.Count; lines.Count < MaxRows && ReadAt(index) is { Match: not null } below; index++)
        {
            lines.Add(below);
        }

        // 목록 위아래의 장식을 보상 줄로 잘못 찾은 것은 뺀다. 이름처럼 긴 글이 있으면 읽지 못한 보상일 수 있으니 남긴다.
        while (lines.Count > 0 && IsNoise(lines[0]))
        {
            lines.RemoveAt(0);
        }

        while (lines.Count > 0 && IsNoise(lines[^1]))
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return lines;
    }

    private static bool IsNoise(RewardLine line) => line.Match is null && line.Text.Count(char.IsLetter) < 3;

    private static int Median(IEnumerable<int> values)
    {
        var sorted = values.Order().ToList();
        return sorted[sorted.Count / 2];
    }

    private static RewardLine ReadRow(GrayImage screen, PixelBox row, ILineReader reader, RewardMatcher matcher)
    {
        if (TextImage(screen, row) is not { } image)
        {
            return new RewardLine(row, string.Empty, null);
        }

        var text = reader.ReadLine(image).Trim();
        return new RewardLine(row, text, matcher.Match(text));
    }

    /// <summary>양피지 한 줄에서 글자만 잘라 읽기 좋게 다듬는다. 글자가 없으면 null.</summary>
    internal static GrayImage? TextImage(GrayImage screen, PixelBox row)
    {
        // 찢어진 가장자리와 그림자를 뺀다.
        int insetY = Math.Max(1, row.Height / 9), insetX = Math.Max(2, row.Height / 9);
        var inner = new PixelBox(row.Left + insetX, row.Top + insetY, row.Right - insetX, row.Bottom - insetY);
        if (inner.Width < inner.Height || inner.Height < 8)
        {
            return null;
        }

        var strip = screen.Crop(inner);
        var paper = strip.Pixels.Order().ElementAt(strip.Pixels.Length / 2);
        var ink = Enumerable.Range(0, strip.Width).Where(x => HasInk(strip, x, paper * 0.6)).ToList();
        if (ink.Count == 0)
        {
            return null;
        }

        // 글은 오른쪽 끝에 붙어 있다. 오른쪽부터 보다가 한 글자만큼 비면 그 왼쪽은 룬 그림이므로 버린다.
        int right = ink[^1], left = right;
        for (var i = ink.Count - 1; i >= 0 && left - ink[i] <= strip.Height * 0.5; i--)
        {
            left = ink[i];
        }

        // 보상 이름치고 너무 길면 글이 아니라 무늬다. 읽어 봐야 느리기만 하다.
        if (right - left > strip.Height * MaxAspect)
        {
            return null;
        }

        var margin = Math.Max(2, strip.Height / 5);
        left = Math.Max(0, left - margin);
        right = Math.Min(strip.Width, right + 1 + margin);
        var text = strip.Crop(new PixelBox(left, 0, right, strip.Height));
        return Sharpen(text.Resize(Math.Max(1, text.Width * LineHeight / text.Height), LineHeight));
    }

    private static bool HasInk(GrayImage strip, int x, double limit)
    {
        for (var y = 0; y < strip.Height; y++)
        {
            if (strip[x, y] < limit)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>양피지의 얼룩을 지우고 글자를 검게, 바탕을 희게 만든다. 가장자리에는 흰 여백을 둔다.</summary>
    private static GrayImage Sharpen(GrayImage image)
    {
        // 주변의 밝은 정도를 바탕으로 보고 나눈다. 글자는 가늘어서 평균에 거의 영향을 주지 않는다.
        var radius = image.Height / 3;
        var sums = new long[(image.Width + 1) * (image.Height + 1)];
        for (var y = 0; y < image.Height; y++)
        {
            long line = 0;
            for (var x = 0; x < image.Width; x++)
            {
                line += Brightest(image, x, y);
                sums[(y + 1) * (image.Width + 1) + x + 1] = sums[y * (image.Width + 1) + x + 1] + line;
            }
        }

        var flat = new double[image.Pixels.Length];
        for (var y = 0; y < image.Height; y++)
        {
            int top = Math.Max(0, y - radius), bottom = Math.Min(image.Height, y + radius + 1);
            for (var x = 0; x < image.Width; x++)
            {
                int left = Math.Max(0, x - radius), right = Math.Min(image.Width, x + radius + 1);
                var sum = sums[bottom * (image.Width + 1) + right] - sums[top * (image.Width + 1) + right]
                    - sums[bottom * (image.Width + 1) + left] + sums[top * (image.Width + 1) + left];
                flat[y * image.Width + x] = image[x, y] / Math.Max(1.0, (double)sum / ((bottom - top) * (right - left)));
            }
        }

        var sorted = flat.Order().ToArray();
        double dark = sorted[sorted.Length / 100], light = Math.Max(dark + 0.01, sorted[sorted.Length * 7 / 10]);
        const int border = 10;
        int width = image.Width + border * 2, height = image.Height + border * 2;
        var pixels = new byte[width * height];
        Array.Fill(pixels, (byte)255);
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                pixels[(y + border) * width + x + border] = (byte)Math.Clamp((flat[y * image.Width + x] - dark) / (light - dark) * 255, 0, 255);
            }
        }

        return new GrayImage(width, height, pixels);
    }

    private static byte Brightest(GrayImage image, int x, int y)
    {
        byte value = 0;
        for (var row = Math.Max(0, y - 1); row <= Math.Min(image.Height - 1, y + 1); row++)
        {
            for (var column = Math.Max(0, x - 1); column <= Math.Min(image.Width - 1, x + 1); column++)
            {
                value = Math.Max(value, image[column, row]);
            }
        }

        return value;
    }
}
