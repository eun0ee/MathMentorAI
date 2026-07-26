using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

namespace MathMentor.Audio
{
    // Gemini TTS와 Google Cloud TTS를 같은 문장으로 나란히 비교하는 PoC 화면.
    // Play 시 uGUI(TMP) 레이아웃을 코드로 생성한다. MainScene 파이프라인과 무관.
    public class TtsCompareController : MonoBehaviour
    {
        private const string DefaultSentence =
            "좋아요, 아주 잘했어요! 이번에는 받아올림이 있는 덧셈이에요. 일의 자리부터 차근차근 더해 볼까요?";

        [Header("TTS Managers")]
        [SerializeField] private GeminiTTSManager geminiTts;
        [SerializeField] private GoogleCloudTtsManager cloudTts;

        [Header("UI")]
        [Tooltip("한글 지원 TMP 폰트 (CookieRun SDF). 비워두면 TMP 기본 폰트로 표시되어 한글이 깨질 수 있음")]
        [SerializeField] private TMP_FontAsset uiFont;

        private TMP_InputField inputField;
        private TextMeshProUGUI cloudVoiceStatusLabel;
        private readonly Dictionary<GoogleCloudTtsManager.CloudTtsVoice, Button> cloudVoiceButtons =
            new Dictionary<GoogleCloudTtsManager.CloudTtsVoice, Button>();
        private TextMeshProUGUI geminiLatencyLabel;
        private TextMeshProUGUI cloudLatencyLabel;
        private TextMeshProUGUI statusLabel;
        private GameObject cloudVoiceRow;

        private GoogleCloudTtsManager.CloudTtsVoice selectedCloudVoice =
            GoogleCloudTtsManager.CloudTtsVoice.StandardB;

        private float geminiRequestStart = -1f;
        private float cloudRequestStart = -1f;

        private static readonly Color BackgroundColor = new Color(0.09f, 0.11f, 0.13f);
        private static readonly Color PanelColor = new Color(0.14f, 0.17f, 0.20f);
        private static readonly Color GeminiColor = new Color(0.26f, 0.52f, 0.96f);
        private static readonly Color CloudColor = new Color(0.20f, 0.66f, 0.42f);
        private static readonly Color InkColor = new Color(0.92f, 0.94f, 0.96f);
        private static readonly Color MutedColor = new Color(0.62f, 0.68f, 0.74f);

        private void Awake()
        {
            if (geminiTts == null)
            {
                geminiTts = GetComponentInChildren<GeminiTTSManager>();
            }

            if (cloudTts == null)
            {
                cloudTts = GetComponentInChildren<GoogleCloudTtsManager>();
            }

            EnsureEventSystem();
            BuildUi();
        }

        private void OnEnable()
        {
            if (geminiTts != null)
            {
                geminiTts.SpeakingStarted += HandleGeminiSpeakingStarted;
                geminiTts.TtsFailed += HandleGeminiFailed;
            }

            if (cloudTts != null)
            {
                cloudTts.SpeakingStarted += HandleCloudSpeakingStarted;
                cloudTts.TtsFailed += HandleCloudFailed;
            }
        }

        private void OnDisable()
        {
            if (geminiTts != null)
            {
                geminiTts.SpeakingStarted -= HandleGeminiSpeakingStarted;
                geminiTts.TtsFailed -= HandleGeminiFailed;
            }

            if (cloudTts != null)
            {
                cloudTts.SpeakingStarted -= HandleCloudSpeakingStarted;
                cloudTts.TtsFailed -= HandleCloudFailed;
            }
        }

        // ---- 버튼 동작 ----

        private void PlayGemini()
        {
            if (geminiTts == null)
            {
                SetStatus("GeminiTTSManager가 연결되지 않았습니다.", true);
                return;
            }

            StopBoth();
            geminiRequestStart = Time.realtimeSinceStartup;
            SetStatus("Gemini TTS 요청 중...", false);
            geminiTts.Speak(GetSentence());
        }

        private void PlayCloud()
        {
            if (cloudTts == null)
            {
                SetStatus("GoogleCloudTtsManager가 연결되지 않았습니다.", true);
                return;
            }

            StopBoth();
            cloudRequestStart = Time.realtimeSinceStartup;
            string voiceName = GoogleCloudTtsManager.ResolveVoiceName(selectedCloudVoice);
            SetStatus($"Cloud TTS 요청 중... ({voiceName})", false);
            Debug.Log($"[TtsCompareController] Cloud play with voice={voiceName}");
            cloudTts.Speak(GetSentence(), selectedCloudVoice);
        }

