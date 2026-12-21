#!/usr/bin/env bash
# Build SoDRestart.exe (32-bit, like the game) with the Zig toolchain in /mnt/shared/SoDOff/tools/zig. The result is
# committed and embedded in ModSettings.dll (ModSettings.csproj), so building the mod itself doesn't need Zig.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"
export ZIG_GLOBAL_CACHE_DIR=/mnt/shared/SoDOff/tools/zig-cache ZIG_LOCAL_CACHE_DIR=/mnt/shared/SoDOff/tools/zig-cache
ZIG=/mnt/shared/SoDOff/tools/zig/ziglang/zig
$ZIG cc -target x86-windows-gnu -Os -s -std=c17 -Wall -Wextra -Wl,--subsystem,windows -o SoDRestart.exe restart.c restart.rc -lgdi32 -lshell32
rm -f SoDRestart.pdb SoDRestart.lib
ls -l SoDRestart.exe
