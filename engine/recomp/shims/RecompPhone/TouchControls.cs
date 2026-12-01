// Touch controls for desktop games on legacy Unity Input (recomp.json "legacyTouchControls"). The game sees
// them through VirtualInput (its UnityEngine.Input calls redirected by asmtool), Rewired included.
//
//   1 finger      the mouse: the cursor moves to the finger first and the click follows two frames later,
//                 so games that pick what is under the cursor (hover) before a click see it first
//   3-finger tap  Esc (pause menu)                         ("touchEscGesture", "touchEscFingers")
//   2-finger swipe up / down   the profile's look keys    ("touchLookUp" / "touchLookDown", e.g. W / S)
//   joystick      bottom left, only in the scenes the profile lists ("touchStickScenes"): W/A/S/D + arrows +
//                 the Horizontal/Vertical axes
// No buttons on screen. Sizes follow the screen's short side and safe area (any iPhone, iPad, foldable).
// Log lines: "[recomp] touch: ...".
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Recomp
{
    public class TouchControls : MonoBehaviour
    {
        [Serializable]
        class Config
        {
            public bool legacyTouchControls;
            public bool touchEscGesture = true;
            public int touchEscFingers = 3;
            public string touchLookUp, touchLookDown;
            public string[] touchStickScenes;
        }

        const int ClickDelayFrames = 2;
        const float TapSeconds = 0.35f;
        const int PressFrames = 4;           // a gesture's key stays down this many frames

        static TouchControls _instance;
        static Config _cfg;
        static KeyCode _lookUp, _lookDown;
        static readonly HashSet<string> _stickScenes = new HashSet<string>();
        static bool _stickScene, _touchOk = true;

        // keys
        static readonly HashSet<KeyCode> _held = new HashSet<KeyCode>(), _now = new HashSet<KeyCode>();
        static readonly Dictionary<KeyCode, int> _downFrame = new Dictionary<KeyCode, int>(), _upFrame = new Dictionary<KeyCode, int>();
        static readonly Dictionary<KeyCode, int> _pulseUntil = new Dictionary<KeyCode, int>();
        static int _anyDownFrame = -1, _polled = -1;
        static Vector2 _axis;

        // mouse (button 0), synthesized from the primary finger
        static int _mouseFinger = -1, _mouseBegin, _mouseDownFrame = -1, _mouseUpFrame = -1, _lastTouchFrame = -100;
        static bool _mouseHeld, _mouseDownSent, _mouseUpPending;

        // two-finger gesture
        static bool _gesture;
        static int _gestureMax;
        static float _gestureStart;
        static Vector2 _gestureFrom;
        static bool _gestureFired;

        // joystick
        static int _stickFinger = -1;
        static Vector2 _stickCenter, _stickKnob;
        static Texture2D _ring, _dot;

        public static void Install()
        {
            if (_instance != null) return;
            try
            {
                var path = Path.Combine(Application.streamingAssetsPath, "recomp.json");
                _cfg = File.Exists(path) ? JsonUtility.FromJson<Config>(File.ReadAllText(path)) : null;
            }
            catch (Exception e) { Debug.Log("[recomp] touch: cannot read recomp.json: " + e.Message); return; }
            if (_cfg == null || !_cfg.legacyTouchControls) return;
            TryKey(_cfg.touchLookUp, out _lookUp);
            TryKey(_cfg.touchLookDown, out _lookDown);
            foreach (var s in _cfg.touchStickScenes ?? new string[0]) _stickScenes.Add(s);
            SceneManager.activeSceneChanged += (a, b) => _stickScene = _stickScenes.Contains(b.name);
            _stickScene = _stickScenes.Contains(SceneManager.GetActiveScene().name);
            var go = new GameObject("Recomp.TouchControls");
            DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            _instance = go.AddComponent<TouchControls>();
            Debug.Log($"[recomp] touch: 1 finger = mouse (click {ClickDelayFrames} frames after the cursor moves), " +
                      $"{_cfg.touchEscFingers}-finger tap = {(_cfg.touchEscGesture ? "Esc" : "-")}, 2-finger swipe up/down = {_lookUp}/{_lookDown}, " +
                      $"joystick in {_stickScenes.Count} scene(s)");
        }

        static bool TryKey(string name, out KeyCode code)
        {
            code = KeyCode.None;
            if (string.IsNullOrEmpty(name)) return false;
            if (name.Length == 1 && char.IsDigit(name[0])) return Enum.TryParse("Alpha" + name, out code);
            if (string.Equals(name, "esc", StringComparison.OrdinalIgnoreCase)) { code = KeyCode.Escape; return true; }
            return Enum.TryParse(name, true, out code) && code != KeyCode.None;
        }

        static float Unit => Mathf.Min(Screen.width, Screen.height);

        static Vector2 StickHome()
        {
            var safe = Screen.safeArea;
            float r = Unit * 0.14f;
            return new Vector2(safe.xMin + r * 1.35f, safe.yMin + r * 1.35f);   // screen coordinates (bottom-left origin)
        }

        static void Pulse(KeyCode k)
        {
            if (k == KeyCode.None) return;
            _pulseUntil[k] = Time.frameCount + PressFrames;
        }

        // Once per frame, on the first question from the game or our own Update.
        internal static void Poll()
        {
            if (_instance == null || _polled == Time.frameCount) return;
            int frame = _polled = Time.frameCount;
            _now.Clear();
            _axis = Vector2.zero;
            int count = 0;
            if (_touchOk)
            {
                try { count = Input.touchCount; }
                catch (InvalidOperationException) { _touchOk = false; Debug.Log("[recomp] touch: legacy Input is off; touch controls disabled"); }
            }
            if (count > 0) _lastTouchFrame = frame;

            bool stickShown = _stickScene;
            float r = Unit * 0.14f;
            int fingersForGestures = 0;
            for (int i = 0; i < count; i++)
            {
                var t = Input.GetTouch(i);
                if (t.phase == TouchPhase.Began && stickShown && _stickFinger < 0 && Vector2.Distance(t.position, StickHome()) < r * 1.3f)
                {
                    _stickFinger = t.fingerId;
                    _stickCenter = StickHome();
                }
                if (t.fingerId == _stickFinger)
                {
                    if (t.phase == TouchPhase.Ended || t.phase == TouchPhase.Canceled) { _stickFinger = -1; _stickKnob = Vector2.zero; continue; }
                    var v = Vector2.ClampMagnitude((t.position - _stickCenter) / r, 1f);
                    _stickKnob = v;
                    if (v.magnitude > 0.25f)
                    {
                        _axis = v;
                        if (v.x > 0.4f) { _now.Add(KeyCode.D); _now.Add(KeyCode.RightArrow); }
                        if (v.x < -0.4f) { _now.Add(KeyCode.A); _now.Add(KeyCode.LeftArrow); }
                        if (v.y > 0.4f) { _now.Add(KeyCode.W); _now.Add(KeyCode.UpArrow); }
                        if (v.y < -0.4f) { _now.Add(KeyCode.S); _now.Add(KeyCode.DownArrow); }
                    }
                    continue;
                }
                if (t.phase != TouchPhase.Ended && t.phase != TouchPhase.Canceled) fingersForGestures++;
            }
            if (!stickShown && _stickFinger >= 0) { _stickFinger = -1; _stickKnob = Vector2.zero; }

            UpdateGesture(count, fingersForGestures);
            UpdateMouse(count, frame);

            foreach (var kv in _pulseUntil) if (kv.Value > frame) _now.Add(kv.Key);
            foreach (var k in _now) if (!_held.Contains(k)) { _downFrame[k] = frame; _anyDownFrame = frame; }
            foreach (var k in _held) if (!_now.Contains(k)) _upFrame[k] = frame;
            _held.Clear();
            foreach (var k in _now) _held.Add(k);
        }

        static Vector2 Centroid(int count)
        {
            Vector2 sum = Vector2.zero;
            int n = 0;
            for (int i = 0; i < count; i++)
            {
                var t = Input.GetTouch(i);
                if (t.fingerId == _stickFinger || t.phase == TouchPhase.Ended || t.phase == TouchPhase.Canceled) continue;
                sum += t.position;
                n++;
            }
            return n > 0 ? sum / n : Vector2.zero;
        }

        static void UpdateGesture(int count, int fingers)
        {
            if (!_gesture && fingers >= 2)
            {
                _gesture = true;
                _gestureFired = false;
                _gestureMax = fingers;
                _gestureStart = Time.unscaledTime;
                _gestureFrom = Centroid(count);
                CancelClick();
            }
            if (!_gesture) return;
            _gestureMax = Mathf.Max(_gestureMax, fingers);
            if (fingers >= 2 && _gestureMax == 2 && !_gestureFired)
            {
                float dy = Centroid(count).y - _gestureFrom.y;
                if (Mathf.Abs(dy) > Unit * 0.08f)
                {
                    _gestureFired = true;
                    var key = dy > 0 ? _lookUp : _lookDown;
                    Pulse(key);
                    Debug.Log($"[recomp] touch: 2-finger swipe {(dy > 0 ? "up" : "down")} -> {key}");
                }
            }
            if (fingers == 0)
            {
                if (!_gestureFired && _gestureMax == _cfg.touchEscFingers && _cfg.touchEscGesture && Time.unscaledTime - _gestureStart < TapSeconds)
                {
                    Pulse(KeyCode.Escape);
                    Debug.Log($"[recomp] touch: {_gestureMax}-finger tap -> Escape");
                }
                _gesture = false;
            }
        }

        static void CancelClick()
        {
            if (_mouseHeld) { _mouseHeld = false; _mouseUpFrame = Time.frameCount; }
            _mouseFinger = -1;
            _mouseDownSent = false;
            _mouseUpPending = false;
        }

        static void UpdateMouse(int count, int frame)
        {
            if (_mouseUpPending && frame > _mouseDownFrame) { _mouseUpPending = false; _mouseHeld = false; _mouseUpFrame = frame; }
            if (_gesture) return;
            Touch? primary = null;
            for (int i = 0; i < count; i++)
            {
                var t = Input.GetTouch(i);
                if (t.fingerId == _stickFinger) continue;
                if (_mouseFinger < 0 && t.phase == TouchPhase.Began)
                {
                    _mouseFinger = t.fingerId;
                    _mouseBegin = frame;
                    _mouseDownSent = false;
                }
                if (t.fingerId == _mouseFinger) { primary = t; break; }
            }
            if (primary == null) { if (_mouseFinger >= 0) CancelClick(); return; }
            var p = primary.Value;
            bool ending = p.phase == TouchPhase.Ended || p.phase == TouchPhase.Canceled;
            if (!_mouseDownSent && (frame - _mouseBegin >= ClickDelayFrames || ending))
            {
                _mouseDownSent = true;
                _mouseHeld = true;
                _mouseDownFrame = frame;
                if (ending) { _mouseUpPending = true; _mouseFinger = -1; return; }   // a quick tap: up next frame
            }
            if (ending)
            {
                if (_mouseHeld) { _mouseHeld = false; _mouseUpFrame = frame; }
                _mouseFinger = -1;
            }
        }

        internal static bool Held(KeyCode k) => _held.Contains(k);
        internal static bool Down(KeyCode k) => _downFrame.TryGetValue(k, out var f) && f == Time.frameCount;
        internal static bool Up(KeyCode k) => _upFrame.TryGetValue(k, out var f) && f == Time.frameCount;
        internal static bool AnyHeld => _held.Count > 0;
        internal static bool AnyDown => _anyDownFrame == Time.frameCount;
        internal static bool Active => _instance != null && _touchOk;
        // A real mouse or trackpad still counts when no finger has touched the screen lately.
        internal static bool UseRealMouse => !Active || Time.frameCount - _lastTouchFrame > 2;

        internal static bool MouseHeld => _mouseHeld;
        internal static bool MouseDown => _mouseDownFrame == Time.frameCount;
        internal static bool MouseUp => _mouseUpFrame == Time.frameCount;

        internal static float Axis(string name, float real)
        {
            if (name == "Horizontal" && _axis.x != 0f) return _axis.x;
            if (name == "Vertical" && _axis.y != 0f) return _axis.y;
            return real;
        }

        void Update() => Poll();

        static Texture2D Circle(int size, bool ring)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear };
            float c = (size - 1) * 0.5f, outer = c, inner = ring ? c - size * 0.06f : -1f;
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float d = Mathf.Sqrt((x - c) * (x - c) + (y - c) * (y - c));
                    float a = Mathf.Clamp01(outer - d) * (ring ? Mathf.Clamp01(d - inner) : 1f);
                    px[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255));
                }
            tex.SetPixels32(px);
            tex.Apply();
            return tex;
        }

        void OnGUI()
        {
            if (!_stickScene || Event.current.type != EventType.Repaint) return;
            if (_ring == null) { _ring = Circle(128, true); _dot = Circle(64, false); }
            float r = Unit * 0.14f;
            var home = StickHome();
            var center = new Vector2(home.x, Screen.height - home.y);   // GUI coordinates
            var old = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, _stickFinger >= 0 ? 0.35f : 0.18f);
            GUI.DrawTexture(new Rect(center.x - r, center.y - r, 2 * r, 2 * r), _ring);
            var knob = center + new Vector2(_stickKnob.x, -_stickKnob.y) * r * 0.6f;
            float k = r * 0.42f;
            GUI.color = new Color(1f, 1f, 1f, _stickFinger >= 0 ? 0.45f : 0.22f);
            GUI.DrawTexture(new Rect(knob.x - k, knob.y - k, 2 * k, 2 * k), _dot);
            GUI.color = old;
        }
    }
}
