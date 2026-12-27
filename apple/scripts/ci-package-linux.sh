#!/usr/bin/env bash
# Linux（ubuntu-24.04-arm）CI 专用的 Apple 产物校验与打包脚本（与 iDroid xcodebuild 配合使用）。
# - ios：校验 Info.plist 同时支持 iPhone/iPad，打包未签名 Vela-iOS-iPadOS-unsigned.ipa。
# - macos-verify：校验 Vela.app 主可执行文件包含 arm64 + x86_64 通用架构，后续由 actions/package 完成签名与 DMG 打包。
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
MODE="${1:-}"
case "$MODE" in
  ios|macos-verify) ;;
  *) echo "用法：bash scripts/ci-package-linux.sh <ios|macos-verify>" >&2; exit 2 ;;
esac

BUILD_ROOT="${VELA_CI_BUILD_ROOT:-$ROOT/build/ci}"

case "$MODE" in
  ios)
    BUILD_DIR="$BUILD_ROOT/ios"
    APP="$BUILD_DIR/Vela.xcarchive/Products/Applications/Vela.app"
    test -d "$APP"
    # 检查最终产物，确保 IPA 同时支持 iPhone（1）与 iPad（2）。
    python3 - "$APP/Info.plist" <<'PY'
import plistlib
import sys

with open(sys.argv[1], "rb") as stream:
    families = plistlib.load(stream).get("UIDeviceFamily", [])
if set(families) != {1, 2}:
    sys.exit(f"IPA 未同时支持 iPhone / iPad：UIDeviceFamily={families}")
PY
    rm -rf "$BUILD_DIR/Payload" "$BUILD_DIR/Vela-iOS-iPadOS-unsigned.ipa"
    mkdir -p "$BUILD_DIR/Payload"
    cp -a "$APP" "$BUILD_DIR/Payload/Vela.app"
    (cd "$BUILD_DIR" && zip -qry "Vela-iOS-iPadOS-unsigned.ipa" Payload)
    test -f "$BUILD_DIR/Vela-iOS-iPadOS-unsigned.ipa"
    ;;
  macos-verify)
    BUILD_DIR="$BUILD_ROOT/macos"
    APP="$BUILD_DIR/Vela.xcarchive/Products/Applications/Vela.app"
    BIN="$APP/Contents/MacOS/Vela"
    test -f "$BIN"
    # 纯 Python 解析 Fat Mach-O，确保包含 arm64 与 x86_64 通用架构。
    python3 - "$BIN" <<'PY'
import struct
import sys

CPU_TYPE_X86_64 = 0x01000007
CPU_TYPE_ARM64 = 0x0100000C

with open(sys.argv[1], "rb") as fh:
    head = fh.read(8)
    magic, count = struct.unpack(">II", head)
    if magic not in (0xCAFEBABE, 0xCAFEBABF):
        sys.exit(f"macOS 主程序不是 Universal Fat Mach-O：magic=0x{magic:08x}")
    arches = set()
    entry_fmt = ">IIIII" if magic == 0xCAFEBABE else ">IIQQII"
    entry_size = struct.calcsize(entry_fmt)
    for _ in range(count):
        cputype = struct.unpack(entry_fmt, fh.read(entry_size))[0]
        arches.add(cputype)
    if {CPU_TYPE_ARM64, CPU_TYPE_X86_64} - arches:
        sys.exit(f"macOS 产物缺少通用架构（需同时含 arm64 与 x86_64）：found={sorted(hex(x) for x in arches)}")
print("✓ Universal Mach-O 校验通过（arm64 + x86_64）")
PY
    ;;
esac
