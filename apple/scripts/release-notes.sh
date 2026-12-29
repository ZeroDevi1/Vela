#!/usr/bin/env bash
# Extract the user-facing GitHub Release body for an Apple version.
# Source of truth: apple/docs/release-notes.md (## x.y.z sections).
# This is not a commit changelog generator.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
NOTES_FILE="${NOTES_FILE:-$ROOT/docs/release-notes.md}"
PBXPROJ_FILE="${PBXPROJ_FILE:-$ROOT/Vela.xcodeproj/project.pbxproj}"
VERSION=""
OUT=""
CHECK_ONLY=0
SELF_TEST=0
ALLOW_MISSING=0

usage() {
  cat <<EOF
Usage:
  $0 [--version X.Y.Z] [--out FILE] [--check] [--allow-missing]
  $0 --self-test

Extract the ## x.y.z section from apple/docs/release-notes.md and validate it
as user-facing release notes (intro + bullets, no raw changelog).

Options:
  --version X.Y.Z   version to extract (default: MARKETING_VERSION in project.pbxproj)
  --out FILE        write body to FILE (also printed to stdout)
  --check           validate only, do not print the body
  --allow-missing   exit 0 with empty output when the section does not exist
  --self-test       run extractor fixtures
  -h, --help        show this help
EOF
}

read_app_version() {
  sed -n 's/.*MARKETING_VERSION *= *\([^;[:space:]]*\);.*/\1/p' "$PBXPROJ_FILE" | head -n 1
}

