using System.Collections.Generic;
using TMPro;
using UniVRM10;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

namespace MathMentor.Avatar
{
    // vrmtest + Mixamo 클립을 버튼으로 하나씩 재생하는 디버그 랩.
    // UI는 Hierarchy의 VrmAnimLabCanvas (SerializeField). 메뉴 MathMentor/Rebuild VRM Anim Lab UI Into Scene.
    public class VrmAnimLabController : MonoBehaviour
    {
        private static readonly Color Panel = new Color(0.12f, 0.14f, 0.18f, 0.92f);
        private static readonly Color Accent = new Color(0.22f, 0.48f, 0.88f, 1f);
        private static readonly Color Danger = new Color(0.72f, 0.28f, 0.28f, 1f);
        private static readonly Color Ink = new Color(0.95f, 0.96f, 0.98f, 1f);
        private static readonly Color Muted = new Color(0.70f, 0.74f, 0.80f, 1f);

        private static readonly string[] EmotionOrder =
        {
            AvatarEmotions.Idle,
            AvatarEmotions.Thinking,
            AvatarEmotions.Teaching,
            AvatarEmotions.Happy,
            AvatarEmotions.Concerned,
            AvatarEmotions.Angry,
        };

        private static readonly string[] EmotionLabels =
        {
            "Idle 대기",
            "Thinking 생각",
            "Teaching 설명",
            "Happy 기쁨",
            "Concerned 걱정",
            "Angry 화남",
        };

        [Header("Systems")]
        [SerializeField] private AvatarController[] compareAvatars;
        [SerializeField] private AvatarClipSet clipSet;
        [SerializeField] private TMP_FontAsset uiFont;
        [SerializeField] private AvatarPlaybackMode playbackMode = AvatarPlaybackMode.AnimatorController;

        [Header("UI")]
        [SerializeField] private Canvas labCanvas;
        [SerializeField] private TextMeshProUGUI titleText;
        [SerializeField] private TextMeshProUGUI statusText;
        [SerializeField] private Button[] emotionButtons;
        [SerializeField] private Button stopButton;
        [SerializeField] private Toggle playableModeToggle;
        [SerializeField] private Toggle autoIdleToggle;
        [SerializeField] private Toggle pinHipsToggle;
        [SerializeField] private Toggle vrmRuntimeToggle;

        [Header("Build")]
        [SerializeField] private bool rebuildOnAwake;

        private string lastEmotion = "-";

        private void Awake()
        {
            if (rebuildOnAwake)
            {
                RebuildUi();
            }

            ResolveRefs();
            EnsureEventSystem();
            WireUiListeners();
            ApplyToggleDefaults();
            RefreshStatus("vrmtest vs SampleModel — 한 사이클 후 Idle로 CrossFade. 토글로 끌 수 있음.");
        }

        public void RebuildUi()
        {
            ResolveRefs();

            Transform existing = transform.Find("VrmAnimLabCanvas");
            if (existing != null)
            {
                DestroyImmediate(existing.gameObject);
            }

            labCanvas = null;
            titleText = null;
            statusText = null;
            emotionButtons = null;
            stopButton = null;
            playableModeToggle = null;
            autoIdleToggle = null;
            pinHipsToggle = null;
            vrmRuntimeToggle = null;

            BuildCanvas();
            WireUiListeners();
            ApplyToggleDefaults();
            RefreshStatus("vrmtest vs SampleModel — 한 사이클 후 Idle로 CrossFade. 토글로 끌 수 있음.");
        }

        public void PlayEmotion(string emotion)
        {
            ResolveRefs();
            if (compareAvatars == null || compareAvatars.Length == 0)
            {
                RefreshStatus("AvatarController 없음");
                return;
            }

            lastEmotion = emotion;
            for (int i = 0; i < compareAvatars.Length; i++)
            {
                AvatarController avatar = compareAvatars[i];
                if (avatar == null)
                {
                    continue;
                }

                avatar.PlaybackMode = playbackMode;
                avatar.PlayEmotion(emotion);
            }

            AnimationClip clip = clipSet != null ? clipSet.GetClip(emotion) : null;
            string clipName = clip != null ? clip.name : "(no clip)";
            float length = clip != null ? clip.length : 0f;
            RefreshStatus($"▶ {emotion}  mode={playbackMode}  clip={clipName}  {length:F2}s");
        }

