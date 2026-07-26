using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using MathMentor.Bridge;
using MathMentor.Utils;
using UnityEngine;
using UnityEngine.Networking;

namespace MathMentor.Audio
{
    // Google Cloud Text-to-Speech API로 텍스트를 음성으로 변환한다.
    // 서비스 계정 JSON(Secrets/google_cloud_tts.json)의 private key로 JWT를 만들어
    // OAuth access token을 받고, REST(text:synthesize)로 합성한다. SDK 미사용.
    public class GoogleCloudTtsManager : MonoBehaviour
    {
        private const string SynthesizeUrl = "https://texttospeech.googleapis.com/v1/text:synthesize";
        private const string OAuthScope = "https://www.googleapis.com/auth/cloud-platform";
        // 만료 임박 토큰으로 요청하다 401을 맞지 않도록 여유를 둔다.
        private const long TokenExpiryMarginSeconds = 60;

        // Standard: 무료 한도 큼(월 400만자). Neural2: 음질 높고 무료 한도 작음(월 100만자).
        public enum CloudTtsVoice
        {
            StandardA = 0,
            StandardB = 1,
            StandardC = 2,
            Neural2A = 3,
            Neural2B = 4,
            Neural2C = 5
        }

        [Header("Voice Settings")]
        [Tooltip("기본은 StandardB(무료 한도 큼). Neural2는 Inspector에서 선택.")]
        [SerializeField] private CloudTtsVoice selectedVoice = CloudTtsVoice.StandardB;
        [SerializeField] private string languageCode = "ko-KR";
        [Range(0.25f, 4f)]
        [SerializeField] private float speakingRate = 1f;

        public CloudTtsVoice SelectedVoice
        {
            get => selectedVoice;
            set => selectedVoice = value;
        }

        public string CurrentVoiceName => ResolveVoiceName(selectedVoice);

        [Header("Audio Output")]
        [SerializeField] private AudioSource audioSource;

        private GoogleCloudServiceAccount serviceAccount;
        private string accessToken;
        private long accessTokenExpiryUnix;
        private Coroutine currentTtsCoroutine;
        private bool isProcessing;

        public bool IsProcessing => isProcessing;
        public bool IsSpeaking => audioSource != null && audioSource.isPlaying;

        public event Action SpeakingStarted;
        public event Action SpeakingFinished;
        public event Action<string> TtsFailed;

        [Serializable]
        private class TokenResponse
        {
            public string access_token;
            public long expires_in;
        }

        [Serializable]
        private class SynthesizeTimepoint
        {
            public string markName;
            public float timeSeconds;
        }

        [Serializable]
        private class SynthesizeResponse
        {
            public string audioContent;
            public SynthesizeTimepoint[] timepoints;
        }

