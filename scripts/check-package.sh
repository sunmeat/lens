#!/usr/bin/env bash
set -euo pipefail
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
artifacts="$(cd "${1:-$root/artifacts}" && pwd)"
cd "$root"
dotnet run --project scripts/Lens.Verify -c Release -- package "$root" "$artifacts"
