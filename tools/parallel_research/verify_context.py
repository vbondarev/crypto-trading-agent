"""Verify the provenance of shared historical research inputs."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import sys


STAGES = ("1_protocol", "2_market", "3_technical_and_scenario")


def relative_path(directory, name):
    path = Path(name)
    if not name or path.anchor:
        raise ValueError("Evidence paths must be relative to their manifest")
    return directory / path


def verify_files(directory, files, path_key):
    for entry in files:
        path = relative_path(directory, entry[path_key])
        if hashlib.sha256(path.read_bytes()).hexdigest() != entry["sha256"]:
            raise ValueError(f"SHA-256 mismatch: {path}")


def verify_context(path):
    raw = path.read_bytes()
    context = json.loads(raw.decode("utf-8-sig"))
    if context["schema_version"] != 1 or context["agent_start_stage"] != 4:
        raise ValueError("Unsupported context or start stage")
    commit = context["engine_commit"]
    if not re.fullmatch(r"[0-9a-f]{40}", commit):
        raise ValueError("Expected a full simulator commit SHA")
    window = context["window"]
    if (type(window["start_ms"]) is not int or type(window["end_ms"]) is not int
            or window["start_ms"] >= window["end_ms"]):
        raise ValueError("Expected an ordered window of UTC millisecond integers")

    artifacts = context["artifacts_from_manifest_directory"]
    count = 0
    for stage in STAGES:
        files = artifacts[stage]
        if not isinstance(files, list) or not files:
            raise ValueError(f"Missing shared materials for {stage}")
        verify_files(path.parent, files, "path")
        count += len(files)
    archive = context.get("archive")
    manifest_count = 0
    if archive is not None:
        directory = relative_path(path.parent, archive["root"])
        verify_files(directory, archive["manifests"], "path_from_archive_root")
        manifest_count = len(archive["manifests"])
    return {
        "status": "CONTEXT_VERIFIED",
        "context_sha256": hashlib.sha256(raw).hexdigest(),
        "engine_commit": commit,
        "window": window,
        "agent_start_stage": 4,
        "verified_artifacts": count,
        "verified_archive_manifests": manifest_count,
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("manifest", type=Path)
    args = parser.parse_args()
    try:
        result = verify_context(args.manifest)
    except (OSError, KeyError, TypeError, ValueError) as error:
        print(json.dumps({"status": "ERROR", "message": str(error)}), file=sys.stderr)
        return 2
    print(json.dumps(result))
    return 0


if __name__ == "__main__":
    sys.exit(main())