        private void SelectCloudVoice(GoogleCloudTtsManager.CloudTtsVoice voice)
        {
            selectedCloudVoice = voice;
            if (cloudTts != null)
            {
                cloudTts.SelectedVoice = voice;
            }

            RefreshCloudVoiceButtons();
            string voiceName = GoogleCloudTtsManager.ResolveVoiceName(voice);
            SetStatus($"Cloud 보이스: {voiceName}", false);
        }

        private void RefreshCloudVoiceButtons()
        {
            foreach (var pair in cloudVoiceButtons)
            {
                bool selected = pair.Key == selectedCloudVoice;
                Color selectedColor = IsNeuralVoice(pair.Key)
                    ? new Color(0.75f, 0.55f, 0.18f)
                    : CloudColor;
                SetVoiceButtonVisual(pair.Value, selected, selectedColor);
            }

            if (cloudVoiceStatusLabel != null)
            {
                string voiceName = GoogleCloudTtsManager.ResolveVoiceName(selectedCloudVoice);
                cloudVoiceStatusLabel.text = IsNeuralVoice(selectedCloudVoice)
                    ? $"선택: {voiceName} (고품질)"
                    : $"선택: {voiceName} (Standard)";
            }
        }

        private static bool IsNeuralVoice(GoogleCloudTtsManager.CloudTtsVoice voice)
        {
            return voice == GoogleCloudTtsManager.CloudTtsVoice.Neural2A
                || voice == GoogleCloudTtsManager.CloudTtsVoice.Neural2B
                || voice == GoogleCloudTtsManager.CloudTtsVoice.Neural2C;
        }

        private static void SetVoiceButtonVisual(Button button, bool selected, Color selectedColor)
        {
            if (button == null)
            {
                return;
            }

            var image = button.targetGraphic as Image;
            if (image != null)
            {
                image.color = selected ? selectedColor : new Color(0.22f, 0.25f, 0.29f);
            }
        }

        private void StopBoth()
        {
            geminiTts?.StopSpeaking();
            cloudTts?.StopSpeaking();
        }

        private string GetSentence()
        {
            string text = inputField != null ? inputField.text : string.Empty;
            return string.IsNullOrWhiteSpace(text) ? DefaultSentence : text;
        }

        // ---- 이벤트 핸들러 ----

        private void HandleGeminiSpeakingStarted()
        {
            if (geminiRequestStart >= 0f)
            {
                float latency = Time.realtimeSinceStartup - geminiRequestStart;
                geminiLatencyLabel.text = $"요청/재생 {latency:F2}s";
                geminiRequestStart = -1f;
            }

            SetStatus("Gemini TTS 재생 중", false);
        }

        private void HandleCloudSpeakingStarted()
        {
            if (cloudRequestStart >= 0f)
            {
                float latency = Time.realtimeSinceStartup - cloudRequestStart;
                cloudLatencyLabel.text = $"요청/재생 {latency:F2}s";
                cloudRequestStart = -1f;
            }

            SetStatus("Cloud TTS 재생 중", false);
        }

        private void HandleGeminiFailed(string error)
        {
            geminiRequestStart = -1f;
            geminiLatencyLabel.text = "실패";
            SetStatus("Gemini: " + error, true);
        }

        private void HandleCloudFailed(string error)
        {
            cloudRequestStart = -1f;
            cloudLatencyLabel.text = "실패";
            SetStatus("Cloud: " + error, true);
        }

        private void SetStatus(string message, bool isError)
        {
            if (statusLabel != null)
            {
                statusLabel.text = message;
                statusLabel.color = isError ? new Color(0.94f, 0.45f, 0.42f) : MutedColor;
            }
        }

        // ---- UI 생성 ----

        private static void EnsureEventSystem()
        {
            if (FindFirstObjectByType<EventSystem>() != null)
            {
                return;
            }

            var eventSystemObject = new GameObject("EventSystem");
            eventSystemObject.AddComponent<EventSystem>();
            eventSystemObject.AddComponent<InputSystemUIInputModule>();
        }

