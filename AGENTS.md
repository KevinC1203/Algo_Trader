# AGENTS.md

AlgoTrader is a Windows-first C# trading platform. Domain models, ports, and the bar-close engine live in this repo. Fubon (富邦) Neo is the broker adapter. Charts are React + OpenAlgo Charts inside a Windows WebView2 shell.

## Build

```bash
dotnet test AlgoTrader.slnx
cd src/web && npm ci && npm run build
```

CI builds the whole solution, including the Linux stub of `AlgoTrader.Desktop`, then runs the tests. The repo targets `net10.0`.

## Layer rules

- `AlgoTrader.Domain` references nothing else in the solution.
- `AlgoTrader.Application` references only Domain. Ports live in `AlgoTrader.Application.Abstractions`.
- `AlgoTrader.Infrastructure` implements those ports and references Application. It does not reference Server or Desktop.
- `AlgoTrader.Server` is the composition root.
- `AlgoTrader.Desktop` references Server. On Windows it hosts WebView2. On Linux it compiles as a stub.

Fubon SDK types stay inside `src/AlgoTrader.Infrastructure/FubonNeo`. Forbidden outside that folder, and in every project except Infrastructure: namespaces `Fubon.SDK`, `Fubon.Sdk`, `FubonNeo.Sdk`, `Fubon.Neo.Sdk`, and any referenced assembly whose name contains `Fubon` and is not `AlgoTrader.*`. `ArchitectureRulesTests` enforces this.

## Fubon credentials

Do not commit personal id, password, or certificate paths. Live login is not sent from this process. `FubonNeoSession` reports that Kevin still has to verify a test-environment login. Set `FubonNeo:Mode` to `Live` plus `PersonalId`, `Password`, and `CertificatePath` (environment variables `FubonNeo__PersonalId`, `FubonNeo__Password`, `FubonNeo__CertificatePath` are fine) only on a machine that has the SDK. Until the SDK is referenced from the adapter, `FubonSdkCandleSource` throws `FubonAdapterUnavailableException`.

Sample mode serves an embedded TX day-session of 300 one-minute bars (2024-10-29 08:46–13:45, UTC+8) so the chart and the smoke endpoint can run without the broker.

## Data layer conventions

- One-minute bars are end-labeled. The 08:45–08:46 bar is stamped 08:46.
- Chart time bars go through `AggregateSessionMinutes` and `TradingSession.TaiwanIndexFutures`.
- Historical downloads are planned by `HistoryDownloadPlanner`: day and night are separate, each request is shorter than 364 days, and `MinuteRequestPacer` caps calls at 60 per minute.
- Reconnect gap fill is `ReconnectGapFiller`: intraday candles, then paged trades deduped by serial, then historical candles at or after 17:30.
- `Storage:Provider=DuckDb` selects `DuckDbParquetBarStore` (Parquet partitioned by symbol, timeframe, and date). The default remains SQLite.
- `PriceAdjustment.None` is the Fubon-compatible roll. Back-adjust and forward-adjust are local options on `ContinuousContractAdjuster`.

## Phase 2 research

`EventBacktestEngine` replays `BarClose`, `Tick`, `Timer`, and `Fill`. `IStrategy.OnEvaluate` runs for each of those, and for every tick when intrabar generation is on. Orders go through `OrderIntentReconciler`: an order that is not sent again is cancelled, and a repeated order with a new price or size is amended. `SimulatedExecutionVenue` is the backtest `IExecutionVenue`. A live venue can implement the same port later inside `Infrastructure/FubonNeo`.

IOG walks archived ticks. With no ticks it walks a one-minute OHLC path (up bar: open, low, high, close; down bar: open, high, low, close). The report precision is `Tick`, `MagnifiedOneMinute`, or `BarClose`. Default research costs are TX futures: 40 TWD per side and transaction tax `2e-5`. Stock futures use 25 TWD per side. `CostSchedule.None` keeps a run frictionless.

`ResearchOptimizer.OptimizeGrid` uses `Parallel.For` with one engine per worker and can stream trials into `IOptimizationResultWriter` (`DuckDbResearchStore`). Walk-forward windows are calendar months, rolling or anchored, and the chosen parameter is the center of the in-sample plateau. Trade lists are Parquet. `PortfolioAnalytics` merges them by exit time and adds correlation and a monthly heatmap.

The original `BacktestEngine` remains the bar-close path locked by the PowerLanguage studies. Do not point that engine at the Fubon SDK.

## Phase 5 broker bridge

`PaperFillSimulator` touches `InMemoryOrderExecutionService` open tickets on each trade print and raises `BrokerExecutionEvent` rows through `PaperFillBridgeService` into `ILiveTradingCoordinator`. `Telegram:Enabled` plus bot token and chat id turns on Bot API HTTP send via `IHttpClientFactory` (off by default in appsettings).

## Phase 4 live runtime

`LiveMarketStreamService` replays sample ticks (OHLC magnifier path) or reflects into the Fubon websocket when the SDK is linked. Ticks are stored in `ITickRecorder`; `LiveMinuteBarBuilder` closes one-minute buckets on the TAIFEX session grid. `LiveStrategyRunner` evaluates catalog strategies on bar close and optional IOG ticks, then forwards `DesiredOrder` rows to `ILiveTradingCoordinator`. REST: `/api/live/stream/*`, `/api/live/runner/*`. SignalR emits `market-event`, `market`, and `runner`.

## Phase 3 live execution

`LiveTradingCoordinator` arms a symbol/session, reconciles desired orders with `OrderIntentReconciler`, and routes submits/amends/cancels through `PreTradeRiskGuard` and `LiveOrderRouter`. `FubonOrderMapper` maps `DesiredOrder` into ROD/IOC/FOK, day/night, and market/limit/stop payloads without SDK types. `FubonTradingGateway` uses reflection like `FubonSdkGateway`; when the SDK is not linked, paper orders stay in `InMemoryOrderExecutionService`. REST: `/api/live/status`, `/api/live/arm`, `/api/live/disarm`, `/api/live/desired`, `/api/live/broker-position`, `/api/live/broker-event`. SignalR broadcasts `live` snapshots. `CompositeNotificationService` logs every alert and formats Telegram copy (HTTP send waits on bot token configuration).

## What still needs Kevin

- Real Fubon test-environment login, websocket smoke (trades and the five-level book), and verifying `PlaceOrder` / `CancelOrder` on the test socket.
- A historical 1-minute download compared with Fubon's native 1/5/10/15/30/60 minute bars.
- Wiring `Fubon.SDK` inside the adapter only, then re-running `ArchitectureRulesTests`.
