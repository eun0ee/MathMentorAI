using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using MathMentor.Avatar;
using UnityEngine;

namespace MathMentor.Utils
{
    [Serializable]
    public class GeminiTutorResponse
    {
        public string Text;
        public string Note;
        public string Speech;
        public string Emotion;
        public string ProblemSummary;
        public string Concept;
        /// <summary>음성 입력이 있을 때 Gemini가 전사한 학생 발화 (방법 A).</summary>
        public string UserTranscript;
        /// <summary>최종 정답 인정 턴이면 true. UI에서 다음 문제 버튼을 띄운다.</summary>
        public bool Completed;

        public GeminiTutorResponse(
            string text,
            string emotion,
            string problemSummary = "",
            string speech = "",
            string concept = "",
            string note = "",
            string userTranscript = "",
            bool completed = false)
        {
            Text = text ?? string.Empty;
            Note = note ?? string.Empty;
            Speech = speech ?? string.Empty;
            Emotion = emotion;
            ProblemSummary = problemSummary ?? string.Empty;
            Concept = concept ?? string.Empty;
            UserTranscript = userTranscript ?? string.Empty;
            Completed = completed;
        }

        // Teacher's Note용: note 우선, 없으면 text.
        public string GetNoteText()
        {
            if (!string.IsNullOrWhiteSpace(Note))
            {
                return Note;
            }

            return Text;
        }

        // TTS/대사: speech 우선, 없으면 text.
        public string GetSpeechText()
        {
            return string.IsNullOrWhiteSpace(Speech) ? Text : Speech;
        }
    }

    public enum GeminiApiKeySource
    {
        Free = 0,
        Paid = 1
    }

    public static class GeminiConfigLoader
    {
        private const string FreeKeyFileName = "gemini_api_key.txt";
        private const string PaidKeyFileName = "gemini_api_key_paid.txt";
        private const string SecretsFolderName = "Secrets";

        // 기본(무료) 키를 로드한다.
        public static string LoadApiKey()
        {
            return LoadApiKey(GeminiApiKeySource.Free);
        }

        // Inspector에서 선택한 소스에 맞는 API 키 파일을 로드한다.
        public static string LoadApiKey(GeminiApiKeySource keySource)
        {
            string fileName = keySource == GeminiApiKeySource.Paid
                ? PaidKeyFileName
                : FreeKeyFileName;

            string projectSecretsPath = Path.GetFullPath(
                Path.Combine(Application.dataPath, "..", SecretsFolderName, fileName));

            if (File.Exists(projectSecretsPath))
            {
                return File.ReadAllText(projectSecretsPath).Trim();
            }

            string streamingAssetsPath = Path.Combine(Application.streamingAssetsPath, fileName);
            if (File.Exists(streamingAssetsPath))
            {
                return File.ReadAllText(streamingAssetsPath).Trim();
            }

            Debug.LogError(
                "[GeminiConfigLoader] API key file not found. " +
                $"Create {SecretsFolderName}/{fileName} at the project root.");
            return string.Empty;
        }
    }

