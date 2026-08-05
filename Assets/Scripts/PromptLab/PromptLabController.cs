using System;
using System.Collections;
using System.Collections.Generic;
using MathMentor.AI;
using MathMentor.Audio;
using MathMentor.Camera;
using MathMentor.Utils;
using MathMentor.Vision;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

namespace MathMentor.PromptLab
{
    // 튜터 프롬프트/모델/리즈닝 A/B 테스트용 씬 컨트롤러.
    // DualCam + Paper 변경 감지 + Face 신호 + (OpenAI 경로) Gemini STT 를 재사용한다.
    // UI는 씬 Hierarchy의 PromptLabCanvas (SerializeField). 메뉴 MathMentor/Rebuild Prompt Lab UI Into Scene.
    public class PromptLabController : MonoBehaviour
    {
        private const string DefaultPromptName = TutorPromptCatalog.SocraticAbV1Name;
        private const int MaxHistoryMessages = 8;

        private const string ProblemImageContextPrefix =
            "[image] Paper photo of the current math problem. Use only what is visible.\n";
        private const string StepImageContextPrefix =
            "[image] Paper photo of the student's written work on the same problem. Use only what is visible.\n";

        private static readonly string DefaultSocraticPrompt = TutorPromptCatalog.SocraticV1;
        private static readonly string DefaultSocraticAbPrompt = TutorPromptCatalog.SocraticAbV1;
        private static readonly string PresetUnitCardG02S1U03 = TutorPromptCatalog.CardG02S1U03Body;

        private static readonly string[] ReasoningOptions = { "none", "minimal", "low", "medium", "high" };

        private static readonly Color Bg = new Color(0.09f, 0.11f, 0.13f);
        private static readonly Color Panel = new Color(0.14f, 0.17f, 0.20f);
        private static readonly Color Ink = new Color(0.92f, 0.94f, 0.96f);
        private static readonly Color Muted = new Color(0.62f, 0.68f, 0.74f);
        private static readonly Color Accent = new Color(0.26f, 0.52f, 0.96f);
        private static readonly Color Danger = new Color(0.75f, 0.28f, 0.28f);
        private static readonly Color Ok = new Color(0.20f, 0.66f, 0.42f);

        [Header("Systems")]
        [SerializeField] private OpenAiTutorClient openAiTutorClient;
        [SerializeField] private GeminiManager geminiManager;
        [SerializeField] private DualCameraManager dualCameraManager;
        [SerializeField] private FaceSignalAnalyzer faceSignalAnalyzer;
        [SerializeField] private AudioInputManager audioInputManager;

        [Header("UI")]
        [SerializeField] private TMP_FontAsset uiFont;
        [SerializeField] private Canvas promptLabCanvas;
        [SerializeField] private TMP_Dropdown providerDropdown;
        [SerializeField] private TMP_Dropdown reasoningDropdown;
        [SerializeField] private TMP_InputField promptNameField;
        [SerializeField] private TMP_InputField promptField;
        [SerializeField] private TMP_InputField unitCardField;
        [SerializeField] private TMP_InputField userInputField;
        [SerializeField] private TextMeshProUGUI chatText;
        [SerializeField] private TextMeshProUGUI statusText;
        [SerializeField] private TextMeshProUGUI metaText;
        [SerializeField] private RawImage faceLiveView;
        [SerializeField] private RawImage paperLiveView;
        [SerializeField] private RawImage faceSnapView;
        [SerializeField] private RawImage paperSnapView;
        [SerializeField] private Toggle forcePaperToggle;
        [SerializeField] private Button sendButton;
        [SerializeField] private Button recordButton;
        [SerializeField] private Button endSessionButton;
        [SerializeField] private Button loadUnitCardButton;
        [SerializeField] private Button applyPromptButton;
        [SerializeField] private Button reconnectButton;
        [SerializeField] private Button newSessionButton;

        private ITutorLlm activeTutor;
        private TutorLlmProvider provider = TutorLlmProvider.OpenAI;
        private readonly PaperChangeDetector paperChangeDetector = new PaperChangeDetector();
        private readonly List<ChatMessage> chatHistory = new List<ChatMessage>();
        private PromptLabSessionStore sessionStore;
        private PromptLabSession activeSession;
        private bool sessionEnded;
        private bool isSubmitting;
        private bool tutoringStarted;
        private string currentProblem = string.Empty;
        private string currentStep = string.Empty;
        private string currentConcept = string.Empty;
        private string pendingAttentionEvent = string.Empty;
        private string lastAttentionEventSignal = string.Empty;
        private float lastAttentionEventTime = -999f;
        private float attentionMinStableSeconds = 2f;
        private float attentionMinConfidence = 0.45f;
        private float paperLookEventSeconds = 8f;
        private float faceMissingEventSeconds = 10f;
        private float attentionEventCooldownSeconds = 45f;
        private string appliedPromptName = DefaultPromptName;
        private string appliedPromptBaseText = DefaultSocraticAbPrompt;
        private string appliedUnitCardText = string.Empty;
        private string appliedUnitCardId = string.Empty;
        private string appliedPromptText = DefaultSocraticAbPrompt;
        private string chatBuffer = string.Empty;

        private void Awake()
        {
            // Application.persistentDataPath는 MonoBehaviour 생성자/필드 초기화에서 호출 불가
            sessionStore = new PromptLabSessionStore();
            ResolveRefs();
            EnsureEventSystem();
            EnsureUi();
            WireUiListeners();
            EnsureSession();
            ApplyPromptToClients(silent: true);
            BindTutor(provider);
            StartCoroutine(StartCamerasNextFrame());
        }

        private void OnDisable()
        {
            UnbindTutor();
        }

        private void Update()
        {
            MaybeQueueAttentionEvent();

            if (metaText == null)
            {
                return;
            }

            string face = faceSignalAnalyzer != null ? faceSignalAnalyzer.CurrentSignal : "-";
            string cam =
                dualCameraManager == null
                    ? "cam=-"
                    : $"Face={(dualCameraManager.IsFaceReady ? dualCameraManager.FaceDeviceName : "off")} / " +
                      $"Paper={(dualCameraManager.IsPaperReady ? dualCameraManager.PaperDeviceName : "off")}";
            metaText.text =
                $"{cam}\nface={face} | provider={provider} | model={GetActiveModelName()} | " +
                $"reason={(provider == TutorLlmProvider.OpenAI ? GetSelectedReasoning() : "-")} | " +
                $"prompt={appliedPromptName} | card={(string.IsNullOrWhiteSpace(appliedUnitCardId) ? (string.IsNullOrWhiteSpace(appliedUnitCardText) ? "off" : "on") : appliedUnitCardId)} | " +
                $"turns={activeSession?.turns?.Count ?? 0}";
        }

