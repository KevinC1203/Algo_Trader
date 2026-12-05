"""JSON-lines bridge for pine2py LiveSession. One JSON object per line on stdin and stdout.

ops: init, warmup, bar, tick, fill, stop
This process never talks to a broker.
"""
from __future__ import annotations

import json
import sys


def main() -> int:
    session = None
    for raw in sys.stdin:
        line = raw.strip()
        if not line:
            continue
        try:
            msg = json.loads(line)
            op = msg.get("op")
            if op == "init":
                session = start(msg)
                emit({"op": "ready", "mode": msg.get("mode", "Tick")})
            elif op == "warmup":
                bars = [bar(item) for item in msg.get("bars") or []]
                session.warmup({msg.get("seriesId") or "Data1": bars})
                # Warmup primes indicator history. Drop the theoretical position and
                # resting orders so the first live signal is a real paper order.
                flatten_after_warmup(session)
                emit({"op": "ok", "bars": len(bars)})
            elif op == "bar":
                emit({"op": "intents", "intents": [intent(i) for i in session.on_bar(msg.get("seriesId", "Data1"), bar(msg))]})
            elif op == "tick":
                emit({"op": "intents", "intents": [intent(i) for i in session.on_tick(msg.get("seriesId", "Data1"), msg)]})
            elif op == "fill":
                session.on_fill(msg)
                emit({"op": "ok"})
            elif op == "stop":
                emit({"op": "bye"})
                return 0
            else:
                emit({"op": "error", "detail": f"unknown op {op}"})
        except Exception as exc:  # noqa: BLE001 — the host must see the failure and keep running
            emit({"op": "error", "detail": str(exc)})
    return 0


def start(msg: dict):
    from pine2py import load_script
    from pine2py.runtime import Engine, SymbolInfo
    from pine2py.runtime.live import LiveConfig, LiveSession, SeriesSpec

    source = msg.get("source") or ""
    script = load_script(source, "strategy.pine")
    symbol = msg.get("symbol") or "TX"
    sym = SymbolInfo(ticker=symbol, timezone=msg.get("timezone") or "Asia/Taipei", mintick=float(msg.get("mintick") or 1), pointvalue=float(msg.get("pointValue") or 1))
    engine = Engine(script, sym)
    session = LiveSession(engine=engine)
    spec = SeriesSpec(msg.get("seriesId") or "Data1", str(msg.get("timeframe") or "1"), symbol)
    session.initialize(LiveConfig(
        strategyId=msg.get("strategyId") or "pine",
        symbols=[symbol],
        series=[spec],
        mode=msg.get("mode") or "Tick",
        maxBarsBack=int(msg.get("maxBarsBack") or 50),
        pointValue=float(msg.get("pointValue") or 1),
        sessionTemplateId=msg.get("sessionTemplateId") or "24x7",
        stopMode=msg.get("stopMode") or "Local",
        timezone=msg.get("timezone") or "Asia/Taipei",
    ))
    return session


def bar(msg: dict):
    from pine2py.runtime.live import Bar

    return Bar(
        int(msg["time"]),
        float(msg["open"]),
        float(msg["high"]),
        float(msg["low"]),
        float(msg["close"]),
        float(msg.get("volume") or 0),
    )


def intent(item) -> dict:
    from pine2py.runtime.live import intent_dict

    data = intent_dict(item)
    data["kind"] = data.get("kind") or data.get("Kind") or "order"
    return data


def flatten_after_warmup(session) -> None:
    broker = session.engine.broker
    for name in ("open", "pending", "closed", "ledger"):
        bucket = getattr(broker, name, None)
        if hasattr(bucket, "clear"):
            bucket.clear()
    session._need_announce_resting = False
    session._by_oid.clear()


def emit(payload: dict) -> None:
    sys.stdout.write(json.dumps(payload, separators=(",", ":")) + "\n")
    sys.stdout.flush()


if __name__ == "__main__":
    raise SystemExit(main())
