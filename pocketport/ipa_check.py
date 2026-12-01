"""Check an .ipa without installing it: what app it is, how it is signed, whether the memory entitlements
are in it, whether the profile will let it install on a device, and whether anything that should never be
in a port is inside. Reads the zip in place."""
import os
import plistlib
import re
import time
import zipfile
from dataclasses import dataclass, field

from . import bundle

MEMORY = ("com.apple.developer.kernel.increased-memory-limit", "com.apple.developer.kernel.extended-virtual-addressing")


@dataclass
class Report:
    path: str
    info: dict = field(default_factory=dict)
    findings: list = field(default_factory=list)      # (level, message): level is ok | warn | error

    def add(self, level, msg):
        self.findings.append((level, msg))

    @property
    def ok(self):
        return not any(level == "error" for level, _ in self.findings)


def _provision(blob):
    """The plist inside an embedded.mobileprovision (a CMS envelope around an XML plist)."""
    m = re.search(rb"<\?xml.*?</plist>", blob, re.S)
    return plistlib.loads(m.group(0)) if m else {}


def _contains(z, name, needles, chunk=1 << 22):
    """Which of `needles` occur in the zip member, read in chunks (executables run to hundreds of MB)."""
    left, tail = set(needles), b""
    longest = max(len(n) for n in needles)
    with z.open(name) as f:
        while left:
            data = f.read(chunk)
            if not data:
                break
            data = tail + data
            left = {n for n in left if n not in data}
            tail = data[-longest:]
    return set(needles) - left


def check(path, expect_memory=True):
    r = Report(path)
    try:
        z = zipfile.ZipFile(path)
    except (OSError, zipfile.BadZipFile) as e:
        r.add("error", f"not a readable .ipa: {e}")
        return r
    with z:
        names = z.namelist()
        apps = sorted({n.split("/")[1] for n in names if n.startswith("Payload/") and n.count("/") >= 2
                       and n.split("/")[1].endswith(".app")})
        if len(apps) != 1:
            r.add("error", f"expected one Payload/<name>.app, found {apps or 'none'}")
            return r
        root = f"Payload/{apps[0]}/"
        try:
            info = plistlib.loads(z.read(root + "Info.plist"))
        except (KeyError, plistlib.InvalidFileException, ValueError):
            r.add("error", "no readable Info.plist in the app")
            return r
        exe = info.get("CFBundleExecutable", "")
        r.info = {"app": apps[0], "bundle_id": info.get("CFBundleIdentifier"), "version": info.get("CFBundleShortVersionString"),
                  "min_ios": info.get("MinimumOSVersion"), "executable": exe,
                  "size_mb": round(sum(i.file_size for i in z.infolist()) / 1e6, 1)}
        r.add("ok", f"{info.get('CFBundleIdentifier')} {info.get('CFBundleShortVersionString')}, "
                    f"{r.info['size_mb']} MB unpacked, iOS {info.get('MinimumOSVersion', '?')}+")

        if root + exe not in names:
            r.add("error", f"executable '{exe}' is missing")
        if not any(n.startswith(root + "_CodeSignature/") for n in names):
            r.add("error", "not code-signed (no _CodeSignature): iOS will refuse to install it")

        bad = [n for n in names if os.path.basename(n.rstrip("/")).lower() in bundle.EMULATOR_NAMES]
        if bad:
            r.add("error", f"contains Steam-emulator files: {bad[0]}")
        mac = [n for n in names if n.endswith((".exe", ".dmg", ".pkg"))]
        if mac:
            r.add("warn", f"contains desktop installer files that do nothing on iOS: {mac[0]}")

        prov = root + "embedded.mobileprovision"
        if prov in names:
            p = _provision(z.read(prov))
            ents = p.get("Entitlements", {})
            exp = p.get("ExpirationDate")
            r.info.update(team=(p.get("TeamIdentifier") or [""])[0], profile=p.get("Name"), devices=len(p.get("ProvisionedDevices") or []))
            if exp and exp.timestamp() < time.time():
                r.add("error", f"the provisioning profile expired on {exp:%Y-%m-%d}")
            elif exp:
                r.add("ok", f"profile '{p.get('Name')}' valid until {exp:%Y-%m-%d}, team {r.info['team']}")
            if p.get("ProvisionedDevices") is not None:
                r.add("ok" if r.info["devices"] else "warn",
                      f"development profile: installs only on its {r.info['devices']} registered device(s)")
            if expect_memory:
                for k in MEMORY:
                    r.add("ok" if ents.get(k) else "error", f"profile grants {k.rsplit('.', 1)[1]}" if ents.get(k)
                          else f"the provisioning profile does not grant {k}")
        else:
            r.add("error", "no embedded.mobileprovision: it cannot be installed on a device as is")

        if expect_memory and root + exe in names:
            found = _contains(z, root + exe, [k.encode() for k in MEMORY])
            for k in MEMORY:
                short = k.rsplit(".", 1)[1]
                r.add("ok" if k.encode() in found else "error",
                      f"signed into the executable: {short}" if k.encode() in found else f"{short} is not signed into the executable")
    return r
