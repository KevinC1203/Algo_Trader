import { useCallback, useEffect, useState } from "react";
import {
  fetchLiveTradingConfig,
  fetchLiveTradingStatus,
  type LiveTradingConfig,
  fetchRunnerStatus,
  fetchStreamStatus,
  fetchTickLive,
  killLive,
  startRunner,
  startStream,
  startTickLive,
  stopRunner,
  stopStream,
} from "./api";

type Props = {
  strategyId: string;
  symbol: string;
  readOnly: boolean;
};

export function LiveRuntimePanel({ strategyId, symbol, readOnly }: Props) {
  const [stream, setStream] = useState("idle");
  const [runner, setRunner] = useState("stopped");
  const [trading, setTrading] = useState("disarmed");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const [trigger, setTrigger] = useState<"tick" | "bar">("tick");
  const [mode, setMode] = useState<"paper" | "live">("paper");
  const [confirmLive, setConfirmLive] = useState(false);
  const [tickStatus, setTickStatus] = useState("idle");
  const [tradingConfig, setTradingConfig] = useState<LiveTradingConfig | null>(null);
  const production = tradingConfig?.production === true;

  const refresh = useCallback(async () => {
    const [streamStatus, runnerStatus, tradeStatus, tick, config] = await Promise.all([
      fetchStreamStatus(false),
      fetchRunnerStatus(false),
      fetchLiveTradingStatus(false),
      fetchTickLive(false),
      fetchLiveTradingConfig(false),
    ]);
    setTradingConfig(config);
    setTickStatus(
      tick.running
        ? `${tick.mode} ${tick.trigger} ticks=${tick.ticksSeen} sent=${tick.ordersSent} rejected=${tick.ordersRejected} ${tick.reconciliation}`
        : tick.killed
          ? "killed"
          : "idle",
    );
    setStream(streamStatus.running ? `${streamStatus.source}` : "idle");
    setRunner(
      runnerStatus.running
        ? `${runnerStatus.strategyId} bars=${runnerStatus.barsEvaluated} ticks=${runnerStatus.ticksEvaluated}`
        : "stopped",
    );
    setTrading(
      tradeStatus.armed
        ? `armed ${tradeStatus.working.length} working P/L ${tradeStatus.dailyProfitCurrency.toFixed(0)}`
        : "disarmed",
    );
  }, []);

  useEffect(() => {
    void refresh().catch(() => setMessage("Live runtime unavailable."));
  }, [refresh]);

  async function onStartStream() {
    if (readOnly) {
      return;
    }
    setBusy(true);
    try {
      await startStream(symbol, true);
      await refresh();
      setMessage("Sample tick stream running.");
    } catch (error) {
      setMessage(error instanceof Error ? error.message : "Stream failed.");
    } finally {
      setBusy(false);
    }
  }

  async function onStopStream() {
    setBusy(true);
    try {
      await stopStream();
      await refresh();
    } finally {
      setBusy(false);
    }
  }

  async function onStartRunner() {
    if (readOnly) {
      return;
    }
    setBusy(true);
    try {
      await startRunner(strategyId, symbol, false);
      await refresh();
      setMessage("Live runner started (paper routing).");
    } catch (error) {
      setMessage(error instanceof Error ? error.message : "Runner failed.");
    } finally {
      setBusy(false);
    }
  }

  async function onStartTicks() {
    if (readOnly) {
      return;
    }
    setBusy(true);
    try {
      await startTickLive({
        strategyId,
        symbol,
        mode,
        trigger,
        confirmLive,
        account: "",
        orderQuantity: 1,
        orderType: "market",
        timeInForce: "ROD",
        slippageTicks: 0,
        session: "both",
        warmupBars: 60,
        maxPosition: 20,
        maxOrderQuantity: 10,
        maxOrdersPerMinute: 30,
        maxDailyLoss: 50000,
        duplicateWindowSeconds: 1,
        enforceTradingHours: true,
        flattenOnKill: true,
        replay: "sample",
        paceMs: 0,
        csv: null,
      });
      await refresh();
      setMessage(
        mode === "live"
          ? production
            ? "Tick runner asked for Fubon production (real orders)."
            : "Tick runner asked for the Fubon test environment."
          : "Tick runner started in paper mode.",
      );
    } catch (error) {
      setMessage(error instanceof Error ? error.message : "Tick runner refused.");
    } finally {
      setBusy(false);
    }
  }

  async function onKill() {
    setBusy(true);
    try {
      await killLive();
      await refresh();
      setMessage("Kill switch: working orders cancelled and the runner stopped.");
    } finally {
      setBusy(false);
    }
  }

  async function onStopRunner() {
    setBusy(true);
    try {
      await stopRunner();
      await refresh();
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="panel live-runtime-panel">
      <header className="panel-header">
        <h3>Live runtime</h3>
        <span className={`env-badge ${production ? "production" : "test"}`}>
          {production ? "正式環境（真單）" : "測試環境"}
        </span>
        <span className="pill">{symbol}</span>
      </header>
      <div className="live-runtime-grid">
        <div>
          <span className="muted">Market stream</span>
          <strong>{stream}</strong>
        </div>
        <div>
          <span className="muted">Strategy runner</span>
          <strong>{runner}</strong>
        </div>
        <div>
          <span className="muted">Trading coordinator</span>
          <strong>{trading}</strong>
        </div>
      </div>
      {!readOnly && (
        <div className="live-runtime-actions">
          <button type="button" className="secondary" disabled={busy} onClick={() => void onStartStream()}>
            Start stream
          </button>
          <button type="button" className="secondary" disabled={busy} onClick={() => void onStopStream()}>
            Stop stream
          </button>
          <button type="button" className="primary" disabled={busy} onClick={() => void onStartRunner()}>
            Arm runner
          </button>
          <button type="button" className="secondary" disabled={busy} onClick={() => void onStopRunner()}>
            Stop runner
          </button>
          <label>
            Trigger
            <select value={trigger} onChange={(event) => setTrigger(event.target.value as "tick" | "bar")}>
              <option value="tick">Every tick</option>
              <option value="bar">Bar close</option>
            </select>
          </label>
          <label>
            Mode
            <select value={mode} onChange={(event) => setMode(event.target.value as "paper" | "live")}>
              <option value="paper">Paper</option>
              <option value="live">{production ? "Fubon production (real)" : "Fubon test"}</option>
            </select>
          </label>
          <label>
            <input type="checkbox" checked={confirmLive} onChange={(event) => setConfirmLive(event.target.checked)} />
            {production ? "I confirm production (real-money) orders" : "I confirm test-environment orders"}
          </label>
          <button
            type="button"
            className="primary"
            disabled={busy || (mode === "live" && !confirmLive)}
            onClick={() => void onStartTicks()}
          >
            Start tick runner
          </button>
          <button type="button" className="secondary" disabled={busy} onClick={() => void onKill()}>
            Kill switch
          </button>
        </div>
      )}
      <p className="muted">Tick runner: {tickStatus}</p>
      {message && <p className="research-message">{message}</p>}
    </section>
  );
}