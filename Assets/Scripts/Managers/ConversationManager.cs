using System.Collections;
using System.Collections.Generic;
using MathMentor.AI;
using MathMentor.Audio;
using MathMentor.Avatar;
using MathMentor.Bridge;
using MathMentor.Camera;
using MathMentor.UI;
using MathMentor.Utils;
using MathMentor.Vision;
using UnityEngine;

using AvatarEmotions = MathMentor.Avatar.AvatarEmotions;

// AudioInputManager 네임스페이스와 AudioOutputController 네임스페이스가 동일하므로 명시적 참조 불필요

namespace MathMentor.Managers
{
    // Camera, UI, Gemini 매니저를 연결하는 대화 흐름 오케스트레이터.
    public class ConversationManager : MonoBehaviour
    {
        private const string ProblemImageContextPrefix =
            "[paper:new_problem] 문제 읽고 summary에 수/연산/과제 한글로.\n";

        private const string StepImageContextPrefix =
            "[paper:same_problem_step] 손글씨 풀이(같은 문제). 새 문제 취급 금지. summary에 이 단계만. " +
            "방법 자체가 안 보이면 부분 계산 전에 방법의 큰 뜻을 짧게 말한 뒤 첫 행동. " +
            "중간 단계면 짧게 인정 후 다음 한 질문. 최종 정답이면 칭찬으로 끝내고 새 질문 금지.\n";

        private const string DefaultProblemSendText =
            "이 문제로 바로 지도를 시작해. 확인·인사·준비 묻기 금지. (A)/(B) 첫 행동 하나만.";
        private const string DefaultStepSendText =
            "이 풀이 단계로 바로 이어서 지도해. 확인 질문 금지. 다음 행동 하나만.";
        private const int MaxRecentHistoryMessages = 4;


        [Header("Dependencies")]
        [SerializeField] private GeminiManager geminiManager;
        [SerializeField] private DualCameraManager dualCameraManager;
        [SerializeField] private CameraManager cameraManager;
        [SerializeField] private AudioInputManager audioInputManager;
        [SerializeField] private UIManager uiManager;
        [SerializeField] private AvatarController avatarController;
        [SerializeField] private AudioOutputController audioOutputController;
        [SerializeField] private FaceSignalAnalyzer faceSignalAnalyzer;
        [SerializeField] private GeminiLiveManager geminiLiveManager;
        [SerializeField] private OpenAiRealtimeManager openAiRealtimeManager;

        [Header("Realtime voice (Bridge Live)")]
        [Tooltip("웹 Live 버튼 기본 제공자. Bridge session.live.start provider로 덮어쓸 수 있음.")]
        [SerializeField] private LiveRealtimeProvider liveRealtimeProvider = LiveRealtimeProvider.OpenAI;

        [Header("Tutor LLM")]
        [Tooltip("OpenAI: Secrets/openai_api_key.txt + gpt-5.6-luna(기본). Gemini: 기존 키.")]
        [SerializeField] private TutorLlmProvider tutorProvider = TutorLlmProvider.OpenAI;
        [SerializeField] private OpenAiTutorClient openAiTutorClient;
        [Tooltip("OpenAI 모드에서 음성만 Gemini STT로 전사한 뒤 luna에 텍스트로 전달.")]
        [SerializeField] private bool useGeminiSttWithOpenAi = true;

        [Header("Pedagogy / Unit card")]
        [Tooltip("socratic-ab-v1 (Main 기본) | socratic-v1 (Lab 비교용)")]
        [SerializeField] private string promptName = TutorPromptCatalog.SocraticAbV1Name;
        [Tooltip("auto=2-1 1/2/3/6단원 S0를 모두 넣고 AI가 고름. g02-s1-u03 등 단일이면 그 카드만.")]
        [SerializeField] private string unitCardId = TutorPromptCatalog.CardAutoId;
        [Tooltip("비우면 unitCardId 프리셋 본문 사용. 직접 붙여넣으면 이 텍스트를 씀.")]
        [TextArea(4, 12)]
        [SerializeField] private string unitCardOverride = string.Empty;

        [Header("Paper Cost Saving")]
        [Tooltip("종이가 이전 전송분과 같으면 Gemini에 JPEG를 보내지 않는다.")]
        [SerializeField] private bool skipUnchangedPaperImages = true;
        [Tooltip("디버그용. 켜면 변경 감지 없이 캡처마다 Paper 이미지를 전송한다.")]
        [SerializeField] private bool forceAlwaysSendPaper = false;

        [Header("Paper ROI/SSIM v2")]
        [Tooltip("종이 영역만 보는 정규화 ROI (0~1). 웹캠 화면에서 종이 부분에 맞춘다.")]
        [SerializeField] private Rect paperRoi = new Rect(0.05f, 0.05f, 0.9f, 0.9f);
        [Tooltip("SSIM이 이 값 이상이면 거의 동일(unchanged 후보).")]
        [SerializeField] [Range(0.8f, 1f)] private float paperSsimHigh = 0.97f;
        [Tooltip("SSIM이 이 값 이하이면 변경(changed).")]
        [SerializeField] [Range(0.5f, 1f)] private float paperSsimLow = 0.92f;
        [Tooltip("잉크(어두운 픽셀) 비율이 baseline보다 이만큼 늘면 필기 변경으로 본다.")]
        [SerializeField] [Range(0f, 0.2f)] private float paperInkChangeDelta = 0.01f;
        [Tooltip("이 밝기보다 어두우면 필기(잉크)로 간주 (0~255).")]
        [SerializeField] [Range(0, 255)] private int paperInkLumaThreshold = 110;
        [SerializeField] [Range(0f, 0.5f)] private float paperGlobalThreshold = 0.085f;
        [SerializeField] [Range(0f, 0.5f)] private float paperBlockThreshold = 0.10f;
        [SerializeField] [Range(0f, 1f)] private float paperChangedBlockRatioRequired = 0.18f;

        [Header("Attention Context (local Face signal / Gemini text only)")]
        [Tooltip("이 초 이상 안정된 신호만 SEND 보조 컨텍스트에 붙인다.")]
        [SerializeField] private float attentionMinStableSeconds = 2f;
        [SerializeField] private float attentionMinConfidence = 0.45f;
        [Tooltip("looking_at_paper가 이 초 이상이면 다음 SEND에 attention event 후보.")]
        [SerializeField] private float paperLookEventSeconds = 8f;
        [Tooltip("face_missing이 이 초 이상이면 다음 SEND에 attention event 후보.")]
        [SerializeField] private float faceMissingEventSeconds = 10f;
        [SerializeField] private float attentionEventCooldownSeconds = 45f;

        [Header("Live face snapshot (Layer B)")]
        [Tooltip("Live ON일 때 조건부로 얼굴 JPEG를 Realtime WSS에 전송한다.")]
        [SerializeField] private bool liveSendFaceSnapshots = true;
        [SerializeField] private int liveFaceSnapshotMaxPerSession = 50;
        [SerializeField] private float liveFaceSnapshotCooldownSeconds = 20f;
        [Tooltip("looking_away가 이 초 이상이면 attention event + face snap 후보.")]
        [SerializeField] private float lookingAwayEventSeconds = 5f;
        [SerializeField] private int liveFaceSnapshotMaxEdge = 320;
        [SerializeField] [Range(30, 95)] private int liveFaceSnapshotJpgQuality = 60;

        [Header("Live parity (Send stack reuse)")]
        [Tooltip("Live 튜터 발화를 Cloud TTS WAV + jamo viseme로 Bridge에 보낸다 (Send와 동일). OFF면 Realtime PCM 음성.")]
        [SerializeField] private bool liveUseSendTtsStack = false;
        [Tooltip("Live 입력을 Gemini STT로 재전사해 student.turn/chatHistory에 기록한다.")]
        [SerializeField] private bool liveUseSendSttStack = false;
        [Tooltip("Cloud TTS 사용 시 Realtime PCM을 Bridge로 보내지 않는다.")]
        [SerializeField] private bool liveMuteRealtimePcm = false;

        private const int MaxLiveHistorySeedTurns = 40;

        private readonly List<ChatMessage> chatHistory = new List<ChatMessage>();
        private readonly PaperChangeDetector paperChangeDetector = new PaperChangeDetector();
        private StudyNoteStore studyNoteStore;
        private StudyNoteRecord activeStudyNote;
        private TurnDiagnostics pendingTurn;
        private ConversationState currentState = ConversationState.Idle;
        private bool tutoringSessionActive;
        private bool pendingImageAccept;
        private bool pendingImageWasStep;
        private string confirmedProblemSummary = string.Empty;
        private bool suppressBridgeStudentEcho;
        private bool pendingPublishedStt;
        private bool sessionCompletedAwaitingReset;
        private bool includeFullHistoryOnSend;
        private string currentConcept = string.Empty;
        private string currentStep = string.Empty;
        private string lastStudentState = string.Empty;
        private string pendingUserDisplayText = string.Empty;
        private bool pendingUserHadAudio;
        private string pendingSttTranscript = string.Empty;
        private string appliedPromptName = TutorPromptCatalog.SocraticAbV1Name;
        private bool waitingForSpeechEnd;
        private string appliedUnitCardId = string.Empty;
        private string appliedUnitCardTitle = string.Empty;
        private bool liveSessionWanted;
        private bool liveEventsBound;
        private LiveRealtimeProvider activeLiveProvider = LiveRealtimeProvider.OpenAI;
        private bool liveInputPublished;
        private string liveInputTranscript = string.Empty;
        private string livePendingBridgeUserText = string.Empty;
        private string liveOutputTranscript = string.Empty;
        private string pendingLiveText = string.Empty;
        private bool pendingLivePaper;
        private bool livePaperSentThisSession;
        private float liveConnectRequestedAt = -1f;
        private float liveInputStartedAt = -1f;
        private float liveTurnFirstAudioAt = -1f;
        private string livePcmVisemeSpeechSnapshot = string.Empty;
        private float livePcmVisemeLastSentAt = -1f;
        private const float LivePcmVisemeMinIntervalSec = 0.25f;
        private int liveAudioChunksThisTurn;
        private LiveTurnDiagnostics pendingLiveTurn;
        private bool liveTurnSaveNoteCalled;
        private bool liveTurnMarkCompletedCalled;
        private bool liveTurnSetEmotionCalled;
        private bool liveTurnPaperSent;
        private bool liveTurnPaperSkipped;
        private string liveTurnPaperVerdict = string.Empty;
        private string liveTurnPaperReason = string.Empty;
        private float liveTurnPaperSsim = -1f;
        private string liveTurnSttSource = "realtime";
        private readonly List<byte> liveInputPcmBuffer = new List<byte>();
        private List<ChatMessage> pendingLiveHistorySeed;
        private bool liveResumeBlocked;
        private string liveResumeBlockReason = string.Empty;
        private bool liveHistorySeeded;
        private bool liveWaitingForCloudTts;
        private bool liveInputAudioGated;
        private bool liveAwaitingWebPlaybackEnd;
        private string liveTurnAttentionState = string.Empty;
        private bool liveTurnFaceSnapSent;
        private string liveTurnFaceSnapReason = string.Empty;
        private int liveFaceSnapshotsThisSession;
        private float lastLiveFaceSnapshotTime = -999f;
        private bool liveIntentionalReconnect;
        private bool liveUserHasSpoken;
        private float liveSessionReadyAt = -1f;

        // 다음 SEND에 한 번만 붙일 attention event (별도 Gemini 호출 없음).
        private string pendingAttentionEvent = string.Empty;
        private string lastAttentionEventSignal = string.Empty;
        private float lastAttentionEventTime = -999f;
        private ITutorLlm activeTutor;

        private IAvatarFeedback AvatarFeedback => avatarController;
        private IAudioOutput AudioOutput => audioOutputController;

        private void Start()
        {
            ResolveDualCameraManager();
            EnsureFaceSignalAnalyzer();
            ResolveTutorLlm();
            ResolveAvatarController();
            EnsureGeminiLiveManager();
            ConfigurePaperDetector();
            ApplyPedagogyToTutors();

            if (!ValidateDependencies())
            {
                return;
            }

            BindEvents();
            InitializeCameraPipeline();

            SetState(ConversationState.Ready);
            RefreshPedagogyUi();
            uiManager.ShowStatus(
                "얼굴/종이 카메라 연결 중... | " +
                TutorPromptCatalog.FormatMetaLine(appliedPromptName, appliedUnitCardId));
        }

        private void OnDestroy()
        {
            UnbindEvents();
        }

        private void Update()
        {
            MaybeQueueAttentionEvent();
        }

        private void ConfigurePaperDetector()
        {
            paperChangeDetector.Configure(
                paperRoi,
                paperSsimHigh,
                paperSsimLow,
                paperInkChangeDelta,
                (byte)Mathf.Clamp(paperInkLumaThreshold, 0, 255),
                paperGlobalThreshold,
                paperBlockThreshold,
                paperChangedBlockRatioRequired);
        }

        private void ResolveDualCameraManager()
        {
            if (dualCameraManager == null)
            {
                dualCameraManager = GetComponent<DualCameraManager>();
            }

            if (dualCameraManager == null)
            {
                dualCameraManager = gameObject.AddComponent<DualCameraManager>();
                MmLog.Log(LogChannel.Camera, "[ConversationManager] DualCameraManager added at runtime.");
            }

            if (cameraManager == null)
            {
                cameraManager = GetComponent<CameraManager>();
            }

            if (cameraManager != null)
            {
                cameraManager.StopWebcam();
                cameraManager.enabled = false;
            }
        }

        private void ResolveAvatarController()
        {
            if (avatarController == null)
            {
                avatarController = Object.FindFirstObjectByType<AvatarController>(FindObjectsInactive.Include);
            }

            if (avatarController != null && !avatarController.gameObject.activeSelf)
            {
                avatarController.gameObject.SetActive(true);
            }
        }

        private void EnsureGeminiLiveManager()
        {
            if (geminiLiveManager == null)
            {
                geminiLiveManager = GetComponent<GeminiLiveManager>();
            }

            if (geminiLiveManager == null)
            {
                geminiLiveManager = gameObject.AddComponent<GeminiLiveManager>();
                MmLog.Log(LogChannel.Ai, "[ConversationManager] GeminiLiveManager added at runtime.");
            }
        }

        private void EnsureOpenAiRealtimeManager()
        {
            if (openAiRealtimeManager == null)
            {
                openAiRealtimeManager = GetComponent<OpenAiRealtimeManager>();
            }

            if (openAiRealtimeManager == null)
            {
                openAiRealtimeManager = gameObject.AddComponent<OpenAiRealtimeManager>();
                MmLog.Log(LogChannel.Ai, "[ConversationManager] OpenAiRealtimeManager added at runtime.");
            }
        }

        private bool IsLiveReady()
        {
            return activeLiveProvider == LiveRealtimeProvider.OpenAI
                ? openAiRealtimeManager != null && openAiRealtimeManager.IsReady
                : geminiLiveManager != null && geminiLiveManager.IsReady;
        }

        private string ActiveLiveModelName()
        {
            if (activeLiveProvider == LiveRealtimeProvider.OpenAI)
            {
                return openAiRealtimeManager != null ? openAiRealtimeManager.LiveModelName : "openai";
            }

            return geminiLiveManager != null ? geminiLiveManager.LiveModelName : "gemini";
        }

        private static LiveRealtimeProvider ParseLiveProvider(string raw, LiveRealtimeProvider fallback)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return fallback;
            }

            string p = raw.Trim().ToLowerInvariant();
            if (p == "openai" || p == "gpt" || p == "oai" || p == "realtime")
            {
                return LiveRealtimeProvider.OpenAI;
            }

            if (p == "gemini" || p == "google" || p == "live")
            {
                return LiveRealtimeProvider.Gemini;
            }

