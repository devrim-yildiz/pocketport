import datetime
import io
import json
import os
import plistlib
import sys
import tempfile
import threading
import unittest
import urllib.error
import urllib.request
import zipfile

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
from pocketport import bundle, discover, ipa_check, modules, paths, pipeline, server, vdf  # noqa: E402

INFO = {"CFBundleIdentifier": "com.DanielMullinsGames.Inscryption", "CFBundleShortVersionString": "1.10.01m",
        "CFBundleName": "Inscryption",
        "CFBundleGetInfoString": "Unity Player version 2021.3.2f1 (d6360bedb9a0). (c) 2022 Unity Technologies ApS."}


def make_app(root, name="Inscryption.app", info=INFO, managed=("Assembly-CSharp.dll", "Ibuprogames.OilPaintAsset.dll"), steam=True):
    app = os.path.join(root, name)
    os.makedirs(os.path.join(app, "Contents", "Resources", "Data", "Managed"))
    os.makedirs(os.path.join(app, "Contents", "PlugIns", "steam_api.bundle", "Contents", "MacOS"))
    with open(os.path.join(app, "Contents", "Info.plist"), "wb") as f:
        plistlib.dump(info, f)
    for n in managed:
        open(os.path.join(app, "Contents", "Resources", "Data", "Managed", n), "wb").close()
    if steam:
        open(os.path.join(app, "Contents", "PlugIns", "steam_api.bundle", "Contents", "MacOS", "libsteam_api.dylib"), "wb").close()
    return app


class Vdf(unittest.TestCase):
    def test_nested_and_escapes(self):
        d = vdf.parse('"libraryfolders"\n{\n "0"\n {\n  "path"  "/Users/x/Library/Application Support/Steam"\n }\n "1" { "path" "/Volumes/Games\\\\Steam" }\n}')
        self.assertEqual(d["libraryfolders"]["0"]["path"], "/Users/x/Library/Application Support/Steam")
        self.assertEqual(d["libraryfolders"]["1"]["path"], "/Volumes/Games\\Steam")

    def test_unbalanced(self):
        with self.assertRaises(ValueError):
            vdf.parse('"a" { "b" "c"')


class Discover(unittest.TestCase):
    def setUp(self):
        self.t = tempfile.TemporaryDirectory(); self.addCleanup(self.t.cleanup)
        self.root = self.t.name

    def steam_fixture(self):
        steam = os.path.join(self.root, "Steam")
        lib2 = os.path.join(self.root, "ExtDisk")
        for lib in (steam, lib2):
            os.makedirs(os.path.join(lib, "steamapps", "common"))
        with open(os.path.join(steam, "steamapps", "libraryfolders.vdf"), "w") as f:
            f.write('"libraryfolders" { "0" { "path" "%s" } "1" { "path" "%s" } }' % (steam, lib2))
        game = os.path.join(lib2, "steamapps", "common", "Inscryption")
        os.makedirs(game)
        make_app(game)
        with open(os.path.join(lib2, "steamapps", "appmanifest_1092790.acf"), "w") as f:
            f.write('"AppState" { "appid" "1092790" "name" "Inscryption" "installdir" "Inscryption" }')
        return steam

    def test_steam_second_library(self):
        steam = self.steam_fixture()
        found = discover.steam_games(steam)
        self.assertEqual([(c.store, c.store_id, c.title) for c in found], [("steam", "1092790", "Inscryption")])

    def test_scan_dedups_and_inspects(self):
        steam = self.steam_fixture()
        apps = os.path.join(self.root, "Apps"); os.makedirs(apps)
        found = discover.scan(steam_root=steam, epic=os.path.join(self.root, "none"), app_folders=[apps])
        games = discover.inspect_all(found)
        self.assertEqual(len(games), 1)
        self.assertEqual(games[0][1].unity_version, "2021.3.2f1")
        self.assertEqual(games[0][1].engine, "unity-mono")

    def test_epic_manifest(self):
        man = os.path.join(self.root, "Manifests"); os.makedirs(man)
        loc = os.path.join(self.root, "Epic", "Inscryption"); os.makedirs(loc); make_app(loc)
        json.dump({"InstallLocation": loc, "AppName": "abc", "DisplayName": "Inscryption"}, open(os.path.join(man, "x.item"), "w"))
        found = discover.epic_games(man)
        self.assertEqual((found[0].store, found[0].store_id), ("epic", "abc"))


class Bundle(unittest.TestCase):
    def test_clean_bundle_has_no_issues(self):
        with tempfile.TemporaryDirectory() as t:
            b = bundle.inspect(make_app(t))
            self.assertEqual(b.issues, [])
            self.assertTrue(b.has_steam_api)

    def test_wrapper_is_refused(self):
        with tempfile.TemporaryDirectory() as t:
            outer = os.path.join(t, "Inscryption.app", "Contents")
            os.makedirs(os.path.join(outer, "Game"))
            with open(os.path.join(outer, "Info.plist"), "wb") as f:
                plistlib.dump({"CFBundleIdentifier": "x"}, f)
            make_app(os.path.join(outer, "Game"))
            b = bundle.inspect(os.path.join(t, "Inscryption.app"))
            self.assertTrue(any("wrapper" in i for i in b.issues))

    def test_emulator_files_are_refused(self):
        with tempfile.TemporaryDirectory() as t:
            app = make_app(t)
            os.makedirs(os.path.join(app, "Contents", "Config", "nsteame_settings"))
            self.assertTrue(any("emulator" in i for i in bundle.inspect(app).issues))