        private void ResolveRefs()
        {
            if (openAiTutorClient == null)
            {
                openAiTutorClient = GetComponentInChildren<OpenAiTutorClient>(true);
            }

            if (geminiManager == null)
            {
                geminiManager = GetComponentInChildren<GeminiManager>(true);
            }

            if (dualCameraManager == null)
            {
                dualCameraManager = GetComponentInChildren<DualCameraManager>(true);
            }

            if (faceSignalAnalyzer == null)
            {
                faceSignalAnalyzer = GetComponentInChildren<FaceSignalAnalyzer>(true);
            }

            if (audioInputManager == null)
            {
                audioInputManager = GetComponentInChildren<AudioInputManager>(true);
            }
        }

        private IEnumerator StartCamerasNextFrame()
        {
            yield return null;
            if (dualCameraManager == null)
            {
                SetStatus("DualCameraManager 없음", true);
                yield break;
            }

            if (faceLiveView != null)
            {
                dualCameraManager.BindFaceCameraView(faceLiveView);
            }

            if (paperLiveView != null)
            {
                dualCameraManager.BindPaperCameraView(paperLiveView);
            }

            dualCameraManager.StartDualWebcamPreview();
            SetStatus("카메라 연결 중... Send로 튜터 테스트", false);
        }

        private void EnsureSession()
        {
            if (activeSession != null && !sessionEnded)
            {
                return;
            }

            activeSession = new PromptLabSession
            {
                id = "plab_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff"),
                createdAt = DateTime.UtcNow.ToString("o"),
                promptName = appliedPromptName,
                promptBaseText = appliedPromptBaseText,
                unitCardText = appliedUnitCardText,
                unitCardId = appliedUnitCardId,
                promptText = appliedPromptText,
                turns = new List<PromptLabTurn>()
            };
            sessionEnded = false;
            tutoringStarted = false;
            chatHistory.Clear();
            currentProblem = string.Empty;
            currentStep = string.Empty;
            currentConcept = string.Empty;
            paperChangeDetector.Reset();
            chatBuffer = string.Empty;
            if (chatText != null)
            {
                chatText.text = "(대화 없음)";
            }
        }

        // ---- Provider / prompt ----

        private void BindTutor(TutorLlmProvider next)
        {
            UnbindTutor();
            provider = next;
            activeTutor = provider == TutorLlmProvider.Gemini
                ? (ITutorLlm)geminiManager
                : openAiTutorClient;

            if (activeTutor == null)
            {
                SetStatus("튜터 클라이언트가 없습니다.", true);
                return;
            }

            activeTutor.ResponseReceived += HandleResponse;
            activeTutor.RequestFailed += HandleFailed;
            RefreshReasoningInteractable();
            SnapshotSessionMeta();
            SetStatus($"provider={provider}, model={GetActiveModelName()}", false);
        }

        private void UnbindTutor()
        {
            if (activeTutor == null)
            {
                return;
            }

            activeTutor.ResponseReceived -= HandleResponse;
            activeTutor.RequestFailed -= HandleFailed;
            activeTutor = null;
        }

        private void OnProviderChanged(int index)
        {
            BindTutor(index == 1 ? TutorLlmProvider.Gemini : TutorLlmProvider.OpenAI);
        }

        private void OnReasoningChanged(int _)
        {
            if (provider == TutorLlmProvider.OpenAI && openAiTutorClient != null)
            {
                openAiTutorClient.SetReasoningEffort(GetSelectedReasoning());
                SnapshotSessionMeta();
            }
        }

        private void ApplyPromptClicked()
        {
            ApplyPromptToClients(silent: false);
        }

        private void LoadUnitCardPresetClicked()
        {
            if (unitCardField != null)
            {
                unitCardField.text = PresetUnitCardG02S1U03;
            }

            appliedUnitCardId = TutorPromptCatalog.CardG02S1U03Id;
            ApplyPromptToClients(silent: false);
            SetStatus($"Unit card: {TutorPromptCatalog.CardG02S1U03Id} ({TutorPromptCatalog.CardG02S1U03Title})", false);
        }

        private void ApplyPromptToClients(bool silent)
        {
            string name = promptNameField != null && !string.IsNullOrWhiteSpace(promptNameField.text)
                ? promptNameField.text.Trim()
                : DefaultPromptName;
            string baseText = promptField != null && !string.IsNullOrWhiteSpace(promptField.text)
                ? promptField.text
                : BuiltinPromptForName(name);
            string unitCard = unitCardField != null ? unitCardField.text.Trim() : string.Empty;
            string merged = TutorPromptCatalog.MergeSystemPrompt(baseText, unitCard);
            string cardId = ResolveUnitCardId(unitCard);

            appliedPromptName = name;
            appliedPromptBaseText = baseText;
            appliedUnitCardText = unitCard;
            appliedUnitCardId = cardId;
            appliedPromptText = merged;

            openAiTutorClient?.SetSystemPrompt(merged);
            geminiManager?.SetSystemPrompt(merged);

            if (provider == TutorLlmProvider.OpenAI && openAiTutorClient != null)
            {
                openAiTutorClient.SetReasoningEffort(GetSelectedReasoning());
            }

            if (activeSession != null && !sessionEnded)
            {
                activeSession.promptName = appliedPromptName;
                activeSession.promptBaseText = appliedPromptBaseText;
                activeSession.unitCardText = appliedUnitCardText;
                activeSession.unitCardId = appliedUnitCardId;
                activeSession.promptText = appliedPromptText;
            }

            SnapshotSessionMeta();
            if (!silent)
            {
                string cardNote = string.IsNullOrEmpty(unitCard)
                    ? "card=off"
                    : $"card={cardId} ({unitCard.Length} chars)";
                SetStatus(
                    $"프롬프트 적용: {appliedPromptName} (base {baseText.Length} → merged {merged.Length}, {cardNote})",
                    false);
            }
        }

        private static string ResolveUnitCardId(string unitCard)
        {
            if (string.IsNullOrWhiteSpace(unitCard))
            {
                return string.Empty;
            }

            if (unitCard.Trim() == TutorPromptCatalog.CardG02S1U03Body.Trim() ||
                unitCard.Contains("2학년 1학기 3. 덧셈과 뺄셈"))
            {
                return TutorPromptCatalog.CardG02S1U03Id;
            }

            return "custom";
        }

        private static string BuiltinPromptForName(string name)
        {
            return TutorPromptCatalog.BuiltinPromptForName(name);
        }