        private void Awake()
        {
            serviceAccount = GoogleCloudCredentialLoader.Load();
            if (serviceAccount != null)
            {
                MmLog.Log(LogChannel.Tts, $"[GoogleCloudTtsManager] Loaded service account: {serviceAccount.client_email}");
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
            Speak(text, selectedVoice);
        }

        public void Speak(string text, CloudTtsVoice voice)
        {
            selectedVoice = voice;

            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            if (isProcessing)
            {
                MmLog.Warn(LogChannel.Tts, "[GoogleCloudTtsManager] TTS is already processing.");
                return;
            }

            if (serviceAccount == null)
            {
                TtsFailed?.Invoke("Google Cloud service account key is missing.");
                return;
            }

            StopSpeaking();
            MmLog.Log(LogChannel.Tts, $"[GoogleCloudTtsManager] Speak requested. voice={CurrentVoiceName}");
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
            MmLog.Log(LogChannel.Tts, $"[GoogleCloudTtsManager] TTS request started... voice={CurrentVoiceName}");

            yield return EnsureAccessTokenCoroutine();

            if (string.IsNullOrEmpty(accessToken))
            {
                // EnsureAccessTokenCoroutine에서 TtsFailed를 이미 발생시켰다.
                isProcessing = false;
                yield break;
            }

            List<KoreanVisemeTimeline.Unit> units = KoreanVisemeTimeline.ParseUnits(text);
            string jsonBody = BuildSynthesizeRequestJson(text, units, useSsml: units.Count > 0);
            bool usedSsml = units.Count > 0;

            SynthesizeResponse response = null;
            byte[] wavData = null;
            string rawResponseJson = null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                using UnityWebRequest request = new UnityWebRequest(SynthesizeUrl, "POST");
                request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(jsonBody));
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Content-Type", "application/json; charset=utf-8");
                request.SetRequestHeader("Authorization", "Bearer " + accessToken);

                yield return request.SendWebRequest();

                float apiElapsed = Time.realtimeSinceStartup - startTime;

                if (request.result != UnityWebRequest.Result.Success)
                {
                    string errorMessage = $"TTS request failed: {request.error}";
                    MmLog.Error(
                        $"[GoogleCloudTtsManager] {errorMessage} (elapsed: {apiElapsed:F2}s)\n" +
                        request.downloadHandler.text);
                    if (usedSsml)
                    {
                        MmLog.Warn(LogChannel.Tts, "[GoogleCloudTtsManager] SSML mark request failed — retrying plain text.");
                        usedSsml = false;
                        jsonBody = BuildSynthesizeRequestJson(text, units, useSsml: false);
                        continue;
                    }

                    TtsFailed?.Invoke(errorMessage);
                    isProcessing = false;
                    yield break;
                }

                MmLog.Log(LogChannel.Tts, $"[GoogleCloudTtsManager] TTS API response received in {apiElapsed:F2}s ssml={usedSsml}");

                rawResponseJson = request.downloadHandler.text;
                try
                {
                    response = JsonUtility.FromJson<SynthesizeResponse>(rawResponseJson);
                }
                catch (Exception ex)
                {
                    MmLog.Error($"[GoogleCloudTtsManager] Failed to parse synthesize response: {ex.Message}");
                }

                if (response == null || string.IsNullOrEmpty(response.audioContent))
                {
                    if (usedSsml)
                    {
                        usedSsml = false;
                        jsonBody = BuildSynthesizeRequestJson(text, units, useSsml: false);
                        continue;
                    }

                    TtsFailed?.Invoke("Failed to extract audio data from TTS response.");
                    isProcessing = false;
                    yield break;
                }

                try
                {
                    wavData = Convert.FromBase64String(response.audioContent);
                }
                catch (FormatException ex)
                {
                    TtsFailed?.Invoke($"Failed to decode audio data: {ex.Message}");
                    isProcessing = false;
                    yield break;
                }

                break;
            }

            if (wavData == null)
            {
                TtsFailed?.Invoke("Failed to extract audio data from TTS response.");
                isProcessing = false;
                yield break;
            }

            // LINEAR16 응답은 WAV(RIFF) 헤더를 포함한다.
            AudioClip audioClip = ConvertWavToAudioClip(wavData);
            if (audioClip == null)
            {
                TtsFailed?.Invoke("Failed to create AudioClip from WAV data.");
                isProcessing = false;
                yield break;
            }

            float totalElapsed = Time.realtimeSinceStartup - startTime;
            MmLog.Log(LogChannel.Tts, $"[GoogleCloudTtsManager] TTS ready to play. Total processing: {totalElapsed:F2}s, Audio duration: {audioClip.length:F2}s");

            isProcessing = false;

            // P4: Unity stays the Cloud TTS engine; when the web shell is connected, stream WAV there
            // and skip local speakers to avoid double playback.
            BridgeServer bridge = BridgeServer.Instance;
            bool webShellListening = bridge != null && bridge.IsListening && bridge.ConnectedClients > 0;
            if (webShellListening)
            {
                BridgeVisemeKey[] visemes = KoreanVisemeTimeline.BuildKeys(
                    units,
                    ExtractMarkTimes(response?.timepoints, units.Count, rawResponseJson),
                    audioClip.length);
                MmLog.Log(
                    LogChannel.Tts,
                    $"[GoogleCloudTtsManager] visemes={visemes.Length} timepoints={response?.timepoints?.Length ?? 0}");
                bridge.BroadcastTutorAudio(Convert.ToBase64String(wavData), "audio/wav", visemes);
                SpeakingStarted?.Invoke();
                StartCoroutine(WaitForAudioFinish(audioClip.length));
            }
            else
            {
                PlayAudioClip(audioClip);
            }
        }