        public void StopPlayback()
        {
            ResolveRefs();
            if (compareAvatars == null)
            {
                return;
            }

            for (int i = 0; i < compareAvatars.Length; i++)
            {
                if (compareAvatars[i] != null)
                {
                    compareAvatars[i].StopPlayback();
                }
            }

            RefreshStatus("■ Stop (그래프/Animator 정지)");
        }

        private void ResolveRefs()
        {
            if (compareAvatars == null || compareAvatars.Length == 0)
            {
                compareAvatars = GetComponentsInChildren<AvatarController>(true);
            }

            if (compareAvatars != null && compareAvatars.Length > 0 && clipSet == null)
            {
                clipSet = compareAvatars[0].ClipSet;
            }

            if (labCanvas == null)
            {
                Transform canvasTransform = transform.Find("VrmAnimLabCanvas");
                if (canvasTransform != null)
                {
                    labCanvas = canvasTransform.GetComponent<Canvas>();
                }
            }
        }

        private void WireUiListeners()
        {
            if (emotionButtons != null)
            {
                for (int i = 0; i < emotionButtons.Length && i < EmotionOrder.Length; i++)
                {
                    Button button = emotionButtons[i];
                    if (button == null)
                    {
                        continue;
                    }

                    string emotion = EmotionOrder[i];
                    button.onClick.RemoveAllListeners();
                    button.onClick.AddListener(() => PlayEmotion(emotion));
                }
            }

            if (stopButton != null)
            {
                stopButton.onClick.RemoveAllListeners();
                stopButton.onClick.AddListener(StopPlayback);
            }

            if (playableModeToggle != null)
            {
                playableModeToggle.onValueChanged.RemoveAllListeners();
                playableModeToggle.onValueChanged.AddListener(OnPlaybackModeChanged);
            }

            if (autoIdleToggle != null)
            {
                autoIdleToggle.onValueChanged.RemoveAllListeners();
                autoIdleToggle.onValueChanged.AddListener(OnAutoIdleChanged);
            }

            if (pinHipsToggle != null)
            {
                pinHipsToggle.onValueChanged.RemoveAllListeners();
                pinHipsToggle.onValueChanged.AddListener(OnPinHipsChanged);
            }

            if (vrmRuntimeToggle != null)
            {
                vrmRuntimeToggle.onValueChanged.RemoveAllListeners();
                vrmRuntimeToggle.onValueChanged.AddListener(OnVrmRuntimeChanged);
            }
        }

        private void ApplyToggleDefaults()
        {
            if (compareAvatars == null || compareAvatars.Length == 0)
            {
                return;
            }

            if (playableModeToggle != null)
            {
                playableModeToggle.SetIsOnWithoutNotify(playbackMode == AvatarPlaybackMode.PlayableGraph);
            }

            AvatarController first = compareAvatars[0];
            if (autoIdleToggle != null && first != null)
            {
                autoIdleToggle.SetIsOnWithoutNotify(first.AutoReturnToIdle);
            }

            if (pinHipsToggle != null && first != null)
            {
                pinHipsToggle.SetIsOnWithoutNotify(first.PinHips);
            }

            if (vrmRuntimeToggle != null)
            {
                bool anyLateUpdate = false;
                for (int i = 0; i < compareAvatars.Length; i++)
                {
                    if (compareAvatars[i] == null)
                    {
                        continue;
                    }

                    Vrm10Instance instance = compareAvatars[i].GetComponentInChildren<Vrm10Instance>(true);
                    if (instance != null && instance.UpdateType == Vrm10Instance.UpdateTypes.LateUpdate)
                    {
                        anyLateUpdate = true;
                        break;
                    }
                }

                vrmRuntimeToggle.SetIsOnWithoutNotify(anyLateUpdate);
            }
        }

        private void OnPlaybackModeChanged(bool usePlayableGraph)
        {
            playbackMode = usePlayableGraph
                ? AvatarPlaybackMode.PlayableGraph
                : AvatarPlaybackMode.AnimatorController;

            if (compareAvatars == null)
            {
                return;
            }

            for (int i = 0; i < compareAvatars.Length; i++)
            {
                if (compareAvatars[i] != null)
                {
                    compareAvatars[i].PlaybackMode = playbackMode;
                }
            }

            RefreshStatus($"재생 방식 = {playbackMode}");
        }

        private void OnAutoIdleChanged(bool enabled)
        {
            ApplyToAllAvatars(avatar => avatar.AutoReturnToIdle = enabled);
            RefreshStatus($"원샷 후 Idle 복귀 = {enabled}");
        }

