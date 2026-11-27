import type { MarketBars, SessionInfo, SmokeInfo, StrategyDetails, StrategySummary } from "./types";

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

export async function rerunBacktest(id: string): Promise<void> {
  const response = await fetch("/api/backtests", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ strategyId: id }),
  });
  if (!response.ok) {
    const body = (await response.json().catch(() => null)) as { error?: string } | null;
    throw new ApiError(body?.error ?? response.statusText, response.status);
  }
}
