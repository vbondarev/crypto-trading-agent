"""Freeze the pinned Veles comparison against synthetic and archived evidence."""

import argparse
import ast
import csv
from copy import deepcopy
from datetime import datetime, timedelta, timezone
from decimal import Decimal
import hashlib
import inspect
import io
import json
from pathlib import Path
import tempfile

from money_replay import ArchiveEvidenceError
from s01_replay import ORACLE_SHA, read_json, sha256, use_oracle, write_json
from history_fixture import oracle


ARCHIVES = {
    "xrp-long": {
        "summary.json": ("long-rsi4h-per-group-20261127/veles-2011690538.json", "6200b18168413f8e9a5a7da1f29d6dac61d4b69e98dffde61c0dfe7fbac7849b"),
        "journal.csv": ("long-rsi4h-per-group-20261127/veles-2011690538-deals.csv", "a3e122d0a392b0fd66fede5c6001c56b9a5143493523b5124ed1b647a04aa2cb"),
        "local.json": ("long-rsi4h-per-group-20261127/replay/results.json", "492ed46e7b77fbf152ec61a4b30fc71bf4ce83670c5c2f7336b9a30e1bbac46b"),
        "configured-trades.csv": ("long-rsi4h-per-group-20261127/replay/configured-trades.csv", "645ea87b5ba01baa3264dd21f896e28af35e4a2d3f59fa3c8d46506f9341e789"),
    },
    "xrp-short": {
        "summary.json": ("entry-minstops-20261127/veles-2011667297.json", "ebb520e7a04a55098f4ab6a2db977597439f00ae4f46cf0aa1d2bebad6117c35"),
        "journal.csv": ("simulator-refactor-20261127/veles-2011667297-deals.csv", "fccefc98da30a64ed8cbbcdd8079f3f4b51c4a362a948fbaf1edaa305aee7dbc"),
        "local.json": ("simulator-refactor-20261127/replay/results.json", "fca6f7f71c217ce860db14499ece653189ecd3748991bec42d4889552f561c2a"),
        "synchronized-trades.csv": ("simulator-refactor-20261127/replay/synchronized-trades.csv", "41f905b63d6eaa9f974b39b23d9b0f9981f01fe446584c8aa492580ecedff2de"),
        "legacy-control-trades.csv": ("simulator-refactor-20261127/replay/legacy-control-trades.csv", "6d697b91be9a3f564fec523b5c44c0826c429723c97180a5b0bfe016faabf910"),
    },
}

FIELDS = ("name", "platform_closed_net", "platform_header_net", "open_deal_fees_usdt", "mpu",
          "minute_close_mpu_usdt", "equity_dd", "closed_balance_drawdown_usdt",
          "closed_balance_drawdown_ui_usdt", "closed", "stop_exits", "open_count", "economic_net")
KEYS = ("header_net_rounding", "mpu_rounding", "closed_balance_rounding")


class InMemoryJournal:
    def __init__(self, csv_text):
        self.csv_text = csv_text

    def open(self, *, encoding):
        if encoding != "utf-8":
            raise ValueError(f"Unexpected journal encoding {encoding}")
        return io.StringIO(self.csv_text, newline="")


def pinned_summary():
    """Run the exact summary calculation without the CLI's filesystem envelope."""
    import simulator.run as module

    function = ast.parse(inspect.getsource(module.run)).body[0]
    branch = next(node for node in function.body if isinstance(node, ast.If)
                  and ast.unparse(node.test) == "'reference' in config")
    start = next(index for index, statement in enumerate(branch.body)
                 if isinstance(statement, ast.Assign) and ast.unparse(statement.targets[0]) == "actual")
    code = compile(ast.Module(branch.body[start:], type_ignores=[]), inspect.getsourcefile(module.run), "exec")

    def build(reference, results, requested, journal_selection):
        values = dict(reference=reference, results=results, rounding_requests=requested, journal_selection=journal_selection)
        exec(code, vars(module), values)
        return values["comparison"]

    return build


