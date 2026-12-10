using System;
using System.Collections.Generic;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.UI;

namespace JJK.Networking
{
    /// <summary>
    /// World-space VR LAN Lobby menu built with VrUiSurface / VrButton / UiTheme.
    ///  - Left side: Room Name input + built-in VR Software QWERTY Keyboard + Create Room button.
    ///  - Right side: Live list of discovered LAN lobbies with exactly 1 player.
    ///  - Waiting screen for host while broadcasting until an opponent joins.
    /// </summary>
    [DisallowMultipleComponent]
    public class MultiplayerLobbyMenu : MonoBehaviour
    {
        public static MultiplayerLobbyMenu Instance { get; private set; }
        public static bool IsOpen => Instance != null && Instance._open;

        public event Action<string> OnCreateRoomRequested;
        public event Action<DiscoveredLanRoom> OnJoinRoomRequested;
        public event Action<string> OnDirectJoinIpRequested;
        public event Action OnCancelHostRequested;

        [Header("Placement (real-world meters, auto-scaled)")]
        public float distanceMeters = 1.42f;
        public float verticalOffsetMeters = -0.08f;
        public float metersPerPixel = 0.00086f;
        public float recenterAngle = 40f;
        public float followSpeed = 4.5f;

        private const float PanelWidth = 1280f;
        private const float PanelHeight = 760f;
        private const float Pad = 36f;
        private const int MaxRoomNameLength = 20;
        private const int MaxVisibleRooms = 6;

        private enum MenuMode { BrowseAndCreate, WaitingForOpponent, Connecting }

        private Canvas _canvas;
        private RectTransform _canvasRect;
        private Transform _xrCamera;
        private float _worldScale = 1f;
        private Vector3 _anchorDir = Vector3.forward;
        private bool _recentering;

        private bool _open;
        private bool _dirty;
        private MenuMode _mode = MenuMode.BrowseAndCreate;
        private string _roomNameInput = string.Empty;
        private string _statusMessage = string.Empty;

        // Live references updated without full rebuild
        private Text _inputValueText;
        private VrButton _createButton;
        private VrButton _directJoinButton;
        private Text _waitingDotsText;
        private Text _emptyRoomsText;
        private readonly List<RoomRowWidgets> _roomRows = new List<RoomRowWidgets>(MaxVisibleRooms);
        private readonly List<DiscoveredLanRoom> _displayedRooms = new List<DiscoveredLanRoom>(MaxVisibleRooms);

        private struct RoomRowWidgets
        {
            public GameObject Root;
            public VrButton Button;
            public Text NameText;
            public Text MetaText;
            public int BoundIndex;
        }

        private static readonly string[][] KeyboardRows =
        {
            new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9", "0" },
            new[] { "Q", "W", "E", "R", "T", "Y", "U", "I", "O", "P" },
            new[] { "A", "S", "D", "F", "G", "H", "J", "K", "L" },
            new[] { "Z", "X", "C", "V", "B", "N", "M", ".", "-" }
        };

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
            if (_canvas != null)
                Destroy(_canvas.gameObject);
        }

        private void OnSettingsChanged(SettingsChange change)
        {
            if ((change & (SettingsChange.Character | SettingsChange.Contrast | SettingsChange.Text)) != 0)
                _dirty = true;
        }

        public void Open()
        {
            ResolveCamera();
            _open = true;
            _mode = MenuMode.BrowseAndCreate;
            _statusMessage = string.Empty;
            _dirty = true;

            if (_xrCamera != null)
            {
                Vector3 fwd = _xrCamera.forward;
                fwd.y = 0f;
                _anchorDir = fwd.sqrMagnitude > 0.001f ? fwd.normalized : Vector3.forward;
            }

            Rebuild();
            SnapInFrontOfPlayer();
        }

        public void Close()
        {
            _open = false;
            if (_canvas != null)
                _canvas.gameObject.SetActive(false);
        }

        public void ShowWaitingForOpponent(string roomName)
        {
            _roomNameInput = roomName;
            _mode = MenuMode.WaitingForOpponent;
            _statusMessage = $"Broadcasting on LAN ({LanLobbyDiscovery.GetLocalIPv4Address()})  •  1 / 2 Players";
            _dirty = true;
        }

        public void ShowConnecting(string message)
        {
            _mode = MenuMode.Connecting;
            _statusMessage = message;
            _dirty = true;
        }

        public void ShowBrowseWithStatus(string statusMessage = "")
        {
            _mode = MenuMode.BrowseAndCreate;
            _statusMessage = statusMessage;
            _dirty = true;
        }

