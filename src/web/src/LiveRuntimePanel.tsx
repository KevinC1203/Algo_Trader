import { useCallback, useEffect, useState } from "react";
import {
  fetchLiveTradingStatus,
  fetchRunnerStatus,
  fetchStreamStatus,
  startRunner,
  startStream,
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

  const refresh = useCallback(async () => {
    const [streamStatus, runnerStatus, tradeStatus] = await Promise.all([
      fetchStreamStatus(false),
      fetchRunnerStatus(false),
      fetchLiveTradingStatus(false),
    ]);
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
        </div>
      )}
      {message && <p className="research-message">{message}</p>}
    </section>
  );
}