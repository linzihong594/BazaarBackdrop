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
import json
import shutil
import sys
from pathlib import Path
from xml.etree import ElementTree
from zipfile import ZipFile, ZIP_DEFLATED

version = ElementTree.parse("Directory.Build.props").findtext(".//Version")
archive = Path("dist") / f"BazaarBackdrop-v{version}-Windows.zip"
archive.parent.mkdir(exist_ok=True)
dll = archive.parent / "BazaarBackdrop.dll"
shutil.copyfile(sys.argv[1], dll)
manifest = {
    "schemaVersion": 1, "version": version, "file": dll.name,
    "size": dll.stat().st_size, "sha256": hashlib.sha256(dll.read_bytes()).hexdigest(),
    "notes": "校准微软雅黑垂直光学居中、切换 1080p 原生 1:1 像素渲染、修复状态胶囊过宽与卡片左右边缘精确对齐。"
}
feed = archive.parent / "backdrop-update.json"
feed.write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
print(dll.resolve(), feed.resolve(), sep="\n")
prefix = "BepInEx/plugins/BazaarBackdrop/"
with ZipFile(archive, "w", ZIP_DEFLATED) as package:
    package.write(dll, prefix + dll.name)
    package.writestr(prefix + "Backgrounds/把背景图片或MP4放到这里.txt",
                     "将 PNG、JPG、WebP 或 H.264 MP4 放到本目录，然后在「背景工坊」中点击「刷新」。\r\n")
    for media in sorted(Path("assets/presets").glob("*")):
        if media.is_file() and media.suffix.lower() in {".mp4", ".png", ".jpg", ".jpeg", ".webp"}:
            package.write(media, prefix + "Backgrounds/" + media.name)
    package.write("README.md", "README.txt")
with ZipFile(archive) as package:
    for entry in package.infolist():
        if not entry.filename.isascii() and not (entry.flag_bits & 0x800):
            raise SystemExit(f"Missing UTF-8 filename flag: {entry.filename}")
    if package.testzip() is not None:
        raise SystemExit("ZIP verification failed")
data = archive.read_bytes()
print(archive.resolve())
print(f"{len(data)} bytes")
print("SHA-256", hashlib.sha256(data).hexdigest())
PY