        /// <summary>Updates the visible join list (caller passes rooms filtered to PlayerCount == 1).</summary>
        public void SetDiscoveredRooms(IReadOnlyList<DiscoveredLanRoom> rooms)
        {
            _displayedRooms.Clear();
            if (rooms != null)
            {
                int count = Mathf.Min(rooms.Count, MaxVisibleRooms);
                for (int i = 0; i < count; i++)
                    _displayedRooms.Add(rooms[i]);
            }

            RefreshRoomRows();
        }

        private void Update()
        {
            if (!_open)
                return;

            // Hide temporarily if player opens SettingsMenu so the two panels never fight
            if (_canvas != null)
            {
                bool shouldShow = !SettingsMenu.IsOpen;
                if (_canvas.gameObject.activeSelf != shouldShow)
                    _canvas.gameObject.SetActive(shouldShow);
                if (!shouldShow)
                    return;
            }

            if (_dirty || _canvas == null)
                Rebuild();

            if (_mode == MenuMode.BrowseAndCreate && _inputValueText != null)
            {
                bool caret = ((int)(Time.unscaledTime * 2f) % 2) == 0;
                if (string.IsNullOrEmpty(_roomNameInput))
                    _inputValueText.text = caret ? "|" : "Enter room name...";
                else
                    _inputValueText.text = caret ? (_roomNameInput + "|") : _roomNameInput;
            }

            if ((_mode == MenuMode.WaitingForOpponent || _mode == MenuMode.Connecting) && _waitingDotsText != null)
            {
                int dots = ((int)(Time.unscaledTime * 2.5f) % 4);
                _waitingDotsText.text = new string('.', dots);
            }
        }

