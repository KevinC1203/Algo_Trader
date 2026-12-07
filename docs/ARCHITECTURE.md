# Architecture

Handoff map of the tree on `cursor/live-tick-trading` (`b33363d` plus the documentation commit). Paths and types below were checked against that tree. The live-interface schema was checked on GitHub at the submodule pins; the submodule directories in a fresh checkout are empty until `git submodule update --init`.

The older MultiCharts column notes live in [multicharts-model.md](multicharts-model.md). Tick-mode behavior is also in [live-trading.md](live-trading.md). One sentence in [pine2py.md](pine2py.md) is stale: the tick runner does start a pine2py session, through `tools/pine_live_bridge.py`.

## Layers

| Project | References | Role |
| --- | --- | --- |
| `AlgoTrader.Domain` | nothing in the solution | `Bar`, `Tick`, `Instrument`, `Timeframe`, `TradingSession`, orders, `TradeRecord`, `BacktestReport` |
| `AlgoTrader.Application` | Domain | Ports in `AlgoTrader.Application.Abstractions`. Bar-close `BacktestEngine`, `EventBacktestEngine`, `BarAggregator`, `PreTradeRiskGuard`, `LiveTradingCoordinator`, `OrderIntentReconciler` |
| `AlgoTrader.Infrastructure` | Application | Fubon reflection, PL2CS host, pine2py host, sample data, SQLite/DuckDB, `TickLiveRunner` |
| `AlgoTrader.Server` | Infrastructure via DI | Minimal APIs, `LiveHub` at `/hubs/live`, static web when `Frontend:DistPath` is set |
| `src/web` | HTTP + SignalR only | Chart, sidebar, `ChartDesk` |
| `AlgoTrader.Desktop` | Server | WebView2 on Windows. Linux stub |

`ArchitectureRulesTests` fails the build if a Fubon SDK namespace or a `Fubon*.dll` reference leaves `src/AlgoTrader.Infrastructure/FubonNeo`.

```mermaid
flowchart LR
  web["src/web ChartDesk"]
  server["AlgoTrader.Server"]
  runner["TickLiveRunner"]
  feed["IMarketDataFeed ReplayMarketDataFeed"]
  pine["pine_live_bridge.py"]
  pl2cs["PL2CS LiveSession"]
  venue["FubonVenue"]
  risk["PreTradeRiskGuard"]
  gate["LiveTradingGate"]
  gw["FubonTradingGateway stub"]
  hub["SignalR /hubs/live"]
  audit["ILiveAuditLog"]

  web --> server
  server --> runner
  runner --> feed
  runner --> pine
  runner --> pl2cs
  runner --> venue
  venue --> risk
  venue --> gate
  gate --> gw
  runner --> audit
  server --> hub
```

## Strategy engines

`IStrategy` is the in-process port. `IBacktestEngine` is selected in `DependencyInjection`:

- `PowerLanguage:Engine=Pl2cs` (default in `appsettings.json`): `Pl2csBacktestEngine`. A `Pl2csHostedStrategy` runs PL2CS `BacktestEngine`. A `Pine2PyHostedStrategy` calls `pine2py backtest` when `Pine2PyCli.IsAvailable` is true, otherwise the bar-close engine runs the IR subset.
- Legacy engine name: `BacktestEngine` only. Do not point that type at the Fubon SDK.

PowerLanguage import (`PowerLanguageStrategyImporter`) accepts `.txt`, `.el`, `.els`, `.pla`. Pine import (`Pine2PyScriptImporter`) asks `pine2py ir` for `format: pine2py-ir`, `irVersion: 1`, and stores the source on the catalog (`IStrategyCatalog.RememberPineSource`). `StrategyImportNames` picks the language from an explicit `language` field, then the extension, then `//@version` / `strategy(` / `indicator(`.

Tick evaluation is separate from the backtest engine:

