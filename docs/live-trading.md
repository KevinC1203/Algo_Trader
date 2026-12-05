# Tick-driven live trading

Strategies can run on every trade print. Bar close stays available as `trigger=bar`. Live broker orders are off until three switches agree. Tests and CI never open a Fubon socket.

## Config

`appsettings.json`:

```json
"LiveTrading": {
  "Enabled": false,
  "Environment": "Test",
  "EnforceTradingHours": true,
  "StaleTickSeconds": 30,
  "Account": ""
}
```

| Key | Meaning |
| --- | --- |
| `Enabled` | Master switch. `false` rejects every broker place and cancel |
| `Environment` | Must be `Test`. Any other value rejects broker orders |
| `EnforceTradingHours` | Taiwan index futures day 08:45–13:45 and night 15:00–05:00, `Asia/Taipei` |
| `Account` | Account string passed to the reflected `PlaceOrder` |
| `PowerLanguage:Engine` | `Pl2cs` so tick mode can host a PL2CS `LiveSession` |

The chart desk tab 即時交易設定 stores per-strategy order size, session, risk limits, flatten-on-kill, and the replay source. Saving is rejected while that strategy is running. The UI cannot turn off `LiveTrading:Enabled` or change `Environment`. Live mode still needs the confirmation checkbox. Paper and replay modes play the bundled TX day session or a CSV (`time,price,size[,bid,ask]`, offset defaults to UTC+8) without a Fubon login.

The UI also requires the checkbox “我確認這是富邦測試環境委託” before `mode=live` can start.

## What runs

| Piece | Role |
| --- | --- |
| `IMarketDataFeed` | `ReplayMarketDataFeed` for paper and tests. `FubonReflectionTickFeed` looks for `SubscribeTrades`, `SubscribeTrade`, `AddTradeHandler`, or `Subscribe` on `FubonNeo.Sdk.FubonSDK` |
| `TickLiveRunner` | One tick at a time. PowerLanguage uses `LiveSession.OnTick` after `Warmup`. Pine starts `tools/pine_live_bridge.py`, which speaks `schemas/live-interface.v1.json` as JSON lines |
| `FubonVenue` | `IExecutionVenue`. Paper mode keeps a local position. Live mode calls `IFubonTradingClient` only after the gate opens |
| `PreTradeRiskGuard` | Max order qty, max position, daily loss, fat-finger ticks, orders per minute |
| Duplicate guard | Same signal, side, qty, and price inside one second is rejected |
| `POST /api/live/tick/start` | Paper or replay. `replay=sample` plays the embedded TX day. `csv` is a tick file. `paceMs` spaces prints |
| `POST /api/live/kill` | Cancels working orders, stops the pine bridge, and flattens when `FlattenOnKill` is on. Live flatten still passes the risk guard |
| `GET` / `PUT /api/live/settings/{id}` | Per-strategy settings. A running strategy returns 409 |
| Audit log | `GET /api/live/audit` keeps up to `AuditCapacity` (default 2000) and appends `data/live-audit.log`. In-sync reconcile lines are not written. Repeated out-of-hours rejects collapse to one line plus a count |
| SignalR | `tick-live` on `/hubs/live` |

Ticks are domain `Tick` values: symbol, `DateTimeOffset` at UTC+8 for the Taipei session, price, size, optional bid/ask, optional serial. A serial jump marks the feed `Gap`. The reflection feed does not invent a socket when the SDK type is missing.

## Fubon test environment

1. Install the SDK with `scripts/install-fubon-sdk.ps1` and set `FubonNeo:Mode` to `Live` plus the test login variables. Do not commit those secrets.
2. Set `LiveTrading:Enabled` to `true`, `LiveTrading:Environment` to `Test`, and `LiveTrading:Account` to the futures test account.
3. Start the server and the web UI. Open a strategy, then the 即時交易設定 tab. Leave mode on 模擬, replay on 內建 TX 日盤, and press 啟動. The status line shows ticks, the paper position, and fills. A paced replay (`重播間隔`) updates about once a second.
4. Switch mode to Fubon test, check the confirmation box, and start again. The first place/cancel still goes through reflection. `FubonTradingGateway` returns “Awaiting Kevin to verify PlaceOrder” until a logged-in SDK instance exposes `PlaceOrder` or `SendOrder`. No production environment is accepted.
5. Hit Kill switch. Working orders are cancelled and the runner stops.

`dotnet test` uses `RecordingGateway` and `ReplayMarketDataFeed`. Those doubles do not load `FubonNeo.dll`.

## APIs that still need a real login

The feed looks for the four subscribe names above and does not call them without a live SDK instance. Trade-callback argument shapes (price, volume, bid, ask, serial) are normalized by `PublishReflected` once Kevin confirms the 2.5.0 event signature. Order payloads use the existing `FubonOrderMapper` (ROD/IOC/FOK, market/limit/stop, day/night) and are not sent until `PlaceOrder`/`SendOrder` exists on a test login.
