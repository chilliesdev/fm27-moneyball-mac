#!/bin/bash
set -euo pipefail
root="$(cd "$(dirname "$0")/../.." && pwd)"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
ditto -x -k "${1:?Pass the installer ZIP}" "$tmp"
app="$tmp/Moneyball Installer.app"
codesign --verify --deep --strict "$app"
swiftc -target arm64-apple-macos13.0 -module-cache-path "${SWIFT_MODULE_CACHE:-$tmp/modules}" \
    "$root/installer/macos/Install.swift" "$root/installer/macos/Steam.swift" "$root/tests/installer/main.swift" -o "$tmp/check"
"$tmp/check" "$app/Contents/Resources" "${2:-}"
