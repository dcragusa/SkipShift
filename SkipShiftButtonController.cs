using BBI.Unity.Game;
using Doozy.Engine.UI;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace SkipShift
{
    public class SkipShiftButtonController : MonoBehaviour
    {
        private static readonly AccessTools.FieldRef<JobBoardScreenController, TextMeshProUGUI> sShipNameFieldRef =
            SafeFieldRef<JobBoardScreenController, TextMeshProUGUI>("m_ShipNameField");

        private static readonly AccessTools.FieldRef<JobBoardScreenController, UIButton> sContinueBtnRef =
            SafeFieldRef<JobBoardScreenController, UIButton>("m_ContinueShipButton");

        private static readonly AccessTools.FieldRef<JobBoardScreenController, UIButton> sSelectBtnRef =
            SafeFieldRef<JobBoardScreenController, UIButton>("m_SelectShipButton");

        private static AccessTools.FieldRef<T, TField> SafeFieldRef<T, TField>(string fieldName)
        {
            try { return AccessTools.FieldRefAccess<T, TField>(fieldName); }
            catch { return null; }
        }

        private JobBoardScreenController _board;
        private UIView _jobBoardView;
        private RectTransform _hostRect;
        private GameObject _buttonGo;

        public UIView JobBoardView => _jobBoardView;
        private RectTransform _buttonRect;
        private Button _button;
        private Image _borderImage;
        private Image _fillImage;
        private TextMeshProUGUI _titleText;
        private TextMeshProUGUI _subText;

        private bool _armed;
        private float _armedUntil;
        private bool _needsReposition;
        private bool _loggedLayout;
        private string _lastHiddenReason = string.Empty;

        private static readonly Color ColIdleBg = new Color(0.08f, 0.12f, 0.19f, 0.96f);
        private static readonly Color ColIdleBorder = new Color(0.89f, 0.75f, 0.22f, 0.98f);
        private static readonly Color ColArmedBg = new Color(0.29f, 0.11f, 0.08f, 0.98f);
        private static readonly Color ColArmedBorder = new Color(0.98f, 0.45f, 0.15f, 1f);
        private static readonly Color ColBusyBg = new Color(0.14f, 0.18f, 0.24f, 0.92f);

        public static void AttachAndRefresh(JobBoardScreenController board)
        {
            if (board == null) return;
            var ctrl = board.GetComponent<SkipShiftButtonController>();
            if (ctrl == null)
            {
                ctrl = board.gameObject.AddComponent<SkipShiftButtonController>();
                ctrl.BuildButton(board);
            }

            ctrl._armed = false;
            ctrl._needsReposition = true;
            ctrl.UpdateVisuals();
        }

        public static void RefreshVisuals(JobBoardScreenController board)
        {
            if (board == null) return;
            var ctrl = board.GetComponent<SkipShiftButtonController>();
            if (ctrl != null)
            {
                ctrl._needsReposition = true;
                ctrl.UpdateVisuals();
            }
        }

        private void Update()
        {
            if (_armed && Time.unscaledTime > _armedUntil)
            {
                _armed = false;
                UpdateVisuals();
            }
        }

        private void LateUpdate()
        {
            if (_needsReposition && _buttonGo != null && _buttonGo.activeSelf)
            {
                _needsReposition = false;
                PositionButtonNextToReference();
            }
        }

        private void BuildButton(JobBoardScreenController board)
        {
            _board = board;

            TMP_FontAsset font = null;
            if (sShipNameFieldRef != null)
            {
                var tmp = sShipNameFieldRef(board);
                if (tmp != null) font = tmp.font;
            }

            UIButton refBtn = GetPreferredRefButton(board);
            _jobBoardView = refBtn != null ? refBtn.GetComponentInParent<UIView>() : board.GetComponentInParent<UIView>();
            if (_jobBoardView != null)
            {
                _hostRect = _jobBoardView.GetComponent<RectTransform>();
            }
            if (_hostRect == null && refBtn != null)
            {
                var canvas = refBtn.GetComponentInParent<Canvas>();
                if (canvas != null) _hostRect = canvas.GetComponent<RectTransform>();
            }
            if (_hostRect == null)
            {
                _hostRect = board.GetComponent<RectTransform>();
            }

            _buttonGo = new GameObject("LYNX_SkipShiftButton", typeof(RectTransform));
            _buttonGo.transform.SetParent(_hostRect, false);
            _buttonGo.transform.SetAsLastSibling();

            _buttonRect = _buttonGo.GetComponent<RectTransform>();
            _buttonRect.anchorMin = new Vector2(0.5f, 0.5f);
            _buttonRect.anchorMax = new Vector2(0.5f, 0.5f);
            _buttonRect.pivot = new Vector2(1f, 0.5f);
            _buttonRect.localScale = Vector3.one;
            _buttonRect.localRotation = Quaternion.identity;
            _buttonRect.sizeDelta = new Vector2(345f, 64f);

            var le = _buttonGo.AddComponent<LayoutElement>();
            le.ignoreLayout = true;

            // Outer flat border image
            _borderImage = _buttonGo.AddComponent<Image>();
            _borderImage.color = ColIdleBorder;

            // Inner dark fill inset by 2px on all sides (avoids Outline mesh smear under monitor shaders)
            var fillGo = new GameObject("Fill", typeof(RectTransform));
            fillGo.transform.SetParent(_buttonGo.transform, false);
            var fillRect = fillGo.GetComponent<RectTransform>();
            fillRect.anchorMin = Vector2.zero;
            fillRect.anchorMax = Vector2.one;
            fillRect.offsetMin = new Vector2(2f, 2f);
            fillRect.offsetMax = new Vector2(-2f, -2f);

            _fillImage = fillGo.AddComponent<Image>();
            _fillImage.color = ColIdleBg;

            _button = _buttonGo.AddComponent<Button>();
            _button.targetGraphic = _fillImage;
            _button.onClick.AddListener(OnClicked);

            var vlg = fillGo.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(8, 8, 4, 4);
            vlg.spacing = 1f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = true;

            _titleText = CreateText("Title", fillGo.transform, font, 20f, 15f, 20f, FontStyles.Bold, Color.white);
            _subText = CreateText("Sub", fillGo.transform, font, 14f, 11f, 14f, FontStyles.Normal, new Color(0.75f, 0.85f, 0.94f));

            SetLayerRecursively(_buttonGo, _hostRect.gameObject.layer);
            PositionButtonNextToReference();
        }

        private UIButton GetPreferredRefButton(JobBoardScreenController board)
        {
            UIButton cont = sContinueBtnRef != null ? sContinueBtnRef(board) : null;
            UIButton sel = sSelectBtnRef != null ? sSelectBtnRef(board) : null;

            if (cont != null && cont.gameObject.activeInHierarchy) return cont;
            if (sel != null && sel.gameObject.activeInHierarchy) return sel;
            return cont ?? sel;
        }

        private void PositionButtonNextToReference()
        {
            if (_board == null || _hostRect == null || _buttonRect == null) return;

            UIButton refBtn = GetPreferredRefButton(_board);
            RectTransform refRect = refBtn != null ? refBtn.GetComponent<RectTransform>() : null;

            if (refRect != null)
            {
                var corners = new Vector3[4];
                refRect.GetWorldCorners(corners);
                Vector3 botLeft = _hostRect.InverseTransformPoint(corners[0]);
                Vector3 topLeft = _hostRect.InverseTransformPoint(corners[1]);

                float height = Mathf.Clamp(Mathf.Abs(topLeft.y - botLeft.y), 58f, 72f);
                _buttonRect.anchorMin = new Vector2(0.5f, 0.5f);
                _buttonRect.anchorMax = new Vector2(0.5f, 0.5f);
                _buttonRect.pivot = new Vector2(1f, 0.5f);
                _buttonRect.localScale = Vector3.one;
                _buttonRect.sizeDelta = new Vector2(345f, height);
                _buttonRect.localPosition = new Vector3(botLeft.x - 24f, (botLeft.y + topLeft.y) * 0.5f, 0f);
            }
            else
            {
                _buttonRect.anchorMin = new Vector2(1f, 0f);
                _buttonRect.anchorMax = new Vector2(1f, 0f);
                _buttonRect.pivot = new Vector2(1f, 0f);
                _buttonRect.localScale = Vector3.one;
                _buttonRect.sizeDelta = new Vector2(345f, 64f);
                _buttonRect.anchoredPosition = new Vector2(-320f, 32f);
            }

            if (!_loggedLayout)
            {
                _loggedLayout = true;
                Plugin.Log?.LogInfo(
                    $"SkipShift button mounted on '{_hostRect.name}' (rect={_hostRect.rect}, layer={_hostRect.gameObject.layer}), " +
                    $"localPos={_buttonRect.localPosition}, size={_buttonRect.sizeDelta}");
            }
        }

        private void OnClicked()
        {
            var mgr = SkipShiftManager.Instance;
            if (mgr == null || !mgr.CanSkipShift(_board, out _)) return;

            if (!_armed)
            {
                _armed = true;
                _armedUntil = Time.unscaledTime + 4.0f;
                UpdateVisuals();
                return;
            }

            _armed = false;
            UpdateVisuals();
            mgr.TriggerSkipShift(_board);
        }

        private void UpdateVisuals()
        {
            if (_buttonGo == null) return;
            var mgr = SkipShiftManager.Instance;

            if (mgr == null)
            {
                _buttonGo.SetActive(false);
                return;
            }

            bool simpleRefresh = Plugin.ConfigSettings != null && Plugin.ConfigSettings.SimpleRefresh.Value;

            if (mgr.IsSkipping)
            {
                _buttonGo.SetActive(true);
                _button.interactable = false;
                _fillImage.color = ColBusyBg;
                _borderImage.color = ColIdleBorder;
                _titleText.text = simpleRefresh ? "REFRESHING BOARD..." : "SKIPPING SHIFT...";
                _titleText.color = Color.white;
                _subText.gameObject.SetActive(!simpleRefresh);
                if (!simpleRefresh)
                {
                    _subText.text = "Updating Job Board & LYNX Ledger";
                }
                PositionButtonNextToReference();
                return;
            }

            if (!mgr.CanSkipShift(_board, out string reason))
            {
                if (!string.Equals(_lastHiddenReason, reason))
                {
                    _lastHiddenReason = reason;
                    Plugin.Log?.LogInfo($"SkipShift button hidden: {reason}");
                }
                _buttonGo.SetActive(false);
                return;
            }

            _lastHiddenReason = string.Empty;
            _buttonGo.SetActive(true);
            _buttonGo.transform.SetAsLastSibling();
            _button.interactable = true;
            PositionButtonNextToReference();

            double penalty = Plugin.ConfigSettings != null ? Plugin.ConfigSettings.SickDayPenaltyAmount.Value : 100000.0;
            var profile = PlayerProfileService.Instance?.Profile;
            int remaining = profile != null ? profile.RemainingShiftsTillBoardRefresh : 1;

            _subText.gameObject.SetActive(!simpleRefresh);

            if (_armed)
            {
                _fillImage.color = ColArmedBg;
                _borderImage.color = ColArmedBorder;
                _titleText.text = simpleRefresh ? "CONFIRM REFRESH?" : "CONFIRM SICK DAY?";
                _titleText.color = new Color(0.98f, 0.80f, 0.25f);
                if (!simpleRefresh)
                {
                    _subText.text = $"Charges Hab Rent + ${penalty:N0}";
                }
            }
            else
            {
                _fillImage.color = ColIdleBg;
                _borderImage.color = ColIdleBorder;
                _titleText.text = simpleRefresh ? "REFRESH BOARD" : "SICK DAY (SKIP SHIFT)";
                _titleText.color = Color.white;
                if (!simpleRefresh)
                {
                    string refreshNote = remaining <= 1 ? "Refreshes board!" : $"Refresh in {remaining}";
                    _subText.text = $"Rent + ${penalty:N0}  •  {refreshNote}";
                }
            }
        }

        private static void SetLayerRecursively(GameObject go, int layer)
        {
            if (go == null) return;
            go.layer = layer;
            for (int i = 0; i < go.transform.childCount; i++)
            {
                SetLayerRecursively(go.transform.GetChild(i).gameObject, layer);
            }
        }

        private static TextMeshProUGUI CreateText(string name, Transform parent, TMP_FontAsset font, float size, float minSize, float maxSize, FontStyles style, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var tmp = go.AddComponent<TextMeshProUGUI>();
            if (font != null) tmp.font = font;
            tmp.fontSize = size;
            tmp.enableAutoSizing = true;
            tmp.fontSizeMin = minSize;
            tmp.fontSizeMax = maxSize;
            tmp.fontStyle = style;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.color = color;
            tmp.enableWordWrapping = false;
            return tmp;
        }
    }
}
