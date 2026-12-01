// Batchmode entry point for the shell project: configures iOS player settings
// and builds an Xcode project whose IL2CPP output covers the game's assemblies.
// Invoked by recomp/unity_ios.py with -executeMethod Recomp.Build.Run.
using System;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.iOS.Xcode;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Recomp
{
    public static class Build
    {
        const string ScenePath = "Assets/RecompShell.unity";

        static string Arg(string name, string fallback = null)
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == name) return args[i + 1];
            if (fallback == null) throw new ArgumentException("missing " + name);
            return fallback;
        }

        static int exitCode = 0;

        // Windowed Unity runs -executeMethod from inside its launch notification; a build
        // started there deadlocks on the first repaint. So in a window, wait until launch
        // has finished, build, then quit by hand. Batchmode builds right away (-quit).
        public static void Run()
        {
            if (Application.isBatchMode) { RunNow(); return; }
            int ticks = 0;
            EditorApplication.CallbackFunction step = null;
            step = () =>
            {
                if (++ticks < 30) return;
                EditorApplication.update -= step;
                try { RunNow(); }
                catch (Exception e) { Debug.LogError("[recomp] " + e); exitCode = 1; }
                EditorApplication.Exit(exitCode);
            };
            EditorApplication.update += step;
        }

        static void RunNow()
        {
            var output = Arg("-recompOut");
            var ios = NamedBuildTarget.iOS;

            PlayerSettings.productName = Arg("-recompProduct");
            // iOS accepts only digits and dots, starting and ending with a digit ("1.09.01m" -> "1.09.01").
            var ver = Regex.Replace(Arg("-recompVersion", "1.0"), "[^0-9.]", "").Trim('.');
            if (ver.Length == 0 || ver.Length > 18) ver = "1.0";
            PlayerSettings.bundleVersion = ver;
            PlayerSettings.iOS.buildNumber = "1";
            PlayerSettings.SetApplicationIdentifier(ios, Arg("-recompBundleId"));
            PlayerSettings.iOS.appleDeveloperTeamID = Arg("-recompTeam");
            PlayerSettings.iOS.appleEnableAutomaticSigning = true;

            PlayerSettings.SetScriptingBackend(ios, ScriptingImplementation.IL2CPP);
            PlayerSettings.SetApiCompatibilityLevel(ios, ApiCompatibilityLevel.NET_Unity_4_8);
            PlayerSettings.SetManagedStrippingLevel(ios, ManagedStrippingLevel.Minimal);
            PlayerSettings.SetIl2CppCompilerConfiguration(ios, Il2CppCompilerConfiguration.Release);
#if UNITY_2022_2_OR_NEWER
            PlayerSettings.SetIl2CppCodeGeneration(ios, Il2CppCodeGeneration.OptimizeSize);
#else
            // Unity 2021.2-2022.1: the same switch lives on EditorUserBuildSettings. "Faster (smaller)
            // builds" turns on IL2CPP's full generic sharing, so generic types the game first creates at
            // run time (Odin Serializer's MakeGenericType formatters, e.g. for Vector2) still have code.
            // Set by reflection: the enum's namespace moved between versions.
            var codeGen = typeof(EditorUserBuildSettings).GetProperty("il2CppCodeGeneration");
            if (codeGen != null)
            {
                codeGen.SetValue(null, Enum.Parse(codeGen.PropertyType, "OptimizeSize"));
                Debug.Log("[recomp] IL2CPP code generation: OptimizeSize (full generic sharing)");
            }
            else
                Debug.LogWarning("[recomp] this Unity has no il2CppCodeGeneration setting; run-time generics may be missing");
#endif
            // The game's scenes use engine classes the empty shell scene does not,
            // so every native engine module must stay in the player.
            PlayerSettings.stripEngineCode = false;

            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.iOS, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.iOS, new[] { UnityEngine.Rendering.GraphicsDeviceType.Metal });
            // The game's own colour space: its shaders, materials and lighting were authored for it, and
            // the engine's built-in shaders and resources come from this shell. A mismatch (a Gamma game
            // in a Linear shell) renders the whole game far too dark.
            PlayerSettings.colorSpace = Arg("-recompColorSpace", "linear") == "gamma" ? ColorSpace.Gamma : ColorSpace.Linear;
            Debug.Log("[recomp] colour space: " + PlayerSettings.colorSpace);

            PlayerSettings.iOS.targetDevice = iOSTargetDevice.iPhoneAndiPad;
            PlayerSettings.iOS.targetOSVersionString = "17.0";
            PlayerSettings.iOS.requiresFullScreen = true;
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.AutoRotation;
            PlayerSettings.allowedAutorotateToLandscapeLeft = true;
            PlayerSettings.allowedAutorotateToLandscapeRight = true;
            // Portrait is per game, on iPhones only (the profile's "iphone": {"portrait": true}):
            // PostProcess keeps the iPad to the two landscapes, and Recomp.Phone turns it off at
            // runtime everywhere else. Never upside down.
            PlayerSettings.allowedAutorotateToPortrait = Arg("-recompPortrait", "0") == "1";
            PlayerSettings.allowedAutorotateToPortraitUpsideDown = false;

            EditorUserBuildSettings.iOSXcodeBuildConfig = XcodeBuildConfig.Release;

            if (!File.Exists(ScenePath))
            {
                var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                EditorSceneManager.SaveScene(scene, ScenePath);
            }

            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = output,
                target = BuildTarget.iOS,
                targetGroup = BuildTargetGroup.iOS,
                options = BuildOptions.None,
            });
            Debug.Log($"[recomp] build result: {report.summary.result}, {report.summary.totalErrors} errors");
            if (report.summary.result != BuildResult.Succeeded)
            {
                exitCode = 1;
                if (Application.isBatchMode) EditorApplication.Exit(1);
                return;
            }
            PostProcess(output);
        }

        // Entitlements for memory-hungry desktop games; Xcode's automatic signing
        // enables the matching App ID capabilities.
        const string Entitlements = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<!DOCTYPE plist PUBLIC ""-//Apple//DTD PLIST 1.0//EN"" ""http://www.apple.com/DTDs/PropertyList-1.0.dtd"">
