// Keys, axes and mouse button 0 for games on Unity's legacy Input (and Rewired, which reads the keyboard and
// mouse through it). asmtool "redirect" points the game's calls to UnityEngine.Input here when the profile
// lists the DLL under "redirect_input": keys are the real keyboard OR the touch controls (TouchControls.cs);
// mouse button 0 comes from the touch controls' finger (click delayed until the cursor has moved there), or
// from a real mouse when no finger is down. Names and signatures match UnityEngine.Input exactly: that is
// how asmtool pairs them.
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

        public static bool GetMouseButton(int button)
        {
            TouchControls.Poll();
            if (button != 0 || !TouchControls.Active) return Input.GetMouseButton(button);
            return TouchControls.MouseHeld || (TouchControls.UseRealMouse && Input.GetMouseButton(0));
        }

        public static bool GetMouseButtonDown(int button)
        {
            TouchControls.Poll();
            if (button != 0 || !TouchControls.Active) return Input.GetMouseButtonDown(button);
            return TouchControls.MouseDown || (TouchControls.UseRealMouse && Input.GetMouseButtonDown(0));
        }

        public static bool GetMouseButtonUp(int button)
        {
            TouchControls.Poll();
            if (button != 0 || !TouchControls.Active) return Input.GetMouseButtonUp(button);
            return TouchControls.MouseUp || (TouchControls.UseRealMouse && Input.GetMouseButtonUp(0));
        }
    }
}
