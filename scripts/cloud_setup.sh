#!/usr/bin/env bash
# One-shot setup for a fresh Linux machine / Claude Code cloud session.
#   bash scripts/cloud_setup.sh            # .NET 11 SDK + TypeScript v7.1.2 reference + build
#   bash scripts/cloud_setup.sh --oracle   # also build the Go oracle and dump the corpus (scanner/parser/binder lanes)
# Safe to re-run: each step is skipped when already done.
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
want_oracle=0
[[ "${1:-}" == "--oracle" ]] && want_oracle=1

# 1. .NET SDK (version pinned by global.json, rollForward latestFeature)
need_sdk=1
if command -v dotnet >/dev/null 2>&1 && dotnet --list-sdks | grep -q '^11\.'; then need_sdk=0; fi
if [[ $need_sdk == 1 ]]; then
  echo "== installing .NET 11 SDK into \$HOME/.dotnet"
  curl -sSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
  bash /tmp/dotnet-install.sh --channel 11.0 --install-dir "$HOME/.dotnet"
  export PATH="$HOME/.dotnet:$PATH" DOTNET_ROOT="$HOME/.dotnet"
  echo 'export PATH="$HOME/.dotnet:$PATH" DOTNET_ROOT="$HOME/.dotnet"' >> "$HOME/.bashrc"
fi
dotnet --version

# 2. Reference checkout (Go compiler sources, test corpus, baselines)
python3 "$ROOT/scripts/fetch_reference.py"

# 3. Build (lane branches marked "does not compile" in docs/STATUS.md are expected to fail here)
dotnet build "$ROOT/TsSharp.slnx" -v:q -nologo -m:4 || echo "!! build failed (expected on WIP branches that don't compile yet)"

# 4. Optional: Go oracle (needs Go; the reference module requests Go 1.27, fetched via GOTOOLCHAIN=auto)
if [[ $want_oracle == 1 ]]; then
  command -v go >/dev/null 2>&1 || { echo "!! Go is not installed; install Go >= 1.22 (it will fetch 1.27 itself)"; exit 1; }
  python3 "$ROOT/scripts/build_oracle.py"
  python3 "$ROOT/scripts/run_oracle.py"
fi
echo "== setup done"
