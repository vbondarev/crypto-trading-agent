"""Reserve exact stage parameters for one local parallel batch."""
import argparse
from datetime import datetime, timezone
from decimal import Decimal, InvalidOperation
import hashlib
import json
import math
from pathlib import Path
import re
import sys


STAGES = ("entry", "grid", "exit")
CONTROL_STAGES = ("grid", "exit")


def canonical_json(value):
    return json.dumps(value, ensure_ascii=False, sort_keys=True, separators=(",", ":"), allow_nan=False)


def fraction(value):
    if value is None:
        return None
    try:
        raw = str(value).strip()
        number = Decimal(raw.removesuffix("%"))
        if not number.is_finite():
            raise ValueError(f"Non-finite fraction: {value!r}")
        if raw.endswith("%"):
            sign, digits, exponent = number.as_tuple()
            number = Decimal((sign, digits, exponent - 2))
    except InvalidOperation as error:
        raise ValueError(f"Invalid fraction: {value!r}") from error
    if not number:
        return "0"
    result = format(number, "f")
    return result.rstrip("0").rstrip(".") if "." in result else result


def normalise(value):
    if isinstance(value, dict):
        parameters = {
            key: fraction(item) if key.endswith("_fraction") else normalise(item)
            for key, item in value.items()
        }
        if parameters.get("logic") == "AND" and isinstance(parameters.get("conditions"), list):
            parameters["conditions"].sort(key=canonical_json)
        return parameters
    if isinstance(value, list):
        return [normalise(item) for item in value]
    if isinstance(value, float):
        if not math.isfinite(value):
            raise ValueError("Parameters must contain finite numbers")
        if value.is_integer():
            return int(value)
    return value


def rename_alias(parameters, alias, field):
    if alias not in parameters:
        return
    value = parameters.pop(alias)
    if field in parameters and parameters[field] != value:
        raise ValueError(f"Conflicting values for {field} and {alias}")
    parameters[field] = value


def canonical_parameters(stage, parameters):
    if not isinstance(parameters, dict) or not parameters:
        raise ValueError("Supply the stage's parameters as a non-empty JSON object")
    canonical = normalise(parameters)
    if stage != "exit":
        return canonical
    take = canonical["take_profit"]
    if take["mode"] in ("SIMPLE", "CUSTOM"):
        take.setdefault("price_reference", "POSITION_AVERAGE")
    if take["mode"] == "SIMPLE":
        rename_alias(take, "profit_fraction", "offset_fraction")
    elif take["mode"] == "CUSTOM":
        for order in take["orders"]:
            rename_alias(order, "profit_fraction", "offset_fraction")
    elif take["mode"] == "SIGNAL":
        take.setdefault("minimum_pnl_fraction", None)
    if canonical.get("early_stop") is False or "early_stop" not in canonical:
        canonical["early_stop"] = None
    if canonical.get("break_even") is None:
        canonical["break_even"] = False
    if isinstance(canonical.get("break_even"), dict):
        rename_alias(canonical["break_even"], "basis", "price_reference")
        rename_alias(canonical["break_even"], "deviation_fraction", "offset_fraction")
    return canonical


def fingerprint(canonical):
    return hashlib.sha256(canonical_json(canonical).encode("utf-8")).hexdigest()


def batch_path(root, batch):
    if not re.fullmatch(r"batch-[a-z0-9][a-z0-9_-]*", batch):
        raise ValueError("Batch ID must use the form batch-001")
    return root / "reservations" / batch


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def load_controls(path):
    snapshot = read_json(path)
    if snapshot["schema_version"] != 1:
        raise ValueError("Unsupported shared controls schema")
    controls = []
    ids = set()
    signatures = set()
    for control in snapshot["controls"]:
        stage = control["stage"]
        name = control["id"]
        if stage not in CONTROL_STAGES or name in ids:
            raise ValueError(f"Invalid shared control: {name}")
        parameters = canonical_parameters(stage, control["parameters"])
        signature = (stage, fingerprint(parameters))
        if signature in signatures:
            raise ValueError(f"Duplicate shared control parameters: {name}")
        ids.add(name)
        signatures.add(signature)
        controls.append({**control, "parameters": parameters, "sha256": signature[1]})
    return {"schema_version": 1, "controls": controls}


def registry_exclusion(root, stage, digest):
    registry = read_json(root / "registry.json")
    if registry["schema_version"] != 1:
        raise ValueError("Unsupported registry schema")
    for exclusion in registry["exclusions"][stage]:
        if fingerprint(canonical_parameters(stage, exclusion["parameters"])) == digest:
            return {"status": "PERMANENT_EXCLUSION", "exclusion_id": exclusion["id"],
                    "sources": exclusion["sources"]}
    return None


def check(root, stage, parameters):
    digest = fingerprint(canonical_parameters(stage, parameters))
    exclusion = registry_exclusion(root, stage, digest)
    return {"stage": stage, "sha256": digest, **(exclusion or {"status": "AVAILABLE"})}


