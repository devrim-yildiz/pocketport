# Pocketport

Play the PC games you already own on your iPhone and iPad.

Pocketport finds the Unity games installed on your Mac (Steam, Epic, Applications or any folder), recompiles them for iOS with IL2CPP and hands you a ready `.ipa`, signed the way you choose. It ships no game files: you bring your own copy, and everything is built on your Mac.

The first supported game is **Inscryption**, including Kaycee's Mod, Steam Cloud saves, achievements and Steam playtime.

## What it does

- **Finds your games.** Reads your Steam libraries, Epic manifests and Applications folder, and checks each game's engine, Unity version and code before anything runs.
- **Ports them.** Stages a private copy, downloads the matching Unity editor once, recompiles the game's .NET code to native ARM64, converts every texture to ASTC and writes an Xcode project.
- **Signs them your way.**
  - **Unsigned IPA** for the signing tool you already use.
  - **My certificate:** your `.p12` and provisioning profile, signed on your Mac.
  - **Apple ID:** Xcode signs with your developer team. Free accounts work, with Apple's 7-day limit.
- **Installs them.** Optional install over the cable to a paired iPhone or iPad.
- **Keeps Steam working.** The port carries its own Steam client: sign in once on the device and you get Steam Cloud sync with your PC, achievements, playtime and "In-Game" status.

## Inscryption on iPhone

| | |
|---|---|
| Frame rate | 60 fps, 1% lows around 45 (iPhone, native resolution) |
| Saves | Steam Cloud, shared with your PC or Mac |
| Kaycee's Mod | Unlocks with the story, or at once in iOS Settings > Inscryption |
| Controls | Tap to click, two-finger swipe to look up and down, three-finger tap for the pause menu, a joystick in Act 2 |
| Screens | Any iPhone or iPad, including foldables; the game letterboxes wider screens itself |

## Requirements

- A Mac with Apple silicon and macOS 14 or later
- Xcode 16 or later (signed in under Settings > Accounts if you use the Apple ID option)
- Python 3.11 or later and the .NET 8 SDK (`brew install python dotnet`)
- About 40 GB of free disk space for the first port (Unity, the Xcode project and the build)
- Your own copy of a supported game

## Get started

### The app

Download `Pocketport-macOS.zip` from [Releases](../../releases), unzip it and move Pocketport to Applications. The app is not notarized: the first time, right-click it and choose Open.

1. Pocketport lists the games it found. Use **Add Folder** for a copy somewhere else.
2. Pick a game and an output: Unsigned IPA, My certificate or Apple ID.
3. Click **Port to iOS**. The progress bar and the log show every step. The first port takes 20 to 40 minutes; later ones resume after the slow Unity stage.
4. Click **Show in Finder** for the `.ipa`, or let Pocketport install it.

To build the app yourself: `scripts/build_app.sh` (needs Xcode).

### The command line

```sh
python3 -m pocketport doctor                       # Xcode, teams, paired devices
python3 -m pocketport scan                         # games found and whether they can be ported
python3 -m pocketport build Inscryption            # unsigned .ipa in build/output
python3 -m pocketport build Inscryption --sign cert --profile ~/Downloads/App.mobileprovision --p12 ~/Downloads/cert.p12
python3 -m pocketport build Inscryption --sign team --team ABCDE12345 --install --device <UDID>
python3 -m pocketport check-ipa build/output/Inscryption-1.09.01m.ipa
```

`scripts/first_run.sh --profile <file.mobileprovision>` does a whole round in one go: build, sign, install, launch the game and record the device logs to `build/device-logs/`.

## How it works

```
your game (.app, Unity Mono)
  -> stage a copy                      build/staged
  -> engine profile from the module    modules/<game>/module.json
  -> Unity <version> for iOS           IL2CPP, the game's assemblies, Pocketport's runtime shims
  -> inject the game's data            ASTC textures, iOS-retargeted asset files, scene lifecycle, Steam
  -> Xcode                             compile, sign or leave unsigned
  -> .ipa / install
```

Game-specific fixes live in a module, not in the code. A module says which game it is (bundle ID, Steam app ID, a unique assembly) and what that game needs on iOS, for example:

- `nocall`, `redirect_calls`, `guard`, `pref_gates`: small, targeted rewrites of the game's own code at build time (Inscryption's save folder, its fixed 1920x1080 resolution, the Kaycee's Mod switch)
- `redirect_input`: routes the game's keyboard and mouse input through Pocketport's touch layer
- `touch_look`, `touch_stick_scenes`, `settings`, `iphone`, `saves`: controls, iOS Settings switches, frame rate and save locations

See [docs/HOW_IT_WORKS.md](docs/HOW_IT_WORKS.md) for the full list of problems Pocketport solves when a desktop Unity game meets iOS, and [docs/MODULES.md](docs/MODULES.md) to add a game.

## Bring your own files

This repository contains no game code, no game assets and no Unity editor. `.gitignore` keeps every game file, build product, certificate and provisioning profile out of git. Port only games you own, for your own devices.

## Credits and license

Pocketport is built on the recompilation engine of [TheSTouch/Mac-To-iOS-Recomp](https://github.com/TheSTouch/Mac-To-iOS-Recomp), included under `engine/` and licensed under the [PolyForm Noncommercial License 1.0.0](LICENSE). Its Steam client is [TheSTouch/kettle](https://github.com/TheSTouch/kettle) (MIT, `engine/recomp/vendor/kettle`).

Pocketport as a whole is therefore licensed for **noncommercial use only**, under the same terms. Keep the `Required Notice` line in [LICENSE](LICENSE) with any copy.

Pocketport is not affiliated with Unity, Valve, Apple, Daniel Mullins Games or Devolver Digital. The in-app Steam client is unofficial.
