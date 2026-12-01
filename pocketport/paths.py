"""Where things live. Everything Pocketport writes goes under BUILD, which git ignores."""
import os

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ENGINE = os.path.join(ROOT, "engine")
MODULES = os.path.join(ROOT, "modules")
BUILD = os.path.abspath(os.path.expanduser(os.environ.get("POCKETPORT_BUILD", os.path.join(ROOT, "build"))))
STAGED = os.path.join(BUILD, "staged")
OUTPUT = os.path.join(BUILD, "output")
ENGINE_HOME = os.path.join(BUILD, "engine-home")     # RECOMP_HOME: Unity editors, per-game work
USER_CONFIG = os.path.expanduser("~/Library/Application Support/Pocketport/config.json")
