#!/bin/bash
set -euo pipefail
build="$(cd "$1" && pwd -P)"
work="$(cd "$2" && pwd -P)"
source="$3"
target="${4:-arm64}"
target_flags=()
product="$work/target/release"
case "$target" in
    arm64) ;;
    x86_64)
        target_flags=(--target x86_64-apple-darwin)
        product="$work/target/x86_64-apple-darwin/release"
        ;;
    aarch64-apple-ios|aarch64-apple-ios-sim)
        target_flags=(--target "$target")
        product="$work/target/$target/release"
        ;;
    *) exit 64 ;;
esac
case "$work" in "$build"/truehd-check.*) ;; *) echo "Expected the reviewed project-local TrueHD cache." >&2; exit 1;; esac
archive="$work/upstream.tar.gz"
expected=ca0e034cb3b22263238f04acb2878b2fe9fd748663ce1809361cabda55d75b4b
[[ "$(shasum -a 256 "$archive" | cut -d ' ' -f 1)" == "$expected" ]]
[[ -x "$work/toolchain/bin/cargo" && -f "$work/build.sb" && -f "$work/Cargo.lock" ]]
cp "$source" "$work/probe/src/lib.rs"
cd "$work"
compilers="$(/usr/bin/xcode-select -p)/Toolchains/XcodeDefault.xctoolchain/usr/bin"
mac_sdk="$(/usr/bin/xcrun --sdk macosx --show-sdk-path)"
/usr/bin/env -i PATH="$compilers:/usr/bin:/bin" CARGO_HOME="$work/cargo-home" CARGO_TARGET_DIR="$work/target" \
    TMPDIR="$work/tmp" MACOSX_DEPLOYMENT_TARGET=13.0 IPHONEOS_DEPLOYMENT_TARGET=26.0 SDKROOT="$mac_sdk" \
    RUSTC="$work/toolchain/bin/rustc" CARGO_TARGET_AARCH64_APPLE_DARWIN_LINKER="$compilers/clang" CARGO_TARGET_X86_64_APPLE_DARWIN_LINKER="$compilers/clang" \
    /usr/bin/sandbox-exec -f "$work/build.sb" "$work/toolchain/bin/cargo" rustc \
    --package cineadapt-object-probe --lib --crate-type staticlib --release --locked --offline --jobs 2 ${target_flags[@]+"${target_flags[@]}"} >&2
printf '%s\n' "$product/libcineadapt_object_probe.a"
