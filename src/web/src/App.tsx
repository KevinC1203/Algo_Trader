import { useEffect, useMemo, useRef, useState } from "react";
import { HubConnection, HubConnectionBuilder, HubConnectionState } from "@microsoft/signalr";
import { fetchMarketBars, fetchSession, fetchSmoke, fetchStrategies, fetchStrategy, importStrategy, sessionAccount, sessionLogin, sessionLogout, sessionReconnect, sessionStatus } from "./api";
import { ChartPane, type ChartThemeName } from "./ChartPane";
import { LoginScreen, type FubonStatus } from "./LoginScreen";
import { LiveRuntimePanel } from "./LiveRuntimePanel";
import { ResearchPanel } from "./ResearchPanel";
import type { BacktestResult, BarDto, StrategyDetails, StrategySummary } from "./types";

const narrowQuery = "(max-width: 800px)";

const barTypes = [
  { key: "Time:1", transform: "Time", interval: 1, label: "1 min" },
  { key: "Time:5", transform: "Time", interval: 5, label: "5 min" },
  { key: "Time:10", transform: "Time", interval: 10, label: "10 min" },
  { key: "Time:15", transform: "Time", interval: 15, label: "15 min" },
  { key: "Time:30", transform: "Time", interval: 30, label: "30 min" },
  { key: "Time:60", transform: "Time", interval: 60, label: "60 min" },
  { key: "Time:14", transform: "Time", interval: 14, label: "14 min" },
  { key: "HeikinAshi:1", transform: "HeikinAshi", interval: 1, label: "Heikin Ashi" },
  { key: "Renko:8", transform: "Renko", interval: 8, label: "Renko" },
  { key: "Range:10", transform: "Range", interval: 10, label: "Range" },
  { key: "Volume:100", transform: "Volume", interval: 100, label: "Volume" },
  { key: "Tick:5", transform: "Tick", interval: 5, label: "Tick" },
  { key: "Kagi:10", transform: "Kagi", interval: 10, label: "Kagi" },
  { key: "LineBreak:3", transform: "LineBreak", interval: 3, label: "Line break" },
  { key: "PointAndFigure:10", transform: "PointAndFigure", interval: 10, label: "Point & figure" },
];

