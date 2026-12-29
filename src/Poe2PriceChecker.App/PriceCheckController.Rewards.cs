using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Poe2PriceChecker.App.Native;
using Poe2PriceChecker.App.Ocr;
using Poe2PriceChecker.App.Views;
using Poe2PriceChecker.Core;
using Poe2PriceChecker.Core.Ninja;
using Poe2PriceChecker.Core.Rewards;
using Forms = System.Windows.Forms;

namespace Poe2PriceChecker.App;

/// <summary>
/// 보상 고르기. 베리시움 유적처럼 보상 하나를 고르는 화면에서 단축키를 누르면, 화면에 보이는 보상 이름을 읽어
/// 시세표(poe.ninja) 값을 옆에 붙이고 가장 비싼 것을 추천한다. 거래소에는 요청하지 않는다.
/// </summary>
internal sealed partial class PriceCheckController
{
    /// <summary>목록을 찾지 못한 뒤 이 시간 안에 단축키를 다시 누르면 자리를 직접 고른다.</summary>
    private static readonly TimeSpan ChooseAreaWithin = TimeSpan.FromSeconds(10);

    private RewardOverlay? rewardOverlay;
    private DispatcherTimer? rewardWatch;
    private int? rewardEscapeId;
    private bool readingRewards;
    private DateTimeOffset chooseAreaUntil = DateTimeOffset.MinValue;
    private TesseractLineReader? lineReader;
    private GameLanguage lineReaderLanguage;

    /// <summary>보상 고르기 단축키. 가격표가 떠 있으면 닫고, 아니면 화면을 읽는다.</summary>
    public async Task OnRewardHotkeyAsync()
    {
        if (readingRewards || ninja is not { } prices || store is null)
        {
            return;
        }

        if (settings.OnlyWhenGameFocused && !GameWindow.IsForeground())
        {
            Log.Write($"[보상] 앞 창이 POE2가 아니라 무시: {GameWindow.Describe().Summary}");
            return;
        }

        var showing = rewardWatch is not null;
        var chooseArea = DateTimeOffset.UtcNow < chooseAreaUntil;
        var covered = rewardOverlay is not null;
        CloseRewards();
        if (showing)
        {
            return;
        }

        readingRewards = true;
        var target = NativeMethods.GetForegroundWindow();
        var screen = GameScreen(target);
        try
        {
            // 시세 창이나 방금 띄운 알림이 보상 목록을 가리면 읽을 수 없다. 화면에서 사라질 시간을 준다.
            if (window is not null || covered)
            {
                window?.Close();
                await Task.Delay(80);
            }

            if (ScreenCapture.Take(screen.Left, screen.Top, screen.Width, screen.Height) is not { } shot)
            {
                ShowRewardMessage("화면을 읽지 못했어요", "게임을 '창 모드(전체 화면)'로 바꾼 뒤 다시 눌러 주세요.", screen);
                return;
            }

            if (chooseArea && !ChooseRewardArea(shot, screen, target))
            {
                return;
            }

            // 시세표가 아예 없을 때만 받을 때까지 기다린다. 오래된 것은 먼저 보여 주고 뒤에서 새로 받는다.
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var priceTask = prices.Table is null ? prices.EnsureFreshAsync(CancellationToken.None) : Task.CompletedTask;
            var language = ServerInfo.For(settings.Server).Language;
            var catalog = await CatalogOrNullAsync(store);
            var area = settings.RewardArea;
            var lines = await Task.Run(() => ReadRewards(shot.ToGray(), language, catalog?.ExchangeItems, area));
            Log.Write($"[보상] {lines.Count}줄 읽음 ({watch.ElapsedMilliseconds}ms, 화면 {shot.Width}x{shot.Height}): "
                + string.Join(" / ", lines.Select(line => $"'{line.Text}' -> {line.Match?.Reward.NameFor(language) ?? "모름"} {line.Match?.Count}")));

            if (lines.Count == 0)
            {
                chooseAreaUntil = DateTimeOffset.UtcNow + ChooseAreaWithin;
                ShowRewardMessage(
                    "보상 목록을 찾지 못했어요",
                    $"보상 목록이 화면에 보이는데도 이러면 {settings.RewardHotkey} 키를 한 번 더 눌러 자리를 직접 골라 주세요.",
                    screen);
                return;
            }

            await priceTask;
            ShowRewards(RewardAdvisor.Evaluate(lines, prices, RewardCatalog.Bundled), prices, screen, target, shot);
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException)
        {
            Log.Write($"[보상] 글자 인식 엔진을 열지 못함: {ex.Message}");
            ShowRewardMessage("글자를 읽는 기능을 켜지 못했어요", "Microsoft Visual C++ 재배포 패키지(x64)를 설치한 뒤 프로그램을 다시 켜 주세요.", screen);
        }
        catch (Exception ex)
        {
            Log.Write($"[보상] 처리 중 오류: {ex}");
            ShowRewardMessage("보상을 읽는 중 오류가 났어요", "트레이 메뉴의 '오류 기록 폴더 열기'에서 log.txt를 확인해 주세요.", screen);
        }
        finally
        {
            readingRewards = false;
        }
    }