        private string BuildSynthesizeRequestJson(string text, List<KoreanVisemeTimeline.Unit> units, bool useSsml)
        {
            string rate = speakingRate.ToString("F2", CultureInfo.InvariantCulture);
            string voiceName = CurrentVoiceName;
            StringBuilder sb = new StringBuilder();
            sb.Append("{");
            if (useSsml && units != null && units.Count > 0)
            {
                string ssml = KoreanVisemeTimeline.BuildSsml(text, units);
                sb.Append("\"input\":{\"ssml\":\"").Append(GeminiJsonParser.Escape(ssml)).Append("\"},");
                sb.Append("\"enableTimePointing\":[\"SSML_MARK\"],");
            }
            else
            {
                sb.Append("\"input\":{\"text\":\"").Append(GeminiJsonParser.Escape(text)).Append("\"},");
            }

            sb.Append("\"voice\":{");
            sb.Append("\"languageCode\":\"").Append(languageCode).Append("\",");
            sb.Append("\"name\":\"").Append(voiceName).Append("\"},");
            sb.Append("\"audioConfig\":{");
            sb.Append("\"audioEncoding\":\"LINEAR16\",");
            sb.Append("\"speakingRate\":").Append(rate);
            sb.Append("}}");
            return sb.ToString();
        }

        public static string ResolveVoiceName(CloudTtsVoice voice)
        {
            switch (voice)
            {
                case CloudTtsVoice.StandardB:
                    return "ko-KR-Standard-B";
                case CloudTtsVoice.StandardC:
                    return "ko-KR-Standard-C";
                case CloudTtsVoice.Neural2A:
                    return "ko-KR-Neural2-A";
                case CloudTtsVoice.Neural2B:
                    return "ko-KR-Neural2-B";
                case CloudTtsVoice.Neural2C:
                    return "ko-KR-Neural2-C";
                default:
                    return "ko-KR-Standard-A";
            }
        }

        // ---- OAuth (서비스 계정 JWT / access token) ----

        private IEnumerator EnsureAccessTokenCoroutine()
        {
            long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (!string.IsNullOrEmpty(accessToken) && nowUnix < accessTokenExpiryUnix - TokenExpiryMarginSeconds)
            {
                yield break;
            }

            string assertion;
            try
            {
                assertion = CreateJwtAssertion(nowUnix);
            }
            catch (Exception ex)
            {
                accessToken = null;
                MmLog.Error($"[GoogleCloudTtsManager] Failed to create JWT: {ex.Message}");
                TtsFailed?.Invoke($"Failed to sign JWT with the service account key: {ex.Message}");
                yield break;
            }

            WWWForm form = new WWWForm();
            form.AddField("grant_type", "urn:ietf:params:oauth:grant-type:jwt-bearer");
            form.AddField("assertion", assertion);

            using UnityWebRequest request = UnityWebRequest.Post(serviceAccount.token_uri, form);
            yield return request.SendWebRequest();

            if (request.result != UnityWebRequest.Result.Success)
            {
                accessToken = null;
                MmLog.Error(
                    $"[GoogleCloudTtsManager] Token request failed: {request.error}\n" +
                    request.downloadHandler.text);
                TtsFailed?.Invoke($"OAuth token request failed: {request.error}");
                yield break;
            }

            TokenResponse tokenResponse = null;
            try
            {
                tokenResponse = JsonUtility.FromJson<TokenResponse>(request.downloadHandler.text);
            }
            catch (Exception ex)
            {
                MmLog.Error($"[GoogleCloudTtsManager] Failed to parse token response: {ex.Message}");
            }

            if (tokenResponse == null || string.IsNullOrEmpty(tokenResponse.access_token))
            {
                accessToken = null;
                TtsFailed?.Invoke("OAuth token response did not contain an access token.");
                yield break;
            }

            accessToken = tokenResponse.access_token;
            accessTokenExpiryUnix = nowUnix + (tokenResponse.expires_in > 0 ? tokenResponse.expires_in : 3600);
            MmLog.Log(LogChannel.Tts, "[GoogleCloudTtsManager] Access token acquired.");
        }

