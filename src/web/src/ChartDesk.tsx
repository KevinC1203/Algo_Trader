import { useCallback, useEffect, useState, type ReactNode } from "react";
import {
  ApiError,
  fetchAudit,
  fetchLiveSettings,
  fetchLiveTradingConfig,
  fetchTickLive,
  type LiveTradingConfig,
  killLive,
  saveLiveSettings,
  startTickLive,
  stopTickLive,
  type AuditRow,
  type LiveSettings,
  type TickLiveStatus,
} from "./api";
import type { StrategySummary, TradeDto } from "./types";

type Tab = "description" | "report" | "live";

type Props = {
  strategyId: string;
  strategies: StrategySummary[];
  trades: TradeDto[];
  readOnly: boolean;
  description: ReactNode;
  onStrategy: (id: string) => void;
};

function tabKey(strategyId: string): string {
  return `algotrader.desk.${strategyId}`;
}

function storedTab(strategyId: string): Tab {
  const saved = localStorage.getItem(tabKey(strategyId));
  if (saved === "description" || saved === "report" || saved === "live") {
    return saved;
  }
  return "description";
}

const emptyStatus: TickLiveStatus = {
  running: false,
  mode: "",
  trigger: "",
  symbol: "",
  strategyId: "",
  ticksSeen: 0,
  outOfHoursTicks: 0,
  ordersSent: 0,
  ordersRejected: 0,
  killed: false,
  feedHealth: "Idle",
  detail: "idle",
  reconciliation: "None",
  realizedPnl: 0,
  theoretical: { side: "Flat", quantity: 0, averagePrice: 0 },
  broker: { side: "Flat", quantity: 0, averagePrice: 0 },
  working: [],
  fills: [],
};

export function ChartDesk({ strategyId, strategies, trades, readOnly, description, onStrategy }: Props) {
  const [tab, setTab] = useState<Tab>(() => storedTab(strategyId));
  useEffect(() => {
    setTab(storedTab(strategyId));
  }, [strategyId]);
  useEffect(() => {
    localStorage.setItem(tabKey(strategyId), tab);
  }, [strategyId, tab]);

  return (
    <section className="chart-desk">
      <div className="chart-tabs" role="tablist">
        <button type="button" role="tab" aria-selected={tab === "description"} className={tab === "description" ? "selected" : ""} onClick={() => setTab("description")}>
          策略描述
        </button>
        <button type="button" role="tab" aria-selected={tab === "report"} className={tab === "report" ? "selected" : ""} onClick={() => setTab("report")}>
          回測報表
        </button>
        <button type="button" role="tab" aria-selected={tab === "live"} className={tab === "live" ? "selected" : ""} onClick={() => setTab("live")}>
          即時交易設定
        </button>
      </div>
      {tab === "description" && description}
      {tab === "report" && <BacktestReport trades={trades} />}
      {tab === "live" && (
        <LiveSettingsTab strategyId={strategyId} strategies={strategies} readOnly={readOnly} onStrategy={onStrategy} />
      )}
    </section>
  );
}

