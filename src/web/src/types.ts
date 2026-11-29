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

export interface TradeDto {
  tradeNumber: number;
  side: string;
  entrySignal: string;
  exitSignal: string;
  entryTime: number;
  exitTime: number;
  entryPrice: number;
  exitPrice: number;
  quantity: number;
  profit: number;
}

export interface StrategyDetails extends StrategySummary {
  bars: BarDto[];
  markers: MarkerDto[];
  trades: TradeDto[];
  winRate: number | null;
  maxDrawdown: number | null;
}

export interface SessionInfo {
  readOnly: boolean;
}

export interface MarketBars {
  approximatedFromMinuteBars: boolean;
  bars: BarDto[];
}

export interface SmokeInfo {
  credentialsPresent: boolean;
  authenticated: boolean;
  detail: string;
  marketState: string;
  oneMinuteBars: number;
}