        private void SnapshotSessionMeta()
        {
            if (activeSession == null)
            {
                return;
            }

            activeSession.provider = provider.ToString();
            activeSession.modelName = GetActiveModelName();
            activeSession.reasoningEffort =
                provider == TutorLlmProvider.OpenAI ? GetSelectedReasoning() : string.Empty;
            activeSession.promptName = appliedPromptName;
            activeSession.promptBaseText = appliedPromptBaseText;
            activeSession.unitCardText = appliedUnitCardText;
            activeSession.unitCardId = appliedUnitCardId;
            activeSession.promptText = appliedPromptText;
        }

        private string GetActiveModelName()
        {
            if (provider == TutorLlmProvider.Gemini)
            {
                return geminiManager != null ? geminiManager.ModelName : string.Empty;
            }

            return openAiTutorClient != null ? openAiTutorClient.ModelName : string.Empty;
        }

        private string GetSelectedReasoning()
        {
            if (reasoningDropdown == null ||
                reasoningDropdown.value < 0 ||
                reasoningDropdown.value >= ReasoningOptions.Length)
            {
                return "low";
            }

            return ReasoningOptions[reasoningDropdown.value];
        }

        private void RefreshReasoningInteractable()
        {
            if (reasoningDropdown != null)
            {
                reasoningDropdown.interactable = provider == TutorLlmProvider.OpenAI;
            }
        }

        // ---- SEND ----

        private void SendClicked()
        {
            if (isSubmitting || (activeTutor != null && activeTutor.IsProcessing))
            {
                SetStatus("이미 처리 중입니다.", true);
                return;
            }

            if (sessionEnded)
            {
                EnsureSession();
            }

            StartCoroutine(SendRoutine());
        }

        private IEnumerator SendRoutine()
        {
            isSubmitting = true;
            SetBusy(true);
            ApplyPromptToClients(silent: true);

            string userText = userInputField != null ? userInputField.text.Trim() : string.Empty;
            bool hasAudio = audioInputManager != null && audioInputManager.HasRecordedAudio;
            string audioBase64 = hasAudio ? audioInputManager.GetRecordedAudioBase64() : string.Empty;

            Texture2D facePreview = null;
            Texture2D paperPreview = null;
            bool captured = dualCameraManager != null &&
                            dualCameraManager.CaptureFramesForSend(out facePreview, out paperPreview);

            if (faceSnapView != null)
            {
                faceSnapView.texture = facePreview;
            }

            if (paperSnapView != null)
            {
                paperSnapView.texture = paperPreview;
            }

            string studentState = string.Empty;
            float attentionConfidence = 0f;
            float attentionStableSeconds = 0f;
            ResolveAttention(out studentState, out attentionConfidence, out attentionStableSeconds);

            bool forcePaper = forcePaperToggle != null && forcePaperToggle.isOn;
            bool shouldSendPaper = false;
            string paperStatus = "unchanged";
            PaperChangeVerdict verdict = PaperChangeVerdict.Unchanged;

            if (paperPreview != null)
            {
                verdict = paperChangeDetector.Evaluate(paperPreview);
                if (forcePaper || verdict != PaperChangeVerdict.Unchanged)
                {
                    shouldSendPaper = true;
                }
            }

            if (!captured && string.IsNullOrWhiteSpace(userText) && !hasAudio)
            {
                SetStatus("텍스트/음성/카메라 중 하나는 필요합니다.", true);
                isSubmitting = false;
                SetBusy(false);
                yield break;
            }

            if (string.IsNullOrWhiteSpace(userText) && !hasAudio)
            {
                userText = tutoringStarted ? "이 단계 봐줘" : "이 문제 풀어줘";
            }

            // OpenAI 경로: Gemini STT
            bool openAiPath = provider == TutorLlmProvider.OpenAI;
            bool runStt = openAiPath && hasAudio;
            string displayUser = userText;

            if (runStt)
            {
                if (geminiManager == null)
                {
                    SetStatus("OpenAI+음성은 Gemini STT 키가 필요합니다.", true);
                    isSubmitting = false;
                    SetBusy(false);
                    yield break;
                }

                SetStatus("Gemini STT 중...", false);
                bool sttDone = false;
                string sttError = null;
                string transcript = string.Empty;
                geminiManager.TranscribeAudio(
                    audioBase64,
                    ok => { transcript = ok ?? string.Empty; sttDone = true; },
                    err => { sttError = err; sttDone = true; });

                while (!sttDone)
                {
                    yield return null;
                }

                if (!string.IsNullOrEmpty(sttError))
                {
                    SetStatus("STT 실패: " + Truncate(sttError, 120), true);
                    isSubmitting = false;
                    SetBusy(false);
                    yield break;
                }

                if (string.IsNullOrWhiteSpace(userText) && !string.IsNullOrWhiteSpace(transcript))
                {
                    userText = transcript;
                    displayUser = transcript;
                }
                else if (!string.IsNullOrWhiteSpace(transcript))
                {
                    userText = userText.Trim() + "\n[spoken] " + transcript.Trim();
                    displayUser = userText;
                }
            }

            bool includeImage = shouldSendPaper &&
                                dualCameraManager != null &&
                                dualCameraManager.HasCapturedImage;
            string imageB64 = includeImage ? dualCameraManager.CurrentImageBase64 : string.Empty;
            bool isStepImage = tutoringStarted;
            paperStatus = includeImage ? (isStepImage ? "new_step" : "new_problem") : "unchanged";

            string attentionEvent = pendingAttentionEvent;
            pendingAttentionEvent = string.Empty;

            string payload = BuildCompactUserPayload(
                userText,
                studentState,
                includeImage,
                isStepImage,
                attentionConfidence,
                attentionStableSeconds,
                attentionEvent);

            AppendChat("학생", displayUser + (includeImage ? "  [paper]" : string.Empty));
            RecordUserTurn(displayUser, includeImage, paperStatus, studentState);

            List<ChatMessage> history = BuildCompactHistory();
            bool sendAudioToTutor = hasAudio && !runStt;

            SetStatus(
                $"SEND → {provider} / paper={paperStatus} (verdict={verdict}) / face={studentState}",
                false);

            activeTutor.SendMessage(
                payload,
                imageB64,
                sendAudioToTutor ? audioBase64 : string.Empty,
                includeImage,
                sendAudioToTutor,
                history);

            if (includeImage && paperPreview != null)
            {
                paperChangeDetector.Remember(paperPreview);
            }

            if (dualCameraManager != null)
            {
                dualCameraManager.ClearStoredImage();
            }

            if (audioInputManager != null)
            {
                audioInputManager.ClearRecordedAudio();
            }

            if (userInputField != null)
            {
                userInputField.text = string.Empty;
            }

            UpdateRecordButtonLabel();
            // 응답은 이벤트로 받는다. isSubmitting은 Handle에서 해제.
        }

