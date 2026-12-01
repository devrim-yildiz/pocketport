"""Pocketport's local UI: a small web server on 127.0.0.1 that scans for games, lists teams and devices,
runs a port in the background and shows its log. Requests need the per-run token in the page, and the
Host header must be local, so another web page cannot drive it."""
import hashlib
import json
import os
import secrets
import threading
import time
import webbrowser
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

from . import __version__, bundle, discover, ipa_check, modules, paths, pipeline, signing

WEB = os.path.join(os.path.dirname(os.path.abspath(__file__)), "web")


def load_config():
    try:
        with open(paths.USER_CONFIG) as f:
            return json.load(f)
    except (OSError, ValueError):
        return {}


def save_config(cfg):
    os.makedirs(os.path.dirname(paths.USER_CONFIG), exist_ok=True)
    with open(paths.USER_CONFIG, "w") as f:
        json.dump(cfg, f, indent=2)


class State:
    def __init__(self):
        self.lock = threading.Lock()
        self.games = {}          # id -> (Candidate, Bundle, Module|None)
        self.jobs = {}           # id -> dict

    def scan(self, extra=()):
        cfg = load_config()
        mods = modules.load()
        games = {}
        for cand, b in discover.inspect_all(discover.scan(list(cfg.get("folders", [])) + [os.path.expanduser(x) for x in extra])):
            gid = "g" + hashlib.sha1(os.path.realpath(cand.app).encode()).hexdigest()[:8]
            games[gid] = (cand, b, modules.find(cand, b, mods))
        self.games = games
        return self.listing()

    def listing(self):
        out = []
        for gid, (cand, b, mod) in self.games.items():
            checks = pipeline.preflight(cand, b, mod)
            status = "blocked" if any(l == "error" for l, _ in checks) else ("ready" if mod else "no module")
            out.append({"id": gid, "name": cand.title or b.name, "store": cand.store, "path": cand.app,
                        "version": b.version, "unity": b.unity_version, "engine": b.engine,
                        "module": mod.id if mod else None, "status": status,
                        "notes": mod.data.get("notes", "") if mod else "",
                        "checks": [{"level": l, "text": t} for l, t in checks]})
        return sorted(out, key=lambda g: (g["status"] != "ready", g["name"].lower()))

    def start(self, gid, team, device, mode, bundle_id):
        cand, b, mod = self.games[gid]
        steps = pipeline.plan(cand, b, mod, team, mode, device, bundle_id or None)
        jid = secrets.token_hex(4)
        job = {"id": jid, "game": gid, "status": "running", "step": "", "log": [], "ipa": None,
               "steps": [s.title for s in steps]}
        self.jobs[jid] = job

        def log(line):
            job["log"].append(line)
            del job["log"][:-2000]

        def work():
            try:
                pipeline.run(steps, log, lambda i, t: job.update(step=t, index=i))
                job["status"] = "done"
                out = [n for n in os.listdir(paths.OUTPUT)] if os.path.isdir(paths.OUTPUT) else []
                job["ipa"] = os.path.join(paths.OUTPUT, sorted(out)[-1]) if out else None
            except pipeline.PortError as e:
                job["status"] = "failed"; log(str(e))
            except Exception as e:                      # keep the UI alive; the log has the cause
                job["status"] = "failed"; log(f"{type(e).__name__}: {e}")
        threading.Thread(target=work, daemon=True).start()
        return jid


def make_handler(state, token, port):
    class H(BaseHTTPRequestHandler):
        def log_message(self, *a):
            pass

        def _ok(self):
            host = (self.headers.get("Host") or "").split(":")[0]
            return host in ("127.0.0.1", "localhost")

        def _send(self, code, body, ctype="application/json"):
            data = body if isinstance(body, bytes) else json.dumps(body).encode()
            self.send_response(code)
            self.send_header("Content-Type", ctype)
            self.send_header("Content-Length", str(len(data)))
            self.send_header("Cache-Control", "no-store")
            self.end_headers()
            self.wfile.write(data)

        def _auth(self):
            return self._ok() and self.headers.get("X-Pocketport-Token") == token

        def do_GET(self):
            if not self._ok():
                return self._send(403, {"error": "bad host"})
            if self.path == "/":
                with open(os.path.join(WEB, "index.html"), encoding="utf-8") as f:
                    html = f.read().replace("__TOKEN__", token)
                return self._send(200, html.encode(), "text/html; charset=utf-8")
            if not self._auth():
                return self._send(403, {"error": "bad token"})
            if self.path == "/api/games":
                return self._send(200, {"games": state.listing() or state.scan(), "version": __version__})
            if self.path == "/api/signing":
                ok, xv = signing.xcode_ready()
                return self._send(200, {"xcode": ok, "xcode_version": xv, "teams": signing.teams(), "devices": signing.devices()})
            if self.path.startswith("/api/jobs/"):
                job = state.jobs.get(self.path.rsplit("/", 1)[1])
                return self._send(200 if job else 404, job or {"error": "no such job"})
            self._send(404, {"error": "not found"})

        def do_POST(self):
            if not self._auth():
                return self._send(403, {"error": "bad token"})
            try:
                body = json.loads(self.rfile.read(int(self.headers.get("Content-Length") or 0)) or b"{}")
            except ValueError:
                return self._send(400, {"error": "bad json"})
            if self.path == "/api/scan":
                return self._send(200, {"games": state.scan()})
            if self.path == "/api/folders":
                cfg = load_config()
                folder = os.path.expanduser(str(body.get("folder", "")))
                if os.path.isdir(folder) and folder not in cfg.setdefault("folders", []):
                    cfg["folders"].append(folder); save_config(cfg)
                return self._send(200, {"games": state.scan()})
            if self.path == "/api/build":
                if body.get("game") not in state.games:
                    return self._send(400, {"error": "unknown game: scan again"})
                try:
                    jid = state.start(body["game"], body.get("team"), body.get("device"), body.get("mode", "ipa"), body.get("bundle_id"))
                except pipeline.PortError as e:
                    return self._send(400, {"error": str(e)})
                return self._send(200, {"job": jid})
            if self.path == "/api/check-ipa":
                r = ipa_check.check(os.path.expanduser(str(body.get("path", ""))))
                return self._send(200, {"ok": r.ok, "info": r.info, "findings": [{"level": l, "text": t} for l, t in r.findings]})
            self._send(404, {"error": "not found"})
    return H


def serve(open_browser=True, port=0):
    state, token = State(), secrets.token_urlsafe(24)
    httpd = ThreadingHTTPServer(("127.0.0.1", port), lambda *a, **k: make_handler(state, token, 0)(*a, **k))
    url = f"http://127.0.0.1:{httpd.server_address[1]}/"
    print(f"Pocketport {__version__} at {url}   (Ctrl-C to stop)")
    if open_browser:
        threading.Timer(0.4, lambda: webbrowser.open(url)).start()
    try:
        httpd.serve_forever()
    except KeyboardInterrupt:
        pass
