import { useEffect, useState } from "react";
import { ImportFailure, importStrategyText } from "./api";

type Language = "auto" | "pine" | "powerlanguage";

type Props = {
  open: boolean;
  readOnly: boolean;
  onClose: () => void;
  onImported: (id: string) => void;
};

const timeframes = ["1 min", "5 min", "15 min", "60 min"];

export function NewStrategyDialog({ open, readOnly, onClose, onImported }: Props) {
  const [name, setName] = useState("");
  const [symbol, setSymbol] = useState("TXF");
  const [timeframe, setTimeframe] = useState("1 min");
  const [language, setLanguage] = useState<Language>("auto");
  const [fileName, setFileName] = useState("");
  const [source, setSource] = useState("");
  const [errors, setErrors] = useState<string[]>([]);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    if (!open) {
      return;
    }
    function onKey(event: KeyboardEvent) {
      if (event.key === "Escape") {
        onClose();
      }
    }
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [open, onClose]);

  if (!open) {
    return null;
  }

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
      setName("");
      onImported(created.id);
      onClose();
    } catch (error) {
      setErrors(error instanceof ImportFailure ? error.lines : [error instanceof Error ? error.message : "匯入失敗。"]);
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="login-overlay" role="presentation" onMouseDown={(event) => { if (event.target === event.currentTarget) onClose(); }}>
      <div className="login-card strategy-dialog" role="dialog" aria-modal="true" aria-labelledby="new-strategy-title">
        <header className="dialog-head">
          <h2 id="new-strategy-title">新增策略</h2>
          <button type="button" className="dialog-close" aria-label="關閉" onClick={onClose}>×</button>
        </header>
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
          <textarea value={source} disabled={readOnly} spellCheck={false} rows={8} onChange={(event) => setSource(event.target.value)} />
        </label>
        {errors.length > 0 && (
          <ul className="import-errors" role="alert">
            {errors.map((line) => <li key={line}>{line}</li>)}
          </ul>
        )}
        <div className="dialog-actions">
          <button type="button" className="secondary" onClick={onClose}>取消</button>
          <button type="button" className="primary" disabled={readOnly || busy || !source.trim()} onClick={() => void onSubmit()}>匯入</button>
        </div>
      </div>
    </div>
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
