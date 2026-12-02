#!/usr/bin/env bash
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
exec docker compose -f "$here/docker-compose.yml" up -d "$@"
