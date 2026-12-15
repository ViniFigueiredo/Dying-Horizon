using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Protocol;
using UnityEngine;

namespace DyingHorizon.Client
{
    // Drives day/night tinting, a procedural flashlight cutout cone, and the damage/bleed vignette.
    public sealed class ClientAtmosphereController : MonoBehaviour
    {
        private const int DarknessSortingOrder = 31900;
        private const int BeamSortingOrder = 31910;

        public Camera targetCamera;

        [Range(0.20f, 0.60f)]
        public float maxNightDarkness = 0.54f;

        private Transform _darknessOverlayTr;
        private SpriteRenderer _darknessRenderer;
        private Transform _flashlightBeamTr;
        private SpriteRenderer _flashlightBeamRenderer;

        private Texture2D _darknessCutoutTex;
        private Sprite _darknessCutoutSprite;
        private Texture2D _beamGlowTex;
        private Sprite _beamGlowSprite;
        private Texture2D _redVignetteTex;

        private float _smoothedAimAngleDeg;
        private float _vignetteAlpha;
        private bool _isBleeding;
        private bool _isLowHp;
        private float _currentDarkness;

        public float CurrentDarkness => _currentDarkness;

        private void Awake()
        {
            BuildProceduralTextures();
            EnsureOverlayObjects();
        }

        private void OnDestroy()
        {
            if (_darknessCutoutSprite != null) Destroy(_darknessCutoutSprite);
            if (_beamGlowSprite != null) Destroy(_beamGlowSprite);
            if (_darknessCutoutTex != null) Destroy(_darknessCutoutTex);
            if (_beamGlowTex != null) Destroy(_beamGlowTex);
            if (_redVignetteTex != null) Destroy(_redVignetteTex);
        }

        public void SyncAtmosphere(ClientEcsSession session, Transform localPlayerTransform, Vector2 aimDir, float dt)
        {
            EnsureOverlayObjects();
            Camera cam = targetCamera != null ? targetCamera : Camera.main;

            float timeOfDay = session != null && session.HasWelcome ? session.WorldTimeOfDay : 0.38f;
            EvaluateDayNightColor(timeOfDay, out Color nightColor, out float darkness);
            _currentDarkness = darkness;

            bool hasPlayer = localPlayerTransform != null;
            if (session != null && session.HasWelcome)
            {
                LocalPlayerVitalsDto v = session.LocalVitals;
                bool alive = v.RunState == SurvivorRunState.Alive;
                _isBleeding = alive && (v.StatusFlags & SurvivorStatusFlags.Bleeding) != 0;
                _isLowHp = alive && v.Health > 0f && v.Health <= 32f;
            }
            else
            {
                _isBleeding = false;
                _isLowHp = false;
            }

            float targetVignette = 0f;
            if (_isBleeding)
            {
                targetVignette = 0.22f + (Mathf.Sin(Time.unscaledTime * 6.5f) * 0.08f);
            }
            else if (_isLowHp)
            {
                targetVignette = 0.15f + (Mathf.Sin(Time.unscaledTime * 3.8f) * 0.06f);
            }
            _vignetteAlpha = Mathf.MoveTowards(_vignetteAlpha, targetVignette, dt * 2.5f);

            float targetAngle = aimDir.sqrMagnitude > 0.001f
                ? Mathf.Atan2(aimDir.y, aimDir.x) * Mathf.Rad2Deg
                : _smoothedAimAngleDeg;
            _smoothedAimAngleDeg = Mathf.LerpAngle(_smoothedAimAngleDeg, targetAngle, 1f - Mathf.Exp(-18f * dt));

            Vector3 anchorPos;
            if (hasPlayer)
            {
                anchorPos = new Vector3(localPlayerTransform.position.x, localPlayerTransform.position.y, 0f);
            }
            else if (cam != null)
            {
                anchorPos = new Vector3(cam.transform.position.x, cam.transform.position.y, 0f);
            }
            else
            {
                anchorPos = Vector3.zero;
            }

            float camHeight = cam != null && cam.orthographic ? cam.orthographicSize * 2f : 11f;
            float camWidth = cam != null ? camHeight * Mathf.Max(1f, cam.aspect) : 20f;
            float coverSpan = Mathf.Sqrt((camWidth * camWidth) + (camHeight * camHeight)) * 1.45f;

            if (_darknessRenderer != null)
            {
                _darknessOverlayTr.position = anchorPos;
                _darknessOverlayTr.rotation = Quaternion.Euler(0f, 0f, _smoothedAimAngleDeg);
                _darknessOverlayTr.localScale = new Vector3(coverSpan, coverSpan, 1f);
                _darknessRenderer.color = new Color(nightColor.r, nightColor.g, nightColor.b, darkness);
                _darknessRenderer.enabled = darkness > 0.015f;
            }

            if (_flashlightBeamRenderer != null)
            {
                float beamStrength = Mathf.InverseLerp(0.14f, 0.50f, darkness);
                bool showBeam = hasPlayer && beamStrength > 0.02f;
                _flashlightBeamRenderer.enabled = showBeam;
                if (showBeam)
                {
                    _flashlightBeamTr.position = anchorPos;
                    _flashlightBeamTr.rotation = Quaternion.Euler(0f, 0f, _smoothedAimAngleDeg);
                    _flashlightBeamTr.localScale = new Vector3(6.8f, 4.4f, 1f);
                    _flashlightBeamRenderer.color = new Color(1.0f, 0.94f, 0.72f, beamStrength * 0.16f);
                }
            }
        }