        private string CreateJwtAssertion(long nowUnix)
        {
            string headerJson = "{\"alg\":\"RS256\",\"typ\":\"JWT\"}";
            string claimsJson =
                "{\"iss\":\"" + serviceAccount.client_email + "\"," +
                "\"scope\":\"" + OAuthScope + "\"," +
                "\"aud\":\"" + serviceAccount.token_uri + "\"," +
                "\"iat\":" + nowUnix + "," +
                "\"exp\":" + (nowUnix + 3600) + "}";

            string signingInput =
                Base64UrlEncode(Encoding.UTF8.GetBytes(headerJson)) + "." +
                Base64UrlEncode(Encoding.UTF8.GetBytes(claimsJson));

            // Unity/Mono에서는 ImportPkcs8PrivateKey/SignData(HashAlgorithmName)가
            // PlatformNotSupportedException을 던지므로 CSP + SHA256 문자열 API를 쓴다.
            byte[] signature = SignRs256(signingInput, serviceAccount.private_key);
            return signingInput + "." + Base64UrlEncode(signature);
        }

        private static byte[] SignRs256(string signingInput, string privateKeyPem)
        {
            // Unity/Mono에서는 RSA.ImportPkcs8* / RSACryptoServiceProvider 서명이
            // PlatformNotSupportedException을 낼 수 있어, BigInteger로 RS256을 직접 계산한다.
            RSAParameters key = ParseRsaPrivateKeyPem(privateKeyPem);

            byte[] hash;
            using (SHA256 sha = SHA256.Create())
            {
                hash = sha.ComputeHash(Encoding.UTF8.GetBytes(signingInput));
            }

            // DigestInfo for SHA-256 (RFC 8017)
            byte[] digestInfoPrefix =
            {
                0x30, 0x31, 0x30, 0x0d, 0x06, 0x09, 0x60, 0x86,
                0x48, 0x01, 0x65, 0x03, 0x04, 0x02, 0x01, 0x05,
                0x00, 0x04, 0x20
            };

            int modLen = key.Modulus.Length;
            int tLen = digestInfoPrefix.Length + hash.Length;
            int psLen = modLen - tLen - 3;
            if (psLen < 8)
            {
                throw new CryptographicException("RSA key is too small for PKCS#1 v1.5 SHA-256.");
            }

            byte[] encodedMessage = new byte[modLen];
            encodedMessage[0] = 0x00;
            encodedMessage[1] = 0x01;
            for (int i = 0; i < psLen; i++)
            {
                encodedMessage[2 + i] = 0xFF;
            }

            encodedMessage[2 + psLen] = 0x00;
            Buffer.BlockCopy(digestInfoPrefix, 0, encodedMessage, 3 + psLen, digestInfoPrefix.Length);
            Buffer.BlockCopy(hash, 0, encodedMessage, 3 + psLen + digestInfoPrefix.Length, hash.Length);

            BigInteger message = ToBigIntegerUnsigned(encodedMessage);
            BigInteger exponent = ToBigIntegerUnsigned(key.D);
            BigInteger modulus = ToBigIntegerUnsigned(key.Modulus);
            BigInteger signature = BigInteger.ModPow(message, exponent, modulus);
            return FromBigIntegerUnsigned(signature, modLen);
        }

        private static BigInteger ToBigIntegerUnsigned(byte[] bigEndian)
        {
            // BigInteger(byte[])는 little-endian + 부호 비트. 끝에 0을 붙여 양수로 만든다.
            byte[] littleEndian = new byte[bigEndian.Length + 1];
            for (int i = 0; i < bigEndian.Length; i++)
            {
                littleEndian[i] = bigEndian[bigEndian.Length - 1 - i];
            }

            return new BigInteger(littleEndian);
        }

        private static byte[] FromBigIntegerUnsigned(BigInteger value, int size)
        {
            byte[] littleEndian = value.ToByteArray();
            byte[] bigEndian = new byte[size];
            int copy = Math.Min(littleEndian.Length, size);
            for (int i = 0; i < copy; i++)
            {
                bigEndian[size - 1 - i] = littleEndian[i];
            }

            return bigEndian;
        }

        private static RSAParameters ParseRsaPrivateKeyPem(string pem)
        {
            const string pkcs8Header = "-----BEGIN PRIVATE KEY-----";
            const string pkcs8Footer = "-----END PRIVATE KEY-----";
            const string pkcs1Header = "-----BEGIN RSA PRIVATE KEY-----";
            const string pkcs1Footer = "-----END RSA PRIVATE KEY-----";

            if (pem.Contains(pkcs8Header))
            {
                byte[] pkcs8 = DecodePemBody(pem, pkcs8Header, pkcs8Footer);
                return ParsePkcs8RsaPrivateKey(pkcs8);
            }

            if (pem.Contains(pkcs1Header))
            {
                byte[] pkcs1 = DecodePemBody(pem, pkcs1Header, pkcs1Footer);
                return ParsePkcs1RsaPrivateKey(pkcs1);
            }

            throw new FormatException("Unsupported private key format. Expected a PEM PKCS#8 or PKCS#1 key.");
        }

