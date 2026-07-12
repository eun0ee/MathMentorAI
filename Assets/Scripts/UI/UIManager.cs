using System;
using System.Collections.Generic;
using MathMentor.Utils;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace MathMentor.UI
{
    // Stitch Math Mentor Dashboard 레이아웃을 적용한 입력/출력 UI.
    public class UIManager : MonoBehaviour
    {
        private const string DashboardRootName = "StitchDashboard";

        [Header("Layout")]
        [Tooltip("true면 Play 시 Figma StudyScreen 레이아웃으로 UI를 다시 만든다.")]
        [SerializeField] private bool rebuildStitchLayoutOnAwake = true;
        [SerializeField] private bool ensureThreeLeftPanelsOnAwake = false;
        [SerializeField] private bool applyClayStyleOnAwake = false;

        [Header("Camera Views")]
        [SerializeField] private RawImage studentFaceCameraView;
        [SerializeField] private RawImage liveCameraView;
        [SerializeField] private RawImage capturedImageView;
        [SerializeField] private RawImage faceCapturedImageView;
        [SerializeField] private Button capturedPrevButton;
        [SerializeField] private Button capturedNextButton;
        [SerializeField] private TextMeshProUGUI capturedViewLabel;
        [SerializeField] private GameObject cameraRailRoot;
        [SerializeField] private Button cameraRailToggleButton;
        [SerializeField] private bool camerasVisible = true;

        private Texture capturedFaceTexture;
        private Texture capturedPaperTexture;
        private int capturedSlotIndex; // 0=paper, 1=face
        private bool capturedNavBound;

        [Header("Input")]
        [SerializeField] private TMP_InputField inputField;
        [SerializeField] private Button sendButton;
        [SerializeField] private Button captureButton;
        [SerializeField] private Button recordAudioButton;
        [SerializeField] private TextMeshProUGUI recordButtonLabel;

        [Header("Font")]
        [SerializeField] private TMP_FontAsset defaultFont;

        [Header("Output")]
        [SerializeField] private TextMeshProUGUI outputText;
        [SerializeField] private TextMeshProUGUI dialogueText;
        [SerializeField] private TextMeshProUGUI statusText;
        [SerializeField] private TextMeshProUGUI brandTitleText;

        [Header("Problem Understanding")]
        [SerializeField] private GameObject problemUnderstandingPanel;
        [SerializeField] private TextMeshProUGUI problemUnderstandingTitleText;
        [SerializeField] private TextMeshProUGUI problemSummaryText;
        [SerializeField] private Button confirmUnderstandingButton;
        [SerializeField] private Button recaptureButton;
        [SerializeField] private Button explainAgainButton;

        [Header("Stitch Extra")]
        [SerializeField] private GameObject capturedPlaceholder;
        [SerializeField] private Image recordButtonImage;
        [SerializeField] private RectTransform chatContentRoot;
        [SerializeField] private TextMeshProUGUI problemTitleText;
        [SerializeField] private TextMeshProUGUI problemBodyText;

        public RawImage StudentFaceCameraView => studentFaceCameraView;
        public RawImage LiveCameraView => liveCameraView;
        public RawImage CapturedImageView => capturedImageView;
        public RawImage FaceCapturedImageView => faceCapturedImageView;
        public bool IsProblemUnderstandingVisible => false;

        public event Action SendRequested;
        public event Action CaptureRequested;
        public event Action RecordAudioRequested;
        public event Action UnderstandingConfirmed;
        public event Action RecaptureRequested;
        public event Action ExplainAgainRequested;
        // 관리자: Paper 변경 여부만 확인 (Gemini 미전송).
        public event Action PaperCheckRequested;
        public event Action PaperBaselineRequested;
        public event Action CameraReconnectRequested;
        public event Action SessionEndRequested;
        public event Action StudyNotesOpenRequested;
        public event Action<string> StudyNoteReplayRequested;
        /// <summary>정답 완료 배너에서 「다음 문제」를 눌렀을 때.</summary>
        public event Action NextProblemRequested;

        [Header("Admin Tools (toggle with E)")]
        [SerializeField] private GameObject adminPanel;
        [SerializeField] private Button paperCheckButton;
        [SerializeField] private Button paperBaselineButton;
        [SerializeField] private Button reconnectCamerasButton;
        [SerializeField] private TextMeshProUGUI adminResultText;
        [SerializeField] private KeyCode adminToggleKey = KeyCode.E;
        private bool adminPanelVisible;

        // Figma HistoryScreen (내가 푼 문제)
        private GameObject studyNotesPanel;
        private RectTransform studyNotesListContent;
        private TextMeshProUGUI studyNotesCountText;
        private TextMeshProUGUI studyNotesDetailTitle;
        private TextMeshProUGUI studyNotesDetailMeta;
        private TextMeshProUGUI studyNotesProblemBody;
        private TextMeshProUGUI studyNotesFinalAnswer;
        private RectTransform studyNotesChatContent;
        private Button studyNotesCloseButton;
        private Button studyNotesReplayButton;
        private Button sessionEndButton;
        private Button openStudyNotesButton;
        private GameObject sessionCompleteBanner;
        private Button nextProblemButton;
        private RectTransform contentRowRect;
        private string selectedStudyNoteId = string.Empty;
        private readonly List<MathMentor.Utils.StudyNoteRecord> cachedStudyNotes =
            new List<MathMentor.Utils.StudyNoteRecord>();
        private readonly Button[] logChannelButtons = new Button[MmLog.ChannelCount];
        private readonly TextMeshProUGUI[] logChannelLabels = new TextMeshProUGUI[MmLog.ChannelCount];
        private static readonly LogChannel[] AdminLogChannels =
        {
            LogChannel.Ai,
            LogChannel.Tts,
            LogChannel.Face,
            LogChannel.Paper,
            LogChannel.Camera,
            LogChannel.Turn
        };

        private void Awake()
        {
            if (rebuildStitchLayoutOnAwake)
            {
                BuildStitchDashboard();
            }
            else
            {
                if (ensureThreeLeftPanelsOnAwake)
                {
                    EnsureThreeLeftCameraPanels();
                }

                if (applyClayStyleOnAwake)
                {
                    ApplyClaymorphismStyle();
                }
            }

            HideCaptionBar();
            ApplyDefaultFont();
            EnsureAdminPanel();
            HideProblemUnderstandingPanel();
        }

        private void Update()
        {
            if (!WasAdminToggleKeyPressed())
            {
                return;
            }

            // 입력창 타이핑 중이면 E로 패널 열지 않음.
            if (inputField != null && inputField.isFocused)
            {
                return;
            }

            ToggleAdminPanel();
        }

        // Input System 패키지가 활성화된 프로젝트에서는 UnityEngine.Input을 쓸 수 없다.
        private bool WasAdminToggleKeyPressed()
        {
#if ENABLE_INPUT_SYSTEM
            var keyboard = UnityEngine.InputSystem.Keyboard.current;
            if (keyboard == null)
            {
                return false;
            }

            UnityEngine.InputSystem.Controls.KeyControl control = KeyControlFor(adminToggleKey, keyboard);
            return control != null && control.wasPressedThisFrame;
#else
            return Input.GetKeyDown(adminToggleKey);
#endif
        }

#if ENABLE_INPUT_SYSTEM
        private static UnityEngine.InputSystem.Controls.KeyControl KeyControlFor(
            KeyCode keyCode,
            UnityEngine.InputSystem.Keyboard keyboard)
        {
            // KeyCode.A~Z를 Input System Key로 매핑. 그 외 키는 지원하지 않는다.
            if (keyCode >= KeyCode.A && keyCode <= KeyCode.Z)
            {
                int offset = keyCode - KeyCode.A;
                UnityEngine.InputSystem.Key key = UnityEngine.InputSystem.Key.A + offset;
                return keyboard[key];
            }

            return null;
        }
#endif

        private void Start()
        {
            BindButtonListeners();
            HideCaptureButton();

            if (capturedImageView != null && capturedImageView.texture == null)
            {
                capturedImageView.gameObject.SetActive(false);
            }

            if (faceCapturedImageView != null && faceCapturedImageView.texture == null)
            {
                faceCapturedImageView.gameObject.SetActive(false);
            }

            if (capturedPlaceholder != null)
            {
                capturedPlaceholder.SetActive(true);
            }

            HideProblemUnderstandingPanel();
            ShowStatus("Send를 누르면 얼굴/문제 사진을 함께 캡처합니다.");
        }

        private void OnDestroy()
        {
            UnbindButtonListeners();
        }

        // Figma StudyScreen 레이아웃을 Canvas에 생성하고 필드를 연결한다.
        public void BuildStitchDashboard()
        {
            RectTransform canvasRect = transform as RectTransform;
            if (canvasRect == null)
            {
                return;
            }

            EnsureCanvasScaler();
            NullUiFieldReferences();
            ClearExistingUiChildren();

            GameObject root = CreateRect(DashboardRootName, transform);
            StretchFull(root.GetComponent<RectTransform>(), 0f);
            Image rootBg = root.AddComponent<Image>();
            rootBg.color = StitchUiTheme.StudyBackground;
            rootBg.raycastTarget = false;

            BuildHeader(root.transform);
            BuildCameraRail(root.transform);
            BuildContentRow(root.transform);
            BuildBottomInputBar(root.transform);
            BuildSessionCompleteBanner(root.transform);
            BuildAdminPanel(root.transform);
            BuildStudyNotesPanel(root.transform);
            ApplyDefaultFont();
            HideCaptureButton();
            SetCamerasVisible(camerasVisible);
            SetAdminPanelVisible(false);
            SetStudyNotesVisible(false);
            HideSessionCompleteBanner();
        }

        private void NullUiFieldReferences()
        {
            studentFaceCameraView = null;
            liveCameraView = null;
            capturedImageView = null;
            faceCapturedImageView = null;
            capturedPrevButton = null;
            capturedNextButton = null;
            capturedViewLabel = null;
            inputField = null;
            sendButton = null;
            captureButton = null;
            recordAudioButton = null;
            recordButtonLabel = null;
            outputText = null;
            dialogueText = null;
            statusText = null;
            brandTitleText = null;
            problemUnderstandingPanel = null;
            problemUnderstandingTitleText = null;
            problemSummaryText = null;
            confirmUnderstandingButton = null;
            recaptureButton = null;
            explainAgainButton = null;
            capturedPlaceholder = null;
            recordButtonImage = null;
            chatContentRoot = null;
            problemTitleText = null;
            problemBodyText = null;
            capturedFaceTexture = null;
            capturedPaperTexture = null;
            capturedNavBound = false;
            adminPanel = null;
            paperCheckButton = null;
            paperBaselineButton = null;
            reconnectCamerasButton = null;
            adminResultText = null;
            adminPanelVisible = false;
            studyNotesPanel = null;
            studyNotesListContent = null;
            studyNotesCountText = null;
            studyNotesDetailTitle = null;
            studyNotesDetailMeta = null;
            studyNotesProblemBody = null;
            studyNotesFinalAnswer = null;
            studyNotesChatContent = null;
            studyNotesCloseButton = null;
            studyNotesReplayButton = null;
            sessionEndButton = null;
            openStudyNotesButton = null;
            sessionCompleteBanner = null;
            nextProblemButton = null;
            cameraRailRoot = null;
            cameraRailToggleButton = null;
            contentRowRect = null;
            selectedStudyNoteId = string.Empty;
            cachedStudyNotes.Clear();
            for (int i = 0; i < logChannelButtons.Length; i++)
            {
                logChannelButtons[i] = null;
                logChannelLabels[i] = null;
            }
        }

        public string GetUserInput()
        {
            return inputField != null ? inputField.text : string.Empty;
        }

        public void SetProcessingState(bool isProcessing)
        {
            if (sendButton != null)
            {
                sendButton.interactable = !isProcessing;
            }

            if (recordAudioButton != null)
            {
                recordAudioButton.interactable = !isProcessing;
            }

            SetProblemUnderstandingInteractable(!isProcessing);
        }

        public void HideCaptureButton()
        {
            if (captureButton != null)
            {
                captureButton.gameObject.SetActive(false);
            }
        }

        public void SetRecordingState(bool isRecording)
        {
            if (recordButtonLabel != null)
            {
                recordButtonLabel.text = isRecording ? "Stop" : "Mic";
                recordButtonLabel.fontSize = 14f;
            }

            if (recordButtonImage != null)
            {
                recordButtonImage.color = isRecording
                    ? StitchUiTheme.SecondaryFixedDim
                    : StitchUiTheme.SurfaceContainer;
            }
        }

        public void SetAudioReady(bool hasAudio)
        {
            if (recordButtonLabel != null)
            {
                recordButtonLabel.text = hasAudio ? "Ready" : "Mic";
                recordButtonLabel.fontSize = 12f;
            }

            if (recordButtonImage != null && !hasAudio)
            {
                recordButtonImage.color = StitchUiTheme.SurfaceContainer;
            }
        }

        public void ShowStatus(string message)
        {
            if (statusText != null)
            {
                statusText.text = message;
            }
        }

        // 헤더에 활성 단원 카드 표시. Turn/학습노트/콘솔에도 동일 id가 남는다.
        public void SetPedagogyMeta(string promptName, string unitCardId, string unitCardTitle)
        {
            if (brandTitleText != null)
            {
                if (!string.IsNullOrWhiteSpace(unitCardTitle))
                {
                    brandTitleText.text = unitCardTitle.Trim();
                }
                else if (!string.IsNullOrWhiteSpace(unitCardId))
                {
                    brandTitleText.text = unitCardId.Trim();
                }
                else
                {
                    brandTitleText.text = "MathMentor";
                }
            }

            MmLog.Log(
                LogChannel.System,
                "[UI] Pedagogy meta: " + MathMentor.AI.TutorPromptCatalog.FormatMetaLine(promptName, unitCardId));
        }

        public void ShowResponse(string response)
        {
            ShowTeacherNote(response, string.Empty);
        }

        // Teacher's Note(학습 메모)와 아바타 대사를 분리 표시한다.
        public void ShowTeacherNote(string note, string dialogue)
        {
            EnsureDialogueText();

            if (outputText != null)
            {
                outputText.text = string.IsNullOrWhiteSpace(note) ? string.Empty : note;
            }

            if (dialogueText != null)
            {
                bool hasDialogue = !string.IsNullOrWhiteSpace(dialogue);
                dialogueText.gameObject.SetActive(hasDialogue);
                dialogueText.text = hasDialogue ? "대사 (TTS): " + dialogue : string.Empty;
            }

            if (!string.IsNullOrWhiteSpace(dialogue))
            {
                AppendChatBubble(dialogue, fromUser: false, isStt: false);
            }
        }

        // 학생 발화(텍스트 또는 STT)를 채팅에 추가한다.
        public void AppendUserMessage(string message, bool fromSpeechToText)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return;
            }

            AppendChatBubble(message.Trim(), fromUser: true, isStt: fromSpeechToText);
        }

        public void SetProblemHeadline(string title, string body)
        {
            if (problemTitleText != null && !string.IsNullOrWhiteSpace(title))
            {
                problemTitleText.text = title;
            }

            if (problemBodyText != null && !string.IsNullOrWhiteSpace(body))
            {
                problemBodyText.text = body;
            }
        }

        public void ClearProblemHeadline()
        {
            if (problemTitleText != null)
            {
                problemTitleText.text = "문제를 보내면 여기에 표시됩니다";
            }

            if (problemBodyText != null)
            {
                problemBodyText.text = string.Empty;
            }
        }

        public void ClearChatBubbles()
        {
            if (chatContentRoot == null)
            {
                return;
            }

            for (int i = chatContentRoot.childCount - 1; i >= 0; i--)
            {
                Destroy(chatContentRoot.GetChild(i).gameObject);
            }

            if (outputText != null)
            {
                outputText.text = string.Empty;
            }

            if (dialogueText != null)
            {
                dialogueText.text = string.Empty;
                dialogueText.gameObject.SetActive(false);
            }
        }

        public void ShowSessionCompleteBanner()
        {
            if (sessionCompleteBanner == null)
            {
                Transform root = FindChildRecursive(transform, DashboardRootName);
                if (root != null)
                {
                    BuildSessionCompleteBanner(root);
                    if (nextProblemButton != null)
                    {
                        nextProblemButton.onClick.RemoveListener(HandleNextProblemClicked);
                        nextProblemButton.onClick.AddListener(HandleNextProblemClicked);
                    }
                }
            }

            if (sessionCompleteBanner != null)
            {
                sessionCompleteBanner.SetActive(true);
                sessionCompleteBanner.transform.SetAsLastSibling();
            }
        }

        public void HideSessionCompleteBanner()
        {
            if (sessionCompleteBanner != null)
            {
                sessionCompleteBanner.SetActive(false);
            }
        }

        private void AppendChatBubble(string message, bool fromUser, bool isStt)
        {
            if (chatContentRoot == null)
            {
                Transform existing = FindChildRecursive(transform, "ChatContent");
                if (existing != null)
                {
                    chatContentRoot = existing as RectTransform;
                }
            }

            if (chatContentRoot == null)
            {
                return;
            }

            GameObject row = CreateRect(fromUser ? "UserBubble" : "AiBubble", chatContentRoot);
            RectTransform rowRect = row.GetComponent<RectTransform>();
            rowRect.sizeDelta = new Vector2(0f, 0f);

            VerticalLayoutGroup rowLayout = row.AddComponent<VerticalLayoutGroup>();
            rowLayout.childAlignment = fromUser ? TextAnchor.UpperRight : TextAnchor.UpperLeft;
            rowLayout.childControlHeight = true;
            rowLayout.childControlWidth = true;
            rowLayout.childForceExpandHeight = false;
            rowLayout.childForceExpandWidth = false;
            rowLayout.spacing = 4f;
            rowLayout.padding = new RectOffset(4, 4, 2, 2);

            ContentSizeFitter rowFitter = row.AddComponent<ContentSizeFitter>();
            rowFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            rowFitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;

            LayoutElement rowElement = row.AddComponent<LayoutElement>();
            rowElement.flexibleWidth = 1f;

            if (fromUser && isStt)
            {
                TextMeshProUGUI tag = CreateLabel(
                    "SttTag",
                    row.transform,
                    "음성 / STT",
                    12f,
                    FontStyles.Bold,
                    StitchUiTheme.StudyTeal,
                    TextAlignmentOptions.Right);
                tag.rectTransform.sizeDelta = new Vector2(120f, 18f);
            }

            GameObject bubble = CreateRect("Bubble", row.transform);
            Image bubbleBg = bubble.AddComponent<Image>();
            bubbleBg.sprite = StitchUiTheme.GetRoundedSprite();
            bubbleBg.type = Image.Type.Sliced;
            bubbleBg.color = fromUser ? StitchUiTheme.StudyChatUser : StitchUiTheme.SurfaceLowest;
            if (!fromUser)
            {
                Outline outline = bubble.AddComponent<Outline>();
                outline.effectColor = StitchUiTheme.StudyHairline;
                outline.effectDistance = new Vector2(1f, -1f);
            }

            VerticalLayoutGroup bubbleLayout = bubble.AddComponent<VerticalLayoutGroup>();
            bubbleLayout.padding = new RectOffset(14, 14, 10, 10);
            bubbleLayout.childControlHeight = true;
            bubbleLayout.childControlWidth = true;
            bubbleLayout.childForceExpandWidth = true;
            bubbleLayout.childForceExpandHeight = false;

            ContentSizeFitter bubbleFitter = bubble.AddComponent<ContentSizeFitter>();
            bubbleFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            bubbleFitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;

            LayoutElement bubbleElement = bubble.AddComponent<LayoutElement>();
            bubbleElement.preferredWidth = fromUser ? 280f : 340f;

            string body = message;
            if (fromUser && isStt)
            {
                body = message + "\n<size=70%><color=#E8F8F5>(내가 말한 내용 / STT)</color></size>";
            }

            TextMeshProUGUI label = CreateLabel(
                "BubbleText",
                bubble.transform,
                body,
                16f,
                FontStyles.Normal,
                fromUser ? Color.white : StitchUiTheme.StudyInk,
                fromUser ? TextAlignmentOptions.Left : TextAlignmentOptions.TopLeft);
            label.textWrappingMode = TextWrappingModes.Normal;
            label.richText = true;

            LayoutRebuilder.ForceRebuildLayoutImmediate(chatContentRoot);
        }

        public void ShowError(string errorMessage)
        {
            if (outputText != null)
            {
                outputText.text = "Error: " + errorMessage;
            }

            if (dialogueText != null)
            {
                dialogueText.gameObject.SetActive(false);
            }
        }

        private void EnsureDialogueText()
        {
            if (dialogueText != null)
            {
                return;
            }

            Transform existing = FindChildRecursive(transform, "DialogueText");
            if (existing != null)
            {
                dialogueText = existing.GetComponent<TextMeshProUGUI>();
                if (dialogueText != null)
                {
                    return;
                }
            }

            Transform teacherCard = FindChildRecursive(transform, "TeacherAnswerCard");
            if (teacherCard == null && outputText != null)
            {
                teacherCard = outputText.transform.parent;
            }

            if (teacherCard == null)
            {
                return;
            }

            dialogueText = CreateLabel(
                "DialogueText",
                teacherCard,
                string.Empty,
                18f,
                FontStyles.Italic,
                StitchUiTheme.OnSecondaryContainer,
                TextAlignmentOptions.Left);
            RectTransform dialogueRect = dialogueText.rectTransform;
            dialogueRect.anchorMin = new Vector2(0f, 0f);
            dialogueRect.anchorMax = new Vector2(1f, 0f);
            dialogueRect.pivot = new Vector2(0.5f, 0f);
            dialogueRect.anchoredPosition = new Vector2(0f, 16f);
            dialogueRect.sizeDelta = new Vector2(-40f, 64f);
            dialogueText.gameObject.SetActive(false);

            // 노트 본문이 대사 영역을 가리지 않도록 하단 여백을 확보한다.
            if (outputText != null)
            {
                RectTransform outputRect = outputText.rectTransform;
                outputRect.offsetMin = new Vector2(outputRect.offsetMin.x, 88f);
            }
        }

        public void ShowProblemUnderstandingPanel(string problemSummary)
        {
            // 확인 패널 제거됨 - no-op.
        }

        public void ShowProblemUnderstandingPanel(string problemSummary, bool isStepWork)
        {
            // 확인 패널 제거됨 - no-op.
        }

        public void HideProblemUnderstandingPanel()
        {
            if (problemUnderstandingPanel != null)
            {
                problemUnderstandingPanel.SetActive(false);
            }

            Transform existing = FindChildRecursive(transform, "ProblemUnderstandingPanel");
            if (existing != null)
            {
                existing.gameObject.SetActive(false);
            }
        }

        public void ShowCapturedImage(Texture texture)
        {
            ApplyCapturedTexture(texture);
        }

        // Face Captured / 문제 Captured에 각각 스냅샷을 넣는다.
        public void SetCapturedFrames(Texture faceTexture, Texture paperTexture)
        {
            capturedFaceTexture = faceTexture;
            capturedPaperTexture = paperTexture;

            if (faceCapturedImageView != null)
            {
                faceCapturedImageView.texture = faceTexture;
                faceCapturedImageView.gameObject.SetActive(faceTexture != null);
                Transform facePlaceholder = FindChildRecursive(transform, "FaceCapturedPlaceholder");
                if (facePlaceholder != null)
                {
                    facePlaceholder.gameObject.SetActive(faceTexture == null);
                }
            }

            ApplyCapturedTexture(paperTexture);
            Transform paperPlaceholder = FindChildRecursive(transform, "ProblemCapturedPlaceholder");
            if (paperPlaceholder != null)
            {
                paperPlaceholder.gameObject.SetActive(paperTexture == null);
            }

            // 레거시 캐러셀이 남아 있으면 동기화
            if (FindChildRecursive(transform, "CapturedCard") != null &&
                faceCapturedImageView == null)
            {
                if (paperTexture != null)
                {
                    capturedSlotIndex = 0;
                }
                else if (faceTexture != null)
                {
                    capturedSlotIndex = 1;
                }

                EnsureCapturedNavControls();
                RefreshCapturedCarousel();
            }
        }

        public void ClearCapturedFrames()
        {
            capturedFaceTexture = null;
            capturedPaperTexture = null;
            ApplyCapturedTexture(null);
            UpdateCapturedViewLabel("Captured View");
            SetCapturedNavVisible(false);
        }

        // 하위 호환: 얼굴 단독 표시 요청은 캐러셀 Face 슬롯으로 보낸다.
        public void ShowFaceCapturedImage(Texture texture)
        {
            if (texture == null && capturedPaperTexture == null)
            {
                ClearCapturedFrames();
                return;
            }

            SetCapturedFrames(texture, capturedPaperTexture);
        }

        private void EnsureCapturedNavControls()
        {
            if (capturedNavBound)
            {
                return;
            }

            Transform capturedCard = FindChildRecursive(transform, "CapturedCard");
            if (capturedCard == null && capturedImageView != null && capturedImageView.transform.parent != null)
            {
                Transform viewport = capturedImageView.transform.parent;
                if (viewport != null && viewport.parent != null)
                {
                    capturedCard = viewport.parent;
                }
            }

            if (capturedCard == null)
            {
                return;
            }

            if (capturedViewLabel == null)
            {
                Transform badgeLabel = FindChildRecursive(capturedCard, "Label");
                if (badgeLabel != null)
                {
                    Transform badge = FindChildRecursive(capturedCard, "CapturedBadge");
                    if (badge != null)
                    {
                        TextMeshProUGUI[] labels = badge.GetComponentsInChildren<TextMeshProUGUI>(true);
                        if (labels.Length > 0)
                        {
                            capturedViewLabel = labels[0];
                        }
                    }
                }
            }

            if (capturedPrevButton == null)
            {
                Transform existingPrev = FindChildRecursive(capturedCard, "CapturedPrevButton");
                if (existingPrev != null)
                {
                    capturedPrevButton = existingPrev.GetComponent<Button>();
                }
                else
                {
                    capturedPrevButton = CreateNavArrowButton(
                        "CapturedPrevButton",
                        capturedCard,
                        new Vector2(0f, 0.35f),
                        new Vector2(0.12f, 0.65f),
                        "<");
                }
            }

            if (capturedNextButton == null)
            {
                Transform existingNext = FindChildRecursive(capturedCard, "CapturedNextButton");
                if (existingNext != null)
                {
                    capturedNextButton = existingNext.GetComponent<Button>();
                }
                else
                {
                    capturedNextButton = CreateNavArrowButton(
                        "CapturedNextButton",
                        capturedCard,
                        new Vector2(0.88f, 0.35f),
                        new Vector2(1f, 0.65f),
                        ">");
                }
            }

            if (capturedPrevButton != null)
            {
                capturedPrevButton.onClick.RemoveListener(HandleCapturedPrevClicked);
                capturedPrevButton.onClick.AddListener(HandleCapturedPrevClicked);
            }

            if (capturedNextButton != null)
            {
                capturedNextButton.onClick.RemoveListener(HandleCapturedNextClicked);
                capturedNextButton.onClick.AddListener(HandleCapturedNextClicked);
            }

            capturedNavBound = true;
        }

        private Button CreateNavArrowButton(
            string objectName,
            Transform parent,
            Vector2 anchorMin,
            Vector2 anchorMax,
            string label)
        {
            Button button = CreateActionButton(
                objectName,
                parent,
                anchorMin,
                anchorMax,
                label,
                new Color(0f, 0f, 0f, 0.45f),
                Color.white);
            button.transform.SetAsLastSibling();
            return button;
        }

        private void HandleCapturedPrevClicked()
        {
            CycleCapturedSlot(-1);
        }

        private void HandleCapturedNextClicked()
        {
            CycleCapturedSlot(1);
        }

        private void CycleCapturedSlot(int delta)
        {
            bool hasPaper = capturedPaperTexture != null;
            bool hasFace = capturedFaceTexture != null;
            if (!hasPaper && !hasFace)
            {
                return;
            }

            if (hasPaper && hasFace)
            {
                capturedSlotIndex = (capturedSlotIndex + delta + 2) % 2;
            }
            else
            {
                capturedSlotIndex = hasPaper ? 0 : 1;
            }

            RefreshCapturedCarousel();
        }

        private void RefreshCapturedCarousel()
        {
            Texture selected = capturedSlotIndex == 0 ? capturedPaperTexture : capturedFaceTexture;
            if (selected == null)
            {
                selected = capturedPaperTexture != null ? capturedPaperTexture : capturedFaceTexture;
                capturedSlotIndex = capturedPaperTexture != null ? 0 : 1;
            }

            ApplyCapturedTexture(selected);

            if (capturedSlotIndex == 0)
            {
                UpdateCapturedViewLabel("Paper Capture");
            }
            else
            {
                UpdateCapturedViewLabel("Face Capture");
            }

            bool canSwitch = capturedFaceTexture != null && capturedPaperTexture != null;
            SetCapturedNavVisible(canSwitch);
        }

        private void ApplyCapturedTexture(Texture texture)
        {
            if (capturedImageView == null)
            {
                return;
            }

            capturedImageView.texture = texture;
            capturedImageView.uvRect = new Rect(0f, 0f, 1f, 1f);
            capturedImageView.color = Color.white;
            capturedImageView.material = null;
            capturedImageView.gameObject.SetActive(texture != null);

            if (texture != null)
            {
                ApplyAspectRatio(capturedImageView, texture.width, texture.height);
            }

            if (capturedPlaceholder != null)
            {
                capturedPlaceholder.SetActive(texture == null);
            }
        }

        private void UpdateCapturedViewLabel(string label)
        {
            if (capturedViewLabel != null)
            {
                capturedViewLabel.text = label;
                return;
            }

            Transform badge = FindChildRecursive(transform, "CapturedBadge");
            if (badge == null)
            {
                return;
            }

            TextMeshProUGUI text = badge.GetComponentInChildren<TextMeshProUGUI>(true);
            if (text != null)
            {
                capturedViewLabel = text;
                capturedViewLabel.text = label;
            }
        }

        private void SetCapturedNavVisible(bool visible)
        {
            if (capturedPrevButton != null)
            {
                capturedPrevButton.gameObject.SetActive(visible);
            }

            if (capturedNextButton != null)
            {
                capturedNextButton.gameObject.SetActive(visible);
            }
        }

        // 웹캠/캡처 텍스처 비율에 맞게 RawImage를 카드 안에 맞춰 넣는다.
        public static void ApplyAspectRatio(RawImage view, float width, float height, float rotationDegrees = 0f)
        {
            if (view == null || width <= 1f || height <= 1f)
            {
                return;
            }

            AspectRatioFitter fitter = view.GetComponent<AspectRatioFitter>();
            if (fitter == null)
            {
                fitter = view.gameObject.AddComponent<AspectRatioFitter>();
            }

            fitter.aspectMode = AspectRatioFitter.AspectMode.FitInParent;

            float normalizedRotation = Mathf.Abs(rotationDegrees) % 180f;
            bool swapAxes = Mathf.Approximately(normalizedRotation, 90f);
            fitter.aspectRatio = swapAxes ? height / width : width / height;
        }

        public void ClearInput()
        {
            if (inputField == null)
            {
                return;
            }

            inputField.text = string.Empty;
            inputField.DeactivateInputField();
        }

        public void ApplyDefaultFont()
        {
            if (defaultFont == null)
            {
                return;
            }

            TMP_Text[] textComponents = GetComponentsInChildren<TMP_Text>(true);
            for (int i = 0; i < textComponents.Length; i++)
            {
                textComponents[i].font = defaultFont;
            }

            if (inputField != null)
            {
                inputField.fontAsset = defaultFont;
            }
        }

        private void BuildHeader(Transform parent)
        {
            GameObject header = CreateRect("Header", parent);
            RectTransform headerRect = header.GetComponent<RectTransform>();
            headerRect.anchorMin = new Vector2(0f, 1f);
            headerRect.anchorMax = new Vector2(1f, 1f);
            headerRect.pivot = new Vector2(0.5f, 1f);
            headerRect.anchoredPosition = Vector2.zero;
            headerRect.sizeDelta = new Vector2(0f, 56f);

            Image headerBg = header.AddComponent<Image>();
            headerBg.color = StitchUiTheme.SurfaceLowest;
            headerBg.raycastTarget = false;

            TextMeshProUGUI brand = CreateLabel(
                "BrandTitle",
                header.transform,
                "MathMentor",
                18f,
                FontStyles.Bold,
                StitchUiTheme.StudyInk,
                TextAlignmentOptions.Left);
            brandTitleText = brand;
            RectTransform brandRect = brand.rectTransform;
            brandRect.anchorMin = new Vector2(0f, 0f);
            brandRect.anchorMax = new Vector2(0.6f, 1f);
            brandRect.offsetMin = new Vector2(28f, 0f);
            brandRect.offsetMax = new Vector2(0f, 0f);

            GameObject statusPill = CreateRect("StatusPill", header.transform);
            RectTransform pillRect = statusPill.GetComponent<RectTransform>();
            pillRect.anchorMin = new Vector2(0.35f, 0.2f);
            pillRect.anchorMax = new Vector2(0.75f, 0.8f);
            pillRect.offsetMin = Vector2.zero;
            pillRect.offsetMax = Vector2.zero;
            Image pillBg = statusPill.AddComponent<Image>();
            pillBg.sprite = StitchUiTheme.GetRoundedSprite();
            pillBg.type = Image.Type.Sliced;
            pillBg.color = StitchUiTheme.StudyTealSoft;

            statusText = CreateLabel(
                "StatusText",
                statusPill.transform,
                string.Empty,
                14f,
                FontStyles.Normal,
                StitchUiTheme.StudyMuted,
                TextAlignmentOptions.Center);
            StretchFull(statusText.rectTransform, 8f);

            GameObject notesBtn = CreateRect("OpenStudyNotesButton", header.transform);
            RectTransform notesRect = notesBtn.GetComponent<RectTransform>();
            notesRect.anchorMin = new Vector2(1f, 0.5f);
            notesRect.anchorMax = new Vector2(1f, 0.5f);
            notesRect.pivot = new Vector2(1f, 0.5f);
            notesRect.anchoredPosition = new Vector2(-140f, 0f);
            notesRect.sizeDelta = new Vector2(110f, 32f);
            Image notesBg = notesBtn.AddComponent<Image>();
            notesBg.sprite = StitchUiTheme.GetRoundedSprite();
            notesBg.type = Image.Type.Sliced;
            notesBg.color = StitchUiTheme.SurfaceLowest;
            Outline notesOutline = notesBtn.AddComponent<Outline>();
            notesOutline.effectColor = StitchUiTheme.StudyHairline;
            notesOutline.effectDistance = new Vector2(1f, -1f);
            CreateLabel(
                "NotesLabel",
                notesBtn.transform,
                "내가 푼 문제",
                12f,
                FontStyles.Bold,
                StitchUiTheme.StudyInk,
                TextAlignmentOptions.Center);
            StretchFull(notesBtn.transform.GetChild(0).GetComponent<RectTransform>(), 0f);
            openStudyNotesButton = notesBtn.AddComponent<Button>();
            openStudyNotesButton.targetGraphic = notesBg;

            GameObject endBtn = CreateRect("EndButton", header.transform);
            RectTransform endRect = endBtn.GetComponent<RectTransform>();
            endRect.anchorMin = new Vector2(1f, 0.5f);
            endRect.anchorMax = new Vector2(1f, 0.5f);
            endRect.pivot = new Vector2(1f, 0.5f);
            endRect.anchoredPosition = new Vector2(-28f, 0f);
            endRect.sizeDelta = new Vector2(96f, 32f);
            Image endBg = endBtn.AddComponent<Image>();
            endBg.sprite = StitchUiTheme.GetRoundedSprite();
            endBg.type = Image.Type.Sliced;
            endBg.color = StitchUiTheme.StudyTealSoft;
            CreateLabel(
                "EndLabel",
                endBtn.transform,
                "학습 종료",
                13f,
                FontStyles.Bold,
                StitchUiTheme.StudyTeal,
                TextAlignmentOptions.Center);
            StretchFull(endBtn.transform.GetChild(0).GetComponent<RectTransform>(), 0f);
            sessionEndButton = endBtn.AddComponent<Button>();
            sessionEndButton.targetGraphic = endBg;
        }

        // Figma: 상단 카메라 레일 4칸 균등 (입력바 Cam 버튼으로 토글)
        private void BuildCameraRail(Transform parent)
        {
            GameObject rail = CreateRect("CameraRail", parent);
            cameraRailRoot = rail;
            RectTransform railRect = rail.GetComponent<RectTransform>();
            railRect.anchorMin = new Vector2(0f, 1f);
            railRect.anchorMax = new Vector2(1f, 1f);
            railRect.pivot = new Vector2(0.5f, 1f);
            railRect.anchoredPosition = new Vector2(0f, -64f);
            railRect.sizeDelta = new Vector2(-48f, 168f);

            studentFaceCameraView = BuildCameraSlot(rail.transform, 0, "FaceLiveCard", "Face", "Live", "얼굴 라이브", out _);
            faceCapturedImageView = BuildCameraSlot(rail.transform, 1, "FaceCapturedCard", "Face Captured", "Snap", "SEND 얼굴", out GameObject facePh);
            facePh.name = "FaceCapturedPlaceholder";
            faceCapturedImageView.gameObject.SetActive(false);

            liveCameraView = BuildCameraSlot(rail.transform, 2, "ProblemLiveCard", "문제 사진", "Live", "종이/문제 라이브", out _);
            capturedImageView = BuildCameraSlot(rail.transform, 3, "ProblemCapturedCard", "문제 Captured", "Snap", "SEND 문제", out GameObject paperPh);
            paperPh.name = "ProblemCapturedPlaceholder";
            capturedPlaceholder = paperPh;
            capturedImageView.gameObject.SetActive(false);
        }

        private RawImage BuildCameraSlot(
            Transform parent,
            int index,
            string cardName,
            string title,
            string badge,
            string placeholderHint,
            out GameObject placeholder)
        {
            const float gap = 0.01f;
            float width = (1f - gap * 3f) / 4f;
            float x0 = index * (width + gap);

            GameObject card = CreateStudyCard(cardName, parent);
            RectTransform cardRect = card.GetComponent<RectTransform>();
            cardRect.anchorMin = new Vector2(x0, 0f);
            cardRect.anchorMax = new Vector2(x0 + width, 1f);
            cardRect.offsetMin = Vector2.zero;
            cardRect.offsetMax = Vector2.zero;

            Outline border = card.AddComponent<Outline>();
            border.effectColor = badge == "Live" ? StitchUiTheme.StudyTeal : StitchUiTheme.StudyHairline;
            border.effectDistance = new Vector2(1f, -1f);

            TextMeshProUGUI titleLabel = CreateLabel(
                "Title",
                card.transform,
                title + "  /  " + badge,
                13f,
                FontStyles.Bold,
                StitchUiTheme.StudyInk,
                TextAlignmentOptions.Left);
            RectTransform titleRect = titleLabel.rectTransform;
            titleRect.anchorMin = new Vector2(0f, 1f);
            titleRect.anchorMax = new Vector2(1f, 1f);
            titleRect.pivot = new Vector2(0.5f, 1f);
            titleRect.anchoredPosition = new Vector2(0f, -8f);
            titleRect.sizeDelta = new Vector2(-16f, 20f);

            placeholder = CreateRect(cardName + "Placeholder", card.transform);
            RectTransform phRect = placeholder.GetComponent<RectTransform>();
            phRect.anchorMin = Vector2.zero;
            phRect.anchorMax = Vector2.one;
            phRect.offsetMin = new Vector2(8f, 8f);
            phRect.offsetMax = new Vector2(-8f, -32f);
            Image phBg = placeholder.AddComponent<Image>();
            phBg.color = StitchUiTheme.CameraPlaceholder;
            phBg.raycastTarget = false;
            TextMeshProUGUI hint = CreateLabel(
                "Hint",
                placeholder.transform,
                placeholderHint,
                12f,
                FontStyles.Normal,
                StitchUiTheme.StudyMuted,
                TextAlignmentOptions.Center);
            StretchFull(hint.rectTransform, 4f);

            GameObject viewport = CreateRect(cardName + "Viewport", card.transform);
            RectTransform viewportRect = viewport.GetComponent<RectTransform>();
            viewportRect.anchorMin = Vector2.zero;
            viewportRect.anchorMax = Vector2.one;
            viewportRect.offsetMin = new Vector2(8f, 8f);
            viewportRect.offsetMax = new Vector2(-8f, -32f);
            Image viewportBg = viewport.AddComponent<Image>();
            viewportBg.color = StitchUiTheme.CameraPlaceholder;
            viewportBg.raycastTarget = false;
            Mask mask = viewport.AddComponent<Mask>();
            mask.showMaskGraphic = true;

            RawImage rawImage = CreateRawImage(cardName + "View", viewport.transform);
            StretchFull(rawImage.rectTransform, 0f);
            rawImage.color = Color.white;
            AspectRatioFitter fitter = rawImage.gameObject.AddComponent<AspectRatioFitter>();
            fitter.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
            fitter.aspectRatio = 16f / 9f;
            return rawImage;
        }

        // Figma: 문제 | 아바타 | 채팅 (카메라 레일 토글 시 상단 여백 변경)
        private void BuildContentRow(Transform parent)
        {
            GameObject row = CreateRect("ContentRow", parent);
            contentRowRect = row.GetComponent<RectTransform>();
            contentRowRect.anchorMin = new Vector2(0f, 0f);
            contentRowRect.anchorMax = new Vector2(1f, 1f);
            ApplyContentRowInsets(camerasVisible);

            BuildProblemPanel(row.transform);
            BuildAvatarPanel(row.transform);
            BuildChatPanel(row.transform);
        }

        private void ApplyContentRowInsets(bool withCameras)
        {
            if (contentRowRect == null)
            {
                return;
            }

            // Content insets: bottom input bar; top header (+ camera rail when shown).
            contentRowRect.offsetMin = new Vector2(24f, 76f);
            contentRowRect.offsetMax = withCameras
                ? new Vector2(-24f, -244f)
                : new Vector2(-24f, -72f);
        }

        public void ToggleCamerasVisible()
        {
            SetCamerasVisible(!camerasVisible);
        }

        public void SetCamerasVisible(bool visible)
        {
            camerasVisible = visible;
            if (cameraRailRoot != null)
            {
                cameraRailRoot.SetActive(visible);
            }

            ApplyContentRowInsets(visible);
            RefreshCameraToggleVisual();
        }

        private void RefreshCameraToggleVisual()
        {
            if (cameraRailToggleButton == null)
            {
                return;
            }

            Image img = cameraRailToggleButton.GetComponent<Image>();
            if (img != null)
            {
                img.color = camerasVisible ? StitchUiTheme.StudyTeal : StitchUiTheme.StudyTealSoft;
            }

            TextMeshProUGUI label = cameraRailToggleButton.GetComponentInChildren<TextMeshProUGUI>();
            if (label != null)
            {
                label.text = camerasVisible ? "Cam" : "Cam";
                label.color = camerasVisible ? Color.white : StitchUiTheme.StudyInk;
                label.fontSize = 12f;
            }
        }

        private void BuildProblemPanel(Transform parent)
        {
            GameObject left = CreateStudyCard("ProblemPanel", parent);
            RectTransform leftRect = left.GetComponent<RectTransform>();
            leftRect.anchorMin = new Vector2(0f, 0f);
            leftRect.anchorMax = new Vector2(0.20f, 1f);
            leftRect.offsetMin = Vector2.zero;
            leftRect.offsetMax = new Vector2(-8f, 0f);

            TextMeshProUGUI section = CreateLabel(
                "ProblemSection",
                left.transform,
                "지금 풀고 있는 문제",
                12f,
                FontStyles.Normal,
                StitchUiTheme.StudyMuted,
                TextAlignmentOptions.Left);
            SetTopLabel(section.rectTransform, -14f, 18f);

            problemTitleText = CreateLabel(
                "ProblemTitle",
                left.transform,
                "문제를 보내면 여기에 표시됩니다",
                20f,
                FontStyles.Bold,
                StitchUiTheme.StudyInk,
                TextAlignmentOptions.Left);
            SetTopLabel(problemTitleText.rectTransform, -38f, 48f);
            problemTitleText.textWrappingMode = TextWrappingModes.Normal;

            problemBodyText = CreateLabel(
                "ProblemBody",
                left.transform,
                string.Empty,
                13f,
                FontStyles.Normal,
                StitchUiTheme.StudyMuted,
                TextAlignmentOptions.TopLeft);
            RectTransform bodyRect = problemBodyText.rectTransform;
            bodyRect.anchorMin = new Vector2(0f, 0.52f);
            bodyRect.anchorMax = new Vector2(1f, 1f);
            bodyRect.offsetMin = new Vector2(14f, 0f);
            bodyRect.offsetMax = new Vector2(-14f, -92f);
            problemBodyText.textWrappingMode = TextWrappingModes.Normal;

            GameObject noteCard = CreateStudyCard("TeacherAnswerCard", left.transform);
            Image noteImage = noteCard.GetComponent<Image>();
            noteImage.color = StitchUiTheme.StudyTealSoft;
            RectTransform noteRect = noteCard.GetComponent<RectTransform>();
            noteRect.anchorMin = new Vector2(0f, 0.06f);
            noteRect.anchorMax = new Vector2(1f, 0.50f);
            noteRect.offsetMin = new Vector2(10f, 0f);
            noteRect.offsetMax = new Vector2(-10f, 0f);

            TextMeshProUGUI noteTitle = CreateLabel(
                "TeacherNoteTitle",
                noteCard.transform,
                "Teacher's Note",
                13f,
                FontStyles.Bold,
                StitchUiTheme.StudyTeal,
                TextAlignmentOptions.Left);
            SetTopLabel(noteTitle.rectTransform, -10f, 20f);

            outputText = CreateLabel(
                "OutputText",
                noteCard.transform,
                "힌트와 개념이 여기에 표시됩니다.",
                14f,
                FontStyles.Normal,
                StitchUiTheme.StudyInk,
                TextAlignmentOptions.TopLeft);
            RectTransform outputRect = outputText.rectTransform;
            outputRect.anchorMin = Vector2.zero;
            outputRect.anchorMax = Vector2.one;
            outputRect.offsetMin = new Vector2(12f, 10f);
            outputRect.offsetMax = new Vector2(-12f, -34f);
            outputText.textWrappingMode = TextWrappingModes.Normal;

            // 문제 확인 패널(맞아요/다시촬영/다시설명)은 제거됨.
        }

        private void BuildAvatarPanel(Transform parent)
        {
            // 배경 카드 없이 구멍만 - 월드 3D 아바타가 보여야 한다.
            GameObject center = CreateRect("AvatarArea", parent);
            RectTransform centerRect = center.GetComponent<RectTransform>();
            centerRect.anchorMin = new Vector2(0.20f, 0f);
            centerRect.anchorMax = new Vector2(0.50f, 1f);
            centerRect.offsetMin = new Vector2(8f, 0f);
            centerRect.offsetMax = new Vector2(-8f, 0f);

            GameObject avatarWindow = CreateRect("AvatarWindow", center.transform);
            StretchFull(avatarWindow.GetComponent<RectTransform>(), 8f);

            GameObject statusPill = CreateRect("ExplainStatus", center.transform);
            RectTransform statusRect = statusPill.GetComponent<RectTransform>();
            statusRect.anchorMin = new Vector2(0.5f, 0f);
            statusRect.anchorMax = new Vector2(0.5f, 0f);
            statusRect.pivot = new Vector2(0.5f, 0f);
            statusRect.anchoredPosition = new Vector2(0f, 12f);
            statusRect.sizeDelta = new Vector2(88f, 28f);
            Image statusBg = statusPill.AddComponent<Image>();
            statusBg.sprite = StitchUiTheme.GetRoundedSprite();
            statusBg.type = Image.Type.Sliced;
            statusBg.color = StitchUiTheme.StudyTealSoft;
            TextMeshProUGUI statusLabel = CreateLabel(
                "ExplainStatusText",
                statusPill.transform,
                "설명 중",
                12f,
                FontStyles.Bold,
                StitchUiTheme.StudyTeal,
                TextAlignmentOptions.Center);
            StretchFull(statusLabel.rectTransform, 0f);
        }

        private void BuildChatPanel(Transform parent)
        {
            GameObject right = CreateStudyCard("ChatColumn", parent);
            RectTransform rightRect = right.GetComponent<RectTransform>();
            rightRect.anchorMin = new Vector2(0.50f, 0f);
            rightRect.anchorMax = new Vector2(1f, 1f);
            rightRect.offsetMin = new Vector2(8f, 0f);
            rightRect.offsetMax = Vector2.zero;

            GameObject scrollGo = CreateRect("ChatScroll", right.transform);
            RectTransform scrollRt = scrollGo.GetComponent<RectTransform>();
            scrollRt.anchorMin = new Vector2(0f, 0.16f);
            scrollRt.anchorMax = new Vector2(1f, 1f);
            scrollRt.offsetMin = new Vector2(10f, 0f);
            scrollRt.offsetMax = new Vector2(-10f, -10f);

            ScrollRect scroll = scrollGo.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;

            GameObject viewport = CreateRect("Viewport", scrollGo.transform);
            StretchFull(viewport.GetComponent<RectTransform>(), 0f);
            Image viewportMask = viewport.AddComponent<Image>();
            viewportMask.color = new Color(1f, 1f, 1f, 0.02f);
            Mask mask = viewport.AddComponent<Mask>();
            mask.showMaskGraphic = false;

            GameObject content = CreateRect("ChatContent", viewport.transform);
            chatContentRoot = content.GetComponent<RectTransform>();
            chatContentRoot.anchorMin = new Vector2(0f, 0f);
            chatContentRoot.anchorMax = new Vector2(1f, 1f);
            chatContentRoot.pivot = new Vector2(0.5f, 0f);
            chatContentRoot.offsetMin = Vector2.zero;
            chatContentRoot.offsetMax = Vector2.zero;

            VerticalLayoutGroup vlg = content.AddComponent<VerticalLayoutGroup>();
            vlg.childAlignment = TextAnchor.LowerCenter;
            vlg.spacing = 10f;
            vlg.padding = new RectOffset(8, 8, 12, 12);
            vlg.childControlHeight = true;
            vlg.childControlWidth = true;
            vlg.childForceExpandHeight = false;
            vlg.childForceExpandWidth = true;
            ContentSizeFitter csf = content.AddComponent<ContentSizeFitter>();
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            scroll.content = chatContentRoot;
            scroll.viewport = viewport.GetComponent<RectTransform>();

            dialogueText = CreateLabel(
                "DialogueText",
                right.transform,
                string.Empty,
                13f,
                FontStyles.Italic,
                StitchUiTheme.StudyMuted,
                TextAlignmentOptions.Left);
            RectTransform dialogueRect = dialogueText.rectTransform;
            dialogueRect.anchorMin = new Vector2(0f, 0f);
            dialogueRect.anchorMax = new Vector2(1f, 0.16f);
            dialogueRect.offsetMin = new Vector2(14f, 8f);
            dialogueRect.offsetMax = new Vector2(-14f, -4f);
            dialogueText.textWrappingMode = TextWrappingModes.Normal;
            dialogueText.gameObject.SetActive(false);
        }

        private void BuildBottomInputBar(Transform parent)
        {
            GameObject bar = CreateRect("InputBar", parent);
            RectTransform barRect = bar.GetComponent<RectTransform>();
            barRect.anchorMin = new Vector2(0f, 0f);
            barRect.anchorMax = new Vector2(1f, 0f);
            barRect.pivot = new Vector2(0.5f, 0f);
            barRect.anchoredPosition = Vector2.zero;
            barRect.sizeDelta = new Vector2(0f, 68f);
            Image barBg = bar.AddComponent<Image>();
            barBg.color = StitchUiTheme.SurfaceLowest;

            recordAudioButton = CreateRoundIconButton(
                "RecordButton",
                bar.transform,
                new Vector2(0.02f, 0.18f),
                new Vector2(0.055f, 0.82f),
                "Mic",
                StitchUiTheme.StudyTealSoft);
            recordButtonImage = recordAudioButton.GetComponent<Image>();
            recordButtonLabel = recordAudioButton.GetComponentInChildren<TextMeshProUGUI>();

            inputField = CreateInputField(bar.transform);
            RectTransform inputRect = inputField.GetComponent<RectTransform>();
            inputRect.anchorMin = new Vector2(0.065f, 0.2f);
            inputRect.anchorMax = new Vector2(0.88f, 0.8f);
            inputRect.offsetMin = Vector2.zero;
            inputRect.offsetMax = Vector2.zero;
            if (inputField.placeholder is TextMeshProUGUI placeholder)
            {
                placeholder.text = "선생님에게 질문하거나 답을 입력해 보세요";
            }

            sendButton = CreateRoundIconButton(
                "SendButton",
                bar.transform,
                new Vector2(0.89f, 0.18f),
                new Vector2(0.93f, 0.82f),
                "Send",
                StitchUiTheme.StudyTeal);
            TextMeshProUGUI sendLabel = sendButton.GetComponentInChildren<TextMeshProUGUI>();
            if (sendLabel != null)
            {
                sendLabel.color = Color.white;
                sendLabel.fontSize = 13f;
            }

            // Figma CameraAction: 상단 CameraRail 토글 (O/X)
            cameraRailToggleButton = CreateRoundIconButton(
                "CameraRailToggle",
                bar.transform,
                new Vector2(0.94f, 0.18f),
                new Vector2(0.98f, 0.82f),
                "Cam",
                StitchUiTheme.StudyTealSoft);

            // 레거시 CaptureRequested용. 공부 화면에서는 숨김.
            captureButton = CreateRoundIconButton(
                "CaptureButton",
                bar.transform,
                new Vector2(0.94f, 0.18f),
                new Vector2(0.98f, 0.82f),
                "Cap",
                StitchUiTheme.StudyTealSoft);
            captureButton.gameObject.SetActive(false);
            RefreshCameraToggleVisual();
        }

        // 정답 완료 신호(completed=true) 때 뜨는 「다음 문제」 배너.
        private void BuildSessionCompleteBanner(Transform parent)
        {
            GameObject banner = CreateRect("SessionCompleteBanner", parent);
            sessionCompleteBanner = banner;
            RectTransform rect = banner.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(0.5f, 0f);
            rect.anchorMax = new Vector2(0.5f, 0f);
            rect.pivot = new Vector2(0.5f, 0f);
            rect.anchoredPosition = new Vector2(0f, 78f);
            rect.sizeDelta = new Vector2(420f, 56f);

            Image bg = banner.AddComponent<Image>();
            bg.sprite = StitchUiTheme.GetRoundedSprite();
            bg.type = Image.Type.Sliced;
            bg.color = StitchUiTheme.StudyTeal;

            nextProblemButton = banner.AddComponent<Button>();
            nextProblemButton.targetGraphic = bg;

            CreateLabel(
                "NextProblemLabel",
                banner.transform,
                "잘했어요! 다음 문제로",
                18f,
                FontStyles.Bold,
                Color.white,
                TextAlignmentOptions.Center);
            StretchFull(banner.transform.GetChild(0).GetComponent<RectTransform>(), 0f);

            banner.SetActive(false);
        }

        // 관리자 툴 패널. 기본 숨김, E로 토글. 로그 집중 모드 + Paper Check.
        private void BuildAdminPanel(Transform parent)
        {
            GameObject panel = CreateRect("AdminPanel", parent);
            adminPanel = panel;
            RectTransform rect = panel.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(1f, 0.5f);
            rect.anchorMax = new Vector2(1f, 0.5f);
            rect.pivot = new Vector2(1f, 0.5f);
            rect.anchoredPosition = new Vector2(-16f, 60f);
            rect.sizeDelta = new Vector2(240f, 400f);

            Image bg = panel.AddComponent<Image>();
            bg.sprite = StitchUiTheme.GetRoundedSprite();
            bg.type = Image.Type.Sliced;
            bg.color = new Color(0.12f, 0.14f, 0.18f, 0.92f);

            TextMeshProUGUI title = CreateLabel(
                "AdminTitle",
                panel.transform,
                "Admin (E)",
                14f,
                FontStyles.Bold,
                Color.white,
                TextAlignmentOptions.Left);
            RectTransform titleRect = title.rectTransform;
            titleRect.anchorMin = new Vector2(0f, 1f);
            titleRect.anchorMax = new Vector2(1f, 1f);
            titleRect.pivot = new Vector2(0.5f, 1f);
            titleRect.anchoredPosition = new Vector2(0f, -8f);
            titleRect.sizeDelta = new Vector2(-20f, 22f);

            TextMeshProUGUI logTitle = CreateLabel(
                "LogFocusTitle",
                panel.transform,
                "Log focus (on=show)",
                12f,
                FontStyles.Normal,
                new Color(0.75f, 0.8f, 0.85f, 1f),
                TextAlignmentOptions.Left);
            RectTransform logTitleRect = logTitle.rectTransform;
            logTitleRect.anchorMin = new Vector2(0f, 1f);
            logTitleRect.anchorMax = new Vector2(1f, 1f);
            logTitleRect.pivot = new Vector2(0.5f, 1f);
            logTitleRect.anchoredPosition = new Vector2(0f, -32f);
            logTitleRect.sizeDelta = new Vector2(-20f, 18f);

            BuildLogChannelToggles(panel.transform);

            reconnectCamerasButton = CreateActionButton(
                "ReconnectCamerasButton",
                panel.transform,
                new Vector2(0.06f, 0.40f),
                new Vector2(0.94f, 0.50f),
                "Reconnect Cameras",
                new Color(0.3f, 0.4f, 0.55f, 1f),
                Color.white);

            paperCheckButton = CreateActionButton(
                "PaperCheckButton",
                panel.transform,
                new Vector2(0.06f, 0.28f),
                new Vector2(0.94f, 0.38f),
                "Paper Check",
                new Color(0.25f, 0.45f, 0.55f, 1f),
                Color.white);

            paperBaselineButton = CreateActionButton(
                "PaperBaselineButton",
                panel.transform,
                new Vector2(0.06f, 0.16f),
                new Vector2(0.94f, 0.26f),
                "Set Baseline",
                new Color(0.4f, 0.35f, 0.25f, 1f),
                Color.white);

            adminResultText = CreateLabel(
                "AdminResult",
                panel.transform,
                "Reconnect=캠 재연결 / Paper Check=비교\nSet Baseline=기준 / Log=Console 필터",
                11f,
                FontStyles.Normal,
                new Color(0.85f, 0.9f, 0.95f, 1f),
                TextAlignmentOptions.TopLeft);
            RectTransform resultRect = adminResultText.rectTransform;
            resultRect.anchorMin = new Vector2(0f, 0f);
            resultRect.anchorMax = new Vector2(1f, 0f);
            resultRect.pivot = new Vector2(0.5f, 0f);
            resultRect.anchoredPosition = new Vector2(0f, 8f);
            resultRect.sizeDelta = new Vector2(-20f, 58f);
            adminResultText.textWrappingMode = TextWrappingModes.Normal;

            RefreshLogChannelToggleVisuals();
        }

        private void BuildLogChannelToggles(Transform parent)
        {
            // 2열 그리드: AI TTS / Face Paper / Cam Turn
            const int columns = 2;
            float top = 0.78f;
            float rowHeight = 0.08f;
            float gapY = 0.02f;

            for (int i = 0; i < AdminLogChannels.Length; i++)
            {
                LogChannel channel = AdminLogChannels[i];
                int row = i / columns;
                int col = i % columns;
                float yMax = top - row * (rowHeight + gapY);
                float yMin = yMax - rowHeight;
                float xMin = col == 0 ? 0.06f : 0.52f;
                float xMax = col == 0 ? 0.48f : 0.94f;

                Button button = CreateActionButton(
                    "LogToggle_" + channel,
                    parent,
                    new Vector2(xMin, yMin),
                    new Vector2(xMax, yMax),
                    MmLog.ShortName(channel),
                    new Color(0.2f, 0.55f, 0.35f, 1f),
                    Color.white);

                TextMeshProUGUI label = button.GetComponentInChildren<TextMeshProUGUI>();
                if (label != null)
                {
                    label.fontSize = 13f;
                }

                int channelIndex = (int)channel;
                logChannelButtons[channelIndex] = button;
                logChannelLabels[channelIndex] = label;

                LogChannel captured = channel;
                button.onClick.AddListener(() => HandleLogChannelToggleClicked(captured));
            }
        }

        private void HandleLogChannelToggleClicked(LogChannel channel)
        {
            bool next = !MmLog.IsEnabled(channel);
            MmLog.SetEnabled(channel, next);
            RefreshLogChannelToggleVisuals();
            ShowAdminResult(
                $"Log {MmLog.ShortName(channel)} = {(next ? "ON" : "OFF")}\n" +
                DescribeLogFocus());
            MmLog.Log(LogChannel.System, $"[Admin] Log focus {MmLog.ShortName(channel)}={(next ? "ON" : "OFF")}");
        }

        private void RefreshLogChannelToggleVisuals()
        {
            Color onColor = new Color(0.2f, 0.55f, 0.35f, 1f);
            Color offColor = new Color(0.28f, 0.3f, 0.34f, 1f);

            for (int i = 0; i < AdminLogChannels.Length; i++)
            {
                LogChannel channel = AdminLogChannels[i];
                int index = (int)channel;
                Button button = logChannelButtons[index];
                if (button == null)
                {
                    continue;
                }

                bool on = MmLog.IsEnabled(channel);
                Image image = button.GetComponent<Image>();
                if (image != null)
                {
                    image.color = on ? onColor : offColor;
                }

                TextMeshProUGUI label = logChannelLabels[index];
                if (label != null)
                {
                    label.text = MmLog.ShortName(channel) + (on ? " ON" : " off");
                    label.color = on ? Color.white : new Color(0.7f, 0.7f, 0.72f, 1f);
                }
            }
        }

        private static string DescribeLogFocus()
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            for (int i = 0; i < AdminLogChannels.Length; i++)
            {
                LogChannel channel = AdminLogChannels[i];
                if (i > 0)
                {
                    sb.Append(' ');
                }

                sb.Append(MmLog.ShortName(channel));
                sb.Append(MmLog.IsEnabled(channel) ? ":ON" : ":off");
            }

            return sb.ToString();
        }

        private void EnsureAdminPanel()
        {
            if (adminPanel != null)
            {
                SetAdminPanelVisible(adminPanelVisible);
                return;
            }

            Transform existing = FindChildRecursive(transform, "AdminPanel");
            if (existing != null)
            {
                adminPanel = existing.gameObject;
                if (paperCheckButton == null)
                {
                    Transform btn = FindChildRecursive(existing, "PaperCheckButton");
                    if (btn != null)
                    {
                        paperCheckButton = btn.GetComponent<Button>();
                    }
                }

                if (paperBaselineButton == null)
                {
                    Transform btn = FindChildRecursive(existing, "PaperBaselineButton");
                    if (btn != null)
                    {
                        paperBaselineButton = btn.GetComponent<Button>();
                    }
                }

                if (reconnectCamerasButton == null)
                {
                    Transform btn = FindChildRecursive(existing, "ReconnectCamerasButton");
                    if (btn != null)
                    {
                        reconnectCamerasButton = btn.GetComponent<Button>();
                    }
                }

                if (adminResultText == null)
                {
                    Transform result = FindChildRecursive(existing, "AdminResult");
                    if (result != null)
                    {
                        adminResultText = result.GetComponent<TextMeshProUGUI>();
                    }
                }

                SetAdminPanelVisible(false);
                return;
            }

            BuildAdminPanel(transform);
            SetAdminPanelVisible(false);
        }

        public void ToggleAdminPanel()
        {
            SetAdminPanelVisible(!adminPanelVisible);
        }

        public void SetAdminPanelVisible(bool visible)
        {
            adminPanelVisible = visible;
            if (adminPanel != null)
            {
                adminPanel.SetActive(visible);
            }

            if (visible)
            {
                RefreshLogChannelToggleVisuals();
                ShowStatus("Admin ON (E 닫기). Reconnect / Paper Check / Log 필터.");
            }
        }

        public void ShowAdminResult(string message)
        {
            if (adminResultText != null)
            {
                adminResultText.text = message ?? string.Empty;
            }

            if (!string.IsNullOrEmpty(message))
            {
                ShowStatus(message);
            }
        }

        private static GameObject CreateStudyCard(string objectName, Transform parent)
        {
            GameObject card = CreateRect(objectName, parent);
            Image image = card.AddComponent<Image>();
            image.sprite = StitchUiTheme.GetRoundedSprite();
            image.type = Image.Type.Sliced;
            image.color = StitchUiTheme.SurfaceLowest;
            return card;
        }

        private static void SetTopLabel(RectTransform rect, float yFromTop, float height)
        {
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(0.5f, 1f);
            rect.anchoredPosition = new Vector2(0f, yFromTop);
            rect.sizeDelta = new Vector2(-28f, height);
        }

        private Button CreateRoundIconButton(
            string objectName,
            Transform parent,
            Vector2 anchorMin,
            Vector2 anchorMax,
            string iconText,
            Color bg)
        {
            GameObject go = CreateRect(objectName, parent);
            RectTransform rect = go.GetComponent<RectTransform>();
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;

            Image image = go.AddComponent<Image>();
            image.sprite = StitchUiTheme.GetRoundedSprite();
            image.type = Image.Type.Sliced;
            image.color = bg;

            Button button = go.AddComponent<Button>();
            button.targetGraphic = image;

            TextMeshProUGUI label = CreateLabel(
                objectName + "Label",
                go.transform,
                iconText,
                14f,
                FontStyles.Bold,
                StitchUiTheme.StudyInk,
                TextAlignmentOptions.Center);
            StretchFull(label.rectTransform, 0f);
            return button;
        }

        private void BuildLeftColumn(Transform parent)
        {
            BuildCameraRail(parent);
        }

        public void EnsureThreeLeftCameraPanels()
        {
            if (FindChildRecursive(transform, "CameraRail") != null)
            {
                return;
            }

            BuildStitchDashboard();
        }

        public void ApplyClaymorphismStyle()
        {
            // StudyScreen 레이아웃은 Figma 플랫 카드 스타일을 유지한다.
        }

        private void PopulateLeftColumn(Transform left)
        {
            // unused legacy
        }

        private void BuildCenterColumn(Transform parent)
        {
            BuildAvatarPanel(parent);
        }

        private void BuildRightColumn(Transform parent)
        {
            BuildChatPanel(parent);
        }

        private void BuildProblemUnderstandingPanel(Transform parent)
        {
            GameObject panel = CreateClayCard("ProblemUnderstandingPanel", parent, StitchUiTheme.SurfaceLowest);
            RectTransform panelRect = panel.GetComponent<RectTransform>();
            // 우측 답안 영역 위에 카드로 띄운다.
            panelRect.anchorMin = new Vector2(0.04f, 0.28f);
            panelRect.anchorMax = new Vector2(0.96f, 0.82f);
            panelRect.offsetMin = Vector2.zero;
            panelRect.offsetMax = Vector2.zero;

            Outline panelOutline = panel.AddComponent<Outline>();
            panelOutline.effectColor = StitchUiTheme.TertiaryFixedDim;
            panelOutline.effectDistance = new Vector2(2f, -2f);

            problemUnderstandingTitleText = CreateLabel(
                "ProblemUnderstandingTitle",
                panel.transform,
                "AI\uAC00 \uC774\uB807\uAC8C \uBB38\uC81C\uB97C \uC77D\uC5C8\uC5B4\uC694",
                18f,
                FontStyles.Bold,
                StitchUiTheme.OnTertiaryContainer,
                TextAlignmentOptions.Left);
            RectTransform titleRect = problemUnderstandingTitleText.rectTransform;
            titleRect.anchorMin = new Vector2(0f, 1f);
            titleRect.anchorMax = new Vector2(1f, 1f);
            titleRect.pivot = new Vector2(0.5f, 1f);
            titleRect.anchoredPosition = new Vector2(0f, -16f);
            titleRect.sizeDelta = new Vector2(-32f, 40f);

            GameObject summaryBox = CreateRect("SummaryBox", panel.transform);
            RectTransform summaryBoxRect = summaryBox.GetComponent<RectTransform>();
            summaryBoxRect.anchorMin = new Vector2(0f, 0.38f);
            summaryBoxRect.anchorMax = new Vector2(1f, 0.82f);
            summaryBoxRect.offsetMin = new Vector2(16f, 0f);
            summaryBoxRect.offsetMax = new Vector2(-16f, 0f);
            Image summaryBg = summaryBox.AddComponent<Image>();
            summaryBg.color = StitchUiTheme.SurfaceContainer;

            problemSummaryText = CreateLabel(
                "ProblemSummaryText",
                summaryBox.transform,
                string.Empty,
                20f,
                FontStyles.Bold,
                StitchUiTheme.Primary,
                TextAlignmentOptions.Center);
            StretchFull(problemSummaryText.rectTransform, 12f);

            confirmUnderstandingButton = CreateActionButton(
                "ConfirmUnderstandingButton",
                panel.transform,
                new Vector2(0.05f, 0.18f),
                new Vector2(0.95f, 0.34f),
                "\uB9DE\uC544\uC694",
                StitchUiTheme.TertiaryContainer,
                StitchUiTheme.OnTertiaryContainer);

            recaptureButton = CreateActionButton(
                "RecaptureButton",
                panel.transform,
                new Vector2(0.05f, 0.04f),
                new Vector2(0.48f, 0.16f),
                "\uB2E4\uC2DC \uCD24\uC601",
                StitchUiTheme.SurfaceContainerHigh,
                StitchUiTheme.OnSurface);

            explainAgainButton = CreateActionButton(
                "ExplainAgainButton",
                panel.transform,
                new Vector2(0.52f, 0.04f),
                new Vector2(0.95f, 0.16f),
                "\uB2E4\uC2DC \uC124\uBA85",
                StitchUiTheme.SurfaceContainerHigh,
                StitchUiTheme.OnSurface);

            problemUnderstandingPanel = panel;
            problemUnderstandingPanel.transform.SetAsLastSibling();
            problemUnderstandingPanel.SetActive(false);
        }

        private void EnsureProblemUnderstandingUi()
        {
            if (problemUnderstandingPanel != null &&
                problemSummaryText != null &&
                confirmUnderstandingButton != null &&
                recaptureButton != null &&
                explainAgainButton != null)
            {
                return;
            }

            // 씬에 배치된 레퍼런스를 찾아본다 (Inspector 연결이 안된 경우)
            if (problemUnderstandingPanel == null)
            {
                Transform panel = FindChildRecursive(transform, "ProblemUnderstandingPanel");
                if (panel != null)
                {
                    problemUnderstandingPanel = panel.gameObject;
                }
            }

            if (problemUnderstandingPanel != null)
            {
                if (problemUnderstandingTitleText == null)
                {
                    Transform title = FindChildRecursive(problemUnderstandingPanel.transform, "ProblemUnderstandingTitle");
                    if (title != null)
                    {
                        problemUnderstandingTitleText = title.GetComponent<TextMeshProUGUI>();
                    }
                }

                if (problemSummaryText == null)
                {
                    Transform summary = FindChildRecursive(problemUnderstandingPanel.transform, "ProblemSummaryText");
                    if (summary != null)
                    {
                        problemSummaryText = summary.GetComponent<TextMeshProUGUI>();
                    }
                }

                if (confirmUnderstandingButton == null)
                {
                    Transform confirm = FindChildRecursive(problemUnderstandingPanel.transform, "ConfirmUnderstandingButton");
                    if (confirm != null)
                    {
                        confirmUnderstandingButton = confirm.GetComponent<Button>();
                    }
                }

                if (recaptureButton == null)
                {
                    Transform recapture = FindChildRecursive(problemUnderstandingPanel.transform, "RecaptureButton");
                    if (recapture != null)
                    {
                        recaptureButton = recapture.GetComponent<Button>();
                    }
                }

                if (explainAgainButton == null)
                {
                    Transform explain = FindChildRecursive(problemUnderstandingPanel.transform, "ExplainAgainButton");
                    if (explain != null)
                    {
                        explainAgainButton = explain.GetComponent<Button>();
                    }
                }
            }

            // 여전히 없으면 경고만 출력 (전체 UI를 다시 빌드하지 않음)
            if (problemUnderstandingPanel == null)
            {
                Debug.LogWarning("[UIManager] ProblemUnderstandingPanel not found. Run 'MathMentor > Apply Stitch Dashboard UI' from editor menu.");
            }
        }

        private void EnsureCanvasScaler()
        {
            Canvas canvas = GetComponent<Canvas>();
            if (canvas == null)
            {
                canvas = gameObject.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            }

            CanvasScaler scaler = GetComponent<CanvasScaler>();
            if (scaler == null)
            {
                scaler = gameObject.AddComponent<CanvasScaler>();
            }

            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            if (GetComponent<GraphicRaycaster>() == null)
            {
                gameObject.AddComponent<GraphicRaycaster>();
            }
        }

        private void ClearExistingUiChildren()
        {
            // Destroy()는 프레임 끝으로 미뤄져 新旧 UI가 한동안 겹친다. 즉시 제거한다.
            for (int i = transform.childCount - 1; i >= 0; i--)
            {
                Transform child = transform.GetChild(i);
                DestroyImmediate(child.gameObject);
            }
        }

        private static GameObject CreateRect(string objectName, Transform parent)
        {
            GameObject go = new GameObject(objectName, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            return go;
        }

        private static GameObject CreateCard(string objectName, Transform parent, Color color)
        {
            return CreateClayCard(objectName, parent, color);
        }

        private static GameObject CreateClayCard(string objectName, Transform parent, Color color)
        {
            GameObject card = CreateRect(objectName, parent);
            Image image = card.AddComponent<Image>();
            image.color = color;
            StitchUiTheme.ApplyClayRaised(image);
            return card;
        }

        private static void ClearChildren(Transform parent)
        {
            for (int i = parent.childCount - 1; i >= 0; i--)
            {
                DestroyImmediate(parent.GetChild(i).gameObject);
            }
        }

        private static Transform FindChildRecursive(Transform root, string objectName)
        {
            if (root.name == objectName)
            {
                return root;
            }

            for (int i = 0; i < root.childCount; i++)
            {
                Transform found = FindChildRecursive(root.GetChild(i), objectName);
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        private static void StretchFull(RectTransform rect, float padding)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(padding, padding);
            rect.offsetMax = new Vector2(-padding, -padding);
        }

        private TextMeshProUGUI CreateLabel(
            string objectName,
            Transform parent,
            string textValue,
            float fontSize,
            FontStyles fontStyle,
            Color color,
            TextAlignmentOptions alignment)
        {
            GameObject textObject = new GameObject(objectName, typeof(RectTransform), typeof(TextMeshProUGUI));
            textObject.transform.SetParent(parent, false);

            TextMeshProUGUI text = textObject.GetComponent<TextMeshProUGUI>();
            text.font = defaultFont;
            text.fontSize = fontSize;
            text.fontStyle = fontStyle;
            text.color = color;
            text.text = textValue;
            text.alignment = alignment;
            text.textWrappingMode = TextWrappingModes.Normal;
            text.raycastTarget = false;
            return text;
        }

        private static RawImage CreateRawImage(string objectName, Transform parent)
        {
            GameObject go = new GameObject(objectName, typeof(RectTransform), typeof(RawImage));
            go.transform.SetParent(parent, false);
            RawImage rawImage = go.GetComponent<RawImage>();
            rawImage.color = Color.white;
            return rawImage;
        }

        // 카드 안 뷰포트에 비율을 유지한 채 맞추는 RawImage를 만든다.
        private static RawImage CreateAspectFittedRawImage(
            string objectName,
            Transform parent,
            Color placeholderColor,
            float defaultAspect)
        {
            GameObject viewport = CreateRect(objectName + "Viewport", parent);
            RectTransform viewportRect = viewport.GetComponent<RectTransform>();
            StretchFull(viewportRect, 16f);
            viewportRect.offsetMin = new Vector2(16f, 16f);
            viewportRect.offsetMax = new Vector2(-16f, -40f);

            Image viewportBg = viewport.AddComponent<Image>();
            viewportBg.color = StitchUiTheme.SurfaceContainerLow;
            viewportBg.raycastTarget = false;

            Mask mask = viewport.AddComponent<Mask>();
            mask.showMaskGraphic = true;

            RawImage rawImage = CreateRawImage(objectName, viewport.transform);
            RectTransform rawRect = rawImage.rectTransform;
            rawRect.anchorMin = Vector2.zero;
            rawRect.anchorMax = Vector2.one;
            rawRect.offsetMin = Vector2.zero;
            rawRect.offsetMax = Vector2.zero;
            rawImage.color = placeholderColor;

            AspectRatioFitter fitter = rawImage.gameObject.AddComponent<AspectRatioFitter>();
            fitter.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
            fitter.aspectRatio = defaultAspect;

            return rawImage;
        }

        private void CreateBadge(
            Transform parent,
            string objectName,
            string label,
            Color background,
            Color foreground)
        {
            GameObject badge = CreateRect(objectName, parent);
            RectTransform badgeRect = badge.GetComponent<RectTransform>();
            badgeRect.anchorMin = new Vector2(0f, 1f);
            badgeRect.anchorMax = new Vector2(0f, 1f);
            badgeRect.pivot = new Vector2(0f, 1f);
            badgeRect.anchoredPosition = new Vector2(12f, -10f);
            badgeRect.sizeDelta = new Vector2(150f, 28f);

            Image badgeBg = badge.AddComponent<Image>();
            badgeBg.color = background;
            badgeBg.raycastTarget = false;
            StitchUiTheme.ApplyClayRaised(badgeBg);

            TextMeshProUGUI badgeText = CreateLabel(
                "Label",
                badge.transform,
                label,
                12f,
                FontStyles.Bold,
                foreground,
                TextAlignmentOptions.Center);
            StretchFull(badgeText.rectTransform, 2f);
        }

        private Button CreateActionButton(
            string objectName,
            Transform parent,
            Vector2 anchorMin,
            Vector2 anchorMax,
            string label,
            Color background,
            Color foreground)
        {
            GameObject buttonObject = new GameObject(objectName, typeof(RectTransform), typeof(Image), typeof(Button));
            buttonObject.transform.SetParent(parent, false);

            RectTransform rect = buttonObject.GetComponent<RectTransform>();
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;

            Image image = buttonObject.GetComponent<Image>();
            image.color = background;
            bool emphasize = objectName.Contains("Record") || objectName.Contains("Confirm");
            StitchUiTheme.ApplyClayRaised(image, emphasize);

            TextMeshProUGUI labelText = CreateLabel(
                "Label",
                buttonObject.transform,
                label,
                16f,
                FontStyles.Bold,
                foreground,
                TextAlignmentOptions.Center);
            StretchFull(labelText.rectTransform, 4f);

            return buttonObject.GetComponent<Button>();
        }

        private TMP_InputField CreateInputField(Transform parent)
        {
            GameObject inputObject = new GameObject("InputField", typeof(RectTransform), typeof(Image), typeof(TMP_InputField));
            inputObject.transform.SetParent(parent, false);

            Image background = inputObject.GetComponent<Image>();
            background.color = StitchUiTheme.SurfaceLowest;
            StitchUiTheme.ApplyClayInset(background);

            GameObject textArea = CreateRect("Text Area", inputObject.transform);
            RectTransform textAreaRect = textArea.GetComponent<RectTransform>();
            StretchFull(textAreaRect, 8f);

            TextMeshProUGUI placeholder = CreateLabel(
                "Placeholder",
                textArea.transform,
                "\uC120\uC0DD\uB2D8, \uC774 \uBB38\uC81C \uC5B4\uB5BB\uAC8C \uD480\uC5B4\uC57C \uD574\uC694?",
                16f,
                FontStyles.Italic,
                new Color(StitchUiTheme.OnSurfaceVariant.r, StitchUiTheme.OnSurfaceVariant.g, StitchUiTheme.OnSurfaceVariant.b, 0.55f),
                TextAlignmentOptions.Left);
            StretchFull(placeholder.rectTransform, 0f);

            TextMeshProUGUI inputText = CreateLabel(
                "Text",
                textArea.transform,
                string.Empty,
                16f,
                FontStyles.Normal,
                StitchUiTheme.OnSurface,
                TextAlignmentOptions.Left);
            StretchFull(inputText.rectTransform, 0f);
            inputText.raycastTarget = true;

            TMP_InputField field = inputObject.GetComponent<TMP_InputField>();
            field.textViewport = textAreaRect;
            field.textComponent = inputText;
            field.placeholder = placeholder;
            field.lineType = TMP_InputField.LineType.SingleLine;
            field.fontAsset = defaultFont;
            return field;
        }

        private void BindButtonListeners()
        {
            if (sendButton != null)
            {
                sendButton.onClick.AddListener(HandleSendClicked);
            }

            if (captureButton != null)
            {
                captureButton.onClick.AddListener(HandleCaptureClicked);
            }

            if (cameraRailToggleButton != null)
            {
                cameraRailToggleButton.onClick.AddListener(ToggleCamerasVisible);
            }

            if (recordAudioButton != null)
            {
                recordAudioButton.onClick.AddListener(HandleRecordAudioClicked);
            }

            if (confirmUnderstandingButton != null)
            {
                confirmUnderstandingButton.onClick.AddListener(HandleConfirmUnderstandingClicked);
            }

            if (recaptureButton != null)
            {
                recaptureButton.onClick.AddListener(HandleRecaptureClicked);
            }

            if (explainAgainButton != null)
            {
                explainAgainButton.onClick.AddListener(HandleExplainAgainClicked);
            }

            if (paperCheckButton != null)
            {
                paperCheckButton.onClick.AddListener(HandlePaperCheckClicked);
            }

            if (paperBaselineButton != null)
            {
                paperBaselineButton.onClick.AddListener(HandlePaperBaselineClicked);
            }

            if (reconnectCamerasButton != null)
            {
                reconnectCamerasButton.onClick.AddListener(HandleReconnectCamerasClicked);
            }

            if (sessionEndButton != null)
            {
                sessionEndButton.onClick.AddListener(HandleSessionEndClicked);
            }

            if (nextProblemButton != null)
            {
                nextProblemButton.onClick.AddListener(HandleNextProblemClicked);
            }

            if (openStudyNotesButton != null)
            {
                openStudyNotesButton.onClick.AddListener(HandleOpenStudyNotesClicked);
            }

            if (studyNotesCloseButton != null)
            {
                studyNotesCloseButton.onClick.AddListener(HandleStudyNotesCloseClicked);
            }

            if (studyNotesReplayButton != null)
            {
                studyNotesReplayButton.onClick.AddListener(HandleStudyNotesReplayClicked);
            }
        }

        private void UnbindButtonListeners()
        {
            if (sendButton != null)
            {
                sendButton.onClick.RemoveListener(HandleSendClicked);
            }

            if (captureButton != null)
            {
                captureButton.onClick.RemoveListener(HandleCaptureClicked);
            }

            if (cameraRailToggleButton != null)
            {
                cameraRailToggleButton.onClick.RemoveListener(ToggleCamerasVisible);
            }

            if (recordAudioButton != null)
            {
                recordAudioButton.onClick.RemoveListener(HandleRecordAudioClicked);
            }

            if (confirmUnderstandingButton != null)
            {
                confirmUnderstandingButton.onClick.RemoveListener(HandleConfirmUnderstandingClicked);
            }

            if (recaptureButton != null)
            {
                recaptureButton.onClick.RemoveListener(HandleRecaptureClicked);
            }

            if (explainAgainButton != null)
            {
                explainAgainButton.onClick.RemoveListener(HandleExplainAgainClicked);
            }

            if (paperCheckButton != null)
            {
                paperCheckButton.onClick.RemoveListener(HandlePaperCheckClicked);
            }

            if (paperBaselineButton != null)
            {
                paperBaselineButton.onClick.RemoveListener(HandlePaperBaselineClicked);
            }

            if (reconnectCamerasButton != null)
            {
                reconnectCamerasButton.onClick.RemoveListener(HandleReconnectCamerasClicked);
            }

            if (sessionEndButton != null)
            {
                sessionEndButton.onClick.RemoveListener(HandleSessionEndClicked);
            }

            if (nextProblemButton != null)
            {
                nextProblemButton.onClick.RemoveListener(HandleNextProblemClicked);
            }

            if (openStudyNotesButton != null)
            {
                openStudyNotesButton.onClick.RemoveListener(HandleOpenStudyNotesClicked);
            }

            if (studyNotesCloseButton != null)
            {
                studyNotesCloseButton.onClick.RemoveListener(HandleStudyNotesCloseClicked);
            }

            if (studyNotesReplayButton != null)
            {
                studyNotesReplayButton.onClick.RemoveListener(HandleStudyNotesReplayClicked);
            }

            if (capturedPrevButton != null)
            {
                capturedPrevButton.onClick.RemoveListener(HandleCapturedPrevClicked);
            }

            if (capturedNextButton != null)
            {
                capturedNextButton.onClick.RemoveListener(HandleCapturedNextClicked);
            }
        }

        private void SetProblemUnderstandingInteractable(bool interactable)
        {
            if (confirmUnderstandingButton != null)
            {
                confirmUnderstandingButton.interactable = interactable;
            }

            if (recaptureButton != null)
            {
                recaptureButton.interactable = interactable;
            }

            if (explainAgainButton != null)
            {
                explainAgainButton.interactable = interactable;
            }
        }

        // 씬에 남아 있는 CaptionBar를 숨긴다.
        private void HideCaptionBar()
        {
            Transform captionBar = FindChildRecursive(transform, "CaptionBar");
            if (captionBar != null)
            {
                captionBar.gameObject.SetActive(false);
            }

            Transform captionTextTransform = FindChildRecursive(transform, "CaptionText");
            if (captionTextTransform != null)
            {
                captionTextTransform.gameObject.SetActive(false);
            }
        }

        private void HandleSendClicked()
        {
            SendRequested?.Invoke();
        }

        private void HandleCaptureClicked()
        {
            CaptureRequested?.Invoke();
        }

        private void HandleRecordAudioClicked()
        {
            RecordAudioRequested?.Invoke();
        }

        private void HandleConfirmUnderstandingClicked()
        {
            UnderstandingConfirmed?.Invoke();
        }

        private void HandleRecaptureClicked()
        {
            RecaptureRequested?.Invoke();
        }

        private void HandleExplainAgainClicked()
        {
            ExplainAgainRequested?.Invoke();
        }

        private void HandlePaperCheckClicked()
        {
            PaperCheckRequested?.Invoke();
        }

        private void HandlePaperBaselineClicked()
        {
            PaperBaselineRequested?.Invoke();
        }

        private void HandleReconnectCamerasClicked()
        {
            CameraReconnectRequested?.Invoke();
        }

        private void HandleSessionEndClicked()
        {
            SessionEndRequested?.Invoke();
        }

        private void HandleNextProblemClicked()
        {
            NextProblemRequested?.Invoke();
        }

        private void HandleOpenStudyNotesClicked()
        {
            StudyNotesOpenRequested?.Invoke();
        }

        private void HandleStudyNotesCloseClicked()
        {
            SetStudyNotesVisible(false);
            ShowStatus("학습 화면으로 돌아왔어요.");
        }

        private void HandleStudyNotesReplayClicked()
        {
            if (string.IsNullOrEmpty(selectedStudyNoteId))
            {
                ShowStatus("문제를 먼저 선택해 주세요.");
                return;
            }

            StudyNoteReplayRequested?.Invoke(selectedStudyNoteId);
        }

        public void ShowStudyNotes(List<MathMentor.Utils.StudyNoteRecord> notes, string selectId = null)
        {
            EnsureStudyNotesPanel();
            cachedStudyNotes.Clear();
            if (notes != null)
            {
                cachedStudyNotes.AddRange(notes);
            }

            if (studyNotesCountText != null)
            {
                studyNotesCountText.text = cachedStudyNotes.Count + "개";
            }

            RebuildStudyNotesList();

            string idToSelect = selectId;
            if (string.IsNullOrEmpty(idToSelect) && cachedStudyNotes.Count > 0)
            {
                idToSelect = cachedStudyNotes[0].id;
            }

            if (!string.IsNullOrEmpty(idToSelect))
            {
                SelectStudyNote(idToSelect);
            }
            else
            {
                ClearStudyNoteDetail();
            }

            SetStudyNotesVisible(true);
        }

        public void SetStudyNotesVisible(bool visible)
        {
            if (studyNotesPanel != null)
            {
                studyNotesPanel.SetActive(visible);
            }
        }

        private void EnsureStudyNotesPanel()
        {
            if (studyNotesPanel != null)
            {
                return;
            }

            Transform root = FindChildRecursive(transform, DashboardRootName);
            BuildStudyNotesPanel(root != null ? root : transform);
        }

        // Figma HistoryScreen: 목록(좌) + 상세(우). 사이드바 아이콘 레일은 MVP에서 생략.
        private void BuildStudyNotesPanel(Transform parent)
        {
            GameObject panel = CreateRect("StudyNotesPanel", parent);
            studyNotesPanel = panel;
            RectTransform panelRect = panel.GetComponent<RectTransform>();
            StretchFull(panelRect, 0f);
            panel.transform.SetAsLastSibling();

            Image panelBg = panel.AddComponent<Image>();
            panelBg.color = StitchUiTheme.StudyBackground;

            // Left list column ~38%
            GameObject listCol = CreateRect("StudyNotesListCol", panel.transform);
            RectTransform listRect = listCol.GetComponent<RectTransform>();
            listRect.anchorMin = new Vector2(0f, 0f);
            listRect.anchorMax = new Vector2(0.38f, 1f);
            listRect.offsetMin = new Vector2(16f, 16f);
            listRect.offsetMax = new Vector2(-8f, -16f);
            Image listBg = listCol.AddComponent<Image>();
            listBg.sprite = StitchUiTheme.GetRoundedSprite();
            listBg.type = Image.Type.Sliced;
            listBg.color = StitchUiTheme.SurfaceLowest;

            TextMeshProUGUI listTitle = CreateLabel(
                "StudyNotesTitle",
                listCol.transform,
                "내가 푼 문제",
                22f,
                FontStyles.Bold,
                StitchUiTheme.StudyInk,
                TextAlignmentOptions.Left);
            RectTransform listTitleRect = listTitle.rectTransform;
            listTitleRect.anchorMin = new Vector2(0f, 1f);
            listTitleRect.anchorMax = new Vector2(0.7f, 1f);
            listTitleRect.pivot = new Vector2(0f, 1f);
            listTitleRect.anchoredPosition = new Vector2(20f, -18f);
            listTitleRect.sizeDelta = new Vector2(0f, 32f);

            studyNotesCountText = CreateLabel(
                "StudyNotesCount",
                listCol.transform,
                "0개",
                14f,
                FontStyles.Normal,
                StitchUiTheme.StudyMuted,
                TextAlignmentOptions.Right);
            RectTransform countRect = studyNotesCountText.rectTransform;
            countRect.anchorMin = new Vector2(0.7f, 1f);
            countRect.anchorMax = new Vector2(1f, 1f);
            countRect.pivot = new Vector2(1f, 1f);
            countRect.anchoredPosition = new Vector2(-20f, -22f);
            countRect.sizeDelta = new Vector2(0f, 24f);

            GameObject scrollGo = CreateRect("StudyNotesListScroll", listCol.transform);
            RectTransform scrollRect = scrollGo.GetComponent<RectTransform>();
            scrollRect.anchorMin = new Vector2(0f, 0f);
            scrollRect.anchorMax = new Vector2(1f, 1f);
            scrollRect.offsetMin = new Vector2(12f, 12f);
            scrollRect.offsetMax = new Vector2(-12f, -60f);
            ScrollRect scroll = scrollGo.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.vertical = true;
            Image scrollImg = scrollGo.AddComponent<Image>();
            scrollImg.color = new Color(1f, 1f, 1f, 0.01f);

            GameObject content = CreateRect("StudyNotesListContent", scrollGo.transform);
            studyNotesListContent = content.GetComponent<RectTransform>();
            studyNotesListContent.anchorMin = new Vector2(0f, 1f);
            studyNotesListContent.anchorMax = new Vector2(1f, 1f);
            studyNotesListContent.pivot = new Vector2(0.5f, 1f);
            studyNotesListContent.anchoredPosition = Vector2.zero;
            studyNotesListContent.sizeDelta = new Vector2(0f, 0f);
            VerticalLayoutGroup listLayout = content.AddComponent<VerticalLayoutGroup>();
            listLayout.spacing = 10f;
            listLayout.padding = new RectOffset(4, 4, 4, 4);
            listLayout.childControlHeight = true;
            listLayout.childControlWidth = true;
            listLayout.childForceExpandHeight = false;
            listLayout.childForceExpandWidth = true;
            ContentSizeFitter listFitter = content.AddComponent<ContentSizeFitter>();
            listFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            scroll.content = studyNotesListContent;
            scroll.viewport = scrollRect;

            // Right detail
            GameObject detailCol = CreateRect("StudyNotesDetailCol", panel.transform);
            RectTransform detailRect = detailCol.GetComponent<RectTransform>();
            detailRect.anchorMin = new Vector2(0.38f, 0f);
            detailRect.anchorMax = new Vector2(1f, 1f);
            detailRect.offsetMin = new Vector2(8f, 16f);
            detailRect.offsetMax = new Vector2(-16f, -16f);
            Image detailBg = detailCol.AddComponent<Image>();
            detailBg.sprite = StitchUiTheme.GetRoundedSprite();
            detailBg.type = Image.Type.Sliced;
            detailBg.color = StitchUiTheme.SurfaceLowest;

            studyNotesCloseButton = CreateActionButton(
                "StudyNotesCloseButton",
                detailCol.transform,
                new Vector2(0.02f, 0.92f),
                new Vector2(0.18f, 0.98f),
                "닫기",
                StitchUiTheme.StudyTealSoft,
                StitchUiTheme.StudyTeal);

            studyNotesReplayButton = CreateActionButton(
                "StudyNotesReplayButton",
                detailCol.transform,
                new Vector2(0.68f, 0.92f),
                new Vector2(0.98f, 0.98f),
                "이 문제 다시 풀기",
                StitchUiTheme.StudyTeal,
                Color.white);

            studyNotesDetailTitle = CreateLabel(
                "StudyNotesDetailTitle",
                detailCol.transform,
                "문제를 선택하세요",
                20f,
                FontStyles.Bold,
                StitchUiTheme.StudyInk,
                TextAlignmentOptions.Left);
            RectTransform detailTitleRect = studyNotesDetailTitle.rectTransform;
            detailTitleRect.anchorMin = new Vector2(0f, 1f);
            detailTitleRect.anchorMax = new Vector2(1f, 1f);
            detailTitleRect.pivot = new Vector2(0.5f, 1f);
            detailTitleRect.anchoredPosition = new Vector2(0f, -70f);
            detailTitleRect.sizeDelta = new Vector2(-40f, 36f);

            studyNotesDetailMeta = CreateLabel(
                "StudyNotesDetailMeta",
                detailCol.transform,
                string.Empty,
                13f,
                FontStyles.Normal,
                StitchUiTheme.StudyMuted,
                TextAlignmentOptions.Left);
            RectTransform metaRect = studyNotesDetailMeta.rectTransform;
            metaRect.anchorMin = new Vector2(0f, 1f);
            metaRect.anchorMax = new Vector2(1f, 1f);
            metaRect.pivot = new Vector2(0.5f, 1f);
            metaRect.anchoredPosition = new Vector2(0f, -108f);
            metaRect.sizeDelta = new Vector2(-40f, 24f);

            // Problem / answer cards
            GameObject problemCard = CreateStudyCard("OriginalProblemCard", detailCol.transform);
            RectTransform problemCardRect = problemCard.GetComponent<RectTransform>();
            problemCardRect.anchorMin = new Vector2(0.03f, 0.55f);
            problemCardRect.anchorMax = new Vector2(0.48f, 0.78f);
            problemCardRect.offsetMin = Vector2.zero;
            problemCardRect.offsetMax = Vector2.zero;
            TextMeshProUGUI problemLabel = CreateLabel(
                "OriginalProblemLabel",
                problemCard.transform,
                "원본 문제",
                12f,
                FontStyles.Bold,
                StitchUiTheme.StudyMuted,
                TextAlignmentOptions.Left);
            SetTopLabel(problemLabel.rectTransform, 8f, 20f);

            studyNotesProblemBody = CreateLabel(
                "StudyNotesProblemBody",
                problemCard.transform,
                string.Empty,
                15f,
                FontStyles.Normal,
                StitchUiTheme.StudyInk,
                TextAlignmentOptions.TopLeft);
            RectTransform bodyRect = studyNotesProblemBody.rectTransform;
            bodyRect.anchorMin = new Vector2(0f, 0f);
            bodyRect.anchorMax = new Vector2(1f, 1f);
            bodyRect.offsetMin = new Vector2(14f, 12f);
            bodyRect.offsetMax = new Vector2(-14f, -36f);
            studyNotesProblemBody.textWrappingMode = TextWrappingModes.Normal;

            GameObject answerCard = CreateStudyCard("FinalAnswerCard", detailCol.transform);
            RectTransform answerCardRect = answerCard.GetComponent<RectTransform>();
            answerCardRect.anchorMin = new Vector2(0.52f, 0.55f);
            answerCardRect.anchorMax = new Vector2(0.97f, 0.78f);
            answerCardRect.offsetMin = Vector2.zero;
            answerCardRect.offsetMax = Vector2.zero;
            TextMeshProUGUI answerLabel = CreateLabel(
                "FinalAnswerLabel",
                answerCard.transform,
                "최종 답 / 요약",
                12f,
                FontStyles.Bold,
                StitchUiTheme.StudyMuted,
                TextAlignmentOptions.Left);
            SetTopLabel(answerLabel.rectTransform, 8f, 20f);
            studyNotesFinalAnswer = CreateLabel(
                "StudyNotesFinalAnswer",
                answerCard.transform,
                string.Empty,
                18f,
                FontStyles.Bold,
                StitchUiTheme.Tertiary,
                TextAlignmentOptions.TopLeft);
            RectTransform ansRect = studyNotesFinalAnswer.rectTransform;
            ansRect.anchorMin = new Vector2(0f, 0f);
            ansRect.anchorMax = new Vector2(1f, 1f);
            ansRect.offsetMin = new Vector2(14f, 12f);
            ansRect.offsetMax = new Vector2(-14f, -36f);
            studyNotesFinalAnswer.textWrappingMode = TextWrappingModes.Normal;

            TextMeshProUGUI chatTitle = CreateLabel(
                "StudyNotesChatTitle",
                detailCol.transform,
                "AI 선생님과의 대화",
                15f,
                FontStyles.Bold,
                StitchUiTheme.StudyInk,
                TextAlignmentOptions.Left);
            RectTransform chatTitleRect = chatTitle.rectTransform;
            chatTitleRect.anchorMin = new Vector2(0f, 0.5f);
            chatTitleRect.anchorMax = new Vector2(1f, 0.5f);
            chatTitleRect.pivot = new Vector2(0.5f, 1f);
            chatTitleRect.anchoredPosition = new Vector2(0f, 0f);
            chatTitleRect.sizeDelta = new Vector2(-40f, 24f);
            // place under cards
            chatTitleRect.anchorMin = new Vector2(0.03f, 0.48f);
            chatTitleRect.anchorMax = new Vector2(0.97f, 0.52f);
            chatTitleRect.offsetMin = Vector2.zero;
            chatTitleRect.offsetMax = Vector2.zero;

            GameObject chatScrollGo = CreateRect("StudyNotesChatScroll", detailCol.transform);
            RectTransform chatScrollRect = chatScrollGo.GetComponent<RectTransform>();
            chatScrollRect.anchorMin = new Vector2(0.03f, 0.04f);
            chatScrollRect.anchorMax = new Vector2(0.97f, 0.47f);
            chatScrollRect.offsetMin = Vector2.zero;
            chatScrollRect.offsetMax = Vector2.zero;
            ScrollRect chatScroll = chatScrollGo.AddComponent<ScrollRect>();
            chatScroll.horizontal = false;
            chatScroll.vertical = true;
            Image chatScrollBg = chatScrollGo.AddComponent<Image>();
            chatScrollBg.color = StitchUiTheme.StudyBackground;

            GameObject chatContent = CreateRect("StudyNotesChatContent", chatScrollGo.transform);
            studyNotesChatContent = chatContent.GetComponent<RectTransform>();
            studyNotesChatContent.anchorMin = new Vector2(0f, 1f);
            studyNotesChatContent.anchorMax = new Vector2(1f, 1f);
            studyNotesChatContent.pivot = new Vector2(0.5f, 1f);
            studyNotesChatContent.anchoredPosition = Vector2.zero;
            studyNotesChatContent.sizeDelta = new Vector2(0f, 0f);
            VerticalLayoutGroup chatLayout = chatContent.AddComponent<VerticalLayoutGroup>();
            chatLayout.spacing = 8f;
            chatLayout.padding = new RectOffset(10, 10, 10, 10);
            chatLayout.childControlHeight = true;
            chatLayout.childControlWidth = true;
            chatLayout.childForceExpandHeight = false;
            chatLayout.childForceExpandWidth = true;
            ContentSizeFitter chatFitter = chatContent.AddComponent<ContentSizeFitter>();
            chatFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            chatScroll.content = studyNotesChatContent;
            chatScroll.viewport = chatScrollRect;

            studyNotesPanel.SetActive(false);
        }

        private void RebuildStudyNotesList()
        {
            if (studyNotesListContent == null)
            {
                return;
            }

            for (int i = studyNotesListContent.childCount - 1; i >= 0; i--)
            {
                UnityEngine.Object.Destroy(studyNotesListContent.GetChild(i).gameObject);
            }

            if (cachedStudyNotes.Count == 0)
            {
                TextMeshProUGUI empty = CreateLabel(
                    "EmptyNotes",
                    studyNotesListContent,
                    "아직 저장된 학습노트가 없어요.\n학습 종료를 누르면 여기에 쌓여요.",
                    14f,
                    FontStyles.Normal,
                    StitchUiTheme.StudyMuted,
                    TextAlignmentOptions.Center);
                empty.rectTransform.sizeDelta = new Vector2(0f, 80f);
                LayoutElement emptyLe = empty.gameObject.AddComponent<LayoutElement>();
                emptyLe.minHeight = 80f;
                emptyLe.preferredHeight = 80f;
                return;
            }

            for (int i = 0; i < cachedStudyNotes.Count; i++)
            {
                MathMentor.Utils.StudyNoteRecord note = cachedStudyNotes[i];
                CreateStudyNoteListCard(note);
            }

            LayoutRebuilder.ForceRebuildLayoutImmediate(studyNotesListContent);
        }

        private void CreateStudyNoteListCard(MathMentor.Utils.StudyNoteRecord note)
        {
            bool selected = note.id == selectedStudyNoteId;
            GameObject card = CreateRect("NoteCard_" + note.id, studyNotesListContent);
            Image bg = card.AddComponent<Image>();
            bg.sprite = StitchUiTheme.GetRoundedSprite();
            bg.type = Image.Type.Sliced;
            bg.color = selected ? StitchUiTheme.StudyTealSoft : StitchUiTheme.SurfaceLowest;
            Outline outline = card.AddComponent<Outline>();
            outline.effectColor = selected ? StitchUiTheme.StudyTeal : StitchUiTheme.StudyHairline;
            outline.effectDistance = new Vector2(1.5f, -1.5f);

            LayoutElement le = card.AddComponent<LayoutElement>();
            le.minHeight = 96f;
            le.preferredHeight = 96f;

            VerticalLayoutGroup layout = card.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(12, 12, 10, 10);
            layout.spacing = 4f;
            layout.childControlHeight = true;
            layout.childControlWidth = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            string statusLabel = note.status == "completed" ? "완료" : "진행 중";
            string concept = string.IsNullOrWhiteSpace(note.concept) ? "개념 미정" : note.concept;
            TextMeshProUGUI head = CreateLabel(
                "CardHead",
                card.transform,
                concept + "  /  " + statusLabel,
                12f,
                FontStyles.Bold,
                StitchUiTheme.StudyTeal,
                TextAlignmentOptions.Left);
            head.gameObject.AddComponent<LayoutElement>().preferredHeight = 18f;

            string summary = string.IsNullOrWhiteSpace(note.problemSummary)
                ? "(문제 요약 없음)"
                : note.problemSummary;
            if (summary.Length > 70)
            {
                summary = summary.Substring(0, 70) + "...";
            }

            TextMeshProUGUI body = CreateLabel(
                "CardBody",
                card.transform,
                summary,
                14f,
                FontStyles.Normal,
                StitchUiTheme.StudyInk,
                TextAlignmentOptions.Left);
            body.textWrappingMode = TextWrappingModes.Normal;
            body.gameObject.AddComponent<LayoutElement>().flexibleHeight = 1f;

            TextMeshProUGUI foot = CreateLabel(
                "CardFoot",
                card.transform,
                MathMentor.Utils.StudyNoteStore.FormatDisplayDate(note.updatedAt) +
                "  /  " + note.turnCount + "턴",
                11f,
                FontStyles.Normal,
                StitchUiTheme.StudyMuted,
                TextAlignmentOptions.Left);
            foot.gameObject.AddComponent<LayoutElement>().preferredHeight = 16f;

            Button button = card.AddComponent<Button>();
            button.targetGraphic = bg;
            string capturedId = note.id;
            button.onClick.AddListener(() => SelectStudyNote(capturedId));
        }

        private void SelectStudyNote(string id)
        {
            selectedStudyNoteId = id ?? string.Empty;
            MathMentor.Utils.StudyNoteRecord full =
                new MathMentor.Utils.StudyNoteStore().LoadNote(selectedStudyNoteId);
            if (full == null)
            {
                for (int i = 0; i < cachedStudyNotes.Count; i++)
                {
                    if (cachedStudyNotes[i].id == selectedStudyNoteId)
                    {
                        full = cachedStudyNotes[i];
                        break;
                    }
                }
            }

            RebuildStudyNotesList();
            if (full == null)
            {
                ClearStudyNoteDetail();
                return;
            }

            if (studyNotesDetailTitle != null)
            {
                studyNotesDetailTitle.text = string.IsNullOrWhiteSpace(full.problemSummary)
                    ? "(문제 요약 없음)"
                    : full.problemSummary;
            }

            if (studyNotesDetailMeta != null)
            {
                string concept = string.IsNullOrWhiteSpace(full.concept) ? "개념 미정" : full.concept;
                string status = full.status == "completed" ? "완료" : "진행 중";
                studyNotesDetailMeta.text =
                    concept + "  /  " + status + "  /  " +
                    MathMentor.Utils.StudyNoteStore.FormatDisplayDate(full.updatedAt);
            }

            if (studyNotesProblemBody != null)
            {
                studyNotesProblemBody.text = full.problemSummary ?? string.Empty;
            }

            if (studyNotesFinalAnswer != null)
            {
                if (!string.IsNullOrWhiteSpace(full.finalAnswer))
                {
                    studyNotesFinalAnswer.text = full.finalAnswer;
                }
                else if (!string.IsNullOrWhiteSpace(full.lastNote))
                {
                    studyNotesFinalAnswer.text = full.lastNote;
                }
                else
                {
                    studyNotesFinalAnswer.text = "(아직 요약 없음)";
                }
            }

            RebuildStudyNoteChat(full);
        }

        private void ClearStudyNoteDetail()
        {
            if (studyNotesDetailTitle != null)
            {
                studyNotesDetailTitle.text = "문제를 선택하세요";
            }

            if (studyNotesDetailMeta != null)
            {
                studyNotesDetailMeta.text = string.Empty;
            }

            if (studyNotesProblemBody != null)
            {
                studyNotesProblemBody.text = string.Empty;
            }

            if (studyNotesFinalAnswer != null)
            {
                studyNotesFinalAnswer.text = string.Empty;
            }

            if (studyNotesChatContent != null)
            {
                for (int i = studyNotesChatContent.childCount - 1; i >= 0; i--)
                {
                    UnityEngine.Object.Destroy(studyNotesChatContent.GetChild(i).gameObject);
                }
            }
        }

        private void RebuildStudyNoteChat(MathMentor.Utils.StudyNoteRecord note)
        {
            if (studyNotesChatContent == null)
            {
                return;
            }

            for (int i = studyNotesChatContent.childCount - 1; i >= 0; i--)
            {
                UnityEngine.Object.Destroy(studyNotesChatContent.GetChild(i).gameObject);
            }

            if (note.turns == null || note.turns.Count == 0)
            {
                TextMeshProUGUI empty = CreateLabel(
                    "EmptyChat",
                    studyNotesChatContent,
                    "저장된 대화가 없어요.",
                    13f,
                    FontStyles.Normal,
                    StitchUiTheme.StudyMuted,
                    TextAlignmentOptions.Left);
                empty.gameObject.AddComponent<LayoutElement>().minHeight = 28f;
                return;
            }

            for (int i = 0; i < note.turns.Count; i++)
            {
                MathMentor.Utils.StudyNoteTurn turn = note.turns[i];
                bool fromUser = turn.role == "user";
                string message;
                if (fromUser)
                {
                    message = turn.user;
                }
                else if (!string.IsNullOrWhiteSpace(turn.speech))
                {
                    message = turn.speech;
                }
                else
                {
                    message = turn.note;
                }

                if (string.IsNullOrWhiteSpace(message))
                {
                    continue;
                }

                AppendStudyNoteChatBubble(message, fromUser);
            }

            LayoutRebuilder.ForceRebuildLayoutImmediate(studyNotesChatContent);
        }

        private void AppendStudyNoteChatBubble(string message, bool fromUser)
        {
            GameObject row = CreateRect(fromUser ? "NoteUserBubble" : "NoteAiBubble", studyNotesChatContent);
            VerticalLayoutGroup rowLayout = row.AddComponent<VerticalLayoutGroup>();
            rowLayout.childAlignment = fromUser ? TextAnchor.UpperRight : TextAnchor.UpperLeft;
            rowLayout.childControlHeight = true;
            rowLayout.childControlWidth = true;
            rowLayout.childForceExpandHeight = false;
            rowLayout.childForceExpandWidth = false;
            rowLayout.padding = new RectOffset(4, 4, 2, 2);
            ContentSizeFitter rowFitter = row.AddComponent<ContentSizeFitter>();
            rowFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            LayoutElement rowElement = row.AddComponent<LayoutElement>();
            rowElement.flexibleWidth = 1f;

            GameObject bubble = CreateRect("Bubble", row.transform);
            Image bubbleBg = bubble.AddComponent<Image>();
            bubbleBg.sprite = StitchUiTheme.GetRoundedSprite();
            bubbleBg.type = Image.Type.Sliced;
            bubbleBg.color = fromUser ? StitchUiTheme.StudyChatUser : StitchUiTheme.SurfaceLowest;
            VerticalLayoutGroup bubbleLayout = bubble.AddComponent<VerticalLayoutGroup>();
            bubbleLayout.padding = new RectOffset(12, 12, 8, 8);
            bubbleLayout.childControlHeight = true;
            bubbleLayout.childControlWidth = true;
            bubbleLayout.childForceExpandWidth = true;
            ContentSizeFitter bubbleFitter = bubble.AddComponent<ContentSizeFitter>();
            bubbleFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            LayoutElement bubbleElement = bubble.AddComponent<LayoutElement>();
            bubbleElement.preferredWidth = fromUser ? 260f : 320f;

            TextMeshProUGUI label = CreateLabel(
                "BubbleText",
                bubble.transform,
                message,
                14f,
                FontStyles.Normal,
                fromUser ? Color.white : StitchUiTheme.StudyInk,
                fromUser ? TextAlignmentOptions.Right : TextAlignmentOptions.Left);
            label.textWrappingMode = TextWrappingModes.Normal;
        }
    }

    public static class AppFonts
    {
        public const string CookieRunSdfAssetPath = "Assets/Fonts/CookieRun Regular SDF.asset";
        public const string CookieRunSdfGuid = "167f0f3fe05270442aaace5191876a94";
    }
}