        private void OnPinHipsChanged(bool enabled)
        {
            ApplyToAllAvatars(avatar => avatar.PinHips = enabled);
            RefreshStatus($"Hips 고정 = {enabled}");
        }

        private void OnVrmRuntimeChanged(bool lateUpdateEnabled)
        {
            ResolveRefs();
            if (compareAvatars == null)
            {
                return;
            }

            Vrm10Instance.UpdateTypes updateType = lateUpdateEnabled
                ? Vrm10Instance.UpdateTypes.LateUpdate
                : Vrm10Instance.UpdateTypes.None;

            for (int i = 0; i < compareAvatars.Length; i++)
            {
                AvatarController avatar = compareAvatars[i];
                if (avatar == null)
                {
                    continue;
                }

                Vrm10Instance instance = avatar.GetComponentInChildren<Vrm10Instance>(true);
                if (instance != null)
                {
                    instance.UpdateType = updateType;
                }
            }

            RefreshStatus($"VRM Runtime = {updateType}");
        }

        private void ApplyToAllAvatars(System.Action<AvatarController> apply)
        {
            if (compareAvatars == null || apply == null)
            {
                return;
            }

            for (int i = 0; i < compareAvatars.Length; i++)
            {
                if (compareAvatars[i] != null)
                {
                    apply(compareAvatars[i]);
                }
            }
        }

        private void RefreshStatus(string message)
        {
            if (statusText == null)
            {
                return;
            }

            string hips = "off";
            string autoIdle = "off";
            if (compareAvatars != null && compareAvatars.Length > 0 && compareAvatars[0] != null)
            {
                hips = compareAvatars[0].PinHips ? "on" : "off";
                autoIdle = compareAvatars[0].AutoReturnToIdle ? "on" : "off";
            }

            statusText.text =
                $"{message}\nlast={lastEmotion}  mode={playbackMode}  hips={hips}  autoIdle={autoIdle}";
        }

        private void BuildCanvas()
        {
            var canvasObject = new GameObject(
                "VrmAnimLabCanvas",
                typeof(RectTransform),
                typeof(Canvas),
                typeof(CanvasScaler),
                typeof(GraphicRaycaster));
            canvasObject.transform.SetParent(transform, false);

            labCanvas = canvasObject.GetComponent<Canvas>();
            labCanvas.renderMode = RenderMode.ScreenSpaceOverlay;

            var scaler = canvasObject.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);

            var root = canvasObject.GetComponent<RectTransform>();
            StretchFull(root);

            var panel = CreatePanel(root, "Panel", new Vector2(0.02f, 0.02f), new Vector2(0.34f, 0.98f), Panel);

            titleText = CreateText(
                panel,
                "Title",
                "VRM 애니 비교 랩",
                28f,
                FontStyles.Bold,
                new Vector2(0.06f, 0.90f),
                new Vector2(0.94f, 0.98f));

            var hint = CreateText(
                panel,
                "Hint",
                "왼쪽=vrmtest · 오른쪽=SampleModel. Teaching/Thinking 포함 원샷 후 Idle 블렌드. 다리 이상하면 Hips OFF.",
                16f,
                FontStyles.Normal,
                new Vector2(0.06f, 0.82f),
                new Vector2(0.94f, 0.90f));
            hint.color = Muted;

            var buttonList = new List<Button>(EmotionOrder.Length);
            float top = 0.78f;
            float height = 0.065f;
            float gap = 0.008f;
            for (int i = 0; i < EmotionOrder.Length; i++)
            {
                float yMax = top - i * (height + gap);
                float yMin = yMax - height;
                Button button = CreateButton(
                    panel,
                    $"Btn_{EmotionOrder[i]}",
                    EmotionLabels[i],
                    Accent,
                    new Vector2(0.08f, yMin),
                    new Vector2(0.92f, yMax));
                buttonList.Add(button);
            }

            emotionButtons = buttonList.ToArray();

            stopButton = CreateButton(
                panel,
                "Btn_Stop",
                "Stop 정지",
                Danger,
                new Vector2(0.08f, 0.36f),
                new Vector2(0.92f, 0.42f));

            playableModeToggle = CreateToggle(
                panel,
                "PlaybackMode",
                "PlayableGraph (끄면 AnimatorController)",
                new Vector2(0.08f, 0.29f),
                new Vector2(0.92f, 0.35f),
                false);

            autoIdleToggle = CreateToggle(
                panel,
                "AutoIdle",
                "원샷 후 Idle 복귀 (Teaching/Thinking 포함)",
                new Vector2(0.08f, 0.23f),
                new Vector2(0.92f, 0.29f),
                true);

