using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace DyingHorizon.Editor.WebGL
{
    // Strips unused 3D/XR/GI shader variants during WebGL builds while keeping 2D, UI, and TMP shaders intact.
    public sealed class WebShaderStripper : IPreprocessShaders, IPreprocessBuildWithReport, IPostprocessBuildWithReport
    {
        public int callbackOrder => 100;

        private static long s_totalInputVariants;
        private static long s_totalStrippedVariants;
        private static int s_shadersProcessed;
        private static int s_shadersFullyStripped;

        private static readonly string[] StrippedShaderPrefixes =
        {
            "Legacy Shaders/",
            "Standard",
            "Autodesk Interactive",
            "Mobile/",
            "Nature/",
            "Terrain/",
            "Particles/",
            "Universal Render Pipeline/Lit",
            "Universal Render Pipeline/Simple Lit",
            "Universal Render Pipeline/Complex Lit",
            "Universal Render Pipeline/Baked Lit",
            "Universal Render Pipeline/Terrain/",
            "Universal Render Pipeline/Particles/",
            "Universal Render Pipeline/Nature/",
            "Hidden/TerrainEngine/",
            "Hidden/CubeBlur",
            "Hidden/CubeCopy",
            "Hidden/CubeBlend",
            "Hidden/Universal Render Pipeline/XR",
            "Hidden/Universal Render Pipeline/StencilDeferred",
            "Hidden/Universal Render Pipeline/ScreenSpaceAmbientOcclusion",
            "Hidden/Universal Render Pipeline/DBuffer",
            "Hidden/Universal Render Pipeline/LensFlare",
            "Hidden/Universal Render Pipeline/Debug/",
            "Hidden/VideoDecode"
        };

        private static readonly HashSet<string> StrippedKeywordNames = new HashSet<string>(StringComparer.Ordinal)
        {
            // Lightmapping & Global Illumination
            "LIGHTMAP_ON",
            "DIRLIGHTMAP_COMBINED",
            "DYNAMICLIGHTMAP_ON",
            "LIGHTMAP_SHADOW_MIXING",
            "SHADOWS_SHADOWMASK",
            "LIGHTPROBE_SH",
            "PROBE_VOLUMES_L1",
            "PROBE_VOLUMES_L2",
            "_MIXED_LIGHTING_SUBTRACTIVE",
            "EDITOR_VISUALIZATION",
            "META_PASS",

            // 3D Real-Time Shadows & Additional 3D Lights
            "_MAIN_LIGHT_SHADOWS",
            "_MAIN_LIGHT_SHADOWS_CASCADE",
            "_MAIN_LIGHT_SHADOWS_SCREEN",
            "_ADDITIONAL_LIGHT_SHADOWS",
            "_ADDITIONAL_LIGHTS",
            "_ADDITIONAL_LIGHTS_VERTEX",
            "_SHADOWS_SOFT",
            "_SHADOWS_SOFT_LOW",
            "_SHADOWS_SOFT_MEDIUM",
            "_SHADOWS_SOFT_HIGH",
            "SHADOWS_DEPTH",
            "SHADOWS_CUBE",
            "SHADOWS_SCREEN",
            "_CASTING_PUNCTUAL_LIGHT_SHADOW",
            "VERTEXLIGHT_ON",

            // 3D Fog
            "FOG_LINEAR",
            "FOG_EXP",
            "FOG_EXP2",

            // XR / Stereo Rendering
            "STEREO_INSTANCING_ON",
            "STEREO_MULTIVIEW_ON",
            "STEREO_CUBEMAP_RENDER_ON",
            "UNITY_SINGLE_PASS_STEREO",
            "UNITY_STEREO_INSTANCING_ENABLED",
            "UNITY_STEREO_MULTIVIEW_ENABLED",

            // 3D Instancing / DOTS / BRG / Decals / SSAO / Deferred / HDR / LOD
            "INSTANCING_ON",
            "PROCEDURAL_INSTANCING_ON",
            "DOTS_INSTANCING_ON",
            "_DBUFFER_MRT1",
            "_DBUFFER_MRT2",
            "_DBUFFER_MRT3",
            "_DECAL_NORMAL_BLEND_LOW",
            "_DECAL_NORMAL_BLEND_MEDIUM",
            "_DECAL_NORMAL_BLEND_HIGH",
            "_SCREEN_SPACE_OCCLUSION",
            "_WRITE_RENDERING_LAYERS",
            "_LIGHT_LAYERS",
            "_FORWARD_PLUS",
            "_CLUSTER_LIGHT_LOOP",
            "_REFLECTION_PROBE_BLENDING",
            "_REFLECTION_PROBE_BOX_PROJECTION",
            "_GBUFFER_NORMALS_OCT",
            "_HDROutput",
            "HDR_INPUT",
            "LOD_FADE_CROSSFADE",
            "DEBUG_DISPLAY",
            "_PARALLAXMAP",
            "_DETAIL_MULX2",
            "_DETAIL_SCALED",
            "_TERRAIN_INSTANCED_PERPIXEL_NORMAL"
        };

        private static bool IsProtected2DShader(string shaderName)
        {
            if (string.IsNullOrEmpty(shaderName))
            {
                return false;
            }

            return shaderName.StartsWith("Universal Render Pipeline/2D/", StringComparison.Ordinal)
                || shaderName.StartsWith("Sprites/", StringComparison.Ordinal)
                || shaderName.StartsWith("UI/", StringComparison.Ordinal)
                || shaderName.StartsWith("TextMeshPro/", StringComparison.Ordinal);
        }

        private static bool ShouldStripEntireShader(string shaderName)
        {
            if (string.IsNullOrEmpty(shaderName) || IsProtected2DShader(shaderName))
            {
                return false;
            }

            for (int i = 0; i < StrippedShaderPrefixes.Length; i++)
            {
                if (shaderName.StartsWith(StrippedShaderPrefixes[i], StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        public static string GetLastBuildSummary()
        {
            long kept = s_totalInputVariants - s_totalStrippedVariants;
            double pct = s_totalInputVariants > 0
                ? (s_totalStrippedVariants * 100.0) / s_totalInputVariants
                : 0.0;
            return $"shadersProcessed={s_shadersProcessed}, shadersFullyStripped={s_shadersFullyStripped}, "
                 + $"variantsInput={s_totalInputVariants}, variantsStripped={s_totalStrippedVariants} ({pct:F1}%), "
                 + $"variantsKept={kept}";
        }

        public void OnPreprocessBuild(BuildReport report)
        {
            s_totalInputVariants = 0;
            s_totalStrippedVariants = 0;
            s_shadersProcessed = 0;
            s_shadersFullyStripped = 0;
        }

        public void OnProcessShader(Shader shader, ShaderSnippetData snippet, IList<ShaderCompilerData> data)
        {
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.WebGL || data == null || data.Count == 0)
            {
                return;
            }

            string shaderName = shader != null ? shader.name : string.Empty;
            int initialCount = data.Count;
            s_shadersProcessed++;
            s_totalInputVariants += initialCount;

            if (ShouldStripEntireShader(shaderName))
            {
                data.Clear();
                s_totalStrippedVariants += initialCount;
                s_shadersFullyStripped++;
                return;
            }

            // Strip 3D-only pass types (ShadowCaster, Meta, Deferred, DepthNormals) on non-2D shaders.
            if (!IsProtected2DShader(shaderName) &&
                (snippet.passType == PassType.ShadowCaster
                 || snippet.passType == PassType.Meta
                 || snippet.passType == PassType.Deferred
                 || snippet.passType == PassType.MotionVectors))
            {
                data.Clear();
                s_totalStrippedVariants += initialCount;
                return;
            }

            int strippedHere = 0;
            for (int i = data.Count - 1; i >= 0; i--)
            {
                ShaderKeyword[] keywords = data[i].shaderKeywordSet.GetShaderKeywords();
                bool stripVariant = false;
                for (int k = 0; k < keywords.Length; k++)
                {
                    string kwName = keywords[k].name;
                    if (!string.IsNullOrEmpty(kwName) && StrippedKeywordNames.Contains(kwName))
                    {
                        stripVariant = true;
                        break;
                    }
                }

                if (stripVariant)
                {
                    data.RemoveAt(i);
                    strippedHere++;
                }
            }

            s_totalStrippedVariants += strippedHere;
        }

        public void OnPostprocessBuild(BuildReport report)
        {
            if (report == null || report.summary.platform != BuildTarget.WebGL)
            {
                return;
            }

            Debug.Log($"[WebShaderStripper] WebGL shader variant stripping complete: {GetLastBuildSummary()}");
        }
    }
}
