#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."

# One scanner pin for rule tests, local edits, and CI.
semgrep=(uvx --python 3.12 --from semgrep==1.168.0 semgrep scan --metrics=off --disable-version-check --strict)
# Run each rule against its matching fixture; directory discovery skips hidden paths.
for rule in .semgrep/*.yaml; do
  "${semgrep[@]}" --test --config "$rule" "${rule%.yaml}.cs"
done
"${semgrep[@]}" --config .semgrep --error --include '*.cs' --exclude bin --exclude obj src/AsbExplorer
