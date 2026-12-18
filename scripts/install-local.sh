#!/bin/bash
# Build this checkout and replace the executable only after it passes the startup check.
# Set INSTALL_DIR to install outside ~/.local/bin. This script does not change PATH.
set -euo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
dest="${INSTALL_DIR:-$HOME/.local/bin}"
out="$(mktemp -d)"
trap 'rm -rf "$out"' EXIT

dotnet publish "$root/src/AsbExplorer/AsbExplorer.csproj" \
  -c Release --use-current-runtime -o "$out"
"$out/asb-explorer" --startup-smoke

mkdir -p "$dest"
install -m 755 "$out/asb-explorer" "$dest/asb-explorer"
echo "Installed $dest/asb-explorer"

if [[ ":$PATH:" != *":$dest:"* ]]; then
  echo "Add $dest to your PATH to run asb-explorer."
fi
