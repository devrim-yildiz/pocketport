// Frame-rate HUD and performance log for ports (the profile's "iphone": {"perf_hud": true}).
//
// On screen (top centre, 4-finger tap shows/hides it): fps, 1% low, average and p99 frame time over
// the last ~600 frames. In the log (Library/Logs/recomp.log, devicectl --console), every 10 s:
//   [recomp] perf: fps 58.9 avg | 1% low 41.3 | 0.1% low 30.2 | ms p50 16.7 p95 18.9 p99 24.0 max 40.1
//                  | frames 589 | hitches>33ms 2 | mem 1234 MB | battery 87% | scene <name>
// "1% low" is the average frame rate of the slowest 1% of frames (0.1% likewise), as benchmark
// tools report it. A session summary is logged when the app goes to the background.
using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Recomp
{
    public class PerfHud : MonoBehaviour
    {
        const int Window = 600;
        const float LogSeconds = 10f;
        const float HitchSeconds = 1f / 30f;

        static PerfHud _hud;
        readonly float[] _ring = new float[Window];
        int _count, _head;
        readonly List<float> _period = new List<float>(2048);
        readonly List<float> _session = new List<float>(65536);
        float _logSince, _shownSince;
        string _text = "";
        bool _visible = true;
        int _lastTouches;
        GUIStyle _style;

        public static void Install()
        {
            if (_hud != null) return;
            var go = new GameObject("Recomp.PerfHud");
            DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            _hud = go.AddComponent<PerfHud>();
            Debug.Log("[recomp] perf: HUD on (4-finger tap hides it); summary every 10 s");
        }

        void Update()
        {
            float dt = Time.unscaledDeltaTime;
            if (dt <= 0f || dt > 5f) return;   // first frame, or back from the background
            _ring[_head] = dt;
            _head = (_head + 1) % Window;
            if (_count < Window) _count++;
            _period.Add(dt);
            if (_session.Count < _session.Capacity) _session.Add(dt);

            float now = Time.realtimeSinceStartup;
            if (now - _shownSince >= 0.5f)
            {
                _shownSince = now;
                var s = Stats(_ring, _count);
                _text = string.Format(CultureInfo.InvariantCulture, "{0:0} fps  1% {1:0}  {2:0.0} ms  p99 {3:0.0} ms",
                                      s.avgFps, s.low1, s.avgMs, s.p99);
            }
            if (now - _logSince >= LogSeconds && _period.Count > 0)
            {
                _logSince = now;
                Debug.Log("[recomp] perf: " + Line(_period.ToArray(), _period.Count));
                _period.Clear();
            }
            ToggleOnFourFingers();
        }

        void ToggleOnFourFingers()
        {
            int touches;
            try { touches = Input.touchCount; } catch (InvalidOperationException) { return; }  // Input System only
            if (touches == 4 && _lastTouches < 4) _visible = !_visible;
            _lastTouches = touches;
        }

        void OnApplicationPause(bool paused)
        {
            if (!paused || _session.Count == 0) return;
            Debug.Log("[recomp] perf session: " + Line(_session.ToArray(), _session.Count));
        }

        void OnGUI()
        {
            if (!_visible || _text.Length == 0) return;
            if (_style == null)
            {
                _style = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.MiddleLeft };
                _style.normal.textColor = Color.white;
            }
            _style.fontSize = Mathf.Max(11, (int)(Mathf.Min(Screen.width, Screen.height) * 0.026f));
            var safe = Screen.safeArea;
            var size = _style.CalcSize(new GUIContent(_text));
            float w = size.x + 16, h = size.y + 4, top = Screen.height - safe.yMax;
            // Top centre: clear of the rounded corners, the Dynamic Island (sideways) and the game's own corner UI.
            GUI.Box(new Rect(safe.center.x - w * 0.5f, top + 6, w, h), _text, _style);
        }

        struct S { public float avgFps, low1, low01, avgMs, p50, p95, p99, max; public int hitches; }

        static S Stats(IList<float> src, int n)
        {
            var a = new float[n];
            for (int i = 0; i < n; i++) a[i] = src[i];
            Array.Sort(a);   // ascending frame time: the slowest frames are last
            double sum = 0;
            int hitches = 0;
            for (int i = 0; i < n; i++) { sum += a[i]; if (a[i] > HitchSeconds) hitches++; }
            return new S
            {
                avgFps = (float)(n / sum),
                low1 = LowFps(a, 0.01f),
                low01 = LowFps(a, 0.001f),
                avgMs = (float)(sum / n * 1000.0),
                p50 = a[(int)((n - 1) * 0.50f)] * 1000f,
                p95 = a[(int)((n - 1) * 0.95f)] * 1000f,
                p99 = a[(int)((n - 1) * 0.99f)] * 1000f,
                max = a[n - 1] * 1000f,
                hitches = hitches,
            };
        }

        // Average frame rate of the slowest share of frames (at least one frame).
        static float LowFps(float[] sorted, float share)
        {
            int k = Math.Max(1, (int)(sorted.Length * share));
            double sum = 0;
            for (int i = sorted.Length - k; i < sorted.Length; i++) sum += sorted[i];
            return (float)(k / sum);
        }

        static string Line(IList<float> frames, int n)
        {
            var s = Stats(frames, n);
            long mem = UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong() / (1024 * 1024);
            float battery = SystemInfo.batteryLevel;
            return string.Format(CultureInfo.InvariantCulture,
                "fps {0:0.0} avg | 1% low {1:0.0} | 0.1% low {2:0.0} | ms p50 {3:0.0} p95 {4:0.0} p99 {5:0.0} max {6:0.0} | " +
                "frames {7} | hitches>33ms {8} | mem {9} MB | battery {10} | target {11} | scene {12}",
                s.avgFps, s.low1, s.low01, s.p50, s.p95, s.p99, s.max, n, s.hitches, mem,
                battery < 0 ? "?" : ((int)(battery * 100)).ToString(CultureInfo.InvariantCulture) + "%",
                Application.targetFrameRate, SceneManager.GetActiveScene().name);
        }
    }
}
