"""Run the unpacked release executable without a terminal or a real profile."""

import os
from pathlib import Path
import subprocess
import sys
import tempfile


executable = Path(sys.argv[1]).resolve(strict=True)
with tempfile.TemporaryDirectory() as tmp:
    home = Path(tmp)
    env = dict(os.environ, HOME=tmp, USERPROFILE=tmp, XDG_CONFIG_HOME=tmp,
               DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(home / "bundle"))
    result = subprocess.run([executable, "--startup-smoke"], cwd=home, env=env,
                            stdin=subprocess.DEVNULL, capture_output=True,
                            text=True, timeout=30)
    if result.returncode or result.stdout.strip() != "Startup OK":
        sys.exit(f"Startup smoke failed ({result.returncode}): {result.stdout} {result.stderr}")
    if (home / ".config" / "asb-explorer").exists():
        sys.exit("Startup smoke initialized profile storage")
