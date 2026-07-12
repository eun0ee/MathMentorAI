using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using MathMentor.Utils;
using UnityEngine;
using UnityEngine.Networking;

namespace MathMentor.AI
{
    public class GeminiManager : MonoBehaviour, ITutorLlm
    {
        [Header("API Settings")]
        [SerializeField] private string apiKey;
        [SerializeField] private string modelName = "gemini-2.5-flash-lite";
        [SerializeField] private bool loadApiKeyFromExternalFile = true;

        public string ModelName => modelName;

        [Tooltip("Free: Secrets/gemini_api_key.txt / Paid: Secrets/gemini_api_key_paid.txt")]
        [SerializeField] private GeminiApiKeySource apiKeySource = GeminiApiKeySource.Free;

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
        public string SystemPrompt => systemPrompt;

        public void SetSystemPrompt(string prompt)
        {
            if (!string.IsNullOrWhiteSpace(prompt))
            {
                systemPrompt = prompt;
            }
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
                // Inspector에서 선택한 Free/Paid 키 파일을 로드한다.
                // 수동으로 apiKey를 넣은 경우에도 파일 로드를 우선한다.
                string loadedKey = GeminiConfigLoader.LoadApiKey(apiKeySource);
                if (!string.IsNullOrWhiteSpace(loadedKey))
                {
                    apiKey = loadedKey;
                    MmLog.Log(LogChannel.Ai, $"[GeminiManager] Loaded {apiKeySource} API key.");
                }
            }
        }

        // 이전 버전 호환성을 위한 오버로드
        public void SendMessage(string userText, string imageBase64, bool includeImage, IReadOnlyList<ChatMessage> history)
        {
            SendMessage(userText, imageBase64, string.Empty, includeImage, false, history);
        }