normalize_version() {
  local raw="$1"
  raw="${raw#"${raw%%[![:space:]]*}"}"
  raw="${raw%"${raw##*[![:space:]]}"}"
  raw="${raw#apple-}"
  raw="${raw#v}"
  raw="${raw#V}"
  printf '%s' "$raw"
}

extract_section() {
  local file="$1"
  local version="$2"
  awk -v ver="$version" '
    function trim(s) {
      gsub(/\r/, "", s)
      gsub(/^[ \t]+|[ \t]+$/, "", s)
      return s
    }
    {
      line = trim($0)
    }
    line ~ /^## / {
      heading = line
      sub(/^##[ \t]+/, "", heading)
      sub(/^[vV]/, "", heading)
      if (found) exit
      if (heading == ver) {
        found = 1
        next
      }
    }
    found { print $0 }
    END {
      if (!found) exit 2
    }
  ' "$file"
}

trim_body() {
  awk '
    {
      gsub(/\r/, "")
      lines[NR] = $0
    }
    END {
      start = 1
      end = NR
      while (start <= end && lines[start] ~ /^[ \t]*$/) start++
      while (end >= start && lines[end] ~ /^[ \t]*$/) end--
      for (i = start; i <= end; i++) print lines[i]
    }
  '
}

looks_like_changelog() {
  grep -qiE 'Full Changelog|What.?s Changed|^## Changelog' <<<"$1"
}

has_bullet() {
  grep -qE '^[[:space:]]*[-*][[:space:]]+[^[:space:]]' <<<"$1"
}

has_intro() {
  awk '
    BEGIN { found = 0 }
    /^[[:space:]]*$/ { next }
    /^[[:space:]]*[-*][[:space:]]+/ { next }
    { found = 1; exit }
    END { exit found ? 0 : 1 }
  ' <<<"$1"
}

compose_body() {
  local file="$1"
  local version="$2"
  local raw body

  if [ ! -f "$file" ]; then
    if [ "$ALLOW_MISSING" -eq 1 ]; then
      return 0
    fi
    echo "missing release notes file: $file" >&2
    return 1
  fi

  if ! raw="$(extract_section "$file" "$version")"; then
    if [ "$ALLOW_MISSING" -eq 1 ]; then
      return 0
    fi
    echo "apple/docs/release-notes.md 缺少 ## ${version} 章节。" >&2
    echo "发版前请写面向用户的更新说明（简介 + 要点列表），不要使用 GitHub 自动 changelog。" >&2
    return 1
  fi

  body="$(printf '%s\n' "$raw" | trim_body)"
  if [ -z "$body" ]; then
    echo "## ${version} 章节为空。" >&2
    return 1
  fi
  if looks_like_changelog "$body"; then
    echo "## ${version} 看起来是 changelog，而不是面向用户的更新说明。" >&2
    return 1
  fi
  if ! has_intro "$body"; then
    echo "## ${version} 需要一句简介，不要只列要点。" >&2
    return 1
  fi
  if ! has_bullet "$body"; then
    echo "## ${version} 需要至少一条以 - 开头的要点。" >&2
    return 1
  fi

  printf '%s\n' "$body"
}

fail() {
  [ -n "${_TEST_DIR:-}" ] && rm -rf "$_TEST_DIR"
  echo "self-test failed: $*" >&2
  exit 1
}

self_test() {
  local dir notes body real_version
  dir="$(mktemp -d)"
  notes="$dir/release-notes.md"
  _TEST_DIR="$dir"

  cat >"$notes" <<'EOF'
# 更新说明

## 1.0.1

修复播放器稳定性。

- 优化原盘拆包播放

## 1.0.0

Vela Apple 首个正式版本。

- 支持 iOS、iPadOS 与 macOS
EOF

  ALLOW_MISSING=0
  body="$(compose_body "$notes" "1.0.1")"
  grep -q '修复播放器稳定性。' <<<"$body" || fail "1.0.1 intro"
  grep -qF -- '- 优化原盘拆包播放' <<<"$body" || fail "1.0.1 bullet"
  if grep -q '首个正式版本' <<<"$body"; then
    fail "1.0.1 leaked 1.0.0"
  fi

  if compose_body "$notes" "9.9.9" >/dev/null 2>"$dir/missing.err"; then
    fail "missing version should fail"
  fi
  grep -q '缺少 ## 9.9.9' "$dir/missing.err" || fail "missing version message"

  ALLOW_MISSING=1
  body="$(compose_body "$notes" "9.9.9")"
  [ -z "$body" ] || fail "allow-missing should return empty"
  ALLOW_MISSING=0

  cat >"$notes" <<'EOF'
## 2.0.0

Full Changelog: apple-v1.0.0...apple-v2.0.0
EOF
  if compose_body "$notes" "2.0.0" >/dev/null 2>"$dir/changelog.err"; then
    fail "changelog body should fail"
  fi
  grep -q 'changelog' "$dir/changelog.err" || fail "changelog message"

  real_version="$(read_app_version)"
  [ -n "$real_version" ] || fail "read MARKETING_VERSION"
  compose_body "$NOTES_FILE" "$real_version" >/dev/null \
    || fail "committed notes for $real_version"

  rm -rf "$dir"
  _TEST_DIR=""
  echo "self-test ok"
}

while [ $# -gt 0 ]; do
  case "$1" in
    --version)
      shift
      VERSION="${1:-}"
      [ -n "$VERSION" ] || { echo "--version needs a value" >&2; exit 1; }
      ;;
    --version=*) VERSION="${1#--version=}" ;;
    --out)
      shift
      OUT="${1:-}"
      [ -n "$OUT" ] || { echo "--out needs a value" >&2; exit 1; }
      ;;
    --out=*) OUT="${1#--out=}" ;;
    --check) CHECK_ONLY=1 ;;
    --allow-missing) ALLOW_MISSING=1 ;;
    --self-test) SELF_TEST=1 ;;
    -h|--help)
      usage
      exit 0
      ;;
    *)
      echo "unknown option: $1" >&2
      usage
      exit 1
      ;;
  esac
  shift
done

if [ "$SELF_TEST" -eq 1 ]; then
  self_test
  exit 0
fi

if [ -z "$VERSION" ]; then
  VERSION="$(read_app_version)"
fi
VERSION="$(normalize_version "$VERSION")"
[ -n "$VERSION" ] || {
  echo "could not determine version" >&2
  exit 1
}

BODY="$(compose_body "$NOTES_FILE" "$VERSION")"

if [ "$CHECK_ONLY" -eq 1 ]; then
  echo "ok Vela Apple v${VERSION}"
  exit 0
fi

if [ -n "$OUT" ]; then
  printf '%s' "$BODY" > "$OUT"
  if [ -n "$BODY" ]; then
    printf '\n' >> "$OUT"
  fi
fi

if [ -n "$BODY" ]; then
  printf '%s\n' "$BODY"
fi