export function App() {
  const [narrow, setNarrow] = useState(() => window.matchMedia(narrowQuery).matches);
  const readOnly = narrow;
  const [strategies, setStrategies] = useState<StrategySummary[]>([]);
  const [selectedId, setSelectedId] = useState<string>("");
  const [details, setDetails] = useState<StrategyDetails | null>(null);
  const [mode, setMode] = useState<"market" | "strategy">("market");
  const [barKey, setBarKey] = useState("Time:1");
  const [marketBars, setMarketBars] = useState<BarDto[]>([]);
  const [approximated, setApproximated] = useState(false);
  const [smoke, setSmoke] = useState("");
  const [error, setError] = useState<string>("");
  const [live, setLive] = useState(false);
  const [progress, setProgress] = useState("");
  const [fubon, setFubon] = useState<FubonStatus | null>(null);
  const [loginOpen, setLoginOpen] = useState(true);
  const [theme, setTheme] = useState<ChartThemeName>(() => (localStorage.getItem("algotrader.theme") === "light" ? "light" : "dark"));
  const connectionRef = useRef<HubConnection | null>(null);

  useEffect(() => {
    const media = window.matchMedia(narrowQuery);
    const onChange = () => setNarrow(media.matches);
    media.addEventListener("change", onChange);
    return () => media.removeEventListener("change", onChange);
  }, []);

  useEffect(() => {
    document.documentElement.dataset.theme = theme;
    localStorage.setItem("algotrader.theme", theme);
  }, [theme]);

  useEffect(() => {
    let cancelled = false;
    setError("");
    Promise.all([fetchStrategies(readOnly), fetchSession(readOnly)])
      .then(([rows]) => {
        if (cancelled) {
          return;
        }
        setStrategies(rows);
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
    const choice = barTypes.find((item) => item.key === barKey) ?? barTypes[0];
    let cancelled = false;
    fetchMarketBars("TX~", choice.transform, choice.interval, readOnly)
      .then((payload) => {
        if (!cancelled) {
          setMarketBars(payload.bars);
          setApproximated(payload.approximatedFromMinuteBars);
        }
      })
      .catch((reason: unknown) => {
        if (!cancelled) {
          setError(reason instanceof Error ? reason.message : "Unable to load market bars.");
        }
      });
    return () => {
      cancelled = true;
    };
  }, [barKey, readOnly]);

  useEffect(() => {
    let cancelled = false;
    sessionStatus(readOnly)
      .then((status) => {
        if (!cancelled) {
          setFubon(status);
          setLoginOpen(status.state !== "Connected");
        }
      })
      .catch(() => undefined);
    return () => {
      cancelled = true;
    };
  }, [readOnly]);

  useEffect(() => {
    let cancelled = false;
    fetchSmoke(readOnly)
      .then((report) => {
        if (!cancelled) {
          setSmoke(report.detail);
        }
      })
      .catch(() => undefined);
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
    connection.on("research", (payload: { completed?: number; total?: number }) => {
      if (active && payload.total) {
        setProgress(`${payload.completed ?? 0} / ${payload.total}`);
      }
    });
    connection.on("fubon", (payload: FubonStatus) => {
      if (active) {
        setFubon(payload);
      }
    });
    connection.onclose(() => {
      if (active) {
        setLive(false);
      }
    });
    const starting = connection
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
      starting.finally(() => {
        connection.stop().catch(() => undefined);
      });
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
  const barType = barTypes.find((item) => item.key === barKey) ?? barTypes[0];
  const showingMarket = mode === "market";
  const chartBars = showingMarket ? marketBars : (details?.bars ?? []);
  const chartMarkers = showingMarket ? [] : (details?.markers ?? []);

  async function onImport(file: File) {
    if (readOnly) {
      return;
    }
    setError("");
    try {
      const imported = await importStrategy(file, readOnly);
      const rows = await fetchStrategies(readOnly);
      setStrategies(rows);
      setSelectedId(imported.id);
      setMode("strategy");
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "Import failed.");
    }
  }

  function applyBacktest(result: BacktestResult) {
    setDetails((current) =>
      current
        ? {
            ...current,
            netProfit: result.netProfit,
            closedTradeNet: result.closedTradeNet,
            openPositionProfit: result.openPositionProfit,
            netIncludingOpen: result.netIncludingOpen,
            tradeCount: result.trades,
            maxDrawdown: result.maxDrawdown,
            winRate: result.winRate,
            markers: result.markers,
            trades: result.tradeList,
          }
        : current,
    );
    setMode("strategy");
    if (selectedId) {
      void fetchStrategy(selectedId, readOnly).then(setDetails).catch(() => undefined);
      void fetchStrategies(readOnly).then(setStrategies).catch(() => undefined);
    }
  }

  return (
    <div className="shell">
      <header className="topbar">
        <div>
          <p className="eyebrow">AlgoTrader · Fubon sample</p>
          <h1>{showingMarket ? `TX~ · ${barType.label}` : `${details?.symbol ?? "TX~"}${details ? ` · ${details.timeframe}` : ""}`}</h1>
        </div>
        <div className="topbar-meta">
          <span className={live ? "pill live" : "pill"}>{live ? "Live" : "Offline"}</span>
          <button type="button" className="pill" onClick={() => setLoginOpen(true)}>
            {fubon?.state === "Connected" ? "Fubon connected" : fubon?.state === "Error" ? "Fubon error" : "Fubon logged out"}
          </button>
          <button type="button" className="pill" aria-label="Chart theme" onClick={() => setTheme(theme === "dark" ? "light" : "dark")}>
            {theme === "dark" ? "Dark" : "Light"}
          </button>
          <span className="pill">{readOnly ? "Read-only" : "Desktop"}</span>
          {selected && !showingMarket && (
            <span className="pill">
              {selected.openPositionProfit
                ? `Closed ${formatProfit(selected.closedTradeNet)} · incl. open ${formatProfit(selected.netIncludingOpen)} · ${selected.tradeCount ?? 0} trades`
                : `${formatProfit(selected.netProfit)} · ${selected.tradeCount ?? 0} trades`}
            </span>
          )}
        </div>
      </header>
      {loginOpen && fubon && (
        <LoginScreen
          status={fubon}
          readOnly={readOnly}
          onClose={() => setLoginOpen(false)}
          onLogin={async (body) => {
            const next = await sessionLogin(body, readOnly);
            setFubon(next);
            if (next.state === "Error" && next.message) {
              throw new Error(next.message);
            }
          }}
          onLogout={async () => setFubon(await sessionLogout(readOnly))}
          onReconnect={async () => setFubon(await sessionReconnect(readOnly))}
          onSelectAccount={async (account) => setFubon(await sessionAccount(account, readOnly))}
        />
      )}
      {error && <p className="banner error">{error}</p>}
      <div className="workspace">
        <main className="chart-panel">
          {chartBars.length > 0 || showingMarket ? (
            <ChartPane bars={chartBars} markers={chartMarkers} theme={theme} />
          ) : (
            <div className="chart-host empty">Loading chart…</div>
          )}
          <footer className="chart-note">
            <div>
              <strong>{showingMarket ? `TX~ ${barType.label}` : (details?.name ?? "Strategy")}</strong>
              <span>{showingMarket ? "Session aligned" : details?.status}</span>
            </div>
            <p>
              {showingMarket
                ? approximated
                  ? "No tick archive yet. Tick, volume, and range bars use one print per 1-minute close."
                  : smoke || "Local 1-minute sample shaped like the Fubon feed."
                : details?.windowNote}
            </p>
            {!showingMarket && details?.openPositionProfit ? (
              <span>
                Closed {formatProfit(details.closedTradeNet)} · open {formatProfit(details.openPositionProfit)}
              </span>
            ) : null}
            {!showingMarket && details?.maxDrawdown != null && <span>MDD {formatProfit(details.maxDrawdown)}</span>}
            {!showingMarket && details?.winRate != null && <span>Win {(details.winRate * 100).toFixed(0)}%</span>}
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
          </footer>
          {!showingMarket && selected && (
            <>
              <ResearchPanel
                strategyId={selected.id}
                readOnly={readOnly}
                onApplied={applyBacktest}
                onProgress={setProgress}
              />
              <LiveRuntimePanel strategyId={selected.id} symbol="TX~" readOnly={readOnly} />
            </>
          )}
          {progress && <p className="research-message">{progress}</p>}
          {!showingMarket && details && details.trades.length > 0 && (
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
          <h2>Bars</h2>
          <div className="bar-types">
            <select
              aria-label="Bar type"
              value={showingMarket ? barKey : "strategy"}
              onChange={(event) => {
                if (event.target.value === "strategy") {
                  return;
                }
                setBarKey(event.target.value);
                setMode("market");
              }}
            >
              {!showingMarket && <option value="strategy">Strategy bars</option>}
              {barTypes.map((item) => (
                <option key={item.key} value={item.key}>
                  {item.label}
                </option>
              ))}
            </select>
          </div>
          <h2>Strategies</h2>
          <ul>
            {strategies.map((strategy) => (
              <li key={strategy.id}>
                <button
                  type="button"
                  className={!showingMarket && strategy.id === selectedId ? "strategy selected" : "strategy"}
                  onClick={() => {
                    setSelectedId(strategy.id);
                    setMode("strategy");
                  }}
                >
                  <span className="strategy-name">{strategy.name}</span>
                  <span className="strategy-sub">
                    {strategy.symbol} · {strategy.timeframe}
                    {strategy.openPositionProfit
                      ? ` · closed ${formatProfit(strategy.closedTradeNet)}`
                      : ""}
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
