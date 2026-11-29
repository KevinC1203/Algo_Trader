import { useState } from "react";

export interface FubonAccount {
  name: string;
  account: string;
  branchNo: string;
  accountType: string;
}

export interface FubonStatus {
  state: "LoggedOut" | "LoggingIn" | "Connected" | "Error" | string;
  message: string | null;
  environment: string | null;
  method: string | null;
  accountMasked: string | null;
  activeAccount: string | null;
  accounts: FubonAccount[];
  remembered: boolean;
}

interface LoginScreenProps {
  status: FubonStatus;
  readOnly: boolean;
  onClose: () => void;
  onLogin: (body: LoginBody) => Promise<void>;
  onLogout: () => Promise<void>;
  onReconnect: () => Promise<void>;
  onSelectAccount: (account: string) => Promise<void>;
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

export function LoginScreen({ status, readOnly, onClose, onLogin, onLogout, onReconnect, onSelectAccount }: LoginScreenProps) {
  const [method, setMethod] = useState<"Password" | "ApiKey">("Password");
  const [environment, setEnvironment] = useState<"Test" | "Production">("Test");
  const [account, setAccount] = useState("");
  const [password, setPassword] = useState("");
  const [apiKey, setApiKey] = useState("");
  const [certificatePath, setCertificatePath] = useState("");
  const [certificatePassword, setCertificatePassword] = useState("");
  const [remember, setRemember] = useState(false);
  const [error, setError] = useState("");
  const futures = status.accounts.filter((item) => item.accountType.toLowerCase() === "futopt");

  async function browse() {
    const bridge = (window as unknown as { chrome?: { webview?: { hostObjects?: { algotrader?: { PickCertificate?: () => Promise<string> } } } } })
      .chrome?.webview?.hostObjects?.algotrader;
    const picked = await bridge?.PickCertificate?.();
    if (picked) {
      setCertificatePath(picked);
    }
  }

  async function submit(useRememberedSecrets: boolean) {
    setError("");
    try {
      await onLogin({
        method,
        environment,
        account,
        password: method === "Password" ? password : undefined,
        apiKey: method === "ApiKey" ? apiKey : undefined,
        certificatePath,
        certificatePassword,
        remember,
        useRememberedSecrets,
      });
      setPassword("");
      setApiKey("");
      setCertificatePassword("");
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "Login failed.");
    }
  }

  return (
    <div className="login-overlay" role="dialog" aria-label="Fubon login">
      <form
        className="login-card"
        onSubmit={(event) => {
          event.preventDefault();
          void submit(false);
        }}
      >
        <p className="eyebrow">Fubon Neo</p>
        <h2>Login</h2>
        <p className={`login-state state-${status.state}`}>{label(status)}</p>
        {readOnly ? (
          <p>Read-only monitoring cannot log in or show secrets. Local charts stay available.</p>
        ) : (
          <>
            <div className="preset-row">
              <button type="button" className={method === "Password" ? "selected" : ""} onClick={() => setMethod("Password")}>
                Password
              </button>
              <button type="button" className={method === "ApiKey" ? "selected" : ""} onClick={() => setMethod("ApiKey")}>
                API key
              </button>
              <button type="button" className={environment === "Test" ? "selected" : ""} onClick={() => setEnvironment("Test")}>
                Test
              </button>
              <button type="button" className={environment === "Production" ? "selected" : ""} onClick={() => setEnvironment("Production")}>
                Production
              </button>
            </div>
            <label>
              Account
              <input aria-label="Fubon account" value={account} onChange={(event) => setAccount(event.target.value)} autoComplete="off" />
            </label>
            {method === "Password" ? (
              <label>
                Password
                <input aria-label="Fubon password" type="password" value={password} onChange={(event) => setPassword(event.target.value)} autoComplete="off" />
              </label>
            ) : (
              <label>
                API key
                <input aria-label="Fubon API key" type="password" value={apiKey} onChange={(event) => setApiKey(event.target.value)} autoComplete="off" />
              </label>
            )}
            <label>
              Certificate
              <span className="cert-row">
                <input aria-label="Certificate path" value={certificatePath} onChange={(event) => setCertificatePath(event.target.value)} />
                <button type="button" onClick={() => void browse()}>Browse</button>
              </span>
            </label>
            <label>
              Certificate password
              <input
                aria-label="Certificate password"
                type="password"
                value={certificatePassword}
                onChange={(event) => setCertificatePassword(event.target.value)}
                autoComplete="off"
              />
            </label>
            <label className="check">
              <input aria-label="Remember secrets" type="checkbox" checked={remember} onChange={(event) => setRemember(event.target.checked)} />
              Remember on this Windows profile
            </label>
            {error && <p className="banner error">{error}</p>}
            <div className="preset-row">
              <button type="submit" disabled={status.state === "LoggingIn"}>
                {status.state === "LoggingIn" ? "Logging in…" : "Login"}
              </button>
              <button type="button" onClick={() => void submit(true)} disabled={!status.remembered}>
                Use remembered
              </button>
              <button type="button" onClick={() => void onReconnect()}>
                Reconnect
              </button>
              <button type="button" onClick={() => void onLogout()}>
                Logout
              </button>
            </div>
            {futures.length > 0 && (
              <label>
                Futures account
                <select
                  aria-label="Futures account"
                  value={status.activeAccount ?? ""}
                  onChange={(event) => void onSelectAccount(event.target.value)}
                >
                  {futures.map((item) => (
                    <option key={item.account} value={item.account}>
                      {item.branchNo}-{item.account} {item.name}
                    </option>
                  ))}
                </select>
              </label>
            )}
          </>
        )}
        <button type="button" onClick={onClose}>
          Continue offline
        </button>
      </form>
    </div>
  );
}

function label(status: FubonStatus) {
  if (status.state === "Connected") {
    return `Connected ${status.accountMasked ?? ""} ${status.activeAccount ?? ""}`.trim();
  }
  if (status.state === "LoggingIn") {
    return "Logging in";
  }
  if (status.state === "Error") {
    return status.message ?? "Error";
  }
  return "Logged out";
}
