using System;

namespace MathMentor.AI
{
    // Gemini / OpenAI 공통 튜터 LLM 계약.
    public interface ITutorLlm
    {
        event Action<MathMentor.Utils.GeminiTutorResponse> ResponseReceived;
        event Action<string> RequestFailed;
        bool IsProcessing { get; }

        void SendMessage(
            string userText,
            string imageBase64,
            string audioBase64,
            bool includeImage,
            bool includeAudio,
            System.Collections.Generic.IReadOnlyList<MathMentor.Utils.ChatMessage> history);
    }

    public enum TutorLlmProvider
    {
        // 0이 기본(씬에 필드 없을 때 Unity가 0으로 로드함) → OpenAI 고정
        OpenAI = 0,
        Gemini = 1
    }

    /// <summary>Bridge Live voice duplex provider (Gemini Live vs OpenAI Realtime).</summary>
    public enum LiveRealtimeProvider
    {
        OpenAI = 0,
        Gemini = 1
    }
}