            return fallback;
        }

        private void EnsureFaceSignalAnalyzer()
        {
            if (faceSignalAnalyzer == null)
            {
                faceSignalAnalyzer = GetComponent<FaceSignalAnalyzer>();
            }

            if (faceSignalAnalyzer == null)
            {
                faceSignalAnalyzer = gameObject.AddComponent<FaceSignalAnalyzer>();
                MmLog.Log(LogChannel.Face, "[ConversationManager] FaceSignalAnalyzer added at runtime.");
            }
        }

        private void InitializeCameraPipeline()
        {
            // My Face / e2eSoft iVCam
            if (uiManager.StudentFaceCameraView != null)
            {
                dualCameraManager.BindFaceCameraView(uiManager.StudentFaceCameraView);
            }

            // Scanner Active / Insta360 Virtual Camera
            if (uiManager.LiveCameraView != null)
            {
                dualCameraManager.BindPaperCameraView(uiManager.LiveCameraView);
            }

            dualCameraManager.StartDualWebcamPreview();
        }

        private void BindEvents()
        {
            uiManager.SendRequested += HandleSendRequested;
            uiManager.CaptureRequested += HandleCaptureRequested;
            uiManager.RecordAudioRequested += HandleRecordAudioRequested;
            uiManager.PaperCheckRequested += HandlePaperCheckRequested;
            uiManager.PaperBaselineRequested += HandlePaperBaselineRequested;
            uiManager.CameraReconnectRequested += HandleCameraReconnectRequested;
            uiManager.SessionEndRequested += HandleSessionEndRequested;
            uiManager.StudyNotesOpenRequested += HandleStudyNotesOpenRequested;
            uiManager.StudyNoteReplayRequested += HandleStudyNoteReplayRequested;
            uiManager.NextProblemRequested += HandleNextProblemRequested;
            dualCameraManager.ImageCaptured += HandleImageCaptured;
            dualCameraManager.CaptureFailed += HandleCaptureFailed;
            dualCameraManager.WebcamFailed += HandleWebcamFailed;
            dualCameraManager.BothCamerasReady += HandleBothCamerasReady;
            dualCameraManager.CameraStatusChanged += HandleCameraStatusChanged;

            if (audioInputManager != null)
            {
                audioInputManager.RecordingStarted += HandleRecordingStarted;
                audioInputManager.RecordingStopped += HandleRecordingStopped;
                audioInputManager.RecordingFailed += HandleRecordingFailed;
            }

            if (activeTutor != null)
            {
                activeTutor.ResponseReceived += HandleResponseReceived;
                activeTutor.RequestFailed += HandleRequestFailed;
            }

            if (audioOutputController != null)
            {
                audioOutputController.SpeakingFailed += HandleTtsFailed;
                audioOutputController.SpeakingFinished += HandleSpeakingFinished;
            }
        }

        private void UnbindEvents()
        {
            uiManager.SendRequested -= HandleSendRequested;
            uiManager.CaptureRequested -= HandleCaptureRequested;
            uiManager.RecordAudioRequested -= HandleRecordAudioRequested;
            uiManager.PaperCheckRequested -= HandlePaperCheckRequested;
            uiManager.PaperBaselineRequested -= HandlePaperBaselineRequested;
            uiManager.CameraReconnectRequested -= HandleCameraReconnectRequested;
            uiManager.SessionEndRequested -= HandleSessionEndRequested;
            uiManager.StudyNotesOpenRequested -= HandleStudyNotesOpenRequested;
            uiManager.StudyNoteReplayRequested -= HandleStudyNoteReplayRequested;
            uiManager.NextProblemRequested -= HandleNextProblemRequested;

            if (dualCameraManager != null)
            {
                dualCameraManager.ImageCaptured -= HandleImageCaptured;
                dualCameraManager.CaptureFailed -= HandleCaptureFailed;
                dualCameraManager.WebcamFailed -= HandleWebcamFailed;
                dualCameraManager.BothCamerasReady -= HandleBothCamerasReady;
                dualCameraManager.CameraStatusChanged -= HandleCameraStatusChanged;
            }

            if (audioInputManager != null)
            {
                audioInputManager.RecordingStarted -= HandleRecordingStarted;
                audioInputManager.RecordingStopped -= HandleRecordingStopped;
                audioInputManager.RecordingFailed -= HandleRecordingFailed;
            }

            if (activeTutor != null)
            {
                activeTutor.ResponseReceived -= HandleResponseReceived;
                activeTutor.RequestFailed -= HandleRequestFailed;
            }

            if (audioOutputController != null)
            {
                audioOutputController.SpeakingFailed -= HandleTtsFailed;
                audioOutputController.SpeakingFinished -= HandleSpeakingFinished;
            }

            UnbindLiveEvents();
            geminiLiveManager?.Disconnect();
            openAiRealtimeManager?.Disconnect();
        }

        private void HandleBothCamerasReady()
        {
            uiManager.ShowStatus(
                $"카메라 준비 - Face: {dualCameraManager.FaceDeviceName} / Paper: {dualCameraManager.PaperDeviceName}. Send로 전송하세요.");
        }

        private void HandleCameraReconnectRequested()
        {
            uiManager.ShowAdminResult("카메라 재연결 중...");
            uiManager.ShowStatus("카메라 재연결 중...");
            dualCameraManager.RefreshDevicesAndReconnect();
        }

        private void HandleCameraStatusChanged(string message)
        {
            if (string.IsNullOrEmpty(message))
            {
                return;
            }

            uiManager.ShowStatus(message);
            uiManager.ShowAdminResult(message);
        }

        private void HandleSendRequested()
        {
            BeginSend(overrideUserText: null);
        }

        /// <summary>
        /// MathMentorBridge (web) → Unity SEND. 텍스트만 주입하고 Paper/Face/Audio는 기존 캡처 규칙을 따른다.
        /// 빈 텍스트도 허용(녹음·종이만 전송).
        /// </summary>
        public void RequestSendFromBridge(string text)
        {
            if (liveSessionWanted || IsLiveReady())
            {
                HandleLiveUserSend(text ?? string.Empty);
                return;
            }

            if (currentState == ConversationState.Processing)
            {
                MmLog.Warn(LogChannel.Turn, "[ConversationManager] Bridge SEND ignored (already processing).");
                return;
            }

            suppressBridgeStudentEcho = true;
            BeginSend(overrideUserText: text ?? string.Empty, fromBridge: true);
        }

        /// <summary>MathMentorBridge (web) → Unity 마이크 녹음 시작.</summary>
        public void RequestRecordStartFromBridge()
        {
            if (audioInputManager == null)
            {
                PublishBridgeRecordState(recording: false, ready: false, error: "Audio input is not available.");
                return;
            }

            if (!audioInputManager.IsRecording)
            {
                audioInputManager.StartRecording();
            }
        }

        /// <summary>MathMentorBridge (web) → Unity 마이크 녹음 중지.</summary>
        public void RequestRecordStopFromBridge()
        {
            if (audioInputManager == null)
            {
                PublishBridgeRecordState(recording: false, ready: false, error: "Audio input is not available.");
                return;
            }

            if (audioInputManager.IsRecording)
            {
                audioInputManager.StopRecording();
            }
        }

        /// <summary>MathMentorBridge (web) → Unity 녹음 취소(저장된 클립 삭제).</summary>
        public void RequestRecordCancelFromBridge()
        {
            if (audioInputManager == null)
            {
                PublishBridgeRecordState(recording: false, ready: false, error: "Audio input is not available.");
                return;
            }

            if (audioInputManager.IsRecording)
            {
                audioInputManager.StopRecording();
            }

            audioInputManager.ClearRecordedAudio();
            uiManager.SetRecordingState(false);
            uiManager.SetAudioReady(false);
            PublishBridgeRecordState(recording: false, ready: false);
        }

        /// <summary>MathMentorBridge (web) → Realtime 세션 시작 (OpenAI 기본, Gemini 선택 가능).</summary>
        public void RequestLiveStartFromBridge(string provider = null)
        {
            if (sessionCompletedAwaitingReset)
            {
                ResetSessionAfterCompletedForNextSend();
            }

            if (includeFullHistoryOnSend && chatHistory.Count > MaxLiveHistorySeedTurns)
            {
                liveResumeBlocked = true;
                liveResumeBlockReason =
                    $"재개 대화가 너무 깁니다({chatHistory.Count}턴). Live 대신 Send로 이어서 풀어 주세요.";
                PublishBridgeLiveState(false, liveResumeBlockReason, resumeBlocked: true);
                uiManager?.ShowStatus(liveResumeBlockReason);
                MmLog.Warn(LogChannel.Turn, "[ConversationManager] Live start blocked: history too long.");
                return;
            }

            liveResumeBlocked = false;
            liveResumeBlockReason = string.Empty;
            activeLiveProvider = ParseLiveProvider(provider, liveRealtimeProvider);
            if (activeLiveProvider == LiveRealtimeProvider.OpenAI)
            {
                EnsureOpenAiRealtimeManager();
                geminiLiveManager?.Disconnect();
                if (openAiRealtimeManager == null)
                {
                    PublishBridgeLiveState(false, "OpenAiRealtimeManager is not available.");
                    return;
                }

                liveSessionWanted = true;
                livePaperSentThisSession = false;
                ResetLiveFaceSnapshotSession();
                liveHistorySeeded = false;
                ResetLiveTurnTracking();
                UnbindLiveEvents();
                BindLiveEvents();
                ApplyPedagogyToTutors();
                string spokenOpenAi = ResolveLiveSpokenPrompt();
                liveConnectRequestedAt = Time.realtimeSinceStartup;
                ResetLiveTimingTurn();
                liveIntentionalReconnect = true;
                liveUserHasSpoken = false;
                openAiRealtimeManager.Connect(spokenOpenAi);
                MmLog.Log(
                    LogChannel.Turn,
                    $"[LiveTiming] connect requested provider=openai model={openAiRealtimeManager.LiveModelName} promptChars={spokenOpenAi.Length}");
                MmLog.Log(LogChannel.Ai, "[ConversationManager] OpenAI Realtime connect requested.");
                return;
            }

            EnsureGeminiLiveManager();
            openAiRealtimeManager?.Disconnect();
            if (geminiLiveManager == null)
            {
                PublishBridgeLiveState(false, "GeminiLiveManager is not available.");
                return;
            }

            liveSessionWanted = true;
            livePaperSentThisSession = false;
            ResetLiveFaceSnapshotSession();
            liveHistorySeeded = false;
            ResetLiveTurnTracking();
            UnbindLiveEvents();
            BindLiveEvents();
            ApplyPedagogyToTutors();
            string spoken = ResolveLiveSpokenPrompt();
            liveConnectRequestedAt = Time.realtimeSinceStartup;
            ResetLiveTimingTurn();
            liveIntentionalReconnect = true;
            liveUserHasSpoken = false;
            geminiLiveManager.Connect(spoken);
            MmLog.Log(
                LogChannel.Turn,
                $"[LiveTiming] connect requested provider=gemini model={geminiLiveManager.LiveModelName} promptChars={spoken.Length}");
            MmLog.Log(LogChannel.Ai, "[ConversationManager] Gemini Live connect requested.");
        }

        /// <summary>MathMentorBridge (web) → Realtime 세션 종료.</summary>
        public void RequestLiveStopFromBridge()
        {
            liveSessionWanted = false;
            liveIntentionalReconnect = false;
            pendingLiveText = string.Empty;
            pendingLivePaper = false;
            livePaperSentThisSession = false;
            livePendingBridgeUserText = string.Empty;
            ResetLiveFaceSnapshotSession();
            liveHistorySeeded = false;
            liveWaitingForCloudTts = false;
            liveInputPcmBuffer.Clear();
            ResetLiveTranscripts();
            ResetLiveTurnTracking();
            liveAwaitingWebPlaybackEnd = false;
            BroadcastLiveWebAudioInterrupt();
            geminiLiveManager?.Disconnect();
            openAiRealtimeManager?.Disconnect();
            SetLiveInputAudioGated(false, "live_stop");
            PublishBridgeLiveState(false);
            PublishBridgePhase("idle");
        }

        /// <summary>MathMentorBridge (web) → browser PCM/WAV playback finished; reopen mic gate.</summary>
        public void RequestLivePlaybackEndFromBridge()
        {
            if (!IsLiveReady() && !liveSessionWanted)
            {
                return;
            }

            if (!liveAwaitingWebPlaybackEnd && !liveWaitingForCloudTts)
            {
                MmLog.Log(LogChannel.Turn, "[LiveHalfDuplex] ignore web playback.end — turn not awaiting web idle");
                return;
            }

            liveAwaitingWebPlaybackEnd = false;
            SetLiveInputAudioGated(false, "web_playback_end");
            if (!waitingForSpeechEnd && !liveWaitingForCloudTts)
            {
                PublishBridgePhase("idle");
                AvatarFeedback?.EnterIdle();
            }
        }

        /// <summary>MathMentorBridge (web) → Live PCM 16kHz chunk.</summary>
        public void RequestLiveAudioFromBridge(string mime, string data)
        {
            if (!IsLiveReady() || string.IsNullOrEmpty(data) || liveInputAudioGated)
            {
                return;
            }

            byte[] pcm;
            try
            {
                pcm = System.Convert.FromBase64String(data);
            }
            catch (System.FormatException)
            {
                return;
            }

            if (activeLiveProvider == LiveRealtimeProvider.OpenAI)
            {
                openAiRealtimeManager.SendPcm16k(pcm);
            }
            else
            {
                geminiLiveManager.SendPcm16k(pcm);
            }

            if (liveUseSendSttStack)
            {
                liveInputPcmBuffer.AddRange(pcm);
            }
        }

        /// <summary>MathMentorBridge (web) → 학습노트 대화를 Unity 세션에 복원 후 LLM 히스토리로 사용.</summary>
        public void RequestResumeFromBridge(string noteId)
        {
            if (currentState == ConversationState.Processing)
            {
                MmLog.Warn(LogChannel.Turn, "[ConversationManager] Bridge resume ignored (already processing).");
                return;
            }

            RestoreSessionFromNote(noteId);
        }

        /// <summary>MathMentorBridge (web) → 새 문제(세션 리셋).</summary>
        public void RequestResetFromBridge()
        {
            HandleNextProblemRequested();
        }

        private void BeginSend(string overrideUserText, bool fromBridge = false)
        {
            if (sessionCompletedAwaitingReset)
            {
                ResetSessionAfterCompletedForNextSend();
            }

            Texture2D facePreview;
            Texture2D paperPreview;
            dualCameraManager.CaptureFramesForSend(out facePreview, out paperPreview);
            uiManager.SetCapturedFrames(facePreview, paperPreview);

            string studentState;
            float attentionConfidence;
            float attentionStableSeconds;
            ResolveAttentionForSend(out studentState, out attentionConfidence, out attentionStableSeconds);
            lastStudentState = studentState;
            if (!string.IsNullOrEmpty(studentState))
            {
                MmLog.Log(
                    LogChannel.Face,
                    $"[ConversationManager] attention_context: {studentState} " +
                    $"conf={attentionConfidence:F2} stable={attentionStableSeconds:F1}s");
            }

            // Paper JPEG는 변경(또는 불확실)일 때만 전송해 비용을 줄인다. Unchanged만 생략.
            bool paperChanged = false;
            string paperReason = "no_paper_frame";
            bool shouldSendPaper = false;
            bool paperHadBaseline = false;
            float paperMad = -1f;
            float paperThreshold = paperChangeDetector.Threshold;
            float paperChangedBlockRatio = -1f;
            float paperSsim = -1f;
            float paperInkDelta = -1f;
            PaperChangeVerdict paperVerdict = PaperChangeVerdict.Unchanged;

            if (paperPreview != null)
            {
                paperHadBaseline = paperChangeDetector.HasBaseline;
                paperVerdict = paperChangeDetector.Evaluate(paperPreview);
                paperChanged = paperVerdict != PaperChangeVerdict.Unchanged;
                paperReason = paperChangeDetector.LastReason;
                paperMad = paperChangeDetector.LastMeanAbsDiff;
                paperChangedBlockRatio = paperChangeDetector.LastChangedBlockRatio;
                paperSsim = paperChangeDetector.LastSsim;
                paperInkDelta = paperChangeDetector.LastInkDelta;

                if (forceAlwaysSendPaper)
                {
                    shouldSendPaper = true;
                    paperReason = "force_always_send";
                }
                else if (!skipUnchangedPaperImages)
                {
                    shouldSendPaper = true;
                    paperReason = "skip_disabled_always_send";
                }
                else
                {
                    // Changed/Uncertain / 전송(fail-open), Unchanged / 생략.
                    shouldSendPaper = paperVerdict != PaperChangeVerdict.Unchanged;
                }
            }

            string userText = fromBridge
                ? (overrideUserText ?? string.Empty).Trim()
                : !string.IsNullOrWhiteSpace(overrideUserText)
                    ? overrideUserText.Trim()
                    : uiManager.GetUserInput();
            bool hasText = !string.IsNullOrWhiteSpace(userText);
            bool hasAudio = audioInputManager != null && audioInputManager.HasRecordedAudio;
            bool hasPaper = dualCameraManager.HasCapturedImage;

            if (!hasText && !hasAudio && !hasPaper)
            {
                uiManager.ShowStatus("종이 카메라/텍스트/음성 중 하나 이상 준비한 뒤 Send를 눌러 주세요.");
                return;
            }

            if (!hasText && !hasAudio)
            {
                if (hasPaper)
                {
                    userText = tutoringSessionActive ? DefaultStepSendText : DefaultProblemSendText;
                }
                else
                {
                    userText = "이어서 질문합니다.";
                }
            }

            pendingTurn = new TurnDiagnostics
            {
                Provider = tutorProvider == TutorLlmProvider.OpenAI ? "OpenAI" : "Gemini",
                Model = ResolveTutorModelName(),
                PromptName = appliedPromptName,
                UnitCardId = appliedUnitCardId,
                SttNote = tutorProvider == TutorLlmProvider.OpenAI && useGeminiSttWithOpenAi
                    ? "voice→Gemini STT"
                    : string.Empty,
                Question = userText,
                StudentState = studentState,
                FaceCaptured = facePreview != null,
                PaperCaptured = paperPreview != null,
                PaperHadBaseline = paperHadBaseline,
                PaperMad = paperMad,
                PaperThreshold = paperThreshold,
                PaperChangedBlockRatio = paperChangedBlockRatio,
                PaperChanged = paperChanged,
                PaperReason = paperReason,
                PaperSsim = paperSsim,
                PaperInkDelta = paperInkDelta,
                PaperVerdict = paperVerdict.ToString()
            };

            if (paperPreview != null && !shouldSendPaper)
            {
                uiManager.ShowStatus("종이 변경 없음 / 이미지 생략(비용 절감). 텍스트만 전송합니다.");
            }

            SubmitUserMessage(
                userText,
                studentState,
                shouldSendPaper,
                paperPreview,
                attentionConfidence,
                attentionStableSeconds,
                fromBridge);
        }

        // 관리자: Paper 변경 여부만 로컬 확인. Gemini는 안 보냄.
        // 첫 체크는 비교 기준(baseline)만 잡고, 두 번째부터 변경 여부를 본다.
        private void HandlePaperCheckRequested()
        {
            ConfigurePaperDetector();

            Texture2D facePreview;
            Texture2D paperPreview;
            dualCameraManager.CaptureFramesForSend(out facePreview, out paperPreview);
            uiManager.SetCapturedFrames(facePreview, paperPreview);

            if (paperPreview == null)
            {
                string msg = "Paper Check: 종이 프레임 없음 (Paper 캠 확인).";
                uiManager.ShowAdminResult(msg);
                MmLog.Warn(LogChannel.Paper, "[ConversationManager] " + msg);
                return;
            }

            // baseline이 없으면 "변경"이 아니라 기준 프레임을 먼저 잡는다.
            // (이전엔 Remember를 안 해서 빈 종이도 매번 Changed로 나왔음)
            if (!paperChangeDetector.HasBaseline)
            {
                paperChangeDetector.Remember(paperPreview);
                string armed =
                    "baseline SET (1st check)\n" +
                    "would_send=n/a (비교 기준만 저장)\n" +
                    "같은 빈 종이로 다시 Paper Check / Unchanged가 정상";
                uiManager.ShowAdminResult(armed);
                MmLog.Log(LogChannel.Paper, "[ConversationManager] Paper Check: " + armed.Replace('\n', ' '));
                return;
            }

            PaperChangeVerdict verdict = paperChangeDetector.Evaluate(paperPreview);
            bool wouldSend = verdict != PaperChangeVerdict.Unchanged;

            // baseline은 첫 체크(또는 SEND Remember) 기준이라, 한 번 쓰면
            // 그 뒤 같은 종이를 다시 체크해도 Unchanged가 아니라 Changed/Uncertain이 정상.
            string result =
                $"verdict={verdict}\n" +
                $"would_send={(wouldSend ? "YES (SEND시 JPEG)" : "NO (생략)")}\n" +
                $"ssim={paperChangeDetector.LastSsim:F3} ink+={paperChangeDetector.LastInkGrowth:+0.000;-0.000}\n" +
                $"reason={paperChangeDetector.LastReason}\n" +
                "(기준=첫 baseline. 다시 잡으려면 Set Baseline)";

            uiManager.ShowAdminResult(result);
            MmLog.Log(LogChannel.Paper, "[ConversationManager] Paper Check (no Gemini):\n" + result);
        }

        // 관리자: 지금 프레임을 새 비교 기준으로 잡는다 (Gemini 없음).
        private void HandlePaperBaselineRequested()
        {
            ConfigurePaperDetector();

            Texture2D facePreview;
            Texture2D paperPreview;
            dualCameraManager.CaptureFramesForSend(out facePreview, out paperPreview);
            uiManager.SetCapturedFrames(facePreview, paperPreview);

            if (paperPreview == null)
            {
                string msg = "Set Baseline: 종이 프레임 없음.";
                uiManager.ShowAdminResult(msg);
                MmLog.Warn(LogChannel.Paper, "[ConversationManager] " + msg);
                return;
            }

            paperChangeDetector.Remember(paperPreview);
            string armed =
                "baseline RESET to now\n" +
                "이 상태로 다시 Paper Check / Unchanged가 정상\n" +
                "더 쓰면 Changed 나와야 함";
            uiManager.ShowAdminResult(armed);
            MmLog.Log(LogChannel.Paper, "[ConversationManager] Paper baseline reset (admin).");
        }

        private void HandleCaptureRequested()
        {
            // Capture Problem 버튼은 숨김. SEND가 두 프레임을 캡처한다.
        }

        // 녹음 버튼 토글: 녹음 중이면 정지, 아니면 시작
        private void HandleRecordAudioRequested()
        {
            if (audioInputManager == null)
            {
                uiManager.ShowStatus("Audio input is not available.");
                return;
            }

            if (audioInputManager.IsRecording)
            {
                audioInputManager.StopRecording();
            }
            else
            {
                audioInputManager.StartRecording();
            }
        }

        private void HandleRecordingStarted()
        {
            uiManager.SetRecordingState(true);
            uiManager.ShowStatus("녹음 중... 다시 눌러 정지하세요.");
            PublishBridgeRecordState(recording: true);
        }

        private void HandleRecordingStopped(float duration)
        {
            uiManager.SetRecordingState(false);
            uiManager.SetAudioReady(true);
            uiManager.ShowStatus($"녹음 완료 ({duration:F1}초). Send를 눌러 전송하세요.");
            PublishBridgeRecordState(recording: false, ready: true, duration: duration);
        }

        private void HandleRecordingFailed(string errorMessage)
        {
            uiManager.SetRecordingState(false);
            uiManager.ShowStatus(errorMessage);
            MmLog.Warn(LogChannel.Turn, $"[ConversationManager] Recording failed: {errorMessage}");
            PublishBridgeRecordState(recording: false, ready: false, error: errorMessage);

            if (audioInputManager != null)
            {
                MmLog.Log(LogChannel.Turn, audioInputManager.BuildDeviceDiagnosticReport());
            }
        }

        // 새 사진을 찍어도 대화 기록은 유지한다. (중간 풀이 과정 사진)
        private void HandleImageCaptured(string base64Image, Texture2D previewTexture)
        {
            uiManager.SetCapturedFrames(dualCameraManager.FacePreviewTexture, previewTexture);
            SetState(ConversationState.Ready);
            uiManager.ShowStatus("캡처 준비됨. Send를 눌러 전송하세요.");
        }

        private void HandleCaptureFailed(string errorMessage)
        {
            uiManager.ShowStatus(errorMessage);
        }

        private void HandleWebcamFailed(string errorMessage)
        {
            string report = dualCameraManager.BuildDeviceDiagnosticReport();
            MmLog.Warn(LogChannel.Camera, report);
            // Keep Ready so SEND still works with whatever role is alive.
            uiManager.ShowStatus(errorMessage);
            uiManager.ShowAdminResult(TruncateForAdmin(errorMessage, 220));
            SetState(ConversationState.Ready);
            uiManager.SetProcessingState(false);
        }

        private static string TruncateForAdmin(string message, int max)
        {
            if (string.IsNullOrEmpty(message))
            {
                return string.Empty;
            }

            return message.Length <= max ? message : message.Substring(0, max) + "...";
        }

        // 이미지 응답은 확인 패널 없이 바로 세션/단계에 반영한다.
        private void AutoAcceptImageResponse(GeminiTutorResponse response)
        {
            string summary = response.ProblemSummary ?? string.Empty;
            if (!pendingImageWasStep)
            {
                if (!string.IsNullOrWhiteSpace(summary))
                {
                    confirmedProblemSummary = summary;
                }

                tutoringSessionActive = true;
                chatHistory.Add(new ChatMessage(
                    "user",
                    "[Context: Problem image accepted: " + confirmedProblemSummary + "]"));
                EnsureActiveStudyNote();
            }
            else if (!string.IsNullOrWhiteSpace(summary))
            {
                currentStep = summary;
                chatHistory.Add(new ChatMessage(
                    "user",
                    "[Context: Solving-step image accepted: " + currentStep + "]"));
            }

            pendingImageAccept = false;
            pendingImageWasStep = false;
        }

        private void SubmitUserMessage(
            string userText,
            string studentState = "",
            bool shouldSendPaper = false,
            Texture2D paperPreviewForBaseline = null,
            float attentionConfidence = 0f,
            float attentionStableSeconds = 0f,
            bool fromBridge = false)
        {
            StartCoroutine(SubmitUserMessageRoutine(
                userText,
                studentState,
                shouldSendPaper,
                paperPreviewForBaseline,
                attentionConfidence,
                attentionStableSeconds,
                fromBridge));
        }

        private IEnumerator SubmitUserMessageRoutine(
            string userText,
            string studentState,
            bool shouldSendPaper,
            Texture2D paperPreviewForBaseline,
            float attentionConfidence,
            float attentionStableSeconds,
            bool fromBridge)
        {
            SetState(ConversationState.Processing);

            uiManager.SetProcessingState(true);
            uiManager.ShowResponse("응답을 기다리는 중...");
            AvatarFeedback?.EnterThinking();
            PublishBridgePhase("thinking");

            bool includeImage = shouldSendPaper && dualCameraManager.HasCapturedImage;
            string imageBase64 = includeImage ? dualCameraManager.CurrentImageBase64 : string.Empty;
            bool isStepImage = includeImage && tutoringSessionActive;

            bool hasAudio = audioInputManager != null && audioInputManager.HasRecordedAudio;
            string audioBase64 = hasAudio ? audioInputManager.GetRecordedAudioBase64() : string.Empty;

            pendingUserDisplayText = userText ?? string.Empty;
            pendingUserHadAudio = hasAudio;
            pendingSttTranscript = string.Empty;
            pendingPublishedStt = false;

            if (includeImage)
            {
                pendingImageAccept = true;
                pendingImageWasStep = isStepImage;
            }

            string attentionEvent = pendingAttentionEvent;
            pendingAttentionEvent = string.Empty;

            // 음성 있으면 항상 Gemini STT로 전사해 웹/Unity 말풍선에 먼저 보여 준다.
            // useGeminiSttWithOpenAi=true(OpenAI): 전사를 question으로 쓰고 luna에는 오디오 미전송.
            // 그 외: 전사는 UI용, 오디오는 튜터에 그대로 전송.
            bool openAiPath = tutorProvider == TutorLlmProvider.OpenAI;
            bool canStt = hasAudio && geminiManager != null;
            bool runGeminiStt = canStt;
            bool sttAsOpenAiQuestion = openAiPath && useGeminiSttWithOpenAi && runGeminiStt;
            bool sendAudioToTutor = hasAudio && !sttAsOpenAiQuestion;

            if (hasAudio && openAiPath && useGeminiSttWithOpenAi && geminiManager == null)
            {
                FailSubmitEarly(
                    "음성을 들으려면 Gemini 키가 필요해요 (STT). Secrets/gemini_api_key.txt를 확인하세요.");
                yield break;
            }

            if (fromBridge && hasAudio == false && string.IsNullOrWhiteSpace(userText))
            {
                // 웹은 audioReady였는데 Unity에 클립이 없음 → 말풍선이 '음성 인식 중...'에 고착되지 않게.
                PublishBridgeStudentTurn("녹음된 음성이 없어요. 다시 녹음한 뒤 Send 해 주세요.", fromStt: true);
                FailSubmitEarly("녹음된 음성이 없어요. 다시 녹음한 뒤 Send 해 주세요.", publishSttBubble: false);
                yield break;
            }

            if (runGeminiStt)
            {
                uiManager.ShowStatus("음성 인식 중...");
                bool sttDone = false;
                string sttError = null;
                string transcript = string.Empty;

                geminiManager.TranscribeAudio(
                    audioBase64,
                    ok =>
                    {
                        transcript = ok ?? string.Empty;
                        sttDone = true;
                    },
                    err =>
                    {
                        sttError = err;
                        sttDone = true;
                    });

                while (!sttDone)
                {
                    yield return null;
                }

                if (!string.IsNullOrEmpty(sttError))
                {
                    FailSubmitEarly(
                        "음성 인식에 실패했어요. 다시 녹음하거나 텍스트로 보내 주세요.\n" +
                        TruncateForAdmin(sttError, 160));
                    yield break;
                }

                pendingSttTranscript = transcript ?? string.Empty;
                if (string.IsNullOrWhiteSpace(pendingSttTranscript) &&
                    string.IsNullOrWhiteSpace(userText))
                {
                    FailSubmitEarly("음성을 알아듣지 못했어요. 다시 말하거나 텍스트로 보내 주세요.");
                    yield break;
                }

                if (!string.IsNullOrWhiteSpace(pendingSttTranscript))
                {
                    if (sttAsOpenAiQuestion &&
                        (string.IsNullOrWhiteSpace(userText) || IsDefaultSendPlaceholder(userText)))
                    {
                        userText = pendingSttTranscript;
                    }
                    else if (sttAsOpenAiQuestion && !string.IsNullOrWhiteSpace(userText))
                    {
                        userText = userText.Trim() + "\n[spoken] " + pendingSttTranscript.Trim();
                    }
                    else if (string.IsNullOrWhiteSpace(userText) || IsDefaultSendPlaceholder(userText))
                    {
                        // UI/Bridge 표시용 — 튜터 question은 오디오 경로일 수 있음.
                        userText = pendingSttTranscript;
                    }

                    pendingUserDisplayText = pendingSttTranscript;
                    uiManager.ShowStatus("인식: " + TruncateForAdmin(pendingSttTranscript, 80));
                    uiManager.AppendUserMessage(pendingSttTranscript, fromSpeechToText: true);
                    PublishBridgeStudentTurn(pendingSttTranscript, fromStt: true);
                    pendingPublishedStt = true;
                }

                MmLog.Log(
                    LogChannel.Ai,
                    $"[ConversationManager] Gemini STT / tutor={tutorProvider} " +
                    $"sttAsQuestion={sttAsOpenAiQuestion} transcriptChars={pendingSttTranscript.Length}");
            }

            string messageForTutor = BuildCompactUserPayload(
                userText,
                studentState,
                includeImage,
                isStepImage,
                attentionConfidence,
                attentionStableSeconds,
                attentionEvent);

            string statusMessage = BuildSubmitStatusMessage(includeImage, hasAudio, isStepImage, studentState);
            if (runGeminiStt)
            {
                statusMessage = "음성 인식 완료 / GPT 응답 대기. " + statusMessage;
            }

            if (!includeImage && paperPreviewForBaseline != null)
            {
                statusMessage = "종이 변경 없음 / 이미지 생략(비용 절감). " + statusMessage;
            }

            uiManager.ShowStatus(statusMessage);

            List<ChatMessage> compactHistory = BuildCompactHistoryForApi();

            if (pendingTurn != null)
            {
                pendingTurn.IncludeImage = includeImage;
                pendingTurn.IncludeAudio = hasAudio;
                pendingTurn.PaperFlag = includeImage
                    ? (isStepImage ? "new_step" : "new_problem")
                    : "unchanged";
                pendingTurn.ImageBase64Chars = includeImage ? imageBase64.Length : 0;
                pendingTurn.AudioBase64Chars = hasAudio ? audioBase64.Length : 0;
                if (runGeminiStt)
                {
                    pendingTurn.SttNote = "voice→Gemini STT→text";
                }
                else if (hasAudio && !openAiPath)
                {
                    pendingTurn.SttNote = "audio→Gemini tutor";
                }
                else if (!hasAudio)
                {
                    pendingTurn.SttNote = string.Empty;
                }

                pendingTurn.UserPayload = messageForTutor;
                pendingTurn.CompactHistoryCount = compactHistory.Count;
                pendingTurn.CompactHistoryPreview = BuildHistoryPreview(compactHistory);
                pendingTurn.LocalHistoryCount = chatHistory.Count;
                pendingTurn.LogRequestSummary();
            }

            if (activeTutor == null)
            {
                FailSubmitEarly("튜터 LLM이 연결되지 않았어요.");
                yield break;
            }

            activeTutor.SendMessage(
                messageForTutor,
                imageBase64,
                sendAudioToTutor ? audioBase64 : string.Empty,
                includeImage,
                sendAudioToTutor,
                compactHistory);

            if (includeImage)
            {
                // 마지막 전송분만 baseline으로 유지해 다음 비교의 기준이 되게 한다.
                paperChangeDetector.Remember(paperPreviewForBaseline);
                dualCameraManager.ClearStoredImage();
            }

            if (hasAudio)
            {
                audioInputManager.ClearRecordedAudio();
                uiManager.SetAudioReady(false);
            }

            string historyText = BuildUserHistoryText(userText, includeImage, isStepImage, hasAudio, studentState);
            chatHistory.Add(new ChatMessage("user", historyText, hasImage: includeImage, hasAudio: hasAudio));
            TrimLocalHistory();
            uiManager.ClearInput();
        }

        private void FailSubmitEarly(string message, bool publishSttBubble = true)
        {
            if (pendingTurn != null)
            {
                pendingTurn.RequestSucceeded = false;
                pendingTurn.ErrorMessage = message;
                pendingTurn.LogCompleteSummary();
                pendingTurn = null;
            }

            bool replaceVoiceBubble = publishSttBubble && (pendingUserHadAudio || pendingPublishedStt);
            pendingImageAccept = false;
            pendingImageWasStep = false;
            pendingUserDisplayText = string.Empty;
            pendingUserHadAudio = false;
            pendingSttTranscript = string.Empty;
            pendingPublishedStt = false;
            waitingForSpeechEnd = false;
            if (replaceVoiceBubble)
            {
                // 웹 '음성 인식 중...' 말풍선이 고착되지 않게 STT 실패도 student.turn으로 교체.
                PublishBridgeStudentTurn(
                    string.IsNullOrWhiteSpace(message) ? "음성 인식에 실패했어요." : message.Trim(),
                    fromStt: true);
            }

            uiManager.ShowError(message);
            uiManager.ShowStatus(message);
            uiManager.SetProcessingState(false);
            AvatarFeedback?.EnterIdle();
            PublishBridgePhase("idle");
            suppressBridgeStudentEcho = false;
            SetState(ConversationState.Ready);
        }

        private string BuildCompactUserPayload(
            string question,
            string studentState,
            bool includeImage,
            bool isStepImage,
            float attentionConfidence = 0f,
            float attentionStableSeconds = 0f,
            string attentionEvent = "")
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append("{\"problem\":\"");
            sb.Append(GeminiJsonParser.Escape(confirmedProblemSummary));
            sb.Append("\",\"step\":\"");
            sb.Append(GeminiJsonParser.Escape(currentStep));
            sb.Append("\",\"concept\":\"");
            sb.Append(GeminiJsonParser.Escape(currentConcept));
            sb.Append("\",\"state\":\"");
            sb.Append(GeminiJsonParser.Escape(studentState));
            sb.Append("\",\"paper\":\"");
            sb.Append(includeImage ? (isStepImage ? "new_step" : "new_problem") : "unchanged");
            sb.Append("\",\"question\":\"");
            sb.Append(GeminiJsonParser.Escape(question));
            sb.Append("\"}");

            string attentionBlock = StudentStateTags.BuildAttentionContext(
                studentState,
                attentionConfidence,
                attentionStableSeconds);
            if (!string.IsNullOrEmpty(attentionBlock))
            {
                sb.Append('\n');
                sb.Append(attentionBlock);
            }

            if (!string.IsNullOrEmpty(attentionEvent))
            {
                sb.Append('\n');
                sb.Append(attentionEvent);
            }

            if (includeImage)
            {
                sb.Append('\n');
                sb.Append(isStepImage ? StepImageContextPrefix.Trim() : ProblemImageContextPrefix.Trim());
            }

            return sb.ToString();
        }

        private List<ChatMessage> BuildCompactHistoryForApi()
        {
            List<ChatMessage> compact = new List<ChatMessage>();

            if (includeFullHistoryOnSend)
            {
                compact.Add(new ChatMessage(
                    "user",
                    "[resume] 이전 학습 대화를 통째로 첨부했다. 이어서 지도하고, 이미 한 질문은 반복하지 마라."));
                compact.Add(new ChatMessage(
                    "model",
                    "{\"summary\":\"재개\",\"speech\":\"이어서 볼게요.\",\"emotion\":\"teaching\"}"));
            }

            if (!string.IsNullOrWhiteSpace(confirmedProblemSummary) ||
                !string.IsNullOrWhiteSpace(currentConcept) ||
                !string.IsNullOrWhiteSpace(currentStep))
            {
                compact.Add(new ChatMessage(
                    "user",
                    "{\"problem\":\"" + GeminiJsonParser.Escape(confirmedProblemSummary) +
                    "\",\"step\":\"" + GeminiJsonParser.Escape(currentStep) +
                    "\",\"concept\":\"" + GeminiJsonParser.Escape(currentConcept) + "\"}"));
                compact.Add(new ChatMessage("model", "{\"summary\":\"상태 확인\",\"text\":\"이어서 지도할게요.\",\"speech\":\"이어서 볼게요.\",\"emotion\":\"teaching\"}"));
            }

            int start = includeFullHistoryOnSend
                ? 0
                : Mathf.Max(0, chatHistory.Count - MaxRecentHistoryMessages);
            for (int i = start; i < chatHistory.Count; i++)
            {
                compact.Add(chatHistory[i]);
            }

            return compact;
        }

        private static string BuildHistoryPreview(List<ChatMessage> history)
        {
            if (history == null || history.Count == 0)
            {
                return string.Empty;
            }

            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            for (int i = 0; i < history.Count; i++)
            {
                ChatMessage msg = history[i];
                string text = msg.Text ?? string.Empty;
                if (text.Length > 100)
                {
                    text = text.Substring(0, 100) + "...";
                }

                sb.Append('[').Append(i).Append("] ").Append(msg.Role).Append(": ").Append(text).Append('\n');
            }

            return sb.ToString();
        }

        private void TrimLocalHistory()
        {
            if (includeFullHistoryOnSend)
            {
                return;
            }

            const int maxKeep = 12;
            while (chatHistory.Count > maxKeep)
            {
                chatHistory.RemoveAt(0);
            }
        }

        private static string BuildSubmitStatusMessage(
            bool includeImage,
            bool includeAudio,
            bool isStepImage,
            string studentState)
        {
            string stateSuffix = string.IsNullOrEmpty(studentState)
                ? string.Empty
                : $" (state: {studentState})";

            if (includeImage && includeAudio)
            {
                return (isStepImage
                    ? "풀이 화면과 음성을 분석 중..."
                    : "문제 화면과 음성을 분석 중...") + stateSuffix;
            }

            if (includeImage)
            {
                return (isStepImage
                    ? "풀이 화면을 분석 중..."
                    : "문제 화면을 분석 중...") + stateSuffix;
            }

            if (includeAudio)
            {
                return "음성 질문을 분석 중..." + stateSuffix;
            }

            return "상태/대화만 전송 중..." + stateSuffix;
        }

        private static string BuildUserHistoryText(
            string userText,
            bool includeImage,
            bool isStepImage,
            bool includeAudio = false,
            string studentState = "")
        {
            string prefix = string.Empty;

            if (includeImage)
            {
                prefix = isStepImage ? StepImageContextPrefix : ProblemImageContextPrefix;
            }

            if (includeAudio)
            {
                prefix += "[Context: The user also sent an audio recording of their question.]\n";
            }

            if (!string.IsNullOrEmpty(studentState) && StudentStateTags.ShouldAttachToGemini(studentState))
            {
                prefix += "[local_attention_state: " + studentState + "]\n";
            }

            return prefix + userText;
        }

        // SEND 순간에만 보조 컨텍스트로 붙일 신호. unknown/불안정/저신뢰는 생략.
        private void ResolveAttentionForSend(
            out string signal,
            out float confidence,
            out float stableSeconds)
        {
            signal = string.Empty;
            confidence = 0f;
            stableSeconds = 0f;

            if (faceSignalAnalyzer == null || !faceSignalAnalyzer.IsReady)
            {
                return;
            }

            string current = faceSignalAnalyzer.CurrentSignal;
            if (!StudentStateTags.ShouldAttachToGemini(current))
            {
                return;
            }

            confidence = faceSignalAnalyzer.Confidence;
            stableSeconds = faceSignalAnalyzer.StableDurationSeconds;

            if (confidence < attentionMinConfidence || stableSeconds < attentionMinStableSeconds)
            {
                MmLog.Log(
                    LogChannel.Face,
                    $"[ConversationManager] attention skipped (need conf>={attentionMinConfidence:F2} " +
                    $"stable>={attentionMinStableSeconds:F1}s): {current} conf={confidence:F2} stable={stableSeconds:F1}s");
                return;
            }

            signal = current;
        }

        // 실시간 별도 Gemini 호출 없음. 임계를 넘긴 이벤트만 다음 SEND에 한 번 큐잉.
        private void MaybeQueueAttentionEvent()
        {
            if (faceSignalAnalyzer == null || !faceSignalAnalyzer.IsReady)
            {
                return;
            }

            if (!string.IsNullOrEmpty(pendingAttentionEvent))
            {
                return;
            }

            string signal = faceSignalAnalyzer.CurrentSignal;
            float stable = faceSignalAnalyzer.StableDurationSeconds;
            float confidence = faceSignalAnalyzer.Confidence;

            if (!StudentStateTags.ShouldAttachToGemini(signal) || confidence < attentionMinConfidence)
            {
                return;
            }

            float neededSeconds;
            if (signal == StudentStateTags.LookingAtPaper)
            {
                neededSeconds = paperLookEventSeconds;
            }
            else if (signal == StudentStateTags.FaceMissing)
            {
                neededSeconds = faceMissingEventSeconds;
            }
            else if (signal == StudentStateTags.LookingAway)
            {
                neededSeconds = lookingAwayEventSeconds;
            }
            else
            {
                return;
            }

            if (stable < neededSeconds)
            {
                return;
            }

            if (Time.realtimeSinceStartup - lastAttentionEventTime < attentionEventCooldownSeconds &&
                lastAttentionEventSignal == signal)
            {
                return;
            }

            pendingAttentionEvent = StudentStateTags.BuildAttentionEventBlock(signal, stable, confidence);
            lastAttentionEventSignal = signal;
            lastAttentionEventTime = Time.realtimeSinceStartup;
            string liveTag = liveSessionWanted || IsLiveReady() ? "Live" : "SEND";
            MmLog.Log(
                LogChannel.Face,
                $"[ConversationManager] queued attention event for {liveTag}: {signal} " +
                $"stable={stable:F1}s (cooldown {attentionEventCooldownSeconds:F0}s)");

            if (liveSessionWanted || IsLiveReady())
            {
                TrySendLiveFaceSnapshot("attention_" + signal);
            }
        }

        private bool LiveFaceSnapAllowed(string trigger)
        {
            if (!liveUserHasSpoken &&
                trigger != null &&
                trigger.StartsWith("student_turn_end", System.StringComparison.Ordinal))
            {
                return false;
            }

            if (!liveUserHasSpoken &&
                trigger != null &&
                trigger.StartsWith("attention_", System.StringComparison.Ordinal))
            {
                return false;
            }

            if (liveSessionReadyAt > 0f &&
                Time.realtimeSinceStartup - liveSessionReadyAt < 3f &&
                trigger != null &&
                trigger.StartsWith("attention_", System.StringComparison.Ordinal))
            {
                return false;
            }

            return true;
        }

        private void HandleResponseReceived(GeminiTutorResponse response)
        {
            UpdateSessionFromResponse(response);

            // 이미지 수락을 먼저 해 세션/노트를 만들고, 그 다음 턴을 저장한다.
            // 학습노트 실패가 TTS/UI를 막지 않도록 예외를 분리한다.
            try
            {
                if (pendingImageAccept)
                {
                    AutoAcceptImageResponse(response);
                }

                chatHistory.Add(new ChatMessage("model", BuildModelHistoryText(response)));
                TrimLocalHistory();
                AppendStudyNoteTurn(response);
            }
            catch (System.Exception ex)
            {
                MmLog.Warn(LogChannel.System, $"[ConversationManager] Study note update failed: {ex.Message}");
                pendingImageAccept = false;
                pendingImageWasStep = false;
            }

            MmLog.Log(
                LogChannel.Ai,
                $"[ConversationManager] Response. Emotion={response.Emotion}, Summary={response.ProblemSummary}, " +
                $"Concept={response.Concept}, Speech={response.Speech}, Completed={response.Completed}, " +
                $"Transcript={response.UserTranscript}");

            ShowUserTurnInChat(response);
            if (!string.IsNullOrWhiteSpace(response.ProblemSummary))
            {
                uiManager.SetProblemHeadline(response.ProblemSummary, response.Concept);
            }

            uiManager.ShowTeacherNote(BuildTeacherNote(response), response.GetSpeechText());
            uiManager.SetProcessingState(false);

            string speechText = response.GetSpeechText();

            if (pendingTurn != null)
            {
                pendingTurn.RequestSucceeded = true;
                pendingTurn.ResponseSummary = response.ProblemSummary;
                pendingTurn.ResponseConcept = response.Concept;
                pendingTurn.ResponseText = response.GetNoteText();
                pendingTurn.ResponseSpeech = speechText;
                pendingTurn.ResponseEmotion = response.Emotion;
                pendingTurn.ResponseCompleted = response.Completed;
                ApplyGeminiDiagnosticsToPendingTurn();
                pendingTurn.LogCompleteSummary();
                pendingTurn = null;
            }

            if (response.Completed)
            {
                try
                {
                    CompleteActiveStudyNote();
                }
                catch (System.Exception ex)
                {
                    MmLog.Warn(LogChannel.System, $"[ConversationManager] Study note complete failed: {ex.Message}");
                }

                sessionCompletedAwaitingReset = true;
                uiManager.ShowSessionCompleteBanner();
                uiManager.ShowStatus("정답을 맞혔어요! 「다음 문제로」를 눌러 새 문제를 시작하세요.");
            }
            else
            {
                uiManager.HideSessionCompleteBanner();
                uiManager.ShowStatus("아래 응답을 확인해 주세요.");
            }

            string emotion = string.IsNullOrWhiteSpace(response.Emotion) ? AvatarEmotions.Teaching : response.Emotion;
            AvatarFeedback?.PlayEmotion(emotion);
            PublishBridgeTutorTurn(response, emotion);
            SetState(ConversationState.Responding);

            if (string.IsNullOrWhiteSpace(speechText) || AudioOutput == null)
            {
                ReturnToIdleAfterSpeech();
                SetState(ConversationState.Ready);
                return;
            }

            waitingForSpeechEnd = true;
            PublishBridgePhase("speaking");
            SetState(ConversationState.Ready);
            TrySpeak(speechText);
        }

        // TTS 실패가 턴 전체를 실패로 만들지 않도록 예외를 삼키고 이벤트에만 맡긴다.
        private void TrySpeak(string speechText)
        {
            if (string.IsNullOrWhiteSpace(speechText) || AudioOutput == null)
            {
                return;
            }

            try
            {
                AudioOutput.Speak(speechText);
            }
            catch (System.Exception ex)
            {
                HandleTtsFailed(ex.Message);
            }
        }

        private void HandleTtsFailed(string errorMessage)
        {
            MmLog.Warn(
                LogChannel.Tts,
                "[ConversationManager] TTS failed (turn kept). Note/chat remain. " + errorMessage);
            // Gemini 응답/Teacher's Note/채팅은 그대로. Ready 유지. 음성만 스킵 안내.
            uiManager.ShowStatus("음성 재생에 실패했어요. 화면의 답변은 그대로 볼 수 있어요.");
            ReturnToIdleAfterSpeech();
            SetState(ConversationState.Ready);
        }

        private void HandleSpeakingFinished()
        {
            if (!waitingForSpeechEnd)
            {
                return;
            }

            if (currentState == ConversationState.Processing)
            {
                waitingForSpeechEnd = false;
                return;
            }

            ReturnToIdleAfterSpeech();
        }

        private void ReturnToIdleAfterSpeech()
        {
            waitingForSpeechEnd = false;
            liveWaitingForCloudTts = false;
            if (IsLiveReady() || liveSessionWanted)
            {
                SetLiveInputAudioGated(false, "tts_end");
            }

            AvatarFeedback?.EnterIdle();
            PublishBridgePhase("idle");
        }

        private void ShowUserTurnInChat(GeminiTutorResponse response)
        {
            if (pendingPublishedStt)
            {
                pendingUserDisplayText = string.Empty;
                pendingUserHadAudio = false;
                pendingPublishedStt = false;
                return;
            }

            if (pendingUserHadAudio)
            {
                string transcript = !string.IsNullOrWhiteSpace(pendingSttTranscript)
                    ? pendingSttTranscript
                    : response.UserTranscript;
                if (!string.IsNullOrWhiteSpace(transcript))
                {
                    uiManager.AppendUserMessage(transcript, fromSpeechToText: true);
                    PublishBridgeStudentTurn(transcript, fromStt: true);
                    pendingUserDisplayText = string.Empty;
                    pendingUserHadAudio = false;
                    pendingSttTranscript = string.Empty;
                    return;
                }
            }

            if (!string.IsNullOrWhiteSpace(pendingUserDisplayText))
            {
                uiManager.AppendUserMessage(pendingUserDisplayText, fromSpeechToText: false);
                PublishBridgeStudentTurn(pendingUserDisplayText, fromStt: false);
            }

            pendingUserDisplayText = string.Empty;
            pendingUserHadAudio = false;
            pendingSttTranscript = string.Empty;
        }

        private void UpdateSessionFromResponse(GeminiTutorResponse response)
        {
            if (!string.IsNullOrWhiteSpace(response.ProblemSummary))
            {
                if (!tutoringSessionActive || string.IsNullOrWhiteSpace(confirmedProblemSummary))
                {
                    // 확인 전에도 임시 step으로 보관
                    currentStep = response.ProblemSummary;
                }
                else
                {
                    currentStep = response.ProblemSummary;
                }
            }

            if (!string.IsNullOrWhiteSpace(response.Concept))
            {
                currentConcept = response.Concept;
            }
        }

        private static string BuildTeacherNote(GeminiTutorResponse response)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            string note = response.GetNoteText();
            if (!string.IsNullOrWhiteSpace(note))
            {
                sb.Append(note);
            }

            if (!string.IsNullOrWhiteSpace(response.Concept))
            {
                if (sb.Length > 0)
                {
                    sb.Append("\n\n");
                }

                sb.Append("개념: ");
                sb.Append(response.Concept);
            }

            if (!string.IsNullOrWhiteSpace(response.ProblemSummary))
            {
                if (sb.Length > 0)
                {
                    sb.Append("\n");
                }

                sb.Append("요약: ");
                sb.Append(response.ProblemSummary);
            }

            return sb.ToString();
        }

        private static string BuildModelHistoryText(GeminiTutorResponse response)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append("{\"summary\":\"");
            sb.Append(GeminiJsonParser.Escape(response.ProblemSummary));
            sb.Append("\",\"concept\":\"");
            sb.Append(GeminiJsonParser.Escape(response.Concept));
            sb.Append("\",\"note\":\"");
            sb.Append(GeminiJsonParser.Escape(response.GetNoteText()));
            sb.Append("\",\"speech\":\"");
            sb.Append(GeminiJsonParser.Escape(response.GetSpeechText()));
            sb.Append("\",\"user_transcript\":\"");
            sb.Append(GeminiJsonParser.Escape(response.UserTranscript));
            sb.Append("\",\"completed\":");
            sb.Append(response.Completed ? "true" : "false");
            sb.Append("}");
            return sb.ToString();
        }

        private void HandleRequestFailed(string errorMessage)
        {
            if (chatHistory.Count > 0)
            {
                ChatMessage failedMessage = chatHistory[chatHistory.Count - 1];
                chatHistory.RemoveAt(chatHistory.Count - 1);

                if (failedMessage.HasImage)
                {
                    pendingImageAccept = false;
                    pendingImageWasStep = false;
                }
            }

            if (pendingTurn != null)
            {
                pendingTurn.RequestSucceeded = false;
                pendingTurn.ErrorMessage = errorMessage;
                ApplyGeminiDiagnosticsToPendingTurn();
                pendingTurn.LogCompleteSummary();
                pendingTurn = null;
            }

            // API 실패도 TTS와 같이 턴/UI를 죽이지 않는다 - Ready 유지 + 재시도 가능.
            uiManager.ShowError(BuildUserFacingApiError(errorMessage));
            uiManager.ShowStatus(BuildUserFacingApiStatus(errorMessage));
            uiManager.SetProcessingState(false);
            pendingUserDisplayText = string.Empty;
            pendingUserHadAudio = false;
            pendingSttTranscript = string.Empty;
            pendingPublishedStt = false;
            waitingForSpeechEnd = false;
            AvatarFeedback?.EnterIdle();
            PublishBridgePhase("idle");
            suppressBridgeStudentEcho = false;
            SetState(ConversationState.Ready);
        }

        private void ApplyGeminiDiagnosticsToPendingTurn()
        {
            if (pendingTurn == null)
            {
                return;
            }

            if (tutorProvider == TutorLlmProvider.OpenAI && openAiTutorClient != null)
            {
                pendingTurn.HttpStatus = openAiTutorClient.LastHttpStatus;
                pendingTurn.RetryCount = openAiTutorClient.LastRetryCount;
                pendingTurn.Fallback = openAiTutorClient.LastFallback;
                return;
            }

            if (geminiManager != null)
            {
                pendingTurn.HttpStatus = geminiManager.LastHttpStatus;
                pendingTurn.RetryCount = geminiManager.LastRetryCount;
                pendingTurn.Fallback = geminiManager.LastFallback;
            }
        }

        private static string BuildUserFacingApiError(string raw)
        {
            if (string.IsNullOrEmpty(raw))
            {
                return "요청에 실패했어요. 다시 시도해 주세요.";
            }

            string lower = raw.ToLowerInvariant();
            if (lower.Contains("400") || lower.Contains("invalid"))
            {
                return "요청 형식이 맞지 않아 축소 재시도 후에도 실패했어요. 텍스트만 다시 보내 보세요.\n" + TruncateForAdmin(raw, 180);
            }

            if (lower.Contains("429") || lower.Contains("resource_exhausted"))
            {
                return "요청이 너무 많아요(한도). 잠시 후 다시 시도해 주세요.\n" + TruncateForAdmin(raw, 180);
            }

            if (lower.Contains("500") || lower.Contains("503") || lower.Contains("unavailable"))
            {
                return "서버가 잠시 불안정해요. 다시 시도해 주세요.\n" + TruncateForAdmin(raw, 180);
            }

            if (lower.Contains("cannot resolve") || lower.Contains("connection") || lower.Contains("network") ||
                lower.Contains("timed out") || lower.Contains("timeout"))
            {
                return "네트워크 연결을 확인해 주세요.\n" + TruncateForAdmin(raw, 180);
            }

            return "요청에 실패했어요. 다시 시도해 주세요.\n" + TruncateForAdmin(raw, 180);
        }

        private static string BuildUserFacingApiStatus(string raw)
        {
            if (string.IsNullOrEmpty(raw))
            {
                return "요청 실패 - Ready 유지. 다시 Send 하세요.";
            }

            string lower = raw.ToLowerInvariant();
            if (lower.Contains("429"))
            {
                return "한도/과다요청(429) - 잠시 후 다시 Send.";
            }

            if (lower.Contains("503") || lower.Contains("500"))
            {
                return "서버 오류 - Ready 유지. 다시 Send 하세요.";
            }

            if (lower.Contains("400"))
            {
                return "요청 오류(400) - 이미지 없이 텍스트만 다시 시도해 보세요.";
            }

            if (lower.Contains("connection") || lower.Contains("network") || lower.Contains("timeout"))
            {
                return "연결 확인 후 다시 Send 하세요.";
            }

            return "요청 실패 - Ready 유지. 다시 Send 하세요.";
        }

        private void HandleLiveUserSend(string text)
        {
            if (!IsLiveReady())
            {
                pendingLiveText = text ?? string.Empty;
                pendingLivePaper = true;
                if (!liveSessionWanted)
                {
                    RequestLiveStartFromBridge();
                }

                return;
            }

            string trimmed = (text ?? string.Empty).Trim();
            FlushLiveAttentionEvents();
            bool paperSent = FlushLivePaper(trimmed, requestResponse: !string.IsNullOrEmpty(trimmed));
            if (string.IsNullOrEmpty(trimmed))
            {
                return;
            }

            liveUserHasSpoken = true;
            // Text SEND path: Realtime inputTranscript is voice-only — track text for STT bubble + completed fallback.
            liveInputTranscript = trimmed;
            livePendingBridgeUserText = trimmed;
            liveInputPublished = false;
            string textWithAttention = BuildLiveUserText(trimmed);
            if (activeLiveProvider == LiveRealtimeProvider.OpenAI && paperSent)
            {
                MmLog.Log(LogChannel.Paper, "[ConversationManager] Live paper sent; skipping duplicate SendText.");
                return;
            }

            if (activeLiveProvider == LiveRealtimeProvider.OpenAI)
            {
                openAiRealtimeManager.SendText(textWithAttention);
            }
            else
            {
                geminiLiveManager.SendText(textWithAttention);
            }
        }

        private bool FlushLivePaper(string userHint = null, bool requestResponse = true)
        {
            if (dualCameraManager == null || !IsLiveReady())
            {
                return false;
            }

            Texture2D facePreview;
            Texture2D paperPreview;
            dualCameraManager.CaptureFramesForSend(out facePreview, out paperPreview);

            ResolveAttentionForSend(
                out string studentState,
                out float attentionConfidence,
                out float attentionStableSeconds);
            liveTurnAttentionState = studentState ?? string.Empty;
            if (!string.IsNullOrEmpty(studentState))
            {
                MmLog.Log(
                    LogChannel.Face,
                    $"[ConversationManager] Live attention_context: {studentState} " +
                    $"conf={attentionConfidence:F2} stable={attentionStableSeconds:F1}s");
            }

            if (paperPreview == null || !dualCameraManager.HasCapturedImage ||
                string.IsNullOrEmpty(dualCameraManager.CurrentImageBase64))
            {
                MmLog.Warn(
                    LogChannel.Paper,
                    "[ConversationManager] Live paper skipped — Paper camera has no frame.");
                liveTurnPaperSkipped = true;
                liveTurnPaperVerdict = "no_frame";
                liveTurnPaperReason = "no_paper_frame";
                return false;
            }

            bool shouldSendPaper = EvaluateLivePaperSend(paperPreview, out PaperChangeVerdict verdict, out string reason);
            liveTurnPaperVerdict = verdict.ToString();
            liveTurnPaperReason = reason;
            liveTurnPaperSsim = paperChangeDetector.LastSsim;

            if (!shouldSendPaper)
            {
                liveTurnPaperSkipped = true;
                liveTurnPaperSent = false;
                uiManager?.ShowStatus("종이 변경 없음 / 이미지 생략(비용 절감).");
                MmLog.Log(
                    LogChannel.Paper,
                    $"[ConversationManager] Live paper skip verdict={verdict} reason={reason} ssim={paperChangeDetector.LastSsim:F3}");
                return false;
            }

            bool isStepImage = tutoringSessionActive;
            string defaultText = isStepImage ? DefaultStepSendText : DefaultProblemSendText;
            string userText = string.IsNullOrWhiteSpace(userHint) ? defaultText : userHint.Trim();
            string hint = BuildUserHistoryText(userText, includeImage: true, isStepImage, includeAudio: false, studentState);

            string jpeg = dualCameraManager.CurrentImageBase64;
            if (activeLiveProvider == LiveRealtimeProvider.OpenAI)
            {
                openAiRealtimeManager.SendPaperImage(jpeg, hint, requestResponse: requestResponse);
            }
            else
            {
                geminiLiveManager.SendPaperImage(jpeg, hint, requestResponse: requestResponse);
            }

            paperChangeDetector.Remember(paperPreview);
            dualCameraManager.ClearStoredImage();
            livePaperSentThisSession = true;
            liveTurnPaperSent = true;
            liveTurnPaperSkipped = false;
            MmLog.Log(
                LogChannel.Paper,
                $"[ConversationManager] Live paper JPEG sent provider={activeLiveProvider} " +
                $"flag={(isStepImage ? "new_step" : "new_problem")} respond={requestResponse} base64Chars={jpeg.Length}");
            PublishBridgePhase("analyzing");
            return true;
        }

        private bool EvaluateLivePaperSend(Texture2D paperPreview, out PaperChangeVerdict verdict, out string reason)
        {
            verdict = PaperChangeVerdict.Unchanged;
            reason = "no_paper_frame";
            if (paperPreview == null)
            {
                return false;
            }

            verdict = paperChangeDetector.Evaluate(paperPreview);
            reason = paperChangeDetector.LastReason;

            if (forceAlwaysSendPaper)
            {
                reason = "force_always_send";
                return true;
            }

            if (!skipUnchangedPaperImages)
            {
                reason = "skip_disabled_always_send";
                return true;
            }

            return verdict != PaperChangeVerdict.Unchanged;
        }

        private void FlushLiveAttentionEvents()
        {
            if (string.IsNullOrEmpty(pendingAttentionEvent))
            {
                return;
            }

            string eventBlock = pendingAttentionEvent;
            pendingAttentionEvent = string.Empty;
            if (activeLiveProvider == LiveRealtimeProvider.OpenAI)
            {
                openAiRealtimeManager?.SendText(eventBlock, requestResponse: false);
            }
            else
            {
                geminiLiveManager?.SendText(eventBlock);
            }

            MmLog.Log(LogChannel.Face, "[ConversationManager] Live flushed attention event (no auto-response).");
        }

        private string BuildLiveUserText(string userText)
        {
            ResolveAttentionForSend(
                out string studentState,
                out float attentionConfidence,
                out float attentionStableSeconds);
            liveTurnAttentionState = studentState ?? string.Empty;
            return BuildUserHistoryText(userText, includeImage: false, isStepImage: false, includeAudio: false, studentState);
        }

        private void PublishLiveProblemSummaryToBridge()
        {
            if (string.IsNullOrWhiteSpace(confirmedProblemSummary) &&
                string.IsNullOrWhiteSpace(currentConcept))
            {
                return;
            }

            uiManager?.SetProblemHeadline(confirmedProblemSummary, currentConcept);
            var response = new GeminiTutorResponse(
                string.Empty,
                AvatarEmotions.Teaching,
                confirmedProblemSummary,
                string.Empty,
                currentConcept);
            PublishBridgeTutorTurn(response, AvatarEmotions.Teaching);
        }

        private void FlushPendingLiveSend()
        {
            string pendingText = pendingLiveText ?? string.Empty;
            if (pendingLivePaper)
            {
                // Live 연결 직후: 종이가 있으면 바로 첫 지도 응답까지 요청.
                FlushLivePaper(pendingText, requestResponse: true);
                pendingLivePaper = false;
            }

            if (string.IsNullOrWhiteSpace(pendingText))
            {
                pendingLiveText = string.Empty;
                return;
            }

            liveUserHasSpoken = true;
            pendingLiveText = string.Empty;
            if (activeLiveProvider == LiveRealtimeProvider.OpenAI && livePaperSentThisSession)
            {
                return;
            }

            string pendingWithAttention = BuildLiveUserText(pendingText);
            if (activeLiveProvider == LiveRealtimeProvider.OpenAI)
            {
                openAiRealtimeManager?.SendText(pendingWithAttention);
            }
            else
            {
                geminiLiveManager?.SendText(pendingWithAttention);
            }
        }

        private void BindLiveEvents()
        {
            if (liveEventsBound)
            {
                return;
            }

            if (geminiLiveManager != null)
            {
                geminiLiveManager.SetupComplete += HandleLiveSetupComplete;
                geminiLiveManager.Closed += HandleLiveClosed;
                geminiLiveManager.Failed += HandleLiveFailed;
                geminiLiveManager.Interrupted += HandleLiveInterrupted;
                geminiLiveManager.TurnComplete += HandleLiveTurnComplete;
                geminiLiveManager.AudioChunkReceived += HandleLiveAudioChunk;
                geminiLiveManager.InputTranscriptReceived += HandleLiveInputTranscript;
                geminiLiveManager.OutputTranscriptReceived += HandleLiveOutputTranscript;
                geminiLiveManager.ToolCallsReceived += HandleLiveToolCalls;
            }

            if (openAiRealtimeManager != null)
            {
                openAiRealtimeManager.SetupComplete += HandleLiveSetupComplete;
                openAiRealtimeManager.Closed += HandleLiveClosed;
                openAiRealtimeManager.Failed += HandleLiveFailed;
                openAiRealtimeManager.Interrupted += HandleLiveInterrupted;
                openAiRealtimeManager.TurnComplete += HandleLiveTurnComplete;
                openAiRealtimeManager.AudioChunkReceived += HandleLiveAudioChunk;
                openAiRealtimeManager.InputTranscriptReceived += HandleLiveInputTranscript;
                openAiRealtimeManager.OutputTranscriptReceived += HandleLiveOutputTranscript;
                openAiRealtimeManager.ToolCallsReceived += HandleLiveToolCalls;
            }

            liveEventsBound = true;
        }

        private void UnbindLiveEvents()
        {
            if (!liveEventsBound)
            {
                return;
            }

            if (geminiLiveManager != null)
            {
                geminiLiveManager.SetupComplete -= HandleLiveSetupComplete;
                geminiLiveManager.Closed -= HandleLiveClosed;
                geminiLiveManager.Failed -= HandleLiveFailed;
                geminiLiveManager.Interrupted -= HandleLiveInterrupted;
                geminiLiveManager.TurnComplete -= HandleLiveTurnComplete;
                geminiLiveManager.AudioChunkReceived -= HandleLiveAudioChunk;
                geminiLiveManager.InputTranscriptReceived -= HandleLiveInputTranscript;
                geminiLiveManager.OutputTranscriptReceived -= HandleLiveOutputTranscript;
                geminiLiveManager.ToolCallsReceived -= HandleLiveToolCalls;
            }

            if (openAiRealtimeManager != null)
            {
                openAiRealtimeManager.SetupComplete -= HandleLiveSetupComplete;
                openAiRealtimeManager.Closed -= HandleLiveClosed;
                openAiRealtimeManager.Failed -= HandleLiveFailed;
                openAiRealtimeManager.Interrupted -= HandleLiveInterrupted;
                openAiRealtimeManager.TurnComplete -= HandleLiveTurnComplete;
                openAiRealtimeManager.AudioChunkReceived -= HandleLiveAudioChunk;
                openAiRealtimeManager.InputTranscriptReceived -= HandleLiveInputTranscript;
                openAiRealtimeManager.OutputTranscriptReceived -= HandleLiveOutputTranscript;
                openAiRealtimeManager.ToolCallsReceived -= HandleLiveToolCalls;
            }

            liveEventsBound = false;
        }

        private void HandleLiveSetupComplete()
        {
            float setupMs = liveConnectRequestedAt > 0f
                ? (Time.realtimeSinceStartup - liveConnectRequestedAt) * 1000f
                : -1f;
            string providerLabel = activeLiveProvider == LiveRealtimeProvider.OpenAI ? "OpenAI Realtime" : "Gemini Live";
            MmLog.Log(
                LogChannel.Turn,
                $"[LiveTiming] setupComplete in {setupMs:F0}ms (Unity→{providerLabel}) " +
                $"model={ActiveLiveModelName()} tts={(liveUseSendTtsStack ? "cloud-wav" : "realtime-pcm")} " +
                $"stt={(liveUseSendSttStack ? "gemini" : "realtime-only")}");

            SeedLiveHistoryIfNeeded();
            SetLiveInputAudioGated(false, "live_ready");
            PublishBridgeLiveState(true);
            PublishBridgePhase("idle");
            liveSessionReadyAt = Time.realtimeSinceStartup;
            MmLog.Log(
                LogChannel.Face,
                $"[LiveFaceSnap] session ready enabled={liveSendFaceSnapshots} " +
                $"max={liveFaceSnapshotMaxPerSession} cooldown={liveFaceSnapshotCooldownSeconds:F0}s " +
                $"edge≤{liveFaceSnapshotMaxEdge} q={liveFaceSnapshotJpgQuality}");
            FlushPendingLiveSend();

            // 종이 보이면 학생 말 기다리지 말고 바로 첫 지도 턴.
            if (!livePaperSentThisSession)
            {
                bool started = FlushLivePaper(requestResponse: true);
                if (started)
                {
                    liveUserHasSpoken = true;
                    MmLog.Log(LogChannel.Paper, "[ConversationManager] Live ready → paper auto-start tutoring.");
                }
            }
        }

        private void SeedLiveHistoryIfNeeded()
        {
            if (liveHistorySeeded)
            {
                return;
            }

            List<ChatMessage> seed = pendingLiveHistorySeed;
            if ((seed == null || seed.Count == 0) && includeFullHistoryOnSend && chatHistory.Count > 0)
            {
                seed = BuildCompactHistoryForApi();
            }

            if (seed == null || seed.Count == 0)
            {
                return;
            }

            if (activeLiveProvider == LiveRealtimeProvider.OpenAI)
            {
                openAiRealtimeManager?.SeedConversationHistory(seed);
            }
            else
            {
                geminiLiveManager?.SeedConversationHistory(seed);
            }

            liveHistorySeeded = true;
            pendingLiveHistorySeed = null;
            MmLog.Log(LogChannel.Turn, $"[ConversationManager] Live history seeded turns={seed.Count}");
        }

        private void HandleLiveClosed()
        {
            if (liveIntentionalReconnect && liveSessionWanted)
            {
                liveIntentionalReconnect = false;
                MmLog.Log(LogChannel.Turn, "[LiveTiming] closed during reconnect (Bridge state unchanged)");
                return;
            }

            liveIntentionalReconnect = false;
            MmLog.Log(LogChannel.Turn, "[LiveTiming] session closed");
            if (liveFaceSnapshotsThisSession > 0)
            {
                MmLog.Log(
                    LogChannel.Face,
                    $"[LiveFaceSnap] SESSION end totalSent={liveFaceSnapshotsThisSession}/{liveFaceSnapshotMaxPerSession}");
            }

            bool wanted = liveSessionWanted;
            liveSessionWanted = false;
            livePendingBridgeUserText = string.Empty;
            ResetLiveTranscripts();
            ResetLiveTimingTurn();
            liveConnectRequestedAt = -1f;
            if (wanted)
            {
                PublishBridgeLiveState(false, "Live session closed.");
            }

            PublishBridgePhase("idle");
        }

        private void HandleLiveFailed(string error)
        {
            MmLog.Warn(LogChannel.Turn, $"[LiveTiming] session failed: {error}");
            liveSessionWanted = false;
            livePendingBridgeUserText = string.Empty;
            liveAwaitingWebPlaybackEnd = false;
            ResetLiveTranscripts();
            ResetLiveTimingTurn();
            liveConnectRequestedAt = -1f;
            BroadcastLiveWebAudioInterrupt();
            geminiLiveManager?.Disconnect();
            openAiRealtimeManager?.Disconnect();
            PublishBridgeLiveState(false, error ?? "Realtime session failed.");
            PublishBridgePhase("idle");
            if (uiManager != null)
            {
                uiManager.ShowStatus("실시간 대화 연결에 실패했어요.");
            }
        }

        private void HandleLiveInterrupted()
        {
            MmLog.Log(LogChannel.Turn, "[LiveTiming] interrupted (barge-in)");
            liveAwaitingWebPlaybackEnd = false;
            if (liveUseSendTtsStack)
            {
                AudioOutput?.StopSpeaking();
            }

            liveWaitingForCloudTts = false;
            waitingForSpeechEnd = false;
            SetLiveInputAudioGated(false, "barge_in");
            BroadcastLiveWebAudioInterrupt();

            ResetLiveTimingTurn();
            PublishBridgePhase("idle");
        }

        private void HandleLiveAudioChunk(string base64Pcm)
        {
            if (string.IsNullOrEmpty(base64Pcm))
            {
                return;
            }

            liveAudioChunksThisTurn++;
            if (liveTurnFirstAudioAt < 0f)
            {
                liveTurnFirstAudioAt = Time.realtimeSinceStartup;
                float fromInputMs = liveInputStartedAt > 0f
                    ? (liveTurnFirstAudioAt - liveInputStartedAt) * 1000f
                    : -1f;
                MmLog.Log(
                    LogChannel.Turn,
                    $"[LiveTiming] firstAudio chunkBytes≈{base64Pcm.Length * 3 / 4} " +
                    $"ttfaFromInput={fromInputMs:F0}ms ttsPath={(liveUseSendTtsStack ? "cloud-tts" : "realtime-pcm")}");
            }

            PublishLiveInputIfNeeded();

            SetLiveInputAudioGated(true, "tutor_pcm");

            if (liveUseSendTtsStack && liveMuteRealtimePcm)
            {
                return;
            }

            PublishBridgePhase("speaking");
            BridgeServer bridge = BridgeServer.Instance;
            if (bridge != null && bridge.IsListening)
            {
                bridge.BroadcastTutorAudio(base64Pcm, "audio/pcm;rate=24000");
            }
        }

        private void HandleLiveInputTranscript(string piece)
        {
            if (liveInputStartedAt < 0f && !string.IsNullOrEmpty(piece))
            {
                ResetLiveToolTracking();
                liveInputStartedAt = Time.realtimeSinceStartup;
                MmLog.Log(LogChannel.Turn, $"[LiveTiming] inputTranscript start len={piece.Length}");
                if (!livePaperSentThisSession)
                {
                    FlushLivePaper(requestResponse: false);
                }
            }

            liveInputTranscript = AppendLiveTranscript(liveInputTranscript, piece);
        }

        private void HandleLiveOutputTranscript(string piece)
        {
            liveOutputTranscript = AppendLiveTranscript(liveOutputTranscript, piece);
            TryPublishLivePcmVisemes(durationSec: 0f, force: false);
        }

        private void TryPublishLivePcmVisemes(float durationSec, bool force)
        {
            if (liveUseSendTtsStack || liveTurnFirstAudioAt < 0f)
            {
                return;
            }

            string speech = liveOutputTranscript.Trim();
            if (string.IsNullOrEmpty(speech))
            {
                return;
            }

            if (!force)
            {
                if (speech == livePcmVisemeSpeechSnapshot)
                {
                    return;
                }

                if (livePcmVisemeLastSentAt > 0f &&
                    Time.realtimeSinceStartup - livePcmVisemeLastSentAt < LivePcmVisemeMinIntervalSec)
                {
                    return;
                }
            }

            List<KoreanVisemeTimeline.Unit> units = KoreanVisemeTimeline.ParseUnits(speech);
            if (units == null || units.Count == 0)
            {
                return;
            }

            if (durationSec <= 0.05f)
            {
                float elapsed = Time.realtimeSinceStartup - liveTurnFirstAudioAt;
                durationSec = Mathf.Max(units.Count * 0.18f, elapsed + 0.35f);
            }

            BridgeVisemeKey[] visemes = KoreanVisemeTimeline.BuildKeys(units, null, durationSec);
            if (visemes == null || visemes.Length == 0)
            {
                return;
            }

            livePcmVisemeSpeechSnapshot = speech;
            livePcmVisemeLastSentAt = Time.realtimeSinceStartup;

            BridgeServer bridge = BridgeServer.Instance;
            if (bridge == null || !bridge.IsListening)
            {
                return;
            }

            bridge.BroadcastTutorAudio(string.Empty, "audio/pcm-visemes", visemes);
            MmLog.Log(LogChannel.Turn, $"[LiveTiming] pcm-visemes keys={visemes.Length} dur={durationSec:F2}s chars={speech.Length}");
        }

        private void HandleLiveTurnComplete()
        {
            StartCoroutine(FinalizeLiveTurnRoutine());
        }

        private IEnumerator FinalizeLiveTurnRoutine()
        {
            float speakMs = liveTurnFirstAudioAt > 0f
                ? (Time.realtimeSinceStartup - liveTurnFirstAudioAt) * 1000f
                : -1f;
            float inputToDoneMs = liveInputStartedAt > 0f
                ? (Time.realtimeSinceStartup - liveInputStartedAt) * 1000f
                : -1f;

            string userText = liveInputTranscript.Trim();
            if (string.IsNullOrEmpty(userText))
            {
                userText = livePendingBridgeUserText.Trim();
            }
            liveTurnSttSource = "realtime";

            if (liveUseSendSttStack && liveInputPcmBuffer.Count >= 3200 && geminiManager != null)
            {
                byte[] pcm = liveInputPcmBuffer.ToArray();
                liveInputPcmBuffer.Clear();
                string audioBase64 = Pcm16MonoToWavBase64(pcm, sampleRate: 16000);
                bool sttDone = false;
                string sttError = null;
                string transcript = string.Empty;

                geminiManager.TranscribeAudio(
                    audioBase64,
                    ok =>
                    {
                        transcript = ok ?? string.Empty;
                        sttDone = true;
                    },
                    err =>
                    {
                        sttError = err;
                        sttDone = true;
                    });

                while (!sttDone)
                {
                    yield return null;
                }

                if (string.IsNullOrEmpty(sttError) && !string.IsNullOrWhiteSpace(transcript))
                {
                    userText = transcript.Trim();
                    liveInputTranscript = userText;
                    liveInputPublished = false;
                    liveTurnSttSource = "gemini-stt";
                    MmLog.Log(LogChannel.Turn, $"[LiveDialog] STT source=gemini-stt len={userText.Length}");
                }
                else if (!string.IsNullOrEmpty(sttError))
                {
                    MmLog.Warn(LogChannel.Turn, "[LiveDialog] Gemini STT fallback failed: " + sttError);
                }
            }
            else
            {
                liveInputPcmBuffer.Clear();
            }

            PublishLiveInputIfNeeded();

            if (!string.IsNullOrWhiteSpace(userText))
            {
                liveUserHasSpoken = true;
                TrySendLiveFaceSnapshot("student_turn_end");
            }

            string speech = liveOutputTranscript.Trim();
            MmLog.Log(
                LogChannel.Turn,
                $"[LiveTiming] turnComplete speakMs={speakMs:F0} inputToDoneMs={inputToDoneMs:F0} " +
                $"chunks={liveAudioChunksThisTurn} outChars={speech.Length} inChars={userText.Length} " +
                $"stt={liveTurnSttSource} paperSkip={liveTurnPaperSkipped} " +
                $"tools(save={liveTurnSaveNoteCalled},done={liveTurnMarkCompletedCalled})");
            MmLog.Log(
                LogChannel.Turn,
                $"[LiveDialog] user: {(string.IsNullOrEmpty(userText) ? "(empty)" : TruncateForAdmin(userText, 240))}");
            MmLog.Log(
                LogChannel.Turn,
                $"[LiveDialog] tutor: {(string.IsNullOrEmpty(speech) ? "(empty)" : TruncateForAdmin(speech, 240))}");

            bool saveNoteFallback = false;

            if (!liveTurnSaveNoteCalled && !string.IsNullOrEmpty(speech))
            {
                saveNoteFallback = true;
                ApplyLiveSaveNote(speech, string.Empty, string.Empty);
            }

            if (!string.IsNullOrEmpty(userText))
            {
                chatHistory.Add(new ChatMessage("user", userText, hasAudio: true));
                TrimLocalHistory();
            }

            if (!string.IsNullOrEmpty(speech) && !liveTurnMarkCompletedCalled)
            {
                var response = new GeminiTutorResponse(
                    speech,
                    AvatarEmotions.Teaching,
                    confirmedProblemSummary,
                    speech,
                    currentConcept);
                PublishBridgeTutorTurn(response, AvatarEmotions.Teaching);
                chatHistory.Add(new ChatMessage("model", BuildModelHistoryText(response)));
                TrimLocalHistory();
            }

            var diag = new LiveTurnDiagnostics
            {
                Provider = activeLiveProvider == LiveRealtimeProvider.OpenAI ? "OpenAI" : "Gemini",
                Model = ActiveLiveModelName(),
                PromptName = appliedPromptName,
                UnitCardId = appliedUnitCardId,
                SttSource = liveTurnSttSource,
                TtsPath = liveUseSendTtsStack ? "cloud-tts-wav" : "realtime-pcm",
                UserText = userText,
                TutorSpeech = speech,
                StudentState = liveTurnAttentionState,
                FaceSnapSent = liveTurnFaceSnapSent,
                FaceSnapReason = liveTurnFaceSnapReason,
                FaceSnapSessionCount = liveFaceSnapshotsThisSession,
                PaperSent = liveTurnPaperSent,
                PaperSkipped = liveTurnPaperSkipped,
                PaperVerdict = liveTurnPaperVerdict,
                PaperReason = liveTurnPaperReason,
                PaperSsim = liveTurnPaperSsim,
                SaveNoteTool = liveTurnSaveNoteCalled,
                SetEmotionTool = liveTurnSetEmotionCalled,
                MarkCompletedTool = liveTurnMarkCompletedCalled,
                SaveNoteFallback = saveNoteFallback,
                HistorySeeded = liveHistorySeeded,
                HistoryTurns = chatHistory.Count,
                SpeakMs = speakMs,
                InputToDoneMs = inputToDoneMs,
                AudioChunks = liveAudioChunksThisTurn
            };
            diag.LogLiveTurnSummary();
            pendingLiveTurn = diag;

            bool deferWebIdleForPcm = !liveUseSendTtsStack
                && liveAudioChunksThisTurn > 0
                && !string.IsNullOrWhiteSpace(speech);

            if (deferWebIdleForPcm)
            {
                TryPublishLivePcmVisemes(
                    durationSec: speakMs > 0f ? speakMs / 1000f : 0f,
                    force: true);
            }

            bool turnFullyHandled = !string.IsNullOrWhiteSpace(speech)
                || liveTurnMarkCompletedCalled;
            if (turnFullyHandled)
            {
                livePendingBridgeUserText = string.Empty;
            }

            ResetLiveTranscripts();
            ResetLiveTimingTurn();
            ResetLiveTurnTracking();

            if (liveUseSendTtsStack && !string.IsNullOrWhiteSpace(speech) && AudioOutput != null)
            {
                liveWaitingForCloudTts = true;
                waitingForSpeechEnd = true;
                SetLiveInputAudioGated(true, "cloud_tts");
                PublishBridgePhase("speaking");
                TrySpeak(speech);
                yield break;
            }

            if (deferWebIdleForPcm)
            {
                liveAwaitingWebPlaybackEnd = true;
                MmLog.Log(LogChannel.Turn, "[LiveTiming] defer bridge idle — web PCM playback in progress");
            }
            else
            {
                liveAwaitingWebPlaybackEnd = false;
                SetLiveInputAudioGated(false, "turn_complete_no_pcm");
                PublishBridgePhase("idle");
                AvatarFeedback?.EnterIdle();
            }
        }

        private static string Pcm16MonoToWavBase64(byte[] pcm16, int sampleRate)
        {
            if (pcm16 == null || pcm16.Length < 2)
            {
                return string.Empty;
            }

            int sampleCount = pcm16.Length / 2;
            int channels = 1;
            int byteRate = sampleRate * channels * 2;
            int blockAlign = channels * 2;
            int subChunk2Size = pcm16.Length;
            byte[] wav = new byte[44 + subChunk2Size];
            wav[0] = (byte)'R';
            wav[1] = (byte)'I';
            wav[2] = (byte)'F';
            wav[3] = (byte)'F';
            System.BitConverter.GetBytes(36 + subChunk2Size).CopyTo(wav, 4);
            wav[8] = (byte)'W';
            wav[9] = (byte)'A';
            wav[10] = (byte)'V';
            wav[11] = (byte)'E';
            wav[12] = (byte)'f';
            wav[13] = (byte)'m';
            wav[14] = (byte)'t';
            wav[15] = (byte)' ';
            System.BitConverter.GetBytes(16).CopyTo(wav, 16);
            System.BitConverter.GetBytes((short)1).CopyTo(wav, 20);
            System.BitConverter.GetBytes((short)channels).CopyTo(wav, 22);
            System.BitConverter.GetBytes(sampleRate).CopyTo(wav, 24);
            System.BitConverter.GetBytes(byteRate).CopyTo(wav, 28);
            System.BitConverter.GetBytes((short)blockAlign).CopyTo(wav, 32);
            System.BitConverter.GetBytes((short)16).CopyTo(wav, 34);
            wav[36] = (byte)'d';
            wav[37] = (byte)'a';
            wav[38] = (byte)'t';
            wav[39] = (byte)'a';
            System.BitConverter.GetBytes(subChunk2Size).CopyTo(wav, 40);
            System.Buffer.BlockCopy(pcm16, 0, wav, 44, subChunk2Size);
            return System.Convert.ToBase64String(wav);
        }

        private void HandleLiveToolCalls(GeminiLiveToolCall[] calls)
        {
            if (calls == null || calls.Length == 0 || !IsLiveReady())
            {
                return;
            }

            var results = new GeminiLiveToolResult[calls.Length];
            for (int i = 0; i < calls.Length; i++)
            {
                GeminiLiveToolCall call = calls[i] ?? new GeminiLiveToolCall();
                TrackLiveToolCall(call.Name);
                string responseJson = ExecuteLiveTool(call);
                results[i] = new GeminiLiveToolResult
                {
                    Id = call.Id ?? string.Empty,
                    Name = call.Name ?? string.Empty,
                    ResponseJson = responseJson
                };
                MmLog.Log(
                    LogChannel.Ai,
                    $"[ConversationManager] Live tool {call.Name} id={call.Id} → {responseJson}");
            }

            if (activeLiveProvider == LiveRealtimeProvider.OpenAI)
            {
                openAiRealtimeManager.SendToolResponses(results);
            }
            else
            {
                geminiLiveManager.SendToolResponses(results);
            }
        }

        private void TrackLiveToolCall(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return;
            }

            string n = name.Trim();
            if (string.Equals(n, "saveNote", System.StringComparison.OrdinalIgnoreCase))
            {
                liveTurnSaveNoteCalled = true;
            }
            else if (string.Equals(n, "markCompleted", System.StringComparison.OrdinalIgnoreCase))
            {
                liveTurnMarkCompletedCalled = true;
            }
            else if (string.Equals(n, "setEmotion", System.StringComparison.OrdinalIgnoreCase))
            {
                liveTurnSetEmotionCalled = true;
            }
        }

        private string ExecuteLiveTool(GeminiLiveToolCall call)
        {
            if (call == null || string.IsNullOrWhiteSpace(call.Name))
            {
                return "{\"ok\":false,\"error\":\"empty tool\"}";
            }

            string name = call.Name.Trim();
            if (string.Equals(name, "saveNote", System.StringComparison.OrdinalIgnoreCase))
            {
                GeminiLiveJson.TryGetArgString(call.ArgsJson, "note", out string note);
                GeminiLiveJson.TryGetArgString(call.ArgsJson, "summary", out string summary);
                GeminiLiveJson.TryGetArgString(call.ArgsJson, "concept", out string concept);
                ApplyLiveSaveNote(note, summary, concept);
                return "{\"ok\":true}";
            }

            if (string.Equals(name, "setEmotion", System.StringComparison.OrdinalIgnoreCase))
            {
                GeminiLiveJson.TryGetArgString(call.ArgsJson, "emotion", out string emotion);
                ApplyLiveEmotion(emotion);
                return "{\"ok\":true}";
            }

            if (string.Equals(name, "markCompleted", System.StringComparison.OrdinalIgnoreCase))
            {
                GeminiLiveJson.TryGetArgString(call.ArgsJson, "finalAnswer", out string finalAnswer);
                ApplyLiveCompleted(finalAnswer);
                return "{\"ok\":true}";
            }

            return "{\"ok\":false,\"error\":\"unknown tool\"}";
        }

        private void ApplyLiveSaveNote(string note, string summary, string concept)
        {
            tutoringSessionActive = true;
            if (!string.IsNullOrWhiteSpace(summary))
            {
                confirmedProblemSummary = summary.Trim();
            }

            if (!string.IsNullOrWhiteSpace(concept))
            {
                currentConcept = concept.Trim();
            }

            EnsureActiveStudyNote();
            if (activeStudyNote == null)
            {
                return;
            }

            if (activeStudyNote.turns == null)
            {
                activeStudyNote.turns = new List<StudyNoteTurn>();
            }

            string userText = liveInputTranscript.Trim();
            if (!string.IsNullOrEmpty(userText))
            {
                activeStudyNote.turns.Add(new StudyNoteTurn
                {
                    role = "user",
                    user = userText,
                    at = StudyNoteStore.NowIso()
                });
            }

            string noteText = (note ?? string.Empty).Trim();
            string speech = liveOutputTranscript.Trim();
            activeStudyNote.turns.Add(new StudyNoteTurn
            {
                role = "model",
                note = noteText,
                speech = speech,
                summary = confirmedProblemSummary ?? string.Empty,
                at = StudyNoteStore.NowIso()
            });

            if (!string.IsNullOrEmpty(noteText))
            {
                activeStudyNote.lastNote = noteText;
            }

            if (!string.IsNullOrWhiteSpace(confirmedProblemSummary))
            {
                activeStudyNote.problemSummary = confirmedProblemSummary;
            }

            if (!string.IsNullOrWhiteSpace(currentConcept))
            {
                activeStudyNote.concept = currentConcept;
            }

            GetStudyNoteStore().SaveNote(activeStudyNote);
            BridgeServer.Instance?.BroadcastNotesChanged();
            PublishLiveProblemSummaryToBridge();
        }

        private void ApplyLiveEmotion(string emotion)
        {
            string normalized = string.IsNullOrWhiteSpace(emotion)
                ? AvatarEmotions.Teaching
                : emotion.Trim().ToLowerInvariant();
            switch (normalized)
            {
                case AvatarEmotions.Idle:
                case AvatarEmotions.Thinking:
                case AvatarEmotions.Teaching:
                case AvatarEmotions.Happy:
                case AvatarEmotions.Concerned:
                case AvatarEmotions.Angry:
                    break;
                default:
                    normalized = AvatarEmotions.Teaching;
                    break;
            }

            AvatarFeedback?.PlayEmotion(normalized);
            var response = new GeminiTutorResponse(
                string.Empty,
                normalized,
                confirmedProblemSummary,
                string.Empty,
                currentConcept);
            PublishBridgeTutorTurn(response, normalized);
        }

        private void ApplyLiveCompleted(string finalAnswer)
        {
            tutoringSessionActive = true;
            EnsureActiveStudyNote();
            if (activeStudyNote != null && !string.IsNullOrWhiteSpace(finalAnswer))
            {
                activeStudyNote.finalAnswer = finalAnswer.Trim();
            }

            CompleteActiveStudyNote();
            sessionCompletedAwaitingReset = true;
            uiManager?.ShowSessionCompleteBanner();
            uiManager?.ShowStatus("정답을 맞혔어요! 「다음 문제로」를 눌러 새 문제를 시작하세요.");

            string speech = liveOutputTranscript.Trim();
            var response = new GeminiTutorResponse(
                speech,
                AvatarEmotions.Happy,
                confirmedProblemSummary,
                speech,
                currentConcept,
                activeStudyNote != null ? activeStudyNote.lastNote : string.Empty,
                string.Empty,
                completed: true);
            AvatarFeedback?.PlayEmotion(AvatarEmotions.Happy);
            PublishBridgeTutorTurn(response, AvatarEmotions.Happy);
        }

        private void PublishLiveInputIfNeeded()
        {
            if (liveInputPublished)
            {
                return;
            }

            string text = liveInputTranscript.Trim();
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            liveInputPublished = true;
            liveUserHasSpoken = true;
            MmLog.Log(
                LogChannel.Turn,
                $"[LiveDialog] student.turn → Bridge stt={liveTurnSttSource}: {TruncateForAdmin(text, 200)}");
            uiManager?.AppendUserMessage(text, fromSpeechToText: true);
            PublishBridgeStudentTurn(text, fromStt: true);
        }

        private void ResetLiveTurnTracking()
        {
            ResetLiveToolTracking();
            liveTurnPaperSent = false;
            liveTurnPaperSkipped = false;
            liveTurnPaperVerdict = string.Empty;
            liveTurnPaperReason = string.Empty;
            liveTurnPaperSsim = -1f;
            liveTurnSttSource = "realtime";
            liveTurnAttentionState = string.Empty;
            liveTurnFaceSnapSent = false;
            liveTurnFaceSnapReason = string.Empty;
            liveInputPcmBuffer.Clear();
        }

        private void ResetLiveFaceSnapshotSession()
        {
            liveFaceSnapshotsThisSession = 0;
            lastLiveFaceSnapshotTime = -999f;
        }

        private bool TrySendLiveFaceSnapshot(string reason, bool requestResponse = false)
        {
            string trigger = string.IsNullOrWhiteSpace(reason) ? "unknown" : reason.Trim();

            if (!LiveFaceSnapAllowed(trigger))
            {
                LogLiveFaceSnapSkip(trigger, "awaiting_user_speech");
                return false;
            }

            if (!liveSendFaceSnapshots)
            {
                LogLiveFaceSnapSkip(trigger, "disabled");
                return false;
            }

            if (!liveSessionWanted && !IsLiveReady())
            {
                LogLiveFaceSnapSkip(trigger, "not_live");
                return false;
            }

            if (!IsLiveReady())
            {
                LogLiveFaceSnapSkip(trigger, "wss_not_ready");
                return false;
            }

            if (liveFaceSnapshotsThisSession >= liveFaceSnapshotMaxPerSession)
            {
                LogLiveFaceSnapSkip(trigger, "max_reached");
                return false;
            }

            float sinceLast = Time.realtimeSinceStartup - lastLiveFaceSnapshotTime;
            if (lastLiveFaceSnapshotTime > 0f && sinceLast < liveFaceSnapshotCooldownSeconds)
            {
                LogLiveFaceSnapSkip(trigger, "cooldown", sinceLast);
                return false;
            }

            if (dualCameraManager == null ||
                !dualCameraManager.TryCaptureFaceJpegBase64(
                    out string jpeg,
                    liveFaceSnapshotMaxEdge,
                    liveFaceSnapshotJpgQuality))
            {
                LogLiveFaceSnapSkip(trigger, "no_face_frame");
                return false;
            }

            ResolveAttentionForSend(
                out string studentState,
                out float attentionConfidence,
                out _);
            if (string.IsNullOrEmpty(studentState) && faceSignalAnalyzer != null && faceSignalAnalyzer.IsReady)
            {
                studentState = faceSignalAnalyzer.CurrentSignal ?? string.Empty;
                attentionConfidence = faceSignalAnalyzer.Confidence;
            }

            liveTurnAttentionState = studentState ?? string.Empty;
            string hint = TutorPromptCatalog.BuildLiveFaceSnapshotHint(trigger, studentState, attentionConfidence);

            if (activeLiveProvider == LiveRealtimeProvider.OpenAI)
            {
                openAiRealtimeManager?.SendFaceImage(jpeg, hint, requestResponse);
            }
            else
            {
                geminiLiveManager?.SendFaceImage(jpeg, hint, requestResponse);
            }

            liveFaceSnapshotsThisSession++;
            lastLiveFaceSnapshotTime = Time.realtimeSinceStartup;
            liveTurnFaceSnapSent = true;
            liveTurnFaceSnapReason = trigger;

            MmLog.Log(
                LogChannel.Face,
                "[LiveFaceSnap] SENT " +
                $"reason={trigger} signal={OrDash(studentState)} conf={attentionConfidence:F2} " +
                $"count={liveFaceSnapshotsThisSession}/{liveFaceSnapshotMaxPerSession} " +
                $"jpegChars={jpeg.Length} edge≤{liveFaceSnapshotMaxEdge} q={liveFaceSnapshotJpgQuality} " +
                $"provider={activeLiveProvider} respond={requestResponse}");
            return true;
        }

        private void LogLiveFaceSnapSkip(string trigger, string because, float sinceLastSec = -1f)
        {
            string cooldownLeft = sinceLastSec >= 0f
                ? $" cooldownLeft={(liveFaceSnapshotCooldownSeconds - sinceLastSec):F1}s"
                : string.Empty;
            MmLog.Log(
                LogChannel.Face,
                "[LiveFaceSnap] SKIP " +
                $"reason={trigger} because={because} " +
                $"count={liveFaceSnapshotsThisSession}/{liveFaceSnapshotMaxPerSession}{cooldownLeft}");
        }

        private static string OrDash(string value) =>
            string.IsNullOrEmpty(value) ? "-" : value;

        private void ResetLiveToolTracking()
        {
            liveTurnSaveNoteCalled = false;
            liveTurnMarkCompletedCalled = false;
            liveTurnSetEmotionCalled = false;
        }

        private void ResetLiveTranscripts()
        {
            liveInputTranscript = string.Empty;
            liveOutputTranscript = string.Empty;
            liveInputPublished = false;
        }

        private void ResetLiveUserTextTracking()
        {
            livePendingBridgeUserText = string.Empty;
            ResetLiveTranscripts();
        }

        private void ResetLiveTimingTurn()
        {
            liveInputStartedAt = -1f;
            liveTurnFirstAudioAt = -1f;
            liveAudioChunksThisTurn = 0;
            livePcmVisemeSpeechSnapshot = string.Empty;
            livePcmVisemeLastSentAt = -1f;
        }

        private static string AppendLiveTranscript(string current, string piece)
        {
            if (string.IsNullOrEmpty(piece))
            {
                return current ?? string.Empty;
            }

            if (string.IsNullOrEmpty(current))
            {
                return piece;
            }

            if (piece.StartsWith(current, System.StringComparison.Ordinal))
            {
                return piece;
            }

            if (current.EndsWith(piece, System.StringComparison.Ordinal))
            {
                return current;
            }

            return current + piece;
        }

        private void PublishBridgeLiveState(bool active, string error = null, bool resumeBlocked = false)
        {
            BridgeServer bridge = BridgeServer.Instance;
            if (bridge == null || !bridge.IsListening)
            {
                return;
            }

            string model = ActiveLiveModelName();
            string provider = activeLiveProvider == LiveRealtimeProvider.OpenAI ? "openai" : "gemini";
            bridge.BroadcastLiveState(
                active,
                error,
                model,
                provider,
                resumeBlocked: resumeBlocked || liveResumeBlocked,
                historyTurns: chatHistory.Count,
                sttSource: liveTurnSttSource,
                useSendTtsStack: liveUseSendTtsStack);
        }

        private void SetState(ConversationState newState)
        {
            currentState = newState;
        }

        private static void PublishBridgePhase(string phase)
        {
            BridgeServer bridge = BridgeServer.Instance;
            if (bridge == null || !bridge.IsListening)
            {
                return;
            }

            bridge.BroadcastStatusPhase(phase);
        }

        private void BroadcastLiveWebAudioInterrupt()
        {
            BridgeServer bridge = BridgeServer.Instance;
            if (bridge != null && bridge.IsListening)
            {
                bridge.BroadcastTutorAudio(string.Empty, "audio/pcm;rate=24000", null, interrupt: true);
            }
        }

        private void SetLiveInputAudioGated(bool gated, string reason)
        {
            if (liveInputAudioGated == gated)
            {
                openAiRealtimeManager?.SetInputAudioGated(gated);
                geminiLiveManager?.SetInputAudioGated(gated);
                return;
            }

            liveInputAudioGated = gated;
            openAiRealtimeManager?.SetInputAudioGated(gated);
            geminiLiveManager?.SetInputAudioGated(gated);
            MmLog.Log(
                LogChannel.Turn,
                $"[LiveHalfDuplex] input gate={(gated ? "closed" : "open")} reason={reason}");
        }

        private static void PublishBridgeTutorTurn(GeminiTutorResponse response, string emotion)
        {
            BridgeServer bridge = BridgeServer.Instance;
            if (bridge == null || !bridge.IsListening || response == null)
            {
                return;
            }

            bridge.BroadcastTutorTurn(
                response.GetSpeechText(),
                emotion,
                response.GetNoteText(),
                response.Completed,
                response.ProblemSummary,
                response.Concept);
        }

        private void PublishBridgeStudentTurn(string text, bool fromStt)
        {
            if (suppressBridgeStudentEcho && !fromStt)
            {
                suppressBridgeStudentEcho = false;
                return;
            }

            if (fromStt)
            {
                suppressBridgeStudentEcho = false;
            }

            BridgeServer bridge = BridgeServer.Instance;
            if (bridge == null || !bridge.IsListening)
            {
                return;
            }

            bridge.BroadcastStudentTurn(text, fromStt);
        }

        private static void PublishBridgeRecordState(
            bool recording,
            bool ready = false,
            float duration = 0f,
            string error = null)
        {
            BridgeServer bridge = BridgeServer.Instance;
            if (bridge == null || !bridge.IsListening)
            {
                return;
            }

            bridge.BroadcastSessionRecordState(recording, ready, duration, error);
        }

        private void PublishBridgeSessionState(bool ok = true, string error = null, string noteId = null)
        {
            BridgeServer bridge = BridgeServer.Instance;
            if (bridge == null || !bridge.IsListening)
            {
                return;
            }

            var turns = new List<BridgeChatTurnDto>();
            if (ok && activeStudyNote?.turns != null)
            {
                for (int i = 0; i < activeStudyNote.turns.Count; i++)
                {
                    StudyNoteTurn turn = activeStudyNote.turns[i];
                    if (turn == null)
                    {
                        continue;
                    }

                    string role = (turn.role ?? string.Empty).Trim().ToLowerInvariant();
                    string text;
                    if (role == "user")
                    {
                        text = (turn.user ?? string.Empty).Trim();
                    }
                    else
                    {
                        role = "ai";
                        text = !string.IsNullOrWhiteSpace(turn.speech) ? turn.speech.Trim() : (turn.note ?? string.Empty).Trim();
                    }

                    if (string.IsNullOrEmpty(text))
                    {
                        continue;
                    }

                    turns.Add(new BridgeChatTurnDto { role = role, text = text });
                }
            }

            bridge.BroadcastSessionState(new BridgeSessionStatePayload
            {
                ok = ok,
                error = error ?? string.Empty,
                noteId = !string.IsNullOrWhiteSpace(noteId)
                    ? noteId
                    : (activeStudyNote?.id ?? string.Empty),
                problemSummary = confirmedProblemSummary ?? string.Empty,
                concept = currentConcept ?? string.Empty,
                unitTitle = !string.IsNullOrWhiteSpace(currentConcept)
                    ? currentConcept
                    : (appliedUnitCardTitle ?? string.Empty),
                status = activeStudyNote?.status ?? string.Empty,
                turns = turns.ToArray()
            });
        }


        private StudyNoteStore GetStudyNoteStore()
        {
            if (studyNoteStore == null)
            {
                studyNoteStore = new StudyNoteStore();
            }

            return studyNoteStore;
        }

        private void HandleSessionEndRequested()
        {
            try
            {
                CompleteActiveStudyNote();
                uiManager.ShowStudyNotes(GetStudyNoteStore().ListNotes(), activeStudyNote?.id);
            }
            catch (System.Exception ex)
            {
                MmLog.Warn(LogChannel.System, $"[ConversationManager] Session end save failed: {ex.Message}");
                uiManager.ShowStudyNotes(GetStudyNoteStore().ListNotes(), null);
            }

            uiManager.HideSessionCompleteBanner();
            uiManager.ClearChatBubbles();
            uiManager.ClearProblemHeadline();
            uiManager.ShowStatus("학습 세션을 저장했어요. 학습노트에서 확인할 수 있어요.");
            sessionCompletedAwaitingReset = false;
            ResetTutoringSessionFields(keepHistory: false);
        }

        private void HandleNextProblemRequested()
        {
            try
            {
                CompleteActiveStudyNote();
            }
            catch (System.Exception ex)
            {
                MmLog.Warn(LogChannel.System, $"[ConversationManager] Next-problem save failed: {ex.Message}");
            }

            uiManager.HideSessionCompleteBanner();
            uiManager.ClearChatBubbles();
            uiManager.ClearProblemHeadline();
            uiManager.ClearInput();
            paperChangeDetector?.Reset();
            sessionCompletedAwaitingReset = false;
            if (liveSessionWanted || IsLiveReady())
            {
                RequestLiveStopFromBridge();
            }

            ResetTutoringSessionFields(keepHistory: false);
            uiManager.ShowStatus("새 문제를 종이에 비추고 Send를 눌러 주세요.");
            PublishBridgeSessionState();
            MmLog.Log(LogChannel.System, "[ConversationManager] Session reset for next problem (completed signal).");
        }

        private void ResetSessionAfterCompletedForNextSend()
        {
            if (!sessionCompletedAwaitingReset)
            {
                return;
            }

            try
            {
                CompleteActiveStudyNote();
            }
            catch (System.Exception ex)
            {
                MmLog.Warn(LogChannel.System, $"[ConversationManager] Auto-reset after complete failed: {ex.Message}");
            }

            sessionCompletedAwaitingReset = false;
            uiManager.HideSessionCompleteBanner();
            paperChangeDetector?.Reset();
            ResetTutoringSessionFields(keepHistory: false);
            MmLog.Log(
                LogChannel.System,
                "[ConversationManager] Session auto-reset after completed (next SEND is a new problem).");
        }

        private static bool IsDefaultSendPlaceholder(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return true;
            }

            string trimmed = text.Trim();
            return trimmed == DefaultProblemSendText ||
                   trimmed == DefaultStepSendText ||
                   trimmed == "이 문제를 확인해 주세요." ||
                   trimmed == "풀이 과정 사진을 확인해 주세요." ||
                   trimmed == "이어서 질문합니다.";
        }

        private void HandleStudyNotesOpenRequested()
        {
            try
            {
                if (activeStudyNote != null)
                {
                    GetStudyNoteStore().SaveNote(activeStudyNote);
                }

                uiManager.ShowStudyNotes(GetStudyNoteStore().ListNotes(), activeStudyNote?.id);
            }
            catch (System.Exception ex)
            {
                MmLog.Warn(LogChannel.System, $"[ConversationManager] Open study notes failed: {ex.Message}");
                uiManager.ShowStatus("학습노트를 열지 못했어요. 다시 시도해 주세요.");
            }
        }

        private void HandleStudyNoteReplayRequested(string noteId)
        {
            RestoreSessionFromNote(noteId);
        }

        private void RestoreSessionFromNote(string noteId)
        {
            if (string.IsNullOrWhiteSpace(noteId))
            {
                PublishBridgeSessionState(ok: false, error: "empty id");
                uiManager.ShowStatus("다시 풀 학습노트를 찾지 못했어요.");
                return;
            }

            StudyNoteRecord note = GetStudyNoteStore().LoadNote(noteId.Trim());
            if (note == null)
            {
                PublishBridgeSessionState(ok: false, error: "not_found", noteId: noteId);
                uiManager.ShowStatus("학습노트를 불러오지 못했어요.");
                MmLog.Warn(LogChannel.System, $"[ConversationManager] Resume failed id={noteId}");
                return;
            }

            ResetTutoringSessionFields(keepHistory: false);
            paperChangeDetector?.Reset();

            activeStudyNote = note;
            if (activeStudyNote.turns == null)
            {
                activeStudyNote.turns = new List<StudyNoteTurn>();
            }

            confirmedProblemSummary = note.problemSummary ?? string.Empty;
            currentConcept = note.concept ?? string.Empty;
            currentStep = string.Empty;
            tutoringSessionActive = true;
            includeFullHistoryOnSend = true;

            if (string.Equals(activeStudyNote.status, "completed", System.StringComparison.OrdinalIgnoreCase))
            {
                activeStudyNote.status = "in_progress";
            }

            uiManager.ClearChatBubbles();
            uiManager.HideSessionCompleteBanner();
            if (!string.IsNullOrWhiteSpace(confirmedProblemSummary))
            {
                uiManager.SetProblemHeadline(confirmedProblemSummary, currentConcept);
            }
            else
            {
                uiManager.ClearProblemHeadline();
            }

            for (int i = 0; i < activeStudyNote.turns.Count; i++)
            {
                StudyNoteTurn turn = activeStudyNote.turns[i];
                if (turn == null)
                {
                    continue;
                }

                string role = (turn.role ?? string.Empty).Trim().ToLowerInvariant();
                if (role == "user")
                {
                    string userText = (turn.user ?? string.Empty).Trim();
                    if (string.IsNullOrEmpty(userText))
                    {
                        continue;
                    }

                    chatHistory.Add(new ChatMessage("user", userText));
                    uiManager.AppendUserMessage(userText, fromSpeechToText: false);
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(turn.summary))
                {
                    currentStep = turn.summary;
                    if (string.IsNullOrWhiteSpace(confirmedProblemSummary))
                    {
                        confirmedProblemSummary = turn.summary;
                    }
                }

                string speech = (turn.speech ?? string.Empty).Trim();
                string noteText = (turn.note ?? string.Empty).Trim();
                string display = !string.IsNullOrEmpty(speech) ? speech : noteText;
                if (!string.IsNullOrEmpty(display))
                {
                    uiManager.ShowTeacherNote(noteText, display);
                }

                var restored = new GeminiTutorResponse(
                    display,
                    AvatarEmotions.Teaching,
                    turn.summary ?? string.Empty,
                    speech,
                    currentConcept,
                    noteText);
                chatHistory.Add(new ChatMessage("model", BuildModelHistoryText(restored)));
            }

            uiManager.ShowStatus("이전 대화를 이어서 풀어요. 질문하거나 답을 보내 주세요.");
            SetState(ConversationState.Ready);
            pendingLiveHistorySeed = BuildCompactHistoryForApi();
            liveHistorySeeded = false;
            PublishBridgeSessionState();
            MmLog.Log(
                LogChannel.System,
                $"[ConversationManager] Resumed note={note.id} turns={note.turns.Count} history={chatHistory.Count} liveSeed={pendingLiveHistorySeed.Count}");
        }

        private void EnsureActiveStudyNote()
        {
            StudyNoteStore store = GetStudyNoteStore();

            if (activeStudyNote != null)
            {
                activeStudyNote.problemSummary = confirmedProblemSummary ?? string.Empty;
                activeStudyNote.promptName = appliedPromptName;
                activeStudyNote.unitCardId = appliedUnitCardId;
                if (!string.IsNullOrWhiteSpace(currentConcept))
                {
                    activeStudyNote.concept = currentConcept;
                }

                if (activeStudyNote.turns == null)
                {
                    activeStudyNote.turns = new List<StudyNoteTurn>();
                }

                store.SaveNote(activeStudyNote);
                return;
            }

            activeStudyNote = StudyNoteStore.CreateNew(
                confirmedProblemSummary ?? string.Empty,
                currentConcept ?? string.Empty,
                appliedPromptName,
                appliedUnitCardId);
            if (activeStudyNote.turns == null)
            {
                activeStudyNote.turns = new List<StudyNoteTurn>();
            }

            store.SaveNote(activeStudyNote);
            MmLog.Log(
                LogChannel.System,
                $"[ConversationManager] Study note started id={activeStudyNote.id} " +
                $"{TutorPromptCatalog.FormatMetaLine(appliedPromptName, appliedUnitCardId)}");
        }

        private void AppendStudyNoteTurn(GeminiTutorResponse response)
        {
            if (response == null)
            {
                return;
            }

            if (!tutoringSessionActive && activeStudyNote == null)
            {
                return;
            }

            if (activeStudyNote == null)
            {
                EnsureActiveStudyNote();
            }

            if (activeStudyNote == null)
            {
                return;
            }

            if (activeStudyNote.turns == null)
            {
                activeStudyNote.turns = new List<StudyNoteTurn>();
            }

            if (!string.IsNullOrWhiteSpace(confirmedProblemSummary))
            {
                activeStudyNote.problemSummary = confirmedProblemSummary;
            }

            if (!string.IsNullOrWhiteSpace(currentConcept))
            {
                activeStudyNote.concept = currentConcept;
            }

            string userText = pendingUserDisplayText;
            if (pendingUserHadAudio && !string.IsNullOrWhiteSpace(pendingSttTranscript))
            {
                userText = pendingSttTranscript;
            }
            else if (string.IsNullOrWhiteSpace(userText) && !string.IsNullOrWhiteSpace(response.UserTranscript))
            {
                userText = response.UserTranscript;
            }

            if (IsDefaultSendPlaceholder(userText) && !string.IsNullOrWhiteSpace(pendingSttTranscript))
            {
                userText = pendingSttTranscript;
            }

            // AutoAccept가 pendingImageAccept를 먼저 지우므로, 실제 전송 여부는 pendingTurn을 본다.
            bool paperSent = pendingTurn != null && pendingTurn.IncludeImage;

            if (!string.IsNullOrWhiteSpace(userText))
            {
                activeStudyNote.turns.Add(new StudyNoteTurn
                {
                    role = "user",
                    user = userText.Trim(),
                    paperIncluded = paperSent,
                    at = StudyNoteStore.NowIso()
                });
            }

            string note = response.GetNoteText();
            string speech = response.GetSpeechText();
            activeStudyNote.turns.Add(new StudyNoteTurn
            {
                role = "model",
                note = note ?? string.Empty,
                speech = speech ?? string.Empty,
                summary = response.ProblemSummary ?? string.Empty,
                paperIncluded = paperSent,
                at = StudyNoteStore.NowIso()
            });

            if (!string.IsNullOrWhiteSpace(note))
            {
                activeStudyNote.lastNote = note;
            }

            GetStudyNoteStore().SaveNote(activeStudyNote);
        }

        private void CompleteActiveStudyNote()
        {
            if (activeStudyNote == null)
            {
                if (!string.IsNullOrWhiteSpace(confirmedProblemSummary))
                {
                    EnsureActiveStudyNote();
                }
                else
                {
                    return;
                }
            }

            if (activeStudyNote == null)
            {
                return;
            }

            activeStudyNote.status = "completed";
            if (!string.IsNullOrWhiteSpace(confirmedProblemSummary))
            {
                activeStudyNote.problemSummary = confirmedProblemSummary;
            }

            if (!string.IsNullOrWhiteSpace(currentConcept))
            {
                activeStudyNote.concept = currentConcept;
            }

            GetStudyNoteStore().SaveNote(activeStudyNote);
            MmLog.Log(LogChannel.System, $"[ConversationManager] Study note completed id={activeStudyNote.id}");
            BridgeServer.Instance?.BroadcastNotesChanged();
        }

        private void ResetTutoringSessionFields(bool keepHistory)
        {
            tutoringSessionActive = false;
            pendingImageAccept = false;
            pendingImageWasStep = false;
            confirmedProblemSummary = string.Empty;
            currentConcept = string.Empty;
            currentStep = string.Empty;
            activeStudyNote = null;
            includeFullHistoryOnSend = false;
            pendingLiveHistorySeed = null;
            liveHistorySeeded = false;
            liveResumeBlocked = false;
            liveResumeBlockReason = string.Empty;
            if (!keepHistory)
            {
                chatHistory.Clear();
            }
        }

        private void ApplyPedagogyToTutors()
        {
            appliedPromptName = string.IsNullOrWhiteSpace(promptName)
                ? TutorPromptCatalog.SocraticAbV1Name
                : promptName.Trim();

            string cardBody;
            if (!string.IsNullOrWhiteSpace(unitCardOverride))
            {
                cardBody = unitCardOverride.Trim();
                appliedUnitCardId = string.IsNullOrWhiteSpace(unitCardId)
                    ? "custom"
                    : unitCardId.Trim();
            }
            else
            {
                appliedUnitCardId = string.IsNullOrWhiteSpace(unitCardId)
                    ? TutorPromptCatalog.CardAutoId
                    : unitCardId.Trim();
                cardBody = TutorPromptCatalog.ResolveUnitCardBody(appliedUnitCardId);
            }

            appliedUnitCardTitle = TutorPromptCatalog.ResolveUnitCardTitle(appliedUnitCardId);
            if (string.Equals(appliedUnitCardId, "custom", System.StringComparison.OrdinalIgnoreCase) &&
                string.IsNullOrEmpty(appliedUnitCardTitle))
            {
                appliedUnitCardTitle = "custom unit card";
            }

            string basePrompt = TutorPromptCatalog.BuiltinPromptForName(appliedPromptName);
            string merged = TutorPromptCatalog.MergeSystemPrompt(basePrompt, cardBody);

            openAiTutorClient?.SetSystemPrompt(merged);
            geminiManager?.SetSystemPrompt(merged);

            MmLog.Log(
                LogChannel.Ai,
                $"[ConversationManager] Pedagogy applied: " +
                $"{TutorPromptCatalog.FormatMetaLine(appliedPromptName, appliedUnitCardId)} " +
                $"(mergedChars={merged.Length})");
        }

        private string ResolveLiveSpokenPrompt()
        {
            string cardBody;
            if (!string.IsNullOrWhiteSpace(unitCardOverride))
            {
                cardBody = unitCardOverride.Trim();
            }
            else
            {
                cardBody = TutorPromptCatalog.ResolveUnitCardBody(appliedUnitCardId);
            }

            return TutorPromptCatalog.BuildLiveSystemPrompt(appliedPromptName, cardBody);
        }

        private void RefreshPedagogyUi()
        {
            if (uiManager == null)
            {
                return;
            }

            uiManager.SetPedagogyMeta(appliedPromptName, appliedUnitCardId, appliedUnitCardTitle);
        }

        private void ResolveTutorLlm()
        {
            if (geminiManager == null)
            {
                geminiManager = GetComponent<GeminiManager>();
            }

            if (tutorProvider == TutorLlmProvider.OpenAI)
            {
                if (openAiTutorClient == null)
                {
                    openAiTutorClient = GetComponent<OpenAiTutorClient>();
                }

                if (openAiTutorClient == null)
                {
                    openAiTutorClient = gameObject.AddComponent<OpenAiTutorClient>();
                    MmLog.Log(LogChannel.Ai, "[ConversationManager] OpenAiTutorClient added at runtime.");
                }

                activeTutor = openAiTutorClient;
                string sttNote = useGeminiSttWithOpenAi && geminiManager != null
                    ? " + Gemini STT"
                    : string.Empty;
                MmLog.Log(
                    LogChannel.Ai,
                    $"[ConversationManager] Tutor provider=OpenAI model={openAiTutorClient.ModelName}{sttNote}");
                return;
            }

            activeTutor = geminiManager;
            string geminiModel = geminiManager != null ? geminiManager.ModelName : "?";
            MmLog.Log(LogChannel.Ai, $"[ConversationManager] Tutor provider=Gemini model={geminiModel}");
        }

        private string ResolveTutorModelName()
        {
            if (tutorProvider == TutorLlmProvider.OpenAI)
            {
                return openAiTutorClient != null ? openAiTutorClient.ModelName : "gpt-5.6-luna";
            }

            return geminiManager != null ? geminiManager.ModelName : "gemini";
        }

        private bool ValidateDependencies()
        {
            if (dualCameraManager == null || uiManager == null)
            {
                MmLog.Error("[ConversationManager] Required manager references are missing.");
                return false;
            }

            if (tutorProvider == TutorLlmProvider.OpenAI)
            {
                if (openAiTutorClient == null && activeTutor == null)
                {
                    MmLog.Error("[ConversationManager] OpenAI tutor is not available.");
                    return false;
                }

                if (useGeminiSttWithOpenAi && geminiManager == null)
                {
                    MmLog.Warn(
                        LogChannel.Ai,
                        "[ConversationManager] GeminiManager missing - voice STT unavailable in OpenAI mode.");
                }
            }
            else if (geminiManager == null)
            {
                MmLog.Error("[ConversationManager] GeminiManager is not assigned.");
                return false;
            }

            if (audioInputManager == null)
            {
                MmLog.Warn(LogChannel.Turn, "[ConversationManager] AudioInputManager is not assigned. Audio recording will be unavailable.");
            }

            if (avatarController == null)
            {
                MmLog.Warn(LogChannel.System, "[ConversationManager] AvatarController is not assigned. Avatar feedback will be skipped.");
            }

            if (audioOutputController == null)
            {
                MmLog.Warn(LogChannel.Tts, "[ConversationManager] AudioOutputController is not assigned. TTS output will be skipped.");
            }

            return true;
        }
    }
}