<plist version=""1.0"">
<dict>
    <key>com.apple.developer.kernel.increased-memory-limit</key>
    <true/>
    <key>com.apple.developer.kernel.extended-virtual-addressing</key>
    <true/>
</dict>
</plist>
";

        static void PostProcess(string xcodeDir)
        {
            // The game's user folder (saves, mods) lives in Documents: show it in the Files app.
            var plistPath = Path.Combine(xcodeDir, "Info.plist");
            var plist = new PlistDocument();
            plist.ReadFromFile(plistPath);
            plist.root.SetBoolean("UIFileSharingEnabled", true);
            plist.root.SetBoolean("LSSupportsOpeningDocumentsInPlace", true);
            // Joining a server or a host on the same network (by IP, or a crossplay peer the
            // game reaches directly) asks for local network access, which needs a reason.
            plist.root.SetString("NSLocalNetworkUsageDescription", "Lets you join and host multiplayer games on your local network.");
            // The iPad stays landscape whatever the player settings or the runtime ask.
            var ipad = plist.root.CreateArray("UISupportedInterfaceOrientations~ipad");
            ipad.AddString("UIInterfaceOrientationLandscapeLeft");
            ipad.AddString("UIInterfaceOrientationLandscapeRight");
            plist.WriteToFile(plistPath);

            // Swipes from the screen edges (home, Control Center) take a second swipe while the game
            // runs, and the home indicator fades out, so taps near the bottom edge reach the game (as
            // the Unreal route's RecompInput.m). The player settings that hold these come from the
            // game's own data after inject, so the trampoline answers for them. The whole method body
            // is replaced: Unity 6000.0 asks per edge, 6000.5 once for all edges.
            var controller = Path.Combine(xcodeDir, "Classes/UI/UnityViewControllerBase+iOS.mm");
            // Older Unity versions lay this out differently: the edge-gesture tweak is optional.
            var source = File.Exists(controller) ? File.ReadAllText(controller) : null;
            if (source == null) Debug.LogWarning("[recomp] no UnityViewControllerBase+iOS.mm; skipping the edge-gesture tweak");
            if (source != null)
            foreach (var (method, body) in new[] {
                ("- (UIRectEdge)preferredScreenEdgesDeferringSystemGestures", "return UIRectEdgeAll;"),
                ("- (BOOL)prefersHomeIndicatorAutoHidden", "return YES;") })
            {
                var found = Regex.Match(source, Regex.Escape(method) + @"\s*\{.*?\n\}", RegexOptions.Singleline);
                if (!found.Success)
                {
                    Debug.LogWarning("[recomp] UnityViewControllerBase+iOS.mm has no: " + method + " (skipped)");
                    continue;
                }
                source = source.Remove(found.Index, found.Length).Insert(found.Index, method + "\n{\n    " + body + "\n}");
            }
            if (source != null) File.WriteAllText(controller, source);

            var projPath = PBXProject.GetPBXProjectPath(xcodeDir);
            var proj = new PBXProject();
            proj.ReadFromFile(projPath);
            var target = proj.GetUnityMainTargetGuid();
            const string entitlements = "Unity-iPhone/recomp.entitlements";
            File.WriteAllText(Path.Combine(xcodeDir, entitlements), Entitlements);
            proj.AddFile(entitlements, entitlements);
            proj.SetBuildProperty(target, "CODE_SIGN_ENTITLEMENTS", entitlements);

            // The profile's switches for the iOS Settings app (Pocketport writes the bundle).
            var settings = Arg("-recompSettingsBundle", "");
            if (settings.Length > 0 && Directory.Exists(settings))
            {
                var dest = Path.Combine(xcodeDir, "Settings.bundle");
                if (Directory.Exists(dest)) Directory.Delete(dest, true);
                Directory.CreateDirectory(dest);
                foreach (var file in Directory.GetFiles(settings))
                    File.Copy(file, Path.Combine(dest, Path.GetFileName(file)));
                var guid = proj.AddFolderReference(dest, "Settings.bundle");
                proj.AddFileToBuild(target, guid);
                Debug.Log("[recomp] Settings.bundle added");
            }
            proj.WriteToFile(projPath);
        }
    }
}
