#!/usr/bin/env bash
# Builds all projects in Release mode.
source "$(dirname "$0")/common.sh"
dotnet build "$ROOT/ParkingLedger.slnx" -c "$CONFIG" -nologo
