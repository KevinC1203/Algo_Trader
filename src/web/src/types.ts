export interface StrategySummary {
  id: string;
  name: string;
  symbol: string;
  timeframe: string;
  engine: "native" | "powerlanguage" | string;
  status: string;
  description: string;
  netProfit: number | null;
  tradeCount: number | null;
  windowNote: string;
}

export interface BarDto {
  time: number;
  open: number;
  high: number;
  low: number;
  close: number;
  volume: number;
}

export interface MarkerDto {
  name: string;
  kind: "entry" | "exit";
  side: "long" | "short" | "flat";
  time: number;
  price: number;
}

export interface StrategyDetails extends StrategySummary {
  bars: BarDto[];
  markers: MarkerDto[];
}

export interface SessionInfo {
  readOnly: boolean;
}