        private void OnGUI()
        {
            if (_vignetteAlpha <= 0.01f || _redVignetteTex == null)
            {
                return;
            }

            int prevDepth = GUI.depth;
            Color prevColor = GUI.color;
            GUI.depth = 50;
            GUI.color = new Color(0.92f, 0.08f, 0.08f, _vignetteAlpha);
            GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), _redVignetteTex, ScaleMode.StretchToFill);
            GUI.color = prevColor;
            GUI.depth = prevDepth;
        }

        public static string FormatClockText(float worldTimeOfDay)
        {
            float wrapped = worldTimeOfDay - Mathf.Floor(worldTimeOfDay);
            int totalMinutes = Mathf.FloorToInt(wrapped * 24f * 60f);
            int hour = (totalMinutes / 60) % 24;
            int minute = totalMinutes % 60;

            string phase;
            if (hour >= 5 && hour < 8) phase = "DAWN";
            else if (hour >= 8 && hour < 17) phase = "DAY";
            else if (hour >= 17 && hour < 20) phase = "DUSK";
            else phase = "NIGHT";

            return string.Format("{0:00}:{1:00} {2}", hour, minute, phase);
        }

        private void EvaluateDayNightColor(float t, out Color color, out float alpha)
        {
            float w = t - Mathf.Floor(t);
            Color nightCol = new Color(0.03f, 0.06f, 0.14f, 1f);
            Color dawnCol = new Color(0.28f, 0.22f, 0.30f, 1f);
            Color dayCol = new Color(0.14f, 0.19f, 0.22f, 1f);
            Color duskCol = new Color(0.46f, 0.20f, 0.08f, 1f);

            if (w < 0.20f)
            {
                color = nightCol;
                alpha = maxNightDarkness;
            }
            else if (w < 0.32f)
            {
                float k = (w - 0.20f) / 0.12f;
                color = Color.Lerp(nightCol, dawnCol, Mathf.Min(1f, k * 1.4f));
                alpha = Mathf.Lerp(maxNightDarkness, 0.12f, k);
            }
            else if (w < 0.68f)
            {
                float k = Mathf.InverseLerp(0.32f, 0.40f, w);
                color = Color.Lerp(dawnCol, dayCol, k);
                alpha = Mathf.Lerp(0.12f, 0.03f, k);
            }
            else if (w < 0.80f)
            {
                float k = (w - 0.68f) / 0.12f;
                color = Color.Lerp(dayCol, duskCol, Mathf.Sin(k * Mathf.PI * 0.5f));
                alpha = Mathf.Lerp(0.03f, 0.28f, k);
            }
            else if (w < 0.90f)
            {
                float k = (w - 0.80f) / 0.10f;
                color = Color.Lerp(duskCol, nightCol, k);
                alpha = Mathf.Lerp(0.28f, maxNightDarkness, k);
            }
            else
            {
                color = nightCol;
                alpha = maxNightDarkness;
            }
        }

        private void EnsureOverlayObjects()
        {
            if (_darknessOverlayTr == null)
            {
                GameObject darkGO = new GameObject("DayNight_Flashlight_Overlay");
                darkGO.transform.SetParent(transform, false);
                _darknessOverlayTr = darkGO.transform;
                _darknessRenderer = darkGO.AddComponent<SpriteRenderer>();
                _darknessRenderer.sprite = _darknessCutoutSprite;
                _darknessRenderer.sortingOrder = DarknessSortingOrder;
                _darknessRenderer.enabled = false;
            }

            if (_flashlightBeamTr == null)
            {
                GameObject beamGO = new GameObject("Flashlight_Warm_Beam");
                beamGO.transform.SetParent(transform, false);
                _flashlightBeamTr = beamGO.transform;
                _flashlightBeamRenderer = beamGO.AddComponent<SpriteRenderer>();
                _flashlightBeamRenderer.sprite = _beamGlowSprite;
                _flashlightBeamRenderer.sortingOrder = BeamSortingOrder;
                _flashlightBeamRenderer.enabled = false;
            }
        }

        private void BuildProceduralTextures()
        {
            // Darkness mask with player halo and +X flashlight cone cutout
            const int maskSize = 128;
            _darknessCutoutTex = new Texture2D(maskSize, maskSize, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            Color[] maskPixels = new Color[maskSize * maskSize];
            float half = (maskSize - 1) * 0.5f;

            for (int y = 0; y < maskSize; y++)
            {
                for (int x = 0; x < maskSize; x++)
                {
                    float nx = (x - half) / half;
                    float ny = (y - half) / half;
                    float dist = Mathf.Sqrt((nx * nx) + (ny * ny));

                    float haloCut = 1f - Mathf.SmoothStep(0.04f, 0.14f, dist);

                    float coneCut = 0f;
                    if (nx > -0.02f && dist < 0.44f)
                    {
                        float angle = Mathf.Abs(Mathf.Atan2(ny, Mathf.Max(0.001f, nx))) * Mathf.Rad2Deg;
                        float angularFalloff = 1f - Mathf.SmoothStep(16f, 34f, angle);
                        float distFalloff = 1f - Mathf.SmoothStep(0.16f, 0.44f, dist);
                        coneCut = angularFalloff * distFalloff;
                    }

                    float visibility = Mathf.Clamp01(Mathf.Max(haloCut * 0.80f, coneCut * 0.94f));
                    float darknessAlpha = 1f - visibility;
                    maskPixels[(y * maskSize) + x] = new Color(1f, 1f, 1f, darknessAlpha);
                }
            }
            _darknessCutoutTex.SetPixels(maskPixels);
            _darknessCutoutTex.Apply(false, false);
            _darknessCutoutSprite = Sprite.Create(
                _darknessCutoutTex,
                new Rect(0, 0, maskSize, maskSize),
                new Vector2(0.5f, 0.5f),
                maskSize);

            // Warm flashlight beam sprite pivoted on left-center at player origin
            const int beamSize = 64;
            _beamGlowTex = new Texture2D(beamSize, beamSize, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            Color[] beamPixels = new Color[beamSize * beamSize];
            for (int y = 0; y < beamSize; y++)
            {
                for (int x = 0; x < beamSize; x++)
                {
                    float u = x / (float)(beamSize - 1);
                    float v = (y / (float)(beamSize - 1)) * 2f - 1f;
                    float halfCone = Mathf.Lerp(0.06f, 0.88f, u);
                    float edge = 1f - Mathf.SmoothStep(halfCone * 0.55f, halfCone, Mathf.Abs(v));
                    float fadeIn = Mathf.SmoothStep(0.02f, 0.14f, u);
                    float fadeOut = 1f - Mathf.SmoothStep(0.45f, 1.0f, u);
                    float a = edge * fadeIn * fadeOut;
                    beamPixels[(y * beamSize) + x] = new Color(1f, 1f, 1f, a);
                }
            }
            _beamGlowTex.SetPixels(beamPixels);
            _beamGlowTex.Apply(false, false);
            _beamGlowSprite = Sprite.Create(
                _beamGlowTex,
                new Rect(0, 0, beamSize, beamSize),
                new Vector2(0.0f, 0.5f),
                beamSize);

            // Screen-edge red vignette for bleeding / low HP
            const int vigSize = 64;
            _redVignetteTex = new Texture2D(vigSize, vigSize, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            Color[] vigPixels = new Color[vigSize * vigSize];
            float vh = (vigSize - 1) * 0.5f;
            for (int y = 0; y < vigSize; y++)
            {
                for (int x = 0; x < vigSize; x++)
                {
                    float nx = (x - vh) / vh;
                    float ny = (y - vh) / vh;
                    float edge = Mathf.Max(Mathf.Abs(nx), Mathf.Abs(ny));
                    float a = Mathf.SmoothStep(0.76f, 1.00f, edge);
                    vigPixels[(y * vigSize) + x] = new Color(1f, 1f, 1f, a * a);
                }
            }
            _redVignetteTex.SetPixels(vigPixels);
            _redVignetteTex.Apply(false, false);
        }
    }
}