def compare(value, summary_calculation):
    from simulator.compare import closed_balance_metrics, compare_deals, resolve_rounding, select_closed_balance_rounding

    entries = value["journal"]
    reference = value["summary"]
    if entries is None and reference is None:
        return None

    rules = value.get("rules", {})
    requested = {key: rules.get(key, "auto") for key in KEYS}
    chosen = value["runs"][-1]
    if entries is not None:
        journal = compare_deals(InMemoryJournal(entries), chosen["trades"], local_open=chosen["result"]["open_position"],
                                veles_calculation=rules.get("calculation"), exit_kind=rules.get("exit_kind"),
                                limit_entry=rules.get("limit_entry", False), closed_balance_rounding=requested["closed_balance_rounding"])
        selection = journal.pop("journal_net_rounding_selection")
        balance = journal.pop("closed_balance_rounding_selection")
        if (difference := journal["first_difference"]) is not None:
            minute = datetime.fromisoformat(difference["at_utc"])
            start, end = [datetime.fromisoformat(chosen["result"][key]) for key in ("start", "end")]
            difference.update(local_trace=None, local_trace_status="needs_data" if start < minute <= end else "outside_local_period")
    else:
        journal = None
        selection = select_closed_balance_rounding("auto")
        balance = resolve_rounding(requested["closed_balance_rounding"], selection, fallback="truncate")

    results = []
    for item in value["runs"]:
        current = dict(item["result"])
        current.update(closed_balance_metrics(item["trades"], rounding=balance["selected"]))
        results.append(current)
    if reference is not None:
        mpu = reference["platform_results"].get("mpu_usdt")
        missing = mpu is not None and not results[-1].get("minute_close_mpu_basis")
        if missing:
            reference = dict(reference, platform_results={k: v for k, v in reference["platform_results"].items() if k != "mpu_usdt"})
        result = summary_calculation(reference, results, requested, selection)
        if missing:
            rule = resolve_rounding(requested["mpu_rounding"], selection, fallback="truncate")
            result["platform"] = value["summary"]["platform_results"]
            result.update(mpu_rounding=rule["selected"], mpu_rounding_selection=rule,
                          minute_close_mpu=dict(status="NEEDS_DATA", veles_usdt=float(abs(Decimal(str(mpu))))))
    else:
        result = {}
    if journal is not None:
        result["deals"] = journal
    result.update(closed_balance_rounding=balance["selected"], closed_balance_rounding_selection=balance)
    return result


UTC = timezone.utc
T0 = datetime(2026, 2, 1, tzinfo=UTC)
MSK = timezone(timedelta(hours=3))


def minute(offset):
    return T0 + timedelta(minutes=offset)


def deal(entry, exit, reason="TP", filled=1, net=1.505, funding=0):
    return dict(entry_utc=minute(entry).isoformat(), exit_utc=minute(exit).isoformat(),
                exit_reason=reason, filled=filled, net=net, funding=funding)


def journal(*rows):
    def msk(offset):
        return minute(offset).astimezone(MSK).strftime("%d.%m.%Y %H:%M")
    return "entry_msk,exit_msk,entry_fill_msk,reason,grid,net_usdt\n" + "".join(
        f"{msk(entry)},{msk(exit)},{'' if fill is None else msk(fill)},{reason},{filled}/9,{net}\n"
        for entry, exit, fill, reason, filled, net in rows)


def local(trades, *, name="configured", opened=None, basis=None):
    net = sum(trade["net"] - trade["funding"] for trade in trades)
    report = dict(name=name, start=minute(0).isoformat(), end=minute(60).isoformat(), closed=len(trades),
                  open_count=int(opened is not None), economic_net=net + 1, platform_closed_net=net,
                  platform_header_net=net - (0.50 if opened else 0), open_deal_fees_usdt=0.50 if opened else 0,
                  mpu=8, equity_dd=10, minute_close_mpu_usdt=4 if basis else None,
                  stop_exits=sum(t["exit_reason"] in ("STOP", "SIGNAL_STOP", "BREAK_EVEN") for t in trades),
                  open_position=dict(entry_utc=minute(opened).isoformat(), filled=2) if opened is not None else None)
    if basis is not None:
        report["minute_close_mpu_basis"] = dict(zip(("loss_usdt", "position_notional_usdt"), basis, strict=True))
    return dict(trades=trades, result=report)


