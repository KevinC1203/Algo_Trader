# pine2py in AlgoTrader

Pine strategies are compiled by [pine2py](https://github.com/KevinC1203/pine2py). The Python package stays in that repository.

## Pin

| | |
| --- | --- |
| Repository | `https://github.com/KevinC1203/pine2py.git` (private) |
| Submodule path | `external/pine2py` |
| Commit | `6a55a2abae60a6790a54e828305ff2d534afeffc` (`6a55a2a` on `main`, 2026-12-04) |

That commit adds the shared live-trading interface v1. `schemas/live-interface.v1.json` is the same document PL2CS uses. IR stays `format: pine2py-ir`, `irVersion: 1`.

## CLI

`Pine2Py:Command` is the executable. The default is `pine2py`. A backtest also tries `python3 -m pine2py` and `python -m pine2py` when the configured command cannot start.

```bat
pine2py ir strategy.pine -o strategy.ir.json
pine2py backtest strategy.pine --data bars.csv --trades trades.csv --format flat
pine2py live-replay strategy.pine --data bars.csv --mode BarClose --stop-mode Local --stream
```

`Pine2PyScriptImporter` still asks for IR with `pine2py ir <file> -o <out>`. A document whose `irVersion` is present and is not 1 is rejected. A document that only says `format: pine2py-ir` is still accepted.

## What AlgoTrader runs

| Path | Behavior |
| --- | --- |
| Import `.pine` | IR import, then a `Pine2PyHostedStrategy` that keeps the source |
| Bar close / paper | The IR subset (`strategy.entry`, `strategy.close`, `ta.sma`) submits orders on `IStrategyContext`. The paper coordinator can work them. Fubon is not called |
| Backtest report | `pine2py backtest` writes a flat trades CSV. Rows become `TradeRecord`s on a `BacktestReport`. If the CLI is missing, the bar-close engine runs the IR subset instead |
| Live contract | `pine2py live-replay` prints JSON lines of the shared v1 intents (`kind: order`). AlgoTrader does not execute that Python session inside the live runner |

The backtest CLI's profit is pine2py's `net_pnl`. That command has no point-value flag, so the report uses the number the engine wrote.

## Setup

From `C:\Users\Kevin\Algo_Trader`, after the branch is checked out:

```bat
git submodule update --init external/PL2CS external/pine2py
py -3.12 -m venv .venv
.venv\Scripts\python -m pip install -e external\pine2py
.venv\Scripts\pine2py --version
```

Set `Pine2Py:Command` to the full path of that `pine2py.exe` if it is not on `PATH`.

CI installs the submodule with `python -m pip install -e external/pine2py` after fetching it with `PL2CS_READ_TOKEN`. One fine-grained PAT needs Contents: Read on both private repositories.

## Bump

```bat
cd external\pine2py
git fetch origin
git checkout <new-commit>
cd ..\..
git add external/pine2py
```

Then update the commit in this file.
