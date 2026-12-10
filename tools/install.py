"""Installs Mining Limits into Kenshi\\mods\\MiningLimits, and optionally writes the shareable zip.

The mod folder is dist/MiningLimits/, made by the build (dotnet build -c Release with the .NET 11 SDK): MiningLimits.dll, meitou.json,
MiningLimits.mod and README.txt. The installed folder is REPLACED by it, so files an older version shipped (its Classic and Modern builds, the
Meitou.Modding.dll shim, MiningLimits.settings.json) do not stay behind. Refuses while the game runs (it holds the DLL open).

    python3 tools/install.py                   # into the Kenshi folder the Meitou launcher uses (launcher.json), from WSL or Windows
    python3 tools/install.py --kenshi PATH     # another Kenshi folder
    python3 tools/install.py --zip PATH.zip    # also write the shareable zip (a MiningLimits folder with the same files)
"""
import argparse, json, os, pathlib, shutil, subprocess, sys, zipfile

ROOT = pathlib.Path(__file__).resolve().parent.parent
DIST = ROOT / "dist" / "MiningLimits"
FILES = ["MiningLimits.dll", "meitou.json", "MiningLimits.mod", "README.txt"]


def windows_path(path: str) -> pathlib.Path:
    """A Windows path as this Python sees it (E:\\x -> /mnt/e/x under WSL)."""
    if os.name == "nt" or len(path) < 2 or path[1] != ":":
        return pathlib.Path(path)
    return pathlib.Path("/mnt") / path[0].lower() / path[3:].replace("\\", "/")


def launcher_folder() -> pathlib.Path | None:
    candidates = []
    if os.environ.get("LOCALAPPDATA"):
        candidates.append(pathlib.Path(os.environ["LOCALAPPDATA"]) / "Meitou")
    candidates += sorted(pathlib.Path("/mnt/c/Users").glob("*/AppData/Local/Meitou")) if pathlib.Path("/mnt/c/Users").exists() else []
    return next((c for c in candidates if (c / "launcher.json").exists()), None)


def kenshi_folder() -> pathlib.Path:
    folder = launcher_folder()
    if folder is None:
        sys.exit("Meitou's launcher.json not found: pass --kenshi")
    path = json.loads((folder / "launcher.json").read_text(encoding="utf-8-sig")).get("KenshiPath")
    if not path:
        sys.exit("launcher.json has no KenshiPath: pass --kenshi")
    return windows_path(path)


def game_running() -> bool:
    tasklist = "tasklist" if os.name == "nt" else "/mnt/c/Windows/System32/tasklist.exe"
    try:
        out = subprocess.run([tasklist], capture_output=True, text=True, check=True).stdout.lower()
    except (OSError, subprocess.CalledProcessError):
        return False
    return "meitouclient.exe" in out


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--kenshi", help="the Kenshi folder (default: the launcher's)")
    parser.add_argument("--zip", help="also write the shareable zip here")
    args = parser.parse_args()
    unbuilt = [f for f in FILES if not (DIST / f).exists()]
    if unbuilt:
        sys.exit(f"{', '.join(unbuilt)} not in {DIST}: build first (dotnet build -c Release)")
    if game_running():
        sys.exit("the game is running: close it first (it holds the mod's DLL open)")

    target = (windows_path(args.kenshi) if args.kenshi else kenshi_folder()) / "mods" / "MiningLimits"
    removed = sorted(p.name for p in target.iterdir() if p.name not in FILES) if target.exists() else []
    if target.exists():
        shutil.rmtree(target)
    target.mkdir(parents=True)
    for f in FILES:
        shutil.copy2(DIST / f, target / f)
    print(f"installed into {target} ({len(FILES)} files{'; removed ' + ', '.join(removed) if removed else ''})")

    if args.zip:
        zip_path = windows_path(args.zip)
        with zipfile.ZipFile(zip_path, "w", zipfile.ZIP_DEFLATED) as z:
            for f in FILES:
                z.write(DIST / f, f"MiningLimits/{f}")
        print(f"wrote {zip_path}")


if __name__ == "__main__":
    main()