def synthetic():
    summary = dict(url="https://example.test/veles/report", platform_results=dict(
        closed_net_usdt=1.51, header_net_usdt=.998, mpu_usdt=-.01, closed_trades=2, stop_exits=1))
    exact_basis = local([deal(2, 4)], basis=("0.009999999999999999989999999999", "0.02"))
    same = journal((2, 4, None, "TP", 1, "1.51"))
    yield "summary-only-precision50", dict(runs=[exact_basis], summary=summary, journal=None)
    yield "summary-only-zero-basis", dict(runs=[local([deal(2, 4)], basis=("0", "0"))], summary=summary, journal=None)
    quoted = dict(summary, platform_results=dict(summary["platform_results"], header_net_usdt="0.998", mpu_usdt=" -0.01 "))
    yield "summary-only-quoted-money", dict(runs=[exact_basis], summary=quoted, journal=None)
    yield "summary-only-no-basis", dict(runs=[local([deal(2, 4)], opened=7)], summary=summary, journal=None)
    yield "journal-only", dict(runs=[local([deal(2, 4)])], summary=None, journal=same)
    yield "no-reference", dict(runs=[exact_basis], summary=None, journal=None)
    yield "confirmed-half-up", dict(runs=[local([deal(0, 1)], name="legacy-control"), exact_basis],
                                    summary=summary, journal=same)
    yield "manual", dict(runs=[exact_basis], summary=summary, journal=same,
                         rules=dict(header_net_rounding="truncate", mpu_rounding="half_up", closed_balance_rounding="truncate"))
    partial = [deal(4, 9), deal(11, 14, "BREAK_EVEN", 3, 0, .121), deal(15, 17, "SIGNAL_STOP", 2, 2.12)]
    j = journal((2, 8, 3, "TP", 1, "1.51"), (10, 14, 10, "STOP", 3, "0.00"),
                (14, 16, 14, "STOP", 2, "2.12"), (25, 27, None, "STOP", 1, "—"))
    for calculation in ("Full Candle", "Candle"):
        for exit_kind in ("fixed", "partial", "reference"):
            yield f"{calculation}-{exit_kind}", dict(runs=[local(partial)], summary=summary, journal=j,
                                                       rules=dict(calculation=calculation, exit_kind=exit_kind, limit_entry=True))
    yield "closed-vs-open", dict(runs=[local([deal(3, 8)], opened=10)], summary=None,
                                journal=journal((3, 8, None, "TP", 1, "1.51"), (10, 13, None, "STOP", 2, "-1.0")))
    yield "open-unlisted", dict(runs=[local([deal(3, 8)], opened=10)], summary=None,
                                journal=journal((3, 8, None, "TP", 1, "1.51")))
    yield "same-stamp-exit-wins", dict(runs=[local([deal(3, 8, "TP", 2), deal(9, 20)])], summary=None,
                                     journal=journal((3, 8, None, "TP", 1, "—"), (8, 21, None, "TP", 1, "2.5")))
    equivalent = local([deal(2, 4, net=1.23), deal(5, 6, net=-2.49)], basis=("1.239", "100"))
    yield "equivalent-auto-rounding", dict(runs=[equivalent], summary=summary,
        journal=journal((2, 4, None, "TP", 1, "1.23"), (5, 6, None, "TP", 1, "-2.49")))
    limit_local = local([deal(3, 5, "BREAK_EVEN", 1, .01)])
    for name, first in (("missing-first-fill", None), ("first-fill-shifts-entry-one-minute", 1)):
        yield name, dict(runs=[limit_local], summary=None,
                         journal=journal((3, 5, first, "BREAK_EVEN", 1, ".01")),
                         rules=dict(calculation="Full Candle", limit_entry=True))
    yield "empty-journal", dict(runs=[exact_basis], summary=summary, journal="")
    yield "duplicate-local", dict(runs=[local([deal(2, 6), deal(2, 4, net=-1.506)])], summary=summary,
                                  journal=journal((2, 4, None, "TP", 1, "-1.51")))
    yield "duplicate-veles", dict(runs=[exact_basis], summary=summary,
                                  journal=journal((1, 4, 2, "TP", 1, "1.51"), (2, 4, None, "TP", 1, "1.50")))
    yield "outside-local-period", dict(runs=[exact_basis], summary=summary,
                                       journal=journal((-1, 4, None, "TP", 1, "1.51")))


