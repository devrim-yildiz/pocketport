import argparse
import json
import os
import sys

from . import discover, ipa_check, modules, pipeline, signing
from .server import serve, State


def cmd_scan(a):
    st = State()
    games = st.scan(a.folder)
    if a.json:
        print(json.dumps(games, indent=2)); return 0
    if not games:
        print("no Unity games found. Open the UI (pocketport) and use Add folder for games in other places.")
    for g in games:
        print(f"{g['status']:9} {g['name']}  {g['version']}  Unity {g['unity']}  [{g['store']}]  module: {g['module'] or '-'}")
        for c in g["checks"]:
            print(f"            {c['level']:5} {c['text']}")
    return 0


def _pick(st, key, folders=()):
    st.scan(folders)
    for gid, (cand, b, mod) in st.games.items():
        if key in (gid, cand.app) or key.lower() in (cand.title or b.name).lower():
            return cand, b, mod
    raise SystemExit(f"no game matches '{key}' (pocketport scan lists them)")


class Events:
    """`build --events`: one JSON object per line on stdout, for the Mac app.
      {"type": "plan", "steps": [{"title", "weight"}]}
      {"type": "step", "index", "title"}
      {"type": "progress", "fraction": 0-1 or null, "detail"}   (the engine's own progress, within a step)
      {"type": "log", "line", "level": "info"|"warn"|"error"}
      {"type": "done", "outputs": [paths]} | {"type": "error", "message"}"""

    def __init__(self):
        self.outputs = []

    def emit(self, **event):
        sys.stdout.write(json.dumps(event) + "\n")
        sys.stdout.flush()

    def log(self, line):
        if line.startswith("@@"):                     # the engine's RECOMP_EVENTS lines
            try:
                e = json.loads(line[2:])
            except ValueError:
                return self.emit(type="log", line=line, level="info")
            if e.get("kind") == "progress":
                return self.emit(type="progress", fraction=e.get("fraction"), detail=e.get("detail", ""))
            if e.get("kind") == "log":
                return self.emit(type="log", line=e.get("line", ""), level="info")
            return
        low = line.lower()
        level = "error" if (" error" in low or low.startswith(("error", "failed"))) else \
                "warn" if ("warning" in low or low.startswith("warn")) else "info"
        for marker in ("ipa: ", "signed ipa: "):
            if marker in line:
                self.outputs.append(line.split(marker, 1)[1].strip())
        self.emit(type="log", line=line, level=level)


def cmd_build(a):
    cand, b, mod = _pick(State(), a.game, a.folder)
    ev = Events() if a.events else None
    say = ev.log if ev else print
    checks = pipeline.preflight(cand, b, mod)
    for lvl, text in checks:
        say(f"{lvl:5} {text}")
    if any(l == "error" for l, _ in checks):
        if ev:
            ev.emit(type="error", message="; ".join(t for l, t in checks if l == "error"))
        return 1
    try:
        steps = pipeline.plan(cand, b, mod, a.team, "install" if a.install else "ipa", a.device, a.bundle_id,
                              sign=a.sign, profile=a.profile, p12=a.p12)
    except pipeline.PortError as e:
        if ev:
            ev.emit(type="error", message=str(e))
        else:
            print(f"failed: {e}", file=sys.stderr)
        return 1
    if a.dry_run:
        print(pipeline.describe(steps)); return 0
    if ev:
        for s in steps:
            if s.argv:
                s.env = dict(s.env or os.environ, RECOMP_EVENTS="1")
        ev.emit(type="plan", game=cand.title or b.name, steps=[{"title": s.title, "weight": s.weight} for s in steps])
    try:
        pipeline.run(steps, say, on_step=(lambda i, t: ev.emit(type="step", index=i, title=t)) if ev else None)
    except pipeline.PortError as e:
        if ev:
            ev.emit(type="error", message=str(e))
        else:
            print(f"failed: {e}", file=sys.stderr)
        return 1
    if ev:
        ev.emit(type="done", outputs=ev.outputs)
    return 0


def cmd_check_ipa(a):
    r = ipa_check.check(a.ipa, expect_memory=not a.no_memory)
    for lvl, text in r.findings:
        print(f"{lvl:5} {text}")
    return 0 if r.ok else 1


def cmd_doctor(a):
    ok, v = signing.xcode_ready()
    if a.json:
        import shutil
        print(json.dumps({"xcode": {"ok": ok, "version": v}, "python": sys.version.split()[0],
                          "dotnet": shutil.which("dotnet") or "",
                          "teams": signing.teams(), "devices": signing.devices(),
                          "modules": [{"id": m.id, "name": m.name} for m in modules.load()]}, indent=2))
        return 0
    print(f"xcode:   {v if ok else 'not found'}")
    print("teams:   " + (", ".join(f"{t['name']} ({t['id']})" for t in signing.teams()) or "none: sign in to Xcode > Settings > Accounts"))
    print("devices: " + (", ".join(f"{d['name']} ({d['id']})" for d in signing.devices()) or "none paired"))
    print("modules: " + ", ".join(m.id for m in modules.load()))
    return 0


def main(argv=None):
    p = argparse.ArgumentParser(prog="pocketport")
    sub = p.add_subparsers(dest="cmd")
    sub.add_parser("ui", help="open the app (default)").add_argument("--no-browser", action="store_true")
    s = sub.add_parser("scan"); s.add_argument("--json", action="store_true"); s.add_argument("--folder", action="append", default=[], help="also look for game .app bundles in this folder"); s.set_defaults(fn=cmd_scan)
    b = sub.add_parser("build"); b.add_argument("game"); b.add_argument("--team", default="")
    b.add_argument("--device"); b.add_argument("--bundle-id"); b.add_argument("--install", action="store_true")
    b.add_argument("--sign", choices=["none", "team", "cert"], help="none: unsigned .ipa; team: your Apple ID via Xcode; cert: your .p12 + profile")
    b.add_argument("--profile", help="provisioning profile for --sign cert"); b.add_argument("--p12", help="certificate for --sign cert (imported once; macOS asks for its password)")
    b.add_argument("--events", action="store_true", help="JSON lines for the Mac app")
    b.add_argument("--dry-run", action="store_true"); b.add_argument("--folder", action="append", default=[], help="also look for the game in this folder"); b.set_defaults(fn=cmd_build)
    c = sub.add_parser("check-ipa"); c.add_argument("ipa"); c.add_argument("--no-memory", action="store_true"); c.set_defaults(fn=cmd_check_ipa)
    d = sub.add_parser("doctor"); d.add_argument("--json", action="store_true"); d.set_defaults(fn=cmd_doctor)
    a = p.parse_args(argv)
    if a.cmd in (None, "ui"):
        serve(open_browser=not getattr(a, "no_browser", False)); return 0
    return a.fn(a)


if __name__ == "__main__":
    sys.exit(main())
