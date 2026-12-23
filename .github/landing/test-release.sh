#!/usr/bin/env bash
# Проверяем встроенную логику работы с реестром на его имитации в памяти.
# Привилегированное задание намеренно не получает рабочую копию и не загружает скрипты репозитория.
set -euo pipefail
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT

# Читаем задания по структуре YAML (Mike Farah yq v4).
command -v yq >/dev/null || { echo 'Required: Mike Farah yq v4' >&2; exit 1; }
workflow=.github/workflows/landing.yml
yq -er '
  .jobs
  | select(has("research-integration"))
  | select(.landing-image.outputs.mode == "${{ steps.docs.outputs.mode }}")
  | .landing-result
  | select((.needs | sort | join(",")) == "landing-image,research-integration")
  | select(.if == "always()")
  | .steps[] | select(.id == "check-result")
  | select(.shell == "bash" and (has("if") | not) and (has("continue-on-error") | not))
  | select(.env.BUILD == "${{ needs.landing-image.result }}")
  | select(.env.MODE == "${{ needs.landing-image.outputs.mode }}")
  | select(.env.INTEGRATION == "${{ needs.research-integration.result }}")
  | .run
' "$workflow" > "$tmp/result.sh"
test -s "$tmp/result.sh"

check_result() {
  local status=0
  BUILD="$1" MODE="$2" INTEGRATION="$3" bash -eu "$tmp/result.sh" || status=$?
  [[ "$status" == "$4" ]] || { echo "Unexpected Landing result: $*" >&2; exit 1; }
}
check_result success full success 0
check_result success docs skipped 0
check_result success full skipped 1
check_result success full failure 1
check_result success full cancelled 1
check_result failure docs skipped 1
check_result cancelled full success 1
check_result skipped full skipped 1
check_result success docs success 1
check_result success unknown success 1
check_result success '' skipped 1

release=.github/workflows/landing-release.yml
# В имитации пропускаем вход в реестр и подготовку окружения исполнителя.
yq -er '.jobs.publish.steps[] | select(.id == "publish-images") | .run' "$release" |
  sed -n '/^[[:space:]]*destination=/,$p' > "$tmp/publish.sh"
yq -er '.jobs.anonymous.steps[] | select(.id == "verify-images") | .run' "$release" |
  sed -n '/^[[:space:]]*export DOCKER_CONFIG/,$p' > "$tmp/verify.sh"
cd "$tmp"
grep -q 'echo "Verified ' verify.sh
grep -q 'skopeo copy --preserve-digests' publish.sh
grep -q 'Pending anonymous verification' publish.sh
export IMAGE=fixture.invalid/demo REVISION=example
for manifest in candidate service migrator importer; do
  echo "$manifest" > "$manifest.json"
done
digest() { echo "sha256:$(sha256sum "$1.json" | cut -d' ' -f1)"; }
export DIGEST=$(digest candidate) SERVICE_DIGEST=$(digest service)
export MIGRATOR_DIGEST=$(digest migrator) IMPORTER_DIGEST=$(digest importer)
export ID=web SERVICE_ID=codex MIGRATOR_ID=migrator IMPORTER_ID=importer
skopeo() {
  local tag=${!#}
  local target="registry-${tag##*:}"
  case "$1" in
    inspect)
      if [[ -f "$target" ]]; then
        [[ "$mode" != broken ]] || return 1
        cat "$target"
      else
        if [[ "$mode" == denied ]]; then echo denied >&2; else echo 'manifest unknown' >&2; fi
        return 1
      fi ;;
    copy)
      echo "$target" >> writes
      case "$3" in
        oci-archive:landing.tar) cp candidate.json "$target" ;;
        oci-archive:coordinator.tar) cp service.json "$target" ;;
        oci-archive:migrator.tar) cp migrator.json "$target" ;;
        oci-archive:importer.tar) cp importer.json "$target" ;;
        *) return 1 ;;
      esac ;;
    *) return 1 ;;
  esac
}
export -f skopeo
expect() {
  export mode=$1
  local outcome=success
  bash -eu -o pipefail publish.sh >/dev/null || outcome=failure
  [[ "$outcome" == "$2" && $(wc -l < writes) == "$3" ]] || { echo "unexpected decision: $1"; exit 1; }
}
: > writes
expect denied failure 0
expect broken failure 1
expect retry success 4
echo different > registry-example-importer
expect collision failure 4
rm registry-example-importer
expect first success 5
expect unchanged success 5
export GITHUB_STEP_SUMMARY="$tmp/summary"
docker() {
  case "$1" in
    pull) return 0 ;;
    image)
      case "$3" in
        "$IMAGE@$DIGEST") echo web ;;
        "$IMAGE@$SERVICE_DIGEST") echo codex ;;
        "$IMAGE@$MIGRATOR_DIGEST") echo migrator ;;
        "$IMAGE@$IMPORTER_DIGEST") echo importer ;;
        *) return 1 ;;
      esac ;;
    *) return 1 ;;
  esac
}
pwsh() {
  echo 'id="sol-research-ui"' > page.html
  echo 200
}
export -f docker pwsh
export TMPDIR="$tmp"
if mode=broken bash -eu -o pipefail verify.sh; then exit 1; fi
test ! -s summary
mode=retry bash -eu -o pipefail verify.sh
grep -q "^Verified $REVISION $IMAGE@$DIGEST ID $ID$" summary
grep -q "^Verified coordinator $IMAGE@$SERVICE_DIGEST ID $SERVICE_ID$" summary
grep -q "^Verified migrator $IMAGE@$MIGRATOR_DIGEST ID $MIGRATOR_ID$" summary
grep -q "^Verified importer $IMAGE@$IMPORTER_DIGEST ID $IMPORTER_ID$" summary
test "$(wc -l < writes)" = 5
echo 'Registry decision tests passed'
