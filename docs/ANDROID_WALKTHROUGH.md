# ANDROID_WALKTHROUGH.md — SS14 Android build log / handoff

Sources of truth: Copilot Chat history in `~/.config/Code - OSS/User/globalStorage/emptyWindowChatSessions/4d227df5-*.jsonl` (previous agent ran out of Copilot quota before writing these docs), `mobile-reference/` (clone of SolomonNumb1/space-station-14-mobile), this repo's git status.

## Timeline

1. **Base port attempt.** Cloned SS14 to `/mnt/B/SS14`, installed .NET 10 + Android workload + SDK (API 36) + JDK + NDK 26.3 — all on `/mnt/B`.
2. **First blockers.** `XA5300` before SDK existed; then `android-arm64` RID leaked into plain `net10.0` `Robust.Client` ref → missing `Microsoft.NETCore.App.Runtime.android-arm64` runtime pack. `GlobalPropertiesToRemove` attempts in `RobustToolbox/Imports/Client.props` were reverted by the previous agent.
3. **Simple launcher (done, tested by previous agent).** Standalone launcher APK (`com.spacewizards.ss14`, 3.6 MB): server list + manual `host:port`, SAF folder picker with persistent URI permission, honest "game module not connected" status. Installed and launched on real Redmi 9 (Android 14/API 34, arm64-v8a) via ADB; no crashes. SAF cannot grant the storage root — needs a nested folder. Backup: `/tmp/opencode/simple-launcher-backup/`.
4. **Switch to reference port (in progress when quota died).**
   - `mobile-reference` cloned; patches `mobile.patch`, `mobile-lidgren.patch`, `client-fixes.patch` applied to `RobustToolbox/` (incl. `Lidgren.Network/`) and root — verified applied via `git apply --check --reverse`.
   - `Robust.Client` and `Content.Client` desktop builds: 0 errors (`.robust-mobile-build.log`, `.content-mobile-build.log`).
   - Native libs built for arm64/Android 21: SDL3, FreeType, OpenAL + `libopenal_hook` — done; zstd configure had run but no `.so` copied yet; libsodium not started.