        // PKCS#8 PrivateKeyInfo / 내부 RSAPrivateKey OCTET STRING 추출 후 파싱.
        private static RSAParameters ParsePkcs8RsaPrivateKey(byte[] pkcs8)
        {
            int offset = 0;
            int infoEnd = ReadSequence(pkcs8, ref offset);

            ReadInteger(pkcs8, ref offset); // version

            int algEnd = ReadSequence(pkcs8, ref offset);
            offset = algEnd; // AlgorithmIdentifier 본문 스킵

            byte[] privateKeyOctet = ReadOctetString(pkcs8, ref offset);
            if (offset > infoEnd)
            {
                throw new FormatException("Malformed PKCS#8 private key.");
            }

            return ParsePkcs1RsaPrivateKey(privateKeyOctet);
        }

        private static RSAParameters ParsePkcs1RsaPrivateKey(byte[] pkcs1)
        {
            int offset = 0;
            int end = ReadSequence(pkcs1, ref offset);
            ReadInteger(pkcs1, ref offset); // version

            byte[] modulus = ReadInteger(pkcs1, ref offset);
            byte[] exponent = ReadInteger(pkcs1, ref offset);
            byte[] d = ReadInteger(pkcs1, ref offset);
            byte[] p = ReadInteger(pkcs1, ref offset);
            byte[] q = ReadInteger(pkcs1, ref offset);
            byte[] dp = ReadInteger(pkcs1, ref offset);
            byte[] dq = ReadInteger(pkcs1, ref offset);
            byte[] iq = ReadInteger(pkcs1, ref offset);

            if (offset > end)
            {
                throw new FormatException("Malformed RSA private key ASN.1.");
            }

            return new RSAParameters
            {
                Modulus = modulus,
                Exponent = exponent,
                D = d,
                P = p,
                Q = q,
                DP = dp,
                DQ = dq,
                InverseQ = iq
            };
        }

        private static int ReadSequence(byte[] data, ref int offset)
        {
            byte tag = ReadTagAndLength(data, ref offset, out int length);
            if (tag != 0x30)
            {
                throw new FormatException($"Expected ASN.1 SEQUENCE, got 0x{tag:X2}.");
            }

            return offset + length;
        }

        private static byte[] ReadInteger(byte[] data, ref int offset)
        {
            byte tag = ReadTagAndLength(data, ref offset, out int length);
            if (tag != 0x02)
            {
                throw new FormatException($"Expected ASN.1 INTEGER, got 0x{tag:X2}.");
            }

            byte[] value = new byte[length];
            Buffer.BlockCopy(data, offset, value, 0, length);
            offset += length;

            // RSAParameters는 leading 0x00 부호 바이트를 원하지 않는다.
            if (value.Length > 1 && value[0] == 0x00)
            {
                byte[] trimmed = new byte[value.Length - 1];
                Buffer.BlockCopy(value, 1, trimmed, 0, trimmed.Length);
                return trimmed;
            }

            return value;
        }

        private static byte[] ReadOctetString(byte[] data, ref int offset)
        {
            byte tag = ReadTagAndLength(data, ref offset, out int length);
            if (tag != 0x04)
            {
                throw new FormatException($"Expected ASN.1 OCTET STRING, got 0x{tag:X2}.");
            }

            byte[] value = new byte[length];
            Buffer.BlockCopy(data, offset, value, 0, length);
            offset += length;
            return value;
        }

        private static byte ReadTagAndLength(byte[] data, ref int offset, out int length)
        {
            if (offset >= data.Length)
            {
                throw new FormatException("Unexpected end of ASN.1 data.");
            }

            byte tag = data[offset++];

            if (offset >= data.Length)
            {
                throw new FormatException("Unexpected end of ASN.1 length.");
            }

            int first = data[offset++];
            if ((first & 0x80) == 0)
            {
                length = first;
                return tag;
            }

            int count = first & 0x7F;
            if (count == 0 || count > 4 || offset + count > data.Length)
            {
                throw new FormatException("Invalid ASN.1 length encoding.");
            }

            length = 0;
            for (int i = 0; i < count; i++)
            {
                length = (length << 8) | data[offset++];
            }

            return tag;
        }

