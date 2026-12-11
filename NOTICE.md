# Third-party notices

This project is an unofficial community client modification. It is not affiliated with, endorsed by
or supported by the Space Wizards Federation.

## Upstream projects

- **Space Station 14** — https://github.com/space-wizards/space-station-14
  Copyright (c) Space Wizards Federation and contributors. Licensed under MIT.
  Game assets (sprites, sounds, maps, localization) are distributed under their own terms
  (see `Resources/` in the upstream repository).
- **RobustToolbox** — https://github.com/space-wizards/RobustToolbox
  Copyright (c) Space Wizards Federation and contributors. Licensed under MIT.
- **Lidgren.Network** — Copyright (c) Lidgren. MIT.
- **space-station-14-mobile** (reference Android port) — https://github.com/SolomonNumb1/space-station-14-mobile
  Copyright (c) SolomonNumb1 and contributors. MIT. Patch sets in `patches/upstream/` originate there.

## Prebuilt native libraries

`Content.Android/lib/arm64-v8a/` contains Android arm64 (API 21) shared libraries built from
unmodified upstream sources:

| Library | Version / commit | License |
| --- | --- | --- |
| `libSDL3.so` | SDL3 `f0e99e7c7f9aa90d5ce2e3b8a69f72c23faf257e` | zlib |
| `libfreetype.so`, `libfreetype6.so` | FreeType `VER-2-13-3` | FreeType License (FTL) / GPLv2 |
| `libopenal.so` | OpenAL Soft `1.24.3` | LGPL-2.1-or-later (dynamically linked) |
| `libzstd.so` | zstd `v1.5.7` | BSD-3-Clause |
| `libsodium.so` | libsodium `1.0.20-RELEASE` | ISC |
| `libopenal_hook.so` | built from `Content.Android/Native/openal_hook.c` | MIT (this project) |

Rebuild them with `scripts/build-native-libs.sh`. If you redistribute the APK, keep the license
notices for the libraries above (OpenAL Soft in particular is LGPL and must remain replaceable —
it is shipped as a separate `.so`).

## Fonts and icons

Icons and the launcher logo are from the upstream projects listed above; see their licenses.
