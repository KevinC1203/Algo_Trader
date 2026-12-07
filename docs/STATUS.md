# Status

Snapshot date: 2026-12-07. Branch documented: `cursor/live-tick-trading` at `b33363d` (documentation commit follows). Remote: `https://github.com/KevinC1203/Algo_Trader`.

## Merged into `origin/main`

`origin/main` is `b2f834b` (2026-12-05), `Merge pull request #12 from KevinC1203/cursor/pl2cs-integration`.

| PR | Branch | Merged | What landed |
| --- | --- | --- | --- |
| #2 | `cursor/phase0-solid-skeleton-1ee1` | 2026-11-27 | Phase 0 projects, `IStrategy`, bar-close engine, server, WebView2 stub, chart shell |
| #3 | `cursor/phase0-phase1-data-layer-f90f` | 2026-11-29 | Architecture rules, sample bars, aggregation, storage, download planner |
| #4 | `cursor/phase2-backtest-optimization-f90f` | 2026-11-29 | `EventBacktestEngine`, grid optimizer, walk-forward, portfolio report |
| #6 | `cursor/research-controls-f90f` | 2026-11-29 | Chart-side backtest and optimization controls |
| #7 | `cursor/fubon-login-ui-f90f` | 2026-11-29 | Fubon password and API-key login screen |
| #8 | `cursor/phase3-live-execution-f90f` | 2026-11-29 | `LiveTradingCoordinator`, risk guard, `FubonOrderMapper`, reflection gateway |
| #9 | `cursor/phase4-live-strategy-runtime-f90f` | 2026-11-29 | `LiveMarketStreamService`, `LiveStrategyRunner` |
| #10 | `cursor/phase5-broker-bridge-f90f` | 2026-11-29 | Paper fill bridge, Telegram HTTP when configured, Fubon SDK install scripts |
| #11 | `cursor/functional-test-fixes-7563` | 2026-12-02 | Squashed on main as `19990bf`. Bar-source upload, import/API/test fixes. Adds `BarSourceEndpoints` |
| #12 | `cursor/pl2cs-integration` | 2026-12-05 | PL2CS compiler + `LiveSession` host, pine2py submodule |

There is no PR #5 in `gh pr list --state all`.

Every `cursor/phase*` and `cursor/fubon-login-ui-f90f` and `cursor/research-controls-f90f` remote branch is **0 commits ahead of `main`** and only behind it. They are already contained in `main`. Do not open new work from them.

`cursor/functional-test-fixes-7563` is 1 commit ahead of `main` and 6 behind. That extra commit is the pre-squash tip. The merge on `main` is a different SHA (`19990bf`). Treat the branch as merged. Whether the squash is byte-identical to the branch tip was not re-diffed for this note.

`cursor/pl2cs-integration` (`aa39247`) is an ancestor of `main` via the #12 merge commit. It does not contain the #11 squash. `main` does.

## Pending

