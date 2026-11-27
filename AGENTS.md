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

## What still needs Kevin

- Real Fubon test-environment login and a websocket smoke (trades and the five-level book).
- A historical 1-minute download compared with Fubon's native 1/5/10/15/30/60 minute bars.
- Wiring `Fubon.SDK` inside the adapter only, then re-running `ArchitectureRulesTests`.
