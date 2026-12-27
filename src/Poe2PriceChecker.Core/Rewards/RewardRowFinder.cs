namespace Poe2PriceChecker.Core.Rewards;

/// <summary>
/// 게임 화면에서 보상 목록을 찾는다. 보상은 어두운 바탕 위에 같은 높이의 밝은 양피지 띠가 같은 간격으로 쌓인 모양이다.
/// 화면 크기나 창 위치에 기대지 않고 이 모양만 본다.
/// </summary>
public static class RewardRowFinder
{
    /// <summary>찾기 전에 화면을 이 높이로 줄인다. 글자가 바탕에 섞여 띠가 끊기지 않고, 빨리 찾는다.</summary>
    private const int WorkHeight = 720;

    /// <summary>화면 밝기 설정에 따라 양피지의 밝기가 달라서 기준을 바꿔 가며 찾는다.</summary>
    private static readonly int[] Thresholds = [145, 125, 165, 105, 185, 85, 205];

    /// <summary>한 번에 고를 수 있는 보상은 많아야 이 정도다.</summary>
    private const int MaxRows = 16;

    /// <summary>보상 목록으로 보이는 띠 묶음을 그럴듯한 순서로 돌려준다. 묶음 안은 위에서 아래 순서다.</summary>
    /// <param name="screenHeight">게임 화면의 높이. 화면 일부만 넘길 때는 원래 화면의 높이를 준다.</param>
    public static IReadOnlyList<IReadOnlyList<PixelBox>> Find(GrayImage screen, int? screenHeight = null)
    {
        var scale = Math.Min(1, (double)WorkHeight / (screenHeight ?? screen.Height));
        var small = screen.Resize(Math.Max(1, (int)Math.Round(screen.Width * scale)), Math.Max(1, (int)Math.Round(screen.Height * scale)));
        var unit = (screenHeight ?? screen.Height) * scale;

        var found = new List<List<PixelBox>>();
        foreach (var threshold in Thresholds)
        {
            foreach (var group in Group(Bands(small, threshold, unit), unit))
            {
                // 다른 밝기 기준에서 이미 찾은 자리면 줄이 더 많은 쪽만 남긴다.
                var same = found.FindIndex(other => Overlaps(other, group));
                if (same < 0)
                {
                    found.Add(group);
                }
                else if (group.Count > found[same].Count)
                {
                    found[same] = group;
                }
            }
        }

        double scaleX = (double)screen.Width / small.Width, scaleY = (double)screen.Height / small.Height;
        return found
            .OrderByDescending(group => group.Count)
            .Select(IReadOnlyList<PixelBox> (group) => group.Select(box => new PixelBox(
                (int)(box.Left * scaleX),
                (int)(box.Top * scaleY),
                Math.Min(screen.Width, (int)(box.Right * scaleX)),
                Math.Min(screen.Height, (int)(box.Bottom * scaleY)))).ToList())
            .ToList();
    }

    /// <summary>기준보다 밝은 가로 띠를 모두 찾는다. 높이가 보상 한 줄에 맞는 것만 돌려준다.</summary>
    private static List<PixelBox> Bands(GrayImage image, int threshold, double unit)
    {
        var minWidth = (int)(unit * 0.12);
        var maxHole = Math.Max(2, (int)(unit * 0.012));
        var open = new List<Band>();
        var done = new List<PixelBox>();
        for (var y = 0; y <= image.Height; y++)
        {
            var runs = y < image.Height ? Runs(image, y, threshold, minWidth, maxHole) : [];
            var next = new List<Band>();
            foreach (var (left, right) in runs)
            {
                var band = open.Where(candidate => Share(candidate.Left, candidate.Right, left, right) >= 0.6)
                    .MaxBy(candidate => Share(candidate.Left, candidate.Right, left, right));
                if (band is not null && open.Remove(band))
                {
                    band.Add(left, right);
                    next.Add(band);
                }
                else
                {
                    next.Add(new Band(y, left, right));
                }
            }

            done.AddRange(open.Select(band => band.Close(y)).Where(box => box.Height >= unit * 0.018 && box.Height <= unit * 0.065));
            open = next;
        }

        return done;
    }

    private static List<(int Left, int Right)> Runs(GrayImage image, int y, int threshold, int minWidth, int maxHole)
    {
        var runs = new List<(int, int)>();
        int start = -1, last = -1;
        for (var x = 0; x <= image.Width; x++)
        {
            if (x < image.Width && image[x, y] >= threshold)
            {
                start = start < 0 ? x : start;
                last = x;
            }
            else if (start >= 0 && (x == image.Width || x - last > maxHole))
            {
                if (last + 1 - start >= minWidth)
                {
                    runs.Add((start, last + 1));
                }

                start = -1;
            }
        }

        return runs;
    }

    /// <summary>오른쪽 끝과 높이가 같고 간격이 고른 띠끼리 묶는다. 혼자 있는 띠는 버린다.</summary>
    private static List<List<PixelBox>> Group(List<PixelBox> bands, double unit)
    {
        var groups = new List<List<PixelBox>>();
        var left = bands.OrderBy(box => box.Top).ToList();
        while (left.Count > 0)
        {
            var group = new List<PixelBox> { left[0] };
            left.RemoveAt(0);
            for (var i = 0; i < left.Count;)
            {
                var last = group[^1];
                var gap = left[i].Top - last.Bottom;
                var pitch = left[i].Top - last.Top;
                var steady = group.Count < 2 || Math.Abs(pitch - (group[1].Top - group[0].Top)) <= unit * 0.008;
                if (gap >= 1 && gap <= last.Height * 0.8 && steady
                    && Math.Abs(left[i].Right - last.Right) <= unit * 0.015
                    && Math.Abs(left[i].Height - last.Height) <= last.Height * 0.3
                    && Share(last.Left, last.Right, left[i].Left, left[i].Right) >= 0.6)
                {
                    group.Add(left[i]);
                    left.RemoveAt(i);
                }
                else
                {
                    i++;
                }
            }

            if (group.Count is >= 2 and <= MaxRows)
            {
                groups.Add(group);
            }
        }

        return groups;
    }

    private static bool Overlaps(List<PixelBox> first, List<PixelBox> second) =>
        first[0].Top < second[^1].Bottom && second[0].Top < first[^1].Bottom
        && first[0].Left < second[0].Right && second[0].Left < first[0].Right;

    /// <summary>두 가로 구간이 겹치는 정도. 1이면 똑같다.</summary>
    private static double Share(int left, int right, int otherLeft, int otherRight) =>
        (double)Math.Max(0, Math.Min(right, otherRight) - Math.Max(left, otherLeft)) / (Math.Max(right, otherRight) - Math.Min(left, otherLeft));

    /// <summary>아래로 이어지는 중인 띠. 찢어진 가장자리에 끌려가지 않도록 좌우 끝은 가운데 값을 쓴다.</summary>
    private sealed class Band(int top, int left, int right)
    {
        private readonly List<int> lefts = [left];
        private readonly List<int> rights = [right];

        public int Left { get; private set; } = left;
        public int Right { get; private set; } = right;

        public void Add(int nextLeft, int nextRight)
        {
            lefts.Add(nextLeft);
            rights.Add(nextRight);
            (Left, Right) = (nextLeft, nextRight);
        }

        public PixelBox Close(int bottom)
        {
            lefts.Sort();
            rights.Sort();
            return new PixelBox(lefts[lefts.Count / 2], top, rights[rights.Count / 2], bottom);
        }
    }
}
