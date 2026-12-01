"""Port one game: stage a copy of the store-installed app, hand it to the engine (Unity 2021/6 Mono ->
IL2CPP -> Xcode project), check the signed entitlements, then package an .ipa and/or install it.

plan() only builds the steps (so a dry run shows exactly what would run); run() executes them."""
import json
import os
import plistlib
import shutil
import subprocess
import sys
import zipfile
from dataclasses import dataclass, field
from typing import Callable, Optional

from . import bundle, paths

STEAM_APPCACHE = os.path.expanduser("~/Library/Application Support/Steam/appcache/appinfo.vdf")


@dataclass
class Step:
    title: str
    argv: Optional[list] = None
    fn: Optional[Callable] = None
    env: dict = field(default_factory=dict)
    weight: float = 0.01   # share of the whole run, for one overall progress bar


class PortError(Exception):
    pass


# ---- checks that decide what the user is told before anything runs -----------------------------------------

def preflight(cand, b, module):
    """[(level, message)]: error stops the port, warn does not."""
    out = []
    for issue in b.issues:
        out.append(("error", issue))
    if b.engine != "unity-mono":
        out.append(("error", f"engine '{b.engine}': Pocketport ports Unity Mono games"))
    if module is None:
        out.append(("error", "no module for this game: add modules/<id>/module.json"))
        return out
    if b.unity_version and not b.unity_version.startswith(tuple(module.data.get("unity", {}).get("versions", [b.unity_version]))):
        out.append(("warn", f"Unity {b.unity_version}: the module was written for {module.data['unity']['versions']}"))
    if not b.unity_version.startswith("6000"):
        out.append(("warn", f"Unity {b.unity_version}: the engine was written on Unity 6; its libil2cpp patches are skipped "
                            "when they do not match. The editor build script and shims may still fail: the first build tells."))
    out += steam_notes(cand, b, module)
    return out


def steam_notes(cand, b, module):
    s = module.steam
    out = []
    if not (s.get("cloud") or s.get("achievements")):
        return out
    if not b.has_steam_api:
        out.append(("warn", "this build has no Steamworks plugin, so Steam Cloud and achievements cannot work"))
        return out
    if not os.path.exists(STEAM_APPCACHE):
        out.append(("warn", "Steam's app cache was not found on this Mac: run Steam once and let it update the game, or the "
                            "port cannot read the game's Steam Cloud and achievement settings"))
    what = " and ".join(k for k in ("cloud", "achievements") if s.get(k)).replace("cloud", "Steam Cloud")
    out.append(("ok", f"{what}: the port carries its own Steam client; sign in once on the device with the account that owns the game"))
    return out


# ---- steps ------------------------------------------------------------------------------------------------

def _stage(cand, b, module, log):
    dest = os.path.join(paths.STAGED, module.id, os.path.basename(cand.app))
    if os.path.exists(dest):
        shutil.rmtree(dest)           # only ever inside Pocketport's own build/staged
    os.makedirs(os.path.dirname(dest), exist_ok=True)
    log(f"staging {cand.app} -> {dest}")
    if subprocess.run(["cp", "-cR", cand.app, dest], capture_output=True).returncode != 0:
        shutil.copytree(cand.app, dest, symlinks=True)
    subprocess.run(["xattr", "-cr", dest], capture_output=True)
    again = bundle.inspect(dest)
    if again.issues:
        raise PortError("; ".join(again.issues))
    return dest


def _write_profile(module, log):
    path = os.path.join(paths.ENGINE, "recomp", "profiles", f"pocketport-{module.id}.json")
    with open(path, "w") as f:
        json.dump(module.engine_profile(), f, indent=2)
    log(f"engine profile: {path}")


def engine_env():
    env = dict(os.environ, RECOMP_HOME=paths.ENGINE_HOME, PYTHONNOUSERSITE="1")
    os.makedirs(paths.ENGINE_HOME, exist_ok=True)
    return env


def _products(work):
    p = os.path.join(work, "DerivedData", "Build", "Products", "Release-iphoneos")
    apps = [n for n in os.listdir(p) if n.endswith(".app")] if os.path.isdir(p) else []
    if not apps:
        raise PortError(f"no built .app in {p}")
    return os.path.join(p, apps[0])


def _verify_entitlements(work, module, log):
    if not (module.data.get("entitlements") or {}).get("memory"):
        return
    r = subprocess.run(["codesign", "-d", "--entitlements", ":-", _products(work)], capture_output=True)
    out = r.stdout + r.stderr
    missing = [k.decode() for k in (b"increased-memory-limit", b"extended-virtual-addressing") if k not in out]
    if missing:
        # Not fatal: a free (personal) team cannot sign these. The game still runs, with iOS's
        # default memory limit, which is enough on devices with 6 GB of RAM or more.
        log(f"warning: not in the signed app: {', '.join(missing)} (needs a paid developer account); "
            "the game runs with the default memory limit")
        return
    log("signed entitlements: increased-memory-limit, extended-virtual-addressing")