function BacktestReport({ trades }: { trades: TradeDto[] }) {
  if (trades.length === 0) {
    return <p className="muted">無交易</p>;
  }

  return (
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
          {trades.map((trade) => (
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
  );
}

function LiveSettingsTab({ strategyId, strategies, readOnly, onStrategy }: Omit<Props, "trades" | "description">) {
  const [form, setForm] = useState<LiveSettings | null>(null);
  const [confirmLive, setConfirmLive] = useState(false);
  const [status, setStatus] = useState<TickLiveStatus>(emptyStatus);
  const [audit, setAudit] = useState<AuditRow[]>([]);
  const [message, setMessage] = useState("");
  const [formError, setFormError] = useState("");
  const [busy, setBusy] = useState(false);
  const [tradingConfig, setTradingConfig] = useState<LiveTradingConfig | null>(null);
  const locked = readOnly || status.running;
  const production = tradingConfig?.production === true;
  const confirmLabel = production
    ? "我確認要在正式環境送出真實委託（真單）"
    : "我確認這是富邦測試環境委託";

  const refresh = useCallback(async () => {
    const [next, rows] = await Promise.all([fetchTickLive(false), fetchAudit(false)]);
    setStatus(next);
    setAudit(rows.slice(0, 8));
  }, []);

  useEffect(() => {
    let cancelled = false;
    setMessage("");
    fetchLiveSettings(strategyId, readOnly)
      .then((settings) => {
        if (!cancelled) {
          setForm(settings);
        }
      })
      .catch((error: unknown) => {
        if (!cancelled) {
          setMessage(error instanceof Error ? error.message : "無法讀取設定。");
        }
      });
    return () => {
      cancelled = true;
    };
  }, [strategyId, readOnly]);

  useEffect(() => {
    void refresh().catch(() => undefined);
    const timer = window.setInterval(() => {
      void refresh().catch(() => undefined);
    }, 1000);
    return () => window.clearInterval(timer);
  }, [refresh]);

  useEffect(() => {
    void fetchLiveTradingConfig(readOnly)
      .then(setTradingConfig)
      .catch(() => setTradingConfig(null));
  }, [readOnly]);

  function patch<K extends keyof LiveSettings>(key: K, value: LiveSettings[K]) {
    setForm((current) => (current ? { ...current, [key]: value } : current));
  }

  async function onSave(startAfter: boolean) {
    if (!form || readOnly || (startAfter && locked)) {
      return;
    }
    setBusy(true);
    setFormError("");
    try {
      const saved = await saveLiveSettings(strategyId, { ...form, strategyId });
      setForm(saved);
      if (startAfter) {
        const started = await startTickLive({ ...saved, confirmLive });
        setStatus(started);
        if (!started.running) {
          setFormError(started.detail || "無法啟動。");
          return;
        }
        setMessage(
          saved.mode === "live"
            ? production
              ? "已送出正式環境（真單）啟動請求。"
              : "已送出富邦測試環境啟動。"
            : "模擬已啟動。",
        );
      } else {
        setMessage("設定已儲存。");
      }
      await refresh();
    } catch (error) {
      setFormError(explainSaveError(error));
    } finally {
      setBusy(false);
    }
  }

  async function onStop() {
    setBusy(true);
    try {
      setStatus(await stopTickLive());
      setMessage("已停止。");
      await refresh();
    } finally {
      setBusy(false);
    }
  }

  async function onKill() {
    setBusy(true);
    try {
      setStatus(await killLive());
      setMessage(form?.flattenOnKill ? "緊急停止：已取消委託並平倉。" : "緊急停止：已取消委託。");
      await refresh();
    } finally {
      setBusy(false);
    }
  }

  if (!form) {
    return <p className="muted">讀取設定…</p>;
  }

  const position = `${sideLabel(status.theoretical.side)} ${status.theoretical.quantity} @ ${status.theoretical.averagePrice || "—"}`;
  const broker = `${sideLabel(status.broker.side)} ${status.broker.quantity} @ ${status.broker.averagePrice || "—"}`;

  return (
    <div className="live-settings">
      <div className="live-env-banner">
        <span className={`env-badge ${production ? "production" : "test"}`}>
          {production ? "正式環境（真單）" : "測試環境"}
        </span>
        <span className="muted">
          LiveTrading
          {tradingConfig ? (tradingConfig.enabled ? " 已啟用" : " 未啟用") : ""}
          {tradingConfig && !tradingConfig.environmentValid ? " · 環境值無效" : ""}
        </span>
      </div>
      <p className="muted">
        富邦委託仍需伺服器設定 LiveTrading:Enabled、有效環境（Test 或 Production）、下方確認勾選，以及 kill switch／時段／稽核等安全閘門。此畫面不能關閉伺服器端設定。
        {status.running ? " 策略執行中，請先停止後再變更設定。" : ""}
      </p>
      <div className="settings-grid">
        <label>
          策略
          <select value={strategyId} disabled={locked} onChange={(event) => onStrategy(event.target.value)}>
            {strategies.map((item) => (
              <option key={item.id} value={item.id}>{item.name}</option>
            ))}
          </select>
        </label>
        <label>
          商品
          <input value={form.symbol} disabled={locked} onChange={(event) => patch("symbol", event.target.value)} />
        </label>
        <label>
          觸發
          <select value={form.trigger} disabled={locked} onChange={(event) => patch("trigger", event.target.value as LiveSettings["trigger"])}>
            <option value="tick">逐筆</option>
            <option value="bar">收棒</option>
          </select>
        </label>
        <label>
          模式
          <select value={form.mode} disabled={locked} onChange={(event) => patch("mode", event.target.value as LiveSettings["mode"])}>
            <option value="paper">模擬</option>
            <option value="replay">重播</option>
            <option value="live">{production ? "富邦正式（真單）" : "富邦測試"}</option>
          </select>
        </label>
        <label>
          帳號
          <input value={form.account} disabled={locked} onChange={(event) => patch("account", event.target.value)} />
        </label>
        <label>
          委託口數
          <input type="number" min={1} value={form.orderQuantity} disabled={locked} onChange={(event) => patch("orderQuantity", Number(event.target.value))} />
        </label>
        <label>
          委託種類
          <select value={form.orderType} disabled={locked} onChange={(event) => patch("orderType", event.target.value as LiveSettings["orderType"])}>
            <option value="market">市價</option>
            <option value="limit">限價</option>
          </select>
        </label>
        <label>
          效期
          <select value={form.timeInForce} disabled={locked} onChange={(event) => patch("timeInForce", event.target.value as LiveSettings["timeInForce"])}>
            <option value="ROD">ROD</option>
            <option value="IOC">IOC</option>
            <option value="FOK">FOK</option>
          </select>
        </label>
        <label>
          滑價（點）
          <input type="number" min={0} value={form.slippageTicks} disabled={locked} onChange={(event) => patch("slippageTicks", Number(event.target.value))} />
        </label>
        <label>
          時段
          <select value={form.session} disabled={locked} onChange={(event) => patch("session", event.target.value as LiveSettings["session"])}>
            <option value="day">日盤</option>
            <option value="night">夜盤</option>
            <option value="both">全日</option>
          </select>
        </label>
        <label>
          暖機棒數
          <input type="number" min={0} value={form.warmupBars} disabled={locked} onChange={(event) => patch("warmupBars", Number(event.target.value))} />
        </label>
        <label>
          最大部位
          <input type="number" min={1} value={form.maxPosition} disabled={locked} onChange={(event) => patch("maxPosition", Number(event.target.value))} />
        </label>
        <label>
          單筆口數上限
          <input type="number" min={1} value={form.maxOrderQuantity} disabled={locked} onChange={(event) => patch("maxOrderQuantity", Number(event.target.value))} />
        </label>
        <label>
          每分鐘委託上限
          <input type="number" min={1} value={form.maxOrdersPerMinute} disabled={locked} onChange={(event) => patch("maxOrdersPerMinute", Number(event.target.value))} />
        </label>
        <label>
          單日虧損上限
          <input type="number" min={0} value={form.maxDailyLoss} disabled={locked} onChange={(event) => patch("maxDailyLoss", Number(event.target.value))} />
        </label>
        <label>
          重複單間隔（秒）
          <input type="number" min={0} step={0.1} value={form.duplicateWindowSeconds} disabled={locked} onChange={(event) => patch("duplicateWindowSeconds", Number(event.target.value))} />
        </label>
        <label className="check">
          <input type="checkbox" checked={form.enforceTradingHours} disabled={locked} onChange={(event) => patch("enforceTradingHours", event.target.checked)} />
          只在期貨交易時段
        </label>
        <label className="check">
          <input type="checkbox" checked={form.flattenOnKill} disabled={locked} onChange={(event) => patch("flattenOnKill", event.target.checked)} />
          緊急停止時平倉
        </label>
        {form.mode !== "live" && (
          <>
            <label>
              重播來源
              <select value={form.replay} disabled={locked} onChange={(event) => patch("replay", event.target.value as LiveSettings["replay"])}>
                <option value="sample">內建 TX 日盤</option>
                <option value="csv">CSV 逐筆</option>
                <option value="none">不重播</option>
              </select>
            </label>
            <label>
              重播間隔（毫秒）
              <input type="number" min={0} value={form.paceMs} disabled={locked} onChange={(event) => patch("paceMs", Number(event.target.value))} />
            </label>
          </>
        )}
      </div>
      {form.mode !== "live" && form.replay === "csv" && (
        <label className="csv-file">
          CSV 逐筆檔
          <input
            type="file"
            accept=".csv,text/csv,text/plain"
            disabled={locked}
            onChange={(event) => {
              const file = event.target.files?.[0];
              event.target.value = "";
              if (!file) {
                return;
              }
              void file.text().then((text) => patch("csv", text));
            }}
          />
        </label>
      )}
      <div className="live-runtime-actions">
        <button type="button" className="secondary" disabled={busy || readOnly} onClick={() => void onSave(false)}>
          儲存設定
        </button>
        <label className="check">
          <input type="checkbox" checked={confirmLive} disabled={locked} onChange={(event) => setConfirmLive(event.target.checked)} />
          {confirmLabel}
        </label>
        <button
          type="button"
          className="primary"
          disabled={busy || locked || (form.mode === "live" && !confirmLive)}
          onClick={() => void onSave(true)}
        >
          啟動
        </button>
        <button type="button" className="secondary" disabled={busy || readOnly || !status.running} onClick={() => void onStop()}>
          停止
        </button>
        <button type="button" className="secondary" disabled={busy || readOnly} onClick={() => void onKill()}>
          緊急停止
        </button>
      </div>
      <div className="live-status">
        <div><span className="muted">理論部位</span><strong>{position}</strong></div>
        <div><span className="muted">券商部位</span><strong>{broker}</strong></div>
        <div><span className="muted">損益</span><strong className={profitClass(status.realizedPnl)}>{formatProfit(status.realizedPnl)}</strong></div>
        <div><span className="muted">行情</span><strong>{status.feedHealth} · 逐筆 {status.ticksSeen} · 盤外 {status.outOfHoursTicks}</strong></div>
        <div><span className="muted">委託</span><strong>送出 {status.ordersSent} · 拒絕 {status.ordersRejected} · {status.detail}</strong></div>
        <div><span className="muted">對帳</span><strong>{status.reconciliation}</strong></div>
      </div>
      <div className="live-books">
        <div>
          <h4>工作單</h4>
          {status.working.length === 0 ? <p className="muted">無</p> : (
            <ul>{status.working.map((order) => <li key={order.id}>{order.action} {order.quantity} {order.signal} {order.price ?? "市價"}</li>)}</ul>
          )}
        </div>
        <div>
          <h4>成交</h4>
          {status.fills.length === 0 ? <p className="muted">無</p> : (
            <ul>{status.fills.map((fill, index) => <li key={`${fill.time}-${index}`}>{fill.action} {fill.quantity} {fill.signal} @ {fill.price}</li>)}</ul>
          )}
        </div>
        <div>
          <h4>稽核</h4>
          {audit.length === 0 ? <p className="muted">無</p> : (
            <ul>{audit.map((row, index) => <li key={`${row.time}-${index}`}>{row.kind} {row.detail}</li>)}</ul>
          )}
        </div>
      </div>
      {formError && <p className="form-error" role="alert">{formError}</p>}
      {message && <p className="research-message">{message}</p>}
    </div>
  );
}

function explainSaveError(error: unknown): string {
  if (error instanceof ApiError) {
    try {
      const body = JSON.parse(error.message) as { error?: string; detail?: string };
      if (body.detail) {
        return body.detail;
      }
      if (body.error) {
        return body.error;
      }
    } catch {
      // The body is the raw response text.
    }
    return error.message;
  }
  return error instanceof Error ? error.message : "設定被拒絕。";
}

function sideLabel(side: string): string {
  if (side === "Long") return "多";
  if (side === "Short") return "空";
  return "平";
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
