using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using MathMentor.AI;
using MathMentor.Utils;
using UnityEngine;

namespace MathMentor.Audio
{
    // TTS 제공자를 선택해 IAudioOutput으로 노출한다.
    // 기본은 Google Cloud TTS(지연 ~1.4s), Gemini TTS는 Inspector에서 선택 가능.
    public class AudioOutputController : MonoBehaviour, IAudioOutput
    {
        public enum TtsProvider
        {
            GoogleCloud = 0,
            Gemini = 1
        }

        [Header("Provider")]
        [Tooltip("기본 GoogleCloud. Gemini로 바꾸면 Gemini TTS를 사용한다.")]
        [SerializeField] private TtsProvider provider = TtsProvider.GoogleCloud;

        [Header("Managers")]
        [SerializeField] private GoogleCloudTtsManager cloudTtsManager;
        [SerializeField] private GeminiTTSManager ttsManager;

        public bool IsSpeaking =>
            provider == TtsProvider.GoogleCloud
                ? cloudTtsManager != null && cloudTtsManager.IsSpeaking
                : ttsManager != null && ttsManager.IsSpeaking;

        public TtsProvider ActiveProvider => provider;

        public event Action SpeakingStarted;
        public event Action SpeakingFinished;
        public event Action<string> SpeakingFailed;

        private void Awake()
        {
            EnsureManagers();
        }

        private void OnEnable()
        {
            if (cloudTtsManager != null)
            {
                cloudTtsManager.SpeakingStarted += HandleSpeakingStarted;
                cloudTtsManager.SpeakingFinished += HandleSpeakingFinished;
                cloudTtsManager.TtsFailed += HandleTtsFailed;
            }

            if (ttsManager != null)
            {
                ttsManager.SpeakingStarted += HandleSpeakingStarted;
                ttsManager.SpeakingFinished += HandleSpeakingFinished;
                ttsManager.TtsFailed += HandleTtsFailed;
            }
        }

        private void OnDisable()
        {
            if (cloudTtsManager != null)
            {
                cloudTtsManager.SpeakingStarted -= HandleSpeakingStarted;
                cloudTtsManager.SpeakingFinished -= HandleSpeakingFinished;
                cloudTtsManager.TtsFailed -= HandleTtsFailed;
            }

            if (ttsManager != null)
            {
                ttsManager.SpeakingStarted -= HandleSpeakingStarted;
                ttsManager.SpeakingFinished -= HandleSpeakingFinished;
                ttsManager.TtsFailed -= HandleTtsFailed;
            }
        }

        // 런타임에 제공자를 전환한다.
        public void SetProvider(TtsProvider newProvider)
        {
            if (provider == newProvider)
            {
                return;
            }

            StopSpeaking();
            provider = newProvider;
            MmLog.Log(LogChannel.Tts, $"[AudioOutputController] TTS provider switched to {provider}.");
        }

        public void Speak(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            if (provider == TtsProvider.GoogleCloud)
            {
                if (cloudTtsManager == null)
                {
                    string msg = "GoogleCloudTtsManager is not assigned.";
                    MmLog.Warn(LogChannel.Tts, "[AudioOutputController] " + msg);
                    SpeakingFailed?.Invoke(msg);
                    return;
                }

                cloudTtsManager.Speak(text);
                return;
            }

            if (ttsManager == null)
            {
                string msg = "GeminiTTSManager is not assigned.";
                MmLog.Warn(LogChannel.Tts, "[AudioOutputController] " + msg);
                SpeakingFailed?.Invoke(msg);
                return;
            }

            ttsManager.Speak(text);
        }

        public void StopSpeaking()
        {
            cloudTtsManager?.StopSpeaking();
            ttsManager?.StopSpeaking();
        }

