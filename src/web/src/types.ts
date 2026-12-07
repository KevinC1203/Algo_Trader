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
  closedTradeNet: number | null;
  openPositionProfit: number | null;
  netIncludingOpen: number | null;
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

export interface FubonStatus {
  state: string;
  message: string | null;
  environment: string | null;
  method: string | null;
  accountMasked: string | null;
  activeAccount: string | null;
  accounts: { name: string; account: string; branchNo: string; accountType: string }[];
  remembered: boolean;
}

export interface LoginBody {
  method: "Password" | "ApiKey";
  environment: "Test" | "Production";
  account: string;
  password?: string;
  apiKey?: string;
  certificatePath: string;
  certificatePassword?: string;
  remember: boolean;
  useRememberedSecrets: boolean;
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

export interface StrategyInput {
  name: string;
  value: number;
  min: number | null;
  max: number | null;
  step: number | null;
}

export interface StrategyInputs {
  runnable: boolean;
  inputs: StrategyInput[];
}

export interface StudySettings {
  commissionPerSide: number;
  transactionTaxRate: number;
  slippagePoints: number;
  initialCapital: number;
  intrabarOrderGeneration: boolean;
  maxEntriesPerDirection: number;
  session: string;
}

export interface InputSpec {
  name: string;
  mode: "fixed" | "range";
  value: number | null;
  start: number | null;
  end: number | null;
  step: number | null;
}

export interface TrialRow {
  parameters: Record<string, number>;
  netProfit: number;
  maxDrawdown: number;
  score: number;
  tradeCount: number;
}

export interface ResearchResult {
  combinations: number;
  elapsedMs: number;
  objective: string;
  best: TrialRow | null;
  trials: TrialRow[];
  heatmap: { x: string | null; y: string | null; cells: { x: number; y: number; score: number }[] };
  walkForward: {
    efficiency: number | null;
    consistency: number | null;
    windows: { index: number; inSampleNet: number; outSampleNet: number; parameters: Record<string, number> }[];
    equity: { time: number; equity: number }[];
  };
  monteCarlo: { paths: number; medianDrawdown: number; percentile5: number; percentile95: number } | null;
  stress: { name: string; netProfit: number; extraCost: number }[];
}

export interface BacktestResult {
  strategyId: string;
  netProfit: number;
  closedTradeNet: number;
  openPositionProfit: number;
  netIncludingOpen: number;
  maxDrawdown: number;
  winRate: number;
  trades: number;
  tradeList: TradeDto[];
  markers: MarkerDto[];
}

export interface BarSource {
  id: string;
  label: string;
  symbol: string;
  timeframe: string;
  bars: number;
  streams: number;
  origin: string;
}