        private void BuildUi()
        {
            var canvasObject = new GameObject("TtsCompareCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            var canvas = canvasObject.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;

            var scaler = canvasObject.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1600, 900);

            var background = CreateImage("Background", canvasObject.transform, BackgroundColor);
            Stretch(background.rectTransform, 0f);

            var panel = CreateImage("Panel", canvasObject.transform, PanelColor);
            RectTransform panelRect = panel.rectTransform;
            panelRect.anchorMin = new Vector2(0.5f, 0.5f);
            panelRect.anchorMax = new Vector2(0.5f, 0.5f);
            panelRect.sizeDelta = new Vector2(920, 660);

            var layout = panel.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(32, 32, 28, 28);
            layout.spacing = 18f;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            var title = CreateLabel("Title", panel.transform, "TTS 비교: Gemini vs Google Cloud", 26f, FontStyles.Bold, InkColor);
            AddLayoutHeight(title.gameObject, 40f);

            var hint = CreateLabel("Hint", panel.transform, "Cloud Standard A/B/C 또는 Neural2A를 고른 뒤 재생하세요. 기본은 StandardB.", 15f, FontStyles.Normal, MutedColor);
            AddLayoutHeight(hint.gameObject, 28f);

            inputField = CreateInputField(panel.transform);
            AddLayoutHeight(inputField.gameObject, 140f);

            CreateCloudVoiceSelector(panel.transform);
            AddLayoutHeight(cloudVoiceRow, 56f);

            if (cloudTts != null)
            {
                selectedCloudVoice = cloudTts.SelectedVoice;
            }

            RefreshCloudVoiceButtons();

            geminiLatencyLabel = CreateEngineRow(panel.transform, "Gemini TTS", GeminiColor, PlayGemini);
            cloudLatencyLabel = CreateEngineRow(panel.transform, "Cloud TTS", CloudColor, PlayCloud);

            statusLabel = CreateLabel("Status", panel.transform, "준비됨", 15f, FontStyles.Italic, MutedColor);
            AddLayoutHeight(statusLabel.gameObject, 48f);
        }

        private TextMeshProUGUI CreateEngineRow(Transform parent, string engineName, Color buttonColor, UnityEngine.Events.UnityAction onClick)
        {
            var row = new GameObject(engineName + "Row", typeof(RectTransform));
            row.transform.SetParent(parent, false);
            AddLayoutHeight(row, 64f);

            var rowLayout = row.AddComponent<HorizontalLayoutGroup>();
            rowLayout.spacing = 20f;
            rowLayout.childControlWidth = false;
            rowLayout.childControlHeight = true;
            rowLayout.childForceExpandWidth = false;
            rowLayout.childForceExpandHeight = true;
            rowLayout.childAlignment = TextAnchor.MiddleLeft;

            var buttonImage = CreateImage(engineName + "Button", row.transform, buttonColor);
            buttonImage.rectTransform.sizeDelta = new Vector2(260, 64);
            var buttonLayoutElement = buttonImage.gameObject.AddComponent<LayoutElement>();
            buttonLayoutElement.preferredWidth = 260f;

            var button = buttonImage.gameObject.AddComponent<Button>();
            button.targetGraphic = buttonImage;
            button.onClick.AddListener(onClick);

            var buttonLabel = CreateLabel("Label", buttonImage.transform, engineName + " 재생", 19f, FontStyles.Bold, Color.white);
            Stretch(buttonLabel.rectTransform, 4f);
            buttonLabel.alignment = TextAlignmentOptions.Center;

            var latencyLabel = CreateLabel(engineName + "Latency", row.transform, "-", 17f, FontStyles.Normal, InkColor);
            var latencyLayoutElement = latencyLabel.gameObject.AddComponent<LayoutElement>();
            latencyLayoutElement.preferredWidth = 420f;
            latencyLabel.alignment = TextAlignmentOptions.MidlineLeft;

            return latencyLabel;
        }

        private void CreateCloudVoiceSelector(Transform parent)
        {
            cloudVoiceButtons.Clear();

            cloudVoiceRow = new GameObject("CloudVoiceRow", typeof(RectTransform));
            cloudVoiceRow.transform.SetParent(parent, false);

            var rowLayout = cloudVoiceRow.AddComponent<HorizontalLayoutGroup>();
            rowLayout.spacing = 8f;
            rowLayout.childControlWidth = false;
            rowLayout.childControlHeight = true;
            rowLayout.childForceExpandWidth = false;
            rowLayout.childForceExpandHeight = true;
            rowLayout.childAlignment = TextAnchor.MiddleLeft;

            var title = CreateLabel("CloudVoiceLabel", cloudVoiceRow.transform, "Cloud", 16f, FontStyles.Normal, InkColor);
            var titleLayout = title.gameObject.AddComponent<LayoutElement>();
            titleLayout.preferredWidth = 70f;

            AddVoiceButton(cloudVoiceRow.transform, "Std A", GoogleCloudTtsManager.CloudTtsVoice.StandardA);
            AddVoiceButton(cloudVoiceRow.transform, "Std B", GoogleCloudTtsManager.CloudTtsVoice.StandardB);
            AddVoiceButton(cloudVoiceRow.transform, "Std C", GoogleCloudTtsManager.CloudTtsVoice.StandardC);
            AddVoiceButton(cloudVoiceRow.transform, "N2 A", GoogleCloudTtsManager.CloudTtsVoice.Neural2A);

            cloudVoiceStatusLabel = CreateLabel("CloudVoiceStatus", cloudVoiceRow.transform, string.Empty, 13f, FontStyles.Italic, MutedColor);
            var statusLayout = cloudVoiceStatusLabel.gameObject.AddComponent<LayoutElement>();
            statusLayout.preferredWidth = 260f;
            cloudVoiceStatusLabel.alignment = TextAlignmentOptions.MidlineLeft;
        }