5. **This session (assembly only, no device testing).**
   - Ported `mobile-reference/Content.Android/` → `Content.Android/` (full launcher + SDL host + offline sandbox), adapted csproj paths `../space-station-14/...` → `../...`, adapted the two `scripts/build-android-*.py` packers to repo-root layout.
   - Built remaining natives: `libzstd.so` (zstd 1.5.7, existing source in `mobile-reference/native-build/zstd`) and `libsodium.so` (1.0.20-RELEASE via `dist-build/android-armv8-a.sh`, NDK 26.3) → `Content.Android/lib/arm64-v8a/`.
   - Staged clean ACZ assemblies: `.clean-acz-bin/` ← `bin/Content.Client/{Content.Client,Content.Shared,Content.Shared.Database}.dll`, exported as `SS14_ACZ_CLIENT_BIN`.
   - Started full Release APK build (log: `.build-android-full.log`).
   - **Result: BUILD SUCCEEDED** (rc=0, 0 errors, 701 warnings, 7m52s). APK:
     `Content.Android/bin/Release/net10.0-android/io.spacestation14.android-Signed.apk` — 373 MB,
     debug-signed (no release keystore configured), contains `assets/resources.zip` (218 MB),
     `assets/client_assemblies.zip` and all `lib/arm64-v8a/*.so`. Not installed/tested on device (per user).
     Warnings to know: `XA0141` — native libs lack 16 KB page size alignment (Android 16 will require it;
     fine for Redmi 9 / Android 14); `XA4301` duplicates ignored (harmless).
   - **PC-launcher UI parity (this session, green build 12:42, 0 errors):** shell rewritten to match
     SS14.Launcher's `MainWindowContent`: header (logo 58dp, Discord + Website links, account dropdown
     right-aligned), 2dp gold line, content pages, and a **bottom tab strip** (`TabStripPlacement=Bottom`)
     with Home / Servers / News / Options + version bottom-right.
     Pages: Home = favorites (gold "Favorite Servers" heading, +/refresh, footer Direct Connect /
     Run content bundle), Servers = ListText line, table header (name/time/players/connect), list and
     PC-style bottom row (search/filters/refresh), News = RSS from spacestation14.com/post/index.xml
     (headline buttons -> browser), Options = language switch, account settings, Compatibility mode
     (maps to `display.compat` cvar for the GLES path), Controls & Settings, sandbox, logs, clear
     engines/server content. Direct Connect is a dialog like PC's `DirectConnectDialog` (not a tab).
     Login gate (previous work) unchanged: logged-out shows full-screen login/TFA.
     Files: `LauncherActivity.PcShell.cs` (new), `LauncherActivity.cs` shell/enum/RenderServerList,
     `LauncherActivity.Favorites.cs` heading style; new strings `launcher_news_*`, `launcher_options_*`,
     `launcher_direct_*`, `launcher_run_bundle` (EN+RU). Not device-tested.
   - **Login gate (earlier work, kept):** `LauncherActivity.PcLogin.cs` mirrors
     `MainWindowLogin`/`LoginView`/`AuthTfaView`: logged-out users get a full-screen login (username,
     password + Show password, Forgot/Resend via account site, Register, separate 6-digit TFA screen with
     recovery-code and cancel) instead of tab content. Guest name remains a mobile-only alternative and
     the login bottom stripe carries Logs + Offline Sandbox. Strings `launcher_pc_*` in EN+RU.

   - **Game folder picker (this session):** `Launcher/Storage/GameFolderStorage.cs` +
     `LauncherActivity.GameFolder.cs`. Options has "Game folder" (pick via SAF `ACTION_OPEN_DOCUMENT_TREE`,
     persisted read grant); first launch after the disclaimer prompts once (delayed 600 ms so the
     disclaimer dismisses first). The scanner looks for `resources.zip` or `Resources/manifest.yml`
     (root + one level down); on success it imports into `filesDir/game_content/` and the launcher can
     mount it (`--mount-zip` / new `--mount-dir`) and skip ACZ downloads when "Use local game files"
     is on. Verified on device: picking `Space Station 14 Playtest` (desktop Steam launcher binary
     folder, no content) correctly reports "nothing usable found"; picking a folder with
     `Resources/manifest.yml` imports and updates the Options label.
   - **Manifest fix:** the merged manifest only had INTERNET/ACCESS_NETWORK_STATE (root
     `Content.Android/AndroidManifest.xml` won), so `startForeground` was denied and the sandbox service
     was killed/restarted. Root manifest now carries FOREGROUND_SERVICE, FOREGROUND_SERVICE_DATA_SYNC,
     POST_NOTIFICATIONS, WAKE_LOCK, RECORD_AUDIO + microphone feature.
   - **Sandbox on weak devices:** `StartForegroundService` was replaced with `StartService` from the
     visible launcher (no 5 s deadline on slow mono init; fixed the ANR). Sandbox dialog now detects
     total RAM and shows a red warning + confirmation under 6 GB (Redmi 9 has 2.8 GB).
   - **Device test (Redmi 9, Android 14, 2.8 GB RAM):** installed and verified: disclaimer, login gate
     (no tabs while logged out), guest login, header links, Home/Servers/News/Options, hub list
     (176 servers), News RSS, Options incl. game folder flow, Direct Connect dialog, server `/info`
     fetch and ACZ content download start (foreground service OK, progress UI). Full content download
     (6808 files, CPU-bound) was cancelled — not completed on this device. Not verified: entering a
     live round.

   - **Game folder accepts a whole install (follow-up):** scan is now BFS up to 4 levels and also
     recognises `client.zip` / `content.zip` / `*resource*|*client*|*content*|*ss14*.zip`; archives
     that contain `Resources/manifest.yml` are extracted into app storage, while plain resource packs
     are mounted as zip. Added "Choose .zip" (ACTION_OPEN_DOCUMENT) next to "Choose folder" in the
     Options dialog and in the first-run prompt. Display names are cleaned (`primary:Download/...`
     → `Download` / `file.zip`). Verified: nested `A/B/Resources` folder import and a client.zip-style
     archive (extracted to `Resources/`); label and "Content:" status update correctly.
   - **Does it launch? (verified):** yes. On the Redmi 9 the client process starts, initialises the
     style sheet and reaches `Content.Client.MainMenu.MainScreen`; screenshot shows the space main menu
     with Username/Server Address and the mobile controls (EXAM/DROP/BAG/…, thumbstick, SRV badge). The
     offline sandbox auto-connect to 127.0.0.1:32124 failed once ("no response from remote host") and
     the local server process was restarted by the OS under memory pressure (2.8 GB device), so a
     playable local round is not expected there. A real-server join still needs the ACZ download to
     finish.

   - **Touch input (critical fix):** SDL's touch-mouse hint is kept at `0`; instead
     `UserInterfaceManager.TouchFinger` now converts fingers the HUD did not claim into mouse
     move + left click. Before this, touches only reached the mobile overlay, so the game UI and
     world ignored taps (only HUD buttons like ESC/EDIT worked) and at most hover highlights
     appeared. Verified on device: tapping the rules acceptance, opening the game menu (ESC) and
     the Options window works with a finger.
   - **UI scale:** launcher passes `display.uiScale = 2.0` by default (was 1.0) so the in-game UI
     and windows are usable on a phone. Configurable via Controls & Settings → In-Game UI Scale.
   - **LAN test server:** built from this repo, config at `server-local/server_config.toml`,
     data in `server-local/data`. Run (server binary must be built without `FullRelease` so it keeps
     `OutputType=Exe`):
     ```
     dotnet build Content.Server/Content.Server.csproj -c Release
     dotnet bin/Content.Server/Content.Server.dll --config-file server-local/server_config.toml \
       --data-dir server-local/data --cvar auth.mode=2 --cvar game.map=Saltern \
       --cvar game.map_rotation=false --cvar game.lobbyenabled=false \
       --cvar build.download_url=http://<lan-ip>:1212/client.zip \
       --cvar build.manifest_url=http://<lan-ip>:1212/manifest.txt
     ```
     The `build.download_url` override is what makes `/info` fast: without it the status host
     synthesizes an ACZ manifest (~7s) and a broken pipe on a timeout can crash the server (also
     patched: the status host no longer rethrows while sending its own error response).
   - **Verified LAN join (Redmi 9 → 192.168.1.249):** `/info` served, launcher used bundled
     resources, client handshake + serializer handshake, session `AndroidPlayer`, spawned as
     `Falena Nightwish (MobMoth)` on Saltern, game menu and Options open by touch.

