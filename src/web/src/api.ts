import type { SessionInfo, StrategyDetails, StrategySummary } from "./types";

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
