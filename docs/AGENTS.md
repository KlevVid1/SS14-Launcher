# AGENTS.md — SS14 Android (handoff)

## Goal

Lightweight Android port of Space Station 14 (Redmi-class devices), reusing work from
https://github.com/SolomonNumb1/space-station-14-mobile (local clone: `mobile-reference/`).

## Hard constraints

- **Everything on `/mnt/B`** — home partition has no space. Toolchain:
  - .NET 10: `/mnt/B/dotnet10/dotnet` (`DOTNET_ROOT=/mnt/B/dotnet10`)
  - `DOTNET_CLI_HOME=/mnt/B/dotnet-home`, `NUGET_PACKAGES=/mnt/B/SS14/.nuget/packages`
  - Android SDK: `/mnt/B/android-sdk` (API 36, build-tools 36), NDK `26.3.11579264`
  - JDK: `/mnt/B/java21` (reports OpenJDK 17 despite the name; it worked for the earlier APK build)
- Android cannot "allocate N NVRAM" — emulate RAM limits via cache/texture/FPS settings, not fixed allocation.
- Steam desktop binaries **do not run on Android** — Steam playtest folder is only a resource source, not an executable.
- User said: **assemble first, don't test on device until told.**

## State (verified 2026-12-10)

- `RobustToolbox/` + root `Content.*`: `mobile-reference/patches/{mobile,mobile-lidgren,client-fixes}.patch` applied (reverse-check passes). Do not re-apply.
- Root `Content.Client` tweaks from earlier work stay: `OutputType=Library`, `Program.cs` uses `StartLibrary`, Android perf CVars in `EntryPoint.cs`.
- `Content.Android/`: full reference host ported from `mobile-reference/Content.Android/` with paths adapted (`../space-station-14/...` → `../...`). Contains `LauncherActivity*`, `MainActivity` (SDL host), `Launcher/` (hub/download/controls-editor), `OfflineSandbox*`.
  - Previous *simple* launcher (SAF folder picker + manual IP list, `com.spacewizards.ss14`, built & launched OK on Redmi 9 / Android 14) is backed up at `/tmp/opencode/simple-launcher-backup/` (`MainActivity.cs`, csproj, manifest). It is superseded by the reference host.
- PC-parity launcher shell: header (logo, Discord/Website, account chip), gold line, bottom tabs
  Home/Servers/News/Options, login gate (`LauncherActivity.PcLogin.cs`), tab pages
  (`LauncherActivity.PcShell.cs`), game-folder picker/import (`LauncherActivity.GameFolder.cs`,
  `Launcher/Storage/GameFolderStorage.cs`).
- Game folder accepts a whole install: deep scan (depth 4) for `Resources/manifest.yml` or
  resources.zip/client.zip/content.zip/`*resource*|*client*|*content*|*ss14*.zip`; archives with
  `Resources/` inside are extracted, plain resource packs are mounted as zip. Also "Choose .zip"
  via ACTION_OPEN_DOCUMENT. Imported content is mounted with `--mount-zip` / `--mount-dir` and
  skips ACZ downloads when "Use local game files" is on.
- `Content.Android/AndroidManifest.xml` is the one that wins (not `Properties/`); it must keep
  FOREGROUND_SERVICE* permissions or downloads/sandbox break.
- Sandbox uses `StartService` (not `StartForegroundService`) from the visible launcher; low-RAM
  (<6 GB) shows a warning + confirmation. Redmi 9 has 2.8 GB — do not expect a playable local server.
- Device-tested 2026-12-11: launcher, login/guest, tabs, hub, news, options, game-folder flow (nested
  folder + zip import), direct connect, `/info` + ACZ download start, game client reaches the main
  menu, **LAN server join works: handshake, session, spawn on Saltern and in-game UI clicks**.
- LAN dev servers: a dev server does not host ACZ content, so the launcher skips the download when
  the host is private (10/172.16-31/192.168) and the engine version matches the bundled one, mounting
  the APK's own `resources.zip` instead. Local test server lives in `server-local/` (run command in
  `ANDROID_WALKTHROUGH.md`).
- Touch: SDL touch mouse events stay disabled; `UserInterfaceManager.TouchFinger` drives the mouse
  itself (move + left button) for everything the mobile HUD did not claim. Default in-game UI scale
  is `1.5` (`display.uiScale`) on Android, slider range 0.75-2.5.
- Performance (2026-12-11, measured with `perf.log_interval`): the client is CPU bound. Frame is
  ~33 ms render (lights 13 ms incl. Roof 6.5 + SunShadow 5.5, entities 6 ms, rest of UI 7 ms) plus
  ~14 ms tick. Resolution barely matters. Launcher exposes sun shadows, roof overlay, camera zoom
  (`viewport.display_scale`) and a frame-timing log; GС heap limit is 512m on 2.8 GB devices because
  the phone swaps otherwise. Details in `ANDROID_WALKTHROUGH.md`.
