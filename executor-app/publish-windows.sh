#!/usr/bin/env bash
# Build the downloadable self-contained Windows package (default: win-x64).
# Usage: ./publish-windows.sh [win-x64|win-arm64|win-x86]
set -euo pipefail
cd "$(dirname "$0")"

RID="${1:-win-x64}"
OUT="dist/$RID"
ZIP="dist/DrRosploitnik-$RID.zip"

rm -rf "$OUT" "$ZIP"
dotnet publish "Dr  Rosploitnik.csproj" -c Release -r "$RID" --self-contained true \
    -p:PublishSingleFile=true \
    -p:IncludeNativeLibrariesForSelfExtract=true \
    -p:EnableCompressionInSingleFile=true \
    -p:DebugType=None -p:DebugSymbols=false \
    -o "$OUT"
rm -f "$OUT"/*.pdb
cp -R xeno "$OUT/xeno"

python3 - "$OUT" "$ZIP" <<'PY'
import os, sys, zipfile

out, zip_path = sys.argv[1], sys.argv[2]
exe = os.path.join(out, "DrRosploitnik.exe")
if not os.path.exists(exe):
    sys.exit(f"expected {exe} to exist")
with zipfile.ZipFile(zip_path, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
    z.write(exe, "DrRosploitnik.exe")
    z.write("packaging/README-Windows.txt", "README.txt")
    xeno = os.path.join(out, "xeno")
    if not os.path.isdir(xeno):
        sys.exit(f"expected {xeno} to exist")
    for name in sorted(os.listdir(xeno)):
        full = os.path.join(xeno, name)
        if os.path.isfile(full):
            z.write(full, "xeno/" + name)
print(f"wrote {zip_path} ({os.path.getsize(zip_path) / 1e6:.1f} MB)")
PY