        // 이미지와 오디오를 함께 전송하는 멀티모달 메서드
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
                    "Gemini API key is missing. Add Secrets/gemini_api_key.txt or Secrets/gemini_api_key_paid.txt, " +
                    "then select Api Key Source in GeminiManager.");
                return;
            }

            StartCoroutine(SendRequestCoroutine(userText, imageBase64, audioBase64, includeImage, includeAudio, history));
        }

        public int LastHttpStatus { get; private set; } = -1;
        public int LastRetryCount { get; private set; }
        public string LastFallback { get; private set; } = "none";

        private const string SttSystemPrompt =
            "한국어 음성 전사(STT)만 수행한다. 튜터링/해설/추측 금지.\n" +
            "들린 말만 정확히 적고, 안 들리면 빈 문자열.\n" +
            "출력: JSON만. 스키마:{\"user_transcript\":\"...\"}";

        // OpenAI 튜터 경로용: 오디오만 Gemini로 보내 전사 텍스트를 받는다.
        public void TranscribeAudio(string audioBase64, Action<string> onSuccess, Action<string> onFailed)
        {
            if (IsProcessing)
            {
                onFailed?.Invoke("Gemini가 이미 처리 중입니다. 잠시 후 다시 시도해 주세요.");
                return;
            }

            if (string.IsNullOrWhiteSpace(apiKey))
            {
                onFailed?.Invoke(
                    "Gemini API key is missing (STT). Add Secrets/gemini_api_key.txt or gemini_api_key_paid.txt.");
                return;
            }

            if (string.IsNullOrWhiteSpace(audioBase64))
            {
                onSuccess?.Invoke(string.Empty);
                return;
            }

            StartCoroutine(TranscribeAudioCoroutine(audioBase64, onSuccess, onFailed));
        }

        private IEnumerator TranscribeAudioCoroutine(
            string audioBase64,
            Action<string> onSuccess,
            Action<string> onFailed)
        {
            IsProcessing = true;
            LastHttpStatus = -1;
            LastRetryCount = 0;
            LastFallback = "none";

            string userText = "이 음성을 한국어로 정확히 전사하세요.";
            string jsonData = GeminiJsonParser.BuildRequestJson(
                SttSystemPrompt,
                Array.Empty<ChatMessage>(),
                userText,
                string.Empty,
                audioBase64,
                includeImage: false,
                includeAudio: true);

            string url =
                $"https://generativelanguage.googleapis.com/v1beta/models/{modelName}:generateContent?key={apiKey}";

            using UnityWebRequest request = new UnityWebRequest(url, "POST");
            byte[] bodyRaw = Encoding.UTF8.GetBytes(jsonData);
            request.uploadHandler = new UploadHandlerRaw(bodyRaw);
            request.downloadHandler = new DownloadHandlerBuffer();
            request.SetRequestHeader("Content-Type", "application/json");

            yield return request.SendWebRequest();

            long code = request.responseCode;
            LastHttpStatus = (int)code;
            string body = request.downloadHandler != null ? request.downloadHandler.text : string.Empty;
            string transportError = request.error ?? string.Empty;

            IsProcessing = false;

            if (request.result != UnityWebRequest.Result.Success)
            {
                MmLog.Warn(
                    LogChannel.Ai,
                    $"[GeminiManager] STT fail status={code} err={transportError}");
                onFailed?.Invoke($"STT 실패 HTTP {code}: {transportError}\n{body}");
                yield break;
            }

            string rawText = GeminiJsonParser.ExtractTextFromResponse(body);
            GeminiTutorResponse parsed = GeminiResponseParser.Parse(rawText);
            string transcript = parsed.UserTranscript;
            if (string.IsNullOrWhiteSpace(transcript))
            {
                string fallback = parsed.GetNoteText();
                if (!string.IsNullOrWhiteSpace(fallback) &&
                    fallback.TrimStart().Length > 0 &&
                    fallback.TrimStart()[0] != '{')
                {
                    transcript = fallback.Trim();
                }
            }

            MmLog.Log(
                LogChannel.Ai,
                $"[GeminiManager] STT ok chars={transcript.Length} preview={Truncate(transcript, 80)}");
            onSuccess?.Invoke(transcript ?? string.Empty);
        }

        private static string Truncate(string value, int max)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= max)
            {
                return value ?? string.Empty;
            }

            return value.Substring(0, max) + "...";
        }

        private IEnumerator SendRequestCoroutine(
            string userText,
            string imageBase64,
            string audioBase64,
            bool includeImage,
            bool includeAudio,
            IReadOnlyList<ChatMessage> history)
        {
            IsProcessing = true;
            LastHttpStatus = -1;
            LastRetryCount = 0;
            LastFallback = "none";

            bool sendImage = includeImage;
            bool sendAudio = includeAudio;
            bool triedPayloadShrink = false;
            int serverAttempts = 0;

            while (true)
            {
                string jsonData = GeminiJsonParser.BuildRequestJson(
                    systemPrompt,
                    history,
                    userText,
                    imageBase64,
                    audioBase64,
                    sendImage,
                    sendAudio);

                string url =
                    $"https://generativelanguage.googleapis.com/v1beta/models/{modelName}:generateContent?key={apiKey}";

                using UnityWebRequest request = new UnityWebRequest(url, "POST");
                byte[] bodyRaw = Encoding.UTF8.GetBytes(jsonData);
                request.uploadHandler = new UploadHandlerRaw(bodyRaw);
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Content-Type", "application/json");

                yield return request.SendWebRequest();

                long code = request.responseCode;
                LastHttpStatus = (int)code;
                string body = request.downloadHandler != null ? request.downloadHandler.text : string.Empty;
                string transportError = request.error ?? string.Empty;

                if (request.result == UnityWebRequest.Result.Success)
                {
                    string rawText = GeminiJsonParser.ExtractTextFromResponse(body);
                    GeminiTutorResponse parsedResponse = GeminiResponseParser.Parse(rawText);
                    ResponseReceived?.Invoke(parsedResponse);
                    break;
                }

                GeminiFailureKind kind = ClassifyFailure(code, transportError, body);
                MmLog.Warn(
                    LogChannel.Ai,
                    $"[GeminiManager] fail status={code} kind={kind} retry={LastRetryCount} " +
                    $"fallback={LastFallback} err={transportError}");

                if (kind == GeminiFailureKind.BadRequest &&
                    shrinkPayloadOnBadRequest &&
                    !triedPayloadShrink &&
                    (sendImage || sendAudio))
                {
                    triedPayloadShrink = true;
                    sendImage = false;
                    sendAudio = false;
                    LastFallback = "payload_shrink";
                    LastRetryCount++;
                    MmLog.Log(LogChannel.Ai, "[GeminiManager] 400/invalid / retry once without image/audio.");
                    continue;
                }

                if (kind == GeminiFailureKind.TransientServer && serverAttempts < maxServerRetries)
                {
                    serverAttempts++;
                    LastRetryCount++;
                    float wait = serverRetryBackoffSeconds * serverAttempts;
                    MmLog.Log(LogChannel.Ai, $"[GeminiManager] {code} / backoff {wait:F1}s (attempt {serverAttempts}/{maxServerRetries}).");
                    yield return new WaitForSecondsRealtime(wait);
                    continue;
                }

                string userHint = BuildFailureHint(kind, code);
                string errorMessage = $"{userHint}\nHTTP {code}: {transportError}\n{body}";
                RequestFailed?.Invoke(errorMessage);
                break;
            }

            IsProcessing = false;
        }

        private enum GeminiFailureKind
        {
            BadRequest,
            TransientServer,
            Network,
            Other
        }

        private static GeminiFailureKind ClassifyFailure(long status, string transportError, string body)
        {
            string blob = ((transportError ?? string.Empty) + "\n" + (body ?? string.Empty)).ToLowerInvariant();

            if (status == 400 || blob.Contains("invalid_argument") || blob.Contains("invalid request"))
            {
                return GeminiFailureKind.BadRequest;
            }

            if (status == 429 || status == 500 || status == 502 || status == 503 || status == 504 ||
                blob.Contains("resource_exhausted") || blob.Contains("unavailable") || blob.Contains("overloaded"))
            {
                return GeminiFailureKind.TransientServer;
            }

            if (status == 0 ||
                blob.Contains("cannot resolve") ||
                blob.Contains("connection") ||
                blob.Contains("network") ||
                blob.Contains("timed out") ||
                blob.Contains("timeout") ||
                blob.Contains("ssl"))
            {
                return GeminiFailureKind.Network;
            }

            return GeminiFailureKind.Other;
        }

        private static string BuildFailureHint(GeminiFailureKind kind, long status)
        {
            switch (kind)
            {
                case GeminiFailureKind.BadRequest:
                    return "요청이 거절됐어요(400). 이미지/오디오를 빼고 재시도했지만 실패했습니다.";
                case GeminiFailureKind.TransientServer:
                    return status == 429
                        ? "요청 한도/과다(429). 잠시 후 다시 시도해 주세요."
                        : $"서버 오류({status}). 잠시 후 다시 시도해 주세요.";
                case GeminiFailureKind.Network:
                    return "네트워크 연결을 확인해 주세요.";
                default:
                    return "Gemini 요청에 실패했어요.";
            }
        }
    }
}
