#!/usr/bin/env bash
# Clones upstream Space Station 14 at the pinned commits, applies the Android patches and
# copies the launcher sources into the checkout. Afterwards build with:
#
#   cd game
#   dotnet build Content.Android/Content.Android.csproj -c Release -p:AndroidPackageFormats=apk
#
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
GAME_DIR="${GAME_DIR:-$ROOT/game}"

SS14_REPO="${SS14_REPO:-https://github.com/space-wizards/space-station-14.git}"
SS14_COMMIT="36c35d45a475d8b5f282af3047b2e887ba64b161"
ROBUST_COMMIT="df4fc30b8f2e6bbf6b3ad5bc01c97f4767db5da7"
LIDGREN_COMMIT="4a111ba2e392bc0adcf2b724999c40cbbaae4662"

if [ -e "$GAME_DIR" ]; then
    echo "error: $GAME_DIR already exists; remove it or set GAME_DIR" >&2
    exit 1
fi

echo "==> Cloning SS14 into $GAME_DIR"
git clone "$SS14_REPO" "$GAME_DIR"
cd "$GAME_DIR"
git checkout "$SS14_COMMIT"
git submodule update --init --recursive

echo "==> Pinning engines"
git -C RobustToolbox checkout "$ROBUST_COMMIT"
git -C RobustToolbox/Lidgren.Network/Lidgren.Network checkout "$LIDGREN_COMMIT"

echo "==> Applying patches"
git apply "$ROOT/patches/ss14-client.patch"
git -C RobustToolbox apply "$ROOT/patches/robusttoolbox.patch"
git -C RobustToolbox/Lidgren.Network/Lidgren.Network apply "$ROOT/patches/lidgren.patch"

echo "==> Copying launcher sources"
cp -r "$ROOT/Content.Android" "$GAME_DIR/Content.Android"
mkdir -p "$GAME_DIR/scripts"
cp "$ROOT"/scripts/* "$GAME_DIR/scripts/"

cat <<EOF

Done. Build:

  cd "$GAME_DIR"
  dotnet build Content.Android/Content.Android.csproj -c Release -p:AndroidPackageFormats=apk

Make sure DOTNET_ROOT, ANDROID_HOME, ANDROID_NDK_HOME and JAVA_HOME point at your toolchain.
EOF
