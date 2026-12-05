import { useMemo, useState } from "react";
import { deleteStrategy, ImportFailure, importStrategyText } from "./api";
import type { StrategySummary } from "./types";

type Language = "auto" | "pine" | "powerlanguage";

type Props = {
  strategies: StrategySummary[];
  selectedId: string;
  readOnly: boolean;
  onImported: (id: string) => void;
  onSelect: (id: string) => void;
  onDeleted: (id: string) => void;
};

const timeframes = ["1 min", "5 min", "15 min", "60 min"];

export function StrategyImportDock({ strategies, selectedId, readOnly, onImported, onSelect, onDeleted }: Props) {
  const [open, setOpen] = useState(false);
  const [name, setName] = useState("");
  const [symbol, setSymbol] = useState("TXF");
  const [timeframe, setTimeframe] = useState("1 min");
  const [language, setLanguage] = useState<Language>("auto");
  const [fileName, setFileName] = useState("");
  const [source, setSource] = useState("");
  const [errors, setErrors] = useState<string[]>([]);
  const [busy, setBusy] = useState(false);
  const imported = useMemo(() => strategies.filter((item) => item.engine === "imported"), [strategies]);

  async function onFile(file: File) {
    const text = await file.text();
    setFileName(file.name);
    setSource(text);
    if (!name.trim()) {
      setName(file.name.replace(/\.[^.]+$/, ""));
    }
    setLanguage(guessLanguage(file.name, text));
    setErrors([]);
  }

  async function onSubmit() {
    if (readOnly) {
      return;
    }
    setBusy(true);
    setErrors([]);
    try {
      const created = await importStrategyText({
        name: name.trim(),
        symbol: symbol.trim() || "TXF",
        timeframe,
        language: language === "auto" ? "" : language,
        fileName,
        source,
      });
      setSource("");
      setFileName("");
      onImported(created.id);
    } catch (error) {
      setErrors(error instanceof ImportFailure ? error.lines : [error instanceof Error ? error.message : "匯入失敗。"]);
    } finally {
      setBusy(false);
    }
  }

  async function onDelete(item: StrategySummary) {
    if (readOnly) {
      return;
    }
    if (!window.confirm(`確定刪除「${item.name}」？此動作無法復原。`)) {
      return;
    }
    setBusy(true);
    try {
      await deleteStrategy(item.id);
      onDeleted(item.id);
    } catch (error) {
      setErrors([error instanceof Error ? error.message : "無法刪除。"]);
    } finally {
      setBusy(false);
    }
  }

  return (
    <aside className={open ? "import-dock open" : "import-dock"}>
      <button type="button" className="import-dock-toggle" aria-expanded={open} onClick={() => setOpen((value) => !value)}>
        {open ? "收合" : "新增策略"}
      </button>
      {open && (
        <div className="import-dock-body">
          <h2>匯入策略</h2>
          <label>
            語言
            <select value={language} disabled={readOnly} onChange={(event) => setLanguage(event.target.value as Language)}>
              <option value="auto">自動判斷</option>
              <option value="pine">Pine Script</option>
              <option value="powerlanguage">PowerLanguage</option>
            </select>
          </label>
          <label>
            策略名稱
            <input value={name} disabled={readOnly} onChange={(event) => setName(event.target.value)} />
          </label>
          <label>
            商品
            <input value={symbol} disabled={readOnly} onChange={(event) => setSymbol(event.target.value)} />
          </label>
          <label>
            週期
            <select value={timeframe} disabled={readOnly} onChange={(event) => setTimeframe(event.target.value)}>
              {timeframes.map((item) => <option key={item} value={item}>{item}</option>)}
            </select>
          </label>
          <label className="import-file">
            上傳檔案
            <input
              type="file"
              accept=".pine,.pla,.txt,.els,.el"
              disabled={readOnly}
              onChange={(event) => {
                const file = event.target.files?.[0];
                event.target.value = "";
                if (file) {
                  void onFile(file);
                }
              }}
            />
          </label>
          {fileName && <p className="muted">{fileName}</p>}
          <label className="import-source">
            策略原文
            <textarea value={source} disabled={readOnly} spellCheck={false} rows={10} onChange={(event) => setSource(event.target.value)} />
          </label>
          <button type="button" className="primary" disabled={readOnly || busy || !source.trim()} onClick={() => void onSubmit()}>
            匯入策略
          </button>
          {errors.length > 0 && (
            <ul className="import-errors" role="alert">
              {errors.map((line) => <li key={line}>{line}</li>)}
            </ul>
          )}
          <h3>已匯入</h3>
          {imported.length === 0 ? <p className="muted">尚無匯入策略</p> : (
            <ul className="import-list">
              {imported.map((item) => (
                <li key={item.id}>
                  <button type="button" className={item.id === selectedId ? "selected" : ""} onClick={() => onSelect(item.id)}>
                    <span>{item.name}</span>
                    <span className="muted">{item.symbol} · {item.timeframe}</span>
                  </button>
                  <button type="button" className="secondary" disabled={readOnly || busy} onClick={() => void onDelete(item)}>
                    刪除
                  </button>
                </li>
              ))}
            </ul>
          )}
        </div>
      )}
    </aside>
  );
}

function guessLanguage(fileName: string, content: string): Language {
  const lower = fileName.toLowerCase();
  if (lower.endsWith(".pine") || content.includes("//@version") || content.includes("strategy(")) {
    return "pine";
  }
  if (lower.endsWith(".pla") || lower.endsWith(".els") || lower.endsWith(".el")) {
    return "powerlanguage";
  }
  return "auto";
}