            pinHipsToggle = CreateToggle(
                panel,
                "PinHips",
                "Hips 고정",
                new Vector2(0.08f, 0.17f),
                new Vector2(0.92f, 0.23f),
                false);

            vrmRuntimeToggle = CreateToggle(
                panel,
                "VrmRuntime",
                "VRM Runtime LateUpdate",
                new Vector2(0.08f, 0.11f),
                new Vector2(0.92f, 0.17f),
                false);

            var statusPanel = CreatePanel(
                panel,
                "StatusPanel",
                new Vector2(0.06f, 0.02f),
                new Vector2(0.94f, 0.10f),
                new Color(0.08f, 0.09f, 0.11f, 0.95f));
            statusText = CreateText(
                statusPanel,
                "Status",
                "Play 후 버튼을 누르세요.",
                15f,
                FontStyles.Normal,
                Vector2.zero,
                Vector2.one);
            statusText.alignment = TextAlignmentOptions.Left;
            statusText.margin = new Vector4(10f, 4f, 10f, 4f);
        }

        private static RectTransform CreatePanel(
            Transform parent,
            string name,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var rect = go.GetComponent<RectTransform>();
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            go.GetComponent<Image>().color = color;
            return rect;
        }

        private TextMeshProUGUI CreateText(
            Transform parent,
            string name,
            string content,
            float fontSize,
            FontStyles style,
            Vector2 anchorMin,
            Vector2 anchorMax)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
            go.transform.SetParent(parent, false);
            var rect = go.GetComponent<RectTransform>();
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;

            var text = go.GetComponent<TextMeshProUGUI>();
            if (uiFont != null)
            {
                text.font = uiFont;
            }

            text.fontSize = fontSize;
            text.fontStyle = style;
            text.color = Ink;
            text.text = content;
            text.alignment = TextAlignmentOptions.Left;
            text.textWrappingMode = TextWrappingModes.Normal;
            return text;
        }

        private Button CreateButton(
            Transform parent,
            string name,
            string label,
            Color color,
            Vector2 anchorMin,
            Vector2 anchorMax)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            var rect = go.GetComponent<RectTransform>();
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;

            var image = go.GetComponent<Image>();
            image.color = color;

            var labelText = CreateText(
                go.transform,
                "Label",
                label,
                20f,
                FontStyles.Bold,
                Vector2.zero,
                Vector2.one);
            labelText.alignment = TextAlignmentOptions.Center;

            return go.GetComponent<Button>();
        }

        private Toggle CreateToggle(
            Transform parent,
            string name,
            string label,
            Vector2 anchorMin,
            Vector2 anchorMax,
            bool isOn)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Toggle));
            go.transform.SetParent(parent, false);
            var rect = go.GetComponent<RectTransform>();
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;

            var bg = new GameObject("Background", typeof(RectTransform), typeof(Image));
            bg.transform.SetParent(go.transform, false);
            var bgRect = bg.GetComponent<RectTransform>();
            bgRect.anchorMin = new Vector2(0f, 0.15f);
            bgRect.anchorMax = new Vector2(0f, 0.85f);
            bgRect.pivot = new Vector2(0f, 0.5f);
            bgRect.anchoredPosition = new Vector2(8f, 0f);
            bgRect.sizeDelta = new Vector2(28f, 28f);
            bg.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.18f);

            var check = new GameObject("Checkmark", typeof(RectTransform), typeof(Image));
            check.transform.SetParent(bg.transform, false);
            StretchFull(check.GetComponent<RectTransform>());
            check.GetComponent<Image>().color = Accent;

            var labelText = CreateText(
                go.transform,
                "Label",
                label,
                16f,
                FontStyles.Normal,
                new Vector2(0.18f, 0f),
                new Vector2(1f, 1f));
            labelText.alignment = TextAlignmentOptions.MidlineLeft;

            var toggle = go.GetComponent<Toggle>();
            toggle.targetGraphic = bg.GetComponent<Image>();
            toggle.graphic = check.GetComponent<Image>();
            toggle.isOn = isOn;
            return toggle;
        }

        private static void StretchFull(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
        }

        private static void EnsureEventSystem()
        {
            if (Object.FindFirstObjectByType<EventSystem>() != null)
            {
                return;
            }

            var eventSystemObject = new GameObject("EventSystem");
            eventSystemObject.AddComponent<EventSystem>();
            eventSystemObject.AddComponent<InputSystemUIInputModule>();
        }
    }
}