def read_sources(folder, files):
    result = {}
    for alias, item in files.items():
        path = folder / alias
        data = path.read_bytes()
        if hashlib.sha256(data).hexdigest() != item["sha256"]:
            raise ArchiveEvidenceError(f"UNVERIFIED: SHA mismatch or no {alias}")
        result[alias] = data.decode("utf-8")
    return result


def historical(sources):
    local_result = json.loads(sources["local.json"])
    runs = []
    for result in local_result["results"]:
        trades = [{**row, **{key: float(row[key]) for key in ("net", "funding", "fees")}, "filled": int(row["filled"])}
                  for row in csv.DictReader(io.StringIO(sources[result["name"] + "-trades.csv"], newline=""))]
        closed = sum(row["net"] - row["funding"] for row in trades)
        open_fee = result["fees"] - sum(row["fees"] for row in trades) if result["open_position"] else 0.0
        current = dict(result, platform_closed_net=closed, open_deal_fees_usdt=open_fee,
                       platform_header_net=closed - open_fee)
        current.setdefault("minute_close_mpu_usdt", None)
        runs.append(dict(result=current, trades=trades))
    cfg = local_result["config"]
    reference = json.loads(sources["summary.json"])
    return dict(runs=runs, summary=reference, journal=sources["journal.csv"], rules=dict(
        calculation=cfg["execution"].get("veles_calculation"), exit_kind=cfg["engine"]["exit"],
        limit_entry=bool(cfg["engine"].get("first_order_offset"))))


def generate(root, source, summarize):
    root.mkdir(parents=True, exist_ok=True)
    windows, hashes = {}, {}
    if source is None:
        cases = []
        for label, inputs in synthetic():
            if label == "duplicate-veles":
                try:
                    compare(inputs, summarize)
                except ValueError as error:
                    if not str(error).startswith("Duplicate Veles entry timestamp"):
                        raise
                    cases.append(dict(label=label, input=inputs, duplicate=True))
                else:
                    raise ValueError("Pinned Python accepted duplicate Veles input")
            else:
                cases.append(dict(label=label, input=inputs, expected=compare(inputs, summarize)))
        write_json(root / "small.json", cases)
        hashes["small.json"] = sha256(root / "small.json")
    else:
        for name, inventory in ARCHIVES.items():
            folder = root / name
            folder.mkdir(exist_ok=True)
            files = {}
            for alias, (relative, digest) in inventory.items():
                target = source / relative
                if sha256(target) != digest:
                    raise ArchiveEvidenceError(f"UNVERIFIED: source changed {relative}")
                data = target.read_bytes()
                (folder / alias).write_bytes(data)
                files[alias] = dict(source=relative, bytes=len(data), sha256=digest)
            frozen = historical(read_sources(folder, files))
            expected = compare(frozen, summarize)
            report = frozen["runs"][-1]["result"]
            case_id = 2011690538 if name == "xrp-long" else 2011667297
            windows[name] = dict(caseId=case_id, market="XRPUSDT", start=report["start"], end=report["end"], files=files)
            write_json(folder / "expected.json", expected)
            hashes[f"{name}/expected.json"] = sha256(folder / "expected.json")
    write_json(root / "manifest.json", dict(pythonCommit=ORACLE_SHA, windows=windows, fixtureSha256=hashes))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--archive", type=Path)
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as checkout:
        oracle(Path(checkout))
        generate(args.out, args.archive, pinned_summary())
