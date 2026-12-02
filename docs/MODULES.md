# Adding a game

A module is one JSON file: `modules/<id>/module.json`. Pocketport matches it against the games it finds and turns its `profile` into the engine's per-game rules.

```json
{
  "id": "mygame",
  "name": "My Game",
  "engines": ["unity-mono"],
  "unity": {"versions": ["2021.3"]},
  "match": {
    "bundle_ids": ["com.studio.mygame"],
    "steam_app_ids": [123456],
    "assemblies": ["MyGame.Unique.dll"]
  },
  "steam": {"app_id": 123456, "cloud": true, "achievements": true},
  "entitlements": {"memory": true},
  "profile": {
    "iphone": {"target_frame_rate": 60, "perf_hud": true}
  },
  "notes": "What works, what does not, and why."
}
```

## Profile keys

| Key | What it does |
|---|---|
| `iphone` | `target_frame_rate`, `render_scale`, `quality_level`, `perf_hud`, `portrait` |
| `redirect_input` | DLLs whose `UnityEngine.Input` calls go through the touch layer (keys, axes, mouse button 0) |
| `legacy_touch_controls` | Turns on the gestures and the joystick for legacy-Input games |
| `touch_look` | Keys for a two-finger swipe, e.g. `{"up": "w", "down": "s"}` |
| `touch_esc_fingers` | Fingers for the Escape tap (default 3) |
| `touch_stick_scenes` | Scenes that show the joystick |
| `nocall` | Removes calls to a static method inside listed game methods, e.g. `UnityEngine.Screen::SetResolution` |
| `redirect_calls` | Sends calls to an engine type, inside listed methods only, to a Pocketport shim (save folders) |
| `guard` | Wraps listed methods so an exception is logged instead of stopping the game |
| `pref_gates` | Lets an iOS Settings switch decide what a game method returns, or skip it |
| `settings` | Switches shown in iOS Settings under the game's name |
| `graphics` | `shadows_setting`: the switch that turns shadows on |
| `saves` | Where saves live on iOS, e.g. `{"gameinstall": "Documents"}` for games that save beside themselves |

## Finding what a game needs

1. `python3 -m pocketport scan` tells you whether the game is a Unity Mono game and which Unity version it uses.
2. Port it with a minimal module and run `scripts/device_logs.sh --seconds 300` while you play.
3. The log names the problem: exceptions, file access errors, Steam Cloud results, shadows and performance. Add the matching profile key and port again; only the stages that changed run.
