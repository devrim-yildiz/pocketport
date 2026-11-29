"""A private virtualenv under RECOMP_HOME for steps that need third-party Python packages."""
import os
import shutil
import subprocess
import sys

from recomp import paths

# Pinned: textures.py relies on UnityPy's object layouts and save behaviour.
REQUIREMENTS = ["UnityPy==1.25.4"]
VENV = os.path.join(paths.HOME, "venv")
STAMP = os.path.join(VENV, "recomp-requirements.txt")
# UnityPy pulls in native packages (texture decoders, the ASTC encoder) that only ship prebuilt
# wheels for released Python versions. A brand-new Python (3.14+) would have to compile them,
# so a Python in this range is preferred when one is installed, and uv fetches one otherwise.
PREFERRED = ["3.12", "3.13", "3.11"]


def _version(exe):
    try:
        out = subprocess.run([exe, "-c", "import sys;print('%d.%d'%sys.version_info[:2])"],
                             capture_output=True, text=True, timeout=20).stdout.strip()
        return out or None
    except (OSError, subprocess.SubprocessError):
        return None


def _candidates():
    env = os.environ.get("RECOMP_PYTHON")
    if env:
        yield env
    for v in PREFERRED:
        for exe in (shutil.which(f"python{v}"), f"/opt/homebrew/bin/python{v}", f"/usr/local/bin/python{v}",
                    f"/Library/Frameworks/Python.framework/Versions/{v}/bin/python{v}"):
            if exe and os.path.exists(exe):
                yield exe
    yield sys.executable


def _install(exe):
    subprocess.run([exe, "-m", "venv", "--clear", VENV], check=True)
    py = os.path.join(VENV, "bin", "python")
    subprocess.run([py, "-m", "pip", "install", "-q", "--disable-pip-version-check", "--upgrade", "pip"], check=False)
    subprocess.run([py, "-m", "pip", "install", "-q", "--disable-pip-version-check", *REQUIREMENTS], check=True)
    subprocess.run([py, "-c", "import UnityPy, astc_encoder, texture2ddecoder"], check=True)


def _install_with_uv():
    """No usable Python had prebuilt wheels: let uv download a standalone Python 3.12."""
    uv = shutil.which("uv")
    if not uv:
        tools = os.path.join(paths.HOME, "uv-tool")
        subprocess.run([sys.executable, "-m", "venv", "--clear", tools], check=True)
        subprocess.run([os.path.join(tools, "bin", "python"), "-m", "pip", "install", "-q",
                        "--disable-pip-version-check", "uv"], check=True)
        uv = os.path.join(tools, "bin", "uv")
    shutil.rmtree(VENV, ignore_errors=True)
    subprocess.run([uv, "venv", "--python", "3.12", "--seed", VENV], check=True)
    subprocess.run([uv, "pip", "install", "--python", os.path.join(VENV, "bin", "python"), *REQUIREMENTS], check=True)


def python():
    """Path to the venv's interpreter, creating it when missing or when the requirements changed."""
    exe = os.path.join(VENV, "bin", "python")
    wanted = "\n".join(REQUIREMENTS)
    have = open(STAMP).read() if os.path.exists(STAMP) else None
    if os.path.exists(exe) and have == wanted:
        return exe
    print("[recomp] setting up Python packages for texture conversion (one time)", flush=True)
    tried = []
    for cand in dict.fromkeys(_candidates()):
        ver = _version(cand)
        if not ver or tuple(map(int, ver.split("."))) >= (3, 14):
            continue  # too new for prebuilt texture packages: uv's Python 3.12 below instead
        print(f"[recomp]   trying Python {ver} ({cand})", flush=True)
        try:
            _install(cand)
            break
        except subprocess.CalledProcessError:
            tried.append(f"{ver} ({cand})")
    else:
        print(f"[recomp]   no prebuilt packages for {', '.join(tried) or 'the installed Pythons'}; "
              "fetching Python 3.12 with uv", flush=True)
        _install_with_uv()
    subprocess.run([exe, "-c", "import UnityPy, astc_encoder, texture2ddecoder"], check=True)
    with open(STAMP, "w") as f:
        f.write(wanted)
    print(f"[recomp] Python packages ready ({_version(exe)})", flush=True)
    return exe
