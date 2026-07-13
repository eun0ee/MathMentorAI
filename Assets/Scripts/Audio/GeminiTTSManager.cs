using System;
using System.Collections;
using System.Text;
using MathMentor.Utils;
using UnityEngine;
using UnityEngine.Networking;

namespace MathMentor.Audio
{
    // Gemini TTS API를 사용하여 텍스트를 음성으로 변환한다.
    // 초등학교 수학 선생님 톤의 한국어 음성을 생성한다.
    public class GeminiTTSManager : MonoBehaviour
    {
        // Gemini TTS는 24kHz, 16bit, mono PCM을 반환한다.
        private const int TtsSampleRate = 24000;
        private const int TtsBitsPerSample = 16;
        private const int TtsChannels = 1;

        // 지원 음성 목록 (Inspector에서 선택)
        public enum TtsVoice
        {
            Sulafat,      // Warm
            Achird,       // Friendly
            Kore,         // Firm
            Aoede,        // Breezy
            Puck,         // Upbeat
            Leda,         // Youthful
            Sadachbia,    // Lively
            Vindemiatrix  // Gentle
        }

        [Header("API Settings")]
        [SerializeField] private bool loadApiKeyFromExternalFile = true;
        [SerializeField] private GeminiApiKeySource apiKeySource = GeminiApiKeySource.Free;
        [SerializeField] private string ttsModelName = "gemini-3.1-flash-tts-preview";

        [Header("Voice Settings")]
        [Tooltip("TTS 음성을 선택합니다. Sulafat(따뜻함), Achird(친근함) 추천")]
        [SerializeField] private TtsVoice selectedVoice = TtsVoice.Sulafat;

        [Header("Style Settings")]
        [Tooltip("TTS 스타일 프롬프트. 비워두면 기본 초등 선생님 스타일 사용")]
        [TextArea(3, 6)]
        [SerializeField] private string customStylePrompt = "";

        [Header("Audio Output")]
        [SerializeField] private AudioSource audioSource;

        private string apiKey;
        private Coroutine currentTtsCoroutine;
        private bool isProcessing;

        // 기본 스타일 프롬프트: 초등학교 수학 선생님 톤
        private const string DefaultStylePrompt =
            "[warmly, like a kind elementary school teacher] ";

        public bool IsProcessing => isProcessing;
        public bool IsSpeaking => audioSource != null && audioSource.isPlaying;

        public event Action SpeakingStarted;
        public event Action SpeakingFinished;
        public event Action<string> TtsFailed;

        private void Awake()
        {
            if (loadApiKeyFromExternalFile)
            {
                apiKey = GeminiConfigLoader.LoadApiKey(apiKeySource);
                if (!string.IsNullOrWhiteSpace(apiKey))
                {
                    MmLog.Log(LogChannel.Tts, $"[GeminiTTSManager] Loaded {apiKeySource} API key for TTS.");
                }
            }

            EnsureAudioSource();
        }

        private void OnDestroy()
        {
            StopSpeaking();
        }

        // 텍스트를 음성으로 변환하여 재생한다.
        public void Speak(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            if (isProcessing)
            {
                MmLog.Warn(LogChannel.Tts, "[GeminiTTSManager] TTS is already processing.");
                return;
            }

            if (string.IsNullOrWhiteSpace(apiKey))
            {
                TtsFailed?.Invoke("TTS API key is missing.");
                return;
            }

            StopSpeaking();
            currentTtsCoroutine = StartCoroutine(SpeakCoroutine(text));
        }

        // 현재 재생 중인 음성을 중지한다.
        public void StopSpeaking()
        {
            if (currentTtsCoroutine != null)
            {
                StopCoroutine(currentTtsCoroutine);
                currentTtsCoroutine = null;
            }

            if (audioSource != null && audioSource.isPlaying)
            {
                audioSource.Stop();
            }

            isProcessing = false;
        }

        private IEnumerator SpeakCoroutine(string text)
        {
            isProcessing = true;
            float startTime = Time.realtimeSinceStartup;
            MmLog.Log(LogChannel.Tts, "[GeminiTTSManager] TTS request started...");

            // 스타일 프롬프트와 텍스트를 결합
            string styledText = BuildStyledText(text);
            string jsonBody = BuildTtsRequestJson(styledText);

            string url = $"https://generativelanguage.googleapis.com/v1beta/models/{ttsModelName}:generateContent?key={apiKey}";

            using UnityWebRequest request = new UnityWebRequest(url, "POST");
            byte[] bodyRaw = Encoding.UTF8.GetBytes(jsonBody);
            request.uploadHandler = new UploadHandlerRaw(bodyRaw);
            request.downloadHandler = new DownloadHandlerBuffer();
            request.SetRequestHeader("Content-Type", "application/json");

            yield return request.SendWebRequest();

            float apiElapsed = Time.realtimeSinceStartup - startTime;

            if (request.result != UnityWebRequest.Result.Success)
            {
                string errorMessage = $"TTS request failed: {request.error}";
                MmLog.Error($"[GeminiTTSManager] {errorMessage} (elapsed: {apiElapsed:F2}s)");
                TtsFailed?.Invoke(errorMessage);
                isProcessing = false;
                yield break;
            }

            MmLog.Log(LogChannel.Tts, $"[GeminiTTSManager] TTS API response received in {apiElapsed:F2}s");

            // 응답에서 Base64 오디오 데이터 추출
            string responseJson = request.downloadHandler.text;
            string audioBase64 = ExtractAudioDataFromResponse(responseJson);

            if (string.IsNullOrEmpty(audioBase64))
            {
                TtsFailed?.Invoke("Failed to extract audio data from TTS response.");
                isProcessing = false;
                yield break;
            }

            // Base64를 PCM 바이트로 디코딩
            byte[] pcmData;
            try
            {
                pcmData = Convert.FromBase64String(audioBase64);
            }
            catch (FormatException ex)
            {
                TtsFailed?.Invoke($"Failed to decode audio data: {ex.Message}");
                isProcessing = false;
                yield break;
            }

            // PCM 데이터를 AudioClip으로 변환
            AudioClip audioClip = ConvertPcmToAudioClip(pcmData);
            if (audioClip == null)
            {
                TtsFailed?.Invoke("Failed to create AudioClip from PCM data.");
                isProcessing = false;
                yield break;
            }

            float totalElapsed = Time.realtimeSinceStartup - startTime;
            MmLog.Log(LogChannel.Tts, $"[GeminiTTSManager] TTS ready to play. Total processing: {totalElapsed:F2}s, Audio duration: {audioClip.length:F2}s");

            // 오디오 재생
            isProcessing = false;
            PlayAudioClip(audioClip);
        }