class Robustness(unittest.TestCase):
    def test_malformed_plist_does_not_crash_scan(self):
        with tempfile.TemporaryDirectory() as t:
            bad = os.path.join(t, "Bad.app", "Contents"); os.makedirs(bad)
            open(os.path.join(bad, "Info.plist"), "w").close()
            open(os.path.join(bad, "Info.plist"), "w").write("<?xml version='1.0'?>\n<plist><dict>\n<key>a</key>\n<<<")
            make_app(t)
            games = discover.inspect_all(discover.scan(steam_root="/none", epic="/none", app_folders=[t]))
            self.assertEqual([b.bundle_id for _, b in games], ["com.DanielMullinsGames.Inscryption"])
            self.assertTrue(bundle.inspect(os.path.join(t, "Bad.app")).issues)


class Modules(unittest.TestCase):
    def test_inscryption_matches_by_bundle_id_and_by_steam_id(self):
        mods = modules.load()
        with tempfile.TemporaryDirectory() as t:
            b = bundle.inspect(make_app(t))
            c = discover.Candidate(os.path.join(t, "Inscryption.app"), "applications")
            self.assertEqual(modules.find(c, b, mods).id, "inscryption")
            b2 = bundle.inspect(make_app(t, "Other.app", info=dict(INFO, CFBundleIdentifier="x"), managed=("Assembly-CSharp.dll",)))
            self.assertIsNone(modules.find(discover.Candidate(b2.path, "applications"), b2, mods))
            c2 = discover.Candidate(b2.path, "steam", "1092790")
            self.assertEqual(modules.find(c2, b2, mods).id, "inscryption")

    def test_another_game_needs_only_a_folder(self):
        with tempfile.TemporaryDirectory() as t:
            os.makedirs(os.path.join(t, "foo"))
            json.dump({"id": "foo", "name": "Foo", "engines": ["unity-mono"], "match": {"assemblies": ["Foo.dll"]}},
                      open(os.path.join(t, "foo", "module.json"), "w"))
            [m] = modules.load(t)
            self.assertEqual(m.engine_profile()["when_assembly"], "Foo.dll")
            self.assertTrue(m.engine_profile()["why"])

    def test_engine_profile_for_inscryption(self):
        p = modules.load()[0].engine_profile()
        self.assertEqual(p["steam_app_id"], 1092790)
        self.assertTrue(p["memory_entitlements"])
        self.assertNotIn("touch_keys", p)   # Shift+K+M is a camera debug key, not Kaycee's Mod
        self.assertEqual(p["touch_look"], {"up": "w", "down": "s"})
        self.assertIn("Assembly-CSharp.dll", p["redirect_input"])
        self.assertTrue(all(s.startswith("GBC_") for s in p["touch_stick_scenes"]))
        self.assertEqual(p["when_assembly"], "Ibuprogames.OilPaintAsset.dll")


def build_ipa(path, entitlements=True, signed=True, profile=True, emulator=False):
    exe = b"\xcf\xfa\xed\xfe" + b"\0" * 5000
    if entitlements:
        exe += b"com.apple.developer.kernel.increased-memory-limit\0com.apple.developer.kernel.extended-virtual-addressing\0"
    prov = plistlib.dumps({"Name": "dev", "TeamIdentifier": ["ABCDE12345"], "ProvisionedDevices": ["u1"],
                           "ExpirationDate": datetime.datetime.now() + datetime.timedelta(days=100),
                           "Entitlements": {k: True for k in ipa_check.MEMORY}})
    with zipfile.ZipFile(path, "w") as z:
        z.writestr("Payload/Inscryption.app/Info.plist", plistlib.dumps(
            {"CFBundleIdentifier": "recomp.ABCDE12345.inscryption", "CFBundleExecutable": "Inscryption",
             "CFBundleShortVersionString": "1.10.01m", "MinimumOSVersion": "15.0"}))
        z.writestr("Payload/Inscryption.app/Inscryption", exe)
        if signed:
            z.writestr("Payload/Inscryption.app/_CodeSignature/CodeResources", b"x")
        if profile:
            z.writestr("Payload/Inscryption.app/embedded.mobileprovision", b"\x30\x82cms" + prov + b"sig")
        if emulator:
            z.writestr("Payload/Inscryption.app/steamclient.dylib", b"x")


