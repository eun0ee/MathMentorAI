using System;
using System.Text;
using UnityEngine;

namespace MathMentor.Bridge
{
    /// <summary>
    /// MathMentorBridge envelope: { "v":1, "type":"...", "id":"uuid", "payload":{} }
    /// </summary>
    public static class BridgeMessageTypes
    {
        public const string Ping = "ping";
        public const string Pong = "pong";
        public const string Ready = "ready";
        public const string StatusPhase = "status.phase";
        public const string TutorTurn = "tutor.turn";
        /// <summary>Unity → web: 학생 발화/입력 말풍선 동기화.</summary>
        public const string StudentTurn = "student.turn";
        /// <summary>web → Unity: 텍스트 SEND 요청 (P3).</summary>
        public const string SessionSend = "session.send";
        /// <summary>web → Unity: 학습노트 세션 재개.</summary>
        public const string SessionResume = "session.resume";
        /// <summary>web → Unity: 새 문제(세션 리셋).</summary>
        public const string SessionReset = "session.reset";
        /// <summary>Unity → web: Study 문제 카드·대화 스냅샷.</summary>
        public const string SessionState = "session.state";
        /// <summary>web → Unity: 마이크 녹음 시작.</summary>
        public const string SessionRecordStart = "session.record.start";
        /// <summary>web → Unity: 마이크 녹음 중지.</summary>
        public const string SessionRecordStop = "session.record.stop";
        /// <summary>web → Unity: 녹음 취소(클립 삭제).</summary>
        public const string SessionRecordCancel = "session.record.cancel";
        /// <summary>Unity → web: 녹음 상태 동기화.</summary>
        public const string SessionRecordState = "session.record.state";
        /// <summary>web → Unity: start Gemini Live session.</summary>
        public const string SessionLiveStart = "session.live.start";
        /// <summary>web → Unity: stop Gemini Live session.</summary>
        public const string SessionLiveStop = "session.live.stop";
        /// <summary>web → Unity: PCM 16kHz 16-bit LE chunk (base64).</summary>
        public const string SessionLiveAudio = "session.live.audio";
        /// <summary>web → Unity: browser tutor PCM/WAV playback finished (half-duplex ungate).</summary>
        public const string SessionLivePlaybackEnd = "session.live.playback.end";
        /// <summary>Unity → web: Gemini Live session status.</summary>
        public const string SessionLiveState = "session.live.state";
        /// <summary>Unity → web: Cloud TTS WAV (P4, Unity remains TTS engine).</summary>
        public const string TutorAudio = "tutor.audio";
        /// <summary>web → Unity: 학습노트 목록 요청. Unity → web: 동일 type으로 응답.</summary>
        public const string NotesList = "notes.list";
        /// <summary>web → Unity: 학습노트 상세 요청 { id }.</summary>
        public const string NotesGet = "notes.get";
        /// <summary>Unity → web: 학습노트 상세 응답.</summary>
        public const string NotesDetail = "notes.detail";
        /// <summary>Unity → web: 노트 저장/완료 후 History 갱신 힌트.</summary>
        public const string NotesChanged = "notes.changed";
    }

    [Serializable]
    public class BridgeReadyPayload
    {
        public string role = "unity";
        public int version = 1;
    }

    [Serializable]
    public class BridgeStatusPhasePayload
    {
        public string phase;
    }

    [Serializable]
    public class BridgeTutorTurnPayload
    {
        public string speech;
        public string note;
        public string emotion;
        public bool completed;
        public string summary;
        public string concept;
    }

    [Serializable]
    public class BridgeSessionResumePayload
    {
        public string id;
    }

    [Serializable]
    public class BridgeChatTurnDto
    {
        public string role = string.Empty;
        public string text = string.Empty;
    }

    [Serializable]
    public class BridgeSessionStatePayload
    {
        public bool ok = true;
        public string error = string.Empty;
        public string noteId = string.Empty;
        public string problemSummary = string.Empty;
        public string concept = string.Empty;
        public string unitTitle = string.Empty;
        public string status = string.Empty;
        public BridgeChatTurnDto[] turns = System.Array.Empty<BridgeChatTurnDto>();
    }

