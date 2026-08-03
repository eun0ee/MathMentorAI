using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using MathMentor.Utils;
using UnityEngine;
using UnityEngine.Networking;

namespace MathMentor.AI
{
    // OpenAI Responses API (vision). 종이 JPEG + 텍스트.
    // 음성은 ConversationManager가 Gemini STT로 전사한 뒤 텍스트로만 전달한다.
    public class OpenAiTutorClient : MonoBehaviour, ITutorLlm
    {
        private const string ResponsesUrl = "https://api.openai.com/v1/responses";
        private const string DefaultKeyFileName = "openai_api_key.txt";
        private const string SecretsFolderName = "Secrets";

        // Strict Structured Outputs (Responses text.format.json_schema).
        private const string TutorJsonSchema =
            "{" +
            "\"type\":\"object\"," +
            "\"properties\":{" +
            "\"summary\":{\"type\":\"string\"}," +
            "\"concept\":{\"type\":\"string\"}," +
            "\"note\":{\"type\":\"string\"}," +
            "\"speech\":{\"type\":\"string\"}," +
            "\"emotion\":{\"type\":\"string\",\"enum\":[\"idle\",\"thinking\",\"teaching\",\"happy\",\"concerned\",\"angry\"]}," +
            "\"user_transcript\":{\"type\":\"string\"}," +
            "\"completed\":{\"type\":\"boolean\"}" +
            "}," +
            "\"required\":[\"summary\",\"concept\",\"note\",\"speech\",\"emotion\",\"user_transcript\",\"completed\"]," +
            "\"additionalProperties\":false" +
            "}";

        [Header("API Settings")]
        [SerializeField] private string apiKey;
        [Tooltip("기본: gpt-5.6-luna (비전+가성비). 품질+ gpt-5.6-terra / 최소비용 gpt-4o-mini.")]
        [SerializeField] private string modelName = "gpt-5.6-luna";
        [SerializeField] private bool loadApiKeyFromExternalFile = true;

        [Header("Reasoning (Responses API)")]
        [Tooltip("none|minimal|low|medium|high... 낮을수록 빠르고 저렴. 튜터 턴은 low/none 권장.")]
        [SerializeField] private string reasoningEffort = "low";
        [Tooltip("이미지 해상도: low(저렴)|auto|high. 손글씨 OCR이 약하면 auto/high.")]
        [SerializeField] private string imageDetail = "auto";

        [Header("Retry / Fallback")]
        [SerializeField] private int maxServerRetries = 2;
        [SerializeField] private float serverRetryBackoffSeconds = 0.8f;
        [SerializeField] private bool shrinkPayloadOnBadRequest = true;

        [TextArea(6, 10)]
        [SerializeField]
        private string systemPrompt = TutorPromptCatalog.SocraticAbV1;

        public event Action<GeminiTutorResponse> ResponseReceived;
        public event Action<string> RequestFailed;

        public bool IsProcessing { get; private set; }
        public int LastHttpStatus { get; private set; } = -1;
        public int LastRetryCount { get; private set; }
        public string LastFallback { get; private set; } = "none";
        public string ModelName => modelName;
        public string SystemPrompt => systemPrompt;
        public string ReasoningEffort => reasoningEffort;

        public void SetSystemPrompt(string prompt)
        {
            if (!string.IsNullOrWhiteSpace(prompt))
            {
                systemPrompt = prompt;
            }
        }

        public void SetReasoningEffort(string effort)
        {
            reasoningEffort = string.IsNullOrWhiteSpace(effort) ? "low" : effort.Trim();
        }

        public void SetModelName(string name)
        {
            if (!string.IsNullOrWhiteSpace(name))
            {
                modelName = name.Trim();
            }
        }

        private void Awake()
        {
            if (loadApiKeyFromExternalFile)
            {
                string loaded = LoadApiKeyFromFile();
                if (!string.IsNullOrWhiteSpace(loaded))
                {
                    apiKey = loaded;
                    MmLog.Log(LogChannel.Ai, "[OpenAiTutorClient] Loaded OpenAI API key.");
                }
            }
        }

