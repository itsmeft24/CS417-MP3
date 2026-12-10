using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.UI;

namespace JJK.Networking
{
    /// <summary>
    /// Head-locked HUD-styled Victory notification displayed to the surviving player when their
    /// opponent is defeated in 1v1 multiplayer. Respects each player's local GameSettings accessibility theme.
    /// </summary>
    public class MultiplayerVictoryPopup : MonoBehaviour
    {
        [Header("Placement (Camera-Local Meters)")]
        public Vector3 cameraLocalOffsetMeters = new Vector3(0f, 0.04f, 0.90f);
        public float metersPerPixel = 0.00062f;
        public float displayDurationSeconds = 6.0f;

        private GameObject _canvasGo;
        private CanvasGroup _group;
        private float _timer;
        private bool _showing;

        public void ShowVictory(string headline = "VICTORY", string subtitle = "Your opponent has fallen.")
        {
            Build(headline, subtitle);
            _timer = displayDurationSeconds;
            _showing = true;
        }

        private void OnDestroy()
        {
            if (_canvasGo != null)
                Destroy(_canvasGo);
        }

        private void Update()
        {
            if (!_showing || _group == null)
                return;

            _timer -= Time.unscaledDeltaTime;
            if (_timer <= 0f)
            {
                _showing = false;
                if (_canvasGo != null)
                    Destroy(_canvasGo);
                return;
            }

            float fadeIn = Mathf.Clamp01((displayDurationSeconds - _timer) / 0.25f);
            float fadeOut = Mathf.Clamp01(_timer / 0.4f);
            _group.alpha = Mathf.Min(fadeIn, fadeOut);
        }

        private void Build(string headline, string subtitle)
        {
            if (_canvasGo != null)
                Destroy(_canvasGo);

            Transform cam = null;
            var origin = FindAnyObjectByType<XROrigin>();
            if (origin != null && origin.Camera != null) cam = origin.Camera.transform;
            if (cam == null && Camera.main != null) cam = Camera.main.transform;

            bool hc = GameSettings.HighContrast;
            Color panelCol = hc ? Color.black : new Color(0.14f, 0.14f, 0.16f, 0.95f);
            Color goldCol = hc ? UiTheme.HighContrastYellow : new Color(1f, 0.82f, 0.26f, 1f);

            _canvasGo = new GameObject("MultiplayerVictory_Canvas", typeof(RectTransform));
            if (cam != null)
            {
                _canvasGo.transform.SetParent(cam, false);
                _canvasGo.transform.localPosition = cameraLocalOffsetMeters;
                _canvasGo.transform.localRotation = Quaternion.identity;
            }

            Canvas canvas = _canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.sortingOrder = 180;
            _group = _canvasGo.AddComponent<CanvasGroup>();
            _group.alpha = 0f;
            _group.interactable = false;
            _group.blocksRaycasts = false;

            const float w = 480f;
            const float h = 156f;
            RectTransform root = (RectTransform)_canvasGo.transform;
            root.sizeDelta = new Vector2(w, h);
            float s = metersPerPixel * (GameSettings.LegibleText ? 1.2f : 1f);
            root.localScale = Vector3.one * s;

            SlantedBarGraphic panel = UiTheme.CreateSlanted(root, "Panel", panelCol, -18f);
            UiTheme.Stretch(panel.rectTransform);
            UiTheme.SetOutline(panel, goldCol, hc ? 4f : 2.5f);

            float y = 24f;
            y += UiTheme.CreateFittedText(root, "Headline", UiTheme.Caps(headline), 46, true, goldCol, 24f, y, w - 48f, out _, TextAnchor.UpperCenter) + 10f;
            UiTheme.CreateFittedText(root, "Subtitle", subtitle, 22, false, Color.white, 24f, y, w - 48f, out _, TextAnchor.UpperCenter);
        }
    }
}
