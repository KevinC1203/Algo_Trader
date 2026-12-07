# Roadmap

Prioritized from the 2026-12-07 snapshot in [STATUS.md](STATUS.md). Each item is unfinished. Acceptance criteria name files that exist today. Do not start these by placing real orders. Paper and the Fubon test environment stay behind `LiveTradingGate`.

## 1. Make PR #13 merge onto `main`

`cursor/live-tick-trading` conflicts with `origin/main` in `README.md`, `DependencyInjection.cs`, `SampleStrategyCatalog.cs`, `ServerHost.cs`, `appsettings.json`, `App.tsx`, `api.ts`, and `styles.css`. `main` also adds the PR #11 bar-source library (`BarSourceEndpoints`, `BacktestBarLibrary`, `BarSourceLoader`), which this branch does not have.

Acceptance:

- `git merge origin/main` (or rebase) completes and the eight files keep both the tick-runner registrations and the #11 bar-source routes.
- `POST /api/barsources`, `POST /api/barsources/path`, and `PUT /api/strategies/{id}/barsource` respond on the merged tree.
- Import, tick start, and the plus-card UI still behave as in [ARCHITECTURE.md](ARCHITECTURE.md).
- `dotnet test AlgoTrader.slnx` and `npm run build` pass, including `FunctionalFixTests` from #11 and `TickLiveTests` / `StrategyImportApiTests` from this branch.

Risk: `SampleStrategyCatalog` and `ServerHost` were edited on both sides. A naive take of one side drops either imported-study backtests or the bar-source API.

## 2. Real Fubon test-environment login and order methods

`FubonTradingGateway.InvokeTrading` finds `PlaceOrder`/`SendOrder`, `CancelOrder`/`Cancel`, and `AmendOrder`/`ModifyOrder` by reflection and then returns without calling them. `FubonReflectionTickFeed` guesses subscribe names and is not the `IMarketDataFeed` given to `TickLiveRunner`.

Acceptance:

- Kevin supplies the SDK 2.5.0 signatures. The gateway calls the real place and cancel on a test login and records the broker order id.
- A test double still covers the unlinked path (`Fubon SDK is not linked.`). No test loads a production account.
- `LiveTrading:Enabled`, `Environment=Test`, and `confirmLive` still all have to be true. The UI checkbox **我確認這是富邦測試環境委託** stays mandatory.
- `FubonSdkCandleSource` can fetch one historical minute series and the test compares it with `BuildTaiwanIndexOneMinute` only as a shape check (end-labeled, UTC+8), not as equal prices.

Risk: wrong argument order on the reflected call sends a real test order. Keep the first call behind an explicit test-account config and the existing gate. Do not add a production environment value that `AllowBrokerOrders` accepts.

## 3. Real tick feed wired into the tick runner

`DependencyInjection` registers `FubonReflectionTickFeed` and then binds `IMarketDataFeed` to `ReplayMarketDataFeed` only.

Acceptance:

- Paper and `replay=sample` keep using `ReplayMarketDataFeed`.
- Live mode, after the gate opens and the SDK is linked, subscribes with the confirmed method and pushes `Tick` values into `TickLiveRunner.OnTick`.
- A serial gap still sets `MarketFeedHealth.Gap`. Disconnect does not invent prints.
- `PublishReflected` stays the normalization point so tests do not need the DLL.

Risk: the runner currently assumes one feed instance. Switching implementations per request needs a factory, or live mode will keep replaying the sample while the UI says **富邦測試**.

## 4. One position shared by the tick runner and the Phase 3 coordinator

`TickLiveRunner` / `FubonVenue` and `LiveTradingCoordinator` / `InMemoryOrderExecutionService` both track positions. The chart starts only the tick runner. `PaperFillBridgeService` still publishes `live` snapshots for the older path.

Acceptance:

- A paper fill on the tick runner is visible to `GET /api/live/status` and to `GET /api/live/tick/status` as the same side and quantity.
- Kill flattens that single position once.
- An audit line names which path submitted the order.

Risk: PL2CS `LiveSession` also keeps a theoretical position (pin `8161af8` applies broker fills there). Flattening the venue without telling the session recreates the warmup bug. Send `fill` to the pine bridge and the PL2CS fill callback on every venue fill.

## 5. Re-pin PL2CS after PR #9 merges

The gitlink is `8161af8` on `cursor/broker-fill-position-f7da`. [PL2CS #9](https://github.com/KevinC1203/PL2CS/pull/9) is open.

Acceptance:

- After #9 is on PL2CS `main`, `external/PL2CS` points at that `main` SHA.
- `Pl2csIntegrationTests` and a paper tick test still show a fill updating strategy position.
- `docs/pl2cs.md` names the new pin and drops the "re-pin after #9" warning.

Risk: `main` of PL2CS may have moved. Re-run the AlgoTrader suite. Do not copy the submodule's `docs/architecture.md` over AlgoTrader's docs. The MultiCharts notes here are `docs/multicharts-model.md`.

## 6. Persistence beyond the sample catalog

Imported strategies and live settings live in process memory plus `data/live-settings` and `data/live-audit.log`. A server restart drops the imported catalog (`SampleStrategyCatalog` is in-memory). SQLite is the default bar store; `Storage:Provider=DuckDb` is optional.

Acceptance:

- An imported study survives a process restart and still appears in `GET /api/strategies` with the same id, source, and last report.
- Settings and the audit file already survive; add a test that reloads them from a temp directory.
- Restarting does not resume a running runner.

Risk: the catalog is also the golden-fixture source. Persist only `status=Imported` rows so the embedded MultiCharts windows are not duplicated.

## 7. More than one strategy, still paper

`TickLiveRunner` is a single singleton. Starting a second strategy stops the first (`StartAsync` calls `StopAsync`).

Acceptance:

- Two paper runners can be armed on different symbols, or the API returns a documented 409 that names the running strategy id. Pick one and test it. Today's code does the stop-then-start behavior; a silent stop is the bug to remove.
- Risk limits stay per runner. A shared daily-loss number is explicit if it is process-wide.

Risk: `LiveTradingGate` is one kill switch. Document whether kill stops every runner.

## 8. CI

Backend fails before compile while `PL2CS_READ_TOKEN` is empty. That is an Actions secret, not a code change. After Kevin adds it, the workflow already installs pine2py and runs `dotnet test AlgoTrader.slnx --configuration Release`.

Acceptance: the backend job on `cursor/live-tick-trading` gets past `Fetch private PL2CS submodule` and the test step is the thing that reports pass or fail.

## Fees the next broker work must keep

Do not replace these with guessed broker PDFs. They are the schedules in `CostSchedule`:

- TX futures (`TaiwanIndexFutures`): 40 TWD per side per lot, transaction tax `2e-5`.
- Stock futures (`StockFutures`): 25 TWD per side per lot, transaction tax `2e-5`.
- Tax base is fill price × point value × lots, charged per fill (`CostSchedule.Tax`).
- `CostSchedule.None` stays available for frictionless research and is what the paper tick venue uses when slippage is 0.

`Instrument.TaiwanIndexFutures` point value is 200 TWD and tick size is 1. A fill's currency profit has to use that point value. pine2py's `net_pnl` has no point-value flag; `Pine2PyHostedStrategy` currently stores the CLI number as `TradeRecord.Profit`. Reconciling that with the 200 TWD point value is open and unverified against a MultiCharts workbook.
