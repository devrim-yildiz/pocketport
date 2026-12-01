// On-screen controls for desktop games on legacy Unity Input (recomp.json "legacyTouchControls"):
//   Esc (top right), the profile's "touch_keys" below it (each holds its keys, e.g. Kaycee = Shift+K+M),
//   and with "touchDpad" a "Pad" toggle (bottom left) that shows a d-pad: W/A/S/D + arrow keys and the
//   Horizontal/Vertical axes. Sizes follow the screen's short side and safe area, on any iPhone or iPad.
// The game sees these through VirtualInput (calls redirected by asmtool). Log lines: "[recomp] touch: ...".
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Recomp
{
    public class TouchControls : MonoBehaviour
    {
        [Serializable] class Key { public string label; public string[] keys; }
        [Serializable] class Config { public bool legacyTouchControls; public bool touchDpad; public Key[] touchKeys; }

        class Button
        {
            public string label;
            public KeyCode[] keys;
            public bool toggle;      // the d-pad switch
            public bool dpad;        // shown only while the d-pad is on
            public Vector2 axis;
            public Rect rect;        // GUI coordinates (top-left origin)
        }

        static TouchControls _instance;
        static readonly List<Button> _buttons = new List<Button>();
        static readonly HashSet<KeyCode> _held = new HashSet<KeyCode>(), _now = new HashSet<KeyCode>();
        static readonly Dictionary<KeyCode, int> _downFrame = new Dictionary<KeyCode, int>(), _upFrame = new Dictionary<KeyCode, int>();
        static readonly HashSet<int> _controlFingers = new HashSet<int>();
        static readonly HashSet<Button> _pressed = new HashSet<Button>();
        static Vector2 _axis;
        static int _polled = -1, _laidOut = -1;
        static bool _dpadOn, _onControls, _touchOk = true;
        static int _anyDownFrame = -1;
        static GUIStyle _style;

        public static void Install()
        {
            if (_instance != null) return;
            Config cfg;
            try
            {
                var path = Path.Combine(Application.streamingAssetsPath, "recomp.json");
                cfg = File.Exists(path) ? JsonUtility.FromJson<Config>(File.ReadAllText(path)) : null;
            }
            catch (Exception e) { Debug.Log("[recomp] touch: cannot read recomp.json: " + e.Message); return; }
            if (cfg == null || !cfg.legacyTouchControls) return;

            _buttons.Add(new Button { label = "Esc", keys = new[] { KeyCode.Escape } });
            foreach (var k in cfg.touchKeys ?? new Key[0])
            {
                var codes = new List<KeyCode>();
                foreach (var name in k.keys ?? new string[0])
                    if (TryKey(name, out var code)) codes.Add(code);
                    else Debug.Log($"[recomp] touch: unknown key '{name}' in touch_keys '{k.label}'");
                if (codes.Count > 0) _buttons.Add(new Button { label = k.label, keys = codes.ToArray() });
            }
            if (cfg.touchDpad)
            {
                _buttons.Add(new Button { label = "Pad", toggle = true });
                _buttons.Add(new Button { label = "W", dpad = true, keys = new[] { KeyCode.W, KeyCode.UpArrow }, axis = Vector2.up });
                _buttons.Add(new Button { label = "S", dpad = true, keys = new[] { KeyCode.S, KeyCode.DownArrow }, axis = Vector2.down });
                _buttons.Add(new Button { label = "A", dpad = true, keys = new[] { KeyCode.A, KeyCode.LeftArrow }, axis = Vector2.left });
                _buttons.Add(new Button { label = "D", dpad = true, keys = new[] { KeyCode.D, KeyCode.RightArrow }, axis = Vector2.right });
            }
            var go = new GameObject("Recomp.TouchControls");
            DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            _instance = go.AddComponent<TouchControls>();
            var labels = new List<string>();
            foreach (var b in _buttons) if (!b.dpad) labels.Add(b.label);
            Debug.Log("[recomp] touch: controls " + string.Join(", ", labels.ToArray()) + (cfg.touchDpad ? " (+ d-pad)" : ""));
        }

        static readonly Dictionary<string, KeyCode> Aliases = new Dictionary<string, KeyCode>(StringComparer.OrdinalIgnoreCase)
        {
            { "esc", KeyCode.Escape }, { "enter", KeyCode.Return }, { "leftCtrl", KeyCode.LeftControl },
            { "rightCtrl", KeyCode.RightControl }, { "ctrl", KeyCode.LeftControl }, { "shift", KeyCode.LeftShift },
            { "alt", KeyCode.LeftAlt }, { "leftMeta", KeyCode.LeftCommand }, { "backquote", KeyCode.BackQuote },
        };

        static bool TryKey(string name, out KeyCode code)
        {
            if (string.IsNullOrEmpty(name)) { code = KeyCode.None; return false; }
            if (Aliases.TryGetValue(name, out code)) return true;
            if (name.Length == 1 && char.IsDigit(name[0])) return Enum.TryParse("Alpha" + name, out code);
            if (name.StartsWith("digit", StringComparison.OrdinalIgnoreCase)) return Enum.TryParse("Alpha" + name.Substring(5), out code);
            return Enum.TryParse(name, true, out code) && code != KeyCode.None;
        }

        static void Layout()
        {
            if (_laidOut == Time.frameCount) return;
            _laidOut = Time.frameCount;
            var safe = Screen.safeArea;
            float top = Screen.height - safe.yMax, bottom = Screen.height - safe.yMin;
            float u = Mathf.Min(Screen.width, Screen.height) * 0.11f, m = u * 0.25f;
            float y = top + m;
            float cx = safe.xMin + m + 2f * u, cy = bottom - m - 2f * u;
            foreach (var b in _buttons)
            {
                if (b.toggle) b.rect = new Rect(safe.xMin + m, bottom - m - u * 0.8f, u * 1.2f, u * 0.8f);
                else if (b.dpad) b.rect = new Rect(cx + b.axis.x * u - u * 0.5f, cy - b.axis.y * u - u * 0.5f, u, u);
                else
                {
                    float w = Mathf.Max(u, u * 0.35f * b.label.Length);
                    b.rect = new Rect(safe.xMax - m - w, y, w, u * 0.8f);
                    y += u * 0.8f + m;
                }
            }
        }

        // Once per frame, on the first question from the game or our own Update, whichever comes first.
        internal static void Poll()
        {
            if (_instance == null || _polled == Time.frameCount) return;
            _polled = Time.frameCount;
            Layout();
            _now.Clear();
            _pressed.Clear();
            _axis = Vector2.zero;
            int count = 0;
            if (_touchOk)
            {
                try { count = Input.touchCount; }
                catch (InvalidOperationException) { _touchOk = false; Debug.Log("[recomp] touch: legacy Input is off in this game; controls disabled"); }
            }
            for (int i = 0; i < count; i++)
            {
                var t = Input.GetTouch(i);
                var p = new Vector2(t.position.x, Screen.height - t.position.y);
                Button hit = null;
                foreach (var b in _buttons)
                    if ((!b.dpad || _dpadOn) && b.rect.Contains(p)) { hit = b; break; }
                if (t.phase == TouchPhase.Began && hit != null)
                {
                    _controlFingers.Add(t.fingerId);
                    if (hit.toggle) { _dpadOn = !_dpadOn; Debug.Log("[recomp] touch: d-pad " + (_dpadOn ? "on" : "off")); }
                }
                if (t.phase == TouchPhase.Ended || t.phase == TouchPhase.Canceled) { _controlFingers.Remove(t.fingerId); continue; }
                if (hit == null || hit.toggle || !_controlFingers.Contains(t.fingerId)) continue;
                _pressed.Add(hit);
                foreach (var k in hit.keys) _now.Add(k);
                _axis += hit.axis;
            }
            _onControls = count > 0 && _controlFingers.Contains(Input.GetTouch(0).fingerId);
            foreach (var k in _now) if (!_held.Contains(k)) { _downFrame[k] = Time.frameCount; _anyDownFrame = Time.frameCount; }
            foreach (var k in _held) if (!_now.Contains(k)) _upFrame[k] = Time.frameCount;
            _held.Clear();
            foreach (var k in _now) _held.Add(k);
        }

        internal static bool Held(KeyCode k) => _held.Contains(k);
        internal static bool Down(KeyCode k) => _downFrame.TryGetValue(k, out var f) && f == Time.frameCount;
        internal static bool Up(KeyCode k) => _upFrame.TryGetValue(k, out var f) && f == Time.frameCount;
        internal static bool AnyHeld => _held.Count > 0;
        internal static bool AnyDown => _anyDownFrame == Time.frameCount;
        internal static bool OnControls => _onControls;

        internal static float Axis(string name, float real)
        {
            if (name == "Horizontal" && _axis.x != 0f) return Mathf.Clamp(_axis.x, -1f, 1f);
            if (name == "Vertical" && _axis.y != 0f) return Mathf.Clamp(_axis.y, -1f, 1f);
            return real;
        }

        void Update() => Poll();

        void OnGUI()
        {
            Layout();
            if (_style == null)
            {
                _style = new GUIStyle(GUI.skin.button) { alignment = TextAnchor.MiddleCenter };
                _style.normal.textColor = new Color(1f, 1f, 1f, 0.85f);
            }
            _style.fontSize = Mathf.Max(12, (int)(Mathf.Min(Screen.width, Screen.height) * 0.035f));
            var old = GUI.color;
            foreach (var b in _buttons)
            {
                if (b.dpad && !_dpadOn) continue;
                GUI.color = new Color(1f, 1f, 1f, _pressed.Contains(b) || (b.toggle && _dpadOn) ? 0.75f : 0.4f);
                GUI.Box(b.rect, b.label, _style);
            }
            GUI.color = old;
        }
    }
}
