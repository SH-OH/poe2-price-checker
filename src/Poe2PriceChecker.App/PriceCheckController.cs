using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Input;
using Poe2PriceChecker.App.Native;
using Poe2PriceChecker.App.Views;
using Poe2PriceChecker.Core;
using Poe2PriceChecker.Core.Ninja;
using Poe2PriceChecker.Core.Parsing;
using Poe2PriceChecker.Core.Pricing;
using Poe2PriceChecker.Core.Trade;
using Forms = System.Windows.Forms;

namespace Poe2PriceChecker.App;

/// <summary>단축키 → 아이템 복사 → 검색 → 시세 창 표시를 잇는다.</summary>
internal sealed class PriceCheckController(HotkeyManager hotkeys, Action<string, bool> saveTableSort) : IDisposable
{
    private CurrencyTableWindow? tableWindow;
    private AppSettings settings = new();
    private TradeApiClient? api;
    private NinjaPriceClient? ninja;
    private TradeDataStore? store;
    private PriceCheckService? service;
    private PriceWindow? window;
    private CancellationTokenSource? running;
    private int? escapeHotkeyId;
    private int? enterHotkeyId;
    private bool busy;
    private PriceCheckPlan? lastPlan;

    public void Apply(AppSettings newSettings)
    {
        settings = newSettings.Clone();
        api?.Dispose();
        ninja?.Dispose();

        var server = ServerInfo.For(settings.Server);
        var userAgent = App.UserAgent(settings.Contact);
        api = new TradeApiClient(server, userAgent, log: Log.Write);

        // 시세표는 화폐 시세표 창에서 두 서버 모두 쓴다. 시세 확인에 섞는 것은 해외 서버만이다
        // (카카오 서버 가격이 아니므로). 카카오 서버는 시세표 창을 처음 열 때 받는다.
        ninja = new NinjaPriceClient(userAgent, AppPaths.CacheDirectory, log: Log.Write);
        if (server.HasPoeNinja)
        {
            ninja.Use(settings.ToOptions().League);
        }

        store = new TradeDataStore(api, AppPaths.CacheDirectory);
        service = new PriceCheckService(api, store, server.HasPoeNinja ? ninja : null);

        // 첫 검색이 빠르도록 거래소 데이터를 미리 받아 둔다.
        _ = WarmUpAsync(store);
    }

    /// <summary>
    /// 요청 방식(User-Agent, HTTP 버전)별로 거래소 응답 시간을 잰다. 마지막으로 본 아이템의 검색 조건을 쓰고,
    /// 없으면 조건 없는 검색을 쓴다.
    /// </summary>
    public Task<IReadOnlyList<DiagnosticResult>> RunDiagnosticsAsync()
    {
        var options = settings.ToOptions();
        var body = lastPlan is { Mode: PriceCheckMode.Search } plan
            ? TradeQueryBuilder.BuildSearch(plan)
            : new JsonObject
            {
                ["query"] = new JsonObject { ["status"] = new JsonObject { ["option"] = "online" } },
                ["sort"] = new JsonObject { ["price"] = "asc" },
            };

        return TradeDiagnostics.RunAsync(ServerInfo.For(settings.Server), App.UserAgent(settings.Contact), options.League, body, Log.Write);
    }

    public async Task RefreshDataAsync()
    {
        if (store is not null)
        {
            await store.GetCatalogAsync(forceRefresh: true);
        }

        if (ninja is not null)
        {
            await ninja.RefreshAsync(CancellationToken.None);
        }
    }

