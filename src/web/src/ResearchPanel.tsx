import { useEffect, useMemo, useRef, useState } from "react";
import { countCombinations, fetchBarSelection, fetchBarSources, fetchInputs, loadBarPath, rerunBacktest, runResearch, uploadBarFile } from "./api";
import type { BacktestResult, BarSource, InputSpec, ResearchResult, StudySettings, TrialRow } from "./types";

const presets: { id: string; label: string; commissionPerSide: number; transactionTaxRate: number }[] = [
  { id: "zero", label: "Zero", commissionPerSide: 0, transactionTaxRate: 0 },
  { id: "txf", label: "TXF 40", commissionPerSide: 40, transactionTaxRate: 2e-5 },
  { id: "stock", label: "Stock fut. 25", commissionPerSide: 25, transactionTaxRate: 2e-5 },
];

const emptySettings = (): StudySettings => ({
  commissionPerSide: 0,
  transactionTaxRate: 0,
  slippagePoints: 0,
  initialCapital: 100_000,
  intrabarOrderGeneration: false,
  maxEntriesPerDirection: 1,
  session: "taiwan-index",
});

interface ResearchPanelProps {
  strategyId: string;
  readOnly: boolean;
  onApplied: (result: BacktestResult) => void;
  onProgress: (text: string) => void;
}

