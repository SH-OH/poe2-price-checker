using Poe2PriceChecker.Core.Ninja;
using Poe2PriceChecker.Core.Rewards;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Tests;

/// <summary>보상 고르기: 이름 맞추기, 화면에서 목록 찾기, 값 매기기.</summary>
public sealed class RewardTests : IDisposable
{
    private readonly string cacheRoot = Path.Combine(Path.GetTempPath(), "poe2pc-tests-" + Guid.NewGuid().ToString("N"));

    private static readonly RewardMatcher Korean = new(RewardCatalog.Bundled, GameLanguage.Korean, [new ExchangeItem("new-rune", "새로 나온 아주 긴 룬", "Runes")]);

    // 1 디바인 = 200 엑잘티드.
    private const string CurrencyJson = """
        {"core":{"items":[],"rates":{"exalted":200},"primary":"divine"},
         "lines":[{"id":"exalted","primaryValue":0.005},{"id":"rune-of-renown","primaryValue":0.3},{"id":"lesser-mind-rune","primaryValue":0.001}],
         "items":[]}
        """;

    // 반지 값은 1, 2, 4, 5, 1000 디바인.
    private const string AccessoriesJson = """
        {"core":{"items":[],"rates":{"exalted":200},"primary":"divine"},
         "lines":[
           {"name":"Kalandra's Touch","primaryValue":1000},{"name":"Venopuncture","primaryValue":1},{"name":"Glowswarm","primaryValue":2},
           {"name":"Blackheart","primaryValue":4},{"name":"Icefang Orbit","primaryValue":5},{"name":"Headhunter","primaryValue":0.001}
         ]}
        """;

    [Fact]
    public void BundledRewardsAreComplete()
    {
        var catalog = RewardCatalog.Bundled;

        Assert.True(catalog.Rewards.Count > 200);
        Assert.All(catalog.Rewards, reward =>
        {
            Assert.NotEmpty(reward.Ko);
            Assert.NotEmpty(reward.En);
            Assert.All(reward.Counts, count => Assert.True(count > 0));
            Assert.Equal(reward.Kind == RewardKind.Exchange, reward.Id is not null);
            Assert.Equal(reward.Kind == RewardKind.Unique, reward.Slots is not null);
            Assert.All(reward.Slots ?? [], slot => Assert.NotEmpty(catalog.Uniques[slot].Names));
        });
    }