        public void SendMessage(
            string userText,
            string imageBase64,
            string audioBase64,
            bool includeImage,
            bool includeAudio,
            IReadOnlyList<ChatMessage> history)
        {
            if (IsProcessing)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(apiKey))
            {
                RequestFailed?.Invoke(
                    "OpenAI API key is missing. Add Secrets/openai_api_key.txt at the project root.");
                return;
            }

            // includeAudio는 무시 - STT는 Gemini 전담, 여기엔 전사 텍스트만 온다.
            StartCoroutine(SendRequestCoroutine(userText, imageBase64, includeImage, history));
        }

        private IEnumerator SendRequestCoroutine(
            string userText,
            string imageBase64,
            bool includeImage,
            IReadOnlyList<ChatMessage> history)
        {
            IsProcessing = true;
            LastHttpStatus = -1;
            LastRetryCount = 0;
            LastFallback = "none";

            bool sendImage = includeImage && !string.IsNullOrEmpty(imageBase64);
            bool triedPayloadShrink = false;
            bool triedDropReasoning = false;
            int serverAttempts = 0;
            string textForModel = userText ?? string.Empty;
            bool includeReasoning = true;

            while (true)
            {
                string jsonData = BuildResponsesJson(
                    systemPrompt,
                    history,
                    textForModel,
                    sendImage ? imageBase64 : string.Empty,
                    sendImage,
                    includeReasoning);

                using UnityWebRequest request = new UnityWebRequest(ResponsesUrl, "POST");
                byte[] bodyRaw = Encoding.UTF8.GetBytes(jsonData);
                request.uploadHandler = new UploadHandlerRaw(bodyRaw);
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Content-Type", "application/json");
                request.SetRequestHeader("Authorization", "Bearer " + apiKey);

                yield return request.SendWebRequest();

                long code = request.responseCode;
                LastHttpStatus = (int)code;
                string body = request.downloadHandler != null ? request.downloadHandler.text : string.Empty;
                string transportError = request.error ?? string.Empty;

                if (request.result == UnityWebRequest.Result.Success)
                {
                    string rawText = ExtractOutputText(body);
                    if (string.IsNullOrWhiteSpace(rawText))
                    {
                        MmLog.Warn(
                            LogChannel.Ai,
                            "[OpenAiTutorClient] empty tutor payload after parse. body=" + Truncate(body, 400));
                        RequestFailed?.Invoke(
                            "OpenAI 응답을 읽지 못했어요. 다시 Send 해 주세요.\n" + Truncate(body, 240));
                        break;
                    }

                    GeminiTutorResponse parsed = GeminiResponseParser.Parse(rawText);
                    ResponseReceived?.Invoke(parsed);
                    break;
                }

                FailureKind kind = ClassifyFailure(code, transportError, body);
                string bodyPreview = Truncate(body, 400);
                MmLog.Warn(
                    LogChannel.Ai,
                    $"[OpenAiTutorClient] fail status={code} kind={kind} retry={LastRetryCount} " +
                    $"fallback={LastFallback} err={transportError} body={bodyPreview}");

                if (kind == FailureKind.BadRequest &&
                    shrinkPayloadOnBadRequest &&
                    !triedPayloadShrink &&
                    sendImage)
                {
                    triedPayloadShrink = true;
                    sendImage = false;
                    LastFallback = "payload_shrink";
                    LastRetryCount++;
                    MmLog.Log(LogChannel.Ai, "[OpenAiTutorClient] 400 / retry once without image.");
                    continue;
                }

                // reasoning.effort 미지원/거부 시 파라미터 제거 후 1회 재시도
                if (kind == FailureKind.BadRequest &&
                    !triedDropReasoning &&
                    includeReasoning &&
                    LooksLikeReasoningParamError(body))
                {
                    triedDropReasoning = true;
                    includeReasoning = false;
                    LastFallback = "drop_reasoning";
                    LastRetryCount++;
                    MmLog.Log(LogChannel.Ai, "[OpenAiTutorClient] 400 / retry without reasoning.effort.");
                    continue;
                }

                if (kind == FailureKind.TransientServer && serverAttempts < maxServerRetries)
                {
                    serverAttempts++;
                    LastRetryCount++;
                    float wait = serverRetryBackoffSeconds * serverAttempts;
                    MmLog.Log(LogChannel.Ai, $"[OpenAiTutorClient] {code} / backoff {wait:F1}s");
                    yield return new WaitForSecondsRealtime(wait);
                    continue;
                }

                string hint = BuildFailureHint(kind, code);
                RequestFailed?.Invoke($"{hint}\nHTTP {code}: {transportError}\n{bodyPreview}");
                break;
            }

            IsProcessing = false;
        }

