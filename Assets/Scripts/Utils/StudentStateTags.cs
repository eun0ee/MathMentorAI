namespace MathMentor.Utils
{
    // Gemini에 넘기는 로컬 얼굴 신호.
    // 감정/이해도를 단정하지 않고, 시선/얼굴 존재만 약한 추정으로 전달한다.
    // 신호명(looking_away 등)은 당분간 유지. AI용 해석 문구만 완화한다.
    public static class StudentStateTags
    {
        public const string LookingAtPaper = "looking_at_paper";
        public const string LookingAway = "looking_away";
        public const string FaceMissing = "face_missing";
        public const string Unknown = "unknown";

        public static readonly string[] All =
        {
            LookingAtPaper,
            LookingAway,
            FaceMissing,
            Unknown
        };

        public static bool IsKnownSignal(string signal)
        {
            if (string.IsNullOrWhiteSpace(signal))
            {
                return false;
            }

            for (int i = 0; i < All.Length; i++)
            {
                if (All[i] == signal)
                {
                    return true;
                }
            }

            return false;
        }

        // unknown은 Gemini에 붙이지 않는다.
        public static bool ShouldAttachToGemini(string signal)
        {
            return IsKnownSignal(signal) && signal != Unknown;
        }

        // SEND 요청에 붙이는 보조 컨텍스트 (짧게 - 매 요청 토큰 절약).
        public static string BuildAttentionContext(
            string signal,
            float confidence,
            float stableSeconds)
        {
            if (!ShouldAttachToGemini(signal))
            {
                return string.Empty;
            }

            return
                "[face] " + signal +
                " conf=" + confidence.ToString("F2") +
                " " + stableSeconds.ToString("F0") + "s | " +
                GetSoftInterpretation(signal) +
                " | pace only, never mention, no emotion claim";
        }

        // 하위 호환.
        public static string BuildContextBlock(string signal)
        {
            return BuildAttentionContext(signal, 0f, 0f);
        }

        // 임계 시간을 넘긴 드문 이벤트 (다음 SEND에만 한 번).
        public static string BuildAttentionEventBlock(string signal, float stableSeconds, float confidence)
        {
            if (!ShouldAttachToGemini(signal))
            {
                return string.Empty;
            }

            switch (signal)
            {
                case LookingAtPaper:
                    return
                        "[face-event] paper " + stableSeconds.ToString("F0") + "s conf=" +
                        confidence.ToString("F2") +
                        " / quiet solve / one short hint, do not mention";

                case FaceMissing:
                    return
                        "[face-event] face_missing " + stableSeconds.ToString("F0") +
                        "s / short reply, no immediate answer demand, do not mention";

                case LookingAway:
                    return
                        "[face-event] looking_away " + stableSeconds.ToString("F0") +
                        "s (often screen/tutor, NOT distracted) / short, invite write on paper, do not mention";

                default:
                    return string.Empty;
            }
        }

        // looking_away = 산만이 아니라 "종이를 안 내려다봄(화면 가능)".
        public static string GetSoftInterpretation(string signal)
        {
            switch (signal)
            {
                case LookingAtPaper:
                    return "looking at paper";
                case LookingAway:
                    return "not looking down at paper (may face screen)";
                case FaceMissing:
                    return "face not detected";
                default:
                    return "unknown";
            }
        }
    }
}