class IpaCheck(unittest.TestCase):
    def check(self, **kw):
        with tempfile.TemporaryDirectory() as t:
            p = os.path.join(t, "g.ipa"); build_ipa(p, **kw)
            return ipa_check.check(p)

    def test_good_ipa(self):
        r = self.check()
        self.assertTrue(r.ok, r.findings)
        self.assertEqual(r.info["team"], "ABCDE12345")

    def test_missing_entitlements_in_binary(self):
        r = self.check(entitlements=False)
        self.assertFalse(r.ok)
        self.assertTrue(any("not signed into the executable" in m for _, m in r.findings))

    def test_unsigned_and_no_profile_and_emulator(self):
        r = self.check(signed=False, profile=False, emulator=True)
        text = " ".join(m for _, m in r.findings)
        self.assertFalse(r.ok)
        self.assertIn("not code-signed", text); self.assertIn("embedded.mobileprovision", text); self.assertIn("emulator", text)

    def test_not_a_zip(self):
        with tempfile.NamedTemporaryFile(suffix=".ipa") as f:
            f.write(b"nope"); f.flush()
            self.assertFalse(ipa_check.check(f.name).ok)


class Pipeline(unittest.TestCase):
    def setUp(self):
        self.t = tempfile.TemporaryDirectory(); self.addCleanup(self.t.cleanup)
        self.app = make_app(self.t.name)
        self.b = bundle.inspect(self.app)
        self.c = discover.Candidate(self.app, "steam", "1092790", "Inscryption")
        self.m = modules.load()[0]

    def test_preflight_ready_with_unity_warning(self):
        levels = [l for l, _ in pipeline.preflight(self.c, self.b, self.m)]
        self.assertNotIn("error", levels); self.assertIn("warn", levels)

    def test_preflight_blocks_emulator_bundle(self):
        os.makedirs(os.path.join(self.app, "Contents", "Config", "nsteame_settings"))
        b = bundle.inspect(self.app)
        self.assertIn("error", [l for l, _ in pipeline.preflight(self.c, b, self.m)])

    def test_plan_install_needs_device_and_team(self):
        with self.assertRaises(pipeline.PortError):
            pipeline.plan(self.c, self.b, self.m, "TEAM", "install", None)
        with self.assertRaises(pipeline.PortError):
            pipeline.plan(self.c, self.b, self.m, "", "install", "UDID-1")
        # An .ipa needs no team: it is built unsigned for the user's own signing.
        titles = [st.title for st in pipeline.plan(self.c, self.b, self.m, "", "ipa")]
        self.assertTrue(any("unsigned" in t for t in titles))
        self.assertFalse(any("entitlements" in t for t in titles))

    def test_plan_commands(self):
        os.environ["POCKETPORT_FRESH"] = "1"
        self.addCleanup(os.environ.pop, "POCKETPORT_FRESH", None)
        steps = pipeline.plan(self.c, self.b, self.m, "ABCDE12345", "install", "UDID-1")
        text = pipeline.describe(steps)
        self.assertIn("prepare player inject xcode --team ABCDE12345", text)
        self.assertEqual(steps[-1].title, "Install on UDID-1")
        self.assertIn("RECOMP_HOME", steps[3].env)


class Server(unittest.TestCase):
    def test_token_and_host_checks(self):
        state = server.State()
        from http.server import ThreadingHTTPServer
        httpd = ThreadingHTTPServer(("127.0.0.1", 0), lambda *a, **k: server.make_handler(state, "tok", 0)(*a, **k))
        threading.Thread(target=httpd.serve_forever, daemon=True).start()
        self.addCleanup(httpd.shutdown)
        base = f"http://127.0.0.1:{httpd.server_address[1]}"
        page = urllib.request.urlopen(base + "/").read().decode()
        self.assertIn('const T="tok"', page)
        with self.assertRaises(urllib.error.HTTPError) as e:
            urllib.request.urlopen(base + "/api/games")
        self.assertEqual(e.exception.code, 403)
        req = urllib.request.Request(base + "/api/games", headers={"X-Pocketport-Token": "tok"})
        self.assertIn("games", json.load(urllib.request.urlopen(req)))
        req = urllib.request.Request(base + "/api/games", headers={"X-Pocketport-Token": "tok", "Host": "evil.example"})
        with self.assertRaises(urllib.error.HTTPError) as e:
            urllib.request.urlopen(req)
        self.assertEqual(e.exception.code, 403)


if __name__ == "__main__":
    unittest.main()


class EventsStream(unittest.TestCase):
    def test_engine_progress_and_outputs(self):
        import io, json as _json, contextlib
        from pocketport.__main__ import Events
        ev, buf = Events(), io.StringIO()
        with contextlib.redirect_stdout(buf):
            ev.log('@@{"kind": "progress", "fraction": 0.5, "detail": "Compiling: 400 of 800 files"}')
            ev.log("warning: something soft")
            ev.log("ipa: /tmp/out/Game-1.0.ipa")
        lines = [_json.loads(l) for l in buf.getvalue().splitlines()]
        self.assertEqual(lines[0], {"type": "progress", "fraction": 0.5, "detail": "Compiling: 400 of 800 files"})
        self.assertEqual(lines[1]["level"], "warn")
        self.assertEqual(ev.outputs, ["/tmp/out/Game-1.0.ipa"])