        private string BuildResponsesJson(
            string instructions,
            IReadOnlyList<ChatMessage> history,
            string userText,
            string imageBase64,
            bool includeImage,
            bool includeReasoning)
        {
            string effort = string.IsNullOrWhiteSpace(reasoningEffort) ? "low" : reasoningEffort.Trim();
            string detail = string.IsNullOrWhiteSpace(imageDetail) ? "auto" : imageDetail.Trim();

            StringBuilder sb = new StringBuilder(4096);
            sb.Append("{\"model\":\"").Append(Escape(modelName)).Append("\",");
            sb.Append("\"store\":false,");
            sb.Append("\"instructions\":\"").Append(Escape(instructions)).Append("\",");
            if (includeReasoning)
            {
                sb.Append("\"reasoning\":{\"effort\":\"").Append(Escape(effort)).Append("\"},");
            }

            // json_object는 input에 "JSON" 문자열이 없으면 400. json_schema가 더 안정적.
            sb.Append("\"text\":{\"format\":{");
            sb.Append("\"type\":\"json_schema\",");
            sb.Append("\"name\":\"tutor_response\",");
            sb.Append("\"strict\":true,");
            sb.Append("\"schema\":").Append(TutorJsonSchema);
            sb.Append("}},");

            sb.Append("\"input\":[");

            bool first = true;
            if (history != null)
            {
                for (int i = 0; i < history.Count; i++)
                {
                    ChatMessage msg = history[i];
                    if (msg == null || string.IsNullOrWhiteSpace(msg.Text))
                    {
                        continue;
                    }

                    string role = string.Equals(msg.Role, "model", StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(msg.Role, "assistant", StringComparison.OrdinalIgnoreCase)
                        ? "assistant"
                        : "user";
                    if (!first)
                    {
                        sb.Append(',');
                    }

                    first = false;
                    sb.Append("{\"role\":\"").Append(role).Append("\",\"content\":\"")
                        .Append(Escape(msg.Text)).Append("\"}");
                }
            }

            if (!first)
            {
                sb.Append(',');
            }

            // json_object 폴백 대비 + 모델에 JSON 출력 재확인
            string userPayload = (userText ?? string.Empty);
            if (userPayload.IndexOf("JSON", StringComparison.OrdinalIgnoreCase) < 0)
            {
                userPayload += "\n(Respond with JSON only.)";
            }

            sb.Append("{\"role\":\"user\",\"content\":");
            if (includeImage && !string.IsNullOrEmpty(imageBase64))
            {
                sb.Append("[{\"type\":\"input_text\",\"text\":\"").Append(Escape(userPayload)).Append("\"},");
                sb.Append("{\"type\":\"input_image\",\"detail\":\"").Append(Escape(detail)).Append("\",");
                sb.Append("\"image_url\":\"data:image/jpeg;base64,");
                sb.Append(imageBase64);
                sb.Append("\"}]");
            }
            else
            {
                sb.Append("\"").Append(Escape(userPayload)).Append("\"");
            }

            sb.Append("}]}");
            return sb.ToString();
        }

        private static bool LooksLikeReasoningParamError(string body)
        {
            if (string.IsNullOrEmpty(body))
            {
                return false;
            }

            string lower = body.ToLowerInvariant();
            return lower.Contains("reasoning") ||
                   lower.Contains("effort") ||
                   lower.Contains("unknown parameter") ||
                   lower.Contains("unsupported");
        }

        private static string Truncate(string value, int max)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            string flat = value.Replace('\n', ' ').Replace('\r', ' ');
            return flat.Length <= max ? flat : flat.Substring(0, max) + "...";
        }

