# Space Station 14 — Android Launcher

Android launcher + game host for [Space Station 14](https://github.com/space-wizards/space-station-14),
built on the mobile port foundations from
[SolomonNumb1/space-station-14-mobile](https://github.com/SolomonNumb1/space-station-14-mobile).

> **Unofficial.** Not developed, provided or supported by the Space Wizards Federation.
> Do not report mobile issues via in-game `ahelp` or to Wizard's Den staff.
> Play at your own risk.

## What this repo contains

This repository is **not** a full fork of SS14. It contains the Android-specific parts that are
applied on top of upstream SS14 + RobustToolbox:

| Path | Contents |
| --- | --- |
| `Content.Android/` | Launcher UI, SDL3 host activity, content downloader, offline sandbox, crash reporter |
| `patches/` | Patch sets applied to upstream SS14 / RobustToolbox / Lidgren |
| `scripts/` | Resource/assembly packers for the APK and the native library build script |
| `docs/` | Working notes and the Android build walkthrough |

`setup.sh` clones upstream at the pinned commits and applies everything.

## Features

- **PC-launcher look and flow**: dark theme with the gold line, header with Discord/Website links and
  the account chip, tabs at the bottom, full-screen login / 2FA screens (SS14 account), guest mode.
- **Server browser** from the SS14 hub with search, filters, favorites, per-server details and links.
- **News tab** from `spacestation14.com` RSS.
- **Options tab**: language (EN/RU), account settings, compatibility mode (`display.compat` → GLES),
  touch-control editor, logs, cache cleanup, update check.
- **Game folder picker**: point the launcher at `resources.zip` or `Resources/manifest.yml` (for
  example a Steam install copied to the phone); it imports the content and can then mount it instead
  of downloading server content.
- **Touch controls**: virtual thumbstick, action buttons, per-server layouts, in-game UI scaling.
- **Offline sandbox / local server** (desktop-class devices only — warns on < 6 GB RAM).
- **Diagnostics**: crash reporter, log viewer.

## Requirements

- Linux x64 build host (Windows/macOS untested)
- .NET 10 SDK with the `android` workload
- Android SDK (API 36, build-tools 36) and NDK `26.3.11579264`
- JDK 21 (JDK 17 also works for the current toolchain)
- Python 3
- CMake / Ninja / autotools for rebuilding native libraries

## Quick start

```bash
./setup.sh                 # clones upstream SS14 into ./game and applies patches

export DOTNET_ROOT=/path/to/dotnet10
export ANDROID_HOME=/path/to/android-sdk
export ANDROID_NDK_HOME=$ANDROID_HOME/ndk/26.3.11579264
export JAVA_HOME=/path/to/jdk21

cd game
./scripts/build-android.sh            # release build with native AOT (~6 min)
./scripts/build-android.sh --fast     # iteration build without AOT (~90 s after an edit)
```

`build-android.sh` validates the toolchain paths (a stale `ANDROID_HOME` in the environment is
ignored) and runs MSBuild with `-m:$(nproc)`; `-j N` overrides the parallelism and `--install` runs
`adb install -r` afterwards.

The APK lands in `game/Content.Android/bin/Release/net10.0-android/`.
Native libraries in `Content.Android/lib/arm64-v8a/` are prebuilt; to rebuild them run
`./scripts/build-native-libs.sh` from the repo root (see `THIRD_PARTY_NATIVES.md`).

## Download

Grab the ready-made APK from the [latest release](https://github.com/KlevVid1/SS14-Launcher/releases/latest)
(`SS14-Android-<version>.apk`), then install it on the phone (Allow install from unknown sources) or
with `adb install -r <apk>` (package id `io.spacestation14.android`).

## Local test server (LAN)

`dev-server/` starts a development server the phone can join over Wi-Fi:

```bash
cd game
dotnet build Content.Server/Content.Server.csproj -c Release   # must keep OutputType=Exe
cd ..
./dev-server/run.sh            # prints http://<lan-ip>:1212/info
```

The server console is a FIFO: `echo "power_restore" > dev-server/console.fifo` charges every
battery and switches all APC breakers back on (handy for sandbox rounds that start unpowered).

In the launcher use **Direct Connect** with `ss14://<lan-ip>:1212` (or add it as a favorite).
For private LAN addresses with a matching engine version the launcher skips the content download
and mounts the resources bundled in the APK, because development servers do not host ACZ content.

The commands `--cvar build.download_url=...` and `build.manifest_url=...` make `/info` respond
immediately (otherwise Robust synthesizes an ACZ manifest for several seconds).

## Patches

- `patches/ss14-client.patch` — SS14 client changes (mobile-safe defaults, launcher support,
  UI tweaks; includes the launcher window/overlay sources under `Content.Client/Launcher/`).
- `patches/robusttoolbox.patch` — engine changes (SDL3/Android windowing, GLES, input, resources).
- `patches/lidgren.patch` — networking fixes for Android.
- `patches/upstream/` — the original patch sets from the reference mobile port, for provenance.

These are pinned to:

- SS14 `36c35d45a475d8b5f282af3047b2e887ba64b161`
- RobustToolbox `df4fc30b8f2e6bbf6b3ad5bc01c97f4767db5da7`
- Lidgren.Network `4a111ba2e392bc0adcf2b724999c40cbbaae4662`

## Graphics settings that actually matter on a phone

The client is CPU bound on low-end hardware: the render surface resolution barely changes the frame
rate, while these do (launcher: *Options → Controls & Settings → Sensitivity & Video*):

- **Sun shadows** - ~5.5 ms/frame, cosmetic only (default: off in the Fast profile).
- **Roof / ceiling overlay** - ~6.5 ms/frame; keeps roofed rooms dark, so turning it off shows more.
- **Camera zoom 1.2x-1.4x** - ~27% fewer visible tiles/sprites at 1.4x.
- **In-game UI scale** - 1.5x default; 0.75x-2.5x available.
- **Log Frame Timings** - writes a per-second tick/update/render breakdown to logcat for bug reports.

## Contributors

- **KlevVid** — project owner: PC-parity launcher UI, account login, game-folder picker,
  touch/UI fixes, testing.
- **SolomonNumb1** and **Ixee24** — initial Android port, native builds, multi-engine support,
  touch controls and crash reporter.
- **DeepSeek V4.1 Flash (OpenCode)** — AI contributor: launcher shell and tab pages, login/2FA
  gate, game-folder import (nested folders and archives), touch-to-mouse input, LAN dev-server
  support, manifest/permission and foreground-service fixes, build and device verification.

Every commit produced with this contributor carries a matching `Co-authored-by` trailer.

## License

MIT — see `LICENSE`. Space Station 14, RobustToolbox and their assets remain the property of the
Space Wizards Federation and their contributors; see `NOTICE.md`.
