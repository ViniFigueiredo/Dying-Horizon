using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace DyingHorizon.Editor.WebGL
{
    public static class WebOptimizer
    {
        public const string MultiplayerScenePath = "Assets/Scenes/MultiplayerScene.unity";
        public const string SampleScenePath = "Assets/Scenes/SampleScene.unity";
        public const string DefaultBuildOutputDir = "Build/WebGL";
        public const string PwaTemplateName = "PROJECT:DyingHorizonPWA";
        public const string ThinClientDefine = "DH_WEBGL_THIN_CLIENT";

        private static readonly string[] UnusedAlwaysIncludedShaders =
        {
            "Legacy Shaders/Diffuse",
            "Hidden/CubeBlur",
            "Hidden/CubeCopy",
            "Hidden/CubeBlend"
        };

        [MenuItem("DyingHorizon/WebGL/Apply Aggressive PWA Settings")]
        public static void ApplyAggressivePwaSettings()
        {
            NamedBuildTarget target = NamedBuildTarget.WebGL;

            PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Brotli;
            PlayerSettings.WebGL.decompressionFallback = false;
            PlayerSettings.WebGL.nameFilesAsHashes = true;
            // Disabled so sw.js handles Cache Storage directly without duplicating data in IndexedDB on mobile Safari.
            PlayerSettings.WebGL.dataCaching = false;
            PlayerSettings.WebGL.debugSymbolMode = WebGLDebugSymbolMode.Off;
            PlayerSettings.WebGL.template = PwaTemplateName;

            PlayerSettings.stripEngineCode = true;
            PlayerSettings.stripUnusedMeshComponents = true;
            PlayerSettings.SetManagedStrippingLevel(target, ManagedStrippingLevel.High);
            PlayerSettings.SetIl2CppCodeGeneration(target, Il2CppCodeGeneration.OptimizeSize);
            PlayerSettings.SetApiCompatibilityLevel(target, ApiCompatibilityLevel.NET_Standard_2_0);
            PlayerSettings.WebGL.wasm2023 = true;
            PlayerSettings.WebGL.wasmArithmeticExceptions = WebGLWasmArithmeticExceptions.Ignore;
            // Keeps native WASM try/catch active for WebSocket reconnect error handling while keeping output compact.
            PlayerSettings.WebGL.exceptionSupport = WebGLExceptionSupport.ExplicitlyThrownExceptionsOnly;
            UnityEditor.WebGL.UserBuildSettings.codeOptimization =
                UnityEditor.WebGL.WasmCodeOptimization.DiskSizeLTO;

            EnsureScriptingDefine(target, ThinClientDefine);

            // 64 MB initial avoids early heap-growth stalls on iOS Safari; 512 MB cap avoids mobile OOM.
            PlayerSettings.WebGL.initialMemorySize = 64;
            PlayerSettings.WebGL.memoryGrowthMode = WebGLMemoryGrowthMode.Geometric;
            PlayerSettings.WebGL.maximumMemorySize = 512;
            PlayerSettings.WebGL.powerPreference = WebGLPowerPreference.LowPower;
            PlayerSettings.runInBackground = true;

            ConfigureBuildScenes();
            int removedAlwaysShaders = ConfigureGraphicsShaderStripping();
            ConfigureWebGlQualitySettings();
            AssetDatabase.SaveAssets();

            string summary = BuildReadbackSummary(target, removedAlwaysShaders);
            Debug.Log("[WebOptimizer] WebGL PWA settings applied:\n" + summary);
        }

        [MenuItem("DyingHorizon/WebGL/Build Fast Dev PWA (Quick Local Test)")]
        public static string BuildFastDevPwa()
        {
            ApplyAggressivePwaSettings();
            // Fast local iteration overrides: skip DiskSizeLTO & slow Brotli max-compression (~60s build).
            PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Gzip;
            PlayerSettings.SetIl2CppCodeGeneration(NamedBuildTarget.WebGL, Il2CppCodeGeneration.OptimizeSpeed);
            UnityEditor.WebGL.UserBuildSettings.codeOptimization =
                UnityEditor.WebGL.WasmCodeOptimization.BuildTimes;
            AssetDatabase.SaveAssets();

            return BuildPwaInternal(DefaultBuildOutputDir, UnityEditor.WebGL.WasmCodeOptimization.BuildTimes);
        }

        public static void SetupAndBuildPwaBatch()
        {
            SetupMultiplayerScene.SetupScene(true);
            BuildOptimizedPwa();
        }

        [MenuItem("DyingHorizon/WebGL/Build Optimized PWA")]
        public static string BuildOptimizedPwa()
        {
            ApplyAggressivePwaSettings();
            return BuildPwaInternal(DefaultBuildOutputDir, UnityEditor.WebGL.WasmCodeOptimization.DiskSizeLTO);
        }

        private static string BuildPwaInternal(string outputDir, UnityEditor.WebGL.WasmCodeOptimization codeOpt)
        {
            string templateDir = Path.Combine("Assets", "WebGLTemplates", "DyingHorizonPWA");
            if (!Directory.Exists(templateDir))
            {
                string msg = $"[WebOptimizer] Missing WebGL template at '{templateDir}'. Aborting build so Default template is not used.";
                Debug.LogError(msg);
                throw new DirectoryNotFoundException(msg);
            }

            if (!File.Exists(MultiplayerScenePath))
            {
                string msg = $"[WebOptimizer] Missing required scene '{MultiplayerScenePath}'.";
                Debug.LogError(msg);
                throw new FileNotFoundException(msg);
            }

            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.WebGL)
            {
                Debug.Log("[WebOptimizer] Switching active build target to WebGL...");
                bool switched = EditorUserBuildSettings.SwitchActiveBuildTarget(
                    BuildTargetGroup.WebGL,
                    BuildTarget.WebGL);
                if (!switched)
                {
                    throw new InvalidOperationException("Failed to switch active build target to WebGL.");
                }
            }

            // Re-apply requested codeOptimization after any target switch so Library/EditorUserBuildSettings.asset stays set.
            UnityEditor.WebGL.UserBuildSettings.codeOptimization = codeOpt;

            Directory.CreateDirectory(outputDir);

            BuildPlayerOptions buildOptions = new BuildPlayerOptions
            {
                scenes = new[] { MultiplayerScenePath },
                locationPathName = DefaultBuildOutputDir,
                target = BuildTarget.WebGL,
                options = BuildOptions.None
            };

            Debug.Log($"[WebOptimizer] Starting WebGL Release PWA build -> {DefaultBuildOutputDir} ...");
            BuildReport report = BuildPipeline.BuildPlayer(buildOptions);
            BuildSummary summary = report.summary;

            if (summary.result != BuildResult.Succeeded)
            {
                string failMsg = $"[WebOptimizer] WebGL PWA build FAILED: result={summary.result}, errors={summary.totalErrors}, warnings={summary.totalWarnings}";
                Debug.LogError(failMsg);
                throw new InvalidOperationException(failMsg);
            }

            string breakdown = FormatBuildSizeReport(DefaultBuildOutputDir, summary);
            Debug.Log(breakdown);
            return breakdown;
        }

        private static void EnsureScriptingDefine(NamedBuildTarget target, string symbol)
        {
            string existing = PlayerSettings.GetScriptingDefineSymbols(target) ?? string.Empty;
            List<string> symbols = existing
                .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => !string.IsNullOrEmpty(s))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (!symbols.Contains(symbol, StringComparer.Ordinal))
            {
                symbols.Add(symbol);
                PlayerSettings.SetScriptingDefineSymbols(target, string.Join(";", symbols));
            }
        }

        private static void ConfigureBuildScenes()
        {
            List<EditorBuildSettingsScene> updated = new List<EditorBuildSettingsScene>();
            if (File.Exists(MultiplayerScenePath))
            {
                updated.Add(new EditorBuildSettingsScene(MultiplayerScenePath, true));
            }

            if (File.Exists(SampleScenePath))
            {
                updated.Add(new EditorBuildSettingsScene(SampleScenePath, false));
            }

            // Preserve any other existing scenes as disabled so only MultiplayerScene ships in WebGL.
            foreach (EditorBuildSettingsScene existing in EditorBuildSettings.scenes)
            {
                if (existing == null || string.IsNullOrEmpty(existing.path))
                {
                    continue;
                }

                if (string.Equals(existing.path, MultiplayerScenePath, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(existing.path, SampleScenePath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                updated.Add(new EditorBuildSettingsScene(existing.path, false));
            }

            EditorBuildSettings.scenes = updated.ToArray();
        }

        private static int ConfigureGraphicsShaderStripping()
        {
            UnityEngine.Object[] assets = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/GraphicsSettings.asset");
            if (assets == null || assets.Length == 0)
            {
                Debug.LogWarning("[WebOptimizer] Could not load ProjectSettings/GraphicsSettings.asset.");
                return 0;
            }

            SerializedObject so = new SerializedObject(assets[0]);
            SetEnumProperty(so, "m_LightmapStripping", 0, "Automatic");
            SetEnumProperty(so, "m_FogStripping", 0, "Automatic");
            SetEnumProperty(so, "m_InstancingStripping", 0, "StripUnused");
            SetEnumProperty(so, "m_BrgStripping", 1, "StripAll");
            SetEnumProperty(so, "m_VideoShadersIncludeMode", 0, "Never");

            int removedCount = 0;
            SerializedProperty alwaysProp = so.FindProperty("m_AlwaysIncludedShaders");
            if (alwaysProp != null && alwaysProp.isArray)
            {
                for (int i = alwaysProp.arraySize - 1; i >= 0; i--)
                {
                    UnityEngine.Object shaderObj = alwaysProp.GetArrayElementAtIndex(i).objectReferenceValue;
                    string shaderName = shaderObj != null ? shaderObj.name : string.Empty;
                    bool shouldRemove = shaderObj == null || UnusedAlwaysIncludedShaders.Contains(shaderName);
                    if (shouldRemove)
                    {
                        alwaysProp.DeleteArrayElementAtIndex(i);
                        // Unity's SerializedProperty deletes object-ref slots by nulling first if non-null.
                        if (i < alwaysProp.arraySize && alwaysProp.GetArrayElementAtIndex(i).objectReferenceValue == null)
                        {
                            alwaysProp.DeleteArrayElementAtIndex(i);
                        }
                        removedCount++;
                    }
                }
            }

            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(assets[0]);
            return removedCount;
        }

        private static void ConfigureWebGlQualitySettings()
        {
            UnityEngine.Object[] assets = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/QualitySettings.asset");
            if (assets == null || assets.Length == 0)
            {
                Debug.LogWarning("[WebOptimizer] Could not load ProjectSettings/QualitySettings.asset.");
                return;
            }

            SerializedObject so = new SerializedObject(assets[0]);
            SerializedProperty levelsProp = so.FindProperty("m_QualitySettings");
            if (levelsProp != null && levelsProp.isArray && levelsProp.arraySize > 0)
            {
                // Level 0 ("Very Low"): ensure vSyncCount = 0, shadows = 0, antiAliasing = 0, and NOT excluded on WebGL.
                SerializedProperty level0 = levelsProp.GetArrayElementAtIndex(0);
                SerializedProperty vsync0 = level0.FindPropertyRelative("vSyncCount");
                if (vsync0 != null) vsync0.intValue = 0;
                SerializedProperty shadows0 = level0.FindPropertyRelative("shadows");
                if (shadows0 != null) shadows0.intValue = 0;
                SerializedProperty aa0 = level0.FindPropertyRelative("antiAliasing");
                if (aa0 != null) aa0.intValue = 0;
                SetPlatformExcluded(level0.FindPropertyRelative("excludedTargetPlatforms"), "WebGL", false);

                // Exclude levels 1..N from WebGL so only Very Low ships in the browser bundle.
                for (int i = 1; i < levelsProp.arraySize; i++)
                {
                    SerializedProperty lvl = levelsProp.GetArrayElementAtIndex(i);
                    SetPlatformExcluded(lvl.FindPropertyRelative("excludedTargetPlatforms"), "WebGL", true);
                }
            }

            // Set PerPlatformDefaultQuality["WebGL"] = 0 (Very Low)
            SerializedProperty perPlat = so.FindProperty("m_PerPlatformDefaultQuality");
            if (perPlat != null && perPlat.isArray)
            {
                bool foundWebGl = false;
                for (int i = 0; i < perPlat.arraySize; i++)
                {
                    SerializedProperty entry = perPlat.GetArrayElementAtIndex(i);
                    SerializedProperty key = entry.FindPropertyRelative("first");
                    SerializedProperty val = entry.FindPropertyRelative("second");
                    if (key != null && string.Equals(key.stringValue, "WebGL", StringComparison.Ordinal))
                    {
                        if (val != null) val.intValue = 0;
                        foundWebGl = true;
                        break;
                    }
                }

                if (!foundWebGl)
                {
                    int idx = perPlat.arraySize;
                    perPlat.InsertArrayElementAtIndex(idx);
                    SerializedProperty entry = perPlat.GetArrayElementAtIndex(idx);
                    entry.FindPropertyRelative("first").stringValue = "WebGL";
                    entry.FindPropertyRelative("second").intValue = 0;
                }
            }

            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(assets[0]);
        }

        private static void SetPlatformExcluded(SerializedProperty excludedList, string platformName, bool exclude)
        {
            if (excludedList == null || !excludedList.isArray)
            {
                return;
            }

            int foundIndex = -1;
            for (int i = 0; i < excludedList.arraySize; i++)
            {
                if (string.Equals(excludedList.GetArrayElementAtIndex(i).stringValue, platformName, StringComparison.Ordinal))
                {
                    foundIndex = i;
                    break;
                }
            }

            if (exclude && foundIndex < 0)
            {
                int idx = excludedList.arraySize;
                excludedList.InsertArrayElementAtIndex(idx);
                excludedList.GetArrayElementAtIndex(idx).stringValue = platformName;
            }
            else if (!exclude && foundIndex >= 0)
            {
                excludedList.DeleteArrayElementAtIndex(foundIndex);
            }
        }

        private static void SetEnumProperty(SerializedObject so, string propName, int fallbackValue, string preferredEnumName)
        {
            SerializedProperty prop = so.FindProperty(propName);
            if (prop == null)
            {
                return;
            }

            if (prop.propertyType == SerializedPropertyType.Enum && prop.enumNames != null)
            {
                for (int i = 0; i < prop.enumNames.Length; i++)
                {
                    if (string.Equals(prop.enumNames[i], preferredEnumName, StringComparison.OrdinalIgnoreCase))
                    {
                        prop.enumValueIndex = i;
                        return;
                    }
                }
            }

            prop.intValue = fallbackValue;
        }

        private static string BuildReadbackSummary(NamedBuildTarget target, int removedAlwaysShaders)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine($"  target                      = {target.TargetName}");
            sb.AppendLine($"  compressionFormat           = {PlayerSettings.WebGL.compressionFormat}");
            sb.AppendLine($"  decompressionFallback       = {PlayerSettings.WebGL.decompressionFallback}");
            sb.AppendLine($"  nameFilesAsHashes           = {PlayerSettings.WebGL.nameFilesAsHashes}");
            sb.AppendLine($"  dataCaching                 = {PlayerSettings.WebGL.dataCaching}");
            sb.AppendLine($"  debugSymbolMode             = {PlayerSettings.WebGL.debugSymbolMode}");
            sb.AppendLine($"  template                    = {PlayerSettings.WebGL.template}");
            sb.AppendLine($"  stripEngineCode             = {PlayerSettings.stripEngineCode}");
            sb.AppendLine($"  stripUnusedMeshComponents   = {PlayerSettings.stripUnusedMeshComponents}");
            sb.AppendLine($"  managedStrippingLevel       = {PlayerSettings.GetManagedStrippingLevel(target)}");
            sb.AppendLine($"  il2cppCodeGeneration        = {PlayerSettings.GetIl2CppCodeGeneration(target)}");
            sb.AppendLine($"  apiCompatibilityLevel       = {PlayerSettings.GetApiCompatibilityLevel(target)}");
            sb.AppendLine($"  wasm2023                    = {PlayerSettings.WebGL.wasm2023}");
            sb.AppendLine($"  wasmArithmeticExceptions    = {PlayerSettings.WebGL.wasmArithmeticExceptions}");
            sb.AppendLine($"  exceptionSupport            = {PlayerSettings.WebGL.exceptionSupport}");
            sb.AppendLine($"  codeOptimization (Library)  = {UnityEditor.WebGL.UserBuildSettings.codeOptimization}");
            sb.AppendLine($"  initialMemorySize (MB)      = {PlayerSettings.WebGL.initialMemorySize}");
            sb.AppendLine($"  maximumMemorySize (MB)      = {PlayerSettings.WebGL.maximumMemorySize}");
            sb.AppendLine($"  memoryGrowthMode            = {PlayerSettings.WebGL.memoryGrowthMode}");
            sb.AppendLine($"  powerPreference             = {PlayerSettings.WebGL.powerPreference}");
            sb.AppendLine($"  runInBackground             = {PlayerSettings.runInBackground}");
            sb.AppendLine($"  webglDefines                = {PlayerSettings.GetScriptingDefineSymbols(target)}");
            sb.AppendLine($"  removedAlwaysIncludedShaders= {removedAlwaysShaders}");
            sb.AppendLine("  enabledBuildScenes          = " + string.Join(", ",
                EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path)));
            return sb.ToString();
        }

        private static string FormatBuildSizeReport(string outputDir, BuildSummary summary)
        {
            string buildSubDir = Path.Combine(outputDir, "Build");
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("=== Dying Horizon WebGL PWA Build Report ===");
            sb.AppendLine($"Result: {summary.result} | Duration: {summary.totalTime.TotalSeconds:F1}s | Warnings: {summary.totalWarnings} | Errors: {summary.totalErrors}");
            sb.AppendLine($"Shader Stripping: {WebShaderStripper.GetLastBuildSummary()}");

            long buildDirTotal = 0;
            List<string> jsonItems = new List<string>();
            if (Directory.Exists(buildSubDir))
            {
                FileInfo[] files = new DirectoryInfo(buildSubDir)
                    .GetFiles("*", SearchOption.TopDirectoryOnly)
                    .OrderByDescending(f => f.Length)
                    .ToArray();

                sb.AppendLine("--- Build/WebGL/Build/ File Breakdown ---");
                foreach (FileInfo fi in files)
                {
                    buildDirTotal += fi.Length;
                    double kb = fi.Length / 1024.0;
                    double mb = fi.Length / (1024.0 * 1024.0);
                    sb.AppendLine($"  {fi.Name,-48} {kb,9:F1} KB  ({mb:F2} MB)");
                    jsonItems.Add(string.Format(
                        CultureInfo.InvariantCulture,
                        "{{\"file\":\"{0}\",\"bytes\":{1},\"kb\":{2:F1},\"mb\":{3:F3}}}",
                        fi.Name, fi.Length, kb, mb));
                }
            }

            long totalAllFiles = 0;
            if (Directory.Exists(outputDir))
            {
                foreach (string f in Directory.GetFiles(outputDir, "*", SearchOption.AllDirectories))
                {
                    totalAllFiles += new FileInfo(f).Length;
                }
            }

            double buildTotalMb = buildDirTotal / (1024.0 * 1024.0);
            double allTotalMb = totalAllFiles / (1024.0 * 1024.0);
            sb.AppendLine($"TOTAL Build/ Payload : {buildDirTotal / 1024.0:F1} KB ({buildTotalMb:F2} MB)");
            sb.AppendLine($"TOTAL Full Output Dir: {totalAllFiles / 1024.0:F1} KB ({allTotalMb:F2} MB)");
            sb.AppendLine("JSON_SUMMARY: " + string.Format(
                CultureInfo.InvariantCulture,
                "{{\"buildPayloadBytes\":{0},\"buildPayloadMB\":{1:F3},\"totalOutputBytes\":{2},\"totalOutputMB\":{3:F3},\"durationSec\":{4:F1},\"files\":[{5}]}}",
                buildDirTotal, buildTotalMb, totalAllFiles, allTotalMb, summary.totalTime.TotalSeconds, string.Join(",", jsonItems)));
            return sb.ToString();
        }
    }
}
