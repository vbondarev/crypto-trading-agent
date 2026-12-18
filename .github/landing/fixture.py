"""Edit only the offline copy of a stopped, disposable Compose test database."""
import json
import sqlite3
import sys

mode, path = sys.argv[1:]
db = sqlite3.connect(path)
with db:
    if mode == "history":
        for symbol, body in [("BADUSDT", "{"), ("EARLYUSDT", None)]:
            if body is None:
                original, = db.execute(
                    "SELECT body FROM candles WHERE symbol='SOLUSDT' ORDER BY opened DESC LIMIT 1"
                ).fetchone()
                body = json.dumps(dict(json.loads(original), symbol=symbol))
            db.execute("INSERT INTO candles(symbol,opened,body) VALUES(?,?,?)",
                       (symbol, 1704056400000, body))
    elif mode == "archive":
        template, = db.execute("SELECT record FROM research ORDER BY rowid DESC LIMIT 1").fetchone()
        for index, item in enumerate(json.loads(sys.stdin.buffer.read().decode("utf-8"))):
            run = {**json.loads(template), **item}
            run.update(probe=False, active=False, version=0)
            db.execute("INSERT OR REPLACE INTO research VALUES(?,?,?,0,?)",
                       (run["id"], f"fixture-{index}", "test", json.dumps(run)))
            db.execute("INSERT OR REPLACE INTO ownership VALUES(?,?,?)",
                       (run["id"], "fixture:ci", "0" * 32))
    else:
        row, = db.execute("SELECT record FROM research WHERE active=1").fetchone()
        run = json.loads(row)
        if mode == "incompatible":
            run["apiVersion"] = "unsupported"
        elif mode == "obsolete":
            run["instructionVersion"] = "0" * 64
        else:
            raise ValueError(mode)
        db.execute("UPDATE research SET record=? WHERE id=?", (json.dumps(run), run["id"]))
db.execute("PRAGMA wal_checkpoint(TRUNCATE)")
db.close()
