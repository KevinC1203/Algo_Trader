# Status

Snapshot: 2026-12-07（Asia/Taipei）。`main` 含逐筆紙上、PL2CS 預設引擎、富邦測試閘門與單一內建 PowerLanguage 策略 `ema-trail-cross`。

## Shipped

- 單一內建策略：`ema-trail-cross`（嵌入 `ema-trail-cross.el`，PL2CS 編譯，一分 K TX 日盤樣本回測）。
- 嵌入 OHLC 樣本（一分合成日、數個 5/14 分鐘 CSV 視窗）與 tick 重播路徑保留；bar source API 與 `mc-sample-*` bundle 註冊保留。
- 策略匯入（Pine / PowerLanguage）、三頁 desk、bar source 選擇、紙上 tick runner、富邦 SDK 反射閘門。

## Verification

- `dotnet test AlgoTrader.slnx` — 143 passed（Release，本分支）。
- CI 需要 repository secret `PL2CS_READ_TOKEN` 抓取私有 submodule。

## Follow-up（需在實機）

- 富邦測試環境 websocket / 下單 smoke。
- 將逐筆 feed 接到 `FubonReflectionTickFeed`（目前 paper 仍用 `ReplayMarketDataFeed`）。