        private static string ExtractOutputText(string responseJson)
        {
            if (string.IsNullOrWhiteSpace(responseJson))
            {
                return string.Empty;
            }

            // 1) "output_text": "..." (공백 허용)
            string fromTop = ExtractJsonStringFieldFlexible(responseJson, "output_text", 0);
            if (IsTutorPayload(fromTop))
            {
                return fromTop;
            }

            // 2) output[] → { "type": "output_text", "text": "..." }
            int searchFrom = 0;
            while (searchFrom < responseJson.Length)
            {
                int typeIdx = IndexOfOutputTextType(responseJson, searchFrom);
                if (typeIdx < 0)
                {
                    break;
                }

                string text = ExtractJsonStringFieldFlexible(responseJson, "text", typeIdx);
                if (IsTutorPayload(text))
                {
                    return text;
                }

                if (!string.IsNullOrEmpty(text) && !LooksLikeApiEnvelope(text))
                {
                    return text;
                }

                searchFrom = typeIdx + 1;
            }

            // 3) envelope 안에 tutor JSON 객체가 직접 있는 경우
            string embedded = ExtractEmbeddedTutorJson(responseJson);
            if (!string.IsNullOrEmpty(embedded))
            {
                return embedded;
            }

            MmLog.Warn(
                LogChannel.Ai,
                "[OpenAiTutorClient] Could not extract output_text; refusing raw envelope.");
            return string.Empty;
        }

        private static int IndexOfOutputTextType(string json, int startFrom)
        {
            string[] markers =
            {
                "\"type\":\"output_text\"",
                "\"type\": \"output_text\"",
                "\"type\" : \"output_text\""
            };

            int best = -1;
            for (int i = 0; i < markers.Length; i++)
            {
                int idx = json.IndexOf(markers[i], startFrom, StringComparison.Ordinal);
                if (idx >= 0 && (best < 0 || idx < best))
                {
                    best = idx;
                }
            }

            return best;
        }

        private static string ExtractJsonStringFieldFlexible(string json, string fieldName, int startFrom)
        {
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(fieldName))
            {
                return string.Empty;
            }

            string key = "\"" + fieldName + "\"";
            int keyIdx = startFrom;
            while (keyIdx < json.Length)
            {
                keyIdx = json.IndexOf(key, keyIdx, StringComparison.Ordinal);
                if (keyIdx < 0)
                {
                    return string.Empty;
                }

                // "output_text" 안의 "text" 부분일치 방지
                if (fieldName == "text" && keyIdx > 0 && json[keyIdx - 1] == '_')
                {
                    keyIdx += key.Length;
                    continue;
                }

                int i = keyIdx + key.Length;
                while (i < json.Length && char.IsWhiteSpace(json[i]))
                {
                    i++;
                }

                if (i >= json.Length || json[i] != ':')
                {
                    keyIdx += key.Length;
                    continue;
                }

                i++;
                while (i < json.Length && char.IsWhiteSpace(json[i]))
                {
                    i++;
                }

                if (i >= json.Length || json[i] != '"')
                {
                    keyIdx += key.Length;
                    continue;
                }

                return UnescapeJsonString(json, i + 1);
            }