        private static byte[] DecodePemBody(string pem, string header, string footer)
        {
            int start = pem.IndexOf(header, StringComparison.Ordinal) + header.Length;
            int end = pem.IndexOf(footer, StringComparison.Ordinal);
            string body = pem.Substring(start, end - start)
                .Replace("\\n", string.Empty)
                .Replace("\n", string.Empty)
                .Replace("\r", string.Empty)
                .Trim();
            return Convert.FromBase64String(body);
        }

        private static string Base64UrlEncode(byte[] bytes)
        {
            return Convert.ToBase64String(bytes)
                .Replace('+', '-')
                .Replace('/', '_')
                .TrimEnd('=');
        }

        // ---- WAV / AudioClip ----

        // RIFF/WAVE 컨테이너에서 fmt 청크(채널/샘플레이트)와 data 청크를 찾아 AudioClip을 만든다.
        private static AudioClip ConvertWavToAudioClip(byte[] wav)
        {
            if (wav == null || wav.Length < 44 ||
                wav[0] != 'R' || wav[1] != 'I' || wav[2] != 'F' || wav[3] != 'F' ||
                wav[8] != 'W' || wav[9] != 'A' || wav[10] != 'V' || wav[11] != 'E')
            {
                MmLog.Error("[GoogleCloudTtsManager] Response audio is not a RIFF/WAVE stream.");
                return null;
            }

            int channels = 1;
            int sampleRate = 24000;
            int bitsPerSample = 16;
            int dataOffset = -1;
            int dataSize = 0;

            int offset = 12;
            while (offset + 8 <= wav.Length)
            {
                string chunkId = Encoding.ASCII.GetString(wav, offset, 4);
                int chunkSize = BitConverter.ToInt32(wav, offset + 4);
                int chunkBody = offset + 8;

                if (chunkId == "fmt ")
                {
                    channels = BitConverter.ToInt16(wav, chunkBody + 2);
                    sampleRate = BitConverter.ToInt32(wav, chunkBody + 4);
                    bitsPerSample = BitConverter.ToInt16(wav, chunkBody + 14);
                }
                else if (chunkId == "data")
                {
                    dataOffset = chunkBody;
                    dataSize = Math.Min(chunkSize, wav.Length - chunkBody);
                    break;
                }

                // 청크는 2바이트 경계로 정렬된다.
                offset = chunkBody + chunkSize + (chunkSize % 2);
            }

            if (dataOffset < 0 || dataSize <= 0 || bitsPerSample != 16)
            {
                MmLog.Error($"[GoogleCloudTtsManager] Unsupported WAV layout (bits: {bitsPerSample}).");
                return null;
            }

            int sampleCount = dataSize / 2;
            float[] samples = new float[sampleCount];
            for (int i = 0; i < sampleCount; i++)
            {
                short sample = (short)(wav[dataOffset + i * 2] | (wav[dataOffset + i * 2 + 1] << 8));
                samples[i] = sample / 32768f;
            }

            AudioClip clip = AudioClip.Create(
                "GoogleCloudTTS",
                sampleCount / channels,
                channels,
                sampleRate,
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

            // Web shell skips local AudioSource; still signal finished so the tutor can return to idle.
            if (audioSource != null && audioSource.isPlaying)
            {
                yield break;
            }

            SpeakingFinished?.Invoke();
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
            audioSource.spatialBlend = 0f;
        }

        private static float[] ExtractMarkTimes(SynthesizeTimepoint[] points, int unitCount, string rawJson)
        {
            if (unitCount <= 0)
            {
                return Array.Empty<float>();
            }

            float[] times = new float[unitCount];
            for (int i = 0; i < times.Length; i++)
            {
                times[i] = -1f;
            }

            ApplyTimepoints(times, points);
            if (!HasAllMarks(times) && !string.IsNullOrEmpty(rawJson))
            {
                ApplyTimepoints(times, ParseTimepointsFromJson(rawJson));
            }

            return times;
        }

        private static void ApplyTimepoints(float[] times, SynthesizeTimepoint[] points)
        {
            if (points == null)
            {
                return;
            }

            for (int i = 0; i < points.Length; i++)
            {
                SynthesizeTimepoint point = points[i];
                if (point == null || string.IsNullOrEmpty(point.markName))
                {
                    continue;
                }

                if (int.TryParse(point.markName, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx)
                    && idx >= 0 && idx < times.Length)
                {
                    times[idx] = point.timeSeconds;
                }
            }
        }

        private static bool HasAllMarks(float[] times)
        {
            for (int i = 0; i < times.Length; i++)
            {
                if (times[i] < 0f)
                {
                    return false;
                }
            }

            return times.Length > 0;
        }

        private static SynthesizeTimepoint[] ParseTimepointsFromJson(string json)
        {
            var list = new List<SynthesizeTimepoint>();
            int search = 0;
            while (search < json.Length)
            {
                int markAt = json.IndexOf("\"markName\"", search, StringComparison.Ordinal);
                if (markAt < 0)
                {
                    break;
                }

                int colon = json.IndexOf(':', markAt);
                int q1 = json.IndexOf('"', colon + 1);
                int q2 = q1 >= 0 ? json.IndexOf('"', q1 + 1) : -1;
                if (q1 < 0 || q2 < 0)
                {
                    break;
                }

                string name = json.Substring(q1 + 1, q2 - q1 - 1);
                int timeAt = json.IndexOf("\"timeSeconds\"", q2, StringComparison.Ordinal);
                int nextMark = json.IndexOf("\"markName\"", q2, StringComparison.Ordinal);
                if (timeAt < 0 || (nextMark >= 0 && timeAt > nextMark))
                {
                    search = q2 + 1;
                    continue;
                }

                int tColon = json.IndexOf(':', timeAt);
                int tEnd = tColon + 1;
                while (tEnd < json.Length && (char.IsDigit(json[tEnd]) || json[tEnd] == '.' || json[tEnd] == ' ' || json[tEnd] == '-'))
                {
                    tEnd++;
                }

                string number = json.Substring(tColon + 1, tEnd - tColon - 1).Trim();
                if (float.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out float seconds))
                {
                    list.Add(new SynthesizeTimepoint { markName = name, timeSeconds = seconds });
                }

                search = tEnd;
            }

            return list.ToArray();
        }
    }

    /// <summary>
    /// 한글 음절을 자모로 나눠 VRM viseme으로 맞춘다.
    /// Cloud TTS SSML mark 시각이 있으면 그 타이밍을 쓰고, 없으면 오디오 길이에 균등 배치.
    /// </summary>
    internal static class KoreanVisemeTimeline
    {
        public sealed class Unit
        {
            public int Start;
            public int End;
            public string Viseme = "aa";
            public bool LabialOnset;
            public bool LabialCoda;
        }

        public static List<Unit> ParseUnits(string text)
        {
            var units = new List<Unit>();
            if (string.IsNullOrEmpty(text))
            {
                return units;
            }

            int i = 0;
            while (i < text.Length)
            {
                char c = text[i];
                if (c >= 0xAC00 && c <= 0xD7A3)
                {
                    DecomposeHangul(c, out bool labialOnset, out string viseme, out bool labialCoda);
                    units.Add(new Unit
                    {
                        Start = i,
                        End = i + 1,
                        Viseme = viseme,
                        LabialOnset = labialOnset,
                        LabialCoda = labialCoda
                    });
                    i++;
                    continue;
                }

                if (IsLatinOrDigit(c))
                {
                    int start = i;
                    i++;
                    while (i < text.Length && IsLatinOrDigit(text[i]))
                    {
                        i++;
                    }

                    units.Add(new Unit { Start = start, End = i, Viseme = "aa" });
                    continue;
                }

                i++;
            }

            return units;
        }

        public static string BuildSsml(string text, List<Unit> units)
        {
            var sb = new StringBuilder();
            sb.Append("<speak>");
            int unitIndex = 0;
            for (int i = 0; i < text.Length; i++)
            {
                AppendXmlEscaped(sb, text[i]);
                if (unitIndex < units.Count && i == units[unitIndex].End - 1)
                {
                    sb.Append("<mark name=\"");
                    sb.Append(unitIndex.ToString(CultureInfo.InvariantCulture));
                    sb.Append("\"/>");
                    unitIndex++;
                }
            }

            sb.Append("</speak>");
            return sb.ToString();
        }

        public static BridgeVisemeKey[] BuildKeys(List<Unit> units, float[] markTimes, float duration)
        {
            if (units == null || units.Count == 0)
            {
                return Array.Empty<BridgeVisemeKey>();
            }

            float[] ends = ResolveEndTimes(units.Count, markTimes, duration);
            var keys = new List<BridgeVisemeKey>(units.Count * 3);
            for (int i = 0; i < units.Count; i++)
            {
                float start = i == 0 ? 0f : ends[i - 1];
                float end = ends[i];
                if (end < start)
                {
                    end = start;
                }

                EmitSyllable(keys, units[i], start, end);
            }

            if (duration > 0.05f)
            {
                AddKey(keys, duration, "sil");
            }

            return keys.ToArray();
        }

        private static float[] ResolveEndTimes(int count, float[] markTimes, float duration)
        {
            float[] ends = new float[count];
            bool complete = markTimes != null && markTimes.Length >= count;
            if (complete)
            {
                for (int i = 0; i < count; i++)
                {
                    if (markTimes[i] < 0f)
                    {
                        complete = false;
                        break;
                    }

                    ends[i] = markTimes[i];
                }
            }

            if (!complete)
            {
                float span = duration > 0.05f ? duration : count * 0.18f;
                for (int i = 0; i < count; i++)
                {
                    ends[i] = span * (i + 1) / count;
                }
            }

            return ends;
        }

        private static void EmitSyllable(List<BridgeVisemeKey> keys, Unit unit, float start, float end)
        {
            float dur = end - start;
            string vowel = string.IsNullOrEmpty(unit.Viseme) ? "aa" : unit.Viseme;
            if (unit.LabialOnset && dur > 0.05f)
            {
                AddKey(keys, start, "sil");
                AddKey(keys, start + Math.Min(0.07f, dur * 0.28f), vowel);
            }
            else
            {
                AddKey(keys, start, vowel);
            }

            if (unit.LabialCoda && dur > 0.06f)
            {
                AddKey(keys, end - Math.Min(0.09f, dur * 0.32f), "sil");
            }
        }

        private static void AddKey(List<BridgeVisemeKey> keys, float t, string viseme)
        {
            if (t < 0f)
            {
                t = 0f;
            }

            if (keys.Count > 0)
            {
                BridgeVisemeKey last = keys[keys.Count - 1];
                if (last.v == viseme && t - last.t < 0.012f)
                {
                    return;
                }
            }

            keys.Add(new BridgeVisemeKey { t = t, v = viseme });
        }

        private static void DecomposeHangul(char syllable, out bool labialOnset, out string viseme, out bool labialCoda)
        {
            int s = syllable - 0xAC00;
            int cho = s / 588;
            int jung = (s % 588) / 28;
            int jong = s % 28;
            labialOnset = cho == 6 || cho == 7 || cho == 8 || cho == 17;
            labialCoda = jong == 10 || jong == 11 || jong == 14 || jong == 16 || jong == 17 || jong == 18 || jong == 26;
            viseme = JungToViseme(jung);
        }

        private static string JungToViseme(int jung)
        {
            switch (jung)
            {
                case 0: // ㅏ
                case 2: // ㅑ
                case 4: // ㅓ
                case 6: // ㅕ
                case 9: // ㅘ
                    return "aa";
                case 1: // ㅐ
                case 3: // ㅒ
                case 5: // ㅔ
                case 7: // ㅖ
                case 10: // ㅙ
                case 11: // ㅚ
                case 15: // ㅞ
                case 16: // ㅟ
                case 19: // ㅢ
                case 20: // ㅣ
                    return "ee";
                case 8: // ㅗ
                case 12: // ㅛ
                    return "oh";
                case 13: // ㅜ
                case 14: // ㅝ
                case 17: // ㅠ
                    return "ou";
                case 18: // ㅡ
                    return "ih";
                default:
                    return "aa";
            }
        }

        private static bool IsLatinOrDigit(char c)
        {
            return (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
        }

        private static void AppendXmlEscaped(StringBuilder sb, char c)
        {
            switch (c)
            {
                case '&':
                    sb.Append("&amp;");
                    break;
                case '<':
                    sb.Append("&lt;");
                    break;
                case '>':
                    sb.Append("&gt;");
                    break;
                case '"':
                    sb.Append("&quot;");
                    break;
                case '\'':
                    sb.Append("&apos;");
                    break;
                default:
                    sb.Append(c);
                    break;
            }
        }
    }
}
