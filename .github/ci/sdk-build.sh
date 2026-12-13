#!/usr/bin/env bash
# Trusted main only. No PR snapshot, build arguments, secrets or repository context.
set -euo pipefail
test "$(git rev-parse HEAD)" = "$GITHUB_SHA"
test "$(git rev-parse HEAD:.github/ci/Dockerfile)" = 49694b95e010a90be284eaea1bb2bf0cd7c5149d

net() { awk '/^ *(eth|en)[^:]*:/ {c++; n+=$2+$10} END {if(c==1) printf "%.0f", n; else print "unavailable"}' /proc/net/dev; }
before=$(net)
start=$(date +%s%3N)
git show HEAD:.github/ci/Dockerfile | docker build --provenance=false --platform linux/amd64 -t simulator-ci-sdk:trial - > /dev/null
base=$(git show HEAD:.github/ci/Dockerfile | awk 'NR==1 {print $2}')
docker image inspect "$base" >/dev/null 2>&1 || docker pull "$base" > /dev/null
docker image inspect "$base" simulator-ci-sdk:trial | jq -e '
  .[0] as $base | .[1] as $sdk |
  $sdk.Os == "linux" and $sdk.Architecture == "amd64" and
  ($sdk.RootFS.Layers[0:($base.RootFS.Layers | length)] == $base.RootFS.Layers) and
  (($sdk.RootFS.Layers | length) <= (($base.RootFS.Layers | length) + 2)) and
  ($sdk.Config.Labels == $base.Config.Labels) and
  (($sdk.Config.Env - $base.Config.Env) - ["DOTNET_CLI_TELEMETRY_OPTOUT=1","DOTNET_NOLOGO=1","HOME=/work/home","NUGET_PACKAGES=/work/packages"] == [])' > /dev/null
docker history --no-trunc --format '{{.CreatedBy}}' simulator-ci-sdk:trial | sed -n '1,4p' > "$RUNNER_TEMP/history.txt"
grep -q 'xz-utils=5.8.3-1ubuntu0.1' "$RUNNER_TEMP/history.txt"
docker run --network=none --rm simulator-ci-sdk:trial bash -ec 'xz --version && dotnet --version'
built=$(date +%s%3N)
docker save -o sdk.tar simulator-ci-sdk:trial
digest=$(tar -xOf sdk.tar index.json | jq -er 'select(.manifests|length==1) | .manifests[0].digest')
[[ "$digest" =~ ^sha256:[a-f0-9]{64}$ ]]
tar -xOf sdk.tar "blobs/sha256/${digest#sha256:}" > "$RUNNER_TEMP/manifest.json"
test "$digest" = "sha256:$(sha256sum "$RUNNER_TEMP/manifest.json" | cut -d' ' -f1)"
jq -e '.schemaVersion == 2 and (.config.digest | test("^sha256:[a-f0-9]{64}$"))' "$RUNNER_TEMP/manifest.json" > /dev/null
id=$(docker image inspect --format '{{.Id}}' simulator-ci-sdk:trial)
[[ "$id" == "$digest" || "$id" == "$(jq -er .config.digest "$RUNNER_TEMP/manifest.json")" ]]
echo "digest=$(sha256sum "$RUNNER_TEMP/manifest.json" | cut -d' ' -f1)" >> "$GITHUB_OUTPUT"
echo "hash=$(sha256sum sdk.tar | cut -d' ' -f1)" >> "$GITHUB_OUTPUT"
after=$(net)
traffic=unavailable
if [[ "$before" != unavailable && "$after" != unavailable ]] && (( after >= before )); then traffic=$((after-before)); fi
echo "SDK network_bytes=$traffic build_ms=$((built-start)) export_ms=$(($(date +%s%3N)-built)) bytes=$(stat -c %s sdk.tar)"