        private string BuildStyledText(string text)
        {
            string stylePrefix = string.IsNullOrWhiteSpace(customStylePrompt)
                ? DefaultStylePrompt
                : customStylePrompt + " ";

            return stylePrefix + text;
        }

        private string BuildTtsRequestJson(string text)
        {
            string voiceName = selectedVoice.ToString();
            string escapedText = GeminiJsonParser.Escape(text);

            StringBuilder sb = new StringBuilder();
            sb.Append("{");
            sb.Append("\"contents\":[{\"parts\":[{\"text\":\"");
            sb.Append(escapedText);
            sb.Append("\"}]}],");
            sb.Append("\"generationConfig\":{");
            sb.Append("\"responseModalities\":[\"AUDIO\"],");
            sb.Append("\"speechConfig\":{");
            sb.Append("\"voiceConfig\":{");
            sb.Append("\"prebuiltVoiceConfig\":{");
            sb.Append("\"voiceName\":\"");
            sb.Append(voiceName);
            sb.Append("\"}}}}}");

            return sb.ToString();
        }

        // Gemini TTS 응답에서 inlineData.data (Base64 오디오)를 추출한다.
        private static string ExtractAudioDataFromResponse(string json)
        {
            // 간단한 파싱: "data": "..." 패턴을 찾는다
            const string dataKey = "\"data\":\"";
            int startIndex = json.IndexOf(dataKey, StringComparison.Ordinal);
            if (startIndex < 0)
            {
                // 대안: "data": "..." 형태 (공백 포함)
                const string dataKeyAlt = "\"data\": \"";
                startIndex = json.IndexOf(dataKeyAlt, StringComparison.Ordinal);
                if (startIndex < 0)
                {
                    MmLog.Error("[GeminiTTSManager] Could not find audio data in response.");
                    return null;
                }
                startIndex += dataKeyAlt.Length;
            }
            else
            {
                startIndex += dataKey.Length;
            }

            int endIndex = json.IndexOf('"', startIndex);
            if (endIndex < 0)
            {
                MmLog.Error("[GeminiTTSManager] Could not find end of audio data.");
                return null;
            }

            return json.Substring(startIndex, endIndex - startIndex);
        }

        // 16-bit PCM 바이트 배열을 AudioClip으로 변환한다.
        private static AudioClip ConvertPcmToAudioClip(byte[] pcmData)
        {
            int sampleCount = pcmData.Length / 2; // 16-bit = 2 bytes per sample
            float[] samples = new float[sampleCount];

            for (int i = 0; i < sampleCount; i++)
            {
                // Little-endian 16-bit signed integer
                short sample = (short)(pcmData[i * 2] | (pcmData[i * 2 + 1] << 8));
                samples[i] = sample / 32768f; // Normalize to [-1, 1]
            }

            AudioClip clip = AudioClip.Create(
                "GeminiTTS",
                sampleCount,
                TtsChannels,
                TtsSampleRate,
                false);

            clip.SetData(samples, 0);
            return clip;
        }

        private void PlayAudioClip(AudioClip clip)
        {
            EnsureAudioSource();

            audioSource.clip = clip;
            audioSource.Play();
            SpeakingStarted?.Invoke();

            StartCoroutine(WaitForAudioFinish(clip.length));
        }

        private IEnumerator WaitForAudioFinish(float duration)
        {
            yield return new WaitForSeconds(duration + 0.1f);

            if (audioSource != null && !audioSource.isPlaying)
            {
                SpeakingFinished?.Invoke();
            }
        }

        private void EnsureAudioSource()
        {
            if (audioSource != null)
            {
                return;
            }

            audioSource = GetComponent<AudioSource>();
            if (audioSource == null)
            {
                audioSource = gameObject.AddComponent<AudioSource>();
            }

            audioSource.playOnAwake = false;
            audioSource.spatialBlend = 0f; // 2D sound
        }
    }
}