export function ResearchPanel({ strategyId, readOnly, onApplied, onProgress }: ResearchPanelProps) {
  const [settings, setSettings] = useState<StudySettings>(emptySettings);
  const [specs, setSpecs] = useState<InputSpec[]>([]);
  const [runnable, setRunnable] = useState(false);
  const [method, setMethod] = useState<"grid" | "genetic">("grid");
  const [objective, setObjective] = useState("NetProfit");
  const [population, setPopulation] = useState(12);
  const [generations, setGenerations] = useState(6);
  const [seed, setSeed] = useState(1);
  const [walkForward, setWalkForward] = useState(false);
  const [walkStyle, setWalkStyle] = useState("Rolling");
  const [inSampleMonths, setInSampleMonths] = useState(24);
  const [outSampleMonths, setOutSampleMonths] = useState(6);
  const [stepMonths, setStepMonths] = useState(6);
  const [monteCarloPaths, setMonteCarloPaths] = useState(0);
  const [stressText, setStressText] = useState("");
  const [sortKey, setSortKey] = useState<"score" | "netProfit" | "tradeCount">("score");
  const [result, setResult] = useState<ResearchResult | null>(null);
  const [message, setMessage] = useState("");
  const [busy, setBusy] = useState(false);
  const [sources, setSources] = useState<BarSource[]>([]);
  const [sourceId, setSourceId] = useState("");
  const [sourceReady, setSourceReady] = useState(false);
  const [barInterval, setBarInterval] = useState(5);
  const [barStream, setBarStream] = useState(1);
  const [barPath, setBarPath] = useState("");
  const abortRef = useRef<AbortController | null>(null);
  const combinations = useMemo(() => countCombinations(specs), [specs]);

  useEffect(() => {
    const stored = localStorage.getItem(storageKey(strategyId));
    const parsed = stored ? (JSON.parse(stored) as { settings?: StudySettings; specs?: InputSpec[] }) : null;
    let cancelled = false;
    fetchInputs(strategyId, readOnly)
      .then((payload) => {
        if (cancelled) {
          return;
        }
        setRunnable(payload.runnable);
        const defaults = payload.inputs.map((input) => ({
          name: input.name,
          mode: "fixed" as const,
          value: input.value,
          start: input.min ?? input.value,
          end: input.max ?? input.value,
          step: input.step ?? 1,
        }));
        setSettings(parsed?.settings ?? emptySettings());
        setSpecs(mergeSpecs(defaults, parsed?.specs));
        setResult(null);
        setMessage(payload.runnable ? "" : "This profile is a saved trade list. Import the study to run it.");
      })
      .catch((reason: unknown) => {
        if (!cancelled) {
          setRunnable(false);
          setMessage(reason instanceof Error ? reason.message : "Inputs are unavailable.");
        }
      });
    return () => {
      cancelled = true;
    };
  }, [strategyId, readOnly]);

  useEffect(() => {
    let cancelled = false;
    setSourceReady(false);
    Promise.all([fetchBarSources(readOnly), fetchBarSelection(strategyId, readOnly)])
      .then(([rows, selection]) => {
        if (cancelled) {
          return;
        }
        setSources(rows);
        setSourceId(selection.sourceId ?? "");
        setSourceReady(true);
      })
      .catch(() => {
        if (!cancelled) {
          setSourceReady(true);
        }
      });
    return () => {
      cancelled = true;
    };
  }, [strategyId, readOnly]);

  function remember(nextSettings: StudySettings, nextSpecs: InputSpec[]) {
    setSettings(nextSettings);
    setSpecs(nextSpecs);
    localStorage.setItem(storageKey(strategyId), JSON.stringify({ settings: nextSettings, specs: nextSpecs }));
  }

  async function onRun() {
    if (readOnly || !runnable) {
      return;
    }
    setBusy(true);
    setMessage("");
    try {
      const applied = await rerunBacktest(strategyId, settings, fixedInputs(specs), sourceReady ? sourceId : undefined);
      remember(settings, specs);
      onApplied(applied);
      setMessage(formatBacktest(applied));
    } catch (reason) {
      setMessage(reason instanceof Error ? reason.message : "Backtest failed.");
    } finally {
      setBusy(false);
    }
  }

  async function onOptimize() {
    if (readOnly || !runnable) {
      return;
    }
    abortRef.current?.abort();
    const abort = new AbortController();
    abortRef.current = abort;
    setBusy(true);
    setMessage("");
    onProgress(`0 / ${combinations}`);
    try {
      const research = await runResearch(
        {
          strategyId,
          settings,
          inputs: specs,
          method,
          objective,
          population,
          generations,
          seed,
          walkForward,
          walkStyle,
          inSampleMonths,
          outSampleMonths,
          stepMonths,
          monteCarloPaths,
          stressMultipliers: parseMultipliers(stressText),
          ...(sourceReady ? { barSourceId: sourceId } : {}),
        },
        abort.signal,
      );
      remember(settings, specs);
      setResult(research);
      setMessage(`${research.combinations} combos in ${research.elapsedMs.toFixed(0)} ms`);
      onProgress("");
    } catch (reason) {
      if (reason instanceof DOMException && reason.name === "AbortError") {
        setMessage("Optimization cancelled.");
      } else {
        setMessage(reason instanceof Error ? reason.message : "Optimization failed.");
      }
      onProgress("");
    } finally {
      setBusy(false);
    }
  }

  async function applyTrial(trial: TrialRow) {
    const next = specs.map((spec) => ({
      ...spec,
      mode: "fixed" as const,
      value: trial.parameters[spec.name] ?? spec.value,
    }));
    remember(settings, next);
    const applied = await rerunBacktest(strategyId, settings, fixedInputs(next), sourceReady ? sourceId : undefined);
    onApplied(applied);
    setMessage(`Applied ${formatParams(trial.parameters)}`);
  }

  async function onLoadBars(file: File) {
    if (readOnly) {
      return;
    }
    if (barStream > 1 && !sourceId) {
      setMessage("Upload Data1 first, then set Stream to 2 and load the second file.");
      return;
    }
    setBusy(true);
    setMessage("");
    try {
      const source = await uploadBarFile(file, barInterval, readOnly, barStream, barStream > 1 ? sourceId : undefined);
      const rows = await fetchBarSources(readOnly);
      setSources(rows);
      setSourceId(source.id);
      setSourceReady(true);
      setMessage(`Loaded ${source.label} (${source.bars} bars, ${source.streams} stream${source.streams === 1 ? "" : "s"}).`);
    } catch (reason) {
      setMessage(reason instanceof Error ? reason.message : "Bar file was not loaded.");
    } finally {
      setBusy(false);
    }
  }

  async function onLoadPath() {
    if (readOnly || barPath.trim().length === 0) {
      return;
    }
    setBusy(true);
    setMessage("");
    try {
      const loaded = await loadBarPath(barPath.trim(), readOnly);
      const rows = await fetchBarSources(readOnly);
      setSources(rows);
      if (loaded.length === 1) {
        setSourceId(loaded[0].id);
      }
      setSourceReady(true);
      setMessage(loaded.length === 0 ? "That folder has no bar files." : `Loaded ${loaded.length} bar source${loaded.length === 1 ? "" : "s"}.`);
    } catch (reason) {
      setMessage(reason instanceof Error ? reason.message : "Bar path was not loaded.");
    } finally {
      setBusy(false);
    }
  }

  const sorted = useMemo(() => {
    const rows = [...(result?.trials ?? [])];
    rows.sort((left, right) => right[sortKey] - left[sortKey]);
    return rows;
  }, [result, sortKey]);

  return (
    <section className="research">
      <div className="research-grid">
        <div>
          <h2>Backtest</h2>
          <p className="hint">
            Imported studies start on the embedded TX day session at the timeframe from the import dialog (one minute
            unless another was chosen). Choose an MC export (ALGOTRADER_MC_SAMPLES) or load a bar file to replace that
            series. Closed-trade net is separate from net including an open position.
          </p>
          <label className="stack">
            Bar source
            <select
              aria-label="Bar source"
              value={sourceId}
              disabled={readOnly}
              onChange={(event) => setSourceId(event.target.value)}
            >
              <option value="">Default sample session</option>
              {sources.map((source) => (
                <option key={source.id} value={source.id}>
                  {source.label} · {source.bars} bars
                </option>
              ))}
            </select>
          </label>
          {!readOnly && (
            <>
              <label>
                Interval (min)
                <input
                  aria-label="Bar interval minutes"
                  type="number"
                  min={1}
                  value={barInterval}
                  onChange={(event) => setBarInterval(Number(event.target.value))}
                />
              </label>
              <label>
                Stream
                <input
                  aria-label="Bar stream"
                  type="number"
                  min={1}
                  value={barStream}
                  onChange={(event) => setBarStream(Number(event.target.value))}
                />
              </label>
              <label className="import">
                Load bar file
                <input
                  aria-label="Bar file"
                  type="file"
                  accept=".txt,.csv"
                  onChange={(event) => {
                    const file = event.target.files?.[0];
                    event.target.value = "";
                    if (file) {
                      void onLoadBars(file);
                    }
                  }}
                />
              </label>
              <label className="stack">
                Bar path
                <input
                  aria-label="Bar file path"
                  value={barPath}
                  placeholder="File or MC sample folder"
                  onChange={(event) => setBarPath(event.target.value)}
                />
              </label>
              <button type="button" onClick={() => void onLoadPath()} disabled={busy || barPath.trim().length === 0}>
                Load path
              </button>
            </>
          )}
          <div className="preset-row">
            {presets.map((preset) => (
              <button
                key={preset.id}
                type="button"
                disabled={readOnly}
                onClick={() =>
                  remember(
                    { ...settings, commissionPerSide: preset.commissionPerSide, transactionTaxRate: preset.transactionTaxRate },
                    specs,
                  )
                }
              >
                {preset.label}
              </button>
            ))}
          </div>
          <label>
            Commission / side
            <input
              aria-label="Commission per side"
              type="number"
              value={settings.commissionPerSide}
              disabled={readOnly}
              onChange={(event) => remember({ ...settings, commissionPerSide: Number(event.target.value) }, specs)}
            />
          </label>
          <label>
            Transaction tax
            <input
              aria-label="Transaction tax rate"
              type="number"
              step="0.00001"
              value={settings.transactionTaxRate}
              disabled={readOnly}
              onChange={(event) => remember({ ...settings, transactionTaxRate: Number(event.target.value) }, specs)}
            />
          </label>
          <label>
            Slippage (points)
            <input
              aria-label="Slippage points"
              type="number"
              value={settings.slippagePoints}
              disabled={readOnly}
              onChange={(event) => remember({ ...settings, slippagePoints: Number(event.target.value) }, specs)}
            />
          </label>
          <label>
            Initial capital
            <input
              aria-label="Initial capital"
              type="number"
              value={settings.initialCapital}
              disabled={readOnly}
              onChange={(event) => remember({ ...settings, initialCapital: Number(event.target.value) }, specs)}
            />
          </label>
          <label>
            Max entries / direction
            <input
              aria-label="Max entries per direction"
              type="number"
              min={1}
              value={settings.maxEntriesPerDirection}
              disabled={readOnly}
              onChange={(event) => remember({ ...settings, maxEntriesPerDirection: Number(event.target.value) }, specs)}
            />
          </label>
          <label>
            Session
            <select
              aria-label="Session"
              value={settings.session}
              disabled={readOnly}
              onChange={(event) => remember({ ...settings, session: event.target.value }, specs)}
            >
              <option value="taiwan-index">Taiwan index futures</option>
            </select>
          </label>
          <label className="check">
            <input
              aria-label="Intrabar order generation"
              type="checkbox"
              checked={settings.intrabarOrderGeneration}
              disabled={readOnly}
              onChange={(event) => remember({ ...settings, intrabarOrderGeneration: event.target.checked }, specs)}
            />
            IOG
          </label>
          <h3>Inputs</h3>
          {specs.map((spec) => (
            <label key={spec.name}>
              {spec.name}
              <input
                aria-label={`Input ${spec.name}`}
                type="number"
                value={spec.value ?? 0}
                disabled={readOnly}
                onChange={(event) =>
                  remember(
                    settings,
                    specs.map((item) => (item.name === spec.name ? { ...item, value: Number(event.target.value) } : item)),
                  )
                }
              />
            </label>
          ))}
          <button type="button" onClick={() => void onRun()} disabled={readOnly || !runnable || busy}>
            Run backtest
          </button>
        </div>
        <div>
          <h2>Optimization</h2>
          <p className="combo-count">{combinations} combinations</p>
          {specs.map((spec) => (
            <div className="range-row" key={`range-${spec.name}`}>
              <span>{spec.name}</span>
              <select
                aria-label={`${spec.name} mode`}
                value={spec.mode}
                disabled={readOnly}
                onChange={(event) =>
                  remember(
                    settings,
                    specs.map((item) =>
                      item.name === spec.name ? { ...item, mode: event.target.value as "fixed" | "range" } : item,
                    ),
                  )
                }
              >
                <option value="fixed">Fixed</option>
                <option value="range">Range</option>
              </select>
              {spec.mode === "range" ? (
                <>
                  <input
                    aria-label={`${spec.name} start`}
                    type="number"
                    value={spec.start ?? 0}
                    disabled={readOnly}
                    onChange={(event) => patchSpec(spec.name, { start: Number(event.target.value) })}
                  />
                  <input
                    aria-label={`${spec.name} end`}
                    type="number"
                    value={spec.end ?? 0}
                    disabled={readOnly}
                    onChange={(event) => patchSpec(spec.name, { end: Number(event.target.value) })}
                  />
                  <input
                    aria-label={`${spec.name} step`}
                    type="number"
                    value={spec.step ?? 1}
                    disabled={readOnly}
                    onChange={(event) => patchSpec(spec.name, { step: Number(event.target.value) })}
                  />
                </>
              ) : null}
            </div>
          ))}
          <label>
            Method
            <select aria-label="Optimizer" value={method} disabled={readOnly} onChange={(event) => setMethod(event.target.value as "grid" | "genetic")}>
              <option value="grid">Grid</option>
              <option value="genetic">Genetic</option>
            </select>
          </label>
          {method === "genetic" && (
            <div className="range-row">
              <input aria-label="Population" type="number" value={population} onChange={(event) => setPopulation(Number(event.target.value))} />
              <input aria-label="Generations" type="number" value={generations} onChange={(event) => setGenerations(Number(event.target.value))} />
              <input aria-label="Seed" type="number" value={seed} onChange={(event) => setSeed(Number(event.target.value))} />
            </div>
          )}
          <label>
            Objective
            <select aria-label="Objective" value={objective} disabled={readOnly} onChange={(event) => setObjective(event.target.value)}>
              <option value="NetProfit">Net profit</option>
              <option value="NetProfitOverDrawdown">Net profit / MDD</option>
            </select>
          </label>
          <label className="check">
            <input aria-label="Walk forward" type="checkbox" checked={walkForward} disabled={readOnly} onChange={(event) => setWalkForward(event.target.checked)} />
            Walk forward
          </label>
          {walkForward && (
            <div className="range-row">
              <select aria-label="Walk-forward style" value={walkStyle} onChange={(event) => setWalkStyle(event.target.value)}>
                <option value="Rolling">Rolling</option>
                <option value="Anchored">Anchored</option>
              </select>
              <input aria-label="In-sample months" type="number" value={inSampleMonths} onChange={(event) => setInSampleMonths(Number(event.target.value))} />
              <input aria-label="Out-of-sample months" type="number" value={outSampleMonths} onChange={(event) => setOutSampleMonths(Number(event.target.value))} />
              <input aria-label="Step months" type="number" value={stepMonths} onChange={(event) => setStepMonths(Number(event.target.value))} />
            </div>
          )}
          <label>
            Monte Carlo paths
            <input aria-label="Monte Carlo paths" type="number" min={0} value={monteCarloPaths} disabled={readOnly} onChange={(event) => setMonteCarloPaths(Number(event.target.value))} />
          </label>
          <label>
            Stress multipliers
            <input aria-label="Stress multipliers" value={stressText} placeholder="1,2" disabled={readOnly} onChange={(event) => setStressText(event.target.value)} />
          </label>
          <div className="preset-row">
            <button type="button" disabled={readOnly || !runnable || busy} onClick={() => void onOptimize()}>
              {busy ? "Running…" : "Optimize"}
            </button>
            <button type="button" disabled={!busy} onClick={() => abortRef.current?.abort()}>
              Cancel
            </button>
          </div>
        </div>
      </div>
      {message && <p className="research-message">{message}</p>}
      {result && (
        <div className="research-results">
          <div className="result-tools">
            <span>{result.trials.length} trials</span>
            <select aria-label="Sort trials" value={sortKey} onChange={(event) => setSortKey(event.target.value as typeof sortKey)}>
              <option value="score">Score</option>
              <option value="netProfit">Net profit</option>
              <option value="tradeCount">Trades</option>
            </select>
          </div>
          <table>
            <thead>
              <tr>
                <th>Parameters</th>
                <th>Net</th>
                <th>MDD</th>
                <th>Score</th>
                <th>Trades</th>
              </tr>
            </thead>
            <tbody>
              {sorted.map((trial) => (
                <tr key={formatParams(trial.parameters)}>
                  <td>
                    <button type="button" onClick={() => void applyTrial(trial)}>
                      {formatParams(trial.parameters)}
                    </button>
                  </td>
                  <td>{formatNumber(trial.netProfit)}</td>
                  <td>{formatNumber(trial.maxDrawdown)}</td>
                  <td>{formatNumber(trial.score)}</td>
                  <td>{trial.tradeCount}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {result.heatmap.cells.length > 0 && (
            <div className="heatmap" aria-label="Parameter heatmap">
              <strong>
                {result.heatmap.x ?? "x"} × {result.heatmap.y ?? "score"}
              </strong>
              <div className="heatmap-grid">
                {result.heatmap.cells.map((cell) => (
                  <span key={`${cell.x}-${cell.y}`} title={`${cell.x}, ${cell.y}: ${cell.score}`}>
                    {cell.x}/{cell.y === 0 && !result.heatmap.y ? "" : cell.y} {formatNumber(cell.score)}
                  </span>
                ))}
              </div>
            </div>
          )}
          {result.walkForward.windows.length > 0 && (
            <div>
              <h3>
                WFA {result.walkForward.efficiency == null ? "" : `WFE ${result.walkForward.efficiency.toFixed(2)}`} consistency{" "}
                {((result.walkForward.consistency ?? 0) * 100).toFixed(0)}%
              </h3>
              <table>
                <thead>
                  <tr>
                    <th>Window</th>
                    <th>IS</th>
                    <th>OOS</th>
                  </tr>
                </thead>
                <tbody>
                  {result.walkForward.windows.map((row) => (
                    <tr key={row.index}>
                      <td>{row.index + 1}</td>
                      <td>{formatNumber(row.inSampleNet)}</td>
                      <td>{formatNumber(row.outSampleNet)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
          {result.monteCarlo && (
            <p>
              Monte Carlo MDD p5 {formatNumber(result.monteCarlo.percentile5)} · median {formatNumber(result.monteCarlo.medianDrawdown)} · p95{" "}
              {formatNumber(result.monteCarlo.percentile95)}
            </p>
          )}
          {result.stress.length > 0 && (
            <ul>
              {result.stress.map((row) => (
                <li key={row.name}>
                  {row.name}: {formatNumber(row.netProfit)}
                </li>
              ))}
            </ul>
          )}
        </div>
      )}
    </section>
  );

  function patchSpec(name: string, patch: Partial<InputSpec>) {
    remember(
      settings,
      specs.map((item) => (item.name === name ? { ...item, ...patch } : item)),
    );
  }
}

function storageKey(strategyId: string) {
  return `algotrader.study.${strategyId}`;
}

function mergeSpecs(defaults: InputSpec[], stored?: InputSpec[]) {
  if (!stored) {
    return defaults;
  }
  return defaults.map((item) => stored.find((saved) => saved.name === item.name) ?? item);
}

function fixedInputs(specs: InputSpec[]) {
  return Object.fromEntries(specs.map((spec) => [spec.name, spec.value ?? 0]));
}

function parseMultipliers(text: string) {
  return text
    .split(",")
    .map((part) => Number(part.trim()))
    .filter((value) => Number.isFinite(value) && value > 0);
}

function formatParams(parameters: Record<string, number>) {
  return Object.entries(parameters)
    .map(([name, value]) => `${name}=${value}`)
    .join(", ");
}

function formatNumber(value: number) {
  return new Intl.NumberFormat("en-US", { maximumFractionDigits: 0 }).format(value);
}

function formatBacktest(applied: BacktestResult) {
  if (applied.openPositionProfit !== 0) {
    return `Closed ${formatNumber(applied.closedTradeNet)} · incl. open ${formatNumber(applied.netIncludingOpen)} · ${applied.trades} closed trades`;
  }
  return `Backtest ${formatNumber(applied.netProfit)} · ${applied.trades} trades`;
}
