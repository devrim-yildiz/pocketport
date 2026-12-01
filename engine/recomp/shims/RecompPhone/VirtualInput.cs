// Keys and axes from on-screen controls, for games that read Unity's legacy Input (and Rewired, which
// reads the keyboard through it). asmtool "redirect" points the game's calls to UnityEngine.Input
// (GetKey, GetKeyDown, GetAxis, ...) here, when the profile lists the DLL under "redirect_input"; each
// answer is the real input OR the touch controls' (TouchControls.cs). Mouse buttons are held back while
// the first finger is on a control, so pressing Esc does not also click the game under it.
// Method names and signatures must match UnityEngine.Input exactly: that is how asmtool pairs them.
using UnityEngine;

namespace Recomp
{
    public static class VirtualInput
    {
        public static bool GetKey(KeyCode key) { TouchControls.Poll(); return Input.GetKey(key) || TouchControls.Held(key); }
        public static bool GetKeyDown(KeyCode key) { TouchControls.Poll(); return Input.GetKeyDown(key) || TouchControls.Down(key); }
        public static bool GetKeyUp(KeyCode key) { TouchControls.Poll(); return Input.GetKeyUp(key) || TouchControls.Up(key); }

        public static float GetAxis(string axisName) { TouchControls.Poll(); return TouchControls.Axis(axisName, Input.GetAxis(axisName)); }
        public static float GetAxisRaw(string axisName) { TouchControls.Poll(); return TouchControls.Axis(axisName, Input.GetAxisRaw(axisName)); }

        public static bool anyKey { get { TouchControls.Poll(); return Input.anyKey || TouchControls.AnyHeld; } }
        public static bool anyKeyDown { get { TouchControls.Poll(); return Input.anyKeyDown || TouchControls.AnyDown; } }

        public static bool GetMouseButton(int button) { TouchControls.Poll(); return Input.GetMouseButton(button) && !TouchControls.OnControls; }
        public static bool GetMouseButtonDown(int button) { TouchControls.Poll(); return Input.GetMouseButtonDown(button) && !TouchControls.OnControls; }
        public static bool GetMouseButtonUp(int button) { TouchControls.Poll(); return Input.GetMouseButtonUp(button) && !TouchControls.OnControls; }
    }
}