## Performance notes (measured on Redmi 9: 2.8 GB, 2340x1080, Android 14)

The client is **CPU bound**, not GPU bound: during gameplay the render surface resolution makes
almost no difference (720p vs native 1080p: +1 FPS), the GPU driver thread sits at ~13% and the
main `SDLThread` stays at ~88% of one core.

Enable the built-in breakdown with `perf.log_interval=5` (launcher: Controls & Settings →
Sensitivity & Video → *Log Frame Timings*). A typical frame in a station corridor:

```
perf:     fps=20 tick=14ms update=2ms render=33ms
clyde:    ui=30ms (viewport=24ms: lights 13ms, entities 6ms, grids 0.8ms, overlays 2.5ms)
overlay:  RoofOverlay 6.5ms, SunShadowOverlay 5.5ms, LightBlur 1ms, Stencil 0.9ms
```

What actually moves the needle, in order:

| Change | Saving | Notes |
| --- | --- | --- |
| Sun shadows off (`light.sun_shadows=false`) | ~5.5 ms | Cosmetic only, default off in the launcher |
| Roof overlay off (`light.roof_overlay=false`) | ~6.5 ms | Keeps room contents hidden normally, so it is a gameplay choice |
| Camera zoom 1.2–1.4 (`viewport.display_scale`) | ~4 ms | ~27% fewer visible tiles/sprites at 1.4 |
| Lighting off (`light.enabled=false`) | ~13 ms | Removes darkness and the FOV cone: a cheat, not exposed in the UI |
| Render resolution 900p/720p | ~1 ms | Only helps GPUs; useless here |

Memory matters as much as raw CPU: on a 2.8 GB device the process sits at ~350 MB managed heap
plus ~270 MB of GL textures, and the difference goes straight into swap (`SwapFree: 0`), which
makes `kswapd0` burn CPU and produces the 12–14 FPS dips. `MONO_GC_PARAMS` therefore uses
`soft-heap-limit=512m` on constrained devices instead of 1 GB.

Implemented optimizations (no visual change):
- `RoofOverlay` merges horizontal tile runs into single rects and skips the per-tile entity lookup
  when a grid has no roof entities; both roof kinds are drawn in one render target pass.
- `ZoomScaledEye` (`viewport.display_scale`) applies a camera zoom without touching the networked
  eye component, so it works on any server.

## Engine patcher (downloaded engine versions)