        private void HandleResponse(GeminiTutorResponse response)
        {
            isSubmitting = false;
            SetBusy(false);

            if (response == null)
            {
                SetStatus("빈 응답", true);
                return;
            }

            tutoringStarted = true;
            if (!string.IsNullOrWhiteSpace(response.ProblemSummary))
            {
                currentProblem = response.ProblemSummary;
            }

            if (!string.IsNullOrWhiteSpace(response.Concept))
            {
                currentConcept = response.Concept;
            }

            string note = response.GetNoteText();
            string speech = response.GetSpeechText();
            AppendChat(
                "튜터",
                $"speech: {speech}\nnote: {note}\n" +
                $"summary: {response.ProblemSummary} | concept: {response.Concept} | " +
                $"emotion: {response.Emotion} | completed: {response.Completed}");

            chatHistory.Add(new ChatMessage(
                "model",
                "{\"summary\":\"" + Escape(response.ProblemSummary) +
                "\",\"concept\":\"" + Escape(response.Concept) +
                "\",\"note\":\"" + Escape(note) +
                "\",\"speech\":\"" + Escape(speech) +
                "\",\"emotion\":\"" + Escape(response.Emotion) +
                "\",\"completed\":" + (response.Completed ? "true" : "false") + "}"));
            TrimHistory();

            RecordModelTurn(response);

            if (response.Completed)
            {
                SetStatus("세션 완료(completed=true) — 자동 저장합니다.", false);
                SnapshotSessionMeta();
                activeSession.endReason = "completed";
                activeSession.endedAt = DateTime.UtcNow.ToString("o");
                string path = sessionStore.SaveSession(activeSession);
                sessionEnded = true;
                AppendChat("시스템", $"completed 저장 → {path}");
            }
            else
            {
                SetStatus("응답 수신", false);
            }
        }

        private void HandleFailed(string error)
        {
            isSubmitting = false;
            SetBusy(false);
            SetStatus("실패: " + Truncate(error, 200), true);
            AppendChat("오류", Truncate(error, 300));
        }

        private void RecordUserTurn(string user, bool paperIncluded, string paperStatus, string face)
        {
            EnsureSession();
            activeSession.turns.Add(new PromptLabTurn
            {
                role = "user",
                user = user ?? string.Empty,
                paperIncluded = paperIncluded,
                paperStatus = paperStatus ?? string.Empty,
                faceSignal = face ?? string.Empty,
                at = DateTime.UtcNow.ToString("o")
            });
            SnapshotSessionMeta();
        }

        private void RecordModelTurn(GeminiTutorResponse response)
        {
            EnsureSession();
            activeSession.turns.Add(new PromptLabTurn
            {
                role = "model",
                summary = response.ProblemSummary ?? string.Empty,
                concept = response.Concept ?? string.Empty,
                note = response.GetNoteText(),
                speech = response.GetSpeechText(),
                emotion = response.Emotion ?? string.Empty,
                completed = response.Completed,
                at = DateTime.UtcNow.ToString("o")
            });
            SnapshotSessionMeta();
        }

        private void EndSessionClicked()
        {
            if (activeSession == null || activeSession.turns == null || activeSession.turns.Count == 0)
            {
                SetStatus("저장할 턴이 없습니다.", true);
                return;
            }

            SnapshotSessionMeta();
            bool lastCompleted = false;
            for (int i = activeSession.turns.Count - 1; i >= 0; i--)
            {
                if (activeSession.turns[i].role == "model")
                {
                    lastCompleted = activeSession.turns[i].completed;
                    break;
                }
            }

            activeSession.endReason = lastCompleted ? "completed" : "manual";
            activeSession.endedAt = DateTime.UtcNow.ToString("o");
            string path = sessionStore.SaveSession(activeSession);
            sessionEnded = true;
            SetStatus($"저장됨: {path}", false);
            AppendChat("시스템", $"세션 저장 → {path}");
        }

        private void NewSessionClicked()
        {
            if (!sessionEnded && activeSession != null && activeSession.turns.Count > 0)
            {
                EndSessionClicked();
            }

            sessionEnded = true;
            activeSession = null;
            EnsureSession();
            SetStatus("새 세션 시작", false);
        }

        private void RecordClicked()
        {
            if (audioInputManager == null)
            {
                SetStatus("AudioInputManager 없음", true);
                return;
            }

            if (audioInputManager.IsRecording)
            {
                audioInputManager.StopRecording();
                UpdateRecordButtonLabel();
                SetStatus("녹음 중지", false);
                return;
            }

            audioInputManager.StartRecording();
            UpdateRecordButtonLabel();
            SetStatus("녹음 중...", false);
        }

        private void ReconnectClicked()
        {
            if (dualCameraManager == null)
            {
                return;
            }

            dualCameraManager.StartDualWebcamPreview();
            SetStatus("카메라 Reconnect", false);
        }

        private void UpdateRecordButtonLabel()
        {
            if (recordButton == null)
            {
                return;
            }

            var label = recordButton.GetComponentInChildren<TextMeshProUGUI>();
            if (label == null)
            {
                return;
            }

            if (audioInputManager != null && audioInputManager.IsRecording)
            {
                label.text = "Stop Mic";
            }
            else if (audioInputManager != null && audioInputManager.HasRecordedAudio)
            {
                label.text = "Mic Ready";
            }
            else
            {
                label.text = "Record";
            }
        }

        // ---- Attention / payload (ConversationManager와 동일 계약) ----

        private void ResolveAttention(out string signal, out float confidence, out float stableSeconds)
        {
            signal = string.Empty;
            confidence = 0f;
            stableSeconds = 0f;
            if (faceSignalAnalyzer == null || !faceSignalAnalyzer.IsReady)
            {
                return;
            }

            string current = faceSignalAnalyzer.CurrentSignal ?? string.Empty;
            if (!StudentStateTags.ShouldAttachToGemini(current))
            {
                return;
            }

            confidence = faceSignalAnalyzer.Confidence;
            stableSeconds = faceSignalAnalyzer.StableDurationSeconds;
            if (confidence < attentionMinConfidence || stableSeconds < attentionMinStableSeconds)
            {
                return;
            }

            signal = current;
        }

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

            string block = StudentStateTags.BuildAttentionEventBlock(signal, stable, confidence);
            if (string.IsNullOrEmpty(block))
            {
                return;
            }