    public static class GeminiResponseParser
    {
        public static GeminiTutorResponse Parse(string rawResponse)
        {
            if (string.IsNullOrWhiteSpace(rawResponse))
            {
                return new GeminiTutorResponse(string.Empty, AvatarEmotions.Idle);
            }

            string jsonPayload = ExtractJsonObject(rawResponse);
            if (string.IsNullOrEmpty(jsonPayload))
            {
                return new GeminiTutorResponse(rawResponse.Trim(), AvatarEmotions.Teaching);
            }

            // OpenAI Responses envelope가 통째로 들어오면 필드 파싱하지 않음
            if (jsonPayload.IndexOf("\"output\"", StringComparison.Ordinal) >= 0 &&
                jsonPayload.IndexOf("\"object\"", StringComparison.Ordinal) >= 0 &&
                jsonPayload.IndexOf("response", StringComparison.OrdinalIgnoreCase) >= 0 &&
                jsonPayload.IndexOf("\"speech\"", StringComparison.OrdinalIgnoreCase) < 0)
            {
                return new GeminiTutorResponse(string.Empty, AvatarEmotions.Idle);
            }

            string text = ExtractJsonStringField(jsonPayload, "text");
            string note = ExtractJsonStringField(jsonPayload, "note");
            string speech = ExtractJsonStringField(jsonPayload, "speech");
            string emotion = NormalizeEmotion(ExtractJsonStringField(jsonPayload, "emotion"));
            string problemSummary = ExtractJsonStringField(jsonPayload, "problemSummary");
            if (string.IsNullOrWhiteSpace(problemSummary))
            {
                problemSummary = ExtractJsonStringField(jsonPayload, "summary");
            }

            string concept = ExtractJsonStringField(jsonPayload, "concept");
            string userTranscript = ExtractJsonStringField(jsonPayload, "user_transcript");
            if (string.IsNullOrWhiteSpace(userTranscript))
            {
                userTranscript = ExtractJsonStringField(jsonPayload, "userTranscript");
            }

            bool completed = ExtractJsonBoolField(jsonPayload, "completed");
            if (!completed)
            {
                completed = ExtractJsonBoolField(jsonPayload, "session_complete");
            }

            if (string.IsNullOrWhiteSpace(text) && string.IsNullOrWhiteSpace(note))
            {
                text = rawResponse.Trim();
            }

            return new GeminiTutorResponse(
                text, emotion, problemSummary, speech, concept, note, userTranscript, completed);
        }

        private static string ExtractJsonObject(string rawResponse)
        {
            int start = rawResponse.IndexOf('{');
            int end = rawResponse.LastIndexOf('}');
            if (start < 0 || end <= start)
            {
                return string.Empty;
            }

            return rawResponse.Substring(start, end - start + 1);
        }

        private static string ExtractJsonStringField(string json, string fieldName)
        {
            string key = $"\"{fieldName}\"";
            int keyIndex = json.IndexOf(key, StringComparison.OrdinalIgnoreCase);
            if (keyIndex < 0)
            {
                return string.Empty;
            }

            int colonIndex = json.IndexOf(':', keyIndex + key.Length);
            if (colonIndex < 0)
            {
                return string.Empty;
            }

            int quoteStart = json.IndexOf('"', colonIndex + 1);
            if (quoteStart < 0)
            {
                return string.Empty;
            }

            int quoteEnd = quoteStart + 1;
            while (quoteEnd < json.Length)
            {
                if (json[quoteEnd] == '"' && json[quoteEnd - 1] != '\\')
                {
                    break;
                }

                quoteEnd++;
            }

            if (quoteEnd >= json.Length)
            {
                return string.Empty;
            }

            string value = json.Substring(quoteStart + 1, quoteEnd - quoteStart - 1);
            return value.Replace("\\n", "\n").Replace("\\\"", "\"").Replace("\\r", "\r");
        }

        private static bool ExtractJsonBoolField(string json, string fieldName)
        {
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(fieldName))
            {
                return false;
            }

            string key = "\"" + fieldName + "\"";
            int keyIndex = json.IndexOf(key, StringComparison.OrdinalIgnoreCase);
            if (keyIndex < 0)
            {
                return false;
            }

            int colonIndex = json.IndexOf(':', keyIndex + key.Length);
            if (colonIndex < 0)
            {
                return false;
            }

            int i = colonIndex + 1;
            while (i < json.Length && char.IsWhiteSpace(json[i]))
            {
                i++;
            }

            if (i >= json.Length)
            {
                return false;
            }

            if (json[i] == '"')
            {
                string asString = ExtractJsonStringField(json, fieldName);
                return string.Equals(asString, "true", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(asString, "1", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(asString, "yes", StringComparison.OrdinalIgnoreCase);
            }

            if (i + 4 <= json.Length &&
                string.Compare(json, i, "true", 0, 4, StringComparison.OrdinalIgnoreCase) == 0)
            {
                return true;
            }

            return false;
        }

        private static string NormalizeEmotion(string emotion)
        {
            if (string.IsNullOrWhiteSpace(emotion))
            {
                return AvatarEmotions.Teaching;
            }

            string normalized = emotion.Trim().ToLowerInvariant();
            switch (normalized)
            {
                case AvatarEmotions.Idle:
                case AvatarEmotions.Thinking:
                case AvatarEmotions.Teaching:
                case AvatarEmotions.Happy:
                case AvatarEmotions.Concerned:
                case AvatarEmotions.Angry:
                    return normalized;
                case "praise":
                case "celebrate":
                case "clap":
                    return AvatarEmotions.Happy;
                case "worry":
                case "reject":
                case "sad":
                    return AvatarEmotions.Concerned;
                default:
                    Debug.LogWarning($"[GeminiResponseParser] Unknown emotion '{emotion}', fallback to teaching.");
                    return AvatarEmotions.Teaching;
            }
        }
    }

