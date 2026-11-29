# Fubon Neo SDK (local NuGet feed)

Place **FubonNeo.2.5.0.nupkg** here (not committed to git).

From the repo root:

- **Windows:** `powershell -ExecutionPolicy Bypass -File scripts/install-fubon-sdk.ps1`
- **Linux / macOS:** `bash scripts/install-fubon-sdk.sh`

Then `dotnet restore AlgoTrader.slnx` and restart the Server. Check `GET /api/session/sdk` → `linked: true`.