        private void AddVoiceButton(Transform parent, string label, GoogleCloudTtsManager.CloudTtsVoice voice)
        {
            Button button = CreateVoiceToggleButton(parent, label, () => SelectCloudVoice(voice));
            cloudVoiceButtons[voice] = button;
        }

        private Button CreateVoiceToggleButton(Transform parent, string label, UnityEngine.Events.UnityAction onClick)
        {
            var image = CreateImage(label + "Button", parent, new Color(0.22f, 0.25f, 0.29f));
            image.rectTransform.sizeDelta = new Vector2(96f, 44f);
            var layout = image.gameObject.AddComponent<LayoutElement>();
            layout.preferredWidth = 96f;
            layout.preferredHeight = 44f;

            var button = image.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            button.onClick.AddListener(onClick);

            var text = CreateLabel("Label", image.transform, label, 15f, FontStyles.Bold, Color.white);
            Stretch(text.rectTransform, 2f);
            text.alignment = TextAlignmentOptions.Center;
            text.raycastTarget = false;
            return button;
        }

        private TMP_InputField CreateInputField(Transform parent)
        {
            var fieldImage = CreateImage("SentenceInput", parent, new Color(0.08f, 0.10f, 0.12f));

            var textArea = new GameObject("TextArea", typeof(RectTransform), typeof(RectMask2D));
            textArea.transform.SetParent(fieldImage.transform, false);
            Stretch((RectTransform)textArea.transform, 14f);

            var placeholder = CreateLabel("Placeholder", textArea.transform, "비워두면 기본 문장을 사용합니다.", 17f, FontStyles.Italic, MutedColor);
            Stretch(placeholder.rectTransform, 0f);
            placeholder.alignment = TextAlignmentOptions.TopLeft;

            var inputText = CreateLabel("Text", textArea.transform, string.Empty, 17f, FontStyles.Normal, InkColor);
            Stretch(inputText.rectTransform, 0f);
            inputText.alignment = TextAlignmentOptions.TopLeft;

            var field = fieldImage.gameObject.AddComponent<TMP_InputField>();
            field.textViewport = (RectTransform)textArea.transform;
            field.textComponent = inputText;
            field.placeholder = placeholder;
            field.lineType = TMP_InputField.LineType.MultiLineNewline;
            if (uiFont != null)
            {
                field.fontAsset = uiFont;
            }

            field.text = DefaultSentence;
            return field;
        }

        private TextMeshProUGUI CreateLabel(string objectName, Transform parent, string textValue, float fontSize, FontStyles style, Color color)
        {
            var textObject = new GameObject(objectName, typeof(RectTransform), typeof(TextMeshProUGUI));
            textObject.transform.SetParent(parent, false);

            var label = textObject.GetComponent<TextMeshProUGUI>();
            if (uiFont != null)
            {
                label.font = uiFont;
            }

            label.text = textValue;
            label.fontSize = fontSize;
            label.fontStyle = style;
            label.color = color;
            label.alignment = TextAlignmentOptions.Left;
            label.textWrappingMode = TextWrappingModes.Normal;
            return label;
        }

        private static Image CreateImage(string objectName, Transform parent, Color color)
        {
            var imageObject = new GameObject(objectName, typeof(RectTransform), typeof(Image));
            imageObject.transform.SetParent(parent, false);

            var image = imageObject.GetComponent<Image>();
            image.color = color;
            return image;
        }

        private static void Stretch(RectTransform rect, float padding)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(padding, padding);
            rect.offsetMax = new Vector2(-padding, -padding);
        }

        private static void AddLayoutHeight(GameObject target, float height)
        {
            var element = target.GetComponent<LayoutElement>() ?? target.AddComponent<LayoutElement>();
            element.preferredHeight = height;
            element.minHeight = height;
        }
    }
}
