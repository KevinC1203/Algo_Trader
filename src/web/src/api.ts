import type {
  BacktestResult,
  FubonStatus,
  InputSpec,
  LoginBody,
  MarketBars,
  ResearchResult,
  SessionInfo,
  SmokeInfo,
  StrategyDetails,
  StrategyInputs,
  StrategySummary,
  StudySettings,
} from "./types";

export class ApiError extends Error {
  constructor(
    message: string,
    readonly status: number,
  ) {
    super(message);
  }
}

function accessHeaders(readOnly: boolean): HeadersInit {
  return readOnly ? { "X-AlgoTrader-Access": "read-only" } : {};
}

async function read<T>(path: string, readOnly: boolean): Promise<T> {
  const response = await fetch(path, { headers: accessHeaders(readOnly) });
  if (!response.ok) {
    throw new ApiError(`${response.status} ${response.statusText}`, response.status);
  }
  return (await response.json()) as T;
}

export function fetchStrategies(readOnly: boolean): Promise<StrategySummary[]> {
  return read("/api/strategies", readOnly);
}

export function fetchStrategy(id: string, readOnly: boolean): Promise<StrategyDetails> {
  return read(`/api/strategies/${encodeURIComponent(id)}`, readOnly);
}

export function fetchSession(readOnly: boolean): Promise<SessionInfo> {
  return read("/api/session", readOnly);
}

export async function sessionStatus(readOnly: boolean): Promise<FubonStatus> {
  return read("/api/session/status", readOnly);
}

export async function sessionLogin(body: LoginBody, readOnly: boolean): Promise<FubonStatus> {
  const response = await fetch("/api/session/login", {
    method: "POST",
    headers: { ...accessHeaders(readOnly), "Content-Type": "application/json" },
    body: JSON.stringify(body),
  });
  const payload = (await response.json().catch(() => null)) as (FubonStatus & { error?: string }) | null;
  if (!response.ok || !payload) {
    throw new ApiError(payload?.error ?? response.statusText, response.status);
  }
  return payload;
}

export async function sessionLogout(readOnly: boolean): Promise<FubonStatus> {
  const response = await fetch("/api/session/logout?forget=false", { method: "POST", headers: accessHeaders(readOnly) });
  if (!response.ok) {
    throw new ApiError(response.statusText, response.status);
  }
  return (await response.json()) as FubonStatus;
}

export async function sessionReconnect(readOnly: boolean): Promise<FubonStatus> {
  const response = await fetch("/api/session/reconnect", { method: "POST", headers: accessHeaders(readOnly) });
  if (!response.ok) {
    throw new ApiError(response.statusText, response.status);
  }
  return (await response.json()) as FubonStatus;
}

export async function sessionAccount(account: string, readOnly: boolean): Promise<FubonStatus> {
  const response = await fetch("/api/session/account", {
    method: "POST",
    headers: { ...accessHeaders(readOnly), "Content-Type": "application/json" },
    body: JSON.stringify({ account }),
  });
  if (!response.ok) {
    throw new ApiError(response.statusText, response.status);
  }
  return (await response.json()) as FubonStatus;
}

export function fetchSmoke(readOnly: boolean): Promise<SmokeInfo> {
  return read("/api/market/smoke", readOnly);
}

export function fetchMarketBars(symbol: string, transform: string, interval: number, readOnly: boolean): Promise<MarketBars> {
  const query = new URLSearchParams({
    symbol,
    transform,
    interval: String(interval),
  });
  return read(`/api/market/bars?${query.toString()}`, readOnly);
}

export async function importStrategy(file: File, readOnly: boolean): Promise<{ id: string; name: string }> {
  const body = new FormData();
  body.append("file", file);
  const response = await fetch("/api/strategies/import", {
    method: "POST",
    headers: accessHeaders(readOnly),
    body,
  });
  const payload = (await response.json().catch(() => null)) as { id?: string; name?: string; error?: string } | null;
  if (!response.ok || !payload?.id) {
    throw new ApiError(payload?.error ?? response.statusText, response.status);
  }
  return { id: payload.id, name: payload.name ?? payload.id };
}

export async function rerunBacktest(id: string, settings: StudySettings, inputs: Record<string, number>): Promise<BacktestResult> {
  const response = await fetch("/api/backtests", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ strategyId: id, settings, inputs }),
  });
  const body = (await response.json().catch(() => null)) as (BacktestResult & { error?: string }) | null;
  if (!response.ok || !body) {
    throw new ApiError(body?.error ?? response.statusText, response.status);
  }
  return body;
}

