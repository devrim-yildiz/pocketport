# PortKit

Port Unity games you own from your Mac to iPhone and iPad.

PortKit finds the games installed through Steam, Epic or in Applications, checks whether a module supports them, and runs the recompilation engine (`engine/`, from TheSTouch/Mac-To-iOS-Recomp) to build an `.ipa` or install it with your own Apple developer account.

Status: early. The first module is Inscryption.

```sh
python3 -m portkit doctor
python3 -m portkit scan
python3 -m portkit build Inscryption --team ABCDE12345
```

Bring your own files: nothing from a game install is ever committed. See LICENSE (PolyForm Noncommercial 1.0.0).
