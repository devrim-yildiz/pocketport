"""Find the games installed on this Mac: Steam libraries, Epic, /Applications, and folders you add.

Each find is a Candidate (a .app and where it came from). A Candidate is then inspected (bundle.py) and
matched to a module (modules.py). Missing launchers and unreadable folders are skipped, never fatal."""
import glob
import json
import os
from dataclasses import dataclass

from . import bundle, vdf

HOME = os.path.expanduser("~")
STEAM_ROOT = os.path.join(HOME, "Library", "Application Support", "Steam")
EPIC_MANIFESTS = os.path.join(HOME, "Library", "Application Support", "Epic", "EpicGamesLauncher", "Data", "Manifests")


@dataclass
class Candidate:
    app: str
    store: str            # steam | epic | applications | folder
    store_id: str = ""    # Steam app id, Epic app name
    title: str = ""


def _read(path):
    try:
        with open(path, encoding="utf-8", errors="replace") as f:
            return f.read()
    except OSError:
        return ""


def _apps_in(folder, depth=2):
    """.app bundles inside folder, at most `depth` levels down (a Steam game's folder holds its .app)."""
    found = []
    try:
        for name in sorted(os.listdir(folder)):
            path = os.path.join(folder, name)
            if name.endswith(".app") and os.path.isdir(path):
                found.append(path)
            elif depth > 1 and os.path.isdir(path) and not name.startswith("."):
                found += _apps_in(path, depth - 1)
    except OSError:
        pass
    return found


def steam_libraries(steam_root=STEAM_ROOT):
    libs = []
    if os.path.isdir(os.path.join(steam_root, "steamapps")):
        libs.append(steam_root)
    try:
        data = vdf.parse(_read(os.path.join(steam_root, "steamapps", "libraryfolders.vdf")))
    except ValueError:
        data = {}
    for entry in (data.get("libraryfolders") or data.get("LibraryFolders") or {}).values():
        path = entry.get("path") if isinstance(entry, dict) else entry
        if path and os.path.isdir(os.path.join(path, "steamapps")) and path not in libs:
            libs.append(path)
    return libs


def steam_games(steam_root=STEAM_ROOT):
    out = []
    for lib in steam_libraries(steam_root):
        for manifest in sorted(glob.glob(os.path.join(lib, "steamapps", "appmanifest_*.acf"))):
            try:
                state = vdf.parse(_read(manifest)).get("AppState", {})
            except ValueError:
                continue
            folder = os.path.join(lib, "steamapps", "common", state.get("installdir", "\0"))
            for app in _apps_in(folder):
                out.append(Candidate(app, "steam", state.get("appid", ""), state.get("name", "")))
    return out


def epic_games(manifests=EPIC_MANIFESTS):
    out = []
    for item in sorted(glob.glob(os.path.join(manifests, "*.item"))):
        try:
            with open(item, encoding="utf-8") as f:
                d = json.load(f)
        except (OSError, ValueError):
            continue
        for app in _apps_in(d.get("InstallLocation", "\0")):
            out.append(Candidate(app, "epic", d.get("AppName", ""), d.get("DisplayName", "")))
    return out


def applications(folders=("/Applications", os.path.join(HOME, "Applications"))):
    return [Candidate(app, "applications") for f in folders for app in _apps_in(f, depth=1)]


def user_folders(folders):
    return [Candidate(app, "folder") for f in folders for app in _apps_in(os.path.expanduser(f), depth=2)]


def scan(extra_folders=(), steam_root=STEAM_ROOT, epic=EPIC_MANIFESTS, app_folders=None):
    """Every candidate once (a Steam game that also sits in /Applications is listed as Steam's)."""
    found = steam_games(steam_root) + epic_games(epic)
    found += applications(app_folders) if app_folders is not None else applications()
    found += user_folders(extra_folders)
    seen, out = set(), []
    for c in found:
        key = os.path.realpath(c.app)
        if key not in seen:
            seen.add(key)
            out.append(c)
    return out


def inspect_all(candidates):
    """[(Candidate, Bundle)] for the ones that are Unity games; everything else is not Pocketport's concern yet."""
    out = []
    for c in candidates:
        try:
            b = bundle.inspect(c.app)
        except Exception:                 # one odd app on the Mac must not hide the others
            continue
        if b.engine.startswith("unity"):
            out.append((c, b))
    return out
