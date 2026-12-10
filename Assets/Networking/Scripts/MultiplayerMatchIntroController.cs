using System;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace JJK.Networking
{
    /// <summary>
    /// Orchestrates the synchronized 1v1 match start sequence:
    ///  1. Fades the world to pitch black (using a camera-attached blackout sphere rendered behind the UI overlay).
    ///  2. Teleports Host -> NetplayAnchor0 and Client -> NetplayAnchor1 (facing each other in Shibuya Crossing).
    ///  3. Runs a flashy, clock-synchronized 5-second countdown (5, 4, 3, 2, 1).
    ///  4. Fades the world back to its proper materials while popping up a bold "FIGHT!" notice and unfreezing play.
    /// </summary>
    [DisallowMultipleComponent]
    public class MultiplayerMatchIntroController : MonoBehaviour
    {
        public static MultiplayerMatchIntroController Instance { get; private set; }

        [Header("Timings")]
        public float fadeToBlackSeconds = 0.70f;
        public float fadeBackInSeconds = 0.65f;
        public float fightHoldSeconds = 1.35f;

        private enum Phase { Idle, FadingToBlack, Countdown, FightReveal }

        private Phase _phase = Phase.Idle;
        private bool _isHost;
        private long _countdownStartHostUtcTicks;
        private long _fightStartHostUtcTicks;
        private long _clockOffsetTicks; // hostUtc ≈ localUtc + _clockOffsetTicks
        private float _countdownDuration = 5f;
        private bool _teleported;
        private float _fadeToBlackElapsed;
        private float _fightElapsed;
        private int _lastShownDigit = -1;
        private float _digitPopAge;

        private Transform _xrCamera;
        private XROrigin _xrOrigin;
        private float _worldScale = 1f;

        // Blackout sphere around XR camera
        private GameObject _blackoutSphere;
        private Material _blackoutMat;
        private float _blackoutAlpha;

        // Countdown & FIGHT overlay HUD
        private GameObject _uiCanvasGo;
        private Text _subtitleText;
        private Text _bigText;
        private Image _ringImage;
        private Image _flashBarTop;
        private Image _flashBarBottom;

        private void Awake()
        {
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this)
                Instance = null;
            CleanupVisuals();
            MultiplayerCombatEvents.IsMatchCountdownFrozen = false;
        }

        public void BeginMatchIntro(bool isHost, long countdownStartHostUtcTicks, float countdownDurationSeconds, long clockOffsetTicks)
        {
            ResolveCameraAndOrigin();
            CleanupVisuals();

            _isHost = isHost;
            _countdownStartHostUtcTicks = countdownStartHostUtcTicks;
            _countdownDuration = Mathf.Max(1f, countdownDurationSeconds);
            _fightStartHostUtcTicks = countdownStartHostUtcTicks + TimeSpan.FromSeconds(_countdownDuration).Ticks;
            _clockOffsetTicks = clockOffsetTicks;

            _teleported = false;
            _fadeToBlackElapsed = 0f;
            _fightElapsed = 0f;
            _lastShownDigit = -1;
            _digitPopAge = 0f;
            _phase = Phase.FadingToBlack;

            MultiplayerCombatEvents.IsMatchCountdownFrozen = true;

            BuildBlackoutSphere();
            BuildCountdownCanvas();
            SetBlackoutAlpha(0f);
        }

        private void Update()
        {
            if (_phase == Phase.Idle)
                return;

            long syncedHostNow = DateTime.UtcNow.Ticks + _clockOffsetTicks;
            float dt = Time.unscaledDeltaTime;

            switch (_phase)
            {
                case Phase.FadingToBlack:
                {
                    _fadeToBlackElapsed += dt;
                    float t = Mathf.Clamp01(_fadeToBlackElapsed / Mathf.Max(0.05f, fadeToBlackSeconds));
                    SetBlackoutAlpha(t * t * (3f - 2f * t));

                    if (t >= 0.95f && !_teleported)
                        TeleportToNetplayAnchor();

                    if (syncedHostNow >= _countdownStartHostUtcTicks)
                    {
                        if (!_teleported)
                            TeleportToNetplayAnchor();
                        SetBlackoutAlpha(1f);
                        _phase = Phase.Countdown;
                        _lastShownDigit = -1;
                    }
                    break;
                }

                case Phase.Countdown:
                {
                    SetBlackoutAlpha(1f);
                    double remainingSec = TimeSpan.FromTicks(_fightStartHostUtcTicks - syncedHostNow).TotalSeconds;
                    if (remainingSec <= 0.0)
                    {
                        EnterFightReveal();
                        break;
                    }

                    int digit = Mathf.Clamp(Mathf.CeilToInt((float)remainingSec), 1, Mathf.CeilToInt(_countdownDuration));
                    if (digit != _lastShownDigit)
                    {
                        _lastShownDigit = digit;
                        _digitPopAge = 0f;
                    }
                    else
                    {
                        _digitPopAge += dt;
                    }

                    UpdateCountdownVisual(digit, _digitPopAge);
                    break;
                }

                case Phase.FightReveal:
                {
                    _fightElapsed += dt;

                    // Fade world back to its proper materials
                    float fadeT = Mathf.Clamp01(_fightElapsed / Mathf.Max(0.05f, fadeBackInSeconds));
                    float smoothFade = 1f - (fadeT * fadeT * (3f - 2f * fadeT));
                    SetBlackoutAlpha(smoothFade);

                    UpdateFightVisual(_fightElapsed);

                    if (_fightElapsed >= fightHoldSeconds && fadeT >= 1f)
                    {
                        _phase = Phase.Idle;
                        CleanupVisuals();
                    }
                    break;
                }
            }
        }

        private void EnterFightReveal()
        {
            _phase = Phase.FightReveal;
            _fightElapsed = 0f;
            MultiplayerCombatEvents.IsMatchCountdownFrozen = false;

            if (_subtitleText != null)
                _subtitleText.text = UiTheme.Caps("SHIBUYA SHOWDOWN");
            if (_bigText != null)
                _bigText.text = UiTheme.Caps("FIGHT!");
        }

        private void TeleportToNetplayAnchor()
        {
            _teleported = true;
            ResolveCameraAndOrigin();

            string anchorName = _isHost ? "NetplayAnchor0" : "NetplayAnchor1";
            string oppositeName = _isHost ? "NetplayAnchor1" : "NetplayAnchor0";

            GameObject anchorGo = GameObject.Find(anchorName);
            GameObject oppositeGo = GameObject.Find(oppositeName);

            Vector3 targetPos = anchorGo != null
                ? anchorGo.transform.position
                : (_isHost ? new Vector3(1918f, 0f, -4019f) : new Vector3(1918f, 0f, -3019f));

            Vector3 lookForward;
            if (oppositeGo != null)
            {
                lookForward = oppositeGo.transform.position - targetPos;
                lookForward.y = 0f;
            }
            else if (anchorGo != null)
            {
                lookForward = anchorGo.transform.forward;
                lookForward.y = 0f;
            }
            else
            {
                lookForward = _isHost ? Vector3.forward : Vector3.back;
            }

            if (lookForward.sqrMagnitude < 0.0001f)
                lookForward = _isHost ? Vector3.forward : Vector3.back;
            lookForward.Normalize();

            float targetYaw = Quaternion.LookRotation(lookForward, Vector3.up).eulerAngles.y;

            if (_xrOrigin != null)
            {
                // Rotate XROrigin so the player's HMD faces the opposite anchor
                float camLocalYaw = _xrCamera != null ? _xrCamera.localEulerAngles.y : 0f;
                _xrOrigin.transform.rotation = Quaternion.Euler(0f, targetYaw - camLocalYaw, 0f);

                // Offset XROrigin XZ so the HMD lands directly on the anchor XZ
                Vector3 camOffsetXZ = _xrCamera != null
                    ? (_xrCamera.position - _xrOrigin.transform.position)
                    : Vector3.zero;
                camOffsetXZ.y = 0f;

                Vector3 newOriginPos = new Vector3(targetPos.x - camOffsetXZ.x, targetPos.y, targetPos.z - camOffsetXZ.z);
                _xrOrigin.transform.position = newOriginPos;
            }

            // Reset stats for a clean 1v1 start (preserving single-player earned EXP)
            if (PlayerStats.Active != null)
            {
                PlayerStats.Active.ResetForMultiplayerMatch(MultiplayerModeState.CarriedExperience);
            }
        }

        private void UpdateCountdownVisual(int digit, float popAge)
        {
            if (_bigText == null)
                return;

            UiPalette p = UiTheme.Current;
            _bigText.text = digit.ToString();

            if (_subtitleText != null)
                _subtitleText.text = UiTheme.Caps("GET READY");

            // Punchy elastic overshoot: 1.85 -> 1.0 over ~0.28s, then gentle breathe
            float popT = Mathf.Clamp01(popAge / 0.28f);
            float scale = Mathf.Lerp(1.9f, 1.0f, 1f - Mathf.Pow(1f - popT, 3f));
            _bigText.rectTransform.localScale = Vector3.one * scale;

            Color accent = digit <= 3 ? UiTheme.HighContrastYellow : p.Accent;
            if (digit == 1) accent = UiTheme.SukunaRed;
            _bigText.color = Color.Lerp(Color.white, accent, popT * 0.65f);

            if (_ringImage != null)
            {
                float ringT = Mathf.Clamp01(popAge / 0.55f);
                _ringImage.rectTransform.localScale = Vector3.one * Mathf.Lerp(0.45f, 2.2f, ringT);
                Color rc = accent;
                rc.a = (1f - ringT) * 0.75f;
                _ringImage.color = rc;
            }

            if (_flashBarTop != null && _flashBarBottom != null)
            {
                float barAlpha = Mathf.Clamp01(1f - popAge * 2.2f) * 0.85f;
                Color bc = accent;
                bc.a = barAlpha;
                _flashBarTop.color = bc;
                _flashBarBottom.color = bc;
            }
        }

        private void UpdateFightVisual(float elapsed)
        {
            if (_bigText == null)
                return;

            float slamT = Mathf.Clamp01(elapsed / 0.18f);
            float fadeOutT = Mathf.Clamp01((elapsed - (fightHoldSeconds - 0.45f)) / 0.45f);
            float alpha = 1f - fadeOutT;

            float scale = Mathf.Lerp(2.4f, 1.15f, 1f - Mathf.Pow(1f - slamT, 3f)) + fadeOutT * 0.35f;
            _bigText.rectTransform.localScale = Vector3.one * scale;

            Color fightColor = Color.Lerp(Color.white, UiTheme.HighContrastYellow, 0.45f + 0.35f * Mathf.Sin(elapsed * 22f));
            fightColor.a = alpha;
            _bigText.color = fightColor;

            if (_subtitleText != null)
            {
                Color sc = Color.white;
                sc.a = alpha * 0.9f;
                _subtitleText.color = sc;
            }

            if (_ringImage != null)
            {
                float ringT = Mathf.Clamp01(elapsed / 0.6f);
                _ringImage.rectTransform.localScale = Vector3.one * Mathf.Lerp(0.6f, 3.0f, ringT);
                Color rc = UiTheme.HighContrastYellow;
                rc.a = (1f - ringT) * 0.9f;
                _ringImage.color = rc;
            }

            if (_flashBarTop != null && _flashBarBottom != null)
            {
                Color bc = UiTheme.SukunaRed;
                bc.a = alpha * 0.85f;
                _flashBarTop.color = bc;
                _flashBarBottom.color = bc;
            }
        }

        private void ResolveCameraAndOrigin()
        {
            _xrOrigin = FindAnyObjectByType<XROrigin>();
            if (_xrOrigin != null)
            {
                _worldScale = Mathf.Max(0.0001f, Mathf.Abs(_xrOrigin.transform.lossyScale.x));
                if (_xrOrigin.Camera != null)
                    _xrCamera = _xrOrigin.Camera.transform;
            }
            if (_xrCamera == null && Camera.main != null)
                _xrCamera = Camera.main.transform;
        }

        private void BuildBlackoutSphere()
        {
            if (_xrCamera == null)
                return;

            _blackoutSphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            _blackoutSphere.name = "MatchIntro_BlackoutSphere";
            Destroy(_blackoutSphere.GetComponent<Collider>());

            _blackoutSphere.transform.SetParent(_xrCamera, false);
            _blackoutSphere.transform.localPosition = Vector3.zero;
            // Inside the near-far range, enclosing the viewer completely
            _blackoutSphere.transform.localScale = Vector3.one * 0.6f;

            // Invert sphere normals by negative scale on one axis (or Cull Front on material)
            Shader sh = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
            _blackoutMat = new Material(sh) { name = "M_MatchIntro_Blackout_Runtime" };
            if (_blackoutMat.HasProperty("_Surface")) _blackoutMat.SetFloat("_Surface", 1f); // Transparent
            if (_blackoutMat.HasProperty("_Blend")) _blackoutMat.SetFloat("_Blend", 0f);     // Alpha
            if (_blackoutMat.HasProperty("_SrcBlend")) _blackoutMat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            if (_blackoutMat.HasProperty("_DstBlend")) _blackoutMat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            if (_blackoutMat.HasProperty("_ZWrite")) _blackoutMat.SetInt("_ZWrite", 0);
            if (_blackoutMat.HasProperty("_Cull")) _blackoutMat.SetInt("_Cull", (int)CullMode.Front);
            _blackoutMat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            // Render after world geometry & skybox (<=2500) but BEFORE UI OverlayMaterial (3000)
            _blackoutMat.renderQueue = 2990;

            var mr = _blackoutSphere.GetComponent<MeshRenderer>();
            mr.sharedMaterial = _blackoutMat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
        }

        private void SetBlackoutAlpha(float alpha)
        {
            _blackoutAlpha = Mathf.Clamp01(alpha);
            if (_blackoutMat == null)
                return;
            Color c = new Color(0f, 0f, 0f, _blackoutAlpha);
            if (_blackoutMat.HasProperty("_BaseColor")) _blackoutMat.SetColor("_BaseColor", c);
            if (_blackoutMat.HasProperty("_Color")) _blackoutMat.SetColor("_Color", c);
            if (_blackoutSphere != null)
                _blackoutSphere.SetActive(_blackoutAlpha > 0.002f);
        }

        private void BuildCountdownCanvas()
        {
            if (_xrCamera == null)
                return;

            _uiCanvasGo = new GameObject("MatchIntro_CountdownCanvas", typeof(RectTransform));
            _uiCanvasGo.transform.SetParent(_xrCamera, false);
            _uiCanvasGo.transform.localPosition = new Vector3(0f, 0.02f, 1.15f);
            _uiCanvasGo.transform.localRotation = Quaternion.identity;

            Canvas c = _uiCanvasGo.AddComponent<Canvas>();
            c.renderMode = RenderMode.WorldSpace;
            c.sortingOrder = 500;

            RectTransform root = (RectTransform)_uiCanvasGo.transform;
            root.sizeDelta = new Vector2(800f, 440f);
            root.localScale = Vector3.one * 0.0011f;

            // Expanding flash ring behind the countdown number
            _ringImage = UiTheme.CreateImage(root, "PulseRing", new Color(1f, 0.85f, 0.2f, 0f));
            _ringImage.rectTransform.anchorMin = new Vector2(0.5f, 0.5f);
            _ringImage.rectTransform.anchorMax = new Vector2(0.5f, 0.5f);
            _ringImage.rectTransform.sizeDelta = new Vector2(180f, 180f);
            _ringImage.rectTransform.anchoredPosition = Vector2.zero;

            // Accent speed bars
            _flashBarTop = UiTheme.CreateImage(root, "FlashBarTop", Color.clear);
            UiTheme.SetTopLeft(_flashBarTop.rectTransform, 60f, 64f, 680f, 8f);

            _flashBarBottom = UiTheme.CreateImage(root, "FlashBarBottom", Color.clear);
            UiTheme.SetTopLeft(_flashBarBottom.rectTransform, 60f, 368f, 680f, 8f);

            _subtitleText = UiTheme.CreateText(root, "Subtitle", UiTheme.Caps("SYNCHRONIZING..."),
                30, true, new Color(0.85f, 0.88f, 0.95f, 1f), TextAnchor.MiddleCenter);
            UiTheme.SetTopLeft(_subtitleText.rectTransform, 0f, 82f, 800f, 44f);
            UiTheme.SetOutline(_subtitleText, Color.black, 3f);

            _bigText = UiTheme.CreateText(root, "CountdownNumber", "", 170, true, Color.white, TextAnchor.MiddleCenter);
            _bigText.rectTransform.anchorMin = new Vector2(0.5f, 0.5f);
            _bigText.rectTransform.anchorMax = new Vector2(0.5f, 0.5f);
            _bigText.rectTransform.sizeDelta = new Vector2(760f, 220f);
            _bigText.rectTransform.anchoredPosition = new Vector2(0f, -12f);
            _bigText.horizontalOverflow = HorizontalWrapMode.Overflow;
            _bigText.verticalOverflow = VerticalWrapMode.Overflow;
            UiTheme.SetOutline(_bigText, Color.black, 6f);
        }

        private void CleanupVisuals()
        {
            if (_uiCanvasGo != null)
            {
                Destroy(_uiCanvasGo);
                _uiCanvasGo = null;
            }
            if (_blackoutSphere != null)
            {
                Destroy(_blackoutSphere);
                _blackoutSphere = null;
            }
            if (_blackoutMat != null)
            {
                Destroy(_blackoutMat);
                _blackoutMat = null;
            }
        }
    }
}
