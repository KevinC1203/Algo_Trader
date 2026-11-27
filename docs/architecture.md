# AlgoTrader architecture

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

## Target framework

Projects target `net10.0`. `global.json` asks for the 10.0 feature band and rolls forward. This environment used SDK 10.0.404. A machine with an older 10.0 SDK still builds. Moving off .NET 10 means changing `TargetFramework` in `Directory.Build.props` and the SDK pin together; the project graph does not hard-code a patch.
