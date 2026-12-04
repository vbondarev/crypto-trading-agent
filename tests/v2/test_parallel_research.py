"""Exercise the actual reservation command with independent processes."""
import copy
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

from tools.parallel_research import reserve, verify_context


REPO = Path(__file__).resolve().parents[2]
EXAMPLES = REPO / "tools/parallel_research/examples"


WORKER = """
from pathlib import Path
import sys
from tools.parallel_research import reserve

root = Path(sys.argv.pop(1))
print("READY", flush=True)
sys.stdin.readline()
sys.exit(reserve.main(root))
"""


class ReservationTests(unittest.TestCase):
    def setUp(self):
        workspace = tempfile.TemporaryDirectory(prefix=".reservation-test-", dir=REPO)
        self.addCleanup(workspace.cleanup)
        self.root = Path(workspace.name)
        for name in ("registry.json", "shared-controls.json"):
            shutil.copyfile(EXAMPLES / name, self.root / name)
        self.registry = reserve.read_json(self.root / "registry.json")
        self.candidate = copy.deepcopy(self.registry["exclusions"]["entry"][0]["parameters"])
        self.candidate["timeframe_minutes"] = 120

    def test_registry_rejects_all_historical_exclusions(self):
        for stage, exclusions in self.registry["exclusions"].items():
            for exclusion in exclusions:
                with self.subTest(stage=stage, exclusion=exclusion["id"]):
                    result = reserve.reserve(self.root, "batch-001", 2, stage, exclusion["parameters"])
                    self.assertEqual(result["status"], "PERMANENT_EXCLUSION")
                    expected = reserve.fingerprint(reserve.canonical_parameters(stage, exclusion["parameters"]))
                    self.assertEqual(result["sha256"], expected)
                    self.assertEqual(result["exclusion_id"], exclusion["id"])
        self.assertFalse((self.root / "reservations").exists())

    def test_condition_order_and_numeric_spellings_keep_the_same_signature(self):
        reserve.start_batch(self.root, "batch-001")
        alternative = copy.deepcopy(self.candidate)
        alternative["timeframe_minutes"] = 120.0
        alternative["conditions"].reverse()
        first = reserve.reserve(self.root, "batch-001", 2, "entry", self.candidate)
        second = reserve.reserve(self.root, "batch-001", 3, "entry", alternative)
        self.assertEqual((first["status"], second["status"]), ("RESERVED", "ALREADY_RESERVED"))
        self.assertEqual(first["sha256"], second["sha256"])

        threshold = copy.deepcopy(self.registry["exclusions"]["exit"][1]["parameters"])
        self.assertEqual(threshold["take_profit"]["minimum_pnl_fraction"], "0.004")
        threshold["take_profit"]["minimum_pnl_fraction"] = "0.40%"
        self.assertEqual(reserve.reserve(self.root, "batch-001", 2, "exit", threshold)["status"], "PERMANENT_EXCLUSION")
        threshold["take_profit"]["minimum_pnl_fraction"] = 0
        self.assertEqual(reserve.reserve(self.root, "batch-001", 2, "exit", threshold)["status"], "RESERVED")

    def test_interrupted_write_does_not_publish_batch_or_claim(self):
        batch = "batch-001"
        directory = reserve.batch_path(self.root, batch)

        def interrupt(_payload, stream, **_options):
            stream.write('{"incomplete":')
            raise OSError("simulated interrupted write")

        with patch.object(reserve.json, "dump", side_effect=interrupt):
            with self.assertRaisesRegex(OSError, "interrupted"):
                reserve.start_batch(self.root, batch)
        self.assertFalse((directory / "controls.json").exists())
        self.assertFalse(list(directory.glob(".pending-*")))
        self.assertEqual(reserve.start_batch(self.root, batch)["status"], "PREPARED")

        with patch.object(reserve.json, "dump", side_effect=interrupt):
            with self.assertRaisesRegex(OSError, "interrupted"):
                reserve.reserve(self.root, batch, 2, "entry", self.candidate)
        self.assertFalse(list((directory / "entry").iterdir()))
        result = reserve.reserve(self.root, batch, 3, "entry", self.candidate)
        self.assertEqual(result["status"], "RESERVED")
        self.assertEqual(reserve.read_json(self.root / result["reservation_file"])["iteration"], 3)

        with patch.object(reserve.json, "dump", side_effect=interrupt):
            with self.assertRaisesRegex(OSError, "interrupted"):
                reserve.close_batch(self.root, batch)
        self.assertFalse((directory / "closed.json").exists())
        self.assertEqual(reserve.close_batch(self.root, batch)["status"], "CLOSED")

    def test_permuted_filter_groups_share_one_reservation_and_registry_exclusion(self):
        a, b, c = ({"indicator": label} for label in ("A", "B", "C"))
        first = {"logic": "OR_OF_AND", "groups": [[a, b], [c]]}
        alternative = {"logic": "OR_OF_AND", "groups": [[c], [b, a]]}
        outcomes = self.concurrent_requests("batch-001", "entry", (first, alternative))
        self.assertCountEqual([result["status"] for _, result in outcomes], ["RESERVED", "ALREADY_RESERVED"])
        self.assertEqual(len({result["sha256"] for _, result in outcomes}), 1)
        self.registry["exclusions"]["entry"].append({"id": "grouped-entry", "sources": [], "parameters": first})
        (self.root / "registry.json").write_text(json.dumps(self.registry), encoding="utf-8")
        self.assertEqual(reserve.check(self.root, "entry", alternative)["exclusion_id"], "grouped-entry")

    def test_filter_group_schedule_moves_with_its_group(self):
        a, b = {"indicator": "A"}, {"indicator": "B"}
        first = {"logic": "OR_OF_AND", "groups": [[a], [b]], "group_schedules": [30, 60]}
        equivalent = {"logic": "OR_OF_AND", "groups": [[b], [a]], "group_schedules": [60, 30]}
        different = dict(equivalent, group_schedules=[30, 60])
        self.assertEqual(reserve.normalise(first), reserve.normalise(equivalent))
        self.assertNotEqual(reserve.normalise(first), reserve.normalise(different))

    def test_previously_stored_grouped_claim_is_reused_after_normalisation(self):
        a, b = {"indicator": "A"}, {"indicator": "B"}
        batch = "batch-001"
        reserve.start_batch(self.root, batch)
        original = {"logic": "OR_OF_AND", "groups": [[b], [a]]}
        legacy_digest = reserve.fingerprint(original)
        claim = reserve.batch_path(self.root, batch) / "entry" / f"{legacy_digest}.json"
        claim.write_text(json.dumps({"parameters": original, "iteration": 2}), encoding="utf-8")
        result = reserve.reserve(self.root, batch, 3, "entry", {"logic": "OR_OF_AND", "groups": [[a], [b]]})
        self.assertNotEqual(result["sha256"], legacy_digest)
        self.assertEqual(result["status"], "ALREADY_RESERVED")
        self.assertEqual(self.root / result["reservation_file"], claim)
        self.assertEqual(list(claim.parent.glob("*.json")), [claim])

    def test_incomplete_legacy_claim_does_not_block_unrelated_grouped_candidate(self):
        batch = "batch-001"
        reserve.start_batch(self.root, batch)
        directory = reserve.batch_path(self.root, batch) / "entry"
        legacy = directory / ("a" * 64 + ".json")
        legacy.write_text('{"iteration":', encoding="utf-8")
        candidate = {"logic": "OR_OF_AND", "groups": [[{"indicator": "A"}], [{"indicator": "B"}]]}
        result = reserve.reserve(self.root, batch, 3, "entry", candidate)
        self.assertEqual(result["status"], "RESERVED")
        self.assertEqual(legacy.read_text(encoding="utf-8"), '{"iteration":')
        direct = directory / f"{reserve.fingerprint(reserve.normalise(candidate))}.json"
        direct.write_text('{"iteration":', encoding="utf-8")
        self.assertEqual(reserve.reserve(self.root, batch, 4, "entry", candidate)["status"], "ALREADY_RESERVED")

    def test_legacy_lookup_keeps_boolean_and_numeric_parameters_distinct(self):
        batch = "batch-001"
        reserve.start_batch(self.root, batch)
        directory = reserve.batch_path(self.root, batch) / "entry"
        old = {"logic": "OR_OF_AND", "groups": [[{"value": True}], [{"indicator": "A"}]]}
        claim = directory / f"{reserve.fingerprint(old)}.json"
        claim.write_text(json.dumps({"parameters": old}), encoding="utf-8")
        numeric = {"logic": "OR_OF_AND", "groups": [[{"indicator": "A"}], [{"value": 1}]]}
        self.assertEqual(reserve.reserve(self.root, batch, 3, "entry", numeric)["status"], "RESERVED")

    def test_ordered_grids_keep_distinct_signatures(self):
        reserve.start_batch(self.root, "batch-001")
        grid = copy.deepcopy(self.registry["exclusions"]["grid"][0]["parameters"])
        grid["orders"][0]["allocation_fraction"] = "0.6"
        grid["orders"][1]["allocation_fraction"] = "0.4"
        reversed_grid = copy.deepcopy(grid)
        reversed_grid["orders"].reverse()
        for params in (grid, reversed_grid):
            result = reserve.reserve(self.root, "batch-001", 2, "grid", params)
            self.assertEqual(result["status"], "RESERVED")

    def test_preassigned_grid_check_does_not_claim_it(self):
        exclusion, = self.registry["exclusions"]["grid"]
        parameters = copy.deepcopy(exclusion["parameters"])
        self.assertEqual(reserve.check(self.root, "grid", parameters)["exclusion_id"], exclusion["id"])
        parameters["orders"][1]["offset_fraction"] = "0.021"
        candidate = self.root / "preassigned.json"
        candidate.write_text(json.dumps(parameters), encoding="utf-8")
        result = subprocess.run(
            [sys.executable, "-B", str(REPO / "tools/parallel_research/reserve.py"),
             "--root", str(self.root), "check", "--stage", "grid", "--parameters", str(candidate)],
            cwd=REPO, capture_output=True, text=True, check=True,
        )
        self.assertEqual(json.loads(result.stdout)["status"], "AVAILABLE")
        self.assertFalse((self.root / "reservations").exists())

    def test_closed_batch_cannot_be_reopened(self):
        self.assertEqual(
            reserve.reserve(self.root, "batch-001", 2, "entry", self.candidate)["status"],
            "BATCH_NOT_PREPARED",
        )
        self.assertEqual(reserve.start_batch(self.root, "batch-001")["status"], "PREPARED")
        self.assertEqual(reserve.reserve(self.root, "batch-001", 2, "entry", self.candidate)["status"], "RESERVED")
        self.assertEqual(reserve.close_batch(self.root, "batch-001")["status"], "CLOSED")
        self.assertEqual(reserve.close_batch(self.root, "batch-001")["status"], "CLOSED")
        self.assertEqual(reserve.reserve(self.root, "batch-001", 3, "entry", self.candidate)["status"], "BATCH_CLOSED")
        self.assertEqual(reserve.start_batch(self.root, "batch-001")["status"], "BATCH_CLOSED")
        reserve.start_batch(self.root, "batch-002")
        self.assertEqual(reserve.reserve(self.root, "batch-002", 3, "entry", self.candidate)["status"], "RESERVED")

    def concurrent_requests(self, batch, stage, variants, *, control=False):
        self.assertEqual(reserve.start_batch(self.root, batch)["status"], "PREPARED")
        workers = []
        try:
            for iteration, variant in zip((2, 3), variants, strict=True):
                parameters = self.root / f"candidate-{iteration}.json"
                parameters.write_text(json.dumps(variant), encoding="utf-8")
                command = [
                    sys.executable, "-B", "-c", WORKER, str(self.root), "reserve",
                    "--batch", batch, "--iteration", str(iteration), "--stage", stage,
                    "--parameters", str(parameters),
                ]
                if control:
                    command.append("--control")
                workers.append(subprocess.Popen(
                    command, cwd=REPO, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                    stderr=subprocess.PIPE, text=True,
                ))
            for worker in workers:
                self.assertEqual(worker.stdout.readline().strip(), "READY")
            for worker in workers:
                worker.stdin.write("GO\n")
                worker.stdin.flush()
            outcomes = []
            for worker in workers:
                output, error = worker.communicate(timeout=10)
                self.assertEqual(error, "")
                outcomes.append((worker.returncode, json.loads(output)))
            return outcomes
        finally:
            for worker in workers:
                if worker.poll() is None:
                    worker.kill()
                worker.communicate()

    def test_two_processes_can_only_make_one_reservation(self):
        for round_number in range(1, 21):
            with self.subTest(round=round_number):
                batch = f"batch-{round_number:03d}"
                outcomes = self.concurrent_requests(batch, "entry", (self.candidate, self.candidate))
                self.assertCountEqual(
                    [(code, item["status"]) for code, item in outcomes],
                    [(0, "RESERVED"), (1, "ALREADY_RESERVED")],
                )
                winner = next(item for code, item in outcomes if code == 0)
                claimed = list((self.root / "reservations" / batch / "entry").glob("*.json"))
                self.assertEqual(len(claimed), 1)
                self.assertEqual(reserve.read_json(claimed[0])["iteration"], winner["iteration"])

    def test_all_shared_controls_are_available_to_both_processes(self):
        controls = reserve.load_controls(self.root / "shared-controls.json")["controls"]
        self.assertEqual({item["id"] for item in controls}, {
            "no-add-custom", "no-add-signal", "baseline-exit-flexible",
        })
        for index, item in enumerate(controls, 1):
            with self.subTest(control=item["id"]):
                batch = f"batch-{index:03d}"
                stage, parameters = item["stage"], item["parameters"]
                outcomes = self.concurrent_requests(batch, stage, (parameters, parameters), control=True)
                self.assertEqual({code for code, _ in outcomes}, {0})
                self.assertEqual({result["status"] for _, result in outcomes}, {"SHARED_CONTROL"})
                self.assertEqual({result["control_id"] for _, result in outcomes}, {item["id"]})
                self.assertEqual({result["sha256"] for _, result in outcomes}, {item["sha256"]})
                self.assertFalse(list((self.root / "reservations" / batch / stage).glob("*.json")))
                self.assertEqual(reserve.reserve(self.root, batch, 2, stage, parameters)["status"], "CONTROL_ONLY")
                self.assertEqual(reserve.reserve(
                    self.root, batch, 2, "entry", self.candidate, control=True,
                )["status"], "CONTROL_NOT_DEFINED")

    def test_batch_keeps_the_initial_control_snapshot(self):
        batch = "batch-001"
        initial = reserve.start_batch(self.root, batch)
        snapshot = self.root / initial["controls_file"]
        original = snapshot.read_bytes()
        template = self.root / "shared-controls.json"
        updated = reserve.read_json(template)
        updated["controls"][-1]["parameters"]["take_profit"]["offset_fraction"] = "0.016"
        template.write_text(json.dumps(updated), encoding="utf-8")
        reserve.start_batch(self.root, batch)
        self.assertEqual(snapshot.read_bytes(), original)
        second = reserve.start_batch(self.root, "batch-002")
        self.assertNotEqual((self.root / second["controls_file"]).read_bytes(), original)

    def test_fixed_exit_aliases_share_a_claim(self):
        controls = reserve.load_controls(self.root / "shared-controls.json")["controls"]
        fixed = copy.deepcopy(controls[2]["parameters"])
        take = {"mode": "SIMPLE", "price_reference": "POSITION_AVERAGE", "offset_fraction": "0.0317"}
        fixed["take_profit"] = take
        alternate = copy.deepcopy(fixed)
        alternate["take_profit"] = {"mode": "SIMPLE", "profit_fraction": "3.17%"}
        outcomes = self.concurrent_requests("batch-001", "exit", (fixed, alternate))
        self.assertCountEqual(
            [(code, item["status"]) for code, item in outcomes],
            [(0, "RESERVED"), (1, "ALREADY_RESERVED")],
        )
        self.assertEqual(len({result["sha256"] for _, result in outcomes}), 1)
        claims = list((self.root / "reservations" / "batch-001" / "exit").glob("*.json"))
        self.assertEqual(len(claims), 1)
        self.assertEqual(reserve.read_json(claims[0])["parameters"]["take_profit"], take)
        different_basis = copy.deepcopy(fixed)
        different_basis["ordinary_stop"]["tested_price_formula"] = "last_fill_price * (1 - distance_fraction)"
        self.assertEqual(reserve.reserve(self.root, "batch-001", 3, "exit", different_basis)["status"], "RESERVED")
        alternate["take_profit"]["offset_fraction"] = "0.0318"
        with self.assertRaisesRegex(ValueError, "Conflicting"):
            reserve.reserve(self.root, "batch-001", 3, "exit", alternate)

    def test_partial_exit_alias_and_break_even_use_original_exclusion(self):
        exclusion = next(item for item in self.registry["exclusions"]["exit"]
                         if "profit_fraction" in item["parameters"]["take_profit"].get("orders", [{}])[0])
        candidate = copy.deepcopy(exclusion["parameters"])
        candidate["take_profit"]["price_reference"] = "POSITION_AVERAGE"
        for order in candidate["take_profit"]["orders"]:
            order["offset_fraction"] = order.pop("profit_fraction")
        result = reserve.reserve(self.root, "batch-001", 2, "exit", candidate)
        self.assertEqual(result["status"], "PERMANENT_EXCLUSION")
        self.assertEqual(result["exclusion_id"], exclusion["id"])
        self.assertNotEqual(result["sha256"], reserve.fingerprint(reserve.normalise(exclusion["parameters"])))

        candidate["break_even"] = {"basis": "POSITION_AVERAGE", "deviation_fraction": "-0.001"}
        other = copy.deepcopy(candidate)
        other["break_even"] = {"price_reference": "POSITION_AVERAGE", "offset_fraction": "-0.001"}
        self.assertEqual(reserve.canonical_parameters("exit", candidate), reserve.canonical_parameters("exit", other))
        other["break_even"]["offset_fraction"] = "0.001"
        self.assertNotEqual(reserve.canonical_parameters("exit", candidate), reserve.canonical_parameters("exit", other))


