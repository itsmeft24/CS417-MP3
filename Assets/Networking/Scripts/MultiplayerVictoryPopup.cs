using System;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.UI;

namespace JJK.Networking
{
    /// <summary>
    /// Interactive world-space VR Match Result panel (VICTORY or DEFEAT) shown to both players
    /// at the end of a 1v1 PvP match, with Rematch and Quit buttons driven by VrUiSurface / VrButton.
    /// Respects each player's local GameSettings accessibility theme.
    /// </summary>
    [DisallowMultipleComponent]
    public class MultiplayerVictoryPopup : MonoBehaviour
    {
        public static MultiplayerVictoryPopup Instance { get; private set; }
        public static bool IsOpen => Instance != null && Instance._open;

        public event Action OnRematchClicked;
        public event Action OnQuitClicked;

        [Header("Placement (real-world meters, auto-scaled)")]
        public float distanceMeters = 1.35f;
        public float verticalOffsetMeters = -0.04f;
        public float metersPerPixel = 0.00086f;
        public float recenterAngle = 35f;
        public float followSpeed = 4.5f;

        private const float PanelWidth = 760f;
        private const float PanelHeight = 420f;
        private const float Pad = 36f;

        private GameObject _canvasGo;
        private RectTransform _canvasRect;
        private Transform _xrCamera;
        private float _worldScale = 1f;
        private Vector3 _anchorDir = Vector3.forward;
        private bool _recentering;

        private bool _open;
        private bool _isVictory;
        private string _headline = "VICTORY";
        private string _subtitle = string.Empty;
        private string _statusMessage = string.Empty;
        private bool _rematchDisabled;

        private Text _statusText;
        private VrButton _rematchButton;
        private Text _rematchLabel;

        private void Awake()
        {
            Instance = this;
        }

        private void OnEnable()
        {
            GameSettings.Changed += OnSettingsChanged;
        }

        private void OnDisable()
        {
            GameSettings.Changed -= OnSettingsChanged;
        }

        private void OnDestroy()
        {
            if (Instance == this)
                Instance = null;
            if (_canvasGo != null)
                Destroy(_canvasGo);
        }

        private void OnSettingsChanged(SettingsChange change)
        {
            if (_open && (change & (SettingsChange.Character | SettingsChange.Contrast | SettingsChange.Text)) != 0)
                Rebuild();
        }

        public void ShowVictory(string headline = "VICTORY", string subtitle = "Your opponent has fallen.")
        {
            ShowResult(true, headline, subtitle);
        }

        public void ShowDefeat(string headline = "DEFEAT", string subtitle = "You have fallen.")
        {
            ShowResult(false, headline, subtitle);
        }

        public void ShowResult(bool isVictory, string headline, string subtitle)
        {
            ResolveCamera();
            _isVictory = isVictory;
            _headline = headline;
            _subtitle = subtitle;
            _statusMessage = string.Empty;
            _rematchDisabled = false;
            _open = true;

            if (_xrCamera != null)
            {
                Vector3 fwd = _xrCamera.forward;
                fwd.y = 0f;
                _anchorDir = fwd.sqrMagnitude > 0.001f ? fwd.normalized : Vector3.forward;
            }

            Rebuild();
            SnapInFrontOfPlayer();
        }

        public void SetStatusMessage(string message)
        {
            _statusMessage = message ?? string.Empty;
            if (_statusText != null)
                _statusText.text = _statusMessage;
        }

        public void SetRematchVoted()
        {
            _rematchDisabled = true;
            if (_rematchButton != null)
            {
                _rematchButton.interactable = false;
                _rematchButton.RefreshVisual();
            }
            if (_rematchLabel != null)
                _rematchLabel.text = UiTheme.Caps("Voted Rematch");
        }

        public void Hide()
        {
            _open = false;
            if (_canvasGo != null)
            {
                Destroy(_canvasGo);
                _canvasGo = null;
                _canvasRect = null;
            }
            _statusText = null;
            _rematchButton = null;
            _rematchLabel = null;
        }

        private void Update()
        {
            if (!_open || _canvasGo == null)
                return;

            // Hide temporarily if SettingsMenu is opened so panels don't overlap
            bool shouldShow = !SettingsMenu.IsOpen;
            if (_canvasGo.activeSelf != shouldShow)
                _canvasGo.SetActive(shouldShow);
        }

        private void LateUpdate()
        {
            if (!_open || _canvasRect == null || !_canvasGo.activeSelf)
                return;
            UpdatePlacement();
        }

        private void ResolveCamera()
        {
            var origin = FindAnyObjectByType<XROrigin>();
            if (origin != null)
            {
                _worldScale = Mathf.Max(0.0001f, Mathf.Abs(origin.transform.lossyScale.x));
                if (origin.Camera != null)
                    _xrCamera = origin.Camera.transform;
            }
            if (_xrCamera == null && Camera.main != null)
                _xrCamera = Camera.main.transform;
        }

        private void SnapInFrontOfPlayer()
        {
            if (_xrCamera == null || _canvasRect == null)
                return;
            Vector3 pos = _xrCamera.position + _anchorDir * (distanceMeters * _worldScale)
                          + Vector3.up * (verticalOffsetMeters * _worldScale);
            _canvasRect.position = pos;
            _canvasRect.rotation = Quaternion.LookRotation(_anchorDir, Vector3.up);
        }

