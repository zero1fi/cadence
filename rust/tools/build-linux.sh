#!/bin/sh
# Cross-compiles the Linux binary from Windows with cargo-zigbuild (zig as the linker).
# Builds in C:\cadence-build because zig cannot open files under %LOCALAPPDATA% on some setups.
# Needs: rustup target add x86_64-unknown-linux-gnu ; pip install ziglang ; cargo install cargo-zigbuild
set -e
SRC="$(cd "$(dirname "$0")/.." && pwd)"
B=/c/cadence-build
mkdir -p "$B"
cp -r "$SRC/Cargo.toml" "$SRC/Cargo.lock" "$SRC/build.rs" "$SRC/src" "$SRC/assets" "$B/"
cd "$B"
export CARGO_ZIGBUILD_ZIG_PATH="$(python -c 'import ziglang,os;print(os.path.join(os.path.dirname(ziglang.__file__),"zig.exe"))')"
export LOCALAPPDATA='C:\zigcache' ZIG_GLOBAL_CACHE_DIR='C:\zigcache\zig' ZIG_LOCAL_CACHE_DIR='C:\zigcache\zig'
cargo zigbuild --release --target x86_64-unknown-linux-gnu.2.31
mkdir -p "$SRC/dist"
cp target/x86_64-unknown-linux-gnu/release/cadence "$SRC/dist/cadence-linux-x86_64"
echo "built $SRC/dist/cadence-linux-x86_64"