| PR | Repo | Base | State on 2026-12-07 |
| --- | --- | --- | --- |
| [AlgoTrader #13](https://github.com/KevinC1203/Algo_Trader/pull/13) | Algo_Trader | `main` | OPEN. Head `cursor/live-tick-trading`. GitHub `mergeable=CONFLICTING`, `mergeStateStatus=DIRTY` |
| [PL2CS #9](https://github.com/KevinC1203/PL2CS/pull/9) | PL2CS | `main` | OPEN. Head `cursor/broker-fill-position-f7da`. Not merged |

#13's six commits, all on top of `aa39247`:

| SHA | Subject |
| --- | --- |
| `0ec5c7e` | Tick-driven paper trading and the gated Fubon test path |
| `46e55b6` | Paper replay, chart live settings |
| `fb7c69a` | Paper round-trips, Pine studies use their saved source |
| `05e4145` | First import dock (later removed) |
| `9360a2e` | Plus-card import dialog, 1-minute sample backtest, **無交易**, Pine label |
| `b33363d` | Pine warmup flattens theoretical position; start returns 400 when not running |

`git rev-list --count` on 2026-12-07: this branch is **6 ahead and 3 behind** `origin/main`. The three commits on `main` that are not in the branch:

- `c6c3864` Merge PR #10
- `19990bf` PR #11 squash
- `b2f834b` Merge PR #12

A content merge against `main` conflicts in these paths (`git merge-tree` "changed in both"):

- `README.md`
- `src/AlgoTrader.Infrastructure/DependencyInjection.cs`
- `src/AlgoTrader.Infrastructure/SampleData/SampleStrategyCatalog.cs`
- `src/AlgoTrader.Server/ServerHost.cs`
- `src/AlgoTrader.Server/appsettings.json`
- `src/web/src/App.tsx`
- `src/web/src/api.ts`
- `src/web/src/styles.css`

#11 files that merge as additions, and are **absent on this branch**, include `BarSourceEndpoints.cs`, `BacktestBarLibrary.cs`, `BarSourceLoader.cs`, `ProductInfo.cs`, `FunctionalFixTests.cs`. Their routes (`POST /api/barsources`, `POST /api/barsources/path`, `PUT /api/strategies/{id}/barsource`) exist on `main` only.

## Submodules

| Path | Pin on this branch | Where it points | Working tree |
| --- | --- | --- | --- |
| `external/PL2CS` | `8161af8ab4d834a6357541b8341716d842c8aece` | `cursor/broker-fill-position-f7da`, PR #9, not `main` | Empty until `submodule update`. Pin checked with `git ls-tree` |
| `external/pine2py` | `6a55a2abae60a6790a54e828305ff2d534afeffc` | `main` of pine2py as of 2026-12-04, per `docs/pine2py.md` | Empty until init. `schemas/live-interface.v1.json` confirmed via the GitHub API at this SHA |

Both URLs are private. CI secret `PL2CS_READ_TOKEN` (Contents: Read on both repos) is unset, so the backend job fails in the submodule step and never compiles. The frontend job does not need the submodules and has been green.

## Done on this branch, by area

Phase 0–5 and the PL2CS host are on `main` and are also in this branch's ancestry except the #11 delta described above.

Tick trading added here, and covered by tests in `TickLiveTests`, `LiveSettingsTests`, and `StrategyImportApiTests`:

- Paper replay of the bundled TX day or a CSV. Pace 0 finishes inside `StartAsync`.
- PL2CS tick and bar-close evaluation, with warmup applied through `WarmupBars`.
- Pine evaluation through `tools/pine_live_bridge.py`, including warmup that does not leave the host flat while the engine is short.
- Risk, duplicate window, trading-hours filter, kill plus optional flatten, audit log.
- Live orders gated by `LiveTrading:Enabled`, `Environment=Test`, and `confirmLive`. The gateway still does not call the SDK.
- Per-strategy settings API. 409 while that strategy is running.
- Import and delete API. Chart sidebar plus card and modal. Three desk tabs: **策略描述**, **回測報表**, **即時交易設定**.
- Imported backtests use the 1-minute sample (or an aggregate of it). Empty reports render **無交易**. Pine cards are labeled Pine.

`dotnet test AlgoTrader.slnx` on `b33363d` (2026-12-05): **132 passed**, 0 failed. `npm run build` succeeded the same day. This documentation commit did not re-run them.

## Manual UI checks

These are session notes from the tick-trading work. They are not a checked-in script, so they are unverified against a log file in the repo.

Rounds 1–3 were manual browser passes while the desk, import flow, and paper replay were built. Defects found there were fixed on this branch before `9360a2e`.

Round 4, as recorded for this handoff: the pass completed except for defects fixed immediately afterward in `9360a2e` (imported studies were backtested on the 5-minute file while the card said 1 min; a report with no trades rendered nothing; imported Pine was labeled PowerLanguage) and `b33363d` (Pine `rsi_strategy` placed no paper orders after the default 60-bar warmup; a missing or invalid study returned HTTP 200 and the UI showed **模擬已啟動。**).

Round 5 has not been run.

A later manual check on 2026-12-05, against a locally rebuilt server, confirmed the plus card, the import dialog, a Pine card labeled Pine on **策略描述**, **無交易** for a study that never enters, delete confirmation, and a failed **啟動** showing `detail` instead of **模擬已啟動。** That check is also a session note, not a stored artifact.

## Known gaps

- No real Fubon socket, login proof, or order acknowledgement. Reflection method names are unverified against SDK 2.5.0.
- `FubonReflectionTickFeed` is not the `IMarketDataFeed` implementation `TickLiveRunner` receives.
- `FubonTradingGateway` never invokes a resolved SDK method.
- PR #13 conflicts with `main`. #11's bar-source library is missing here.
- Two live stacks (coordinator/runner versus tick runner) do not share a position.
- Settings, audit, and bars are local files or SQLite. Nothing is a multi-user store.
- One tick runner at a time. One chart symbol stream.
- CI backend stays red until the secret exists.
- `docs/pine2py.md` lags the bridge. Prefer this file and `docs/live-trading.md`.

## What Kevin has to do

1. Provide the real Fubon Neo SDK 2.5.0 signatures for tick subscribe and for futures place, cancel, and amend. `FubonReflectionTickFeed.SubscribeNames` and `FubonTradingGateway.InvokeTrading` currently guess `SubscribeTrades` / `SubscribeTrade` / `AddTradeHandler` / `Subscribe` and `PlaceOrder` / `SendOrder`, `CancelOrder` / `Cancel`, `AmendOrder` / `ModifyOrder`. They do not call those methods.
2. Add the Actions secret `PL2CS_READ_TOKEN` (fine-grained PAT, Contents: Read on `KevinC1203/PL2CS` and `KevinC1203/pine2py`).
3. Merge PL2CS #9, then re-pin `external/PL2CS` to that repo's `main`. Until then stay on `8161af8`.
4. Reconcile #13 with `main` (the eight conflict paths plus the #11 additions), then merge #13. #12 is already on `main`; it does not need another merge.
5. Reconcile any local work that still sits only on `cursor/functional-test-fixes-7563` if the squash dropped something. The other agent branches listed above are already in `main`.
