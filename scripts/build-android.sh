#!/usr/bin/env bash
# Builds the Android APK for Space Station 14.
#
# Usage:
#   scripts/build-android.sh              # full Release build (AOT, what releases use)
#   scripts/build-android.sh --fast       # skip AOT: much faster, JIT at runtime (iteration only)
#   scripts/build-android.sh -j 12        # MSBuild parallelism (default: all cores)
#   scripts/build-android.sh --install    # adb install -r the produced APK afterwards
#   scripts/build-android.sh --no-restore # skip the restore pass once packages are cached
#
# Environment defaults follow AGENTS.md (everything lives on /mnt/B).
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

# The surrounding shell may have stale toolchain variables (e.g. ANDROID_HOME pointing at a
# non-existent SDK), so every path is verified and falls back to the documented /mnt/B layout.
pick_dir() {
    if [ -n "${1:-}" ] && [ -d "$1" ]; then echo "$1"; else echo "$2"; fi
}

DOTNET_ROOT="$(pick_dir "${DOTNET_ROOT:-}" /mnt/B/dotnet10)"
export DOTNET_ROOT
export DOTNET_CLI_HOME="${DOTNET_CLI_HOME:-/mnt/B/dotnet-home}"
export NUGET_PACKAGES="${NUGET_PACKAGES:-$ROOT/.nuget/packages}"
ANDROID_HOME="$(pick_dir "${ANDROID_HOME:-}" /mnt/B/android-sdk)"
if [ ! -d "$ANDROID_HOME/platforms" ]; then ANDROID_HOME=/mnt/B/android-sdk; fi
export ANDROID_HOME
export ANDROID_NDK_HOME="$(pick_dir "${ANDROID_NDK_HOME:-}" /mnt/B/android-sdk/ndk/26.3.11579264)"
export JAVA_HOME="$(pick_dir "${JAVA_HOME:-}" /mnt/B/java21)"
export SS14_ACZ_CLIENT_BIN="${SS14_ACZ_CLIENT_BIN:-$ROOT/.clean-acz-bin}"

DOTNET="$DOTNET_ROOT/dotnet"
[ -x "$DOTNET" ] || DOTNET="dotnet"

FAST=0
INSTALL=0
RESTORE=1
JOBS="$(nproc 2>/dev/null || echo 4)"
CONFIG=Release

while [ $# -gt 0 ]; do
    case "$1" in
        --fast) FAST=1 ;;
        --install) INSTALL=1 ;;
        --no-restore) RESTORE=0 ;;
        -j) shift; JOBS="$1" ;;
        -j*) JOBS="${1#-j}" ;;
        -c|--configuration) shift; CONFIG="$1" ;;
        -h|--help) sed -n '2,14p' "$0"; exit 0 ;;
        *) echo "unknown argument: $1" >&2; exit 2 ;;
    esac
    shift
done

PROJECT="Content.Android/Content.Android.csproj"

COMMON_ARGS=(
    "$PROJECT"
    -c "$CONFIG"
    -m:"$JOBS"
    -p:BuildInParallel=true
    -p:AndroidPackageFormats=apk
    -p:AndroidSdkDirectory="$ANDROID_HOME"
    -p:AndroidNdkDirectory="$ANDROID_NDK_HOME"
    -p:JavaSdkDirectory="$JAVA_HOME"
    -p:UseSharedCompilation=true
    -clp:ErrorsOnly
    -v:m
)

if [ "$FAST" = "1" ]; then
    # Native AOT is by far the most expensive part of the build and only affects runtime speed,
    # not correctness, so iteration builds skip it.
    COMMON_ARGS+=( -p:RunAOTCompilation=false -p:AndroidEnableProfiledAot=false )
    echo "==> fast build (no AOT), jobs=$JOBS"
else
    echo "==> release build (AOT), jobs=$JOBS"
fi

START=$(date +%s)

if [ "$RESTORE" = "1" ]; then
    "$DOTNET" restore "$PROJECT" --verbosity quiet >/dev/null
fi

"$DOTNET" build "${COMMON_ARGS[@]}" --no-restore

ELAPSED=$(( $(date +%s) - START ))
APK="Content.Android/bin/$CONFIG/net10.0-android/io.spacestation14.android-Signed.apk"
if [ -f "$APK" ]; then
    SIZE=$(du -h "$APK" | cut -f1)
    echo "==> $APK ($SIZE) in ${ELAPSED}s"
else
    echo "==> build finished in ${ELAPSED}s, but $APK is missing" >&2
    exit 1
fi

if [ "$INSTALL" = "1" ]; then
    adb install -r "$APK"
fi
