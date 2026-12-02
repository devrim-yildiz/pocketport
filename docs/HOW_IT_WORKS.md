# How it works

A desktop Unity game is built for Mono on macOS or Windows. iOS allows no JIT, no writes inside the app, no desktop input and, since the iOS 27 SDK, no app without a scene lifecycle. Pocketport rebuilds the game around those rules without changing its content.

## The pipeline

1. **Stage.** Your copy of the game is copied to `build/staged`, checked (engine, Unity version, launcher wrappers, emulator files) and never modified in place.
2. **Profile.** The game's module becomes an engine profile: rewrites, input, saves, settings.
3. **Unity.** The exact Unity version the game shipped with is downloaded once (verified installer packages). A shell project gets the game's assemblies, Pocketport's shims (touch, settings, performance HUD, save paths) and the Steam runtime, then IL2CPP compiles everything to C++ and Unity writes an Xcode project.
4. **Inject.** The game's own data replaces the shell's: asset files are retargeted to iOS, BC textures become ASTC, the scene lifecycle and the Steam license check are added, Steam Cloud rules are written to Info.plist.
5. **Xcode.** Compiled for arm64, signed with your team, or left unsigned for your certificate or signing tool.
6. **Package and install.** An `.ipa` in `build/output`, and optionally an install over the cable.

Reruns skip the Unity stage when nothing it depends on changed, so later ports take minutes instead of half an hour.

## Problems solved along the way

Each of these was found from device logs or the game's own code, then fixed in a way that works for other games too.

| Symptom on the device | Cause | Fix |
|---|---|---|
| Instant crash at launch | The iOS 27 SDK stops apps without a UIScene lifecycle; Unity 2021's iOS template predates it | Scene manifest and scene delegate added to Unity's project; Unity's window joins the scene and follows its size |
| Crash right after the license screen | The Steam license screen paused the game before Unity had started | Pause requests wait until the player runs |
| Stuck in the first scene | Odin Serializer creates generic types at run time; IL2CPP had no code for them | IL2CPP full generic sharing on Unity 2021.3 |
| Picture offset into a corner | A render-scale resize plus the game's own fixed 1920x1080 from a PC save | Native resolution; the game's own resolution calls are removed at build time |
| Everything too dark | The shell was built in Linear colour space, the game is Gamma | The colour space is read from the game's own settings |
| Lit objects on the table nearly black | Mac-built shaders sample shadows the desktop way | Shadows off by default, a switch in iOS Settings, per-scene shadow diagnostics in the log |
| Stuck after the first boss | The game saves next to itself, inside the read-only app | Its save folder is redirected to Documents, visible in the Files app |
| Steam Cloud uploaded nothing | Steam's macOS rule adds a folder that does not exist on iOS | The save rule maps to the redirected folder |
| Not shown "In-Game" on Steam | The session never set its persona online | Online status sent after logon |
| Taps on some objects ignored | The game picks what is under the cursor before the click; on touch both arrive at once | The click follows the cursor by two frames |
| No keyboard | The game and Rewired read Unity's legacy Input | Their input calls are redirected to a virtual keyboard driven by gestures |

## Touch

One finger is the mouse. A two-finger swipe up or down presses the game's look keys, a three-finger tap is Escape, a four-finger tap shows or hides the performance HUD. Scenes listed by the module get a joystick for W, A, S and D. Real keyboards, mice and controllers keep working.

## Diagnostics

`scripts/device_logs.sh` launches the game on the device and collects its console, crash reports and the port's own log (`Library/Logs/recomp.log`): Steam, Steam Cloud, touch, shadows and a performance line every 10 seconds with average fps, 1% and 0.1% lows, frame-time percentiles, memory and battery.