        private void LateUpdate()
        {
            if (!_open || _canvas == null || !_canvas.gameObject.activeSelf)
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

        // ------------------------------------------------------------------ UI Builder

        private void Rebuild()
        {
            _dirty = false;
            _roomRows.Clear();
            _inputValueText = null;
            _createButton = null;
            _waitingDotsText = null;
            _emptyRoomsText = null;

            if (_canvas != null)
                Destroy(_canvas.gameObject);

            UiPalette p = UiTheme.Current;

            var go = new GameObject("MultiplayerLobby_Canvas", typeof(RectTransform));
            _canvas = go.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.WorldSpace;
            _canvas.sortingOrder = 160;

            _canvasRect = (RectTransform)go.transform;
            _canvasRect.sizeDelta = new Vector2(PanelWidth, PanelHeight);
            _canvasRect.localScale = Vector3.one * (metersPerPixel * _worldScale);
            go.AddComponent<VrUiSurface>();

            // Panel background
            Image bg = UiTheme.CreateImage(_canvasRect, "PanelBg", p.PanelBg);
            UiTheme.Stretch(bg.rectTransform);
            UiTheme.SetOutline(bg, p.PanelBorder, p.UseOutlines ? 4f : 2.5f);

            // Top accent stripe
            Image accentBar = UiTheme.CreateImage(_canvasRect, "AccentTop", p.Accent);
            UiTheme.SetTopLeft(accentBar.rectTransform, 0f, 0f, PanelWidth, 8f);

            // Header
            Text title = UiTheme.CreateText(_canvasRect, "Title",
                UiTheme.Caps("Shibuya 1v1 Duel — LAN Lobby"), 34, true, p.Text, TextAnchor.MiddleLeft);
            UiTheme.SetTopLeft(title.rectTransform, Pad, 22f, 820f, 46f);

            string vesselName = GameSettings.Character == PlayableCharacter.Gojo ? "Gojo Satoru" : "Ryomen Sukuna";
            Text meta = UiTheme.CreateText(_canvasRect, "LocalInfo",
                $"Vessel: {vesselName}  |  IP: {LanLobbyDiscovery.GetLocalIPv4Address()}",
                20, false, p.SubText, TextAnchor.MiddleRight);
            UiTheme.SetTopLeft(meta.rectTransform, PanelWidth - 460f - Pad, 28f, 460f, 36f);

            Image divider = UiTheme.CreateImage(_canvasRect, "HeaderDivider", p.Divider);
            UiTheme.SetTopLeft(divider.rectTransform, Pad, 78f, PanelWidth - Pad * 2f, 2f);

            if (_mode == MenuMode.BrowseAndCreate)
                BuildBrowseAndCreateBody(p);
            else
                BuildStatusBody(p);

            SnapInFrontOfPlayer();
        }

        private void BuildBrowseAndCreateBody(UiPalette p)
        {
            float contentTop = 98f;
            float leftX = Pad;
            float leftW = 660f;
            float rightX = leftX + leftW + 34f;
            float rightW = PanelWidth - rightX - Pad;

            // ---- LEFT COLUMN: Create Room + Software Keyboard ----
            Text createHdr = UiTheme.CreateText(_canvasRect, "CreateHeader",
                UiTheme.Caps("Create a Room"), 24, true, p.Accent, TextAnchor.MiddleLeft);
            UiTheme.SetTopLeft(createHdr.rectTransform, leftX, contentTop, leftW, 32f);

            // Room name input box
            float inputY = contentTop + 40f;
            Image inputBg = UiTheme.CreateImage(_canvasRect, "RoomNameBox", new Color(0.06f, 0.06f, 0.08f, 1f));
            UiTheme.SetTopLeft(inputBg.rectTransform, leftX, inputY, leftW, 56f);
            UiTheme.SetOutline(inputBg, p.PanelBorder, 2f);

            _inputValueText = UiTheme.CreateText(inputBg.rectTransform, "RoomNameText",
                string.IsNullOrEmpty(_roomNameInput) ? "Enter room name..." : _roomNameInput,
                26, false, p.Text, TextAnchor.MiddleLeft);
            UiTheme.SetTopLeft(_inputValueText.rectTransform, 18f, 4f, leftW - 36f, 48f);

            // Software Keyboard
            float kbTop = inputY + 72f;
            float keyH = 58f;
            float keyGap = 8f;

            for (int r = 0; r < KeyboardRows.Length; r++)
            {
                string[] row = KeyboardRows[r];
                int cols = row.Length;
                float keyW = (leftW - keyGap * (cols - 1)) / cols;
                float rowY = kbTop + r * (keyH + keyGap);

                for (int c = 0; c < cols; c++)
                {
                    string ch = row[c];
                    float kx = leftX + c * (keyW + keyGap);
                    CreateKeyButton(_canvasRect, $"Key_{ch}", ch, kx, rowY, keyW, keyH, p, () => AppendChar(ch));
                }
            }

            // Bottom keyboard control row: SPACE | BACKSPACE | CLEAR
            float ctrlY = kbTop + KeyboardRows.Length * (keyH + keyGap);
            float spaceW = leftW * 0.48f;
            float bkspW = leftW * 0.27f;
            float clearW = leftW - spaceW - bkspW - keyGap * 2f;

            CreateKeyButton(_canvasRect, "Key_Space", "SPACE", leftX, ctrlY, spaceW, keyH, p, () => AppendChar(" "));
            CreateKeyButton(_canvasRect, "Key_Bksp", "BKSP", leftX + spaceW + keyGap, ctrlY, bkspW, keyH, p, BackspaceChar);
            CreateKeyButton(_canvasRect, "Key_Clear", "CLEAR", leftX + spaceW + bkspW + keyGap * 2f, ctrlY, clearW, keyH, p, ClearRoomName);

            // Create Room + Direct IP Join CTA buttons
            float ctaY = ctrlY + keyH + 20f;
            float createW = leftW * 0.62f;
            float directW = leftW - createW - 12f;
            _createButton = CreateActionButton(_canvasRect, "Btn_CreateRoom", UiTheme.Caps("Create Room"),
                leftX, ctaY, createW, 64f, p, primary: true, onClick: HandleCreateRoomClicked);
            _directJoinButton = CreateActionButton(_canvasRect, "Btn_DirectJoinIp", UiTheme.Caps("Join By IP"),
                leftX + createW + 12f, ctaY, directW, 64f, p, primary: false, onClick: HandleDirectJoinIpClicked);
            UpdateCreateButtonState();

            if (!string.IsNullOrEmpty(_statusMessage))
            {
                Text status = UiTheme.CreateText(_canvasRect, "StatusMsg", _statusMessage, 18, false, p.SubText, TextAnchor.MiddleLeft);
                UiTheme.SetTopLeft(status.rectTransform, leftX, ctaY + 70f, leftW, 28f);
            }

            // Vertical divider
            Image vDiv = UiTheme.CreateImage(_canvasRect, "ColDivider", p.Divider);
            UiTheme.SetTopLeft(vDiv.rectTransform, leftX + leftW + 16f, contentTop, 2f, PanelHeight - contentTop - Pad);

            // ---- RIGHT COLUMN: Join Active Room (1/2 players only) ----
            Text joinHdr = UiTheme.CreateText(_canvasRect, "JoinHeader",
                UiTheme.Caps("Join Active Room (1/2 Players)"), 24, true, p.Accent, TextAnchor.MiddleLeft);
            UiTheme.SetTopLeft(joinHdr.rectTransform, rightX, contentTop, rightW, 32f);

            _emptyRoomsText = UiTheme.CreateText(_canvasRect, "EmptyRooms",
                "Searching local network for open 1-player rooms...",
                20, false, p.SubText, TextAnchor.MiddleCenter);
            UiTheme.SetTopLeft(_emptyRoomsText.rectTransform, rightX + 12f, contentTop + 160f, rightW - 24f, 80f);

            float rowH = 82f;
            float rowGap = 12f;
            float listTop = contentTop + 44f;

            for (int i = 0; i < MaxVisibleRooms; i++)
            {
                int slotIndex = i;
                float ry = listTop + i * (rowH + rowGap);
                var rowGo = new GameObject($"RoomRow_{i}", typeof(RectTransform));
                rowGo.transform.SetParent(_canvasRect, false);
                RectTransform rowRt = (RectTransform)rowGo.transform;
                UiTheme.SetTopLeft(rowRt, rightX, ry, rightW, rowH);

                Image rowBg = rowGo.AddComponent<Image>();
                rowBg.color = p.ButtonBg;
                rowBg.material = UiTheme.OverlayMaterial;

                Text nameTxt = UiTheme.CreateText(rowRt, "RoomName", "", 24, true, p.ButtonText, TextAnchor.MiddleLeft);
                UiTheme.SetTopLeft(nameTxt.rectTransform, 18f, 8f, rightW - 120f, 34f);

                Text metaTxt = UiTheme.CreateText(rowRt, "RoomMeta", "", 17, false, p.SubText, TextAnchor.MiddleLeft);
                UiTheme.SetTopLeft(metaTxt.rectTransform, 18f, 44f, rightW - 120f, 28f);

                Text joinTag = UiTheme.CreateText(rowRt, "JoinBadge", UiTheme.Caps("JOIN"), 20, true, p.Accent, TextAnchor.MiddleRight);
                UiTheme.SetTopLeft(joinTag.rectTransform, rightW - 108f, 0f, 90f, rowH);

                VrButton btn = rowGo.AddComponent<VrButton>();
                btn.background = rowBg;
                btn.labels = new[] { nameTxt, metaTxt };
                btn.ApplyPalette(p, primary: false);
                btn.onClick = () => HandleJoinRoomClicked(slotIndex);

                rowGo.SetActive(false);

                _roomRows.Add(new RoomRowWidgets
                {
                    Root = rowGo,
                    Button = btn,
                    NameText = nameTxt,
                    MetaText = metaTxt,
                    BoundIndex = slotIndex
                });
            }

            RefreshRoomRows();
        }

        private void BuildStatusBody(UiPalette p)
        {
            bool isWaiting = _mode == MenuMode.WaitingForOpponent;
            string heading = isWaiting
                ? UiTheme.Caps("Room Open — Waiting for Opponent")
                : UiTheme.Caps("Joining Match");

            Text h = UiTheme.CreateText(_canvasRect, "WaitTitle", heading, 36, true, p.Accent, TextAnchor.MiddleCenter);
            UiTheme.SetTopLeft(h.rectTransform, Pad, 190f, PanelWidth - Pad * 2f, 54f);

            if (!string.IsNullOrEmpty(_roomNameInput))
            {
                Text roomTxt = UiTheme.CreateText(_canvasRect, "RoomBanner", $"\"{_roomNameInput}\"", 46, true, p.Text, TextAnchor.MiddleCenter);
                UiTheme.SetTopLeft(roomTxt.rectTransform, Pad, 270f, PanelWidth - Pad * 2f, 66f);
            }

            Text sub = UiTheme.CreateText(_canvasRect, "WaitSub", _statusMessage, 24, false, p.SubText, TextAnchor.MiddleCenter);
            UiTheme.SetTopLeft(sub.rectTransform, Pad, 360f, PanelWidth - Pad * 2f, 44f);

            _waitingDotsText = UiTheme.CreateText(_canvasRect, "WaitDots", "...", 40, true, p.Accent, TextAnchor.MiddleCenter);
            UiTheme.SetTopLeft(_waitingDotsText.rectTransform, Pad, 412f, PanelWidth - Pad * 2f, 52f);

            if (isWaiting)
            {
                CreateActionButton(_canvasRect, "Btn_CancelRoom", UiTheme.Caps("Cancel Room"),
                    (PanelWidth - 340f) * 0.5f, 520f, 340f, 68f, p, primary: false,
                    onClick: () => OnCancelHostRequested?.Invoke());
            }
        }

        private void RefreshRoomRows()
        {
            if (_mode != MenuMode.BrowseAndCreate)
                return;

            if (_emptyRoomsText != null)
                _emptyRoomsText.gameObject.SetActive(_displayedRooms.Count == 0);

            for (int i = 0; i < _roomRows.Count; i++)
            {
                RoomRowWidgets row = _roomRows[i];
                if (row.Root == null)
                    continue;

                if (i < _displayedRooms.Count)
                {
                    DiscoveredLanRoom room = _displayedRooms[i];
                    string hostVessel = room.HostCharacter == PlayableCharacter.Gojo ? "Gojo Satoru" : "Ryomen Sukuna";
                    row.NameText.text = room.RoomName;
                    row.MetaText.text = $"{hostVessel}  •  {room.HostIp}  •  1/2";
                    row.Root.SetActive(true);
                }
                else
                {
                    row.Root.SetActive(false);
                }
            }
        }

        private void AppendChar(string ch)
        {
            if (_roomNameInput.Length >= MaxRoomNameLength)
                return;
            // Don't allow leading spaces
            if (ch == " " && _roomNameInput.Length == 0)
                return;
            _roomNameInput += ch;
            UpdateCreateButtonState();
        }

        private void BackspaceChar()
        {
            if (_roomNameInput.Length == 0)
                return;
            _roomNameInput = _roomNameInput.Substring(0, _roomNameInput.Length - 1);
            UpdateCreateButtonState();
        }

        private void ClearRoomName()
        {
            _roomNameInput = string.Empty;
            UpdateCreateButtonState();
        }

        private void UpdateCreateButtonState()
        {
            string trimmed = _roomNameInput.Trim();
            if (_createButton != null)
            {
                _createButton.interactable = !string.IsNullOrEmpty(trimmed);
                _createButton.RefreshVisual();
            }
            if (_directJoinButton != null)
            {
                bool isIp = System.Net.IPAddress.TryParse(trimmed, out var ip) &&
                            ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;
                _directJoinButton.interactable = isIp;
                _directJoinButton.RefreshVisual();
            }
        }

        private void HandleCreateRoomClicked()
        {
            string trimmed = _roomNameInput.Trim();
            if (string.IsNullOrEmpty(trimmed))
                return;
            OnCreateRoomRequested?.Invoke(trimmed);
        }

        private void HandleDirectJoinIpClicked()
        {
            string trimmed = _roomNameInput.Trim();
            if (System.Net.IPAddress.TryParse(trimmed, out var ip) &&
                ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            {
                OnDirectJoinIpRequested?.Invoke(trimmed);
            }
        }

        private void HandleJoinRoomClicked(int slotIndex)
        {
            if (slotIndex < 0 || slotIndex >= _displayedRooms.Count)
                return;
            OnJoinRoomRequested?.Invoke(_displayedRooms[slotIndex]);
        }

        private static VrButton CreateKeyButton(
            RectTransform parent, string name, string label,
            float x, float y, float w, float h, UiPalette p, Action onClick)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            RectTransform rt = (RectTransform)go.transform;
            UiTheme.SetTopLeft(rt, x, y, w, h);

            Image img = go.AddComponent<Image>();
            img.material = UiTheme.OverlayMaterial;
            Text txt = UiTheme.CreateText(rt, "Label", label, 22, true, p.ButtonText, TextAnchor.MiddleCenter);
            UiTheme.Stretch(txt.rectTransform);

            VrButton btn = go.AddComponent<VrButton>();
            btn.background = img;
            btn.labels = new[] { txt };
            btn.ApplyPalette(p, primary: false);
            btn.onClick = onClick;
            return btn;
        }

        private static VrButton CreateActionButton(
            RectTransform parent, string name, string label,
            float x, float y, float w, float h, UiPalette p, bool primary, Action onClick)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            RectTransform rt = (RectTransform)go.transform;
            UiTheme.SetTopLeft(rt, x, y, w, h);

            Image img = go.AddComponent<Image>();
            img.material = UiTheme.OverlayMaterial;
            Text txt = UiTheme.CreateText(rt, "Label", label, 26, true, primary ? p.AccentText : p.ButtonText, TextAnchor.MiddleCenter);
            UiTheme.Stretch(txt.rectTransform);

            VrButton btn = go.AddComponent<VrButton>();
            btn.background = img;
            btn.labels = new[] { txt };
            btn.ApplyPalette(p, primary: primary);
            btn.onClick = onClick;
            return btn;
        }
    }
}
