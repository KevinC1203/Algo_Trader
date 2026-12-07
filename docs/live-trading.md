# Tick-driven live trading

Strategies can run on every trade print. Bar close stays available as `trigger=bar`. Live broker orders stay behind config, environment validation, UI confirmation, and risk guards. Tests and CI never open a Fubon socket.

## Config

`appsettings.json` (defaults):

```json
"LiveTrading": {
  "Enabled": true,
  "Environment": "Production",
  "EnforceTradingHours": true,
  "StaleTickSeconds": 30,
  "Account": ""
},
"FubonNeo": {
  "Mode": "Live",
  "TestWebSocketUrl": ""
}
```

| Key | Meaning |
| --- | --- |
| `Enabled` | Master switch. `false` rejects every broker place/cancel and SDK call |
| `Environment` | `Production` (official SDK default via parameterless `FubonSDK()`) or `Test` (requires test socket URL below) |
| `FubonNeo:TestWebSocketUrl` | Required for `Environment=Test`: `wss://neoapitest.fbs.com.tw/TASP/XCPXWS` |
| `EnforceTradingHours` | Taiwan index futures day 08:45–13:45 and night 15:00–05:00, `Asia/Taipei` |
| `Account` | Account string passed to `FutOpt.PlaceOrder` |

`GET /api/live/trading-config` exposes the active environment for the UI badge (正式環境（真單） vs 測試環境).

The chart desk tab 即時交易設定 stores per-strategy order size, session, risk limits, flatten-on-kill, and the replay source. Saving is rejected while that strategy is running. The UI cannot turn off `LiveTrading:Enabled` or change `Environment`. Live mode still needs the confirmation checkbox (wording depends on Production vs Test). Paper and replay modes play the bundled TX day session or a CSV without a Fubon login.

## Switch back to Test (recommended for local dev)

User secrets or `appsettings.Development.json`:

```json
"LiveTrading": {
  "Enabled": false,
  "Environment": "Test"
},
"FubonNeo": {
  "Mode": "SampleData",
  "TestWebSocketUrl": "wss://neoapitest.fbs.com.tw/TASP/XCPXWS"
}
```

Or environment variables: `LiveTrading__Environment=Test`, `LiveTrading__Enabled=false`, `FubonNeo__TestWebSocketUrl=wss://neoapitest.fbs.com.tw/TASP/XCPXWS`.

## What runs

| Piece | Role |
| --- | --- |
| `IMarketDataFeed` | `ReplayMarketDataFeed` for paper and tests. `FubonReflectionTickFeed` calls `SubscribeFutureTrades` but is not bound to the tick runner by default |
| `TickLiveRunner` | One tick at a time. PowerLanguage uses `LiveSession.OnTick` after `Warmup`. Pine starts `tools/pine_live_bridge.py` |
| `FubonVenue` | `IExecutionVenue`. Paper keeps a local position. Live calls `IFubonTradingClient` after the gate opens |
| `PreTradeRiskGuard` | Max order qty, max position, daily loss, fat-finger ticks, orders per minute |
| `POST /api/live/kill` | Cancels working orders, stops the pine bridge, optional flatten |
| Audit log | `GET /api/live/audit` |

## Fubon login

1. Install the SDK (`scripts/install-fubon-sdk.ps1`). Set credentials via login UI or `FubonNeo__*` environment variables (never commit).
2. Production: log in with environment **Production** when `LiveTrading:Environment` is `Production`.
3. Test: set `TestWebSocketUrl`, `LiveTrading:Environment=Test`, log in with environment **Test**.
4. Start tick live with mode **live**, confirmation checked, and kill switch / hours guards understood.

`dotnet test` uses `RecordingGateway` and `ReplayMarketDataFeed`. Those doubles do not load `FubonNeo.dll`.