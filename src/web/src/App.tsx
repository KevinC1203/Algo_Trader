import { useEffect, useMemo, useRef, useState } from "react";
import { HubConnection, HubConnectionBuilder, HubConnectionState } from "@microsoft/signalr";
import { deleteStrategy, fetchMarketBars, fetchSession, fetchSmoke, fetchStrategies, fetchStrategy, sessionAccount, sessionLogin, sessionLogout, sessionReconnect, sessionStatus } from "./api";
import { ChartPane, type ChartThemeName } from "./ChartPane";
import { LoginScreen, type FubonStatus } from "./LoginScreen";
import { ChartDesk } from "./ChartDesk";
import { LiveRuntimePanel } from "./LiveRuntimePanel";
import { NewStrategyDialog } from "./NewStrategyDialog";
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
  const [importOpen, setImportOpen] = useState(false);
  const [pendingDelete, setPendingDelete] = useState<StrategySummary | null>(null);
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
        if (cancelled) {
          return;
        }
        setFubon(status);
        if (status.state === "Connected") {
          setLoginOpen(false);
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
          {showingMarket && (
            <footer className="chart-note">
              <div>
                <strong>{`TX~ ${barType.label}`}</strong>
                <span>Session aligned</span>
              </div>
              <p>
                {approximated
                  ? "No tick archive yet. Tick, volume, and range bars use one print per 1-minute close."
                  : smoke || "Local 1-minute sample shaped like the Fubon feed."}
              </p>
            </footer>
          )}
          {!showingMarket && selected && (
            <ChartDesk
              strategyId={selected.id}
              strategies={strategies}
              trades={details?.trades ?? []}
              readOnly={readOnly}
              onStrategy={(id) => {
                setSelectedId(id);
                setMode("strategy");
              }}
              description={(
                <>
                  <footer className="chart-note">
                    <div>
                      <strong>{details?.name ?? "Strategy"}</strong>
                      <span>{details?.status}</span>
                    </div>
                    <p>{details?.description || details?.windowNote}</p>
                    {details?.openPositionProfit ? (
                      <span>
                        Closed {formatProfit(details.closedTradeNet)} · open {formatProfit(details.openPositionProfit)}
                      </span>
                    ) : null}
                    {details?.maxDrawdown != null && <span>MDD {formatProfit(details.maxDrawdown)}</span>}
                    {details?.winRate != null && <span>Win {(details.winRate * 100).toFixed(0)}%</span>}
                  </footer>
                  <ResearchPanel
                    strategyId={selected.id}
                    readOnly={readOnly}
                    onApplied={applyBacktest}
                    onProgress={setProgress}
                  />
                  <LiveRuntimePanel strategyId={selected.id} symbol={details?.symbol || "TX~"} readOnly={readOnly} />
                </>
              )}
            />
          )}
          {progress && <p className="research-message">{progress}</p>}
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
              <li key={strategy.id} className="strategy-wrap">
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
                    <em>{engineLabel(strategy)}</em>
                    <strong className={profitClass(strategy.netProfit)}>{formatProfit(strategy.netProfit)}</strong>
                  </span>
                </button>
                {strategy.status === "Imported" && (
                  <button
                    type="button"
                    className="strategy-delete"
                    aria-label={`刪除 ${strategy.name}`}
                    disabled={readOnly}
                    onClick={() => setPendingDelete(strategy)}
                  >
                    ×
                  </button>
                )}
              </li>
            ))}
            <li>
              <button type="button" className="strategy strategy-add" disabled={readOnly} onClick={() => setImportOpen(true)}>
                <span className="plus" aria-hidden="true">+</span>
                <span>新增策略</span>
              </button>
            </li>
          </ul>
        </aside>
      </div>
      <NewStrategyDialog
        open={importOpen}
        readOnly={readOnly}
        onClose={() => setImportOpen(false)}
        onImported={(id) => {
          localStorage.setItem(`algotrader.desk.${id}`, "description");
          void fetchStrategies(readOnly).then((rows) => {
            setStrategies(rows);
            setSelectedId(id);
            setMode("strategy");
          });
        }}
      />
      {pendingDelete && (
        <div className="login-overlay" role="presentation" onMouseDown={(event) => { if (event.target === event.currentTarget) setPendingDelete(null); }}>
          <div className="login-card strategy-dialog" role="dialog" aria-modal="true" aria-labelledby="delete-strategy-title">
            <h2 id="delete-strategy-title">刪除策略</h2>
            <p>刪除「{pendingDelete.name}」？內建策略不受影響。</p>
            <div className="dialog-actions">
              <button type="button" className="secondary" onClick={() => setPendingDelete(null)}>取消</button>
              <button
                type="button"
                className="primary"
                onClick={() => {
                  const id = pendingDelete.id;
                  setPendingDelete(null);
                  void deleteStrategy(id).then(() => fetchStrategies(readOnly)).then((rows) => {
                    setStrategies(rows);
                    if (selectedId === id) {
                      setSelectedId("");
                      setMode("market");
                      setDetails(null);
                    }
                  });
                }}
              >
                刪除
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}

function engineLabel(strategy: StrategySummary): string {
  if (strategy.engine === "native") {
    return "Native";
  }
  if (strategy.engine === "pine" || (strategy.engine === "imported" && strategy.windowNote.startsWith("Pine"))) {
    return "Pine";
  }
  return "PowerLanguage";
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
