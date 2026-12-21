#!/usr/bin/env bash
# Проверяем встроенную логику работы с реестром на его имитации в памяти.
# Привилегированное задание намеренно не получает рабочую копию и не загружает скрипты репозитория.
set -euo pipefail
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
awk '/^          destination=/ {copy=1} copy {sub(/^          /,""); print} /Pending anonymous verification/ {exit}' \
  .github/workflows/landing-release.yml > "$tmp/publish.sh"
awk '/^          export DOCKER_CONFIG/ {copy=1} copy {sub(/^          /,""); print} /echo "Verified / {exit}' \
  .github/workflows/landing-release.yml > "$tmp/verify.sh"
cd "$tmp"
grep -q 'echo "Verified ' verify.sh
grep -q 'skopeo copy --preserve-digests' publish.sh
grep -q 'Pending anonymous verification' publish.sh
echo synthetic > candidate.json
export IMAGE=fixture.invalid/demo REVISION=example DIGEST=example
skopeo() {
  case "$1" in
    inspect)
      if [[ -f registry ]]; then
        [[ "$mode" != broken ]] || return 1
        cat registry
      else
        if [[ "$mode" == denied ]]; then echo denied >&2; else echo 'manifest unknown' >&2; fi
        return 1
      fi ;;
    copy)
      echo write >> writes
      cp candidate.json registry ;;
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
expect retry success 1
echo different > registry
expect collision failure 1
rm registry
expect first success 2
expect unchanged success 2
# Повтор без авторизации должен завершиться успешно без вызова задания публикации.
export GITHUB_STEP_SUMMARY="$tmp/summary" ID=fixture
DIGEST="sha256:$(sha256sum candidate.json | cut -d' ' -f1)"
export SERVICE_DIGEST="$DIGEST" SERVICE_ID=fixture
docker() {
  case "$1" in
    pull|rm|network|exec) return 0 ;;
    image) echo fixture ;;
    run) echo container ;;
    port) echo 127.0.0.1:8080 ;;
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
test "$(wc -l < writes)" = 2
echo 'Registry decision tests passed'