            return string.Empty;
        }

        private static string UnescapeJsonString(string json, int start)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = start; i < json.Length; i++)
            {
                char c = json[i];
                if (c == '\\' && i + 1 < json.Length)
                {
                    char n = json[i + 1];
                    if (n == 'n') { sb.Append('\n'); i++; continue; }
                    if (n == 'r') { sb.Append('\r'); i++; continue; }
                    if (n == 't') { sb.Append('\t'); i++; continue; }
                    if (n == '"' || n == '\\' || n == '/') { sb.Append(n); i++; continue; }
                    if (n == 'u' && i + 5 < json.Length)
                    {
                        string hex = json.Substring(i + 2, 4);
                        if (int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out int code))
                        {
                            sb.Append((char)code);
                            i += 5;
                            continue;
                        }
                    }
                }

                if (c == '"')
                {
                    break;
                }

                sb.Append(c);
            }

            return sb.ToString();
        }

        private static bool LooksLikeApiEnvelope(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return false;
            }

            return value.IndexOf("\"object\"", StringComparison.Ordinal) >= 0 &&
                   value.IndexOf("response", StringComparison.OrdinalIgnoreCase) >= 0 &&
                   value.IndexOf("\"output\"", StringComparison.Ordinal) >= 0;
        }

        private static bool IsTutorPayload(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || LooksLikeApiEnvelope(value))
            {
                return false;
            }

            return value.IndexOf("\"speech\"", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   value.IndexOf("\"note\"", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   value.IndexOf("\"summary\"", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   value.IndexOf("\"emotion\"", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string ExtractEmbeddedTutorJson(string responseJson)
        {
            int speech = responseJson.IndexOf("\"speech\"", StringComparison.OrdinalIgnoreCase);
            int note = responseJson.IndexOf("\"note\"", StringComparison.OrdinalIgnoreCase);
            int summary = responseJson.IndexOf("\"summary\"", StringComparison.OrdinalIgnoreCase);
            int anchor = MinPositive(speech, MinPositive(note, summary));
            if (anchor < 0)
            {
                return string.Empty;
            }

            int start = responseJson.LastIndexOf('{', anchor);
            if (start < 0)
            {
                return string.Empty;
            }

            int depth = 0;
            int end = -1;
            for (int i = start; i < responseJson.Length; i++)
            {
                char c = responseJson[i];
                if (c == '{')
                {
                    depth++;
                }
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        end = i;
                        break;
                    }
                }
            }

            if (end <= start)
            {
                return string.Empty;
            }

            string slice = responseJson.Substring(start, end - start + 1);
            return IsTutorPayload(slice) ? slice : string.Empty;
        }

        private static int MinPositive(int a, int b)
        {
            if (a < 0)
            {
                return b;
            }

            if (b < 0)
            {
                return a;
            }

            return Math.Min(a, b);
        }

        private static string Escape(string value)
        {
            return GeminiJsonParser.Escape(value ?? string.Empty);
        }

        private static string LoadApiKeyFromFile()
        {
            string projectSecretsPath = Path.GetFullPath(
                Path.Combine(Application.dataPath, "..", SecretsFolderName, DefaultKeyFileName));
            if (File.Exists(projectSecretsPath))
            {
                return File.ReadAllText(projectSecretsPath).Trim();
            }

            string streaming = Path.Combine(Application.streamingAssetsPath, DefaultKeyFileName);
            if (File.Exists(streaming))
            {
                return File.ReadAllText(streaming).Trim();
            }

            MmLog.Warn(
                LogChannel.Ai,
                $"[OpenAiTutorClient] Key file not found. Create {SecretsFolderName}/{DefaultKeyFileName}");
            return string.Empty;
        }

        private enum FailureKind
        {
            BadRequest,
            TransientServer,
            Network,
            Other
        }

        private static FailureKind ClassifyFailure(long status, string transportError, string body)
        {
            string blob = ((transportError ?? string.Empty) + "\n" + (body ?? string.Empty)).ToLowerInvariant();
            if (status == 400 || status == 401 || status == 403 || blob.Contains("invalid"))
            {
                return FailureKind.BadRequest;
            }

            if (status == 429 || status == 500 || status == 502 || status == 503 || status == 504)
            {
                return FailureKind.TransientServer;
            }

            if (status == 0 || blob.Contains("connection") || blob.Contains("timeout") || blob.Contains("network"))
            {
                return FailureKind.Network;
            }

            return FailureKind.Other;
        }

        private static string BuildFailureHint(FailureKind kind, long status)
        {
            switch (kind)
            {
                case FailureKind.BadRequest:
                    return status == 401 || status == 403
                        ? "OpenAI 키가 거부됐어요. Secrets/openai_api_key.txt를 확인하세요."
                        : "OpenAI 요청이 거절됐어요(400). 콘솔 body 메시지를 확인하세요.";
                case FailureKind.TransientServer:
                    return status == 429
                        ? "OpenAI 한도/과다(429). 잠시 후 다시 시도해 주세요."
                        : $"OpenAI 서버 오류({status}). 잠시 후 다시 시도해 주세요.";
                case FailureKind.Network:
                    return "네트워크 연결을 확인해 주세요.";
                default:
                    return "OpenAI 요청에 실패했어요.";
            }
        }
    }
}
