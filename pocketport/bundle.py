"""Look inside a Mac .app and say what engine it is, which version, and whether it is the game as a
store installed it. Reads files only; nothing is executed."""
import os
import plistlib
import re
import xml.parsers.expat
from dataclasses import dataclass, field

# Files that belong to a launcher wrapper or a Steam emulator, never to a store install.
EMULATOR_NAMES = ("steamclient.dylib", "ipcserver", "nsteame_settings", "steam_settings", "steam_emu.ini",
                  "steamemu.ini", "goldberg", "nemirtingassteamemu.json")


@dataclass
class Bundle:
    path: str
    name: str = ""
    bundle_id: str = ""
    version: str = ""
    engine: str = "unknown"          # unity-mono | unity-il2cpp | unreal | other
    unity_version: str = ""
    assemblies: list = field(default_factory=list)
    has_steam_api: bool = False
    issues: list = field(default_factory=list)   # reasons Pocketport will not port this bundle


def read_plist(path):
    try:
        with open(path, "rb") as f:
            return plistlib.load(f)
    except (OSError, plistlib.InvalidFileException, ValueError, xml.parsers.expat.ExpatError):
        return {}


def inspect(app):
    app = app.rstrip("/")
    b = Bundle(path=app, name=os.path.basename(app)[:-4] if app.endswith(".app") else os.path.basename(app))
    contents = os.path.join(app, "Contents")
    info = read_plist(os.path.join(contents, "Info.plist"))
    if not info:
        b.issues.append("no readable Contents/Info.plist")
        return b
    b.name = info.get("CFBundleName") or info.get("CFBundleDisplayName") or b.name
    b.bundle_id = info.get("CFBundleIdentifier", "")
    b.version = str(info.get("CFBundleShortVersionString", ""))
    m = re.search(r"Unity Player version (\S+) \(", str(info.get("CFBundleGetInfoString", "")))
    b.unity_version = m.group(1) if m else ""

    managed = os.path.join(contents, "Resources", "Data", "Managed")
    if os.path.isdir(managed):
        b.engine = "unity-mono"
        b.assemblies = sorted(n for n in os.listdir(managed) if n.endswith(".dll"))
    elif os.path.isdir(os.path.join(contents, "Frameworks")) and b.unity_version:
        b.engine = "unity-il2cpp"
    elif os.path.isdir(os.path.join(contents, "UE4")):
        b.engine = "unreal"
    b.has_steam_api = any(n.startswith("libsteam_api") for _, _, files in os.walk(os.path.join(contents, "PlugIns"))
                          for n in files) or os.path.exists(os.path.join(contents, "Frameworks", "libsteam_api.dylib"))

    game_dir = os.path.join(contents, "Game")
    if os.path.isdir(game_dir) and any(n.endswith(".app") for n in os.listdir(game_dir)):
        b.issues.append("a launcher wrapper around the game, not the game itself: use the store-installed .app")
    for root, dirs, files in os.walk(app):
        hit = [n for n in dirs + files if n.lower() in EMULATOR_NAMES]
        if hit:
            b.issues.append(f"contains Steam-emulator files ({hit[0]}): use the store-installed copy")
            break
        if root.count(os.sep) - app.count(os.sep) > 4:
            dirs[:] = []
    return b
