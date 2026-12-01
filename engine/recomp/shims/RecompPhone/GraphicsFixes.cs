// Graphics switches for desktop games on iOS (recomp.json "shadowsSetting": a PlayerPrefs key the player
// switches in the iOS Settings app). Shaders built for the Mac sample shadows the desktop way (a screen-space
// shadow mask); iOS renders shadows the mobile way, so whatever receives shadows can come out nearly black.
// Unless the player switches shadows on, they stay off: the game may set a quality level (which resets
// QualitySettings.shadows) at any time, so this is checked every frame (a property read).
using System;
using System.IO;
using UnityEngine;

namespace Recomp
{
    public class GraphicsFixes : MonoBehaviour
    {
        [Serializable] class Config { public string shadowsSetting; }

        static string _shadowsKey;
        static bool _logged;

        public static void Install()
        {
            Config cfg = null;
            try
            {
                var path = Path.Combine(Application.streamingAssetsPath, "recomp.json");
                if (File.Exists(path)) cfg = JsonUtility.FromJson<Config>(File.ReadAllText(path));
            }
            catch (Exception e) { Debug.Log("[recomp] graphics: cannot read recomp.json: " + e.Message); }
            if (cfg == null || string.IsNullOrEmpty(cfg.shadowsSetting)) return;
            _shadowsKey = cfg.shadowsSetting;
            if (Switches.On(_shadowsKey)) { Debug.Log("[recomp] graphics: shadows on (Settings app)"); return; }
            var go = new GameObject("Recomp.GraphicsFixes");
            DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            go.AddComponent<GraphicsFixes>();
        }

        void Update()
        {
            if (QualitySettings.shadows == ShadowQuality.Disable) return;
            QualitySettings.shadows = ShadowQuality.Disable;
            if (!_logged) { _logged = true; Debug.Log("[recomp] graphics: shadows off (switch them on in the Settings app)"); }
        }
    }
}