class ContextTests(unittest.TestCase):
    def setUp(self):
        workspace = tempfile.TemporaryDirectory(prefix=".context-test-", dir=REPO)
        self.addCleanup(workspace.cleanup)
        self.root = Path(workspace.name)
        for name in ("shared-context.json", "protocol.md", "market.md", "scenario.md"):
            shutil.copyfile(EXAMPLES / name, self.root / name)
        self.manifest = self.root / "shared-context.json"

    def test_verified_context_hands_off_at_stage_four(self):
        result = verify_context.verify_context(self.manifest)
        self.assertEqual(result["status"], "CONTEXT_VERIFIED")
        self.assertEqual(result["agent_start_stage"], 4)
        self.assertEqual(result["verified_artifacts"], 3)

    def test_changed_file_fails_integrity_check(self):
        (self.root / "market.md").write_text("Changed evidence", encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "SHA-256 mismatch"):
            verify_context.verify_context(self.manifest)

    def test_missing_stage_fails_integrity_check(self):
        context = json.loads(self.manifest.read_text(encoding="utf-8"))
        context["artifacts_from_manifest_directory"]["2_market"] = []
        self.manifest.write_text(json.dumps(context), encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "Missing shared materials"):
            verify_context.verify_context(self.manifest)


if __name__ == "__main__":
    unittest.main()
