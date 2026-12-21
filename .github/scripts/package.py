"""Makes and checks the release ZIP the in-game updater installs.

make <build folder> <zip>    packs the build output (a flat mod folder)
check <zip> <version>        checks a finished ZIP and fails on anything the updater would refuse

Layout, all under SolastaUnfinishedBusiness/:
  Info.json                       AssemblyName names the DLL in the version's folder. It is the only Info.json of a mod
                                  (language folders have an info.json of their own) and the ZIP's first entry, so a mod
                                  manager looking for one can't pick another.
  SolastaUnfinishedBusiness.dll   empty. The updater of 1.20.2 and earlier refuses a ZIP without a root DLL; nothing
                                  loads it.
  Versions/<version>/             every build file (DLLs, symbols, translations, models), the marker .fb-owned holding
                                  the folder's name, and FbInventory.json: the version, each file's SHA-256 and length,
                                  and the SHA-256 of each shared file.
  Settings/, Portraits/, Documentation/   the shared files
"""
import hashlib
import json
import os
import sys
import zipfile

MOD = "SolastaUnfinishedBusiness"
DLL = MOD + ".dll"
SHARED = ("Settings/", "Portraits/", "Documentation/")
FIELDS = ("FbUpdating", "FbBackup", "FbCleanUp")
REQUIRED_SHARED = {"Settings/empty.xml", "Settings/hiddenHax.xml", "Settings/zappastuff.xml",
                   "Documentation/ChangelogHistory.md", "Documentation/DungeonMakerCommands.md"}


def fail(message):
    sys.exit(f"::error::{message}")


def sha(data):
    return hashlib.sha256(data).hexdigest().upper()


def make(build, target):
    files = {}
    for folder, _, names in os.walk(build):
        for name in names:
            path = os.path.join(folder, name)
            with open(path, "rb") as f:
                files[os.path.relpath(path, build).replace(os.sep, "/")] = f.read()

    info = json.loads(files.pop("Info.json").decode("utf-8-sig"))
    version = info["Version"]
    prefix = f"Versions/{version}/"
    info["AssemblyName"] = prefix + DLL
    shared = {k: v for k, v in files.items() if k.startswith(SHARED)}
    own = {k: v for k, v in files.items() if k not in shared}
    inventory = {"version": version,
                 "files": {k: sha(own[k]) for k in sorted(own)},
                 "lengths": {k: len(own[k]) for k in sorted(own)},
                 "shared": {k: sha(shared[k]) for k in sorted(shared)}}
    entries = [("Info.json", (json.dumps(info, indent=2, ensure_ascii=False) + "\n").encode()), (DLL, b""),
               (prefix + ".fb-owned", version.encode()),
               (prefix + "FbInventory.json", json.dumps(inventory, indent=1).encode())]
    entries += [(prefix + k, own[k]) for k in sorted(own)] + sorted(shared.items())
    with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as z:
        for name, data in entries:
            z.writestr(f"{MOD}/{name}", data)
    print(f"{target}: {len(own)} build files and {len(shared)} shared files of {version}")


def check(archive, version):
    with zipfile.ZipFile(archive) as z:
        names = z.namelist()
        if any(n.endswith("/") or not n.startswith(MOD + "/") for n in names):
            fail("An entry is a folder or outside the mod folder")
        # names that differ only in case would be one file on Windows
        if len({n.casefold() for n in names}) != len(names):
            fail("Two entries have the same path")
        files = {n[len(MOD) + 1:]: z.read(n) for n in names}

    prefix = f"Versions/{version}/"
    if names[0] != f"{MOD}/Info.json" or any(
            n.rsplit("/", 1)[-1].casefold() == "info.json" and
            not n.startswith(f"{MOD}/{prefix}UnofficialTranslations/") for n in names[1:]):
        fail("Info.json must be the first entry and the only one outside the language folders")
    info = json.loads(files["Info.json"].decode())
    if info["Id"] != MOD or info["Version"] != version or info["AssemblyName"] != prefix + DLL:
        fail(f"Info.json doesn't select {prefix}{DLL} of {version}")
    if any(field in info for field in FIELDS):
        fail(f"Info.json has one of the updater's fields {FIELDS}")
    if files.get(DLL) != b"":
        fail("The root DLL must be there and empty")
    if files.get(prefix + ".fb-owned") != version.encode():
        fail("The version folder's marker is missing or wrong")
    if not files.get(prefix + DLL, b"").startswith(b"MZ"):
        fail("The version folder has no DLL")
    for name in files:
        base = name.rsplit("/", 1)[-1].casefold()
        if base.endswith(".exe") or base == "settings.xml" or (base.startswith(".fb-") and name != prefix + ".fb-owned"):
            fail(f"{name} must not be in the package")
        if not files[name] and name != DLL:
            fail(f"{name} is empty")
        if name not in ("Info.json", DLL) and not name.startswith((prefix,) + SHARED):
            fail(f"{name} is outside the version folder and the shared folders")

    inventory = json.loads(files[prefix + "FbInventory.json"].decode())
    own = {k[len(prefix):]: v for k, v in files.items()
           if k.startswith(prefix) and k not in (prefix + ".fb-owned", prefix + "FbInventory.json")}
    shared = {k: v for k, v in files.items() if k.startswith(SHARED)}
    if inventory != {"version": version, "files": {k: sha(v) for k, v in own.items()},
                     "lengths": {k: len(v) for k, v in own.items()}, "shared": {k: sha(v) for k, v in shared.items()}}:
        fail("FbInventory.json doesn't match the package")
    missing = sorted(REQUIRED_SHARED - set(shared))
    if missing or not any(k.startswith("Portraits/") for k in shared) or \
            not any(k.startswith("UnofficialTranslations/") for k in own):
        fail(f"Files are missing: {missing}, or portraits, or translations")
    print(f"{archive}: {len(own)} build files and {len(shared)} shared files of {version} match the inventory")


if __name__ == "__main__":
    if len(sys.argv) != 4 or sys.argv[1] not in ("make", "check"):
        sys.exit(__doc__)
    {"make": make, "check": check}[sys.argv[1]](*sys.argv[2:])
