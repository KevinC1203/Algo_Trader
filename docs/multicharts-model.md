# MultiCharts model notes

The current system map is [ARCHITECTURE.md](ARCHITECTURE.md). This file keeps the MultiCharts export notes and the rules they forced into the domain model.

Phase 0 is a Clean Architecture skeleton. Native C# strategies and, later, the PowerLanguage transpiler both implement `IStrategy`. Nothing in this phase executes PowerLanguage or depends on PowerBridge.

## Layout

```
src/AlgoTrader.Domain          pure models, no dependencies
src/AlgoTrader.Application     ports and the bar-close engine
src/AlgoTrader.Infrastructure  Fubon Neo sample adapter, in-memory storage, notifications
src/AlgoTrader.Server          ASP.NET Core Minimal API + SignalR
src/AlgoTrader.Desktop         Windows WebView2 shell (builds as a stub on Linux)
src/web                        React + Vite + openalgo-charts 2.7.5
tests/AlgoTrader.Tests         xUnit
```

Domain does not reference Application. Application does not reference Infrastructure or ASP.NET. The server is the composition root.

## What Kevin's MultiCharts files actually contain

The attached export (not committed; only small windows live under `src/AlgoTrader.Infrastructure/SampleData`) has three studies, their bars, and their performance workbooks.

| Study | Data | Session behavior seen in the code and fills |
| --- | --- | --- |
| `OB` | Data1 `TX~` 14 min | `HighD`/`LowD` over 18 days. Next-bar stops named `Lin1`..`Lin6` and `Sin5`..`Sin8`. `SetStopLoss(AvgTrueRange(21) * 3.5 * 200)` sits inside `if time < 1330`, so the stop is not sent on later bars. |
| `TX_SX` | Data1 `TX~` 5 min | Short stop `S2` between 09:45 and 13:00. Uses `HighD(1)` and `CloseD2(1)` — `CloseD2` is a custom function, not a second series in the header. `SetProfitTarget` is recalculated every bar. Exits are `STP` and `Trail`. |
| `TX_EKel14` | Data1 `TX~` 14 min, Data2 `TX~` 56 min | `close of data2`, `var: intrabarpersist preMP`, and `buytocover this bar on close`. Fills print in the night session (20:18, 23:48, 02:48). Contract size flips between 1 and 2 from the previous trade; that is sizing, not pyramiding. |

Bar files are ASCII:

```
<Date>, <Time>, <Open>, <High>, <Low>, <Close>, <Volume>
2024/10/29,08:50:00,23137,23148,23089,23105,6898
```

The timestamp is the bar's end label (the 08:45–08:50 bar is stamped 08:50). Two different 14-minute alignments were exported (`TX~ 14 min.txt` starts 08:59; `TX~ 14 分鐘.txt` starts 08:52 and includes the night session). The domain stores the exported timestamp as `Bar.Timestamp` with a UTC+8 offset. It does not assume one session template produced every file.

Symbol `TX~` is the MultiCharts continuous Taiwan index future. The 設定 sheet on every workbook says:

- point value 200 TWD (`每點的契約價值`)
- initial capital 100,000
- commission none, slippage 0
- backtest mode 傳統模式 (fill when a limit or stop is touched)
- 細部資料 disabled, so IOG is off
- compression 14 Minutes or 5 Minutes

The trade-list columns, and the names AlgoTrader uses, are:

| MultiCharts column | Model |
| --- | --- |
| 交易編號 | `TradeRecord.TradeNumber` |
| 委託單編號 | entry / exit order number |
| 類型 | `EnterLong`, `ExitLong`, `EnterShort`, `ExitShort` |
| 訊號 | signal name (`Lin1`, `Stop Loss`, `S2`, `206`, `Cover`, …) |
| 日期 + 時間 | `DateTimeOffset` at UTC+8 |
| 價格 | double |
| 數量 | contracts |
| 獲利(¤) | currency profit |
| 獲利(%) | `profit / (entry × point value × quantity) × 100` |
| 累積獲利(¤) | running profit |
| 累積獲利(%) | running profit / initial capital × 100 |
| 最大可能獲利 / 虧損 | MFE / MAE |

Checked against the first OB round trip: entry 22924, exit 22638, quantity 1, point value 200 gives −57,200 TWD and −1.2476%. Full-report nets stored on the profiles are OB +1,684,400 (35 trades), TX_SX +484,600 (22 trades), TX_EKel14 −1,788,200 (61 trades). The chart shows one round-trip window, not those full reports. The raw workbooks and multi-megabyte bar files are not in git.

TX_EKel14's −1,788,200 includes open trade 61 (−3,852,800). The closed-trade net is +2,064,600 (the figure MC and PL2CS compare). The profile and the strategy API keep both: `netProfit` / `netIncludingOpen` is the full-report mark, and `closedTradeNet` is closed trades only. `openPositionProfit` is the open mark. A backtest report uses the same split: `netProfit` and `closedTradeNet` are the sum of closed trades, and `netIncludingOpen` adds the position still open on the last bar.

