"""Freeze the five Issue #63 replay inputs and independent Python/Veles evidence."""

import argparse
from copy import deepcopy
from pathlib import Path
import tempfile
import types

from s01_replay import MINUTE, ORACLE_SHA, extract_oracle, read_json, sha256, use_oracle, write_json


SHORT = "ADAUSDT-19M"


def observe_oracle(source, run, events):
    # The anchors are the observations from replay-annual-mpu.py in Landing.
    anchors = (
        ("            if loss > reference_loss:",
         "            if loss > position.get('audit_loss', 0):\n"
         "                position['audit_loss'], position['audit_cost'] = loss, notional"),
        ("            trades.append(trade)",
         "            trade['minute_close_mpu_basis'] = dict(loss_usdt=str(position.get('audit_loss', 0)), "
         "position_notional_usdt=str(position.get('audit_cost', 0)))"),
        ("        return _open_position(stamp, price, orders, allocations, fee, signal_ms=signal_ms)",
         "        audit_execution('market' if signal_ms is None else 'limit', "
         "stamp if signal_ms is None else signal_ms, stamp, "
         "stamp if signal_ms is None else stamp - MINUTE, price, orders[0][1])"),
        ("                fee = p*q*maker",
         "                audit_execution('add', position['signal_ms'], close_t, t, p, q)"),
        ("                pull_up_cancellations += 1",
         "                audit_execution('pull_up', pending['signal_ms'], close_t, t)"),
        ("        q, cost = position['q'], position['cost']\n        avg = cost/q",
         "        audit_execution(reason, position['signal_ms'], close_t, close_t - MINUTE, "
         "fill, exit_quantity, audit_phase)"),
    )
    for anchor, observation in anchors:
        if source.count(anchor) != 1:
            raise ValueError(f"Unexpected Python tracing anchor: {anchor}")
        source = source.replace(anchor, f"{observation}\n{anchor}")
    for location, replacement in (
        ("def apply_exit(fill, reason, exit_fee_rate, exit_quantity, close_t):",
         "def apply_exit(fill, reason, exit_fee_rate, exit_quantity, close_t, audit_phase='range'):"),
        ("apply_exit(target, 'TP', maker, quantity, close_t)",
         "apply_exit(target, 'TP', maker, quantity, close_t, audit_phase='open')"),
    ):
        if source.count(location) != 1:
            raise ValueError(f"Unexpected Python tracing anchor: {location}")
        source = source.replace(location, replacement)
    observed = types.ModuleType("simulator._golden_replay")
    observed.__package__ = "simulator"
    def audit_execution(kind, signal, time, minute, price=None, quantity=None, phase=None):
        events.append(dict(kind=kind, signal=signal, time=time, minute=minute,
                           price=price, quantity=quantity, phase=phase))

    observed.audit_execution = audit_execution
    exec(compile(source, "simulator/core.py (replay observations)", "exec"), observed.__dict__)
    def replay(*args, **kwargs):
        if any(args[2].values()) or kwargs.get("add_events") or kwargs.get("stop_events"):
            raise ValueError("Unexpected action signals in the archived fixed/partial exit scenarios")
        return observed.simulate(*args, **kwargs, track_retention=True)

    run.simulate = replay


def short_history(folder, config, rows, marks, instrument, funding):
    begin, end = (config["period"][key] for key in ("start_ms", "end_ms"))
    lower, upper = begin - 1440 * MINUTE, end + 2 * MINUTE
    rows = [row for row in rows if lower <= row[0] < upper]
    marks = [row for row in marks if lower <= row[0] < upper]
    funding = {time: rate for time, rate in funding.items() if begin <= time < end}
    if len(rows) != 1461 or len(marks) != len(rows):
        raise ValueError("Incomplete short window")

    def source(name, content):
        path = folder / (name + ".json")
        write_json(path, content)
        return dict(path=path.name, sha256=sha256(path))

    rates = [dict(symbol=config["market"]["symbol"], fundingRateTimestamp=time, fundingRate=rate)
             for time, rate in sorted(funding.items())]
    manifest = dict(market=config["market"], period=config["period"],
                    data=dict(instrument=source("instrument", [instrument]), source_interval_minutes=1,
                              trade=[source("trade", rows)], mark=[source("mark", marks)],
                              funding=[source("funding", rates)], warm={}))
    write_json(folder / "history.json", manifest)
    return rows, marks, funding