        private void UpdatePlacement()
        {
            if (_xrCamera == null)
            {
                ResolveCamera();
                if (_xrCamera == null) return;
            }

            Vector3 headFwd = _xrCamera.forward;
            headFwd.y = 0f;
            if (headFwd.sqrMagnitude > 0.001f)
            {
                headFwd.Normalize();
                float angle = Vector3.Angle(_anchorDir, headFwd);
                if (angle > recenterAngle)
                    _recentering = true;
                if (_recentering)
                {
                    _anchorDir = Vector3.Slerp(_anchorDir, headFwd, 1f - Mathf.Exp(-followSpeed * Time.unscaledDeltaTime));
                    if (Vector3.Angle(_anchorDir, headFwd) < 2f)
                        _recentering = false;
                }
            }

            Vector3 targetPos = _xrCamera.position + _anchorDir * (distanceMeters * _worldScale)
                                + Vector3.up * (verticalOffsetMeters * _worldScale);
            Quaternion targetRot = Quaternion.LookRotation(_anchorDir, Vector3.up);

            float t = 1f - Mathf.Exp(-followSpeed * 1.8f * Time.unscaledDeltaTime);
            _canvasRect.position = Vector3.Lerp(_canvasRect.position, targetPos, t);
            _canvasRect.rotation = Quaternion.Slerp(_canvasRect.rotation, targetRot, t);
        }

        private void Rebuild()
        {
            if (_canvasGo != null)
                Destroy(_canvasGo);

            UiPalette p = UiTheme.Current;
            bool hc = GameSettings.HighContrast;
            Color accentCol = _isVictory
                ? (hc ? UiTheme.HighContrastYellow : new Color(1f, 0.82f, 0.26f, 1f))
                : (hc ? UiTheme.HighContrastYellow : UiTheme.SukunaRed);

            _canvasGo = new GameObject("MultiplayerResult_Canvas", typeof(RectTransform));
            Canvas canvas = _canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.sortingOrder = 190;

            _canvasRect = (RectTransform)_canvasGo.transform;
            _canvasRect.sizeDelta = new Vector2(PanelWidth, PanelHeight);
            _canvasRect.localScale = Vector3.one * (metersPerPixel * _worldScale);
            _canvasGo.AddComponent<VrUiSurface>();

            Image bg = UiTheme.CreateImage(_canvasRect, "PanelBg", p.PanelBg);
            UiTheme.Stretch(bg.rectTransform);
            UiTheme.SetOutline(bg, accentCol, hc ? 4f : 3f);

            Image topBar = UiTheme.CreateImage(_canvasRect, "TopAccent", accentCol);
            UiTheme.SetTopLeft(topBar.rectTransform, 0f, 0f, PanelWidth, 10f);

            Text headlineTxt = UiTheme.CreateText(_canvasRect, "Headline",
                UiTheme.Caps(_headline), 72, true, accentCol, TextAnchor.MiddleCenter);
            UiTheme.SetTopLeft(headlineTxt.rectTransform, Pad, 44f, PanelWidth - Pad * 2f, 88f);
            UiTheme.SetOutline(headlineTxt, Color.black, 3f);

            Text subTxt = UiTheme.CreateText(_canvasRect, "Subtitle",
                _subtitle, 28, false, p.Text, TextAnchor.MiddleCenter);
            UiTheme.SetTopLeft(subTxt.rectTransform, Pad, 140f, PanelWidth - Pad * 2f, 44f);

            _statusText = UiTheme.CreateText(_canvasRect, "Status",
                _statusMessage, 22, false, p.SubText, TextAnchor.MiddleCenter);
            UiTheme.SetTopLeft(_statusText.rectTransform, Pad, 198f, PanelWidth - Pad * 2f, 40f);

            // Buttons: REMATCH (left) | QUIT (right)
            float btnY = 278f;
            float btnH = 82f;
            float gap = 28f;
            float btnW = (PanelWidth - Pad * 2f - gap) * 0.5f;

            _rematchButton = CreateButton(_canvasRect, "Btn_Rematch",
                _rematchDisabled ? UiTheme.Caps("Voted Rematch") : UiTheme.Caps("Rematch"),
                Pad, btnY, btnW, btnH, p, primary: true, out _rematchLabel,
                onClick: () => OnRematchClicked?.Invoke());
            if (_rematchDisabled)
            {
                _rematchButton.interactable = false;
                _rematchButton.RefreshVisual();
            }

            CreateButton(_canvasRect, "Btn_Quit", UiTheme.Caps("Quit"),
                Pad + btnW + gap, btnY, btnW, btnH, p, primary: false, out _,
                onClick: () => OnQuitClicked?.Invoke());

            SnapInFrontOfPlayer();
        }

        private static VrButton CreateButton(
            RectTransform parent, string name, string label,
            float x, float y, float w, float h, UiPalette p, bool primary,
            out Text labelText, Action onClick)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            RectTransform rt = (RectTransform)go.transform;
            UiTheme.SetTopLeft(rt, x, y, w, h);

            Image img = go.AddComponent<Image>();
            img.material = UiTheme.OverlayMaterial;

            labelText = UiTheme.CreateText(rt, "Label", label, 28, true,
                primary ? p.AccentText : p.ButtonText, TextAnchor.MiddleCenter);
            UiTheme.Stretch(labelText.rectTransform);

            VrButton btn = go.AddComponent<VrButton>();
            btn.background = img;
            btn.labels = new[] { labelText };
            btn.ApplyPalette(p, primary: primary);
            btn.onClick = onClick;
            return btn;
        }
    }
}
