# 使用真實富邦 Neo SDK（v2.5.0）

AlgoTrader **不會**把 `FubonNeo.nupkg` 提交到 git。SDK 只透過 `src/AlgoTrader.Infrastructure/FubonNeo` 內的反射／載入器連線，架構測試禁止其他專案引用 Fubon 組件。

## 1. 下載 SDK

1. 開啟 [富邦 SDK 下載](https://www.fbs.com.tw/TradeAPI/docs/download/download-sdk.txt)
2. 下載 **C# nupkg(64 位元)**：`FubonNeo.2.5.0.nupkg`（zip 解壓後得到 `.nupkg`）
3. 參考 [事前準備](https://www.fbs.com.tw/TradeAPI/docs/trading/prepare.txt) 完成測試帳、憑證匯出

## 2. 安裝方式（擇一）

### 方式 A：一鍵腳本（建議）

在 repo 根目錄：

**Windows（PowerShell）：**

```powershell
powershell -ExecutionPolicy Bypass -File scripts/install-fubon-sdk.ps1
```

**Linux / macOS：**

```bash
bash scripts/install-fubon-sdk.sh
```

腳本會下載 `FubonNeo.2.5.0.nupkg` 到 `packages/fubon/`、建立 `nuget.config`、執行 `dotnet restore`。
只要該 nupkg 存在，`Infrastructure.csproj` 會**自動**加入 `PackageReference`（不必手改 csproj）。

### 方式 B：手動 NuGet 本機來源

```bash
mkdir -p packages/fubon
# 將 FubonNeo.2.5.0.nupkg 複製到 packages/fubon/
cp nuget.config.example nuget.config
dotnet restore AlgoTrader.slnx
```

### 方式 C：指定 DLL 路徑

解開 nupkg 後找到 `lib/netstandard2.0/FubonNeo.dll`（實際路徑依套件為準），設定：

**appsettings.json（或環境變數 `FubonNeo__SdkAssemblyPath`）**

```json
"FubonNeo": {
  "SdkAssemblyPath": "C:\\path\\to\\FubonNeo.dll"
}
```

或環境變數：

```bash
export ALGOTRADER_FUBON_SDK_DLL=/absolute/path/FubonNeo.dll
```

## 3. 確認 SDK 已載入

啟動 Server 後：

```bash
curl -s http://127.0.0.1:5188/api/session/sdk | jq .
```

- `linked: true` 表示組件已載入
- `linked: false` 時 `detail` 會說明缺少 nupkg 或路徑

```bash
curl -s http://127.0.0.1:5188/api/market/smoke | jq .sdkLinked
```

## 4. 登入（測試環境）

1. 建置並啟動：

   ```bash
   dotnet run --project src/AlgoTrader.Server
   cd src/web && npm run dev
   ```

2. 在 UI 登入畫面選 **測試環境**，帳密或 API Key + `.pfx` 路徑 + 憑證密碼  
   SDK **2.5.0** 測試建構式為 `new FubonSDK("wss://neoapitest.fbs.com.tw/TASP/XCPXWS")`，或
   `new FubonSDK(30, 2, "wss://...")`（`ulong` ping 秒數、`long` 連續未收到 pong 次數）。
   程式會先嘗試單一 URL，再嘗試 `(30,2)`、`(30,3)`，再呼叫 `Login` / `ApikeyLogin` 與 `InitRealtime`。
   可選設定：
   ```json
   "FubonNeo": {
     "TestWebSocketUrl": "wss://neoapitest.fbs.com.tw/TASP/XCPXWS",
     "TestConstructorArg1": 30,
     "TestConstructorArg2": 2
   }
   ```
   連線參數說明見 [ping/pong 文件](https://www.fbs.com.tw/TradeAPI/docs/trading/guide/advance/ping_pong.txt)。

3. 或 REST：

   ```bash
   curl -s -X POST http://127.0.0.1:5188/api/session/login \
     -H "Content-Type: application/json" \
     -d '{
       "method": "ApiKey",
       "environment": "Test",
       "account": "<personal-id>",
       "apiKey": "YOUR_KEY",
       "certificatePath": "C:/path/cert.pfx",
       "certificatePassword": "CERT_PASS",
       "remember": false,
       "useRememberedSecrets": false
     }'
   ```

4. 登入成功後選擇 **期貨帳戶 (futopt)**：`POST /api/session/account`

## 5. 切換 Live 資料／下單（進階）

`appsettings.json`：

```json
"FubonNeo": {
  "Mode": "Live",
  "ApiVersion": "2.5.0"
}
```

注意：

- **勿**把密碼、API Key、憑證密碼寫進 appsettings 並 commit；可用 UI「記住」→ Windows Credential Manager，或環境變數。
- `Mode: Live` 會選用 `FubonSdkCandleSource` 等 live 埠；若尚未實作完整下載／WS，行為仍以目前分支能力為準。
- 預設為正式環境：`LiveTrading:Enabled=true`、`LiveTrading:Environment=Production`、`FubonNeo:Mode=Live`。此時以 SDK 2.5.0 **無參數建構式** `new FubonSDK()` 連官方正式端點（不需 `TestWebSocketUrl`）。
- 測試環境：`LiveTrading:Environment=Test` 且 `FubonNeo:TestWebSocketUrl=wss://neoapitest.fbs.com.tw/TASP/XCPXWS`。關閉 `LiveTrading:Enabled` 則不建立 `FubonSDK`、不呼叫下單／訂閱 API。
- 憑證與密碼用環境變數，不要寫進 appsettings：`FubonNeo__PersonalId`、`FubonNeo__Password`、`FubonNeo__CertificatePath`、`FubonNeo__CertificatePassword`（API Key 登入則用登入畫面的 API Key，或 `FubonNeo__ApiKey` 僅作本機設定，不要 commit）。

## 6. 即時行情與策略

SDK 連上且登入後：

1. 關閉 sample replay：`POST /api/live/stream/start` 時在已連線 WS 的情況下會走 `fubon-ws`（仍需完成 `FubonLiveMarketStreamGateway` callback 對照）。
2. `Arm runner` 評估策略，`LiveOrderRouter` 經 `FubonTradingGateway` 送單。

## 7. 疑難排解

| 現象 | 處理 |
|------|------|
| `linked: false` | 確認 nupkg restore 或 `SdkAssemblyPath` / 環境變數 |
| Login `Fubon SDK is not linked` | 同上 |
| `Login failed` 有訊息 | 核對測試帳、憑證路徑、API Key 權限、測試環境 URL |
| Linux CI 無 SDK | 正常；僅 Windows 本機開發需安裝 |
| 架構測試失敗 | 確認未在 Infrastructure 以外 `using FubonNeo.Sdk` |

## 8. 安全提醒

- 憑證 `.pfx` 僅放本機，權限限制給執行帳號。
- 正式環境 constructor 為 `new FubonSDK()`，勿混用測試 socket URL。