- PowerLanguage: `Pl2csHostedStrategy` arms a PL2CS `LiveSession` (`ArmLive`) and replays warmup with `WarmupBars` before live ticks. Pin `f3f35a9` on PL2CS `main` applies broker fills onto that session's position. The method names were checked in the AlgoTrader host (`Pl2csHostedStrategy.WarmupBars`, `TickLiveRunner`). The PL2CS source itself is not in this checkout until the submodule is initialized.
- Pine: `PineTickBridge.TryStart` in `TickLiveRunner` launches `python3 tools/pine_live_bridge.py`. The bridge ops are `init`, `warmup`, `bar`, `tick`, `fill`, `stop`. `warmup` calls `LiveSession.warmup` and then `flatten_after_warmup` (clears broker `open`, `pending`, `closed`, `ledger`, and suppresses resting-order announce) so the first signal after warmup is a paper order. `ALGOTRADER_PINE_BRIDGE` overrides the script path. Tests use that to substitute a stub.

## Shared live-interface v1

File (identical path in both private repos, verified on GitHub at the pins): `schemas/live-interface.v1.json`. Title: `Shared live-trading interface v1`. `$defs` include `config`, `bar`, `tick`, `orderIntent`, `cancelIntent`, `fill`, `brokerPosition`, `reconcileReport`, `position`, `event`, `state`, plus enums `action`, `orderType`, `timing`, `stopMode`, `validity`, `marketPosition`.

The C# bridge does not load that JSON file. It speaks a small JSON-lines dialect (`op` plus fields) and maps order intents onto `DesiredOrder`. Treat the schema as the contract the Python runtime emits. A field the bridge does not read is unverified against the live runner.

## Backtest pipeline

`SampleStrategyCatalog` holds built-in charts and imported studies.

Built-in: `ema-trail-cross` only (`powerlanguage`, status `Built-in`). Embedded `ema-trail-cross.el` compiles through PL2CS at catalog startup; default backtest uses the bundled one-minute TX day. Additional OHLC CSV windows remain under `SampleMarketLibrary` for bar sources, not as strategy cards.

Imported studies (`RunImported`):

1. `SampleMarketLibrary.BuildTaiwanIndexOneMinute(2024-10-29)` — 300 end-labeled 1-minute bars, six 50-bar regimes.
2. If the requested timeframe's leading digits are greater than 1, `BarAggregator.AggregateSessionMinutes` against `TradingSession.TaiwanIndexFutures`.
3. `IBacktestEngine.Run` on that `MultiDataSeries` (`Instrument.TaiwanIndexFutures`, symbol `TX~`, point value 200, tick size 1).
4. The chart record stores the requested symbol. A blank symbol becomes `SampleMarketLibrary.Symbol` (`TX~`). The import dialog sends `TXF` by default. The timeframe label is `"{minutes} min"`.

`BacktestReport` carries trades, signals, equity, net profit, win count, and max drawdown. `Pine2PyHostedStrategy.TryRun` writes bars CSV (`time,open,high,low,close,volume`), runs `pine2py backtest --format flat`, and maps closed-trade rows. An open trade that pine2py does not write to the trades CSV does not increment `TradeCount`.

Research (`StudyOptimizer`, `ResearchOptimizer`, `EventBacktestEngine`) is the Phase 2 path: bar close, tick, timer, and fill. `OrderIntentReconciler` cancels an order that is not sent again and amends a repeated order whose price or size changed. Walk-forward and portfolio reports are described in the Phase 2 section of the previous agent notes; the types are still in `AlgoTrader.Application`.

Default costs, from `CostSchedule`:

| Schedule | Commission per side per lot | Tax |
| --- | --- | --- |
| `TaiwanIndexFutures` | 40 TWD | `2e-5` of fill price × point value × lots |
| `StockFutures` | 25 TWD | `2e-5`, same base |
| `None` | 0 | 0 |

Slippage on a schedule is in points and is adverse (`CostSchedule.Slip`).

## Tick live pipeline

```mermaid
sequenceDiagram
  participant UI as ChartDesk 即時交易設定
  participant API as POST /api/live/tick/start
  participant Run as TickLiveRunner
  participant Feed as ReplayMarketDataFeed
  participant Eng as PL2CS or pine bridge
  participant Venue as FubonVenue
  participant Hub as /hubs/live

  UI->>API: settings plus confirmLive
  API->>Run: StartAsync
  alt snapshot.Running is false
    API-->>UI: 400 with detail
  else running
    API-->>UI: 200
    API->>Hub: tick-live
    Run->>Eng: warmup then ticks or bars
    Feed->>Run: Tick
    Run->>Eng: OnTick or PushBar
    Eng-->>Run: DesiredOrder
    Run->>Venue: submit / amend / cancel
    Venue-->>Run: paper fill or gated broker result
    Run->>Hub: tick-live snapshots while the UI polls /status
  end
```

