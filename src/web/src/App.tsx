import { useEffect, useMemo, useRef, useState } from "react";
import { HubConnection, HubConnectionBuilder, HubConnectionState } from "@microsoft/signalr";
import { fetchSession, fetchStrategies, fetchStrategy, importStrategy, rerunBacktest } from "./api";
import { ChartPane } from "./ChartPane";
import type { StrategyDetails, StrategySummary } from "./types";

const narrowQuery = "(max-width: 800px)";

export function App() {
  const [narrow, setNarrow] = useState(() => window.matchMedia(narrowQuery).matches);
  const readOnly = narrow;
  const [strategies, setStrategies] = useState<StrategySummary[]>([]);
  const [selectedId, setSelectedId] = useState<string>("");
  const [details, setDetails] = useState<StrategyDetails | null>(null);
  const [error, setError] = useState<string>("");
  const [live, setLive] = useState(false);
  const [busy, setBusy] = useState(false);
  const connectionRef = useRef<HubConnection | null>(null);

  useEffect(() => {
    const media = window.matchMedia(narrowQuery);
    const onChange = () => setNarrow(media.matches);
    media.addEventListener("change", onChange);
    return () => media.removeEventListener("change", onChange);
  }, []);

  useEffect(() => {
    let cancelled = false;
    setError("");
    Promise.all([fetchStrategies(readOnly), fetchSession(readOnly)])
      .then(([rows]) => {
        if (cancelled) {
          return;
        }
        setStrategies(rows);
        setSelectedId((current) => current || rows[0]?.id || "");
      })
      .catch((reason: unknown) => {
        if (!cancelled) {
          setError(reason instanceof Error ? reason.message : "Unable to reach the local server.");
        }
      });
    return () => {
      cancelled = true;
    };
  }, [readOnly]);

  useEffect(() => {
    if (!selectedId) {
      return;
    }
    let cancelled = false;
    fetchStrategy(selectedId, readOnly)
      .then((chart) => {
        if (!cancelled) {
          setDetails(chart);
        }
      })
      .catch((reason: unknown) => {
        if (!cancelled) {
          setError(reason instanceof Error ? reason.message : "Unable to load the strategy.");
        }
      });
    return () => {
      cancelled = true;
    };
  }, [selectedId, readOnly]);

  useEffect(() => {
    let active = true;
    const connection = new HubConnectionBuilder()
      .withUrl(readOnly ? "/hubs/live?access=read-only" : "/hubs/live")
      .withAutomaticReconnect()
      .build();
    connectionRef.current = connection;
    connection.on("heartbeat", () => {
      if (active) {
        setLive(true);
      }
    });
    connection.onclose(() => {
      if (active) {
        setLive(false);
      }
    });
    connection
      .start()
      .then(() => {
        if (!active) {
          return;
        }
        setLive(connection.state === HubConnectionState.Connected);
      })
      .catch(() => {
        if (active) {
          setLive(false);
        }
      });
    return () => {
      active = false;
      connectionRef.current = null;
      connection.stop().catch(() => undefined);
    };
  }, [readOnly]);

  useEffect(() => {
    const connection = connectionRef.current;
    if (!selectedId || !connection || connection.state !== HubConnectionState.Connected) {
      return;
    }
    connection.invoke("Subscribe", selectedId).catch(() => undefined);
  }, [selectedId, live]);

  const selected = useMemo(
    () => strategies.find((strategy) => strategy.id === selectedId) ?? null,
    [strategies, selectedId],
  );

  async function onImport(file: File) {
    if (readOnly) {
      return;
    }
    setBusy(true);
    setError("");
    try {
      const imported = await importStrategy(file, readOnly);
      const rows = await fetchStrategies(readOnly);
      setStrategies(rows);
      setSelectedId(imported.id);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "Import failed.");
    } finally {
      setBusy(false);
    }
  }

  async function onRerun() {
    if (!selected || selected.engine !== "native" || readOnly) {
      return;
    }
    setBusy(true);
    setError("");
    try {
      await rerunBacktest(selected.id);
      setDetails(await fetchStrategy(selected.id, readOnly));
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "Backtest failed.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="shell">
      <header className="topbar">
        <div>
          <p className="eyebrow">AlgoTrader · Phase 0</p>
          <h1>{details?.symbol ?? "TX~"} {details ? `· ${details.timeframe}` : ""}</h1>
        </div>
        <div className="topbar-meta">
          <span className={live ? "pill live" : "pill"}>{live ? "Live" : "Offline"}</span>
          <span className="pill">{readOnly ? "Read-only" : "Desktop"}</span>
          {selected && (
            <span className="pill">
              {formatProfit(selected.netProfit)} · {selected.tradeCount ?? 0} trades
            </span>
          )}
        </div>
      </header>
      {readOnly && <p className="banner">Read-only monitoring. Orders and backtest runs are disabled on this screen.</p>}
      {error && <p className="banner error">{error}</p>}
      <div className="workspace">
        <main className="chart-panel">
          {details ? <ChartPane bars={details.bars} markers={details.markers} /> : <div className="chart-host empty">Loading chart…</div>}
          <footer className="chart-note">
            <div>
              <strong>{details?.name ?? "Strategy"}</strong>
              <span>{details?.status}</span>
            </div>
            <p>{details?.windowNote}</p>
            {details?.maxDrawdown != null && <span>MDD {formatProfit(details.maxDrawdown)}</span>}
            {details?.winRate != null && <span>Win {(details.winRate * 100).toFixed(0)}%</span>}
            {!readOnly && (
              <label className="import">
                Import
                <input
                  type="file"
                  accept=".txt,.el,.pine"
                  onChange={(event) => {
                    const file = event.target.files?.[0];
                    event.target.value = "";
                    if (file) {
                      void onImport(file);
                    }
                  }}
                />
              </label>
            )}
            {!readOnly && selected?.engine === "native" && (
              <button type="button" onClick={onRerun} disabled={busy}>
                {busy ? "Running…" : "Re-run backtest"}
              </button>
            )}
          </footer>
          {details && details.trades.length > 0 && (
            <div className="trades">
              <table>
                <thead>
                  <tr>
                    <th>#</th>
                    <th>Side</th>
                    <th>Entry</th>
                    <th>Exit</th>
                    <th>Prices</th>
                    <th>Qty</th>
                    <th>Profit</th>
                  </tr>
                </thead>
                <tbody>
                  {details.trades.map((trade) => (
                    <tr key={trade.tradeNumber}>
                      <td>{trade.tradeNumber}</td>
                      <td>{trade.side}</td>
                      <td>{trade.entrySignal}</td>
                      <td>{trade.exitSignal}</td>
                      <td>
                        {trade.entryPrice} → {trade.exitPrice}
                      </td>
                      <td>{trade.quantity}</td>
                      <td className={profitClass(trade.profit)}>{formatProfit(trade.profit)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </main>
        <aside className="sidebar">
          <h2>Strategies</h2>
          <ul>
            {strategies.map((strategy) => (
              <li key={strategy.id}>
                <button
                  type="button"
                  className={strategy.id === selectedId ? "strategy selected" : "strategy"}
                  onClick={() => setSelectedId(strategy.id)}
                >
                  <span className="strategy-name">{strategy.name}</span>
                  <span className="strategy-sub">
                    {strategy.symbol} · {strategy.timeframe}
                  </span>
                  <span className="strategy-row">
                    <em>{strategy.engine === "native" ? "Native" : "PowerLanguage"}</em>
                    <strong className={profitClass(strategy.netProfit)}>{formatProfit(strategy.netProfit)}</strong>
                  </span>
                </button>
              </li>
            ))}
          </ul>
        </aside>
      </div>
    </div>
  );
}

function formatProfit(value: number | null): string {
  if (value === null || Number.isNaN(value)) {
    return "—";
  }
  const formatted = new Intl.NumberFormat("en-US", { maximumFractionDigits: 0 }).format(value);
  return value > 0 ? `+${formatted}` : formatted;
}

function profitClass(value: number | null): string {
  if (value === null || value === 0) {
    return "flat";
  }
  return value > 0 ? "up" : "down";
}
