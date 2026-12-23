#!/usr/bin/env bash
# Проверяем встроенную логику работы с реестром на его имитации в памяти.
# Привилегированное задание намеренно не получает рабочую копию и не загружает скрипты репозитория.
set -euo pipefail
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
# The registry mock below replaces pwsh. Check what anonymous receives without a checkout.
awk '
  /^        id: probe$/ {probe=1}
  probe && /^          path: \|$/ {paths=1; next}
  paths && /^            / {sub(/^            /,""); print; next}
  paths {exit}
' .github/workflows/landing-release.yml > "$tmp/probe"
diff -u - "$tmp/probe" <<'FILES'
.github/landing/ready.ps1
.github/landing/bootstrap.ps1
.github/landing/test-env.ps1
compose.yaml
landing.env
docker/init.sh
FILES
grep -qx '          include-hidden-files: true' <(sed -n '/^        id: probe$/,/^  publish:$/p' .github/workflows/landing-release.yml)
while IFS= read -r file; do
  test -f "$file" && test ! -L "$file" || { echo "Missing or linked probe input: $file" >&2; exit 1; }
done < "$tmp/probe"
awk '/^          destination=/ {copy=1} copy {sub(/^          /,""); print} /Pending anonymous verification.*-importer/ {exit}' \
  .github/workflows/landing-release.yml > "$tmp/publish.sh"
awk '/^          export DOCKER_CONFIG/ {copy=1} copy {sub(/^          /,""); print} /echo "Verified importer / {exit}' \
  .github/workflows/landing-release.yml > "$tmp/verify.sh"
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
