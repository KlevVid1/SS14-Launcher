# Content store tests

Tests for the launcher's content addressed store (`ContentBlobStore`) and the zip assembly built on
top of it (`ContentZipAssembler`). Both are Android-free, so they run on a desktop without a device.

```bash
dotnet run --project tests/ContentStore.Tests
```

The project compiles the shipping sources straight from `Content.Android/Launcher/...`, so the tests
always cover the real code and not a copy.

## What is covered

- blob accounting (count and bytes), writing the same content twice stores one blob;
- assembling the mount zip from blobs and verifying every entry byte by byte;
- `SaveVersion` / `LoadVersion` round trip;
- reuse between two server builds: 80% of the files are taken from the store, only the rest is
  "downloaded";
- garbage collection: keeps the newest N version lists, deletes unreferenced blobs and the assembled
  zips of dropped versions, leaves no orphans;
- edge cases: empty (truncated) blob is treated as missing, leftover `.tmp` files are ignored, zero
  byte files round trip, unicode/space paths survive, a missing blob makes assembly fail instead of
  writing a broken entry;
- compression policy: text files are deflated, already compressed files (png/ogg/dll) are stored;
- optional scale run against a real ACZ manifest (`CONTENT_MANIFEST=/path/to/manifest.txt`), which
  checks 7000 entries and assembles 2000 files.

## What is not covered here

The ACZ download integration itself (`AczClient`: manifest parsing, batched POST `/download`, zstd
stream, BLAKE2b verification) needs Android (OkHttp handler, native libs), so it is verified on a
device instead. Last device run (2026-12-12, Redmi 9):

```
Content update: 0 files from the shared store, downloading 6850
... Launching MainActivity: mount_zip=.../content_cache/CD75...zip
Runlevel changed to: InGame
```

The second connect to the same server launched instantly from the assembled zip.