    /// <summary>트레이의 "보상 목록 자리 고르기". 게임 화면이 보여야 고를 수 있으므로 다음에 단축키를 누를 때 고르게 한다.</summary>
    public void ChooseRewardAreaNext()
    {
        chooseAreaUntil = DateTimeOffset.UtcNow + TimeSpan.FromMinutes(5);
        ShowRewardMessage("보상 목록 자리 고르기", $"게임에서 보상 목록을 연 뒤 {settings.RewardHotkey} 키를 누르세요.", GameScreen(IntPtr.Zero));
    }

    private bool ChooseRewardArea(ScreenShot shot, PixelBox screen, IntPtr target)
    {
        var toDip = hotkeys.Source.CompositionTarget.TransformFromDevice;
        var picker = new RewardAreaWindow(shot, new Rect(
            toDip.Transform(new Point(screen.Left, screen.Top)), toDip.Transform(new Point(screen.Right, screen.Bottom))));
        picker.ShowDialog();
        NativeMethods.SetForegroundWindow(target);
        if (picker.Area is not { } area)
        {
            return false;
        }

        settings.RewardArea = area;
        updateSettings(saved => saved.RewardArea = area);
        Log.Write($"[보상] 자리를 직접 고름: {area}");
        return true;
    }

    /// <summary>화면 전체에서 스스로 찾아 보고, 못 찾으면 전에 직접 고른 자리를 읽는다.</summary>
    private IReadOnlyList<RewardLine> ReadRewards(
        GrayImage gray, GameLanguage language, IReadOnlyCollection<Core.Trade.ExchangeItem>? exchangeItems, RewardArea? area)
    {
        if (lineReader is null || lineReaderLanguage != language)
        {
            lineReader?.Dispose();
            lineReader = null;
            lineReader = new TesseractLineReader(language);
            lineReaderLanguage = language;
        }

        var matcher = new RewardMatcher(RewardCatalog.Bundled, language, exchangeItems);
        var lines = RewardReader.Read(gray, lineReader, matcher);
        return lines.Count > 0 || area is null
            ? lines
            : RewardReader.ReadArea(
                gray,
                new PixelBox((int)(area.Left * gray.Width), (int)(area.Top * gray.Height), (int)(area.Right * gray.Width), (int)(area.Bottom * gray.Height)),
                lineReader,
                matcher);
    }