`TickLiveRunner.StartAsync`:

1. Live mode (`TickRunMode.Live`) calls `LiveTradingGate` first. A refusal returns `Running=false` and a `Detail` string. The endpoint turns that into HTTP 400.
2. A catalog pine source (`TryGetPineSource`) fills `PineSource` when the request omitted one.
3. Pine starts the bridge. PowerLanguage compiles `StudySource` or the catalog study. Neither available: `Running=false`, detail `No PowerLanguage or Pine study is available for this strategy.` A study that fails to compile: `The PowerLanguage study did not compile.`
4. `IMarketDataFeed.StartAsync` plays `ReplayTicks`. Pace 0 runs the script before `StartAsync` returns. The DI registration binds `IMarketDataFeed` to `ReplayMarketDataFeed` only.

`FubonVenue` keeps a `SimulatedExecutionVenue` in paper mode (`CostSchedule.None`, or a slippage-only schedule when `SlippageTicks` > 0). Live mode calls `IFubonTradingClient` only after the gate allows it. `PreTradeRiskGuard` defaults (`PreTradeRiskLimits`): max order qty 10, max open position 20, max daily loss 50,000, fat-finger 50 ticks, 30 orders per minute. The same signal, side, quantity, and price inside `DuplicateWindowSeconds` (default 1) is rejected.

`POST /api/live/kill` stops the runner, stops the bridge, and flattens when `FlattenOnKill` is set. A live flatten still passes the risk guard.

`ILiveAuditLog` keeps `LiveTrading:AuditCapacity` rows (default 2000) and appends `data/live-audit.log` when `AuditPath` is empty. `GET /api/live/audit` reads the in-memory list.

There is a second, older live path. `LiveMarketStreamService` plus `LiveStrategyRunner` (Phase 4) and `LiveTradingCoordinator` (Phase 3) still serve `/api/live/stream/*`, `/api/live/runner/*`, `/api/live/arm`, and `/api/live/desired`. `PaperFillSimulator` updates `InMemoryOrderExecutionService` tickets and raises `BrokerExecutionEvent` through `PaperFillBridgeService`. The chart desk starts the tick runner, not this older coordinator. Do not assume the two paths share one position.

`FubonSdkCallGate` is the SDK switch: `LiveTrading:Enabled`, `Environment=Test`, and `FubonNeo:TestWebSocketUrl` must be `wss://neoapitest.fbs.com.tw/TASP/XCPXWS`. `FubonSdkGateway` refuses login, place, cancel, logout, and trade subscribe when the gate is closed. `FubonSdkReflection` then calls the documented 2.5.0 surface (`Login` / `ApikeyLogin`, `FutOpt.PlaceOrder` / `CancelOrder`, `FutureOption.Subscribe(Trades)`, `OnFutoptOrder` / `OnFutoptOrderChanged` / `OnFutoptFilled`). Production `new FubonSDK()` is not used. Cancel needs the `FutOptOrderResult` stored from PlaceOrder. Stop orders never reach the SDK. Amend returns without a call.

`FubonReflectionTickFeed` forwards `SubscribeFutureTrades`. `PublishReflected` is still the normalizer tests call. The feed does not open a socket when the SDK is absent, and nothing in DI routes it to `TickLiveRunner` (`IMarketDataFeed` stays `ReplayMarketDataFeed`).

## Strategy import and settings

`POST /api/strategies/import`

- Multipart field `file`, optional form fields `name`, `symbol`, `timeframe`, `language`.
- Or JSON `StrategyImportBody`: `name`, `symbol`, `timeframe`, `language`, `fileName`, `source`.
- Success: `{ id, name, diagnostics }`. Failure: 400 `{ error, diagnostics }`.
- The chart engine string stays `imported`. Pine versus PowerLanguage is `windowNote` (`Pine study...` or `PowerLanguage study...`). The sidebar label reads that prefix.

`DELETE /api/strategies/{id}` deletes only an imported id (`TryDeleteImported`). A built-in id returns 400 `內建策略不能刪除。` Unknown id returns 404.

