"""Freeze the shared-data replay and SIMBARS2 interoperability samples."""

import argparse
from copy import deepcopy
from pathlib import Path
import tempfile

import history_fixture
import schedule_replay
from s01_replay import ORACLE_SHA, extract_oracle, sha256, use_oracle, write_json

FIXTURES = Path(__file__).resolve().parents[1] / "Fixtures" / "S02.14"


def generate(target, verify_export=None):
    target.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory() as work:
        root = Path(work)
        extract_oracle(root)
        simulate = use_oracle(root)
        from simulator import data, validated_candles

        full, _ = history_fixture.small(root)
        trade, mark, *_ = data.load_data(full, root)
        binary, key = validated_candles.cache_location(
            root, full["data"]["trade"], full["data"]["mark"], full["market"])
        if verify_export is not None:
            exported = verify_export / binary.name
            if (validated_candles.read_cache(exported, key) != (trade, mark)
                    or exported.read_bytes() != binary.read_bytes()):
                raise ValueError("Pinned Python did not read the binary written by .NET")

        market = {**full["market"], "extra": {"\u2028": [1.5, 1e16, -0.0, False, None],
                                             "𐀀": "🚀", "\ue000": "\n\x7f"}}
        _, extra_key = validated_candles.cache_location(root, full["data"]["trade"], full["data"]["mark"], market)
        first = dict(schedule_replay.synthetic())["market-open-boundary"]
        second = deepcopy(first)
        second["strategy"]["entry"]["groups"][0][0]["right"] = schedule_replay.num(101)
        third = deepcopy(first)
        third["strategy"]["mode"] = "LegacyTriggerOnly"
        third["strategy"]["legacyTriggerMinutes"] = 2
        cases = [
            dict(name=label, input=case, expected=schedule_replay.expected(case, simulate))
            for label, case in (("original", first), ("different-argument", second), ("legacy-clock", third))
        ]
        wire = dict(fileName=binary.name, bytesHex=binary.read_bytes().hex(),
                    market=market, keyWithMetadata=extra_key.hex())
        write_json(target / "small.json", dict(wire=wire, cases=cases))
        write_json(target / "manifest.json", dict(pythonCommit=ORACLE_SHA,
                   fixtureSha256={"small.json": sha256(target / "small.json")}))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, default=FIXTURES)
    parser.add_argument("--verify-csharp-wire", type=Path)
    args = parser.parse_args()
    generate(args.out, args.verify_csharp_wire)