def freeze(args, oracle):
    extract_oracle(oracle)
    use_oracle(oracle)
    from simulator import data, run
    from simulator.signals import ClosedSeries

    data.write_cache = lambda *_: None
    data.read_cache = lambda *_: None
    landing = args.landing
    annual = landing / "annual-new-pairs-35bacf7"
    control = landing / "mpu-average-precision-control"
    protocol = read_json(annual / "protocol.json")
    short_protocol = read_json(control / "prelaunch-protocol.json")
    short_observation_file = control / "veles-observation-2014004008.json"
    short_observation = read_json(short_observation_file)
    if sha256(control / "prelaunch-protocol.json") != short_observation["prelaunch_protocol_sha256"]:
        raise ValueError("Short protocol SHA-256 mismatch")
    journals = read_json(annual / "veles-journals-verified.json")
    legacy_comparison = read_json(annual / "comparison.json")
    samples_file = annual / "veles-order-samples.txt"
    samples = [line.split("|") for line in samples_file.read_text(encoding="utf-8-sig").splitlines()]
    names = list(protocol["runs"]) if args.annual else [SHORT]
    loaded = {}
    events = []
    observe_oracle((oracle / "simulator/core.py").read_text(encoding="utf8"), run, events)
    output = args.out
    output.mkdir(parents=True, exist_ok=True)
    for name in names:
        is_short = name == SHORT
        config = deepcopy(short_protocol["engine"] if is_short else protocol["runs"][name]["config"])
        short_url = short_observation["veles_url"]
        symbol = config["market"]["symbol"]
        path = annual / "market" / symbol / "manifest.json"
        if is_short and sha256(path) != short_protocol["market_sha256"]:
            raise ValueError("Short market manifest SHA-256 mismatch")
        if symbol not in loaded:
            market = read_json(path)
            loading_config = {**config, "period": market["period"], "data": market["data"]}
            loaded[symbol] = data.load_data(loading_config, path.parent)
        rows, marks, funding, instrument, warm, _ = loaded[symbol]
        if is_short:
            rows, marks, funding = short_history(output, config, rows, marks, instrument, funding)
        config["reference"] = {}
        events.clear()
        result, trades, curve, signals = run.replay_prepared(
            config, run.PreparedReplay(ClosedSeries(rows, warm), marks, funding, instrument))
        expected = dict(result=result, trades=trades, curve=curve, signals=sorted(signals),
                        executions=events)
        reference = (short_observation if is_short else
                     dict(journal=journals[name], header=legacy_comparison[name],
                          order_samples=[sample[1:] for sample in samples if sample[0] == name]))
        provenance = dict(marketManifest=sha256(path),
                          platformEvidence=sha256(short_observation_file if is_short else
                                                  annual / "veles-journals-verified.json"),
                          orderSamples=None if is_short else sha256(samples_file))
        write_json(output / (name + ".json"), dict(config=config, expected=expected, veles=reference,
                   id=short_url.rsplit("/", 1)[-1] if is_short else journals[name]["url"].rsplit("/", 1)[-1],
                   source=provenance))
    files = [output / (name + ".json") for name in names]
    if not args.annual:
        files += [output / (name + ".json") for name in ("history", "trade", "mark", "instrument", "funding")]
    write_json(output / "manifest.json", dict(pythonCommit=ORACLE_SHA,
               fixtureSha256={path.name: sha256(path) for path in sorted(files)}))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--landing", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--annual", action="store_true")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as temp:
        freeze(args, Path(temp))
