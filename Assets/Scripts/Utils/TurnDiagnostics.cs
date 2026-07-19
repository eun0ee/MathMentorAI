using System.Text;

namespace MathMentor.Utils
{
    // 한 번의 SEND~응답 구간 진단 정보를 모았다가 마지막에 한 블록으로 출력한다.
    public class TurnDiagnostics
    {
        public string Provider = string.Empty;
        public string Model = string.Empty;
        public string PromptName = string.Empty;
        public string UnitCardId = string.Empty;
        public string SttNote = string.Empty;
        public string Question = string.Empty;
        public string StudentState = string.Empty;
        public bool FaceCaptured;
        public bool PaperCaptured;
        public bool PaperHadBaseline;
        public float PaperMad = -1f;
        public float PaperThreshold = 0.085f;
        public float PaperChangedBlockRatio = -1f;
        public bool PaperChanged;
        public string PaperReason = string.Empty;
        public float PaperSsim = -1f;
        public float PaperInkDelta = -1f;
        public string PaperVerdict = string.Empty;
        public bool IncludeImage;
        public bool IncludeAudio;
        public string PaperFlag = "unchanged";
        public int ImageBase64Chars;
        public int AudioBase64Chars;
        public string UserPayload = string.Empty;
        public int CompactHistoryCount;
        public string CompactHistoryPreview = string.Empty;
        public int LocalHistoryCount;
        public int HttpStatus = -1;
        public int RetryCount;
        public string Fallback = "none";

        public string ResponseSummary = string.Empty;
        public string ResponseConcept = string.Empty;
        public string ResponseText = string.Empty;
        public string ResponseSpeech = string.Empty;
        public string ResponseEmotion = string.Empty;
        public bool ResponseCompleted;
        public bool RequestSucceeded = true;
        public string ErrorMessage = string.Empty;

        public void LogRequestSummary()
        {
            StringBuilder sb = new StringBuilder(1024);
            sb.AppendLine("========== [Turn] REQUEST ==========");
            sb.AppendLine($"provider: {ProviderLabel()}");
            sb.AppendLine($"pedagogy: {MathMentor.AI.TutorPromptCatalog.FormatMetaLine(PromptName, UnitCardId)}");
            sb.AppendLine($"question: {Truncate(Question, 120)}");
            sb.AppendLine($"signal: {(string.IsNullOrEmpty(StudentState) ? "(none)" : StudentState)}");
            sb.AppendLine(
                $"paper: captured={Yn(PaperCaptured)}  verdict={OrNa(PaperVerdict)}  " +
                $"changed={Yn(PaperChanged)}  reason={OrDash(PaperReason)}");
            sb.AppendLine(
                $"      sent={Yn(IncludeImage)}  flag={PaperFlag}  jpeg_chars={ImageBase64Chars}" +
                PaperMetricsSuffix());
            sb.AppendLine(
                $"audio: recorded={Yn(IncludeAudio)}  chars={AudioBase64Chars}" +
                (string.IsNullOrEmpty(SttNote) ? string.Empty : $"  ({SttNote})"));
            sb.AppendLine(
                $"history: compact={CompactHistoryCount}  local={LocalHistoryCount}  face={Yn(FaceCaptured)}");
            sb.AppendLine("--- payload ---");
            sb.AppendLine(Truncate(UserPayload, 800));
            if (!string.IsNullOrEmpty(CompactHistoryPreview))
            {
                sb.AppendLine("--- history preview ---");
                sb.AppendLine(CompactHistoryPreview);
            }

            sb.AppendLine("====================================");
            MmLog.Log(LogChannel.Turn, sb.ToString());
        }

        public void LogCompleteSummary()
        {
            StringBuilder sb = new StringBuilder(1536);
            sb.AppendLine("========== [Turn] COMPLETE ==========");
            sb.AppendLine(
                $"result: {(RequestSucceeded ? "OK" : "FAIL")}  provider={ProviderLabel()}  " +
                $"http={HttpStatusLabel()}  retry={RetryCount}  fallback={Fallback}");
            sb.AppendLine($"pedagogy: {MathMentor.AI.TutorPromptCatalog.FormatMetaLine(PromptName, UnitCardId)}");
            if (!RequestSucceeded)
            {
                sb.AppendLine($"error: {Truncate(ErrorMessage, 300)}");
            }

            sb.AppendLine(
                $"paper: sent={Yn(IncludeImage)}  flag={PaperFlag}  verdict={OrNa(PaperVerdict)}  " +
                $"reason={OrDash(PaperReason)}");
            sb.AppendLine(
                $"audio: sent={Yn(IncludeAudio)}" +
                (string.IsNullOrEmpty(SttNote) ? string.Empty : $"  ({SttNote})") +
                $"  history={CompactHistoryCount}");
            sb.AppendLine("--- response ---");
            sb.AppendLine($"summary: {Truncate(ResponseSummary, 200)}");
            sb.AppendLine($"concept: {Truncate(ResponseConcept, 120)}");
            sb.AppendLine($"note:    {Truncate(ResponseText, 300)}");
            sb.AppendLine($"speech:  {Truncate(ResponseSpeech, 200)}");
            sb.AppendLine($"emotion: {OrDash(ResponseEmotion)}  completed={Yn(ResponseCompleted)}");
            sb.AppendLine("=====================================");
            MmLog.Log(LogChannel.Turn, sb.ToString());
        }

        private string ProviderLabel()
        {
            string provider = string.IsNullOrEmpty(Provider) ? "?" : Provider;
            string model = string.IsNullOrEmpty(Model) ? "?" : Model;
            return $"{provider} / {model}";
        }

        private string HttpStatusLabel()
        {
            return HttpStatus < 0 ? "n/a" : HttpStatus.ToString();
        }

        private string PaperMetricsSuffix()
        {
            if (PaperSsim < 0f && PaperMad < 0f && PaperInkDelta < 0f && PaperChangedBlockRatio < 0f)
            {
                return string.Empty;
            }

            StringBuilder m = new StringBuilder();
            if (PaperSsim >= 0f)
            {
                m.Append($"  ssim={PaperSsim:F3}");
            }

            if (PaperInkDelta >= 0f)
            {
                m.Append($"  ink={PaperInkDelta:F3}");
            }

            if (PaperMad >= 0f)
            {
                m.Append($"  mad={PaperMad:F3}");
            }

            if (PaperChangedBlockRatio >= 0f)
            {
                m.Append($"  blocks={PaperChangedBlockRatio:F2}");
            }

            return m.ToString();
        }

        private static string Yn(bool value)
        {
            return value ? "yes" : "no";
        }

        private static string OrNa(string value)
        {
            return string.IsNullOrEmpty(value) ? "n/a" : value;
        }

        private static string OrDash(string value)
        {
            return string.IsNullOrEmpty(value) ? "-" : value;
        }

        private static string Truncate(string value, int max)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            return value.Length <= max ? value : value.Substring(0, max) + "...";
        }
    }
}
