"""Builds the .unitypackage files, the release zip, and the packages for VCC and ALCOM from this repository.

Usage: python3 tools/build-packages.py
Needs only Python 3. The .unitypackage files and the release zip go to the "build" folder.
The packages for VCC and ALCOM go to docs/packages, and docs/index.json lists them. GitHub Pages serves the docs folder,
so a new version is available to everyone as soon as it is pushed. Older versions stay in the list.
"""
import gzip
import hashlib
import io
import json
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
SITE = "https://sirninty.github.io/vrc-avatar-refab"
SOURCE = "https://github.com/SirNinty/vrc-avatar-refab"
AUTHOR = {"name": "SirNinty", "email": "56172602+SirNinty@users.noreply.github.com", "url": "https://github.com/SirNinty"}

# What VCC and ALCOM show. "unity" is the oldest version that a package is offered for. "references" are assemblies
# from other packages. Unity skips the ones that aren't in the project, so MagicaCloth 2 stays optional.
LISTED = {
    TOOLKIT: {
        "name": "com.sirninty.vrc-avatar-refab",
        "displayName": "VRC Avatar Refab",
        "description": "For your Somnium project. Brings the toggles, physics and menu of a VRChat avatar to Somnium Space.",
        "unity": "6000.0",
        "assembly": "SirNinty.VRCAvatarRefab.Editor",
        "references": ["MagicaClothV2", "Unity.Mathematics", "Unity.Collections", "Unity.Burst"],
        "old": [TOOLKIT, "Somnium Avatar Toolkit"],
    },
    EXPORTER: {
        "name": "com.sirninty.physbone-exporter",
        "displayName": "PhysBone Exporter (for VRC Avatar Refab)",
        "description": "For your VRChat project. Saves the PhysBones and toggles of an avatar for VRC Avatar Refab.",
        "unity": "2022.3",
        "assembly": "SirNinty.PhysBoneExporter.Editor",
        "references": [],
        "old": [EXPORTER],
    },
}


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


def pretty(data):
    return (json.dumps(data, indent=2) + "\n").encode()


def listed_package(folder, version):
    """Makes the zip that VCC and ALCOM install, and returns its entry for the list."""
    about = LISTED[folder]
    guid = re.search(r"^guid: ([0-9a-f]{32})", (ROOT / (folder + ".meta")).read_text(), re.M).group(1)
    manifest = {
        "name": about["name"],
        "displayName": about["displayName"],
        "version": version,
        "description": about["description"],
        "unity": about["unity"],
        "author": AUTHOR,
        "license": "MIT",
        "documentationUrl": f"{SITE}/VRC%20Avatar%20Refab%20-%20User%20guide.pdf",
        "changelogUrl": f"{SOURCE}/blob/main/CHANGELOG.md",
        "licensesUrl": f"{SOURCE}/blob/main/LICENSE",
        "vpmDependencies": {},
        # The same tool, imported from a .unitypackage before: it is replaced, so it isn't in the project twice.
        "legacyFolders": {f"Assets\\{old}": guid for old in about["old"]},
        "url": f"{SITE}/packages/{about['name']}-{version}.zip",
    }
    assembly = {
        "name": about["assembly"], "rootNamespace": "", "references": about["references"], "includePlatforms": ["Editor"],
        "excludePlatforms": [], "allowUnsafeCode": False, "overrideReferences": False, "precompiledReferences": [],
        "autoReferenced": False, "defineConstraints": [], "versionDefines": [], "noEngineReferences": False,
    }
    files = {
        "package.json": pretty(manifest),
        "LICENSE.md": (ROOT / "LICENSE").read_bytes(),
        "CHANGELOG.md": (ROOT / "CHANGELOG.md").read_bytes(),
        f"Editor/{about['assembly']}.asmdef": pretty(assembly),
    }
    importers = {".json": "PackageManifestImporter", ".md": "TextScriptImporter", ".asmdef": "AssemblyDefinitionImporter"}
    for place in list(files):
        own = hashlib.md5(f"{about['name']}/{place}".encode()).hexdigest()
        files[place + ".meta"] = (f"fileFormatVersion: 2\nguid: {own}\n{importers[Path(place).suffix]}:\n  externalObjects: {{}}\n"
                                  "  userData: \n  assetBundleName: \n  assetBundleVariant: \n").encode()
    for source in [ROOT / folder / "Editor.meta"] + sorted((ROOT / folder / "Editor").iterdir()):
        files[source.relative_to(ROOT / folder).as_posix()] = source.read_bytes()

    path = ROOT / "docs" / "packages" / f"{about['name']}-{version}.zip"
    path.parent.mkdir(exist_ok=True)
    with zipfile.ZipFile(path, "w") as archive:
        for place in sorted(files):
            info = zipfile.ZipInfo(place, (2026, 1, 1, 0, 0, 0))  # a fixed date, so the same files give the same zip
            info.compress_type, info.external_attr = zipfile.ZIP_DEFLATED, 0o644 << 16
            archive.writestr(info, files[place])
    return {**manifest, "zipSHA256": hashlib.sha256(path.read_bytes()).hexdigest()}


def listing(version):
    path = ROOT / "docs" / "index.json"
    packages = json.loads(path.read_text())["packages"] if path.exists() else {}
    for folder in LISTED:
        entry = listed_package(folder, version)
        packages.setdefault(entry["name"], {"versions": {}})["versions"][version] = entry
    path.write_bytes(pretty({"name": "VRC Avatar Refab", "id": "com.sirninty.vpm", "url": f"{SITE}/index.json",
                             "author": AUTHOR["name"], "packages": packages}))
    print("Built", path.relative_to(ROOT), "and docs/packages")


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
    listing(version)


if __name__ == "__main__":
    main()