    [Serializable]
    public class BridgeStudentTurnPayload
    {
        public string text;
        public bool from_stt;
    }

    [Serializable]
    public class BridgeSessionSendPayload
    {
        public string text;
    }

    [Serializable]
    public class BridgeSessionRecordStatePayload
    {
        public bool recording;
        public bool ready;
        public float duration;
        public string error = string.Empty;
    }

    [Serializable]
    public class BridgeVisemeKey
    {
        public float t;
        public string v = "sil";
    }

    [Serializable]
    public class BridgeTutorAudioPayload
    {
        public string mime = "audio/wav";
        public string data;
        public bool interrupt;
        public BridgeVisemeKey[] visemes = Array.Empty<BridgeVisemeKey>();
    }

    [Serializable]
    public class BridgeLiveStartPayload
    {
        public string provider = "openai";
    }

    [Serializable]
    public class BridgeLiveAudioPayload
    {
        public string mime = "audio/pcm;rate=16000";
        public string data;
    }

    [Serializable]
    public class BridgeLiveStatePayload
    {
        public bool active;
        public string error = string.Empty;
        public string model = string.Empty;
        public string provider = string.Empty;
        public bool resumeBlocked;
        public int historyTurns;
        public string sttSource = string.Empty;
        public bool useSendTtsStack;
    }

    [Serializable]
    public class BridgeNotesGetPayload
    {
        public string id;
    }

    [Serializable]
    public class BridgeNoteSummaryDto
    {
        public string id = string.Empty;
        public string createdAt = string.Empty;
        public string updatedAt = string.Empty;
        public string problemSummary = string.Empty;
        public string concept = string.Empty;
        public string lastNote = string.Empty;
        public string finalAnswer = string.Empty;
        public string status = "in_progress";
        public int turnCount;
        public string promptName = string.Empty;
        public string unitCardId = string.Empty;
    }

    [Serializable]
    public class BridgeNotesListPayload
    {
        public BridgeNoteSummaryDto[] notes = Array.Empty<BridgeNoteSummaryDto>();
    }

    [Serializable]
    public class BridgeNoteTurnDto
    {
        public string role = string.Empty;
        public string user = string.Empty;
        public string note = string.Empty;
        public string speech = string.Empty;
        public string summary = string.Empty;
        public bool paperIncluded;
        public string at = string.Empty;
    }

    [Serializable]
    public class BridgeNoteDetailPayload
    {
        public bool ok = true;
        public string error = string.Empty;
        public string id = string.Empty;
        public string createdAt = string.Empty;
        public string updatedAt = string.Empty;
        public string problemSummary = string.Empty;
        public string concept = string.Empty;
        public string lastNote = string.Empty;
        public string finalAnswer = string.Empty;
        public string status = "in_progress";
        public int turnCount;
        public string promptName = string.Empty;
        public string unitCardId = string.Empty;
        public BridgeNoteTurnDto[] turns = Array.Empty<BridgeNoteTurnDto>();
    }

    /// <summary>
    /// JsonUtility는 임의 nested payload를 못 다루므로 envelope는 수동 조립/파싱한다.
    /// </summary>
    public static class BridgeJson
    {
        public static string NewId()
        {
            return Guid.NewGuid().ToString("D");
        }

        public static string Wrap(string type, string payloadJson, string id = null)
        {
            if (string.IsNullOrEmpty(payloadJson))
            {
                payloadJson = "{}";
            }

            var sb = new StringBuilder(64 + payloadJson.Length);
            sb.Append("{\"v\":1,\"type\":");
            AppendQuoted(sb, type ?? string.Empty);
            sb.Append(",\"id\":");
            AppendQuoted(sb, string.IsNullOrEmpty(id) ? NewId() : id);
            sb.Append(",\"payload\":");
            sb.Append(payloadJson);
            sb.Append('}');
            return sb.ToString();
        }