`GET /api/live/settings/{id}` returns `LiveStrategySettings`. Missing ids get `LiveStrategySettings.Default`: symbol `TX~`, trigger `tick`, mode `paper`, qty 1, `market` / `ROD`, warmup 60, replay `sample`.

`PUT /api/live/settings/{id}` validates with `LiveStrategySettingsValidator`. Invalid: 400 `{ error, issues }`. If that strategy is the running tick runner: 409 `策略執行中，請先停止後再變更設定。` Settings persist under `LiveTrading:SettingsPath` or `data/live-settings`.

The settings object cannot change `LiveTrading:Enabled` or `Environment`.

## UI

`src/web/src/App.tsx` is the shell. Sidebar lists strategies. The last card is **新增策略** (`NewStrategyDialog`): language **自動判斷 / Pine Script / PowerLanguage**, **策略名稱**, **商品** default `TXF`, **週期** `1 min` / `5 min` / `15 min` / `60 min`, file or paste, inline errors, **匯入** / **取消**. Success closes the dialog, selects the card, and sets `localStorage` `algotrader.desk.{id}` to `description`. Imported cards (`status === "Imported"`) show a delete control and a **刪除策略** confirmation. Built-ins have no delete. There is no right-hand import dock.

`ChartDesk` tabs, remembered per strategy:

| Tab | Label | Content |
| --- | --- | --- |
| `description` | 策略描述 | Name, status, description, MDD, win rate, `ResearchPanel` |
| `report` | 回測報表 | Trade table, or **無交易** when `trades.length === 0` |
| `live` | 即時交易設定 | **模式** 模擬 / 重播 / 富邦測試 (`paper`, `replay`, `live`). **重播來源** 內建 TX 日盤 / CSV 逐筆 / 不重播. Risk fields, **儲存設定**, **啟動**, **停止**, **緊急停止**, checkbox **我確認這是富邦測試環境委託** |

`啟動` calls `PUT` settings then `POST /api/live/tick/start`. A 400 body uses `detail` (then `error`) as `.form-error`. A running start sets **模擬已啟動。** or **已送出富邦測試環境啟動。** Theme is `localStorage` `algotrader.theme` (`dark` or `light`).

## Data and sample files

`SampleMarketLibrary` embeds the golden windows (`tx-5min-20241029.csv`, `tx-5min-20241111.csv`, `tx-14min-20241104-1114.csv`, `tx-14min-20260109-0112.csv`) and the generated 1-minute day. `SampleTickReplay.TaiwanIndexDay(symbol, warmupBars = 60)` splits that day into warmup bars plus an OHLC tick path (`BarMagnifier`).

Storage defaults (not all keys are in `appsettings.json`; the code falls back):

| Key | Default |
| --- | --- |
| `Storage:SqlitePath` | `{BaseDirectory}/data/algotrader.db` |
| `Storage:Provider` | unset means SQLite. `DuckDb` selects `DuckDbParquetBarStore` |
| `Storage:ParquetRoot` | `{BaseDirectory}/data/parquet` |

`PriceAdjustment.None` is the Fubon-compatible roll. Back-adjust and forward-adjust stay on `ContinuousContractAdjuster`. Historical download planning (`HistoryDownloadPlanner`, requests shorter than 364 days, `MinuteRequestPacer` at 60/minute) and `ReconnectGapFiller` are in Application. They are not wired to a live Fubon download until the SDK login is real.

## Config keys

From `src/AlgoTrader.Server/appsettings.json` and the option types:

| Section | Keys | Notes |
| --- | --- | --- |
| `Urls` | `http://127.0.0.1:5188` | Also `launchSettings.json` |
| `Server` | `StopExistingListenOnStart` | Default true |
| `Monitoring` | `ForceReadOnly` | Header `X-AlgoTrader-Access: read-only` also forces read-only |
| `FubonNeo` | `ApiVersion` `2.5.0`, `Mode` `SampleData` or `Live`, `PersonalId`, `Password`, `CertificatePath`, `SdkAssemblyPath`, `TestConstructorArg1` 30, `TestConstructorArg2` 2, `TestWebSocketUrl` | Do not commit secrets. `Mode=Live` without the SDK throws `FubonAdapterUnavailableException` from `FubonSdkCandleSource` |
| `Frontend` | `DistPath` | Optional override; `DisableDistDiscovery` limits lookup to bundled `wwwroot` only |
| Desktop build | `SkipFrontendBuild` | `true` skips npm; default `false` on Windows, `true` on non-Windows. MSBuild copies Vite `dist` into output/publish `wwwroot` |
| `Telegram` | `Enabled` false, `BotToken`, `ChatId` | HTTP send stays off until enabled and both ids are set |
| `PowerLanguage` | `Engine` `Pl2cs` | |
| `Pine2Py` | `Command` default `pine2py` | Not in the committed appsettings file. The options class supplies the default |
| `LiveTrading` | `Enabled` false, `Environment` `Test`, `EnforceTradingHours` true, `StaleTickSeconds` 30, `Account`, `FlattenOnKill` true, `AuditCapacity` 2000, `AuditPath`, `SettingsPath` | Gate rejects anything other than `Test` |

## HTTP endpoints on this branch

Verified by reading `ServerHost`, `ResearchEndpoints`, `FubonSessionEndpoints`, `LiveTradingEndpoints`, and `LiveRuntimeEndpoints`.

| Method | Path | Success | Failure the code returns |
| --- | --- | --- | --- |
| GET | `/api/health` | market health payload | |
| GET | `/api/session` | read-only flag | |
| GET | `/api/market/smoke` | connectivity smoke | |
| GET | `/api/market/bars` | bars for `symbol`, `transform`, `interval`, optional `reversal` | 400 on an unknown transform |
| GET | `/api/strategies` | summaries | |
| GET | `/api/strategies/{id}` | details | 404 |
| GET | `/api/strategies/{id}/bars` | bars | 404 |
| GET | `/api/strategies/{id}/signals` | markers | 404 |
| GET | `/api/strategies/{id}/inputs` | `{ runnable, inputs }` | 404 or 409 |
| POST | `/api/strategies/import` | `{ id, name, diagnostics }` | 400 `{ error, diagnostics }` |
| DELETE | `/api/strategies/{id}` | `{ id }` | 400 built-in, 404 missing |
| POST | `/api/backtests` | report | catalog errors |
| POST | `/api/research/run` | optimization / walk-forward | |
| GET | `/api/session/status` | public Fubon status | |
| GET | `/api/session/sdk` | SDK link flag | |
| POST | `/api/session/login` | status | |
| POST | `/api/session/logout` | status. Query `forget` | |
| POST | `/api/session/reconnect` | status | |
| POST | `/api/session/account` | status | |
| GET | `/api/live/status` | coordinator snapshot | |
| POST | `/api/live/arm` | snapshot | |
| POST | `/api/live/disarm` | snapshot | |
| POST | `/api/live/desired` | snapshot | |
| POST | `/api/live/broker-position` | snapshot | |
| POST | `/api/live/broker-event` | snapshot | |
| GET | `/api/live/stream/status` | stream status | |
| POST | `/api/live/stream/start` | status | |
| POST | `/api/live/stream/stop` | status | |
| GET | `/api/live/runner/status` | runner snapshot | |
| POST | `/api/live/runner/start` | snapshot | |
| POST | `/api/live/runner/stop` | snapshot | |
| GET | `/api/live/settings/{id}` | `LiveStrategySettings` | |
| PUT | `/api/live/settings/{id}` | saved settings | 400 invalid, 409 while running |
| GET | `/api/live/tick/status` | `TickLiveSnapshot` | |
| GET | `/api/live/audit` | recent rows | |
| POST | `/api/live/tick/start` | snapshot when `running` | 400 snapshot when not running |
| POST | `/api/live/tick/stop` | snapshot | |
| POST | `/api/live/kill` | snapshot | |
| GET | `/` | host banner when no web dist is mounted | |

`origin/main` also has, from PR #11, and **this branch does not**:

- `POST /api/barsources`
- `POST /api/barsources/path`
- `PUT /api/strategies/{id}/barsource`

SignalR hub path: `/hubs/live`. Client method: `Subscribe(strategyId)`. Server pushes: `heartbeat` (on connect and every 15s), `strategy`, `backtest` (to the strategy group), `research`, `fubon`, `market`, `market-event`, `runner`, `live`, `tick-live`.