    [Theory]
    [InlineData("1x 명성의 룬", "명성의 룬", 1)]
    [InlineData("1×명성의 룬", "명성의 룬", 1)]
    [InlineData("1%고유 반지", "고유 반지", 1)]
    [InlineData("3× 신성한 오브", "신성한 오브", 3)]
    [InlineData("10x신성한 오브", "신성한 오브", 10)]
    // 곱하기 표시를 숫자로 읽었다.
    [InlineData("34 신성한 오브", "신성한 오브", 3)]
    // 받침 하나를 잘못 읽었고 앞뒤에 군더더기가 붙었다.
    [InlineData("ㅣ 1x 명섬의 룬 .", "명성의 룬", 1)]
    [InlineData("1x 새로 나온 아주 긴 룬", "새로 나온 아주 긴 룬", 1)]
    public void MatchesTextReadFromTheScreen(string text, string name, int count)
    {
        var match = Korean.Match(text);

        Assert.NotNull(match);
        Assert.Equal((name, count), (match.Reward.Ko, match.Count));
        Assert.True(match.CountRead);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1x")]
    [InlineData("체크포인트")]
    [InlineData("룬 명문 해제됨")]
    [InlineData("1x 전혀 없는 보상 이름")]
    public void DoesNotGuessUnknownText(string text) => Assert.Null(Korean.Match(text));

    [Fact]
    public void UsesTheSmallestCountWhenItCannotBeRead()
    {
        var match = Korean.Match("신성한 오브");

        Assert.NotNull(match);
        Assert.Equal(1, match.Count);
        Assert.False(match.CountRead);
    }

    [Fact]
    public void EveryNameMatchesItself()
    {
        foreach (var language in new[] { GameLanguage.Korean, GameLanguage.English })
        {
            var matcher = new RewardMatcher(RewardCatalog.Bundled, language);
            Assert.All(RewardCatalog.Bundled.Rewards, reward =>
            {
                var name = reward.NameFor(language);
                var match = matcher.Match(char.IsAsciiDigit(name[0]) ? name : $"{reward.Counts.Max()}x {name}");
                Assert.NotNull(match);
                Assert.Equal((name, reward.Counts.Max()), (match.Reward.NameFor(language), match.Count));
            });
        }
    }

    [Theory]
    [InlineData(1280, 720)]
    [InlineData(1920, 1080)]
    [InlineData(3840, 2160)]
    public void FindsTheListAndReadsItFromTheTop(int width, int height)
    {
        string[] names = ["1x 명성의 룬", "흐릿한 글자", "3x 신성한 오브", "1x 고유 반지", "1x 하위 정신 룬"];
        var (screen, boxes) = Screen(width, height, names.Length);

        var lines = RewardReader.Read(screen, new FakeReader(names), Korean);

        Assert.Equal(names, lines.Select(line => line.Text));
        Assert.Equal(["명성의 룬", null, "신성한 오브", "고유 반지", "하위 정신 룬"], lines.Select(line => line.Match?.Reward.Ko));
        Assert.All(lines.Zip(boxes), pair =>
        {
            Assert.InRange(pair.First.Box.Top, pair.Second.Top - height * 0.005, pair.Second.Top + height * 0.005);
            Assert.InRange(pair.First.Box.Bottom, pair.Second.Bottom - height * 0.005, pair.Second.Bottom + height * 0.005);
            Assert.InRange(pair.First.Box.Right, pair.Second.Right - height * 0.005, pair.Second.Right + height * 0.005);
        });
    }

    [Fact]
    public void FindsNothingWithoutAList()
    {
        var dark = new GrayImage(1920, 1080, Enumerable.Repeat((byte)30, 1920 * 1080).ToArray());
        Assert.Empty(RewardReader.Read(dark, new FakeReader(["1x 명성의 룬"]), Korean));

        // 비슷한 띠가 있어도 아는 이름이 없으면 보상 목록이 아니다.
        var (screen, _) = Screen(1920, 1080, 5);
        Assert.Empty(RewardReader.Read(screen, new FakeReader(["대화하기", "거래하기", "취소", "나가기", "도움말"]), Korean));
    }

    [Fact]
    public void ReadsOnlyTheChosenArea()
    {
        var (screen, boxes) = Screen(1920, 1080, 3);
        var area = new PixelBox(boxes[0].Left - 20, boxes[0].Top - 15, boxes[0].Right + 20, boxes[^1].Bottom + 15);

        var lines = RewardReader.ReadArea(screen, area, new FakeReader(["1x 명성의 룬", "1x 고유 반지", "1x 하위 정신 룬"]), Korean);

        Assert.Equal(["명성의 룬", "고유 반지", "하위 정신 룬"], lines.Select(line => line.Match?.Reward.Ko));
        Assert.InRange(lines[0].Box.Top, boxes[0].Top - 6, boxes[0].Top + 6);
    }

    [Fact]
    public async Task RecommendsTheMostValuableReward()
    {
        using var prices = await PricesAsync();
        var values = RewardAdvisor.Evaluate(
            Lines("1x 하위 정신 룬", "1x 명성의 룬", "2x 엑잘티드 오브", "1x 고유 투구", "1x 아주 희귀한 고유 아이템", "읽을 수 없는 줄"), prices, RewardCatalog.Bundled);

        Assert.Equal(1, values.Single(value => value.IsBest).Line.Box.Top);
        Assert.Equal(0.2, values[0].Exalted!.Value, 6);
        Assert.Equal(60, values[1].Exalted!.Value, 6);
        Assert.Equal(2, values[2].Exalted!.Value, 6);
        Assert.Equal((null, "무작위, 시세 없음"), (values[3].Exalted, values[3].Note));
        Assert.Equal((null, "시세 없음, 비쌀 수 있어요"), (values[4].Exalted, values[4].Note));
        Assert.Equal((null, "읽지 못했어요"), (values[5].Exalted, values[5].Note));
    }

    [Fact]
    public async Task RandomUniquesAreValuedAtTheLowerQuartile()
    {
        using var prices = await PricesAsync();
        var value = RewardAdvisor.Evaluate(Lines("1x 고유 반지"), prices, RewardCatalog.Bundled)[0];

        // 1, 2, 4, 5, 1000 디바인의 아래쪽 4분의 1은 2 디바인이다. 허리띠인 헤드헌터는 세지 않는다.
        Assert.Equal(400, value.Exalted!.Value, 6);
        Assert.Equal("무작위, 흔한 것 기준", value.Note);
    }

    [Fact]
    public async Task SaysSoWhenTheCountWasNotRead()
    {
        using var prices = await PricesAsync();
        var value = RewardAdvisor.Evaluate(Lines("신성한 오브"), prices, RewardCatalog.Bundled)[0];

        Assert.Equal(200, value.Exalted!.Value, 6);
        Assert.Equal("개수를 못 읽어 1개 값", value.Note);
    }

    [Fact]
    public void RecommendsNothingWithoutPrices()
    {
        using var prices = new NinjaPriceClient("test", cacheRoot, new FakeHandler(), periodicRefresh: false);
        var values = RewardAdvisor.Evaluate(Lines("1x 명성의 룬", "1x 신성한 오브"), prices, RewardCatalog.Bundled);

        Assert.All(values, value => Assert.Equal((null, "시세 없음", false), (value.Exalted, value.Note, value.IsBest)));
    }

    private static List<RewardLine> Lines(params string[] texts) =>
        texts.Select((text, index) => new RewardLine(new PixelBox(0, index, 10, index + 1), text, Korean.Match(text))).ToList();

    private async Task<NinjaPriceClient> PricesAsync()
    {
        var prices = new NinjaPriceClient(
            "test",
            cacheRoot,
            new FakeHandler().On(HttpMethod.Get, "type=Currency", CurrencyJson).On(HttpMethod.Get, "type=UniqueAccessories", AccessoriesJson),
            periodicRefresh: false);
        prices.Use("Standard");
        await prices.EnsureFreshAsync(CancellationToken.None);
        return prices;
    }

    /// <summary>어두운 화면 가운데에 밝은 띠를 게임과 같은 비율로 그린다. 띠 오른쪽에는 글자 대신 검은 점을 찍는다.</summary>
    private static (GrayImage Screen, List<PixelBox> Rows) Screen(int width, int height, int count)
    {
        var pixels = new byte[width * height];
        Array.Fill(pixels, (byte)30);
        int rowHeight = height * 51 / 1080, pitch = height * 63 / 1080, rowWidth = height * 290 / 1080;
        var rows = Enumerable.Range(0, count)
            .Select(index => new PixelBox(width / 3, height / 4 + index * pitch, width / 3 + rowWidth, height / 4 + index * pitch + rowHeight))
            .ToList();
        foreach (var row in rows)
        {
            for (var y = row.Top; y < row.Bottom; y++)
            {
                Array.Fill(pixels, (byte)185, y * width + row.Left, row.Width);
                if (y > row.Top + rowHeight / 3 && y < row.Bottom - rowHeight / 3)
                {
                    for (var x = row.Left + rowWidth / 2; x < row.Right - rowHeight / 4; x += 8)
                    {
                        Array.Fill(pixels, (byte)20, y * width + x, 3);
                    }
                }
            }
        }

        return (new GrayImage(width, height, pixels), rows);
    }

    /// <summary>정해 둔 글을 위에서부터 차례로 돌려준다.</summary>
    private sealed class FakeReader(IEnumerable<string> texts) : ILineReader
    {
        private readonly Queue<string> texts = new(texts);

        public string ReadLine(GrayImage line) => texts.TryDequeue(out var text) ? text : string.Empty;
    }

    public void Dispose()
    {
        if (Directory.Exists(cacheRoot))
        {
            Directory.Delete(cacheRoot, recursive: true);
        }
    }
}
