#!/usr/bin/env bash
# Extrae el perfil real del portfolio y levanta JobHunter.
set -euo pipefail
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

if [[ ! -f "$root/data/profile.json" ]]; then
  node "$root/tools/profile.mjs"
fi

exec dotnet run --project "$root/src/JobHunter.Web" --urls "${1:-http://127.0.0.1:5199}"
