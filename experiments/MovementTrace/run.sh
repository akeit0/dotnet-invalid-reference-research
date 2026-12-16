#!/bin/sh
set -eu
cd "$(dirname "$0")"
out=$(mktemp -d)
trap 'rm -rf "$out"' EXIT
dotnet build -c Release ../ReferenceLab
dotnet build -c Release
for mode in move pin pin-gap; do
    DOTNET_TieredCompilation=0 DOTNET_gcServer=0 "${DOTNET_TRACE:-dotnet-trace}" collect \
        --providers Microsoft-Windows-DotNETRuntime:0x400001:4 --show-child-io --rundown false \
        -o "$out/$mode.nettrace" -- dotnet ../ReferenceLab/bin/Release/net10.0/ReferenceLab.dll "--$mode" \
        > "$out/$mode.txt"
    cat "$out/$mode.txt"
    dotnet bin/Release/net10.0/MovementTrace.dll "$out/$mode.nettrace" "$out/$mode.txt"
done