    public static class GeminiJsonParser
    {
        public static string Escape(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            return value
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\n", "\\n")
                .Replace("\r", "\\r")
                .Replace("\t", "\\t");
        }

        public static string ExtractTextFromResponse(string json)
        {
            const string searchString = "\"text\": \"";
            int startIndex = json.IndexOf(searchString);
            if (startIndex == -1)
            {
                return "응답을 파싱할 수 없습니다.";
            }

            startIndex += searchString.Length;
            int endIndex = json.IndexOf("\"", startIndex);

            while (endIndex != -1 && json[endIndex - 1] == '\\')
            {
                endIndex = json.IndexOf("\"", endIndex + 1);
            }

            if (endIndex == -1)
            {
                return "응답을 파싱할 수 없습니다.";
            }

            string result = json.Substring(startIndex, endIndex - startIndex);
            return result.Replace("\\n", "\n").Replace("\\\"", "\"");
        }

        // 이전 버전 호환성을 위한 오버로드
        public static string BuildRequestJson(
            string systemPrompt,
            IReadOnlyList<ChatMessage> history,
            string userText,
            string imageBase64,
            bool includeImage)
        {
            return BuildRequestJson(systemPrompt, history, userText, imageBase64, string.Empty, includeImage, false);
        }

        // 이미지와 오디오를 함께 지원하는 멀티모달 버전
        public static string BuildRequestJson(
            string systemPrompt,
            IReadOnlyList<ChatMessage> history,
            string userText,
            string imageBase64,
            string audioBase64,
            bool includeImage,
            bool includeAudio)
        {
            StringBuilder jsonBuilder = new StringBuilder();
            jsonBuilder.Append("{");
            jsonBuilder.Append("\"system_instruction\":{\"parts\":[{\"text\":\"");
            jsonBuilder.Append(Escape(systemPrompt));
            jsonBuilder.Append("\"}]},");

            jsonBuilder.Append("\"contents\":[");
            for (int i = 0; i < history.Count; i++)
            {
                AppendHistoryMessage(jsonBuilder, history[i]);
                jsonBuilder.Append(",");
            }

            AppendUserMessage(jsonBuilder, userText, imageBase64, audioBase64, includeImage, includeAudio);
            jsonBuilder.Append("]}");
            return jsonBuilder.ToString();
        }

        private static void AppendHistoryMessage(StringBuilder jsonBuilder, ChatMessage message)
        {
            jsonBuilder.Append("{\"role\":\"");
            jsonBuilder.Append(message.Role);
            jsonBuilder.Append("\",\"parts\":[{\"text\":\"");
            jsonBuilder.Append(Escape(message.Text));
            jsonBuilder.Append("\"}]}");
        }

        private static void AppendUserMessage(
            StringBuilder jsonBuilder,
            string userText,
            string imageBase64,
            string audioBase64,
            bool includeImage,
            bool includeAudio)
        {
            jsonBuilder.Append("{\"role\":\"user\",\"parts\":[");
            jsonBuilder.Append("{\"text\":\"");
            jsonBuilder.Append(Escape(userText));
            jsonBuilder.Append("\"}");

            // 이미지 첨부
            if (includeImage && !string.IsNullOrEmpty(imageBase64))
            {
                jsonBuilder.Append(",{\"inline_data\":{\"mime_type\":\"image/jpeg\",\"data\":\"");
                jsonBuilder.Append(imageBase64);
                jsonBuilder.Append("\"}}");
            }

            // 오디오 첨부
            if (includeAudio && !string.IsNullOrEmpty(audioBase64))
            {
                jsonBuilder.Append(",{\"inline_data\":{\"mime_type\":\"audio/wav\",\"data\":\"");
                jsonBuilder.Append(audioBase64);
                jsonBuilder.Append("\"}}");
            }

            jsonBuilder.Append("]}");
        }
    }
}
