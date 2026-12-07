# AlgoTrader

Windows-first quantitative trading platform for futures and options, with a path to stocks. Phase 0 is the SOLID skeleton: domain models, ports, a bar-close backtest engine, an ASP.NET Core local server, a Windows WebView2 shell, and a React chart. It replaces the MultiCharts workflow used by the `OB`, `TX_SX`, and `TX_EKel14` studies without embedding PowerBridge.

Market data is shaped for the Fubon Neo API v2.5.0. Charts use [openalgo-charts](https://marketcalls.github.io/openalgo-charts/) 2.7.5. Native C# strategies implement `IStrategy` today. The Phase 1 PowerLanguage transpiler will emit the same interface. Kevin's three studies and their trade lists are the golden fixtures for that work; they are not executed in this phase.

## Layout

```
src/AlgoTrader.Domain            instruments, bars, orders, trades, sessions
src/AlgoTrader.Application       ports, bar-close engine, aggregation, optimizer
src/AlgoTrader.Infrastructure    Fubon sample adapter, in-memory storage
src/AlgoTrader.Server            REST + SignalR on http://127.0.0.1:5188
src/AlgoTrader.Desktop           WebView2 shell (Windows). Linux build is a stub.
src/web                          single chart + strategy sidebar
tests/AlgoTrader.Tests           domain, engine, API
docs/ARCHITECTURE.md            current layers, engines, endpoints
docs/multicharts-model.md        MultiCharts findings and the rules they imply
docs/STATUS.md                   what is merged, what is pending
docs/ROADMAP.md                  next tasks
```

The desktop project is in the solution. On Linux it compiles and prints that the window needs Windows, so `dotnet test` does not require a Windows targeting pack.

## Prerequisites

- .NET SDK 10 (this repo was built with SDK 10.0.404). `global.json` rolls forward inside the 10.0 feature band. To move to a newer major, change `TargetFramework` in `Directory.Build.props` and the `sdk.version` pin together.
- Node.js 22 for `src/web`.

## Build and test

```bash
dotnet test AlgoTrader.slnx
cd src/web && npm ci && npm run build
```

`npm run build` type-checks with `tsc` and then bundles.

## Run

```bash
dotnet run --project src/AlgoTrader.Server
cd src/web && npm run dev
```

The Vite dev server proxies `/api` and `/hubs` to `http://127.0.0.1:5188`. The sidebar lists Demo Hold (a native backtest on the 2024-10-29 TX session) plus OB, TX_SX, and TX_EKel14. Selecting one loads that series and its entry/exit markers. Below 800px the layout stacks, sends `X-AlgoTrader-Access: read-only`, and hides backtest runs. A forced read-only server is `Monitoring:ForceReadOnly` in `appsettings.json`.

On Windows, `dotnet run --project src/AlgoTrader.Desktop` starts the same server inside a WebView2 window. Build `src/web` first if the window should show the bundled UI; otherwise open the Vite URL.

## MultiCharts rules already in the model

- `double` for prices and indicators. Stop and limit triggers are rounded to the instrument tick (TX is 1 point, point value 200 TWD).
- `MaxEntriesPerDirection` defaults to 1.
- `SetStopLoss` / `SetProfitTarget` protect only the bar that called them.
- Per-stream `MaxBarsBack`, Data2 updates when its bar closes, `intrabarpersist` state, day and night sessions, calendar-day `HighD` / `LowD` / `CloseD`, and `this bar on close` before next-bar market orders.

Details, including how the sample files map onto trade-list columns, are in [docs/multicharts-model.md](docs/multicharts-model.md). The current system map is [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

Kevin's roadmap uses a different phase numbering than the notes below. Phase 0 is the layered shell (ports, DI, architecture tests, CI, WebView2, a chart of Fubon-shaped 1-minute bars). Phase 1 is the data layer: session-aligned synthesis, a throttled historical download plan, reconnect gap fill, and a DuckDB + Parquet bar store. The PowerLanguage work described under "Phase 1" further down landed ahead of that data layer. Live Fubon login still needs Kevin's credentials. See [AGENTS.md](AGENTS.md).

## What runs today

| | Backtest report | Paper trading | Live broker orders |
| --- | --- | --- | --- |
| Native C# `IStrategy` | Bar-close engine and the event venue | Desired orders go to the paper coordinator | Waits on a Fubon venue |
| PowerLanguage (PL2CS `d7de46d`) | PL2CS engine, mapped to `BacktestReport` | Tick or bar-close `LiveSession` intents go to the paper venue. The 即時交易設定 tab replays the sample day or a CSV | `FubonVenue` only after `LiveTrading:Enabled`, environment `Test`, and a UI confirmation. Default is off |
| Pine (`pine2py` `6a55a2a`, IR v1) | `pine2py backtest` when the CLI is installed, mapped to `BacktestReport` | IR orders, or a JSON-line `tools/pine_live_bridge.py` session per tick | Same gate as PowerLanguage. The bridge does not call Fubon |

`PowerLanguage:Engine=Legacy` keeps the Batch-1 interpreter. Details are in [docs/pl2cs.md](docs/pl2cs.md) and [docs/pine2py.md](docs/pine2py.md).

## Phase 1

- SQLite bars and ticks, plus a MultiCharts CSV importer. `AggregateMinutes` builds 14-minute and 56-minute bars locally.
- The PowerLanguage compiler (`AlgoTrader.Infrastructure.PowerLanguage`) evaluates Batch 1 studies as `IStrategy`. `CloseD2` is registered and currently aliases `CloseD`.
- With the full exports available (`ALGOTRADER_MC_SAMPLES` or `/tmp/mc-samples`), entry matching within one bar and one tick is TX_SX 22/22, OB 34/35, TX_EKel14 39/61. CI without those files still compiles the three studies.
- Pine Script imports go through `pine2py ir` (format `pine2py-ir` version 1). The CLI path is `Pine2Py:Command`. A missing CLI returns a diagnostic instead of parsing Pine here.
- The chart page lists trades and win rate / drawdown when the report has them, and can import `.txt`, `.el`, and `.pine`.
- An import whose file name matches a built-in id (`OB.txt` → `ob`) is stored as `ob-import` (then `ob-import-2`, …). `GET /api/strategies/ob` stays the golden profile. `POST /api/backtests` with an unknown id returns 404.
- Bar data for an imported backtest: `GET /api/barsources`, `POST /api/barsources` (multipart file plus `interval` minutes), `POST /api/barsources/path` (a file or a folder), and `PUT /api/strategies/{id}/barsource`. Set `ALGOTRADER_MC_SAMPLES` or `BarSources:Directory` to the MultiCharts export folder and the server lists `mc-ob`, `mc-tx-sx`, and `mc-tx-ekel14` (14 min plus 56 min). A new import is first backtested on the embedded one-minute TX day session, aggregated to the timeframe chosen in the import dialog. Selecting a bar source replaces that series on the next backtest. Demo Hold's own chart still uses the embedded one-day 5-minute sample.
- TX_EKel14 full-report net −1,788,200 includes open trade 61 (−3,852,800). Closed-trade net is +2,064,600, which is what MC and PL2CS compare. Strategy and backtest payloads expose `closedTradeNet`, `openPositionProfit`, and `netIncludingOpen` next to `netProfit`.
- `/api/health` reports `phase` and `version` from the assembly version. The major component is the current phase (5).

IOG fills, DLL calls, live Fubon order routing, and Telegram delivery are still behind the existing ports.