    /// <summary>화폐 시세표 창을 연다. 이미 열려 있으면 앞으로 가져온다. 시세표가 오래됐으면 새로 받아 채운다.</summary>
    public async Task OpenCurrencyTableAsync()
    {
        if (ninja is null || store is null)
        {
            return;
        }

        var client = ninja;
        var league = settings.ToOptions().League;
        if (client.League != league)
        {
            client.Use(league);
        }

        if (tableWindow is null || !tableWindow.IsLoaded)
        {
            tableWindow = new CurrencyTableWindow(settings.CurrencyTableSort, settings.CurrencyTableDescending);
            tableWindow.SortChanged += (key, descending) =>
            {
                settings.CurrencyTableSort = key;
                settings.CurrencyTableDescending = descending;
                saveTableSort(key, descending);
            };
            tableWindow.Closed += (_, _) => tableWindow = null;
            tableWindow.Show();
        }

        var table = tableWindow;
        table.Activate();
        var kakao = settings.Server == GameServer.Kakao;
        var names = await CurrencyNamesAsync(store);
        var stale = client.FetchedAt is not { } at || DateTimeOffset.UtcNow - at >= NinjaPriceClient.RefreshAfter;
        table.SetRows(client.CurrencyRows(), names, client.FetchedAt, league, kakao, loading: stale);
        if (!stale)
        {
            return;
        }

        try
        {
            await client.EnsureFreshAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            Log.Write($"[시세표] 새로 받기 실패: {ex.Message}");
        }

        if (table.IsLoaded)
        {
            table.SetRows(client.CurrencyRows(), names, client.FetchedAt, league, kakao, loading: false);
        }
    }

    /// <summary>거래소 데이터의 화폐 이름(카카오는 한글). 거래소 데이터를 못 받았으면 영어 이름을 쓴다.</summary>
    private static async Task<Func<string, string>> CurrencyNamesAsync(TradeDataStore dataStore)
    {
        try
        {
            var catalog = await dataStore.GetCatalogAsync();
            return catalog.CurrencyName;
        }
        catch (Exception ex)
        {
            Log.Write($"[시세표] 화폐 이름을 거래소 데이터에서 찾지 못해 영어 이름을 씁니다: {ex.Message}");
            return id => id;
        }
    }

    public async Task OnHotkeyAsync()
    {
        if (busy || service is null)
        {
            Log.Write(busy ? "[단축키] 이전 조회가 아직 진행 중이라 무시" : "[단축키] 아직 준비되지 않아 무시(리그 설정 확인)");
            return;
        }

        if (settings.OnlyWhenGameFocused && !GameWindow.IsForeground())
        {
            Log.Write($"[단축키] 앞 창이 POE2가 아니라 무시: {GameWindow.Describe().Summary}");
            return;
        }

        busy = true;
        try
        {
            var gameHandle = NativeMethods.GetForegroundWindow();
            var copy = await ItemCopier.CopyHoveredItemAsync();
            var popup = ShowWindow(gameHandle);
            UnregisterEnter();
            if (copy.Text is not { } text)
            {
                popup.ShowMessage("아이템을 복사하지 못했습니다", copy.FailureHint ?? "게임 안에서 아이템에 마우스를 올린 채로 단축키를 눌러 주세요.");
                return;
            }

            popup.ShowMessage("아이템을 읽는 중", "거래소 데이터를 준비하고 있습니다...");
            running?.Cancel();
            running = new CancellationTokenSource();
            var token = running.Token;

            PriceCheckPlan plan;
            try
            {
                var planWatch = System.Diagnostics.Stopwatch.StartNew();
                plan = await service.PlanAsync(text, settings.ToOptions(), token);
                Log.Write($"[계획] {plan.Mode}, 걸린 시간 {planWatch.ElapsedMilliseconds}ms, 켠 옵션 {plan.Stats.Count(s => s.Enabled)}개, 못 찾은 옵션 {plan.UnmatchedMods.Count}개");
            }
            catch (ItemParseException ex)
            {
                popup.ShowMessage("시세를 볼 수 없는 아이템입니다", ex.Message);
                return;
            }
            catch (TradeApiException ex)
            {
                popup.ShowMessage("거래소 데이터를 받지 못했습니다", ex.Message);
                return;
            }

            lastPlan = plan;
            popup.ShowPlan(plan);
            var instant = await service.GetInstantAsync(plan, token);
            var searchNow = PriceCheckService.ShouldSearchImmediately(plan, instant, settings.AutoSearchRareAndMagic);
            Log.Write($"[즉시] 시세표 {(instant.Reference is null ? "없음" : "있음")}, 최근 결과 {(instant.Cached is null ? "없음" : "있음")}, 바로 검색 {(searchNow ? "예" : "아니오")}");

            if (instant.Cached is { } cached)
            {
                popup.ShowResult(cached);
            }
            else if (searchNow)
            {
                await RunAsync(popup, plan, token, useCache: true);
            }
            else
            {
                popup.ShowReady(instant);
                RegisterEnter();
            }
        }
        catch (OperationCanceledException)
        {
            // 새 검색이 시작되어 이전 검색을 멈췄다.
        }
        catch (Exception ex)
        {
            Log.Write($"시세 확인 중 오류: {ex}");
            window?.ShowError($"알 수 없는 오류가 났습니다. 기록 폴더의 log.txt를 확인하세요. ({ex.Message})");
        }
        finally
        {
            busy = false;
        }
    }

