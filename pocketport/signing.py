"""Your Apple developer teams and paired devices, read from the Mac. Pocketport never sees an Apple ID
password: you sign in once in Xcode (Settings > Accounts) and Xcode's automatic signing does the rest."""
import json
import os
import re
import subprocess
import tempfile


def _run(argv, timeout=60):
    try:
        return subprocess.run(argv, capture_output=True, text=True, timeout=timeout)
    except (OSError, subprocess.TimeoutExpired):
        return None


def teams():
    """[{"id", "name"}] from the 'Apple Development' certificates in your keychain (the team is the cert's OU)."""
    out, seen = [], set()
    r = _run(["security", "find-certificate", "-a", "-c", "Apple Development", "-p"])
    if not r or r.returncode != 0:
        return out
    for pem in re.findall(r"-----BEGIN CERTIFICATE-----.*?-----END CERTIFICATE-----", r.stdout, re.S):
        p = subprocess.run(["openssl", "x509", "-noout", "-subject", "-nameopt", "RFC2253"], input=pem,
                           capture_output=True, text=True)
        ou = re.search(r"OU=([A-Z0-9]{10})", p.stdout)
        cn = re.search(r"CN=([^,]+)", p.stdout)
        if ou and ou.group(1) not in seen:
            seen.add(ou.group(1))
            out.append({"id": ou.group(1), "name": cn.group(1) if cn else ou.group(1)})
    return out


def devices():
    """[{"id", "name", "model"}] of paired iPhones and iPads, from `xcrun devicectl list devices`."""
    with tempfile.TemporaryDirectory() as d:
        f = os.path.join(d, "devices.json")
        r = _run(["xcrun", "devicectl", "list", "devices", "--json-output", f], timeout=90)
        if not r or r.returncode != 0 or not os.path.exists(f):
            return []
        with open(f) as fh:
            data = json.load(fh)
    out = []
    for dev in data.get("result", {}).get("devices", []):
        hw, props = dev.get("hardwareProperties", {}), dev.get("deviceProperties", {})
        kind = " ".join(str(x) for x in (hw.get("productType"), hw.get("marketingName"), props.get("name"))).lower()
        if hw.get("platform") == "iOS" and ("iphone" in kind or "ipad" in kind):
            out.append({"id": dev.get("identifier"), "name": props.get("name", ""), "model": hw.get("marketingName", "")})
    return out


def xcode_ready():
    r = _run(["xcodebuild", "-version"], timeout=30)
    return bool(r and r.returncode == 0), (r.stdout.splitlines()[0] if r and r.returncode == 0 else "")
