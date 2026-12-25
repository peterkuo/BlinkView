# Rebuilding `bv_flashraw.dll`

`BlinkView/native/flashraw/bv_flashraw.dll` is a thin C ABI wrapper around
[FlashRaw](https://github.com/ybouane/flashraw) (`0.7.1`, `features = ["gpu"]`,
dual-licensed MIT OR Apache-2.0).

## Build steps (Windows x64)

```powershell
# Use stable Rust (x86_64-pc-windows-gnullvm or x86_64-pc-windows-msvc)
$env:RUSTFLAGS = "--remap-path-prefix=$PWD=/src"
cargo build --release --locked
```

Copy `target/release/bv_flashraw.dll` to `BlinkView/native/flashraw/bv_flashraw.dll`
and update its SHA-256 in `BlinkView/THIRD-PARTY.md` and `tools/package_release.ps1`.
