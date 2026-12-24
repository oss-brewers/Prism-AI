#!/usr/bin/env bash
# Thin wrapper so that the same targets run from a POSIX shell: ./build.sh verify
set -euo pipefail
exec pwsh -NoProfile -File "$(dirname "${BASH_SOURCE[0]}")/build.ps1" "$@"
