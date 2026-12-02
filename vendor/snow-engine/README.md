Snow Shot stitch engine — vendored source
=========================================

These are the Snow Shot crates that LTools compiles into `snow_stitch_images_c.dll`
(long-screenshot stitching). They are **verbatim upstream source** (bit-for-bit — the
repository's `.gitattributes` disables line-ending conversion here), copied so that
LTools never depends on a third-party repository still existing:
`tools/fetch-snow-engine.ps1` builds this copy by default and only falls back to cloning
upstream when asked to upgrade.

Origin
------
Snow Shot (https://github.com/mg-chao/snow-shot)
Tag:    v1.7.1_snow-shot
Commit: 4304778d6b69a912f6232a5bd93a4e78777ce547
Path:   snow-crates/ (crates below)

Crates kept (and why):
- `snow-stitch-images` — the engine: ORB features, motion estimation, reference synthesis,
  tiled canvas, compositor.
- `snow-stitch-images-c` — the C API that `Native/SnowStitch.cs` P/Invokes.
- `snow-memory`, `snow-media`, `snow-core` — its dependencies (raster storage / page-backed
  buffers).
Everything else under upstream `snow-crates/` is dropped, including the OCR submodule
(`simd-paddle-ocr-rs`) which needs its own nightly toolchain.

Changes made to this copy
-------------------------
Only build metadata, no Rust source is modified:
1. `Cargo.toml` — `members` reduced to the five crates above; `resolver = "3"` kept. The
   `[workspace.package]` / `[workspace.dependencies]` sections are untouched.
2. `crates/snow-stitch-images-c/Cargo.toml` — `crate-type` gains `cdylib`
   (`["staticlib", "rlib", "cdylib"]`); upstream only ships `staticlib` / `rlib`.
3. `Cargo.lock` — upstream's file, pruned by cargo to the five crates on the first build
   (the dropped workspace members are gone). Every remaining version pin is upstream's.
   `tools/fetch-snow-engine.ps1` builds with `--locked`, so it stays this way.
4. Per-crate upstream `LICENSE` files removed; the license text is the repository's `LICENSE`
   (GNU GPL v3), which is the same text, and the provenance is recorded in
   `licenses/SnowShot-NOTICE.txt`.

License
-------
`snow-crates/` is GPL-3.0-or-later (see upstream `LICENSE.md`). LTools is GPL-3.0-or-later
too, so distributing the compiled DLL alongside LTools is compatible. Keep this directory and
`licenses/SnowShot-NOTICE.txt` when redistributing LTools — together they are the
"Corresponding Source" the GPL asks for.

Updating to a newer upstream tag
--------------------------------
    pwsh -File tools/fetch-snow-engine.ps1 -Tag vX.Y.Z_snow-shot -Upstream

That clones the tag, applies the same two build-metadata edits in a temp directory and builds
it. Copy the result over this directory only after reviewing the diff, and update the tag /
commit in this file, in `licenses/SnowShot-NOTICE.txt` and in the script's default `-Tag`.
