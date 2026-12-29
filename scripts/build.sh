#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
export DOTNET_ROLL_FORWARD="${DOTNET_ROLL_FORWARD:-Major}"

dotnet test tests/BazaarBackdrop.Tests -c Release --nologo
dotnet build src/BazaarBackdrop/BazaarBackdrop.csproj -c Release --nologo

output=src/BazaarBackdrop/bin/Release/netstandard2.1
test -s "$output/BazaarBackdrop.dll" || { echo 'Missing BazaarBackdrop.dll' >&2; exit 1; }
extra=$(find "$output" -type f -iname '*.dll' ! -name BazaarBackdrop.dll -print)
if [[ -n "$extra" ]]; then
    printf 'Unexpected DLLs in plugin output:\n%s\n' "$extra" >&2
    exit 1
fi

# zipfile marks Chinese filenames as UTF-8 for Windows Explorer.
python3 - "$output/BazaarBackdrop.dll" <<'PY'
import hashlib
import sys
from pathlib import Path
from xml.etree import ElementTree
from zipfile import ZipFile, ZIP_DEFLATED

version = ElementTree.parse("Directory.Build.props").findtext(".//Version")
archive = Path("dist") / f"BazaarBackdrop-v{version}-Windows.zip"
archive.parent.mkdir(exist_ok=True)
prefix = "BepInEx/plugins/BazaarBackdrop/"
with ZipFile(archive, "w", ZIP_DEFLATED) as package:
    package.write(sys.argv[1], prefix + "BazaarBackdrop.dll")
    package.writestr(prefix + "Backgrounds/把背景图片或MP4放到这里.txt",
                     "将 PNG、JPG、WebP 或 H.264 MP4 放到本目录，然后在「背景工坊」中点击「刷新」。\r\n")
    package.write("README.md", "README.txt")
with ZipFile(archive) as package:
    if package.testzip() is not None:
        raise SystemExit("ZIP verification failed")
data = archive.read_bytes()
print(archive.resolve())
print(f"{len(data)} bytes")
print("SHA-256", hashlib.sha256(data).hexdigest())
PY