def start_batch(root, batch):
    directory = batch_path(root, batch)
    if (directory / "closed.json").exists():
        return {"status": "BATCH_CLOSED", "batch": batch}
    snapshot = directory / "controls.json"
    controls = load_controls(snapshot if snapshot.is_file() else root / "shared-controls.json")
    for stage in STAGES:
        (directory / stage).mkdir(parents=True, exist_ok=True)
    try:
        with snapshot.open("x", encoding="utf-8", newline="\n") as stream:
            json.dump(controls, stream, ensure_ascii=False, indent=2)
            stream.write("\n")
    except FileExistsError:
        pass
    return {"status": "PREPARED", "batch": batch, "controls_file": snapshot.relative_to(root).as_posix()}


def reserve(root, batch, iteration, stage, parameters, *, control=False):
    if stage not in STAGES or type(iteration) is not int or iteration < 1:
        raise ValueError("Supply a valid stage and a positive iteration number")
    directory = batch_path(root, batch)
    closed = directory / "closed.json"
    if closed.exists():
        return {"status": "BATCH_CLOSED", "batch": batch}

    parameters = canonical_parameters(stage, parameters)
    digest = fingerprint(parameters)
    record = {"batch": batch, "iteration": iteration, "stage": stage, "sha256": digest}
    snapshot = directory / "controls.json"
    if not control:
        exclusion = registry_exclusion(root, stage, digest)
        if exclusion is not None:
            return {**record, **exclusion}
    folder = directory / stage
    if not folder.is_dir() or not snapshot.is_file():
        return {**record, "status": "BATCH_NOT_PREPARED"}
    if stage in CONTROL_STAGES:
        for shared in load_controls(snapshot)["controls"]:
            if shared["stage"] == stage and shared["sha256"] == digest:
                status = "SHARED_CONTROL" if control else "CONTROL_ONLY"
                if closed.exists():
                    status = "BATCH_CLOSED"
                return {**record, "status": status, "control_id": shared["id"], "parameters": parameters}
    if control:
        return {**record, "status": "CONTROL_NOT_DEFINED"}
    path = folder / f"{digest}.json"
    try:
        stream = path.open("x", encoding="utf-8", newline="\n")
    except FileExistsError:
        status = "ALREADY_RESERVED"
    except PermissionError:
        if not path.is_file():
            raise
        status = "ALREADY_RESERVED"
    else:
        with stream:
            payload = {**record, "parameters": parameters, "reserved_at_utc": utc_now()}
            json.dump(payload, stream, ensure_ascii=False, indent=2)
            stream.write("\n")
        status = "RESERVED"
    if closed.exists():
        status = "BATCH_CLOSED"
    return {**record, "status": status, "reservation_file": path.relative_to(root).as_posix()}


def utc_now():
    return datetime.now(timezone.utc).isoformat(timespec="seconds")


def close_batch(root, batch):
    directory = batch_path(root, batch)
    if not directory.is_dir():
        raise FileNotFoundError(f"Batch does not exist: {batch}")
    try:
        with (directory / "closed.json").open("x", encoding="utf-8", newline="\n") as stream:
            json.dump({"batch": batch, "closed_at_utc": utc_now()}, stream)
            stream.write("\n")
    except FileExistsError:
        pass
    return {"status": "CLOSED", "batch": batch}


def main(root=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=root or Path.cwd(),
                        help="Research directory containing registry.json and shared-controls.json")
    commands = parser.add_subparsers(dest="action", required=True)
    check_only = commands.add_parser("check", help="Check a preassigned candidate against the registry")
    check_only.add_argument("--stage", required=True, choices=STAGES)
    check_only.add_argument("--parameters", required=True, type=Path)
    claim = commands.add_parser("reserve", help="Check and reserve a candidate")
    claim.add_argument("--batch", required=True)
    claim.add_argument("--iteration", required=True, type=int)
    claim.add_argument("--stage", required=True, choices=STAGES)
    claim.add_argument("--parameters", required=True, type=Path)
    claim.add_argument("--control", action="store_true", help="Use an exact shared control without claiming it")
    list_controls = commands.add_parser("controls", help="Show the shared controls frozen for a batch")
    list_controls.add_argument("--batch", required=True)
    start = commands.add_parser("start-batch", help="Prepare stage folders before parallel workers start")
    start.add_argument("--batch", required=True)
    close = commands.add_parser("close-batch", help="Close a finished batch after updating the registry")
    close.add_argument("--batch", required=True)
    args = parser.parse_args()
    root = args.root
    try:
        if args.action == "check":
            result = check(root, args.stage, read_json(args.parameters))
        elif args.action == "reserve":
            result = reserve(root, args.batch, args.iteration, args.stage, read_json(args.parameters),
                             control=args.control)
        elif args.action == "controls":
            snapshot = load_controls(batch_path(root, args.batch) / "controls.json")
            result = {"status": "CONTROLS", "batch": args.batch, **snapshot}
        elif args.action == "start-batch":
            result = start_batch(root, args.batch)
        else:
            result = close_batch(root, args.batch)
    except (OSError, KeyError, ValueError) as error:
        print(json.dumps({"status": "ERROR", "message": str(error)}), file=sys.stderr)
        return 2
    print(json.dumps(result))
    success = ("AVAILABLE", "PREPARED", "RESERVED", "CLOSED", "CONTROLS", "SHARED_CONTROL")
    return 0 if result["status"] in success else 1


if __name__ == "__main__":
    sys.exit(main())