    private async Task RunAsync(PriceWindow popup, PriceCheckPlan plan, CancellationToken token, bool useCache)
    {
        if (service is null)
        {
            return;
        }

        UnregisterEnter();
        popup.ShowSearching();
        try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var result = await service.RunAsync(plan, token, useCache);
            Log.Write($"[검색] 완료 {watch.ElapsedMilliseconds}ms{(result.CachedAt is null ? "" : " (최근 결과 다시 씀)")}");
            popup.ShowResult(result);
        }
        catch (TradeApiException ex)
        {
            Log.Write($"거래소 오류: {ex.Message}");
            popup.ShowError(ex.Message);
        }
    }

    private PriceWindow ShowWindow(IntPtr gameHandle)
    {
        if (window is null || !window.IsLoaded)
        {
            window = new PriceWindow();
            window.CurrencyTableRequested += () => _ = OpenCurrencyTableAsync();
            window.SearchRequested += async (plan, useCache) =>
            {
                if (window is not { } current)
                {
                    return;
                }

                running?.Cancel();
                running = new CancellationTokenSource();
                try
                {
                    await RunAsync(current, plan, running.Token, useCache);
                }
                catch (OperationCanceledException)
                {
                }
            };
            window.Closed += (_, _) =>
            {
                running?.Cancel();
                UnregisterEscape();
                UnregisterEnter();
                window = null;
            };
        }

        Place(window, gameHandle);
        if (!window.IsVisible)
        {
            window.Show();
        }

        RegisterEscape();
        return window;
    }

    /// <summary>
    /// 게임 화면에서 인벤토리는 오른쪽, 창고는 왼쪽 패널에 뜬다. 패널 너비는 게임 화면 높이에 비례한다
    /// (800x600에서 370px, Exiled Exchange 2와 같은 계산). 마우스가 인벤토리 위면 패널 왼쪽 가장자리에,
    /// 창고 위면 오른쪽 가장자리에 붙인다. 그 밖이거나 설정이 "커서 옆"이면 마우스 옆에 띄운다.
    /// </summary>
    private void Place(PriceWindow popup, IntPtr gameHandle)
    {
        const double PanelWidthPerHeight = 370.0 / 600.0;
        NativeMethods.GetCursorPos(out var cursor);
        var toDip = hotkeys.Source.CompositionTarget.TransformFromDevice;
        var point = toDip.Transform(new Point(cursor.X, cursor.Y));
        var width = popup.Width;
        var height = double.IsNaN(popup.ActualHeight) || popup.ActualHeight < 100 ? 420 : popup.ActualHeight;

        if (settings.PopupPosition == PopupPosition.Inventory && TryGetGameArea(gameHandle, out var game))
        {
            var topLeft = toDip.Transform(new Point(game.Left, game.Top));
            var bottomRight = toDip.Transform(new Point(game.Right, game.Bottom));
            var panel = (bottomRight.Y - topLeft.Y) * PanelWidthPerHeight;
            double? left = point.X >= bottomRight.X - panel ? bottomRight.X - panel - width
                : point.X <= topLeft.X + panel ? topLeft.X + panel
                : null;

            if (left is { } dockedLeft)
            {
                popup.Left = Math.Max(topLeft.X, dockedLeft);
                popup.TopLimit = topLeft.Y;
                popup.BottomLimit = bottomRight.Y;
                popup.Top = Math.Max(topLeft.Y, Math.Min(point.Y - 60, bottomRight.Y - height));
                return;
            }
        }

        var screen = Forms.Screen.FromPoint(new System.Drawing.Point(cursor.X, cursor.Y)).WorkingArea;
        var screenTopLeft = toDip.Transform(new Point(screen.Left, screen.Top));
        var screenBottomRight = toDip.Transform(new Point(screen.Right, screen.Bottom));
        var nearLeft = point.X + 24;
        if (nearLeft + width > screenBottomRight.X)
        {
            nearLeft = point.X - width - 24;
        }

        popup.Left = Math.Max(screenTopLeft.X, nearLeft);
        popup.TopLimit = screenTopLeft.Y;
        popup.BottomLimit = screenBottomRight.Y;
        popup.Top = Math.Max(screenTopLeft.Y, Math.Min(point.Y - 40, screenBottomRight.Y - height));
    }

    /// <summary>게임 창의 화면 안쪽(제목 표시줄 제외) 영역을 화면 좌표(픽셀)로 구한다.</summary>
    private static bool TryGetGameArea(IntPtr handle, out NativeMethods.RECT area)
    {
        area = default;
        if (handle == IntPtr.Zero || !GameWindow.IsGameWindow(handle) || !NativeMethods.GetClientRect(handle, out var client))
        {
            return false;
        }

        var origin = new NativeMethods.POINT();
        if (!NativeMethods.ClientToScreen(handle, ref origin) || client.Right <= 0 || client.Bottom <= 0)
        {
            return false;
        }

        area = new NativeMethods.RECT
        {
            Left = origin.X,
            Top = origin.Y,
            Right = origin.X + client.Right,
            Bottom = origin.Y + client.Bottom,
        };
        return true;
    }

    private void RegisterEscape()
    {
        if (escapeHotkeyId is not null)
        {
            return;
        }

        try
        {
            escapeHotkeyId = hotkeys.Register(new Hotkey(ModifierKeys.None, Key.Escape), () =>
            {
                // 시세표를 보고 있으면 시세표부터 닫는다.
                if (tableWindow is { IsActive: true } table)
                {
                    table.Close();
                }
                else
                {
                    window?.Close();
                }
            });
        }
        catch (InvalidOperationException ex)
        {
            Log.Write(ex.Message);
        }
    }

    /// <summary>
    /// 검색을 기다리는 동안만 Enter를 단축키로 잡는다. 시세 창은 게임의 포커스를 뺏지 않아서
    /// 창 안의 키 입력으로는 Enter를 받을 수 없다. 검색을 시작하거나 창이 닫히면 바로 놓아 준다.
    /// </summary>
    private void RegisterEnter()
    {
        if (enterHotkeyId is not null)
        {
            return;
        }

        try
        {
            enterHotkeyId = hotkeys.Register(new Hotkey(ModifierKeys.None, Key.Enter), () =>
            {
                if (window is { } current && tableWindow is not { IsActive: true })
                {
                    _ = current.RequestSearchAsync();
                }
            });
        }
        catch (InvalidOperationException ex)
        {
            Log.Write(ex.Message);
        }
    }

    private void UnregisterEnter()
    {
        if (enterHotkeyId is { } id)
        {
            hotkeys.Unregister(id);
            enterHotkeyId = null;
        }
    }

    private void UnregisterEscape()
    {
        if (escapeHotkeyId is { } id)
        {
            hotkeys.Unregister(id);
            escapeHotkeyId = null;
        }
    }

    private static async Task WarmUpAsync(TradeDataStore dataStore)
    {
        try
        {
            await dataStore.GetCatalogAsync();
        }
        catch (Exception ex)
        {
            Log.Write($"거래소 데이터 미리 받기 실패: {ex.Message}");
        }
    }

    public void Dispose()
    {
        running?.Cancel();
        UnregisterEscape();
        UnregisterEnter();
        tableWindow?.Close();
        api?.Dispose();
        ninja?.Dispose();
    }
}
