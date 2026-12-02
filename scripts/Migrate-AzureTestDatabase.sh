#!/usr/bin/env bash
set -euo pipefail
if [[ "${BUILD_SOURCEBRANCH:-}" != refs/heads/develop ]]; then
  echo 'This compatibility entry point only migrates test from develop.' >&2
  exit 1
fi
exec bash "$(dirname "$0")/Migrate-AzureDatabase.sh"
