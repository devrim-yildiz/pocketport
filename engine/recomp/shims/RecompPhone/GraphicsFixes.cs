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
            _enforce = !Switches.On(_shadowsKey);
            Debug.Log("[recomp] graphics: shadows " + (_enforce ? "off" : "on") + " (Settings app); " + Caps());
            var go = new GameObject("Recomp.GraphicsFixes");
            DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            go.AddComponent<GraphicsFixes>();
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += (scene, mode) => LogScene(scene.name);
        }

        static bool _enforce;

        // What decides how shadows render on this device, for comparing with the game on a Mac.
        static string Caps()
        {
            var t = UnityEngine.Rendering.GraphicsSettings.renderPipelineAsset == null ? "built-in" : "SRP";
            return $"pipeline {t}, device {SystemInfo.graphicsDeviceType} {SystemInfo.graphicsDeviceName}, " +
                   $"supportsShadows {SystemInfo.supportsShadows}, rawShadowDepth {SystemInfo.supportsRawShadowDepthSampling}, " +
                   $"shadowmap16 {SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.Shadowmap)}, " +
                   $"depth {SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.Depth)}, colour space {QualitySettings.activeColorSpace}";
        }

        static void LogScene(string name)
        {
            var lights = UnityEngine.Object.FindObjectsOfType<Light>();
            var parts = new System.Collections.Generic.List<string>();
            foreach (var l in lights)
                if (l.enabled && l.gameObject.activeInHierarchy && parts.Count < 12)
                    parts.Add($"{l.name}:{l.type}/{l.bakingOutput.lightmapBakeType}/shadows {l.shadows}/i {l.intensity:0.##}/r {l.range:0.#}/{l.renderMode}");
            var cam = Camera.main;
            Debug.Log($"[recomp] graphics: scene {name}: quality {QualitySettings.GetQualityLevel()} shadows {QualitySettings.shadows} " +
                      $"res {QualitySettings.shadowResolution} proj {QualitySettings.shadowProjection} dist {QualitySettings.shadowDistance} " +
                      $"cascades {QualitySettings.shadowCascades} pixelLights {QualitySettings.pixelLightCount}; " +
                      $"camera {(cam ? cam.actualRenderingPath.ToString() + " hdr " + cam.allowHDR : "none")}; " +
                      $"{lights.Length} lights: {string.Join(", ", parts.ToArray())}");
        }

        void Update()
        {
            if (!_enforce) return;
            if (QualitySettings.shadows == ShadowQuality.Disable) return;
            QualitySettings.shadows = ShadowQuality.Disable;
            if (!_logged) { _logged = true; Debug.Log("[recomp] graphics: shadows off (switch them on in the Settings app)"); }
        }
    }
}
