# PL2CS in AlgoTrader

PowerLanguage studies compile with [PL2CS](https://github.com/KevinC1203/PL2CS) and backtest on its engine. The MultiCharts function library stays in that repository. This repo does not copy it.

## Pin

| | |
| --- | --- |
| Repository | `https://github.com/KevinC1203/PL2CS.git` (private) |
| Submodule path | `external/PL2CS` |
| Branch tracked | `cursor/broker-fill-position-f7da` |
| Commit | `f3f35a94c9762126b2248ca5df83ebd712876dfa` on that branch |

This pin is broker-fill work on a feature branch, not PL2CS `main` (rewritten `main` is `43d60cc` and does not include this commit yet). After that work merges to PL2CS `main`, move this submodule to the merge commit on `main`.

`AlgoTrader.Infrastructure` project-references `external/PL2CS/src/PL2CS.Runtime/PL2CS.Runtime.csproj`. That project references `PL2CS.Core`. Both projects are also in `AlgoTrader.slnx`, so a Release build of the solution compiles them as Release. A project reference that is not in the solution is built as Debug. The Roslyn compiler and the 522-function runtime come in with the reference.

## What the adapter does

`PowerLanguage:Engine` in `appsettings.json` (or `PowerLanguage__Engine`) chooses the compiler:

| Value | Compiler | Backtest |
| --- | --- | --- |
| `Pl2cs` (default) | `Pl2csPowerLanguageCompiler` | PL2CS `BacktestEngine.Run` when the strategy is the hosted wrapper |
| `Legacy` | the Batch-1 interpreter | AlgoTrader's bar-close `BacktestEngine` |

`Pl2csPowerLanguageCompiler` implements `IPowerLanguageCompiler`. It returns a `Pl2csHostedStrategy`. `IBacktestEngine` is `Pl2csBacktestEngine`: a hosted strategy is converted and run on PL2CS; other native `IStrategy` implementations still use the bar-close engine. The optimizer calls the same `IBacktestEngine`, so input grids still apply.

Conversion into PL2CS:

- Data1 and Data2 bars become PL2CS bars. The wall clock is the bar timestamp without its offset; results are stamped with Data1's offset (UTC+8 for the TX exports).
- Symbol, tick size, and point value come from the Data1 instrument. Tick 1 uses price scale 1 and min move 1. Any other tick uses price scale 100 and min move `tick * 100` (TE 0.05 → min move 5).
- `BacktestConfig.CommissionPerContractPerSide` is `Instrument.CommissionPerFill`. PL2CS deducts that amount twice on a closed trade (once per fill) and does not multiply by quantity. One-lot studies match AlgoTrader's per-contract commission. The reported profit is recomputed as gross minus `commission * quantity * 2`, so a multi-lot report follows `BacktestConfig`.
- `BacktestConfig.MaxEntriesPerDirection` is copied.
- `MinBarsBack` is 50, the MultiCharts signal default, unless a test sets `Pl2csHostedStrategy.SpecifiedMaxBarsBack` for studies that declare a larger workbook value not present in the `.el` text.
- PL2CS at this commit has no slippage or transaction-tax field. Fill prices stay the engine's prices. The mapper subtracts `SlippagePoints * point value * quantity * 2` and `TransactionTaxRate * point value * quantity * (entry + exit)` from the reported profit. Slippage does not change which orders fill.
- Data3 and later throw. `OnBarClose` opens a `LiveSession` (`Mode=BarClose`, `StopMode=Local`, timezone `Asia/Taipei` when the bar offset is UTC+8) and submits each `OrderIntent` on the strategy context. Paper trading and `SimulatedExecutionVenue` work those intents. `RecordPaperFill` stores a fill on the session and does not change the theoretical position. Nothing in this path calls Fubon.

`input:` / `inputs:` values are listed on `PowerLanguageCompilation.Inputs`. `CreateWithInputs` writes each override onto the PL2CS variable's initial value before the engine reloads it. Names that are not inputs are ignored.

Closed trades, signals, fills, equity, win rate, and drawdown are `BacktestReport` / `TradeRecord`, so the existing report UI and optimizer keep reading the same types.

## Checkout

The submodule is private. `git submodule update` needs a credential that can read `KevinC1203/PL2CS`. On Windows, Git Credential Manager prompts on the first fetch. A fine-grained PAT with **Contents: Read** on that repository is enough.

From your clone root, after this branch is on `origin`:

```bat
cd <path-to>\Algo_Trader
git fetch origin
git checkout cursor/pl2cs-integration
git submodule update --init external/PL2CS
```

`git submodule update` checks out the gitlink in the parent commit (currently `f3f35a94c9762126b2248ca5df83ebd712876dfa`). Confirm with:

```bat
git -C external\PL2CS rev-parse HEAD
```

A later pull of this branch does not move the submodule until the parent commit changes the gitlink. After pulling a commit that does:

```bat
git pull origin cursor/pl2cs-integration
git submodule update --init external/PL2CS
```

## CI

`.github/workflows/ci.yml` checks out Algo_Trader with the default `GITHUB_TOKEN`, then fetches `external/PL2CS` and `external/pine2py`. Add one repository secret named `PL2CS_READ_TOKEN`: a fine-grained PAT with Contents: Read on both `KevinC1203/PL2CS` and `KevinC1203/pine2py`. The workflow uses that token for both submodules, then `pip install -e external/pine2py`. It fails with that name in the log when the secret is missing. The token is not printed.

The frontend job does not need the submodule.

## Bump PL2CS

From your clone root, with the submodule already initialized:

```bat
cd external\PL2CS
git fetch origin
git checkout <new-commit>
cd ..\..
git add external/PL2CS
git commit -m "Bump PL2CS to <new-commit>"
```

Then update the commit in this file. Do not copy `src/PL2CS.Runtime/Lib/Generated` or any other MultiCharts function source into Algo_Trader. If the PL2CS public surface changes (`BacktestEngine.Run`, `Instrument`, `NumVar`), update `Pl2csHostedStrategy` and `Pl2csReportMapper` in the same commit.

To point the submodule at the latest `main` instead of a reviewed commit:

```bat
cd external\PL2CS
git fetch origin
git checkout origin/main
cd ..\..
git add external/PL2CS
```

Prefer a full commit SHA in the gitlink. `main` moves.
