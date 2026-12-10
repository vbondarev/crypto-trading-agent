"""Freeze retained exits on synthetic controls and the verified SOLUSDT annual archive."""

import argparse
from copy import deepcopy
import csv
import hashlib
import io
import json
from pathlib import Path
import tempfile
from unittest.mock import patch

from history_fixture import oracle
from s01_replay import MINUTE, ORACLE_SHA, read_json, sha256, write_json


ARCHIVE = {
    "manifest": ("exit-retention/bybit/manifest.json", "33b6eebdd6045400a3e83180d154a7a2366015318f843d88518a0502e4857f41"),
    "signals": ("simulator-reference/entry-signals.csv", "8aa07667314556947d9fc59635f8daeb4166a606ca022552c97581c02fb24f79"),
    "plan": ("annual-exit-matrix/plan.json", "cfad1021a2bf653210fc9af837a9168ab48dd03fdd3912f1f0523bf702849a18"),
    "warm": ("annual-exit-matrix/hourly-warmup.json", "0e60ef95194f14920f599948c29b3b2786941efc9e0c5f0f9e8988de38fb1d2f"),
}
WINDOWS = {
    "annual": (1796137200000, 1788274800000, 257),
    "two-days": (1764774000000, 1764687600000, 2),
    "seven-days": (1765206000000, 1764903600000, 5),
}
START = 1764601200000


def engine():
    return dict(deposit_usdt=100, leverage=1, maker_fee=0, taker_fee=0, offsets=[0], weights=[1],
                mode="SIMPLE", side=1, stop=.05, slippage=0, reinvest=0, allow_entry_on_exit_bar=False,
                exit="fixed", pnl=.01)


def instrument(interval=480):
    return {"priceFilter": {"tickSize": ".01"}, "fundingInterval": interval,
            "lotSizeFilter": {"qtyStep": ".01", "minOrderQty": ".01"}}


def rules():
    return dict(reference_horizon_days=7, strong_reference_peak_usdt=3, loss_limit_usdt=6, drawdown_limit_usdt=10,
                mean_giveback_limit_usdt=1, minimum_strong_observations=1, strong_median_missed_limit_usdt=5)


def price_rule(operator, value, tf=1, name="Candle", **parameters):
    return [[dict(left=dict(name=name, tf=tf, method="closed", **parameters), operator=operator,
                  right=dict(name="Constant", value=value))]]


def base_plan(split, expected_count=2):
    return dict(validation_start_ms=split, filters={},
                pairs=[dict(id="pair", entry_id="entry", expected_signals=expected_count, engine=engine())],
                take_profits=[dict(id="near", engine=dict(exit="fixed", pnl=.01)),
                              dict(id="far", engine=dict(exit="fixed", pnl=.03))],
                protections=[dict(id="regular")], rules=rules())


def csv_content(headers, rows):
    output = io.StringIO(newline="")
    writer = csv.DictWriter(output, fieldnames=headers, lineterminator="\n")
    writer.writeheader()
    writer.writerows(rows)
    return output.getvalue()


