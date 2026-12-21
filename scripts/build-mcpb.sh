#!/usr/bin/env bash
# Assembles the Claude Desktop Extension bundle isuzu-unity-cli.mcpb from the four release
# binaries and the checked-in manifest.
#
#   scripts/build-mcpb.sh <version> <directory holding isuzu-unity-cli-<rid>[.exe]> [output dir]
#
# Needs node/npx; the mcpb CLI is fetched with npx on each run, pinned so that a new release of
# it cannot break a release of this one. The checked-in manifest carries version 0.0.0 so that
# the csproj stays the only place the version is written.
set -euo pipefail

VERSION=${1:?version, e.g. 4.0.0}
BIN_DIR=${2:?directory holding the four binaries}
OUT_DIR=${3:-dist/out}

ROOT=$(cd "$(dirname "$0")/.." && pwd)
SRC="$ROOT/isuzu-unity-cli/mcpb"
STAGE="$ROOT/dist/mcpb"
MCPB="npx --yes @anthropic-ai/mcpb@2.1.2"

rm -rf "$STAGE"
mkdir -p "$STAGE/server" "$OUT_DIR"

for bin in isuzu-unity-cli-win-x64.exe isuzu-unity-cli-osx-arm64 isuzu-unity-cli-osx-x64 isuzu-unity-cli-linux-x64; do
  if [ ! -s "$BIN_DIR/$bin" ]; then
    echo "$BIN_DIR/$bin is missing or empty"
    exit 1
  fi
  cp "$BIN_DIR/$bin" "$STAGE/server/$bin"
done
cp "$SRC/server/isuzu-unity-cli-osx" "$STAGE/server/"

# The zip keeps the mode bits, and Claude Desktop runs the command as extracted, so a binary
# that is not executable here fails at first launch on macOS.
chmod +x "$STAGE"/server/*

sed "s/\"version\": \"0.0.0\"/\"version\": \"$VERSION\"/" "$SRC/manifest.json" > "$STAGE/manifest.json"
if ! grep -q "\"version\": \"$VERSION\"" "$STAGE/manifest.json"; then
  echo "the version placeholder was not found in $SRC/manifest.json"
  exit 1
fi

$MCPB validate "$STAGE/manifest.json"

OUT=$(cd "$OUT_DIR" && pwd)/isuzu-unity-cli.mcpb
rm -f "$OUT"
$MCPB pack "$STAGE" "$OUT"

# Left unsigned. `mcpb sign` appends its signature after the zip's end record without setting
# the record's comment length to cover it, and Claude Desktop refuses such a file at preview
# ("Invalid comment length"). It installs an unsigned bundle, and a self-signed certificate is
# trusted by nothing: `mcpb verify` itself reports such a bundle as not signed.
python3 - "$OUT" <<'EOF'
import sys
data = open(sys.argv[1], "rb").read()
end = data.rfind(b"PK\x05\x06")
if end < 0 or end + 22 + int.from_bytes(data[end + 20:end + 22], "little") != len(data):
    sys.exit(f"{sys.argv[1]}: bytes follow the zip's end record, which Claude Desktop refuses")
EOF

ls -la "$OUT"
