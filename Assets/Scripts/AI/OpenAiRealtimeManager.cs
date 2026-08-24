using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using MathMentor.AI;
using MathMentor.Audio;
using MathMentor.Utils;
using UnityEngine;

namespace MathMentor.AI
{
    /// <summary>
    /// OpenAI Realtime API WebSocket client.
    /// Unity holds the API key; the web shell streams PCM in/out over MathMentorBridge
    /// (same path as GeminiLiveManager).
    /// </summary>
    public class OpenAiRealtimeManager : MonoBehaviour, IAudioOutput
    {
        private const string DefaultModel = "gpt-realtime";
        private const string DefaultVoice = "alloy";
        private const string KeyFileName = "openai_api_key.txt";
        private const string SecretsFolderName = "Secrets";

        [Header("Realtime API")]
        [SerializeField] private string realtimeModelName = DefaultModel;
        [SerializeField] private string voiceName = DefaultVoice;
        [SerializeField] private bool loadApiKeyFromExternalFile = true;
        [Tooltip("Web mic is 16 kHz; Realtime expects 24 kHz pcm16 — upsample when true.")]
        [SerializeField] private bool upsampleMic16kTo24k = true;

        private string apiKey;
        private ClientWebSocket socket;
        private CancellationTokenSource cts;
        private readonly ConcurrentQueue<string> outbound = new ConcurrentQueue<string>();
        private readonly ConcurrentQueue<Action> mainThread = new ConcurrentQueue<Action>();
        private volatile bool running;
        private volatile bool sessionReady;
        private volatile bool responseInFlight;
        private volatile bool inputAudioGated;

        public bool IsConnected =>
            running && socket != null && socket.State == WebSocketState.Open;

        public bool IsReady => IsConnected && sessionReady;

        public bool InputAudioGated => inputAudioGated;

        public void SetInputAudioGated(bool gated)
        {
            inputAudioGated = gated;
        }

        public string LiveModelName => realtimeModelName;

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
                    MmLog.Warn(LogChannel.Tts, "[OpenAiRealtimeManager] Main-thread callback failed: " + ex.Message);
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
            if (!IsReady || !responseInFlight)
            {
                return;
            }

            outbound.Enqueue("{\"type\":\"response.cancel\"}");
            responseInFlight = false;
        }

        public void Connect(string systemInstruction)
        {
            ResolveApiKey();
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                Failed?.Invoke("OpenAI API key is missing. Add Secrets/openai_api_key.txt.");
                return;
            }