- Downloaded engine versions (foreign servers): `EnginePatcher` rewrites the engine on device with
  Mono.Cecil and four patches (cached as `<engine dir>-p3`, each verified by re-reading the assembly):
  touch (`TouchFinger` -> `EngineTouchBridge`, reflection based), lighting gate
  (`DrawLightsAndFov` -> `EngineGfxBridge.LightsDisabled`), frame hook (`Clyde.Render` ->
  `EngineFrameBridge.OnFrame`) and camera zoom (`Eye.GetViewMatrix*` -> `EngineZoomBridge`). Settings
  reach a foreign engine through env vars (`SS14_ZOOM`, `SS14_LIGHTS`, `SS14_PERF`) because it has none
  of our cvars. On Android Cecil has no framework assemblies, so `DropUnresolvableConstants` removes
  default parameter values whose enum type cannot be resolved (stub creation throws there).
  Verified on device with a real downloaded 266.0.0 engine. Content-side patches (roof/zoom/light cvars) cannot be applied that way - they come from
  the server's `client.zip` on foreign versions. See `ANDROID_WALKTHROUGH.md`.
- Content from the network: `AczClient` implements the official ACZ protocol (manifest, batched
  `/download` POST, zstd, BLAKE2b). Content is stored **content addressed** in `ContentBlobStore`
  (`content_cache/blobs/<hash>` + `versions/<hash>.json`), so files shared between servers are
  downloaded and kept once; the mount zip is assembled from blobs (newest one kept, rest GC'd).
  Server-hosted ACZ content is preferred over the APK bundle (`!build.Acz`), and already-compressed
  files are stored without re-deflating. Verified on device: 6849 files downloaded, mounted, reached
  InGame without any game folder; the store itself has a desktop test suite. The status host no
  longer crashes when a client cancels a download (broken pipe).
- Content store tests: `tests/ContentStore.Tests` (desktop, no device) covers `ContentBlobStore` +
  `ContentZipAssembler`: accounting, dedup, byte-exact zip round trip, version metadata, 80/20 reuse,
  GC (versions/blobs/stale zips), edge cases (empty blob, .tmp leftovers, zero bytes, unicode paths),
  compression policy and a 7000 entry manifest scale run. Run: `dotnet run --project tests/ContentStore.Tests`.
- Freeze diagnostics: `GameLoop.LogFrameSpike` logs every frame >120ms with tick/update/render split
  and GC counters; `ResourceCache.TrackLoadTime` logs resource loads >40ms. Walking freezes were RSI
  PNG decoding on the main thread (computers.rsi 178ms); `RsiLoading.LoadImages` now reads bytes
  sequentially and decodes in parallel. Ambient OGG loading (up to 339ms) remains. Full asset
  preloading OOM-kills 2.7GB phones (GL 779MB), so it stays opt-in. GC cap on <=3.5GB devices is
  320m/16m (was 512m/32m) which halved the swapped part of the process.
- Server console: `server-local/start-console.sh` starts the LAN server with a FIFO console, e.g.
  `echo "power_restore" > server-local/console.fifo`. `power_restore` (admin, Debug flag) charges all
  batteries and switches every APC breaker back on - used to light up Saltern's station.
- `scripts/build-android-{resources,client-assemblies}.py` adapted to repo-root layout. `scripts/build-native-libs.sh` copied as-is (still assumes ref layout; see walkthrough).
- Native libs in `Content.Android/lib/arm64-v8a/`: `libSDL3.so`, `libfreetype{,6}.so`, `libopenal.so`, `libopenal_hook.so`, `libzstd.so`, `libsodium.so` (all arm64, Android 21). SDL3/FreeType/OpenAL were built by the previous agent; **zstd + sodium finished in this session** (sources/build dirs under `mobile-reference/native-build/`).
- Clean ACZ assemblies staged in `.clean-acz-bin/` (from `bin/Content.Client/`, built before patches).

## Build

Fastest: `./scripts/build-android.sh` (release, ~5m50s) or `./scripts/build-android.sh --fast`
(no native AOT, ~86 s after an edit, ~11 s when nothing changed). It validates toolchain paths and
runs MSBuild with `-m:$(nproc)`.

See `ANDROID_WALKTHROUGH.md`. Short version:

```sh
DOTNET_ROOT=/mnt/B/dotnet10 DOTNET_CLI_HOME=/mnt/B/dotnet-home \
NUGET_PACKAGES=/mnt/B/SS14/.nuget/packages \
ANDROID_HOME=/mnt/B/android-sdk ANDROID_NDK_HOME=/mnt/B/android-sdk/ndk/26.3.11579264 \
JAVA_HOME=/mnt/B/java21 SS14_ACZ_CLIENT_BIN=/mnt/B/SS14/.clean-acz-bin \
/mnt/B/dotnet10/dotnet build Content.Android/Content.Android.csproj -c Release \
  -p:AndroidPackageFormats=apk \
  -p:AndroidSdkDirectory=/mnt/B/android-sdk \
  -p:AndroidNdkDirectory=/mnt/B/android-sdk/ndk/26.3.11579264 \
  -p:JavaSdkDirectory=/mnt/B/java21
```

## Next steps (in order, after a green APK build)

1. Only when user allows testing: `adb install -r` the APK (app id `io.spacestation14.android`), smoke-test on Redmi 9, logcat.
2. If build fails on RID leakage into `net10.0` refs: reference csproj uses
   `GlobalPropertiesToRemove=RuntimeIdentifier;RuntimeIdentifiers;SelfContained` on project refs — keep it.
3. Signing: release keystore via env `AndroidSigningKeyStore/Alias/Pass/StorePass` (see ref workflow `.github/workflows/android-release.yml` in `mobile-reference/`); without it, debug signing is used.