export function fetchInputs(id: string, readOnly: boolean): Promise<StrategyInputs> {
  return read(`/api/strategies/${encodeURIComponent(id)}/inputs`, readOnly);
}

export async function runResearch(
  payload: {
    strategyId: string;
    settings: StudySettings;
    inputs: InputSpec[];
    method: "grid" | "genetic";
    objective: string;
    population: number;
    generations: number;
    seed: number;
    walkForward: boolean;
    walkStyle: string;
    inSampleMonths: number;
    outSampleMonths: number;
    stepMonths: number;
    monteCarloPaths: number;
    stressMultipliers: number[];
  },
  signal?: AbortSignal,
): Promise<ResearchResult> {
  const response = await fetch("/api/research/run", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(payload),
    signal,
  });
  const body = (await response.json().catch(() => null)) as (ResearchResult & { error?: string }) | null;
  if (!response.ok || !body) {
    throw new ApiError(body?.error ?? response.statusText, response.status);
  }
  return body;
}

export type StreamStatus = { running: boolean; symbol?: string; source: string; ticksEmitted: number };

export type RunnerStatus = {
  running: boolean;
  strategyId?: string;
  barsEvaluated: number;
  ticksEvaluated: number;
};

export function fetchStreamStatus(readOnly: boolean): Promise<StreamStatus> {
  return read("/api/live/stream/status", readOnly);
}

export type LiveTradingStatus = {
  armed: boolean;
  symbol?: string;
  dailyProfitCurrency: number;
  working: unknown[];
  fubonLinked: boolean;
};

export function fetchLiveTradingStatus(readOnly: boolean): Promise<LiveTradingStatus> {
  return read("/api/live/status", readOnly);
}

export function fetchRunnerStatus(readOnly: boolean): Promise<RunnerStatus> {
  return read("/api/live/runner/status", readOnly);
}

export async function startStream(symbol: string, replaySampleTicks: boolean): Promise<StreamStatus> {
  const response = await fetch("/api/live/stream/start", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ symbol, replaySampleTicks }),
  });
  if (!response.ok) {
    throw new ApiError(response.statusText, response.status);
  }
  return (await response.json()) as StreamStatus;
}

export async function stopStream(): Promise<StreamStatus> {
  const response = await fetch("/api/live/stream/stop", { method: "POST" });
  if (!response.ok) {
    throw new ApiError(response.statusText, response.status);
  }
  return (await response.json()) as StreamStatus;
}

export async function startRunner(strategyId: string, symbol: string, intrabarOrderGeneration: boolean): Promise<RunnerStatus> {
  const response = await fetch("/api/live/runner/start", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ strategyId, symbol, intrabarOrderGeneration, inputs: null }),
  });
  if (!response.ok) {
    throw new ApiError(response.statusText, response.status);
  }
  return (await response.json()) as RunnerStatus;
}

export type TickLiveStatus = {
  running: boolean;
  mode: string;
  trigger: string;
  symbol: string;
  ticksSeen: number;
  ordersSent: number;
  ordersRejected: number;
  killed: boolean;
  feedHealth: string;
  detail: string;
  reconciliation: string;
};

export function fetchTickLive(readOnly: boolean): Promise<TickLiveStatus> {
  return read("/api/live/tick/status", readOnly);
}

export async function startTickLive(body: {
  strategyId: string;
  symbol: string;
  mode: "paper" | "live";
  trigger: "tick" | "bar";
  confirmLive: boolean;
}): Promise<TickLiveStatus> {
  const response = await fetch("/api/live/tick/start", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(body),
  });
  if (!response.ok) {
    const text = await response.text();
    throw new ApiError(text || response.statusText, response.status);
  }
  return (await response.json()) as TickLiveStatus;
}

export async function killLive(): Promise<TickLiveStatus> {
  const response = await fetch("/api/live/kill", { method: "POST" });
  if (!response.ok) {
    throw new ApiError(response.statusText, response.status);
  }
  return (await response.json()) as TickLiveStatus;
}

export async function stopRunner(): Promise<RunnerStatus> {
  const response = await fetch("/api/live/runner/stop", { method: "POST" });
  if (!response.ok) {
    throw new ApiError(response.statusText, response.status);
  }
  return (await response.json()) as RunnerStatus;
}

export function countCombinations(inputs: InputSpec[]): number {
  return inputs.reduce((product, input) => {
    if (input.mode === "fixed") {
      return product;
    }
    const start = input.start ?? 0;
    const end = input.end ?? start;
    const step = input.step ?? 1;
    if (step <= 0 || end < start) {
      return product;
    }
    const count = Math.floor((end - start) / step + 1e-9) + 1;
    return product * Math.max(1, count);
  }, 1);
}
