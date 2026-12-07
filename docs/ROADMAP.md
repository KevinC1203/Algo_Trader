# Roadmap

Prioritized from the 2026-12-07 snapshot in [STATUS.md](STATUS.md). Each item is unfinished. Acceptance criteria name files that exist today. Do not start these by placing real orders. Paper and the Fubon test environment stay behind `LiveTradingGate`.

## 1. Merge PR #13 onto `main`

`origin/main` is an ancestor of `cursor/live-tick-trading` (`01ea9f4`). The bar-source API from #11 and the tick runner from #13 are both on this branch.

Acceptance:

- Review and merge [PR #13](https://github.com/KevinC1203/Algo_Trader/pull/13).
- After merge, `POST /api/barsources`, tick start, and the plus-card UI still behave as in [ARCHITECTURE.md](ARCHITECTURE.md).

## 2. Verify Fubon test-environment login on a machine with the SDK

The documented 2.5.0 methods are wired behind `FubonSdkCallGate`. This machine has no nupkg and no test account, so reflection against the real DLL is unverified. `FubonReflectionTickFeed` is still not the `IMarketDataFeed` given to `TickLiveRunner`.

Acceptance:

- On a Windows box with Fubon Neo 2.5.0 and a test account, set the keys in [fubon-sdk-setup.md](fubon-sdk-setup.md), log in, subscribe to trades, place one limit, and cancel it.
- A test double still covers the unlinked and gated-off paths. No test loads a production account.
- `LiveTrading:Enabled`, `Environment=Test`, official `TestWebSocketUrl`, and `confirmLive` still all have to be true. The UI checkbox **我確認這是富邦測試環境委託** stays mandatory.
- `FubonSdkCandleSource` can fetch one historical minute series and the test compares it with `BuildTaiwanIndexOneMinute` only as a shape check (end-labeled, UTC+8), not as equal prices.

Risk: wrong argument order on the reflected call sends a real test order. Keep the first call behind the existing gate. Do not add a production environment value that `AllowBrokerOrders` accepts.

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