            pendingAttentionEvent = block;
            lastAttentionEventSignal = signal;
            lastAttentionEventTime = Time.realtimeSinceStartup;
        }

        private string BuildCompactUserPayload(
            string question,
            string studentState,
            bool includeImage,
            bool isStepImage,
            float attentionConfidence,
            float attentionStableSeconds,
            string attentionEvent)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("{\"problem\":\"");
            sb.Append(Escape(currentProblem));
            sb.Append("\",\"step\":\"");
            sb.Append(Escape(currentStep));
            sb.Append("\",\"concept\":\"");
            sb.Append(Escape(currentConcept));
            sb.Append("\",\"state\":\"");
            sb.Append(Escape(studentState));
            sb.Append("\",\"paper\":\"");
            sb.Append(includeImage ? (isStepImage ? "new_step" : "new_problem") : "unchanged");
            sb.Append("\",\"question\":\"");
            sb.Append(Escape(question));
            sb.Append("\"}");

            string attentionBlock = StudentStateTags.BuildAttentionContext(
                studentState, attentionConfidence, attentionStableSeconds);
            if (!string.IsNullOrEmpty(attentionBlock))
            {
                sb.Append('\n').Append(attentionBlock);
            }

            if (!string.IsNullOrEmpty(attentionEvent))
            {
                sb.Append('\n').Append(attentionEvent);
            }

            if (includeImage)
            {
                sb.Append('\n');
                sb.Append(isStepImage ? StepImageContextPrefix.Trim() : ProblemImageContextPrefix.Trim());
            }

            chatHistory.Add(new ChatMessage("user", sb.ToString(), hasImage: includeImage, hasAudio: false));
            TrimHistory();
            return sb.ToString();
        }

        private List<ChatMessage> BuildCompactHistory()
        {
            var compact = new List<ChatMessage>();
            if (!string.IsNullOrWhiteSpace(currentProblem) ||
                !string.IsNullOrWhiteSpace(currentConcept) ||
                !string.IsNullOrWhiteSpace(currentStep))
            {
                compact.Add(new ChatMessage(
                    "user",
                    "{\"problem\":\"" + Escape(currentProblem) +
                    "\",\"step\":\"" + Escape(currentStep) +
                    "\",\"concept\":\"" + Escape(currentConcept) + "\"}"));
                compact.Add(new ChatMessage(
                    "model",
                    "{\"summary\":\"상태 확인\",\"speech\":\"이어서 볼게요.\",\"emotion\":\"teaching\",\"completed\":false}"));
            }

            // ConversationManager: history = past only; current user message is separate.
            // chatHistory already contains the current user payload as the last item — exclude it.
            int start = Mathf.Max(0, chatHistory.Count - MaxHistoryMessages);
            int endExclusive = Mathf.Max(start, chatHistory.Count - 1);
            for (int i = start; i < endExclusive; i++)
            {
                compact.Add(chatHistory[i]);
            }

            return compact;
        }

        private void TrimHistory()
        {
            while (chatHistory.Count > 24)
            {
                chatHistory.RemoveAt(0);
            }
        }

        // ---- UI helpers ----

        private void AppendChat(string who, string body)
        {
            string line = $"[{DateTime.Now:HH:mm:ss}] {who}\n{body}\n\n";
            chatBuffer += line;
            if (chatText != null)
            {
                chatText.text = chatBuffer;
            }
        }

        private void SetStatus(string msg, bool error)
        {
            if (statusText == null)
            {
                return;
            }

            statusText.text = msg ?? string.Empty;
            statusText.color = error ? Danger : Muted;
            MmLog.Log(LogChannel.Ai, "[PromptLab] " + msg);
        }

        private void SetBusy(bool busy)
        {
            if (sendButton != null)
            {
                sendButton.interactable = !busy;
            }
        }

        private static string Escape(string value)
        {
            return GeminiJsonParser.Escape(value ?? string.Empty);
        }

        private static string Truncate(string value, int max)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= max)
            {
                return value ?? string.Empty;
            }

            return value.Substring(0, max) + "...";
        }

        private static void EnsureEventSystem()
        {
            if (FindFirstObjectByType<EventSystem>() != null)
            {
                return;
            }

            var es = new GameObject("EventSystem");
            es.AddComponent<EventSystem>();
            es.AddComponent<InputSystemUIInputModule>();
        }

        private void EnsureUi()
        {
            if (HasUi())
            {
                return;
            }

            // 씬에 UI가 없으면 Play 폴백 생성 (에디터 메뉴로 미리 넣는 것을 권장)
            BuildUi();
        }

        private bool HasUi()
        {
            return promptField != null && sendButton != null && chatText != null && unitCardField != null;
        }

        /// <summary>
        /// 에디터 메뉴용: PromptLabCanvas를 이 오브젝트 아래에 다시 만들고 SerializeField를 채운다.
        /// 이후 Hierarchy에서 RectTransform을 직접 조정하면 된다.
        /// </summary>
        public void RebuildUi()
        {
            DestroyExistingCanvas();
            BuildUi();
        }

        private void DestroyExistingCanvas()
        {
            if (promptLabCanvas != null)
            {
                DestroyUiObject(promptLabCanvas.gameObject);
                promptLabCanvas = null;
            }

            Transform existing = transform.Find("PromptLabCanvas");
            if (existing != null)
            {
                DestroyUiObject(existing.gameObject);
            }
        }

        private static void DestroyUiObject(GameObject go)
        {
            if (go == null)
            {
                return;
            }

            if (Application.isPlaying)
            {
                Destroy(go);
            }
            else
            {
                DestroyImmediate(go);
            }
        }

        private void WireUiListeners()
        {
            if (providerDropdown != null)
            {
                providerDropdown.onValueChanged.RemoveListener(OnProviderChanged);
                providerDropdown.onValueChanged.AddListener(OnProviderChanged);
            }

            if (reasoningDropdown != null)
            {
                reasoningDropdown.onValueChanged.RemoveListener(OnReasoningChanged);
                reasoningDropdown.onValueChanged.AddListener(OnReasoningChanged);
            }

            BindButton(loadUnitCardButton, LoadUnitCardPresetClicked);
            BindButton(applyPromptButton, ApplyPromptClicked);
            BindButton(reconnectButton, ReconnectClicked);
            BindButton(sendButton, SendClicked);
            BindButton(recordButton, RecordClicked);
            BindButton(endSessionButton, EndSessionClicked);
            BindButton(newSessionButton, NewSessionClicked);
        }

        private static void BindButton(Button button, UnityEngine.Events.UnityAction action)
        {
            if (button == null || action == null)
            {
                return;
            }

            button.onClick.RemoveListener(action);
            button.onClick.AddListener(action);
        }

        private void BuildUi()
        {
            var canvasGo = new GameObject("PromptLabCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            promptLabCanvas = canvasGo.GetComponent<Canvas>();
            promptLabCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1600, 900);

            var bg = CreatePanel(canvasGo.transform, "Background", Bg);
            Stretch(bg.GetComponent<RectTransform>());

            // Left: cameras
            var left = CreatePanel(bg.transform, "Left", Panel);
            var leftRt = left.GetComponent<RectTransform>();
            leftRt.anchorMin = new Vector2(0.01f, 0.08f);
            leftRt.anchorMax = new Vector2(0.32f, 0.98f);
            leftRt.offsetMin = Vector2.zero;
            leftRt.offsetMax = Vector2.zero;

            faceLiveView = CreateRaw(left.transform, "FaceLive", new Vector2(0.03f, 0.52f), new Vector2(0.48f, 0.96f));
            paperLiveView = CreateRaw(left.transform, "PaperLive", new Vector2(0.52f, 0.52f), new Vector2(0.97f, 0.96f));
            faceSnapView = CreateRaw(left.transform, "FaceSnap", new Vector2(0.03f, 0.08f), new Vector2(0.48f, 0.48f));
            paperSnapView = CreateRaw(left.transform, "PaperSnap", new Vector2(0.52f, 0.08f), new Vector2(0.97f, 0.48f));
            CreateLabel(left.transform, "Face Live", 0.03f, 0.96f);
            CreateLabel(left.transform, "Paper Live", 0.52f, 0.96f);
            CreateLabel(left.transform, "Face Cap", 0.03f, 0.48f);
            CreateLabel(left.transform, "Paper Cap", 0.52f, 0.48f);

            // Center: chat
            var mid = CreatePanel(bg.transform, "Mid", Panel);
            var midRt = mid.GetComponent<RectTransform>();
            midRt.anchorMin = new Vector2(0.33f, 0.22f);
            midRt.anchorMax = new Vector2(0.68f, 0.98f);
            midRt.offsetMin = Vector2.zero;
            midRt.offsetMax = Vector2.zero;

            chatText = CreateScrollText(mid.transform, "Chat");
            chatText.text = "(대화 없음)";

            // Right: controls
            var right = CreatePanel(bg.transform, "Right", Panel);
            var rightRt = right.GetComponent<RectTransform>();
            rightRt.anchorMin = new Vector2(0.69f, 0.08f);
            rightRt.anchorMax = new Vector2(0.99f, 0.98f);
            rightRt.offsetMin = Vector2.zero;
            rightRt.offsetMax = Vector2.zero;

            float y = 0.94f;
            CreateLabel(right.transform, "Prompt Lab", 0.04f, y, 18, FontStyles.Bold);
            y -= 0.06f;

            CreateLabel(right.transform, "Provider", 0.04f, y);
            providerDropdown = CreateDropdown(
                right.transform, "ProviderDrop", 0.35f, y - 0.02f, 0.60f, 0.05f,
                new List<string> { "OpenAI (GPT)", "Gemini" }, null);
            y -= 0.07f;

            CreateLabel(right.transform, "Reasoning", 0.04f, y);
            int lowIndex = 2;
            reasoningDropdown = CreateDropdown(
                right.transform, "ReasonDrop", 0.35f, y - 0.02f, 0.60f, 0.05f,
                new List<string>(ReasoningOptions), null, lowIndex);
            y -= 0.07f;

            CreateLabel(right.transform, "Prompt name", 0.04f, y);
            promptNameField = CreateInput(
                right.transform, "PromptName", 0.04f, y - 0.055f, 0.92f, 0.045f, DefaultPromptName, false);
            y -= 0.11f;

            CreateLabel(right.transform, "System prompt", 0.04f, y);
            promptField = CreateInput(
                right.transform, "PromptBody", 0.04f, 0.52f, 0.92f, y - 0.54f, DefaultSocraticAbPrompt, true);
            var pRt = promptField.GetComponent<RectTransform>();
            pRt.anchorMin = new Vector2(0.04f, 0.52f);
            pRt.anchorMax = new Vector2(0.96f, y - 0.02f);
            pRt.offsetMin = Vector2.zero;
            pRt.offsetMax = Vector2.zero;
            if (promptField.placeholder is TextMeshProUGUI promptPh)
            {
                promptPh.text = "socratic-ab-v1 / socratic-v1 / pedagogy-ab";
            }

            CreateLabel(right.transform, "Unit card (optional)", 0.04f, 0.50f);
            unitCardField = CreateInput(
                right.transform, "UnitCard", 0.04f, 0.34f, 0.92f, 0.14f, string.Empty, true);
            var cRt = unitCardField.GetComponent<RectTransform>();
            cRt.anchorMin = new Vector2(0.04f, 0.34f);
            cRt.anchorMax = new Vector2(0.96f, 0.48f);
            cRt.offsetMin = Vector2.zero;
            cRt.offsetMax = Vector2.zero;
            if (unitCardField.placeholder is TextMeshProUGUI cardPh)
            {
                cardPh.text = "2-1-u03 S0 붙여넣기 또는 Load 버튼";
            }

            loadUnitCardButton = CreateButton(
                right.transform, "LoadUnitCard", "Load 2-1-u03 S0", Ok, 0.04f, 0.28f, 0.44f, 0.05f);
            applyPromptButton = CreateButton(
                right.transform, "ApplyPrompt", "Apply Prompt", Accent, 0.52f, 0.28f, 0.44f, 0.05f);
            reconnectButton = CreateButton(
                right.transform, "Reconnect", "Reconnect Cam", Muted, 0.04f, 0.22f, 0.44f, 0.05f);

            forcePaperToggle = CreateToggle(right.transform, "ForcePaper", "Force send paper", 0.52f, 0.22f);

            // Bottom bar
            var bottom = CreatePanel(bg.transform, "Bottom", Panel);
            var bottomRt = bottom.GetComponent<RectTransform>();
            bottomRt.anchorMin = new Vector2(0.33f, 0.01f);
            bottomRt.anchorMax = new Vector2(0.68f, 0.21f);
            bottomRt.offsetMin = Vector2.zero;
            bottomRt.offsetMax = Vector2.zero;

            userInputField = CreateInput(bottom.transform, "UserInput", 0.03f, 0.38f, 0.94f, 0.55f, string.Empty, true);
            var uRt = userInputField.GetComponent<RectTransform>();
            uRt.anchorMin = new Vector2(0.03f, 0.38f);
            uRt.anchorMax = new Vector2(0.97f, 0.93f);
            uRt.offsetMin = Vector2.zero;
            uRt.offsetMax = Vector2.zero;

            sendButton = CreateButton(bottom.transform, "Send", "SEND", Accent, 0.03f, 0.05f, 0.22f, 0.28f);
            recordButton = CreateButton(bottom.transform, "Record", "Record", Muted, 0.27f, 0.05f, 0.22f, 0.28f);
            endSessionButton = CreateButton(bottom.transform, "End", "End Session", Ok, 0.51f, 0.05f, 0.22f, 0.28f);
            newSessionButton = CreateButton(bottom.transform, "New", "New Session", Danger, 0.75f, 0.05f, 0.22f, 0.28f);

            statusText = CreateTmp(bg.transform, "Status", 14, Muted);
            var sRt = statusText.rectTransform;
            sRt.anchorMin = new Vector2(0.01f, 0.01f);
            sRt.anchorMax = new Vector2(0.32f, 0.07f);
            sRt.offsetMin = Vector2.zero;
            sRt.offsetMax = Vector2.zero;
            statusText.text = "Ready";

            metaText = CreateTmp(right.transform, "Meta", 12, Muted);
            var mRt = metaText.rectTransform;
            mRt.anchorMin = new Vector2(0.04f, 0.02f);
            mRt.anchorMax = new Vector2(0.96f, 0.14f);
            mRt.offsetMin = Vector2.zero;
            mRt.offsetMax = Vector2.zero;
            metaText.textWrappingMode = TextWrappingModes.Normal;
        }

        private GameObject CreatePanel(Transform parent, string name, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            go.GetComponent<Image>().color = color;
            return go;
        }

        private static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        private RawImage CreateRaw(Transform parent, string name, Vector2 min, Vector2 max)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(RawImage));
            go.transform.SetParent(parent, false);
            var raw = go.GetComponent<RawImage>();
            raw.color = Color.white;
            var rt = raw.rectTransform;
            rt.anchorMin = min;
            rt.anchorMax = max;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            return raw;
        }

        private void CreateLabel(Transform parent, string text, float x, float yTop, float size = 13, FontStyles style = FontStyles.Normal)
        {
            var tmp = CreateTmp(parent, "Lbl_" + text, size, Ink);
            tmp.text = text;
            tmp.fontStyle = style;
            var rt = tmp.rectTransform;
            rt.anchorMin = new Vector2(x, yTop - 0.04f);
            rt.anchorMax = new Vector2(Mathf.Min(1f, x + 0.45f), yTop);
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        private TextMeshProUGUI CreateTmp(Transform parent, string name, float size, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
            go.transform.SetParent(parent, false);
            var tmp = go.GetComponent<TextMeshProUGUI>();
            if (uiFont != null)
            {
                tmp.font = uiFont;
            }

            tmp.fontSize = size;
            tmp.color = color;
            tmp.alignment = TextAlignmentOptions.TopLeft;
            tmp.raycastTarget = false;
            return tmp;
        }

        private TextMeshProUGUI CreateScrollText(Transform parent, string name)
        {
            var scrollGo = new GameObject(name + "Scroll", typeof(RectTransform), typeof(Image), typeof(ScrollRect));
            scrollGo.transform.SetParent(parent, false);
            scrollGo.GetComponent<Image>().color = new Color(0.1f, 0.12f, 0.14f);
            var sRt = scrollGo.GetComponent<RectTransform>();
            Stretch(sRt);
            sRt.offsetMin = new Vector2(8, 8);
            sRt.offsetMax = new Vector2(-8, -8);

            var content = new GameObject("Content", typeof(RectTransform), typeof(ContentSizeFitter));
            content.transform.SetParent(scrollGo.transform, false);
            var cRt = content.GetComponent<RectTransform>();
            cRt.anchorMin = new Vector2(0, 1);
            cRt.anchorMax = new Vector2(1, 1);
            cRt.pivot = new Vector2(0.5f, 1);
            cRt.sizeDelta = new Vector2(0, 0);
            var fitter = content.GetComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var tmp = CreateTmp(content.transform, name, 14, Ink);
            tmp.textWrappingMode = TextWrappingModes.Normal;
            tmp.alignment = TextAlignmentOptions.TopLeft;
            var tRt = tmp.rectTransform;
            tRt.anchorMin = new Vector2(0, 1);
            tRt.anchorMax = new Vector2(1, 1);
            tRt.pivot = new Vector2(0.5f, 1);
            tRt.anchoredPosition = Vector2.zero;
            tRt.sizeDelta = new Vector2(-16, 0);
            var layout = content.AddComponent<ContentSizeFitter>();
            layout.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            tmp.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var scroll = scrollGo.GetComponent<ScrollRect>();
            scroll.content = cRt;
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            return tmp;
        }

        private TMP_InputField CreateInput(
            Transform parent,
            string name,
            float x,
            float y,
            float w,
            float h,
            string text,
            bool multiline)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(TMP_InputField));
            go.transform.SetParent(parent, false);
            go.GetComponent<Image>().color = new Color(0.1f, 0.12f, 0.15f);
            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(x, y);
            rt.anchorMax = new Vector2(x + w, y + h);
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            var textArea = new GameObject("TextArea", typeof(RectTransform), typeof(RectMask2D));
            textArea.transform.SetParent(go.transform, false);
            Stretch(textArea.GetComponent<RectTransform>());
            var taRt = textArea.GetComponent<RectTransform>();
            taRt.offsetMin = new Vector2(6, 4);
            taRt.offsetMax = new Vector2(-6, -4);

            var textGo = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI));
            textGo.transform.SetParent(textArea.transform, false);
            var tmp = textGo.GetComponent<TextMeshProUGUI>();
            if (uiFont != null)
            {
                tmp.font = uiFont;
            }

            tmp.fontSize = 13;
            tmp.color = Ink;
            tmp.textWrappingMode = multiline ? TextWrappingModes.Normal : TextWrappingModes.NoWrap;
            Stretch(tmp.rectTransform);

            var placeholderGo = new GameObject("Placeholder", typeof(RectTransform), typeof(TextMeshProUGUI));
            placeholderGo.transform.SetParent(textArea.transform, false);
            var ph = placeholderGo.GetComponent<TextMeshProUGUI>();
            if (uiFont != null)
            {
                ph.font = uiFont;
            }

            ph.fontSize = 13;
            ph.color = Muted;
            ph.text = multiline ? "프롬프트 / 메시지" : "이름";
            Stretch(ph.rectTransform);

            var input = go.GetComponent<TMP_InputField>();
            input.textViewport = taRt;
            input.textComponent = tmp;
            input.placeholder = ph;
            input.fontAsset = uiFont;
            input.pointSize = 13;
            input.lineType = multiline
                ? TMP_InputField.LineType.MultiLineNewline
                : TMP_InputField.LineType.SingleLine;
            input.text = text ?? string.Empty;
            return input;
        }

        private TMP_Dropdown CreateDropdown(
            Transform parent,
            string name,
            float x,
            float y,
            float w,
            float h,
            List<string> options,
            UnityEngine.Events.UnityAction<int> onChanged,
            int value = 0)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(TMP_Dropdown));
            go.transform.SetParent(parent, false);
            go.GetComponent<Image>().color = new Color(0.1f, 0.12f, 0.15f);
            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(x, y);
            rt.anchorMax = new Vector2(x + w, y + h);
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            var labelGo = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
            labelGo.transform.SetParent(go.transform, false);
            var label = labelGo.GetComponent<TextMeshProUGUI>();
            if (uiFont != null)
            {
                label.font = uiFont;
            }

            label.fontSize = 13;
            label.color = Ink;
            label.alignment = TextAlignmentOptions.MidlineLeft;
            Stretch(label.rectTransform);
            label.rectTransform.offsetMin = new Vector2(8, 0);
            label.rectTransform.offsetMax = new Vector2(-8, 0);

            // Minimal template so TMP_Dropdown does not NRE
            var template = new GameObject("Template", typeof(RectTransform), typeof(Image), typeof(ScrollRect));
            template.transform.SetParent(go.transform, false);
            template.SetActive(false);
            var templateRt = template.GetComponent<RectTransform>();
            templateRt.anchorMin = new Vector2(0, 0);
            templateRt.anchorMax = new Vector2(1, 0);
            templateRt.pivot = new Vector2(0.5f, 1);
            templateRt.sizeDelta = new Vector2(0, 120);
            template.GetComponent<Image>().color = Panel;

            var viewport = new GameObject("Viewport", typeof(RectTransform), typeof(Image), typeof(Mask));
            viewport.transform.SetParent(template.transform, false);
            Stretch(viewport.GetComponent<RectTransform>());
            viewport.GetComponent<Image>().color = Color.white;
            viewport.GetComponent<Mask>().showMaskGraphic = false;

            var content = new GameObject("Content", typeof(RectTransform));
            content.transform.SetParent(viewport.transform, false);
            var contentRt = content.GetComponent<RectTransform>();
            contentRt.anchorMin = new Vector2(0, 1);
            contentRt.anchorMax = new Vector2(1, 1);
            contentRt.pivot = new Vector2(0.5f, 1);
            contentRt.sizeDelta = new Vector2(0, 28);

            var item = new GameObject("Item", typeof(RectTransform), typeof(Toggle));
            item.transform.SetParent(content.transform, false);
            var itemRt = item.GetComponent<RectTransform>();
            itemRt.anchorMin = new Vector2(0, 0.5f);
            itemRt.anchorMax = new Vector2(1, 0.5f);
            itemRt.sizeDelta = new Vector2(0, 28);

            var itemBg = new GameObject("Item Background", typeof(RectTransform), typeof(Image));
            itemBg.transform.SetParent(item.transform, false);
            Stretch(itemBg.GetComponent<RectTransform>());
            itemBg.GetComponent<Image>().color = Panel;

            var itemLabel = new GameObject("Item Label", typeof(RectTransform), typeof(TextMeshProUGUI));
            itemLabel.transform.SetParent(item.transform, false);
            var itemTmp = itemLabel.GetComponent<TextMeshProUGUI>();
            if (uiFont != null)
            {
                itemTmp.font = uiFont;
            }

            itemTmp.fontSize = 13;
            itemTmp.color = Ink;
            Stretch(itemTmp.rectTransform);
            itemTmp.rectTransform.offsetMin = new Vector2(8, 0);

            var scroll = template.GetComponent<ScrollRect>();
            scroll.content = contentRt;
            scroll.viewport = viewport.GetComponent<RectTransform>();
            scroll.horizontal = false;

            var dropdown = go.GetComponent<TMP_Dropdown>();
            dropdown.captionText = label;
            dropdown.itemText = itemTmp;
            dropdown.template = templateRt;
            dropdown.ClearOptions();
            dropdown.AddOptions(options);
            dropdown.value = value;
            dropdown.RefreshShownValue();
            if (onChanged != null)
            {
                dropdown.onValueChanged.AddListener(onChanged);
            }

            return dropdown;
        }

        private Button CreateButton(
            Transform parent,
            string name,
            string label,
            Color color,
            float x,
            float y,
            float w,
            float h)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            go.GetComponent<Image>().color = color;
            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(x, y);
            rt.anchorMax = new Vector2(x + w, y + h);
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            var textGo = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI));
            textGo.transform.SetParent(go.transform, false);
            var tmp = textGo.GetComponent<TextMeshProUGUI>();
            if (uiFont != null)
            {
                tmp.font = uiFont;
            }

            tmp.text = label;
            tmp.fontSize = 14;
            tmp.color = Color.white;
            tmp.alignment = TextAlignmentOptions.Center;
            Stretch(tmp.rectTransform);
            return go.GetComponent<Button>();
        }

        private Toggle CreateToggle(Transform parent, string name, string label, float x, float y)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Toggle));
            go.transform.SetParent(parent, false);
            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(x, y);
            rt.anchorMax = new Vector2(0.96f, y + 0.05f);
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            var bg = new GameObject("Background", typeof(RectTransform), typeof(Image));
            bg.transform.SetParent(go.transform, false);
            var bgRt = bg.GetComponent<RectTransform>();
            bgRt.anchorMin = new Vector2(0, 0.15f);
            bgRt.anchorMax = new Vector2(0, 0.85f);
            bgRt.pivot = new Vector2(0, 0.5f);
            bgRt.sizeDelta = new Vector2(22, 22);
            bgRt.anchoredPosition = Vector2.zero;
            bg.GetComponent<Image>().color = new Color(0.1f, 0.12f, 0.15f);

            var check = new GameObject("Checkmark", typeof(RectTransform), typeof(Image));
            check.transform.SetParent(bg.transform, false);
            Stretch(check.GetComponent<RectTransform>());
            check.GetComponent<Image>().color = Accent;

            var labelGo = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
            labelGo.transform.SetParent(go.transform, false);
            var tmp = labelGo.GetComponent<TextMeshProUGUI>();
            if (uiFont != null)
            {
                tmp.font = uiFont;
            }

            tmp.text = label;
            tmp.fontSize = 13;
            tmp.color = Ink;
            var lRt = tmp.rectTransform;
            lRt.anchorMin = new Vector2(0, 0);
            lRt.anchorMax = new Vector2(1, 1);
            lRt.offsetMin = new Vector2(30, 0);
            lRt.offsetMax = Vector2.zero;

            var toggle = go.GetComponent<Toggle>();
            toggle.targetGraphic = bg.GetComponent<Image>();
            toggle.graphic = check.GetComponent<Image>();
            toggle.isOn = false;
            return toggle;
        }
    }
}