            Disconnect();
            cts = new CancellationTokenSource();
            running = true;
            sessionReady = false;
            responseInFlight = false;
            inputAudioGated = false;
            CancellationToken token = cts.Token;
            string instruction = systemInstruction ?? string.Empty;
            string model = string.IsNullOrWhiteSpace(realtimeModelName) ? DefaultModel : realtimeModelName.Trim();
            string voice = string.IsNullOrWhiteSpace(voiceName) ? DefaultVoice : voiceName.Trim();
            Task.Run(() => RunSessionAsync(model, voice, instruction, token));
            MmLog.Log(LogChannel.Tts, $"[OpenAiRealtimeManager] Connecting model={model} voice={voice}");
        }

        public void Disconnect()
        {
            running = false;
            sessionReady = false;
            responseInFlight = false;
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

            byte[] payload = upsampleMic16kTo24k ? UpsamplePcm16kTo24k(pcm) : pcm;
            string b64 = Convert.ToBase64String(payload);
            outbound.Enqueue("{\"type\":\"input_audio_buffer.append\",\"audio\":\"" + b64 + "\"}");
        }

        public void SendText(string text, bool requestResponse = true)
        {
            if (!IsReady || string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            string escaped = GeminiJsonParser.Escape(text.Trim());
            outbound.Enqueue(
                "{\"type\":\"conversation.item.create\",\"item\":{" +
                "\"type\":\"message\",\"role\":\"user\",\"content\":[{" +
                "\"type\":\"input_text\",\"text\":\"" + escaped + "\"}]}}");
            if (requestResponse)
            {
                outbound.Enqueue("{\"type\":\"response.create\"}");
            }
        }

        public void SendJpeg(string base64Jpeg)
        {
            SendPaperImage(base64Jpeg, null, requestResponse: false);
        }

        /// <summary>Resume/history: seed prior turns as conversation items (no response).</summary>
        public void SeedConversationHistory(IReadOnlyList<ChatMessage> messages)
        {
            if (!IsReady || messages == null || messages.Count == 0)
            {
                return;
            }

            for (int i = 0; i < messages.Count; i++)
            {
                ChatMessage msg = messages[i];
                if (msg == null || string.IsNullOrWhiteSpace(msg.Text))
                {
                    continue;
                }

                string role = NormalizeHistoryRole(msg.Role);
                if (role == null)
                {
                    continue;
                }

                string escaped = GeminiJsonParser.Escape(msg.Text.Trim());
                string contentType = role == "assistant" ? "output_text" : "input_text";
                outbound.Enqueue(
                    "{\"type\":\"conversation.item.create\",\"item\":{" +
                    "\"type\":\"message\",\"role\":\"" + role + "\",\"content\":[{" +
                    "\"type\":\"" + contentType + "\",\"text\":\"" + escaped + "\"}]}}");
            }

            MmLog.Log(LogChannel.Turn, $"[OpenAiRealtimeManager] history seed queued items={messages.Count}");
        }

        private static string NormalizeHistoryRole(string role)
        {
            if (string.IsNullOrWhiteSpace(role))
            {
                return null;
            }

            string r = role.Trim().ToLowerInvariant();
            if (r == "user")
            {
                return "user";
            }

            if (r == "model" || r == "assistant")
            {
                return "assistant";
            }

            return null;
        }

        /// <summary>Send paper JPEG plus optional hint, optionally asking the model to respond.</summary>
        public void SendPaperImage(string base64Jpeg, string hintText, bool requestResponse = true)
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

            string hint = string.IsNullOrWhiteSpace(hintText)
                ? "보이는 수학 문제로 바로 지도를 시작하세요. 확인·인사·준비 묻기 금지. (A)/(B) 첫 행동 하나만. saveNote로 summary와 concept 저장."
                : hintText.Trim();
            string escapedHint = GeminiJsonParser.Escape(hint);

            outbound.Enqueue(
                "{\"type\":\"conversation.item.create\",\"item\":{" +
                "\"type\":\"message\",\"role\":\"user\",\"content\":[" +
                "{\"type\":\"input_image\",\"image_url\":\"data:image/jpeg;base64," + data + "\"}," +
                "{\"type\":\"input_text\",\"text\":\"" + escapedHint + "\"}" +
                "]}}");

            if (requestResponse)
            {
                outbound.Enqueue("{\"type\":\"response.create\"}");
            }

            MmLog.Log(
                LogChannel.Paper,
                $"[OpenAiRealtimeManager] paper image queued chars≈{data.Length} respond={requestResponse}");
        }

        /// <summary>Send face snapshot JPEG plus hint (Live only). Does not trigger response by default.</summary>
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

            string hint = string.IsNullOrWhiteSpace(hintText)
                ? TutorPromptCatalog.BuildLiveFaceSnapshotHint("manual", string.Empty, 0f)
                : hintText.Trim();
            string escapedHint = GeminiJsonParser.Escape(hint);

            outbound.Enqueue(
                "{\"type\":\"conversation.item.create\",\"item\":{" +
                "\"type\":\"message\",\"role\":\"user\",\"content\":[" +
                "{\"type\":\"input_image\",\"image_url\":\"data:image/jpeg;base64," + data + "\"}," +
                "{\"type\":\"input_text\",\"text\":\"" + escapedHint + "\"}" +
                "]}}");

            if (requestResponse)
            {
                outbound.Enqueue("{\"type\":\"response.create\"}");
            }

            MmLog.Log(
                LogChannel.Face,
                $"[OpenAiRealtimeManager] face snapshot queued chars≈{data.Length} respond={requestResponse}");
        }

        public void SendToolResponses(GeminiLiveToolResult[] results)
        {
            if (!IsReady || results == null || results.Length == 0)
            {
                return;
            }

            for (int i = 0; i < results.Length; i++)
            {
                GeminiLiveToolResult r = results[i] ?? new GeminiLiveToolResult();
                string callId = GeminiJsonParser.Escape(r.Id ?? string.Empty);
                string output = string.IsNullOrWhiteSpace(r.ResponseJson) ? "{\"ok\":true}" : r.ResponseJson;
                outbound.Enqueue(
                    "{\"type\":\"conversation.item.create\",\"item\":{" +
                    "\"type\":\"function_call_output\",\"call_id\":\"" + callId + "\"," +
                    "\"output\":\"" + GeminiJsonParser.Escape(output) + "\"}}");
            }

            outbound.Enqueue("{\"type\":\"response.create\"}");
        }

        private void ResolveApiKey()
        {
            if (!loadApiKeyFromExternalFile)
            {
                return;
            }

            string loaded = LoadApiKeyFromFile();
            if (!string.IsNullOrWhiteSpace(loaded))
            {
                apiKey = loaded;
            }
        }

        private static string LoadApiKeyFromFile()
        {
            string projectSecretsPath = Path.GetFullPath(
                Path.Combine(Application.dataPath, "..", SecretsFolderName, KeyFileName));
            if (File.Exists(projectSecretsPath))
            {
                return File.ReadAllText(projectSecretsPath).Trim();
            }

            string streaming = Path.Combine(Application.streamingAssetsPath, KeyFileName);
            if (File.Exists(streaming))
            {
                return File.ReadAllText(streaming).Trim();
            }

            return string.Empty;
        }

        private async Task RunSessionAsync(string model, string voice, string instruction, CancellationToken token)
        {
            ClientWebSocket ws = new ClientWebSocket();
            socket = ws;
            try
            {
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                ws.Options.SetRequestHeader("Authorization", "Bearer " + apiKey);
                Uri uri = new Uri("wss://api.openai.com/v1/realtime?model=" + Uri.EscapeDataString(model));
                await ws.ConnectAsync(uri, token).ConfigureAwait(false);
                outbound.Enqueue(OpenAiRealtimeJson.SessionUpdate(voice, instruction));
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
                    MmLog.Error("[OpenAiRealtimeManager] Session failed: " + message);
                }
            }
            finally
            {
                running = false;
                sessionReady = false;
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

                try
                {
                    ws.Dispose();
                }
                catch (Exception)
                {
                }

                if (socket == ws)
                {
                    socket = null;
                }

                Enqueue(() => Closed?.Invoke());
            }
        }

        private async Task SendPumpAsync(ClientWebSocket ws, CancellationToken token)
        {
            while (!token.IsCancellationRequested && running && ws.State == WebSocketState.Open)
            {
                if (!outbound.TryDequeue(out string json))
                {
                    await Task.Delay(8, token).ConfigureAwait(false);
                    continue;
                }

                byte[] bytes = Encoding.UTF8.GetBytes(json);
                await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, token)
                    .ConfigureAwait(false);
            }
        }

        private async Task ReceivePumpAsync(ClientWebSocket ws, CancellationToken token)
        {
            var buffer = new byte[64 * 1024];
            var assemble = new MemoryStream();
            while (!token.IsCancellationRequested && running && ws.State == WebSocketState.Open)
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

            string type = OpenAiRealtimeJson.ExtractType(json);
            if (string.IsNullOrEmpty(type))
            {
                return;
            }

            if (string.Equals(type, "session.updated", StringComparison.OrdinalIgnoreCase))
            {
                if (!sessionReady)
                {
                    sessionReady = true;
                    Enqueue(() => SetupComplete?.Invoke());
                    MmLog.Log(LogChannel.Tts, "[OpenAiRealtimeManager] session.updated → ready");
                }

                return;
            }

            if (string.Equals(type, "session.created", StringComparison.OrdinalIgnoreCase))
            {
                MmLog.Log(LogChannel.Tts, "[OpenAiRealtimeManager] session.created");
                return;
            }

            if (string.Equals(type, "error", StringComparison.OrdinalIgnoreCase))
            {
                string message = OpenAiRealtimeJson.ExtractErrorMessage(json) ?? "OpenAI Realtime error";
                if (IsBenignRealtimeError(message))
                {
                    MmLog.Warn(LogChannel.Tts, "[OpenAiRealtimeManager] " + message);
                    return;
                }

                Enqueue(() => Failed?.Invoke(message));
                MmLog.Error("[OpenAiRealtimeManager] " + message);
                return;
            }

            if (string.Equals(type, "input_audio_buffer.speech_started", StringComparison.OrdinalIgnoreCase))
            {
                if (responseInFlight)
                {
                    outbound.Enqueue("{\"type\":\"response.cancel\"}");
                    responseInFlight = false;
                    Enqueue(() => Interrupted?.Invoke());
                }

                return;
            }

            if (string.Equals(type, "response.created", StringComparison.OrdinalIgnoreCase))
            {
                responseInFlight = true;
                return;
            }

            if (string.Equals(type, "response.audio.delta", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(type, "response.output_audio.delta", StringComparison.OrdinalIgnoreCase))
            {
                if (OpenAiRealtimeJson.TryExtractStringField(json, "delta", out string delta) &&
                    !string.IsNullOrEmpty(delta))
                {
                    Enqueue(() => AudioChunkReceived?.Invoke(delta));
                }

                return;
            }

            if (string.Equals(type, "response.audio_transcript.delta", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(type, "response.output_audio_transcript.delta", StringComparison.OrdinalIgnoreCase))
            {
                if (OpenAiRealtimeJson.TryExtractStringField(json, "delta", out string piece) &&
                    !string.IsNullOrEmpty(piece))
                {
                    Enqueue(() => OutputTranscriptReceived?.Invoke(piece));
                }

                return;
            }

            if (string.Equals(type, "conversation.item.input_audio_transcription.completed", StringComparison.OrdinalIgnoreCase))
            {
                if (OpenAiRealtimeJson.TryExtractStringField(json, "transcript", out string transcript) &&
                    !string.IsNullOrEmpty(transcript))
                {
                    Enqueue(() => InputTranscriptReceived?.Invoke(transcript));
                }

                return;
            }

            if (string.Equals(type, "response.function_call_arguments.done", StringComparison.OrdinalIgnoreCase))
            {
                GeminiLiveToolCall call = OpenAiRealtimeJson.ParseFunctionCallDone(json);
                if (call != null && !string.IsNullOrWhiteSpace(call.Name))
                {
                    GeminiLiveToolCall[] batch = { call };
                    Enqueue(() => ToolCallsReceived?.Invoke(batch));
                }

                return;
            }

            if (string.Equals(type, "response.done", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(type, "response.completed", StringComparison.OrdinalIgnoreCase))
            {
                responseInFlight = false;
                Enqueue(() => TurnComplete?.Invoke());
            }
        }

        private void Enqueue(Action action)
        {
            if (action != null)
            {
                mainThread.Enqueue(action);
            }
        }

        private static bool IsBenignRealtimeError(string message)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return false;
            }

            return message.IndexOf("Cancellation failed", StringComparison.OrdinalIgnoreCase) >= 0
                || message.IndexOf("no active response", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Linear upsample PCM16 mono 16 kHz → 24 kHz (3/2).</summary>
        internal static byte[] UpsamplePcm16kTo24k(byte[] pcm16)
        {
            if (pcm16 == null || pcm16.Length < 4)
            {
                return pcm16 ?? Array.Empty<byte>();
            }

            int inSamples = pcm16.Length / 2;
            int pairs = inSamples / 2;
            int outSamples = pairs * 3 + (inSamples % 2);
            var output = new byte[outSamples * 2];
            int o = 0;
            for (int p = 0; p < pairs; p++)
            {
                short a = (short)(pcm16[p * 4] | (pcm16[p * 4 + 1] << 8));
                short b = (short)(pcm16[p * 4 + 2] | (pcm16[p * 4 + 3] << 8));
                short mid = (short)((a + b) / 2);
                WriteSample(output, ref o, a);
                WriteSample(output, ref o, mid);
                WriteSample(output, ref o, b);
            }

            if ((inSamples % 2) == 1)
            {
                int i = (inSamples - 1) * 2;
                short last = (short)(pcm16[i] | (pcm16[i + 1] << 8));
                WriteSample(output, ref o, last);
            }

            return output;
        }

        private static void WriteSample(byte[] dest, ref int offset, short sample)
        {
            dest[offset++] = (byte)(sample & 0xff);
            dest[offset++] = (byte)((sample >> 8) & 0xff);
        }
    }

    internal static class OpenAiRealtimeJson
    {
        public static string SessionUpdate(string voice, string instructions)
        {
            var sb = new StringBuilder(2048 + (instructions?.Length ?? 0));
            sb.Append("{\"type\":\"session.update\",\"session\":{");
            sb.Append("\"type\":\"realtime\",");
            sb.Append("\"instructions\":\"").Append(GeminiJsonParser.Escape(instructions ?? string.Empty)).Append("\",");
            sb.Append("\"output_modalities\":[\"audio\"],");
            sb.Append("\"audio\":{");
            sb.Append("\"input\":{");
            sb.Append("\"format\":{\"type\":\"audio/pcm\",\"rate\":24000},");
            sb.Append("\"transcription\":{\"model\":\"gpt-4o-mini-transcribe\"},");
            sb.Append("\"turn_detection\":{");
            sb.Append("\"type\":\"server_vad\",");
            sb.Append("\"threshold\":0.5,");
            sb.Append("\"prefix_padding_ms\":300,");
            sb.Append("\"silence_duration_ms\":500,");
            sb.Append("\"create_response\":true,");
            sb.Append("\"interrupt_response\":true");
            sb.Append("}},");
            sb.Append("\"output\":{");
            sb.Append("\"format\":{\"type\":\"audio/pcm\",\"rate\":24000},");
            sb.Append("\"voice\":\"").Append(GeminiJsonParser.Escape(string.IsNullOrWhiteSpace(voice) ? "alloy" : voice)).Append("\"");
            sb.Append("}},");
            sb.Append("\"tools\":[").Append(BuildTutorToolsJson()).Append("],");
            sb.Append("\"tool_choice\":\"auto\"");
            sb.Append("}}");
            return sb.ToString();
        }

        private static string BuildTutorToolsJson()
        {
            return
                "{" +
                "\"type\":\"function\"," +
                "\"name\":\"saveNote\"," +
                "\"description\":\"선생님 노트(학습 기록)를 저장한다. 학생에게 말할 내용이 아니라 내부 기록용. 매 턴 핵심 지도 내용을 짧게 남긴다.\"," +
                "\"parameters\":{\"type\":\"object\",\"properties\":{" +
                "\"note\":{\"type\":\"string\",\"description\":\"한국어 한두 문장의 선생님 노트\"}," +
                "\"summary\":{\"type\":\"string\",\"description\":\"문제 요약(수식·과제). 새 문제일 때\"}," +
                "\"concept\":{\"type\":\"string\",\"description\":\"짧은 단원/개념 라벨\"}" +
                "},\"required\":[\"note\"]}" +
                "}," +
                "{" +
                "\"type\":\"function\"," +
                "\"name\":\"setEmotion\"," +
                "\"description\":\"아바타 표정을 바꾼다.\"," +
                "\"parameters\":{\"type\":\"object\",\"properties\":{" +
                "\"emotion\":{\"type\":\"string\",\"description\":\"idle|thinking|teaching|happy|concerned|angry\"," +
                "\"enum\":[\"idle\",\"thinking\",\"teaching\",\"happy\",\"concerned\",\"angry\"]}" +
                "},\"required\":[\"emotion\"]}" +
                "}," +
                "{" +
                "\"type\":\"function\"," +
                "\"name\":\"markCompleted\"," +
                "\"description\":\"학생이 최종 정답을 맞혀 세션을 끝낼 때만 호출한다.\"," +
                "\"parameters\":{\"type\":\"object\",\"properties\":{" +
                "\"finalAnswer\":{\"type\":\"string\",\"description\":\"학생이 맞힌 최종 답\"}" +
                "}}" +
                "}";
        }

        public static string ExtractType(string json)
        {
            return TryExtractStringField(json, "type", out string type) ? type : null;
        }

        public static string ExtractErrorMessage(string json)
        {
            if (TryExtractStringField(json, "message", out string message) && !string.IsNullOrEmpty(message))
            {
                return message;
            }

            int errorAt = json.IndexOf("\"error\"", StringComparison.Ordinal);
            if (errorAt >= 0)
            {
                int brace = json.IndexOf('{', errorAt);
                if (brace >= 0)
                {
                    int end = FindMatchingBrace(json, brace);
                    if (end > brace)
                    {
                        string block = json.Substring(brace, end - brace + 1);
                        if (TryExtractStringField(block, "message", out string nested) && !string.IsNullOrEmpty(nested))
                        {
                            return nested;
                        }
                    }
                }
            }

            return null;
        }

        private static int FindMatchingBrace(string json, int start)
        {
            int depth = 0;
            for (int i = start; i < json.Length; i++)
            {
                char c = json[i];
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

        public static GeminiLiveToolCall ParseFunctionCallDone(string json)
        {
            TryExtractStringField(json, "call_id", out string callId);
            if (string.IsNullOrEmpty(callId))
            {
                TryExtractStringField(json, "callId", out callId);
            }

            TryExtractStringField(json, "name", out string name);
            TryExtractStringField(json, "arguments", out string args);
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }

            return new GeminiLiveToolCall
            {
                Id = callId ?? string.Empty,
                Name = name.Trim(),
                ArgsJson = string.IsNullOrWhiteSpace(args) ? "{}" : args
            };
        }

        public static bool TryExtractStringField(string json, string key, out string value)
        {
            value = null;
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(key))
            {
                return false;
            }

            string needle = "\"" + key + "\"";
            int keyAt = json.IndexOf(needle, StringComparison.Ordinal);
            if (keyAt < 0)
            {
                return false;
            }

            int colon = json.IndexOf(':', keyAt + needle.Length);
            if (colon < 0)
            {
                return false;
            }

            int i = colon + 1;
            while (i < json.Length && char.IsWhiteSpace(json[i]))
            {
                i++;
            }

            if (i >= json.Length || json[i] != '"')
            {
                return false;
            }

            i++;
            var sb = new StringBuilder();
            while (i < json.Length)
            {
                char c = json[i++];
                if (c == '\\' && i < json.Length)
                {
                    char n = json[i++];
                    switch (n)
                    {
                        case '"':
                        case '\\':
                        case '/':
                            sb.Append(n);
                            break;
                        case 'n':
                            sb.Append('\n');
                            break;
                        case 'r':
                            sb.Append('\r');
                            break;
                        case 't':
                            sb.Append('\t');
                            break;
                        case 'u':
                            if (i + 3 < json.Length &&
                                int.TryParse(
                                    json.Substring(i, 4),
                                    System.Globalization.NumberStyles.HexNumber,
                                    null,
                                    out int code))
                            {
                                sb.Append((char)code);
                                i += 4;
                            }

                            break;
                        default:
                            sb.Append(n);
                            break;
                    }

                    continue;
                }

                if (c == '"')
                {
                    value = sb.ToString();
                    return true;
                }

                sb.Append(c);
            }

            return false;
        }
    }
}
