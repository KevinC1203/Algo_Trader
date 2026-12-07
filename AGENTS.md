# AGENTS.md

Quick start for an AI coding agent continuing AlgoTrader. Read this, then [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md), [docs/STATUS.md](docs/STATUS.md), and [docs/ROADMAP.md](docs/ROADMAP.md). Deeper notes that are still accurate: [docs/live-trading.md](docs/live-trading.md), [docs/pl2cs.md](docs/pl2cs.md), [docs/pine2py.md](docs/pine2py.md), [docs/fubon-sdk-setup.md](docs/fubon-sdk-setup.md), [docs/multicharts-model.md](docs/multicharts-model.md).

`docs/pine2py.md` still says the live runner does not execute the pine2py session. That sentence is stale. Tick mode starts `tools/pine_live_bridge.py`. Trust the code and `docs/ARCHITECTURE.md`.

## What this repo is

Windows-first C# trading platform (`net10.0`). Domain models, ports, and engines live here. Fubon (富邦) Neo is the broker adapter. Charts are React + OpenAlgo Charts inside a Windows WebView2 shell. On Linux, `AlgoTrader.Desktop` compiles as a stub.

The checked-out branch for new tick-trading work is `cursor/live-tick-trading` ([PR #13](https://github.com/KevinC1203/Algo_Trader/pull/13)). `origin/main` already contains PRs #2–#12 and is an ancestor of this branch after `01ea9f4`. See [docs/STATUS.md](docs/STATUS.md) before rebasing.

## Layout

```
src/AlgoTrader.Domain            pure models. References nothing else in the solution.
src/AlgoTrader.Application       ports, bar-close engine, research. References only Domain.
src/AlgoTrader.Infrastructure    adapters. References Application. Does not reference Server or Desktop.
src/AlgoTrader.Server            composition root. ASP.NET Core Minimal API + SignalR. http://127.0.0.1:5188
src/AlgoTrader.Desktop           WebView2 shell. Linux stub.
src/web                          React + Vite. Dev server http://127.0.0.1:5173 proxies /api and /hubs to 5188.
tests/AlgoTrader.Tests           xUnit. One test project.
external/PL2CS                  private submodule. PowerLanguage compiler and LiveSession.
external/pine2py                private submodule. Pine compiler and live runtime.
tools/pine_live_bridge.py        JSON-lines host for a pine2py LiveSession. Never talks to a broker.
schemas                          not in this repo. live-interface.v1.json lives in both submodules.
```

Solution file: `AlgoTrader.slnx`. It also includes `external/PL2CS/src/PL2CS.Core` and `PL2CS.Runtime`. Those projects are missing until the submodule is initialized.

## Build, test, run

SDK pin: `global.json` wants `10.0.100` with `latestFeature` roll-forward. CI uses `10.0.x`. Node 22 for `src/web`.

```bash
git submodule update --init -- external/PL2CS external/pine2py
dotnet test AlgoTrader.slnx
cd src/web && npm ci && npm run build
```

Private submodules need a GitHub token that can read `KevinC1203/PL2CS` and `KevinC1203/pine2py`:

```bash
git -c "url.https://x-access-token:${PL2CS_READ_TOKEN}@github.com/KevinC1203/PL2CS.insteadOf=https://github.com/KevinC1203/PL2CS" \
    -c "url.https://x-access-token:${PL2CS_READ_TOKEN}@github.com/KevinC1203/pine2py.insteadOf=https://github.com/KevinC1203/pine2py" \
    submodule update --init -- external/PL2CS external/pine2py
```

Pine tests and the live bridge need `pine2py` on `PATH` (`python -m pip install -e external/pine2py`) and `python3`. The bridge sets `PYTHONPATH` to `external/pine2py`.

Run the local server (paper only; do not point it at a funded account):

```bash
dotnet run --project src/AlgoTrader.Server/AlgoTrader.Server.csproj --urls http://127.0.0.1:5188
cd src/web && npm run dev -- --host 127.0.0.1 --port 5173
```

`Server:StopExistingListenOnStart` (default true) tries to replace an existing AlgoTrader listener on `127.0.0.1:5188`. Set `ALGOTRADER_STOP_EXISTING_LISTEN=0` to refuse that. The UI login screen has **Continue offline**; charts and paper replay work without a Fubon login.

Last recorded full run on this branch: `dotnet test` **148 passed**, 0 failed. CI on this branch does not reach the tests: the backend job exits in `Fetch private PL2CS submodule` because the Actions secret `PL2CS_READ_TOKEN` is empty. The frontend job passes without the submodules.

## Safety rules

Paper and replay are the default. Do not place real orders from this process.

Live broker orders require all of these (`LiveTradingGate.AllowBrokerOrders`):

1. `LiveTrading:Enabled` is true (default false).
2. `LiveTrading:Environment` is exactly `Test`. Any other value, including a production environment, is rejected.
3. The request sets `confirmLive`, which the UI only sends after the checkbox **我確認這是富邦測試環境委託**.

Real Fubon Neo 2.5.0 calls (`Login` / `ApikeyLogin`, `FutOpt.PlaceOrder`, `FutOpt.CancelOrder`, `FutureOption.Subscribe` for `Trades`, and `OnFutoptOrder` / `OnFutoptOrderChanged` / `OnFutoptFilled`) run only when `LiveTrading:Enabled` is true, `LiveTrading:Environment` is `Test`, and `FubonNeo:TestWebSocketUrl` is `wss://neoapitest.fbs.com.tw/TASP/XCPXWS`. The default config leaves that URL empty, so nothing constructs `FubonSDK`. Production `new FubonSDK()` is not used. Amend is not sent. Stop orders are refused before any SDK call. The registered `IMarketDataFeed` is still `ReplayMarketDataFeed`; `FubonReflectionTickFeed` is constructed but is not the feed the tick runner uses.

Do not commit personal id, password, certificate paths, Telegram bot tokens, or the submodule PAT. Environment variables `FubonNeo__PersonalId`, `FubonNeo__Password`, and `FubonNeo__CertificatePath` are the local-only way to set credentials.

Fubon SDK types stay inside `src/AlgoTrader.Infrastructure/FubonNeo`. Forbidden outside that folder, and in every project except Infrastructure: namespaces `Fubon.SDK`, `Fubon.Sdk`, `FubonNeo.Sdk`, `Fubon.Neo.Sdk`, and any referenced assembly whose name contains `Fubon` and is not `AlgoTrader.*`. `ArchitectureRulesTests` enforces this.

## Conventions that are easy to break

- One-minute bars are end-labeled. The 08:45–08:46 bar is stamped 08:46. Chart time bars go through `BarAggregator.AggregateSessionMinutes` and `TradingSession.TaiwanIndexFutures` (day 08:45–13:45, night 15:00–05:00, UTC+8).
- Prices are `double`. Round stops and limits to the tick (`PriceMath.RoundToTick`). TX tick size is 1. Point value is 200 TWD.
- Default research costs: `CostSchedule.TaiwanIndexFutures` is 40 TWD per side and tax `2e-5`. `CostSchedule.StockFutures` is 25 TWD per side and the same tax. `CostSchedule.None` is frictionless. The tick runner's paper venue uses `CostSchedule.None` unless `SlippageTicks` is set.
- `BacktestEngine` is the original bar-close path. `Pl2csBacktestEngine` sends PL2CS studies to PL2CS and Pine studies to `pine2py backtest` when the CLI is installed. Do not point `BacktestEngine` at the Fubon SDK.
- `PowerLanguage:Engine=Pl2cs` (the appsettings default) selects the PL2CS compiler. `UseLegacy` keeps the older compiler.
- Imported studies backtest on `SampleMarketLibrary.BuildTaiwanIndexOneMinute` (300 bars, 2024-10-29 08:46–13:45 Taipei). A requested interval above 1 minute is aggregated from that series. The chart symbol and timeframe must match the series actually used.
- Pine warmup (`tools/pine_live_bridge.py` op `warmup`) primes indicator state and then clears the theoretical position and resting orders. Do not send those warmup bars as live `bar` ops; that desynchronizes the engine position from the paper venue.
- `POST /api/live/tick/start` returns 400 with the snapshot `detail` whenever `TickLiveSnapshot.Running` is false. The chart shows `detail` as a form error. It must not show **模擬已啟動。** for that response.
- Delete (`DELETE /api/strategies/{id}`) removes only studies with status `Imported`. Built-ins return 400.

## Tests

All tests are in `tests/AlgoTrader.Tests`. They use paper doubles (`ReplayMarketDataFeed`, `RecordingGateway`). They do not load `FubonNeo.dll` and they do not open a socket.

Notable fixtures: `TickLiveTests`, `LiveSettingsTests`, `StrategyImportApiTests`, `Phase3LiveTests`, `Phase4LiveRuntimeTests`, `Phase5BrokerBridgeTests`, `Pl2csIntegrationTests`, `Pine2PyIntegrationTests`, `ArchitectureRulesTests`. `IsolatedWebApp` gives each web test its own sqlite, research, audit, and settings paths.

`dotnet test` without `pine2py` on `PATH` fails the Pine tests even when `python -m pine2py` would work. Put both `dotnet` and `pine2py` on `PATH`.

## Branch and PR workflow

- `origin/main` is the merged history through PR #12 (`b2f834b`, 2026-12-05).
- Open work is `cursor/live-tick-trading`, PR #13, base `main`. It is 6 commits ahead of `aa39247` and 3 commits behind `main`, and GitHub reports it **CONFLICTING**. Resolve that before adding features. Conflict paths are listed in [docs/STATUS.md](docs/STATUS.md).
- Do not revive the older `cursor/phase*` branches. They are ancestors of `main` (or, for `cursor/functional-test-fixes-7563`, the pre-squash commit of the already-merged PR #11).
- CI secret: repository Actions secret `PL2CS_READ_TOKEN`, a fine-grained PAT with Contents: Read on `KevinC1203/PL2CS` and `KevinC1203/pine2py`. Without it the backend job fails before compile. This is not a code failure.
- After [PL2CS #9](https://github.com/KevinC1203/PL2CS/pull/9) merges, re-pin `external/PL2CS` to that repo's `main`. Until then the pin is `8161af8` on `cursor/broker-fill-position-f7da`. `external/pine2py` is `6a55a2a`.

## What Kevin still has to do

Real Fubon Neo 2.5.0 method signatures for tick subscribe and futures place/cancel. The reflection names are guesses. Also the submodule secret, merging PL2CS #9 then re-pinning, and merging #13 after the conflict with `main` is resolved. Details and the next build tasks are in [docs/STATUS.md](docs/STATUS.md) and [docs/ROADMAP.md](docs/ROADMAP.md).