Volume in the later full exports exceeds `Int32`, so `Bar.Volume` is a double.

## Rules baked into the model

- Prices and indicator math are `double`. `float` is not used. A float32 ATR stop disagreed with MultiCharts by one TX point; tick rounding of the double result is mandatory on every stop and limit trigger. TX tick size is 1.
- `BacktestConfig.MaxEntriesPerDirection` defaults to 1. A second entry in the same direction is ignored unless the config raises it.
- `SetStopLoss` / `SetProfitTarget` build a `BarScopedProtection` for the bar they were called on. The engine matches that bar's range (traditional touch, stop wins if both stop and target are touched, a gap fills at the open) and then drops the protection. It does not rest on the next bar.
- Strategy orders use `OrderTiming.NextBar` or `ThisBarOnClose`. Next-bar orders work on the following bar only and expire if the study does not send them again. This-bar-on-close orders fill at the close before any next-bar market order from the same calculation can fill.
- `IStrategy.MaxBarsBack(stream)` and `DataStream.MaxBarsBack` are both honored. Data2's latest value is the last Data2 bar whose timestamp is less than or equal to the Data1 bar being calculated.
- `HighD` / `LowD` / `CloseD` use the calendar date of the bar timestamp. `daysBack` 0 is the day so far; positive values are completed prior calendar days. Night bars after midnight therefore fall on the next calendar date. A session-date resolver can be added later without changing the method names.
- `TradingSession.TaiwanIndexFutures` is day 08:45–13:45 and night 15:00–05:00, taken from the bar files and the night fills.
- `IntrabarVariable<T>` implements `var` versus `var: intrabarpersist`. `OnTick` runs when `IntrabarOrderGeneration` is set, and it may update that state. Tick-level fills are Phase 1 batch 2; `OnTick` cannot submit orders in Phase 0.
- `IBarAggregator` synthesizes time, tick, volume, range, Heikin-Ashi, Renko, Kagi, line-break, and point-and-figure bars locally.
- `IPowerLanguageCompiler` returns a failed compilation that names batch 1 (bar-close, Data2..N, custom functions, arrays, per-bar SL/TP) and batch 2 (IOG, DLLs). It does not parse or run the study.

The bar-close engine is an explicit approximation of IOG-off traditional mode. Phase 1 will regress it against the three trade lists. Where that comparison disagrees, the engine changes and the tests move with it. The three studies are not a hidden oracle in this phase.

## Runtime shape

`FubonNeoMarketDataProvider` implements `IMarketDataProvider` against API v2.5.0. In `SampleData` mode it is connected and serves the embedded bars. `BackfillAsync` inserts sample bars the repository is missing. `Live` mode reports `Degraded` and does not open a brokerage session.

`INotificationService` is the log channel by default. `TelegramNotificationService` is registered but does not call the Bot API.

`IMonitorAccessPolicy` is the Tailscale hook. The middleware treats the server as read-only when `Monitoring:ForceReadOnly` is true, when the request sends `X-AlgoTrader-Access: read-only`, or when the query is `access=read-only`. Mutating REST calls return 403. SignalR negotiate stays open so a phone can subscribe. The React layout collapses under 800px, sends that header, and hides the re-run button.

The desktop project references the server and, on Windows, hosts it in a WinForms window with WebView2 pointed at the local URL. On Linux the same project compiles and its `Main` explains that the window is Windows-only, so `dotnet test` on the solution does not need a Windows SDK.

## Phase 1

### Storage

`SqliteBarRepository` and `SqliteTickRecorder` share one SQLite file (`Storage:SqlitePath`, default `data/algotrader.db` under the app base directory). `MultiChartsCsvImporter` parses the `<Date>, <Time>, OHLC, Volume` export and upserts bars. The in-memory repositories remain for tests that do not want a file. `IBarAggregator.AggregateMinutes` builds 14-minute and 56-minute bars from finer bars, anchored on a clock time and labeled by the bucket end.

### PowerLanguage

`AlgoTrader.Infrastructure.PowerLanguage` is a Batch 1 compiler: lexer, parser, and a bar-close evaluator that implements `IStrategy`. It covers the surface used by OB, TX_SX, and TX_EKel14: `cross` / `crosses over` / `crosses below`, `d` `t` `c` `o` `h` `l`, `Average`, population `StdDev`, `Highest` / `Lowest`, `HighD` / `LowD` / `CloseD`, `KeltnerChannel`, `AvgTrueRange`, `ExitsToday`, `IFF`, `OpenPositionProfit`, `EntryPrice`, `PositionProfit`, `MaxList` / `MinList`, `once` / `abort`, arrays, per-bar `SetStopLoss` / `SetProfitTarget`, and market, stop, limit, and `this bar on close` orders. `CloseD2` is registered on `ICustomFunctionRegistry` and currently aliases `CloseD`. IOG fills and DLLs stay in batch 2. PowerBridge is not used.

