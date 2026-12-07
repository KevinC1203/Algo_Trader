# AlgoTrader

Windows 優先的台指期量化交易平台。領域模型、策略埠與回測引擎在這個 repo；券商走富邦 Neo 2.5.0；圖表是 React + [OpenAlgo Charts](https://marketcalls.github.io/openalgo-charts/) 2.7.5，包在 Windows WebView2 裡。Linux 上 Desktop 專案會編成 stub，伺服器與測試仍可跑。

預設設定指向富邦**正式環境（真單）**：`LiveTrading:Enabled=true`、`LiveTrading:Environment=Production`、`FubonNeo:Mode=Live`。紙上重播仍可在 UI 選「模擬／重播」；真單仍需 UI 確認與帳密／憑證。

## 現在能做什麼

- 側欄列出內建 **EMA Cross + ATR Trail**（PowerLanguage）與你匯入的 Pine / PowerLanguage。底部「+」卡片開置中對話框匯入。
- 圖表旁三個分頁：**策略描述**、**回測報表**、**即時交易設定**。
- 預設回測使用內建 TX 日盤一分 K（2024-10-29 08:46–13:45，台北時間）；在策略描述選 bar source 後，下次回測改用該資料。
- 即時交易設定可對樣本日或 CSV 做逐筆重播。PowerLanguage 走 PL2CS `LiveSession`，Pine 走 `tools/pine_live_bridge.py`。
- 登入畫面可選 **Continue offline**：圖表與紙上重播不需要富邦帳號。

| | 回測 | 紙上交易 | 富邦委託（測試或正式，依伺服器設定） |
| --- | --- | --- | --- |
| 原生 C# `IStrategy` | 收盤 bar 引擎 | 紙上倉位 | 閘門全開才送到 `FutOpt.PlaceOrder` |
| PowerLanguage（PL2CS） | PL2CS 引擎 → `BacktestReport` | 逐筆或收盤 `LiveSession` | 同上。預設關閉 |
| Pine（pine2py） | `pine2py backtest`（有 CLI 時） | JSON-lines bridge，每個 tick 評估 | 同上。bridge 本身不下單 |

## 安全閘門

紙上與重播是預設路徑。這個行程不要對實盤下單。

富邦 SDK 與委託閘門：

1. `LiveTrading:Enabled` 為 `true`（預設 `true`）
2. `LiveTrading:Environment` 為 **`Production`**（正式，預設）或 **`Test`**（測試；此時還須 `FubonNeo:TestWebSocketUrl=wss://neoapitest.fbs.com.tw/TASP/XCPXWS`）
3. UI 勾選確認（正式：**我確認要在正式環境送出真實委託**；測試：測試環境文案），請求帶 `confirmLive`
4. Kill switch、交易時段、stale tick、稽核日誌、風控上限等仍生效

**Production** 使用 SDK 2.5.0 的**無參數建構式** `new FubonSDK()`（官方正式端點，不需自訂 URL）。**Test** 使用測試 socket 建構式。停損單在進 SDK 前被拒。改單不送。憑證、密碼、Telegram token 不要 commit；本機用登入 UI 或 `FubonNeo__PersonalId`、`FubonNeo__Password`、`FubonNeo__CertificatePath`、`FubonNeo__ApiKey` 等環境變數。

**改回測試環境（建議本機開發）**：`appsettings.Development.json` 或環境變數設 `LiveTrading__Environment=Test`、`FubonNeo__TestWebSocketUrl=wss://neoapitest.fbs.com.tw/TASP/XCPXWS`，並可設 `LiveTrading__Enabled=false` 完全關閉委託。

安裝 SDK 與測試登入步驟見 [docs/fubon-sdk-setup.md](docs/fubon-sdk-setup.md)。逐筆執行細節見 [docs/live-trading.md](docs/live-trading.md)。

## 內建策略範例（PowerLanguage）

預設策略 id：`ema-trail-cross`。啟動時由 PL2CS 編譯嵌入資源 `src/AlgoTrader.Infrastructure/SampleData/ema-trail-cross.el`，掛在 `SampleStrategyCatalog` 唯一內建卡片上。

```
Inputs:
    FastLen(9),
    SlowLen(21),
    ATRLen(14),
    TrailMult(2.0);

Variables:
    fastMA(0),
    slowMA(0),
    atrVal(0),
    trailStop(0);

fastMA = XAverage(Close, FastLen);
slowMA = XAverage(Close, SlowLen);
atrVal = AvgTrueRange(ATRLen); { SIMPLE average of TrueRange -- not Wilder }

If fastMA Crosses Over slowMA Then
    Buy ("EMA Cross") Next Bar at Market;

If fastMA Crosses Under slowMA Then
    Sell ("EMA Exit") Next Bar at Market;

If MarketPosition = 1 Then Begin
    trailStop = Highest(High, 10) - TrailMult * atrVal;
    Sell ("Trail") Next Bar at trailStop Stop;
End;
```

PL2CS 的 `AvgTrueRange` 走 `Average(TrueRange, Len)`（簡單平均，非 Wilder）。長倉進出；`Sell` 為出場。

## 目錄

```
src/AlgoTrader.Domain            商品、K 線、委託、成交、時段。不參考方案內其他專案
src/AlgoTrader.Application       埠、收盤回測、研究、風控。只參考 Domain
src/AlgoTrader.Infrastructure    富邦反射、PL2CS / pine2py、樣本、SQLite / DuckDB
src/AlgoTrader.Server            REST + SignalR，http://127.0.0.1:5188
src/AlgoTrader.Desktop           WebView2（Windows）。Linux 為 stub
src/web                          React + Vite。開發伺服器 :5173，代理 /api 與 /hubs
tests/AlgoTrader.Tests           xUnit
external/PL2CS                   私有 submodule：PowerLanguage 編譯與 LiveSession
external/pine2py                 私有 submodule：Pine 編譯與 live runtime
tools/pine_live_bridge.py        Pine JSON-lines 宿主。不連券商
```

富邦 SDK 型別只能出現在 `src/AlgoTrader.Infrastructure/FubonNeo`。`ArchitectureRulesTests` 會擋其他專案引用。

## 環境

- .NET SDK 10（`global.json` pin `10.0.100`，同一 feature band 可 roll-forward）
- Node.js 22（`src/web`）
- Python 3，以及 `pine2py` 在 `PATH` 上（`python -m pip install -e external/pine2py`），否則 Pine 測試與 live bridge 會失敗
- 私有 submodule 需要能讀 `KevinC1203/PL2CS` 與 `KevinC1203/pine2py` 的 token

## 建置與測試

```bash
git submodule update --init -- external/PL2CS external/pine2py
dotnet test AlgoTrader.slnx
cd src/web && npm ci && npm run build
```

CI 的 backend job 需要 Actions secret `PL2CS_READ_TOKEN`（Contents: Read 於兩個 submodule repo）。frontend job 不需要 submodule。

## 執行

紙上即可，不要指向有資金的帳戶：

```bash
dotnet run --project src/AlgoTrader.Server --urls http://127.0.0.1:5188
cd src/web && npm run dev -- --host 127.0.0.1 --port 5173
```

登入畫面選 **Continue offline** 後即可看圖與重播。寬度低於 800px 時版面改直向，並送 `X-AlgoTrader-Access: read-only`（隱藏回測）。伺服器強制唯讀：`Monitoring:ForceReadOnly`。

**Windows Desktop（WebView2）**

需安裝 **Node.js 22+**（`npm` 在 PATH）。建置 `AlgoTrader.Desktop` 時會自動在 `src/web` 執行 `npm ci`（若缺少 `node_modules`）與 `npm run build`，並把 `dist` 複製到輸出目錄的 `wwwroot`（`ResolveDist` 會讀 `AppContext.BaseDirectory/wwwroot`）。

```powershell
git submodule update --init -- external/PL2CS external/pine2py
dotnet run --project src/AlgoTrader.Desktop --urls http://127.0.0.1:5188
```

發佈：`dotnet publish src/AlgoTrader.Desktop -c Release -r win-x64 --self-contained false`（同樣會打包 UI 到 publish 的 `wwwroot`）。

略過前端建置（CI／無 Node）：`-p:SkipFrontendBuild=true`。若尚未打包 UI，WebView2 會看到說明頁 HTML，而非 JSON。

開發時仍可分開跑：`dotnet run --project src/AlgoTrader.Server` + `cd src/web && npm run dev`（5173 代理到 5188）。

## 圖表與策略

側欄選策略會載入序列與進出場標記。匯入支援 `.txt` / `.el` / `.pine`（或貼上原始碼）。檔名與內建 id 衝突時會存成 `{id}-import`。只能刪 `Imported` 卡片，內建回 400。

回測資料：

- `GET` / `POST /api/barsources`（multipart 檔 + `interval` 分鐘）
- `POST /api/barsources/path`（檔或資料夾）
- `PUT /api/strategies/{id}/barsource`

`ALGOTRADER_MC_SAMPLES` 或 `BarSources:Directory` 指向 MultiCharts 匯出目錄時，伺服器會註冊中性 id 的樣本 bundle（`mc-sample-5min`、`mc-sample-14min`、`mc-sample-14-56min` 等）。內建策略圖仍用嵌入的一分 K 日盤。

報表同時給 `closedTradeNet`、`openPositionProfit`、`netIncludingOpen`。空成交顯示 **無交易**。Pine 匯入卡片標 Pine。

即時交易設定存在 `GET` / `PUT /api/live/settings/{id}`。執行中改設定回 409。`POST /api/live/tick/start` 在 runner 沒跑起來時回 400 與 `detail`，畫面要顯示該訊息，不要顯示「模擬已啟動。」

## 資料慣例

- 一分 K 收盤標記。08:45–08:46 這根時間戳是 08:46。
- 圖表時間 K 經 `BarAggregator.AggregateSessionMinutes` 與 `TradingSession.TaiwanIndexFutures`（日盤 08:45–13:45、夜盤 15:00–05:00，UTC+8）。
- 價格是 `double`。停損與限價對齊 tick。TX tick = 1，每點 200 TWD。
- 研究成本預設：台指期單邊 40 TWD + 交易稅 `2e-5`；股票期貨單邊 25 TWD。紙上逐筆場館在 slippage 為 0 時用 `CostSchedule.None`。
- `BacktestEngine` 是原本的收盤路徑，不要指向富邦 SDK。`PowerLanguage:Engine=Pl2cs` 是預設。

MultiCharts 語意（`MaxBarsBack`、`this bar on close`、當日 `HighD` / `LowD`）寫在 [docs/multicharts-model.md](docs/multicharts-model.md)。

## 文件

| 文件 | 內容 |
| --- | --- |
| [AGENTS.md](AGENTS.md) | 給接續開發的 agent：層級、閘門、易踩的慣例 |
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | 層級、引擎、tick pipeline |
| [docs/live-trading.md](docs/live-trading.md) | 逐筆執行、設定鍵、Kill switch |
| [docs/fubon-sdk-setup.md](docs/fubon-sdk-setup.md) | 安裝 nupkg、測試登入、環境變數 |
| [docs/pl2cs.md](docs/pl2cs.md) | PowerLanguage / PL2CS |
| [docs/pine2py.md](docs/pine2py.md) | Pine 編譯與 IR（tick runner 已接 `pine_live_bridge.py`） |
| [docs/STATUS.md](docs/STATUS.md) | 目前狀態摘要 |
| [docs/ROADMAP.md](docs/ROADMAP.md) | 下一件要做的事 |

## 還沒接上的部分

- 真實測試帳登入、成交回報、取消，必須在有 Fubon Neo 2.5.0 nupkg 的機器上驗證。
- 逐筆 runner 的 `IMarketDataFeed` 仍是樣本重播，尚未改接富邦成交 websocket。
- Tick runner 與舊的 Phase 3 coordinator 各記一份倉位。