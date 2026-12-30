#!/bin/bash
set -eu
cd "$(dirname "$0")"
exec /usr/bin/env python3 -B install_steam.py --update