The launcher can download stock engine builds for servers that run a different engine version
(SolomonNumb1's `android-engines` release). Those packages contain only `Robust.*` assemblies and
they are loaded into a separate `AssemblyLoadContext`, so the patched assemblies inside the APK are
not used - without help, touch input would be broken there (only the HUD buttons would work).

`Content.Android/EnginePatcher.cs` fixes that on the fly, on device:

1. `EnginePatcher.TryPatch(engineDir)` copies the engine directory to `<dir>-p1` and rewrites
   `Robust.Client.dll` with Mono.Cecil: the body of `UserInterfaceManager.TouchFinger` becomes a
   single call into `Content.Android.EngineTouchBridge.Handle(this, args)`.
2. `EngineTouchBridge` (in the APK, default load context) does the real work with reflection:
   the HUD still gets touches first (`MobileOverlay.HandleTouch` returns "claimed"), everything else
   moves the pointer and presses/releases the left mouse button.
3. The result is verified by re-reading the patched assembly (the bridge call must be present) and
   the directory is cached with a marker file, so the patch runs once per engine version.

Additionally, the pass adds:

- **lighting gate**: the first instructions of `Clyde.DrawLightsAndFov` become
  `if (EngineGfxBridge.LightsDisabled()) return;`, so the "Lighting: Off" launcher setting also works on
  foreign engines (opt-in, it removes darkness and the FOV cone).
- **frame hook**: `Clyde.Render()` starts with a call to `EngineFrameBridge.OnFrame()`, which gives the
  host an FPS/frame-time counter (`[EngineFrames]` in logcat) even though a foreign engine has no
  `perf.log_interval` cvar.

The same pass also applies the **camera zoom** to downloaded engines, where none of our content-side
cvars exist:

- `Robust.Shared.Graphics.Eye.GetViewMatrix`, `GetViewMatrixInv` and `GetViewMatrixNoOffset` get three
  instructions prepended: `renderScale *= EngineZoomBridge.Factor`. The culling bounds and the
  screen<->world conversions use the same matrices, so input stays accurate.
- The factor travels through the `SS14_ZOOM` environment variable (set by `MainActivity` from the
  launcher's camera zoom setting); a foreign assembly has none of our cvars and env is the simplest
  channel that does not require touching its configuration system.

Compatibility: the injected IL is minimal and the bridges probe the engine's members at runtime, so
it adapts to different versions (verified against 266.0.0 - where the pointer lives in
`Clyde._currentHoveredWindow.LastMousePos` and is moved through `Clyde.SendMouseMove` - and against
298.0.0, which has `IClydeInternal.SetSyntheticMousePosition` and a 9 parameter `KeyEventArgs`
constructor). If anything does not match, that patch is skipped; if nothing can be applied the
patcher returns the original engine directory and the game runs unpatched instead of crashing.

Patches are verified by re-reading the written assembly: the touch call must exist, and all three eye
methods must call the zoom bridge. A full body-by-body diff of the patched engine against the
original shows changes in exactly those methods and nothing else.

Cecil cannot resolve assemblies that only exist inside the APK (OpenTK's OpenGL bindings, framework
assemblies). Two things handle that:

- `TolerantResolver.PrepareStubs` pre-creates stub types for referenced external types;
- `TolerantResolver.DropUnresolvableConstants` drops default parameter/field values whose type cannot
  be resolved. This is what actually makes it work on Android: there Cecil has no framework
  assemblies on disk, `TypeSystem.Object` cannot be resolved and stub creation throws
  (`NullReferenceException` in `AddStubType`, seen in logcat). Default values only matter to the
  compiler at call sites, so removing them is safe.

Device verification (Redmi 9, 2026-12-12): the LAN server advertised `engine_version=266.0.0`, the
launcher downloaded the real 266.0.0 package, patched it, verified it and loaded the patched
assemblies:

```
[EnginePatcher] rewrote UserInterfaceManager.TouchFinger
[EnginePatcher] patched Clyde.DrawLightsAndFov (lighting gate)
[EnginePatcher] patched Clyde.Render (frame hook)
[EnginePatcher] verification ok (touch, lights, frames)
[EnginePatcher] patched 3 Eye view matrix methods
[EnginePatcher] patched engine ready at .../8B91...-p3 (touch, lights, frames, zoom)
[DynamicEngine] Selected '266.0.0' ... Loaded 266.0.0.0 from ...-p3
```

The client then failed while loading prototypes, because the test server served a 223 byte
`client.zip` with only `manifest.yml` - a content error, not an IL one. Startup, serialization and
prototype loading all ran on the patched engine.

What this does **not** patch: content-side work (roof tile merging, camera zoom, the extra lighting
cvars). Those live in `Content.Client`/`Content.Shared`, and for a foreign version they come from the
server's `client.zip`, so they only apply when the APK's own content is used (LAN / matching version).

## Content download (ACZ) - no game folder needed

The launcher speaks the same ACZ protocol as the official launcher (`AczClient`): it fetches
`/manifest.txt` ("Robust Content Manifest 1"), POSTs batches of file indices to `/download` with
`X-Robust-Download-Protocol: 1`, decompresses the zstd stream, verifies every file with BLAKE2b,
reuses files from the previous cache zip (and from a fresh `.partial.zip` after a cancel) and writes
the result as one zip in `content_cache/`, which the engine mounts with `--mount-zip`.

### Content addressed store (like the official launcher's `content.db`)

Files downloaded from any server are stored **once**, named by their BLAKE2b hash
(`ContentBlobStore`):

```
content_cache/
  blobs/AB/ABCDEF...        file contents, one copy per unique file
  versions/<hash>.json      path -> hash list for one server build
  <hash>.zip                assembled mount zip for the newest build
```

- reuse is per **file content**, not per server: a second server that shares 80% of the files only
  downloads the remaining 20%;
- an interrupted download resumes by itself, because finished files are already blobs;
- `CollectGarbage` keeps the newest three version lists, the newest assembled zip, and deletes every
  blob no longer referenced (so old servers do not leak disk);
- assembled zips are just a cache: they are rebuilt from local blobs in a couple of seconds.

Two more fixes in the same area:

- **Do not re-deflate media.** Files used to be written with `CompressionLevel.Fastest`, which
  burned minutes of CPU re-compressing PNG/OGG/assemblies on the phone.
  `ContentZipAssembler.CompressionFor` stores already-compressed extensions uncompressed.
- **Prefer server content when the server hosts ACZ** (`!build.Acz` in the bundled-content
  shortcut). A fork can run the same engine version with different resources, and the APK's bundled
  pack would then be wrong.

The store and the zip assembly are Android-free and covered by `tests/ContentStore.Tests` in the
repository (`dotnet run --project tests/ContentStore.Tests`): blob accounting, duplicate suppression,
byte-exact zip round trip, version metadata, 80/20 reuse across two builds, garbage collection
(versions, blobs and stale zips), edge cases (empty/truncated blob, `.tmp` leftovers, zero byte files,
unicode paths, missing blob), compression policy and a 7000 entry manifest scale run (2000 files
assembled in ~30 ms).

Device verification (2026-12-12, Redmi 9): direct connect to the LAN server with ACZ enabled (engine
298, so no engine download). After the store rewrite the launcher logged
`Content update: 0 files from the shared store, downloading 6850` (first run, empty store), assembled
`content_cache/CD75...zip` and the client reached InGame. The second connect to the same server
launched straight from the assembled zip. No game folder was involved.

Also fixed on the server side: `StatusHost.Acz` wrote the manifest/download streams without any error
handling, so cancelling a download from the launcher (or suspending the app) killed the whole server
with an unhandled `HttpListenerException: Broken pipe`. The manifest copy and the download stream are
now wrapped like the other responses.

Also fixed while testing: `StatusHost.RespondAsync` crashed the whole server with an unhandled
`HttpListenerException: Broken pipe` when a client cancelled a download mid-response. String, byte
and JSON responses now swallow IO/disposed-connection errors.

**Speed tip:** phone Wi-Fi gave ~20 KB/s on that download, which is unusable for ~350 MB. With
`gnirehtet` (reverse tethering over USB) the same download finished in about a minute:
`gnirehtet run` (relay + VPN), stop with `gnirehtet stop`.

## Build times (8 cores, warm NuGet cache)

Use `scripts/build-android.sh`. It verifies the toolchain paths (the surrounding shell may have a stale
`ANDROID_HOME`), parallelises MSBuild (`-m:$(nproc)`), skips restore on request and picks the profile:

| Command | Time | APK |
| --- | --- | --- |
| `scripts/build-android.sh --fast` (nothing changed) | ~11 s | 283 MB |
| `scripts/build-android.sh --fast` (after a source edit) | ~86 s | 283 MB |
| `scripts/build-android.sh` (release, native AOT) | ~5 min 50 s | 374 MB |

Native AOT is the whole difference: it costs ~4.5 minutes and ~90 MB of APK, and only affects runtime
speed, so iteration builds skip it with `--fast`. `-j N` overrides the parallelism, `--install` runs
`adb install -r` afterwards.

## Diagnosing freezes

The client logs two kinds of diagnostic lines (both cheap, always on):

- `frame spike 250ms (tick 12.1, update 1.4, render 236.4, gc0 12, gc1 0, gc2 0, heap 342MB, total spikes 3)`
  - `GameLoop.LogFrameSpike` logs any frame longer than 120 ms, at most once per second, with the
  phase breakdown. If the time sits in `render`, it is GPU/upload work; in `tick`/`update`, it is
  simulation or managed allocations; a rising `gc2` with the heap near the limit points at a major GC.
- `slow RSIResource load 'Textures/...rsi' took 87ms`
  - `ResourceCache.TrackLoadTime` logs resource loads over 40 ms. On phones the RSI/sprite/texture
  preloading cvars are off (`res.rsipreloadingenabled`, `res.spritepreloadingenabled`,
  `res.texturepreloadingenabled`), so walking into new areas loads PNGs and uploads atlas textures
  on the main thread - a classic source of periodic hitches.

Reproduce with the phone connected:

```
adb logcat -c
# walk around in game for a minute
adb logcat -d | grep -E "frame spike|slow .* load" | tail -n 40
```

### Walking freezes (2026-12-12)

Reported as regular hitches while walking, independent of the camera zoom. Instrumentation showed two
causes and one false lead:

1. **RSI loading on the main thread** (the main cause). Every new sprite type decodes all of the RSI's
   PNG states: `computers.rsi` is 118 images and took **178 ms**, `closet.rsi` 62 ms, `snacks.rsi`
   49 ms. The preload cvars are off on phones (memory), so this happens during play.
   Fix: `RsiLoading.LoadImages` now reads the encoded bytes sequentially (the content/zip stream is
   not thread safe) and then **decodes PNGs in parallel** (up to 4 threads). After the fix no RSI load
   exceeded the 40 ms log threshold in a 25 s walk (was 4 loads, one of them 178 ms).
2. **Ambient audio loading.** `AudioResource` decodes a whole OGG and creates an OpenAL buffer in one
   main-thread call: `ambigen11.ogg` took 339 ms, `vending_machine_hum.ogg` 143 ms. Preloading audio
   is not possible (74 ambience files, tens of MB of PCM each) and moving it off-thread is unsafe (the
   OpenAL context is current on the main thread). These hitches remain, but they are per new ambient
   sound, not per sprite.
3. **Full asset preloading is not viable on this device**: enabling `res.rsipreloadingenabled` +
   `res.spritepreloadingenabled` pushed GL texture memory from ~270 MB to **779 MB** and the system
   killed the game (low memory killer, process died as foreground). The launcher option is therefore
   opt-in and off by default, with a warning in the hint text.

GC was not the cause: the heap is capped by `MONO_GC_PARAMS` (`soft-heap-limit=320m`,
`nursery-size=16m` on <=3.5 GB devices, was 512m/32m), which also dropped the swapped-out part of the
process from ~360 MB to ~130 MB. The remaining spike time is not inside tick/update/render, i.e. it
is OS/IO (swap-in, page faults) - reduced by the tighter heap limit.

## Known traps

- `/mnt/B/java21` is actually OpenJDK 17. It built the simple APK; if the full build demands JDK 21 features, install a real JDK 21 under `/mnt/B`.
- `scripts/build-native-libs.sh` still assumes the reference repo layout (clones into `./native-build`, expects `Content.Android/lib/...` relative to its cwd). To rebuild natives from scratch: run it from `mobile-reference/` (where the sources already are) and copy the `.so`s over — or adapt paths first.
- `Content.Android.csproj` (reference) sets `RunAOTCompilation=true`, `AndroidLinkMode=None`, min SDK 26 — assembly-only builds are slow/heavy; expect several minutes.
- App id changes vs simple launcher: `io.spacestation14.android` (ref) vs `com.spacewizards.ss14` (simple) — they install side by side.
- Resource/assembly zip targets run Python scripts at build time and need `Resources/manifest.yml` etc. present (they are, in root `Resources/`).

## Next (only after user permits testing)

1. Green APK → `ls -lh Content.Android/bin/Release/net10.0-android/android-arm64/*.apk`, `apksigner verify`.
2. `adb install -r <apk>` on Redmi 9, launch, `adb logcat` — device was connected earlier via ADB.
3. Steam playtest folder the user dropped in phone root: use only as resource/data source; desktop binaries won't run on Android.
