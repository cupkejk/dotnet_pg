#!/usr/bin/env bash
source "$(dirname "$0")/common.sh"
ensure_built
"$BIN_CLI" cluster