        private void EnsureManagers()
        {
            if (cloudTtsManager == null)
            {
                cloudTtsManager = GetComponent<GoogleCloudTtsManager>();
            }

            if (cloudTtsManager == null && provider == TtsProvider.GoogleCloud)
            {
                cloudTtsManager = gameObject.AddComponent<GoogleCloudTtsManager>();
                MmLog.Log(LogChannel.Tts, "[AudioOutputController] Added GoogleCloudTtsManager for the default provider.");
            }

            if (ttsManager == null)
            {
                ttsManager = GetComponent<GeminiTTSManager>();
            }

            if (provider == TtsProvider.Gemini && ttsManager == null)
            {
                MmLog.Warn(LogChannel.Tts, 
                    "[AudioOutputController] GeminiTTSManager not found. " +
                    "Add GeminiTTSManager component or assign it in Inspector.");
            }
        }

        private void HandleSpeakingStarted()
        {
            SpeakingStarted?.Invoke();
        }

        private void HandleSpeakingFinished()
        {
            SpeakingFinished?.Invoke();
        }

        private void HandleTtsFailed(string error)
        {
            SpeakingFailed?.Invoke(error);
        }
    }

    /// <summary>
    /// Gemini Live API (BidiGenerateContent) WebSocket client.
    /// Unity holds the API key; the web shell streams PCM in/out over MathMentorBridge.
    /// </summary>
    public class GeminiLiveManager : MonoBehaviour, IAudioOutput
    {
        private const string WsEndpoint =
            "wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent";

        [Header("Live API")]
        [SerializeField] private string liveModelName = "gemini-2.5-flash-native-audio-preview-12-2025";
        [SerializeField] private string voiceName = "Kore";
        [SerializeField] private GeminiApiKeySource apiKeySource = GeminiApiKeySource.Paid;
        [SerializeField] private bool loadApiKeyFromExternalFile = true;

        private string apiKey;
        private ClientWebSocket socket;
        private CancellationTokenSource cts;
        private readonly ConcurrentQueue<string> outbound = new ConcurrentQueue<string>();
        private readonly ConcurrentQueue<Action> mainThread = new ConcurrentQueue<Action>();
        private volatile bool running;
        private volatile bool setupComplete;
        private volatile bool inputAudioGated;

        public bool IsConnected =>
            running && socket != null && socket.State == WebSocketState.Open;

        public bool IsReady => IsConnected && setupComplete;

        public bool InputAudioGated => inputAudioGated;

        public void SetInputAudioGated(bool gated)
        {
            inputAudioGated = gated;
        }

        public string LiveModelName => liveModelName;

        public event Action SetupComplete;
        public event Action Closed;
        public event Action Interrupted;
        public event Action TurnComplete;
        public event Action<string> Failed;
        public event Action<string> AudioChunkReceived;
        public event Action<string> InputTranscriptReceived;
        public event Action<string> OutputTranscriptReceived;
        public event Action<GeminiLiveToolCall[]> ToolCallsReceived;

        private void Awake()
        {
            ResolveApiKey();
        }

