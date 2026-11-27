#!/usr/bin/env bash
# Runs every end-to-end scenario against the environment started by ./run.sh up.
# Each test file creates its own organizations/users with a unique run suffix, so the suite can be re-run.
set -uo pipefail
E2E_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
export E2E_OUT="${E2E_OUT:-$E2E_DIR/out}"
mkdir -p "$E2E_OUT"
: > "$E2E_OUT/results.txt"
: > "$E2E_OUT/secrets.txt"
export RUN_ID="${RUN_ID:-$(date +%s | tail -c 6)}"
export GECIT_DATA_ROOT="${GECIT_DATA_ROOT:-$(cd "$E2E_DIR/.." && pwd)/data/gecit}"
tests=("$@")
[[ ${#tests[@]} -eq 0 ]] && tests=($(ls "$E2E_DIR"/tests/*.sh | sort))
failed=0
for t in "${tests[@]}"; do
  bash "$t" 2>&1 | tee "$E2E_OUT/$(basename "$t" .sh).log"
  rc=${PIPESTATUS[0]}
  [[ $rc -ne 0 ]] && { failed=1; echo "!! $(basename "$t") exited with $rc"; }
done
echo
echo "================ E2E RESULTS (run $RUN_ID) ================"
cat "$E2E_OUT/results.txt"
echo "PASS: $(grep -c '^PASS' "$E2E_OUT/results.txt")  FAIL: $(grep -c '^FAIL' "$E2E_OUT/results.txt")"
exit $failed