On the full MultiCharts exports (present locally, not committed), entry matching within one bar and one tick is:

| Study | Engine round trips | MultiCharts entries | Entries matched |
| --- | ---: | ---: | ---: |
| TX_SX | 22 | 22 | 22 |
| OB | 37 | 35 | 34 |
| TX_EKel14 | 90 | 61 | 39 |

TX_SX matches every published entry. OB is one entry off and has two extra round trips. TX_EKel14 still over-trades: `intrabarpersist` is stored, but IOG fills are not simulated, and the Data2 Keltner path is only the bar-close reading. The regression test locks these floors when `ALGOTRADER_MC_SAMPLES` or `/tmp/mc-samples` is available. CI without that tree still compiles the three studies and runs the language tests.

### pine2py

Pine Script is not parsed in this repo. `Pine2PyScriptImporter` runs `pine2py ir <file.pine> -o out.ir.json` (`Pine2Py:Command`, default `pine2py`) and adapts the JSON document.

The stable boundary is format `pine2py-ir`, format version 1:

```
Module { format, format_version, version, declaration, inputs, slots, functions, body }
```

Nodes carry `"node": "Assign" | "If" | "Const" | "Load" | "Builtin" | "BinOp" | "Call" | ...`. Slots name a storage class (`local`, `global`, `persist`, `series`). Strategy orders are `Call` nodes named `strategy.entry` and `strategy.close`. The adapter currently executes that subset and turns it into `IStrategy`. If the CLI is not installed, import returns that diagnostic and does not pretend to parse Pine itself. Tests feed a fixture IR document and never require the CLI.

## Kevin roadmap data layer

`AggregateSessionMinutes` builds N-minute bars from end-labeled 1-minute bars. Day (08:45–13:45) and night (15:00–05:00) each start a grid at the session open. A one-minute bar belongs to a session when its end label is inside (open, close]. The night grid does not restart at midnight. Native periods 1/5/10/15/30/60 synthesized from the embedded day-session sample are the cross-check until a live Fubon download can be compared.

`HistoryDownloadPlanner` emits separate day and night segments, each strictly shorter than 364 days. `MinuteRequestPacer` allows 60 calls per rolling minute. `HistoricalBarDownloader` calls `IFubonHistoricalCandles` once per segment.

`ReconnectGapFiller` upserts intraday 1-minute candles, pages intraday trades, drops duplicate `Tick.Serial` values, and builds the open tail after the last candle. At 17:30 Taipei time (or any later calendar day) it replaces that date's day-session bars with `historical/candles`.

`DuckDbParquetBarStore` writes one Parquet file per symbol, timeframe, and calendar date and reads them back with DuckDB. Select it with `Storage:Provider=DuckDb`. SQLite remains the default bar store.

`ContinuousContractAdjuster` applies a local roll table. `PriceAdjustment.None` keeps traded prices, which is what Fubon's own continuous series does.

Fubon SDK namespaces (`Fubon.SDK`, `Fubon.Sdk`, `FubonNeo.Sdk`, `Fubon.Neo.Sdk`) may appear only under `src/AlgoTrader.Infrastructure/FubonNeo`. `FubonNeoSession` does not send a login. `FubonSdkCandleSource` throws `FubonAdapterUnavailableException` until that SDK is linked. Architecture tests lock the project graph and this boundary.

## Phase 4 live strategy runtime

Sample mode accelerates stored one-minute TX bars into synthetic ticks and five-level quote books. The runner reuses `ResearchStrategyContext` with a rolling bar list and calls the same `OnBarClose` / `OnTick` hooks as `EventBacktestEngine`, but routes orders to the live coordinator instead of `SimulatedExecutionVenue`. Kevin still has to wire real websocket callbacks into `FubonLiveMarketStreamGateway`.

## Phase 3 live trading

`LiveTradingCoordinator` is the application-layer desired-state engine for live mode. Strategy desired orders diff through the same reconciler as backtests, then `LiveOrderRouter` applies pre-trade risk (max size, position cap, daily loss, fat-finger ticks, order rate) before calling `IOrderExecutionService`. `FubonOrderMapper` builds broker-neutral `BrokerOrderRequest` values (ROD/IOC/FOK, day/night session, limit/stop legs). `FubonTradingGateway` reflects into the SDK when linked. `PositionSynchronizer` compares theoretical fills to broker snapshots and raises drift notifications. Telegram messages are formatted in Application; delivery stays off the network until a bot token is configured.

## Target framework

Projects target `net10.0`. `global.json` asks for the 10.0 feature band and rolls forward. This environment used SDK 10.0.404. A machine with an older 10.0 SDK still builds. Moving off .NET 10 means changing `TargetFramework` in `Directory.Build.props` and the SDK pin together; the project graph does not hard-code a patch.