        private void Update()
        {
            while (mainThread.TryDequeue(out Action action))
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    MmLog.Warn(LogChannel.Tts, "[GeminiLiveManager] Main-thread callback failed: " + ex.Message);
                }
            }
        }

        private void OnDestroy()
        {
            Disconnect();
        }

        public void Speak(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            SendText(text);
        }

        public void StopSpeaking()
        {
        }

        public void StartLiveSession()
        {
            Connect(string.Empty);
        }

        public void StopLiveSession()
        {
            Disconnect();
        }

        public void Connect(string systemInstruction)
        {
            ResolveApiKey();
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                Failed?.Invoke("Gemini API key is missing. Add Secrets/gemini_api_key_paid.txt or gemini_api_key.txt.");
                return;
            }

            Disconnect();
            cts = new CancellationTokenSource();
            running = true;
            setupComplete = false;
            inputAudioGated = false;
            CancellationToken token = cts.Token;
            string instruction = systemInstruction ?? string.Empty;
            string model = liveModelName;
            string voice = voiceName;
            Task.Run(() => RunSessionAsync(model, voice, instruction, token));
            MmLog.Log(LogChannel.Tts, $"[GeminiLiveManager] Connecting model={model} voice={voice}");
        }

        public void Disconnect()
        {
            running = false;
            setupComplete = false;
            inputAudioGated = false;
            try
            {
                cts?.Cancel();
            }
            catch (Exception)
            {
            }

            try
            {
                socket?.Abort();
            }
            catch (Exception)
            {
            }

            cts?.Dispose();
            cts = null;
            socket = null;
            while (outbound.TryDequeue(out _))
            {
            }
        }

        public void SendPcm16k(byte[] pcm)
        {
            if (!IsReady || inputAudioGated || pcm == null || pcm.Length < 2)
            {
                return;
            }

            outbound.Enqueue(GeminiLiveJson.RealtimeAudio(Convert.ToBase64String(pcm)));
        }

        public void SendText(string text)
        {
            if (!IsReady || string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            outbound.Enqueue(GeminiLiveJson.RealtimeText(text.Trim()));
        }

        public void SendJpeg(string base64Jpeg)
        {
            SendPaperImage(base64Jpeg, null, requestResponse: false);
        }

        /// <summary>Send paper JPEG plus optional hint, optionally asking the model to respond.</summary>
        public void SendPaperImage(string base64Jpeg, string hintText, bool requestResponse = true)
        {
            if (!IsReady || string.IsNullOrWhiteSpace(base64Jpeg))
            {
                return;
            }

            outbound.Enqueue(GeminiLiveJson.RealtimeJpeg(base64Jpeg));
            string hint = string.IsNullOrWhiteSpace(hintText)
                ? "보이는 수학 문제로 바로 지도를 시작하세요. 확인·인사·준비 묻기 금지. (A)/(B) 첫 행동 하나만. saveNote로 summary와 concept 저장."
                : hintText.Trim();
            outbound.Enqueue(GeminiLiveJson.RealtimeText(hint));
            MmLog.Log(
                LogChannel.Paper,
                $"[GeminiLiveManager] paper image queued chars≈{base64Jpeg.Length} respond={requestResponse}");
        }

        /// <summary>Send face snapshot JPEG plus hint (Live only).</summary>
        public void SendFaceImage(string base64Jpeg, string hintText, bool requestResponse = false)
        {
            if (!IsReady || string.IsNullOrWhiteSpace(base64Jpeg))
            {
                return;
            }

            string data = base64Jpeg.Trim();
            if (data.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                int comma = data.IndexOf(',');
                if (comma >= 0)
                {
                    data = data.Substring(comma + 1);
                }
            }

            outbound.Enqueue(GeminiLiveJson.RealtimeJpeg(data));
            string hint = string.IsNullOrWhiteSpace(hintText)
                ? TutorPromptCatalog.BuildLiveFaceSnapshotHint("manual", string.Empty, 0f)
                : hintText.Trim();
            outbound.Enqueue(GeminiLiveJson.RealtimeText(hint));
            MmLog.Log(
                LogChannel.Face,
                $"[GeminiLiveManager] face snapshot queued chars≈{data.Length} respond={requestResponse}");
        }

        /// <summary>Resume/history: seed prior turns via clientContent (no response).</summary>
        public void SeedConversationHistory(IReadOnlyList<ChatMessage> messages)
        {
            if (!IsReady || messages == null || messages.Count == 0)
            {
                return;
            }

            outbound.Enqueue(GeminiLiveJson.HistorySeed(messages));
            MmLog.Log(LogChannel.Turn, $"[GeminiLiveManager] history seed queued items={messages.Count}");
        }

        public void SendToolResponses(GeminiLiveToolResult[] results)
        {
            if (!IsReady || results == null || results.Length == 0)
            {
                return;
            }

            outbound.Enqueue(GeminiLiveJson.ToolResponse(results));
        }

        private void ResolveApiKey()
        {
            if (!loadApiKeyFromExternalFile)
            {
                return;
            }

            string loaded = GeminiConfigLoader.LoadApiKey(apiKeySource);
            if (string.IsNullOrWhiteSpace(loaded))
            {
                GeminiApiKeySource fallback = apiKeySource == GeminiApiKeySource.Paid
                    ? GeminiApiKeySource.Free
                    : GeminiApiKeySource.Paid;
                loaded = GeminiConfigLoader.LoadApiKey(fallback);
                if (!string.IsNullOrWhiteSpace(loaded))
                {
                    MmLog.Log(LogChannel.Tts, $"[GeminiLiveManager] Using fallback {fallback} API key.");
                }
            }

            if (!string.IsNullOrWhiteSpace(loaded))
            {
                apiKey = loaded;
            }
        }

        private async Task RunSessionAsync(string model, string voice, string instruction, CancellationToken token)
        {
            ClientWebSocket ws = new ClientWebSocket();
            socket = ws;
            try
            {
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                Uri uri = new Uri(WsEndpoint + "?key=" + Uri.EscapeDataString(apiKey));
                await ws.ConnectAsync(uri, token).ConfigureAwait(false);
                outbound.Enqueue(GeminiLiveJson.Setup(model, voice, instruction));
                Task send = SendPumpAsync(ws, token);
                Task receive = ReceivePumpAsync(ws, token);
                await Task.WhenAny(send, receive).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                {
                    string message = ex.Message;
                    Enqueue(() => Failed?.Invoke(message));
                    MmLog.Error("[GeminiLiveManager] Session failed: " + message);
                }
            }
            finally
            {
                running = false;
                setupComplete = false;
                try
                {
                    if (ws.State == WebSocketState.Open || ws.State == WebSocketState.CloseReceived)
                    {
                        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None)
                            .ConfigureAwait(false);
                    }
                }
                catch (Exception)
                {
                }

                ws.Dispose();
                if (ReferenceEquals(socket, ws))
                {
                    socket = null;
                }

                Enqueue(() => Closed?.Invoke());
            }
        }

        private async Task SendPumpAsync(ClientWebSocket ws, CancellationToken token)
        {
            while (!token.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                if (outbound.TryDequeue(out string json))
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(json);
                    await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, token)
                        .ConfigureAwait(false);
                    continue;
                }

                await Task.Delay(8, token).ConfigureAwait(false);
            }
        }

        private async Task ReceivePumpAsync(ClientWebSocket ws, CancellationToken token)
        {
            byte[] buffer = new byte[256 * 1024];
            using MemoryStream assemble = new MemoryStream();
            while (!token.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                WebSocketReceiveResult result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), token)
                    .ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }

                assemble.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage)
                {
                    continue;
                }

                string json = Encoding.UTF8.GetString(assemble.GetBuffer(), 0, (int)assemble.Length);
                assemble.SetLength(0);
                HandleServerMessage(json);
            }
        }

        private void HandleServerMessage(string json)
        {
            if (string.IsNullOrEmpty(json))
            {
                return;
            }

            if (!setupComplete && GeminiLiveJson.IsSetupComplete(json))
            {
                setupComplete = true;
                Enqueue(() => SetupComplete?.Invoke());
                MmLog.Log(LogChannel.Tts, "[GeminiLiveManager] setupComplete");
                return;
            }

            if (GeminiLiveJson.IsInterrupted(json))
            {
                Enqueue(() => Interrupted?.Invoke());
            }

            GeminiLiveJson.CollectAudioBase64(json, out string[] audioChunks);
            if (audioChunks != null)
            {
                for (int i = 0; i < audioChunks.Length; i++)
                {
                    string chunk = audioChunks[i];
                    Enqueue(() => AudioChunkReceived?.Invoke(chunk));
                }
            }

            if (GeminiLiveJson.TryExtractTranscript(json, "inputTranscription", "input_transcription", out string input))
            {
                Enqueue(() => InputTranscriptReceived?.Invoke(input));
            }

            if (GeminiLiveJson.TryExtractTranscript(json, "outputTranscription", "output_transcription", out string output))
            {
                Enqueue(() => OutputTranscriptReceived?.Invoke(output));
            }

            if (GeminiLiveJson.IsTurnComplete(json))
            {
                Enqueue(() => TurnComplete?.Invoke());
            }

            GeminiLiveToolCall[] toolCalls = GeminiLiveJson.ParseToolCalls(json);
            if (toolCalls != null && toolCalls.Length > 0)
            {
                Enqueue(() => ToolCallsReceived?.Invoke(toolCalls));
            }

            if (json.IndexOf("goAway", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                MmLog.Warn(LogChannel.Tts, "[GeminiLiveManager] Server sent goAway — session will close soon.");
            }
        }

        private void Enqueue(Action action)
        {
            if (action != null)
            {
                mainThread.Enqueue(action);
            }
        }
    }

    public sealed class GeminiLiveToolCall
    {
        public string Id = string.Empty;
        public string Name = string.Empty;
        public string ArgsJson = "{}";
    }

    public sealed class GeminiLiveToolResult
    {
        public string Id = string.Empty;
        public string Name = string.Empty;
        public string ResponseJson = "{\"ok\":true}";
    }

    internal static class GeminiLiveJson
    {
        public static string Setup(string modelName, string voice, string systemInstruction)
        {
            string model = modelName ?? string.Empty;
            if (!model.StartsWith("models/", StringComparison.Ordinal))
            {
                model = "models/" + model.Trim();
            }

            var sb = new StringBuilder(1024 + (systemInstruction?.Length ?? 0));
            sb.Append("{\"setup\":{");
            sb.Append("\"model\":\"").Append(GeminiJsonParser.Escape(model)).Append("\",");
            sb.Append("\"generationConfig\":{");
            sb.Append("\"responseModalities\":[\"AUDIO\"],");
            sb.Append("\"speechConfig\":{\"voiceConfig\":{\"prebuiltVoiceConfig\":{\"voiceName\":\"");
            sb.Append(GeminiJsonParser.Escape(string.IsNullOrWhiteSpace(voice) ? "Kore" : voice));
            sb.Append("\"}}}}");
            if (!string.IsNullOrWhiteSpace(systemInstruction))
            {
                sb.Append(",\"systemInstruction\":{\"parts\":[{\"text\":\"");
                sb.Append(GeminiJsonParser.Escape(systemInstruction));
                sb.Append("\"}]}");
            }

            sb.Append(",\"inputAudioTranscription\":{},\"outputAudioTranscription\":{}");
            sb.Append(",\"realtimeInputConfig\":{\"automaticActivityDetection\":{");
            sb.Append("\"disabled\":false,");
            sb.Append("\"startOfSpeechSensitivity\":\"START_SENSITIVITY_HIGH\",");
            sb.Append("\"endOfSpeechSensitivity\":\"END_SENSITIVITY_HIGH\",");
            sb.Append("\"prefixPaddingMs\":200,\"silenceDurationMs\":500}}");
            sb.Append(",\"tools\":[");
            sb.Append(BuildTutorToolsJson());
            sb.Append("]");
            sb.Append("}}");
            return sb.ToString();
        }

        private static string BuildTutorToolsJson()
        {
            return
                "{\"functionDeclarations\":[" +
                "{" +
                "\"name\":\"saveNote\"," +
                "\"description\":\"선생님 노트(학습 기록)를 저장한다. 학생에게 말할 내용이 아니라 내부 기록용. 매 턴 핵심 지도 내용을 짧게 남긴다.\"," +
                "\"parameters\":{\"type\":\"object\",\"properties\":{" +
                "\"note\":{\"type\":\"string\",\"description\":\"한국어 한두 문장의 선생님 노트\"}," +
                "\"summary\":{\"type\":\"string\",\"description\":\"문제 요약(수식·과제). 새 문제일 때\"}," +
                "\"concept\":{\"type\":\"string\",\"description\":\"짧은 단원/개념 라벨\"}" +
                "},\"required\":[\"note\"]}" +
                "}," +
                "{" +
                "\"name\":\"setEmotion\"," +
                "\"description\":\"아바타 표정을 바꾼다.\"," +
                "\"parameters\":{\"type\":\"object\",\"properties\":{" +
                "\"emotion\":{\"type\":\"string\",\"description\":\"idle|thinking|teaching|happy|concerned|angry\"," +
                "\"enum\":[\"idle\",\"thinking\",\"teaching\",\"happy\",\"concerned\",\"angry\"]}" +
                "},\"required\":[\"emotion\"]}" +
                "}," +
                "{" +
                "\"name\":\"markCompleted\"," +
                "\"description\":\"학생이 최종 정답을 맞혀 세션을 끝낼 때만 호출한다.\"," +
                "\"parameters\":{\"type\":\"object\",\"properties\":{" +
                "\"finalAnswer\":{\"type\":\"string\",\"description\":\"학생이 맞힌 최종 답\"}" +
                "}}" +
                "}" +
                "]}";
        }

        public static string RealtimeAudio(string base64Pcm)
        {
            return "{\"realtimeInput\":{\"audio\":{\"mimeType\":\"audio/pcm;rate=16000\",\"data\":\"" +
                   base64Pcm + "\"}}}";
        }

        public static string RealtimeText(string text)
        {
            return "{\"realtimeInput\":{\"text\":\"" + GeminiJsonParser.Escape(text) + "\"}}";
        }

        public static string RealtimeJpeg(string base64Jpeg)
        {
            return "{\"realtimeInput\":{\"video\":{\"mimeType\":\"image/jpeg\",\"data\":\"" +
                   base64Jpeg + "\"}}}";
        }

        public static string HistorySeed(IReadOnlyList<ChatMessage> messages)
        {
            var sb = new StringBuilder(512);
            sb.Append("{\"clientContent\":{\"turns\":[");
            bool first = true;
            for (int i = 0; i < messages.Count; i++)
            {
                ChatMessage msg = messages[i];
                if (msg == null || string.IsNullOrWhiteSpace(msg.Text))
                {
                    continue;
                }

                string role = (msg.Role ?? string.Empty).Trim().ToLowerInvariant();
                if (role == "model")
                {
                    role = "model";
                }
                else if (role != "user")
                {
                    continue;
                }

                if (!first)
                {
                    sb.Append(',');
                }

                first = false;
                sb.Append("{\"role\":\"").Append(role).Append("\",\"parts\":[{\"text\":\"");
                sb.Append(GeminiJsonParser.Escape(msg.Text.Trim()));
                sb.Append("\"}]}");
            }

            sb.Append("],\"turnComplete\":true}}");
            return sb.ToString();
        }

        public static string ToolResponse(GeminiLiveToolResult[] results)
        {
            var sb = new StringBuilder(128 + results.Length * 96);
            sb.Append("{\"toolResponse\":{\"functionResponses\":[");
            for (int i = 0; i < results.Length; i++)
            {
                if (i > 0)
                {
                    sb.Append(',');
                }

                GeminiLiveToolResult r = results[i] ?? new GeminiLiveToolResult();
                string responseJson = string.IsNullOrWhiteSpace(r.ResponseJson) ? "{\"ok\":true}" : r.ResponseJson;
                sb.Append("{\"id\":\"").Append(GeminiJsonParser.Escape(r.Id ?? string.Empty)).Append("\",");
                sb.Append("\"name\":\"").Append(GeminiJsonParser.Escape(r.Name ?? string.Empty)).Append("\",");
                sb.Append("\"response\":").Append(responseJson).Append('}');
            }

            sb.Append("]}}");
            return sb.ToString();
        }

        public static bool IsSetupComplete(string json)
        {
            return IndexOfKey(json, "setupComplete") >= 0 || IndexOfKey(json, "setup_complete") >= 0;
        }

        public static bool IsInterrupted(string json)
        {
            return HasTrueFlag(json, "interrupted");
        }

        public static bool IsTurnComplete(string json)
        {
            return HasTrueFlag(json, "turnComplete") || HasTrueFlag(json, "turn_complete");
        }

        public static GeminiLiveToolCall[] ParseToolCalls(string json)
        {
            if (string.IsNullOrEmpty(json))
            {
                return Array.Empty<GeminiLiveToolCall>();
            }

            int toolAt = IndexOfKey(json, "toolCall");
            if (toolAt < 0)
            {
                toolAt = IndexOfKey(json, "tool_call");
            }

            if (toolAt < 0)
            {
                return Array.Empty<GeminiLiveToolCall>();
            }

            int arrKey = json.IndexOf("\"functionCalls\"", toolAt, StringComparison.OrdinalIgnoreCase);
            if (arrKey < 0)
            {
                arrKey = json.IndexOf("\"function_calls\"", toolAt, StringComparison.OrdinalIgnoreCase);
            }

            if (arrKey < 0)
            {
                return Array.Empty<GeminiLiveToolCall>();
            }

            int bracket = json.IndexOf('[', arrKey);
            if (bracket < 0)
            {
                return Array.Empty<GeminiLiveToolCall>();
            }

            int end = FindMatchingBracket(json, bracket);
            if (end < 0)
            {
                return Array.Empty<GeminiLiveToolCall>();
            }

            string arrayBody = json.Substring(bracket + 1, end - bracket - 1);
            var list = new System.Collections.Generic.List<GeminiLiveToolCall>(2);
            int i = 0;
            while (i < arrayBody.Length)
            {
                int objStart = arrayBody.IndexOf('{', i);
                if (objStart < 0)
                {
                    break;
                }

                int objEnd = FindMatchingBrace(arrayBody, objStart);
                if (objEnd < 0)
                {
                    break;
                }

                string obj = arrayBody.Substring(objStart, objEnd - objStart + 1);
                TryExtractJsonStringValue(obj, "id", out string id);
                TryExtractJsonStringValue(obj, "name", out string name);
                string argsJson = "{}";
                int argsAt = IndexOfKey(obj, "args");
                if (argsAt < 0)
                {
                    argsAt = IndexOfKey(obj, "arguments");
                }

                if (argsAt >= 0)
                {
                    int brace = obj.IndexOf('{', argsAt);
                    if (brace >= 0)
                    {
                        int argsEnd = FindMatchingBrace(obj, brace);
                        if (argsEnd > brace)
                        {
                            argsJson = obj.Substring(brace, argsEnd - brace + 1);
                        }
                    }
                }

                if (!string.IsNullOrEmpty(name))
                {
                    list.Add(new GeminiLiveToolCall
                    {
                        Id = id ?? string.Empty,
                        Name = name,
                        ArgsJson = argsJson
                    });
                }

                i = objEnd + 1;
            }

            return list.Count == 0 ? Array.Empty<GeminiLiveToolCall>() : list.ToArray();
        }

        public static bool TryGetArgString(string argsJson, string key, out string value)
        {
            return TryExtractJsonStringValue(argsJson ?? "{}", key, out value) && !string.IsNullOrEmpty(value);
        }

        public static void CollectAudioBase64(string json, out string[] chunks)
        {
            chunks = Array.Empty<string>();
            if (json.IndexOf("audio/pcm", StringComparison.OrdinalIgnoreCase) < 0 &&
                json.IndexOf("inlineData", StringComparison.OrdinalIgnoreCase) < 0 &&
                json.IndexOf("inline_data", StringComparison.OrdinalIgnoreCase) < 0)
            {
                return;
            }

            var list = new System.Collections.Generic.List<string>(2);
            int searchFrom = 0;
            while (searchFrom < json.Length)
            {
                int dataAt = json.IndexOf("\"data\":\"", searchFrom, StringComparison.Ordinal);
                if (dataAt < 0)
                {
                    dataAt = json.IndexOf("\"data\": \"", searchFrom, StringComparison.Ordinal);
                    if (dataAt < 0)
                    {
                        break;
                    }
                }

                int windowStart = Math.Max(0, dataAt - 160);
                string around = json.Substring(windowStart, dataAt - windowStart);
                bool looksAudio =
                    around.IndexOf("inlineData", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    around.IndexOf("inline_data", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    around.IndexOf("audio/pcm", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!looksAudio)
                {
                    searchFrom = dataAt + 8;
                    continue;
                }

                if (!TryReadJsonString(json, dataAt, out string value, out int end))
                {
                    break;
                }

                if (!string.IsNullOrEmpty(value) && value.Length > 32)
                {
                    list.Add(value);
                }

                searchFrom = end;
            }

            if (list.Count > 0)
            {
                chunks = list.ToArray();
            }
        }

        public static bool TryExtractTranscript(string json, string camelKey, string snakeKey, out string text)
        {
            text = null;
            int blockAt = IndexOfKey(json, camelKey);
            if (blockAt < 0)
            {
                blockAt = IndexOfKey(json, snakeKey);
            }

            if (blockAt < 0)
            {
                return false;
            }

            int brace = json.IndexOf('{', blockAt);
            if (brace < 0)
            {
                return false;
            }

            int end = FindMatchingBrace(json, brace);
            if (end < 0)
            {
                end = Math.Min(json.Length, brace + 512);
            }

            string block = json.Substring(brace, end - brace + 1);
            return TryExtractJsonStringValue(block, "text", out text) && !string.IsNullOrEmpty(text);
        }

        private static bool HasTrueFlag(string json, string key)
        {
            string a = "\"" + key + "\":true";
            string b = "\"" + key + "\": true";
            return json.IndexOf(a, StringComparison.OrdinalIgnoreCase) >= 0 ||
                   json.IndexOf(b, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static int IndexOfKey(string json, string key)
        {
            return json.IndexOf("\"" + key + "\"", StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryExtractJsonStringValue(string json, string key, out string value)
        {
            value = null;
            int at = json.IndexOf("\"" + key + "\":\"", StringComparison.Ordinal);
            if (at < 0)
            {
                at = json.IndexOf("\"" + key + "\": \"", StringComparison.Ordinal);
                if (at < 0)
                {
                    return false;
                }
            }

            return TryReadJsonString(json, at, out value, out _);
        }

        private static bool TryReadJsonString(string json, int keyOrDataIndex, out string value, out int endIndex)
        {
            value = null;
            endIndex = keyOrDataIndex;
            int colon = json.IndexOf(':', keyOrDataIndex);
            if (colon < 0)
            {
                return false;
            }

            int q = json.IndexOf('"', colon + 1);
            if (q < 0)
            {
                return false;
            }

            var sb = new StringBuilder();
            for (int i = q + 1; i < json.Length; i++)
            {
                char c = json[i];
                if (c == '\\' && i + 1 < json.Length)
                {
                    char n = json[i + 1];
                    if (n == '"' || n == '\\' || n == '/')
                    {
                        sb.Append(n);
                    }
                    else if (n == 'n')
                    {
                        sb.Append('\n');
                    }
                    else if (n == 'r')
                    {
                        sb.Append('\r');
                    }
                    else if (n == 't')
                    {
                        sb.Append('\t');
                    }
                    else
                    {
                        sb.Append(n);
                    }

                    i++;
                    continue;
                }

                if (c == '"')
                {
                    value = sb.ToString();
                    endIndex = i + 1;
                    return true;
                }

                sb.Append(c);
            }

            return false;
        }

        private static int FindMatchingBrace(string json, int openIndex)
        {
            int depth = 0;
            bool inString = false;
            for (int i = openIndex; i < json.Length; i++)
            {
                char c = json[i];
                if (c == '\\' && inString)
                {
                    i++;
                    continue;
                }

                if (c == '"')
                {
                    inString = !inString;
                    continue;
                }

                if (inString)
                {
                    continue;
                }

                if (c == '{')
                {
                    depth++;
                }
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        return i;
                    }
                }
            }

            return -1;
        }

        private static int FindMatchingBracket(string json, int openIndex)
        {
            int depth = 0;
            bool inString = false;
            for (int i = openIndex; i < json.Length; i++)
            {
                char c = json[i];
                if (c == '\\' && inString)
                {
                    i++;
                    continue;
                }

                if (c == '"')
                {
                    inString = !inString;
                    continue;
                }

                if (inString)
                {
                    continue;
                }

                if (c == '[')
                {
                    depth++;
                }
                else if (c == ']')
                {
                    depth--;
                    if (depth == 0)
                    {
                        return i;
                    }
                }
            }

            return -1;
        }
    }
}