        public static string WrapObject<T>(string type, T payload, string id = null)
        {
            string payloadJson = payload == null ? "{}" : JsonUtility.ToJson(payload);
            return Wrap(type, payloadJson, id);
        }

        public static bool TryGetType(string json, out string type)
        {
            type = null;
            if (string.IsNullOrEmpty(json))
            {
                return false;
            }

            return TryExtractStringField(json, "type", out type) && !string.IsNullOrEmpty(type);
        }

        public static bool TryGetId(string json, out string id)
        {
            return TryExtractStringField(json, "id", out id);
        }

        public static bool TryGetPayloadJson(string json, out string payloadJson)
        {
            payloadJson = null;
            if (string.IsNullOrEmpty(json))
            {
                return false;
            }

            const string key = "\"payload\"";
            int keyIndex = json.IndexOf(key, StringComparison.Ordinal);
            if (keyIndex < 0)
            {
                return false;
            }

            int colon = json.IndexOf(':', keyIndex + key.Length);
            if (colon < 0)
            {
                return false;
            }

            int start = colon + 1;
            while (start < json.Length && char.IsWhiteSpace(json[start]))
            {
                start++;
            }

            if (start >= json.Length)
            {
                return false;
            }

            if (json[start] == '{')
            {
                int end = FindMatchingBrace(json, start);
                if (end < 0)
                {
                    return false;
                }

                payloadJson = json.Substring(start, end - start + 1);
                return true;
            }

            // null / primitive — spike에서는 객체만 사용
            return false;
        }

        public static T ParsePayload<T>(string envelopeJson) where T : class
        {
            if (!TryGetPayloadJson(envelopeJson, out string payloadJson) || string.IsNullOrEmpty(payloadJson))
            {
                return null;
            }

            try
            {
                return JsonUtility.FromJson<T>(payloadJson);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool TryExtractStringField(string json, string field, out string value)
        {
            value = null;
            string key = "\"" + field + "\"";
            int keyIndex = json.IndexOf(key, StringComparison.Ordinal);
            if (keyIndex < 0)
            {
                return false;
            }

            int colon = json.IndexOf(':', keyIndex + key.Length);
            if (colon < 0)
            {
                return false;
            }

            int start = colon + 1;
            while (start < json.Length && char.IsWhiteSpace(json[start]))
            {
                start++;
            }

            if (start >= json.Length || json[start] != '"')
            {
                return false;
            }

            start++;
            var sb = new StringBuilder();
            for (int i = start; i < json.Length; i++)
            {
                char c = json[i];
                if (c == '\\' && i + 1 < json.Length)
                {
                    sb.Append(json[i + 1]);
                    i++;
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

        private static int FindMatchingBrace(string s, int openIndex)
        {
            int depth = 0;
            bool inString = false;
            for (int i = openIndex; i < s.Length; i++)
            {
                char c = s[i];
                if (inString)
                {
                    if (c == '\\' && i + 1 < s.Length)
                    {
                        i++;
                        continue;
                    }

                    if (c == '"')
                    {
                        inString = false;
                    }

                    continue;
                }

                if (c == '"')
                {
                    inString = true;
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

        private static void AppendQuoted(StringBuilder sb, string value)
        {
            sb.Append('"');
            if (!string.IsNullOrEmpty(value))
            {
                for (int i = 0; i < value.Length; i++)
                {
                    char c = value[i];
                    switch (c)
                    {
                        case '\\':
                            sb.Append("\\\\");
                            break;
                        case '"':
                            sb.Append("\\\"");
                            break;
                        case '\n':
                            sb.Append("\\n");
                            break;
                        case '\r':
                            sb.Append("\\r");
                            break;
                        case '\t':
                            sb.Append("\\t");
                            break;
                        default:
                            sb.Append(c);
                            break;
                    }
                }
            }

            sb.Append('"');
        }
    }
}