def dataset(label, prices, signals, plan, *, marks=None, fixed=None, start=MINUTE, funding=None):
    rows = []
    for i, price in enumerate(prices):
        values = [price] * 4 if isinstance(price, (float, int)) else price
        rows.append([start + i * MINUTE, *values, 1, values[3]])
    mark_rows = [row[:5] for row in rows] if marks is None else marks
    entries = [dict(entry_id="entry", signal_close_ms=time, signal_close_usdt=rows[(time - start) // MINUTE - 1][4])
               for time in signals]
    csv_text = "\ufeff" + csv_content(["entry_id", "signal_close_ms", "signal_close_usdt"], entries)
    return dict(label=label, start=start, end=start + len(rows) * MINUTE, rows=rows, marks=mark_rows,
                funding=funding or {}, instrument=instrument(), warm={}, plan=plan, signalsCsv=csv_text, fixed=fixed)


def synthetic():
    prices = [100, 102, 104, 95, 100, 100, 101, 102, 100, 100]
    plan = base_plan(6 * MINUTE)
    regular = dataset("train-and-validation", prices, [2 * MINUTE, 7 * MINUTE], plan)
    yield regular
    yield dataset("accepted-validation", [100, 102, 104, 95, 100, 100, 102, 104, 95, 100],
                  [2 * MINUTE, 7 * MINUTE], base_plan(6 * MINUTE))
    adverse = deepcopy(regular)
    adverse["label"] = "adverse-validation"
    adverse["marks"][7][3] = 80
    yield adverse
    empty = dataset("no-validation-signals", prices, [2 * MINUTE], base_plan(6 * MINUTE, 1))
    yield empty
    none = deepcopy(regular)
    none["label"] = "no-training-selection"
    none["plan"]["rules"]["minimum_strong_observations"] = 20
    yield none
    tie = deepcopy(regular)
    tie["label"] = "stable-ranking-tie"
    tie["plan"]["take_profits"].append(dict(id="same-far", engine=dict(exit="fixed", pnl=.03)))
    yield tie
    plan = base_plan(6 * MINUTE)
    plan["filters"] = {
        "macd": price_rule("lt", 103, 1, source="CLOSE"),
        "early": price_rule("lt", 98, 1, source="CLOSE"),
        "unavailable": price_rule("lt", 50, 1, name="Relative Strength Index", period=80),
    }
    plan["take_profits"].extend([
        dict(id="partial", engine=dict(exit="partial", take_profits=[dict(offset=.01, share=.5), dict(offset=.06, share=.5)])),
        dict(id="signal", engine=dict(exit="indicator", pnl=None), indicator="macd"),
        dict(id="undefined", engine=dict(exit="indicator", pnl=None), indicator="unavailable"),
    ])
    plan["protections"].append(dict(id="early", indicator="early", offset=-.02))
    yield dataset("takes-stops-and-coverage", [100, 102, 104, 97, 100, 100, 104, 99, 101, 100], [2 * MINUTE, 7 * MINUTE], plan)
    fixed = dict(engine=dict(engine(), stop=.02), targets=[.01, .05], reference_horizon_minutes=5,
                 strong_continuation_usdt=3)
    yield dataset("shared-reference-stop", [100, 102, 104, 103, 99, 98], [2 * MINUTE], None, fixed=fixed)
    short_horizon = dict(fixed, reference_horizon_minutes=1)
    yield dataset("exit-after-reference", [100, 100, 102, 107, 108, 108], [2 * MINUTE], None, fixed=short_horizon)
    upper = [100, 102, 104, 105, 106, 107]
    yield dataset("cutoff-censored", upper, [2 * MINUTE], None, fixed=dict(fixed, reference_horizon_minutes=20))
    yield from coverage_regressions()


def coverage_regressions():
    prices = [100, 102, 104, 95] + [100] * 12 + [100, 102, 104, 95, 100]
    for reject in (False, True):
        plan = base_plan(17 * MINUTE, 3 if reject else 2)
        plan["filters"] = {"guard": price_rule("gt", 30000, 8, source="CLOSE")}
        plan["protections"] = [dict(id="guard", indicator="guard", offset=-.02)]
        adjusted = prices[:-1] + [20000] if reject else prices
        signals = [2 * MINUTE, 18 * MINUTE]
        if reject:
            signals.append(22 * MINUTE)
        label = "incomplete-validation-and-rejected-order" if reject else "incomplete-validation"
        yield dataset(label, adjusted, signals, plan)

    for alternate in (False, True):
        plan = base_plan(6 * MINUTE)
        plan["filters"] = {"guard": price_rule("lt", 0, name="Relative Strength Index", period=80)}
        plan["protections"] = [dict(id="guard", indicator="guard", offset=-.02)]
        # Place the otherwise eligible incomplete candidate first, ahead of the same profit.
        if alternate:
            plan["protections"].append(dict(id="covered"))
        label = "incomplete-train-with-alternative" if alternate else "incomplete-train-only"
        yield dataset(label, [100, 102, 104, 95, 100, 100, 101, 102, 100, 100],
                      [2 * MINUTE, 7 * MINUTE], plan)


def data_from(value):
    rows = value["rows"]
    marks = value["marks"]
    funding = {int(stamp): rate for stamp, rate in value["funding"].items()}
    item = value["instrument"]
    warm = {int(key): bars for key, bars in value["warm"].items()}
    return rows, marks, funding, item, warm


def trade_csv(path):
    if not path.exists():
        return []
    with path.open(encoding="utf-8", newline="") as file:
        return list(csv.DictReader(file))


def expected(value):
    from simulator.exit_matrix import run
    from simulator.retention import compare, read_entry_signals

    rows, marks, funding, instrument_info, warm = data_from(value)
    with tempfile.TemporaryDirectory() as work:
        root = Path(work)
        path = root / "input.json"
        plan = root / "plan.json"
        signals_path = root / "entries.csv"
        out = root / "out"
        signals_path.write_bytes(value["signalsCsv"].encode("utf-8"))
        if value["fixed"]:
            out.mkdir()
            signals, signal_sha = read_entry_signals(signals_path, "entry", rows, value["start"], value["end"])
            results, paired = compare(([row[:5] for row in rows], marks, funding, instrument_info), signals,
                                      value["start"], value["end"], value["fixed"], out)
            return dict(results=results, pairedRetention=paired, signalSha256=signal_sha,
                        trades={name: trade_csv(out / f"{name}-trades.csv") for name in ("near", "far")},
                        equity={name: trade_csv(out / f"{name}-equity.csv") for name in ("near", "far")})
        path.write_text(json.dumps(dict(market="fixture", period=dict(start_ms=value["start"], end_ms=value["end"]),
                                        source="fixture", retrieved_utc="fixture", data=dict(warm={}))), encoding="utf-8")
        plan.write_text(json.dumps(value["plan"]), encoding="utf-8")
        with patch("simulator.exit_matrix.load_data", return_value=(rows, marks, funding, instrument_info, warm, {})):
            run(path, signals_path, plan, out)
        result = read_json(out / "results.json")
        return dict(pairs=result["pairs"], matrix=trade_csv(out / "matrix.csv"), trades=trade_csv(out / "trades.csv"),
                    signalSha256=result["signal_sha256"],
                    windows=result["windows"], combinations=result["combinations_per_pair"], funding=result["funding_records"])


def history(data, root):
    files = {name: root / info[0] for name, info in ARCHIVE.items()}
    for name, path in files.items():
        if sha256(path) != ARCHIVE[name][1]:
            raise ValueError(f"Unverified annual SOLUSDT input: {name}")
    manifest = read_json(files["manifest"])
    plan = read_json(files["plan"])
    plan["pairs"] = plan["pairs"][:1]
    manifest["data"]["warm"].update(plan["warm"])
    rows, marks, funding, instrument_info, warm, evidence = data.load_data(manifest, files["manifest"].parent)
    if len(rows) != 525601 or len(marks) != 525601 or len(funding) != 1095 or len(evidence) != 1060:
        raise ValueError("Unexpected annual source inventory")
    csv_bytes = files["signals"].read_bytes()
    reader = csv.DictReader(io.StringIO(csv_bytes.decode("utf-8-sig"), newline=""))
    saved = list(reader)
    source_inventory = {Path(path).relative_to(root).as_posix(): dict(sha256=digest, bytes=Path(path).stat().st_size)
                        for path, digest in evidence.items()}
    for name, file in files.items():
        source_inventory[file.relative_to(root).as_posix()] = dict(sha256=ARCHIVE[name][1], bytes=file.stat().st_size)
    values = {}
    for label, (end, split, count) in WINDOWS.items():
        last = 1 + (end - START) // MINUTE
        active_plan = deepcopy(plan)
        active_plan["validation_start_ms"] = split
        active_plan["pairs"][0]["expected_signals"] = count
        active_signals = csv_bytes.decode("utf-8") if label == "annual" else csv_content(
            reader.fieldnames, [row for row in saved if START < int(row["signal_close_ms"]) <= end])
        values[label] = dict(label=label, start=START, end=end, rows=rows[:last], marks=marks[:last],
                             funding={stamp: rate for stamp, rate in funding.items() if stamp < end},
                             instrument=instrument_info, warm=warm, plan=active_plan, signalsCsv=active_signals, fixed=None)
    return values, source_inventory


def generate(data, target, archive):
    target.mkdir(parents=True, exist_ok=True)
    windows, hashes, sources = {}, {}, {}
    if archive is None:
        path = target / "small.json"
        write_json(path, [dict(input=value, expected=expected(value)) for value in synthetic()])
        hashes[path.name] = sha256(path)
    else:
        cases, sources = history(data, archive)
        for label, value in cases.items():
            output = expected(value)
            if label == "annual":
                pair, = output["pairs"]
                if [len(pair["windows"][key]) for key in ("train", "validation", "year")] != [12, 1, 1]:
                    raise ValueError("No equivalent annual train/validation/year selection")
            path = target / f"{label}.json"
            path.write_text(json.dumps(value, separators=(",", ":"), allow_nan=False) + "\n", encoding="utf-8", newline="\n")
            result = target / f"{label}-expected.json"
            write_json(result, output)
            hashes.update({file.name: sha256(file) for file in (path, result)})
            windows[label] = dict(start=value["start"], end=value["end"], minutes=len(value["rows"])-1, funding=len(value["funding"]),
                                  signals=value["plan"]["pairs"][0]["expected_signals"], warm=len(value["warm"].get(60, [])),
                                  split=value["plan"]["validation_start_ms"],
                                  signalSha256=hashlib.sha256(value["signalsCsv"].encode("utf-8")).hexdigest())
    write_json(target / "manifest.json", dict(pythonCommit=ORACLE_SHA, windows=windows, sources=sources, fixtureSha256=hashes))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", required=True, type=Path)
    parser.add_argument("--archive", type=Path)
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as checkout:
        generate(oracle(Path(checkout)), args.out, args.archive)