    private void ShowRewards(IReadOnlyList<RewardValue> values, NinjaPriceClient prices, PixelBox screen, IntPtr target, ScreenShot shot)
    {
        var age = prices.FetchedAt is { } at ? CurrencyTableWindow.Age(DateTimeOffset.UtcNow - at) : null;
        var footer = age is null ? "시세표를 받지 못했어요 · Esc로 닫기" : $"poe.ninja 시세 · {age} · Esc로 닫기";
        var boxes = values.Select(value => value.Line.Box.Offset(screen.Left, screen.Top)).ToList();
        rewardOverlay = new RewardOverlay();
        rewardOverlay.ShowValues(values, boxes, screen, prices.ExaltedPerUnit("divine"), footer);
        RegisterRewardEscape();
        prices.RefreshInBackgroundIfStale();

        // 보상을 고르거나 창을 닫으면 가격표도 스스로 닫힌다. 처음에 본 보상 줄이 그대로 있는지만 본다.
        var gray = shot.ToGray();
        var before = values.Select(value => Thumbnail(gray.Crop(value.Line.Box))).ToList();
        var missed = 0;
        rewardWatch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        rewardWatch.Tick += (_, _) =>
        {
            missed = NativeMethods.GetForegroundWindow() == target && StillThere(boxes, before) ? 0 : missed + 1;
            if (missed >= 2)
            {
                CloseRewards();
            }
        };
        rewardWatch.Start();
    }

    private static bool StillThere(IReadOnlyList<PixelBox> boxes, IReadOnlyList<GrayImage> before)
    {
        int left = boxes.Min(box => box.Left), top = boxes[0].Top;
        if (ScreenCapture.Take(left, top, boxes.Max(box => box.Right) - left, boxes[^1].Bottom - top) is not { } shot)
        {
            return true;
        }

        // 마우스를 올린 줄은 밝기가 달라질 수 있으므로 절반 넘게 바뀌었을 때만 사라진 것으로 본다.
        var gray = shot.ToGray();
        var same = boxes.Where((box, index) => Difference(Thumbnail(gray.Crop(box.Offset(-left, -top))), before[index]) < 18).Count();
        return same * 2 >= boxes.Count;
    }

    private static GrayImage Thumbnail(GrayImage row) => row.Resize(Math.Min(48, row.Width), Math.Min(8, row.Height));

    private static double Difference(GrayImage first, GrayImage second) =>
        first.Pixels.Zip(second.Pixels, (left, right) => Math.Abs(left - right)).Average();

    private void ShowRewardMessage(string title, string detail, PixelBox screen)
    {
        CloseRewards();
        var overlay = rewardOverlay = new RewardOverlay();
        overlay.ShowMessage(title, detail, screen);
        RegisterRewardEscape();
        _ = CloseLaterAsync(overlay);
    }

    private async Task CloseLaterAsync(RewardOverlay overlay)
    {
        await Task.Delay(TimeSpan.FromSeconds(7));
        if (rewardOverlay == overlay)
        {
            CloseRewards();
        }
    }

    /// <summary>게임 화면의 자리(픽셀). 게임 창이 아니면 마우스가 있는 모니터 전체다.</summary>
    private static PixelBox GameScreen(IntPtr handle)
    {
        if (TryGetGameArea(handle, out var area))
        {
            return new PixelBox(area.Left, area.Top, area.Right, area.Bottom);
        }

        NativeMethods.GetCursorPos(out var cursor);
        var bounds = Forms.Screen.FromPoint(new System.Drawing.Point(cursor.X, cursor.Y)).Bounds;
        return new PixelBox(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
    }

    private void RegisterRewardEscape()
    {
        try
        {
            rewardEscapeId ??= hotkeys.Register(new Hotkey(ModifierKeys.None, Key.Escape), CloseRewards);
        }
        catch (InvalidOperationException ex)
        {
            Log.Write(ex.Message);
        }
    }

    /// <summary>가격표나 알림을 닫고 Esc를 게임에 돌려준다.</summary>
    private void CloseRewards()
    {
        rewardWatch?.Stop();
        rewardWatch = null;
        if (rewardEscapeId is { } id)
        {
            hotkeys.Unregister(id);
            rewardEscapeId = null;
        }

        rewardOverlay?.Close();
        rewardOverlay = null;
    }

    private void DisposeRewards()
    {
        CloseRewards();
        lineReader?.Dispose();
    }
}
