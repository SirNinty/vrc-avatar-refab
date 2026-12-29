"""Builds the .unitypackage files and the release zip from this repository.

Usage: python3 tools/build-packages.py
Needs only Python 3. The result goes to the "build" folder.
"""
import gzip
import io
import re
import tarfile
import time
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "build"
TOOLKIT, EXPORTER = "VRC Avatar Refab", "PhysBone Exporter"
EDITION = f"{TOOLKIT}/Editor/Edition.cs"
NOW = int(time.time())


def package(name, folder, changes=None):
    """Packs a folder and its .meta files the way Unity's own export does."""
    changes = changes or {}
    metas = [ROOT / (folder + ".meta")] + sorted((ROOT / folder).rglob("*.meta"))
    path = OUT / name
    with open(path, "wb") as raw, gzip.GzipFile("archtemp.tar", "wb", fileobj=raw, mtime=NOW) as zipped, \
            tarfile.open(fileobj=zipped, mode="w", format=tarfile.USTAR_FORMAT) as tar:

        def add(entry, data=None):
            info = tarfile.TarInfo(entry)
            info.mtime, info.mode = NOW, 0o777
            if data is None:
                info.type = tarfile.DIRTYPE
                tar.addfile(info)
            else:
                info.size = len(data)
                tar.addfile(info, io.BytesIO(data))

        for meta in metas:
            source = meta.with_suffix("")
            place = source.relative_to(ROOT).as_posix()
            text = meta.read_bytes()
            guid = re.search(rb"^guid: ([0-9a-f]{32})", text, re.M).group(1).decode()
            add(guid)
            if source.is_file():
                add(guid + "/asset", changes.get(place, source.read_bytes()))
            add(guid + "/asset.meta", text)
            add(guid + "/pathname", ("Assets/" + place).encode())
    return path


def main():
    OUT.mkdir(exist_ok=True)
    release = (ROOT / EDITION).read_bytes()
    assert release.count(b"Debug = false;") == 1, "Edition.cs should be set to the Release version"
    version = re.search(rb'Version = "([^"]+)"', release).group(1).decode()
    exporter = re.search(r'const string Version = "([^"]+)"', (ROOT / EXPORTER / "Editor/PhysBoneExporter.cs").read_text(encoding="utf-8-sig")).group(1)
    assert version == exporter, "The toolkit and the exporter should have the same version"
    # Both versions have the same scripts, apart from the one setting in Edition.cs. Importing one replaces the other.
    files = [
        package(f"{EXPORTER}.unitypackage", EXPORTER),
        package(f"{TOOLKIT} (Release).unitypackage", TOOLKIT),
        package(f"{TOOLKIT} (Debug).unitypackage", TOOLKIT, {EDITION: release.replace(b"Debug = false;", b"Debug = true;")}),
        ROOT / "docs" / f"{TOOLKIT} - User guide.pdf",
        ROOT / "LICENSE",
    ]
    bundle = OUT / f"VRC-Avatar-Refab-{version}.zip"
    with zipfile.ZipFile(bundle, "w", zipfile.ZIP_DEFLATED) as archive:
        for file in files:
            archive.write(file, file.name + (".txt" if file.name == "LICENSE" else ""))
    print("Built", bundle.relative_to(ROOT))


if __name__ == "__main__":
    main()