def _package(work, module, version, log, unsigned=False):
    app = _products(work)
    os.makedirs(paths.OUTPUT, exist_ok=True)
    ipa = os.path.join(paths.OUTPUT, f"{module.name}-{version or 'unknown'}.ipa")
    if os.path.exists(ipa):
        os.remove(ipa)
    # Info-ZIP's zip, not Python's zipfile: Python switches to Zip64 records above 2 GiB, which many
    # iPhone signing/import apps cannot read; zip only needs Zip64 above 4 GiB.
    import shutil, tempfile
    zipper = shutil.which("zip")
    if zipper:
        tmp = tempfile.mkdtemp(prefix="pocketport-ipa-", dir=paths.OUTPUT)
        try:
            os.makedirs(os.path.join(tmp, "Payload"))
            os.symlink(app, os.path.join(tmp, "Payload", os.path.basename(app)))
            subprocess.run([zipper, "-r", "-q", "-1", ipa, "Payload"], cwd=tmp, check=True)
        finally:
            shutil.rmtree(tmp, ignore_errors=True)
    else:
        with zipfile.ZipFile(ipa, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
            for root, dirs, files in os.walk(app):
                for n in files:
                    full = os.path.join(root, n)
                    z.write(full, os.path.join("Payload", os.path.basename(app), os.path.relpath(full, app)))
    size = os.path.getsize(ipa)
    with open(ipa, "rb") as f:
        f.seek(max(0, size - 4096)); tail = f.read()
    if b"PK\x06\x06" in tail:
        log("warning: this .ipa uses Zip64 (over 4 GB); some signing apps cannot import it")
    if size > 4 * 1024**3:
        log("warning: .ipa over 4 GB")
    log(f"ipa: {ipa}")
    if unsigned:
        import plistlib
        ent = {}
        if (module.data.get("entitlements") or {}).get("memory"):
            ent = {"com.apple.developer.kernel.increased-memory-limit": True,
                   "com.apple.developer.kernel.extended-virtual-addressing": True}
        path = ipa[:-4] + ".entitlements"
        with open(path, "wb") as f:
            plistlib.dump(ent, f)
        log(f"entitlements to sign with: {path}")
        log("unsigned .ipa: sign it with your certificate and a provisioning profile for its bundle ID "
            "(or let your signing tool change the bundle ID)")
    return ipa


def _prepare_stamp(module):
    """Hash of everything that goes into the Unity stages (prepare + player): the module's profile and the
    engine's editor script, shims, asmtool and profiles. A resumed build is only allowed while it matches."""
    import hashlib, json
    h = hashlib.sha256(json.dumps(module.engine_profile(), sort_keys=True).encode())
    for sub in ("recomp/unity_editor", "recomp/shims", "tools/asmtool", "recomp/profiles"):
        root = os.path.join(paths.ENGINE, sub)
        for dirpath, dirs, files in sorted(os.walk(root)):
            dirs[:] = sorted(d for d in dirs if d not in ("bin", "obj"))
            for n in sorted(files):
                if n.startswith("pocketport-") or n.endswith((".meta", ".pyc")):
                    continue
                full = os.path.join(dirpath, n)
                h.update(os.path.relpath(full, paths.ENGINE).encode())
                with open(full, "rb") as f:
                    h.update(f.read())
    return h.hexdigest()


def _write_stamp(path, value, log):
    with open(path, "w") as f:
        f.write(value)
    log("Unity build inputs recorded: the next run resumes after Unity unless they change")


def plan(cand, b, module, team, mode="ipa", device=None, bundle_id=None, sign=None, profile=None, p12=None):
    """Steps for one port.
    sign: "none"  an unsigned .ipa, for your own signing tool
          "team"  Xcode signs with your Apple ID's team (automatic provisioning); can install
          "cert"  an unsigned build signed afterwards with your certificate (.p12 in the keychain) and
                  provisioning profile (scripts/sign_install.sh); can install
    mode "install" (with device) installs over the cable after packaging. Without sign, "install" means "team"."""
    if mode not in ("ipa", "install"):
        raise PortError(f"unknown mode {mode}")
    sign = sign or ("team" if mode == "install" or team else "none")
    if sign not in ("none", "team", "cert"):
        raise PortError(f"unknown signing {sign}")
    if sign == "team" and not team:
        raise PortError("choose a developer team (sign in to Xcode: Settings > Accounts)")
    if sign == "cert" and not (profile and os.path.isfile(os.path.expanduser(profile))):
        raise PortError("choose your provisioning profile (.mobileprovision)")
    if mode == "install" and not device:
        raise PortError("choose a device to install on")
    if mode == "install" and sign == "none":
        raise PortError("an unsigned build cannot be installed: sign with your team or your certificate")
    unsigned = sign != "team"
    team = team if sign == "team" else "UNSIGNED"
    work = os.path.join(paths.BUILD, "work", module.id)
    staged = os.path.join(paths.STAGED, module.id, os.path.basename(cand.app))
    env = engine_env()
    if unsigned:
        env["RECOMP_UNSIGNED"] = "1"
    engine = [sys.executable, "-I", os.path.join(paths.ENGINE, "recomp.py")]
    # Resume: once Unity has written the Xcode project (and inject saved Unity's own data as
    # shell-data), a rerun skips the slow Unity stages. POCKETPORT_FRESH=1 rebuilds everything.
    stamp_now = _prepare_stamp(module)
    stamp_path = os.path.join(work, ".prepare-stamp")
    stamp_old = open(stamp_path).read() if os.path.exists(stamp_path) else None
    resumable = (os.path.isdir(os.path.join(work, "xcode", "Unity-iPhone.xcodeproj"))
                 and os.path.isdir(os.path.join(work, "shell-data"))
                 and stamp_old == stamp_now
                 and os.environ.get("POCKETPORT_FRESH") != "1")
    stages = ["inject", "xcode"] if resumable else ["prepare", "player", "inject", "xcode"]
    unity = engine + ["unity", staged, *stages, "--team", team, "--work", work]
    if bundle_id:
        unity += ["--bundle-id", bundle_id]
    steps = [
        Step("Stage your own copy of the game", fn=lambda log: _stage(cand, b, module, log), weight=0.03),
        Step("Write the game's engine profile", fn=lambda log: _write_profile(module, log)),
        Step("Fetch Unity " + (b.unity_version or "?") + " (once)", argv=engine + ["toolchain", staged], env=env, weight=0.05),
        Step("Port: " + ", ".join(stages) + (" (resuming: Unity's Xcode project is already built)" if resumable else ""),
             argv=unity, env=env, weight=0.8),
        Step("Remember what this Unity build was made from", fn=lambda log: _write_stamp(stamp_path, stamp_now, log)),
    ]
    if not unsigned:
        steps.append(Step("Check the signed entitlements", fn=lambda log: _verify_entitlements(work, module, log)))
    steps.append(Step("Package the .ipa" + (" (unsigned)" if unsigned else ""),
                      fn=lambda log: _package(work, module, b.version, log, unsigned), weight=0.04))
    if sign == "cert":
        steps.append(Step("Sign with your certificate" + (" and install" if mode == "install" else ""),
                          argv=_sign_argv(work, module, b.version, profile, p12, device if mode == "install" else None),
                          weight=0.05))
    elif mode == "install":
        steps.append(Step(f"Install on {device}", fn=lambda log: _install(work, device, log), weight=0.05))
    return steps


def _sign_argv(work, module, version, profile, p12, device):
    out = os.path.join(paths.OUTPUT, f"{module.name}-{version or 'unknown'}-signed.ipa")
    argv = [os.path.join(paths.ROOT, "scripts", "sign_install.sh"), "--app-dir",
            os.path.join(work, "DerivedData", "Build", "Products", "Release-iphoneos"),
            "--profile", os.path.expanduser(profile), "--out", out]
    if p12:
        argv += ["--p12", os.path.expanduser(p12)]
    argv += ["--device", device] if device else ["--no-install"]
    return argv


def _install(work, device, log):
    app = _products(work)
    r = subprocess.run(["xcrun", "devicectl", "device", "install", "app", "--device", device, app],
                       capture_output=True, text=True)
    log((r.stdout + r.stderr).strip()[-800:])
    if r.returncode != 0:
        raise PortError("install failed: unlock the device, trust this Mac, and check the log above")


def describe(steps):
    lines = []
    for i, s in enumerate(steps, 1):
        lines.append(f"{i}. {s.title}" + (f"\n     $ {' '.join(map(str, s.argv))}" if s.argv else ""))
    return "\n".join(lines)


def run(steps, log, on_step=None):
    """Execute steps in order; raises PortError on the first failure."""
    for i, s in enumerate(steps):
        if on_step:
            on_step(i, s.title)
        log(f"== {s.title}")
        if s.fn:
            s.fn(log)
        else:
            p = subprocess.Popen(s.argv, env=s.env or None, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
            tail = []
            for line in p.stdout:
                line = line.rstrip()
                log(line)
                tail = (tail + [line])[-30:]
            if p.wait() != 0:
                raise PortError(f"'{s.title}' failed (exit {p.returncode}). Last lines:\n" + "\n".join(tail))
