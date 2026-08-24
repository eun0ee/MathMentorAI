using System.Text;

namespace MathMentor.Utils
{
    /// <summary>Live Realtime 턴 진단 — Send <see cref="TurnDiagnostics"/>와 유사한 한 블록 요약.</summary>
    public class LiveTurnDiagnostics
    {
        public string Provider = string.Empty;
        public string Model = string.Empty;
        public string PromptName = string.Empty;
        public string UnitCardId = string.Empty;
        public string SttSource = "realtime";
        public string TtsPath = "realtime-pcm";
        public string UserText = string.Empty;
        public string TutorSpeech = string.Empty;
        public string StudentState = string.Empty;
        public bool FaceSnapSent;
        public string FaceSnapReason = string.Empty;
        public int FaceSnapSessionCount;
        public bool PaperSent;
        public bool PaperSkipped;
        public string PaperVerdict = string.Empty;
        public string PaperReason = string.Empty;
        public float PaperSsim = -1f;
        public bool SaveNoteTool;
        public bool SetEmotionTool;
        public bool MarkCompletedTool;
        public bool SaveNoteFallback;
        public bool HistorySeeded;
        public int HistoryTurns;
        public float SpeakMs = -1f;
        public float InputToDoneMs = -1f;
        public int AudioChunks;

        public void LogLiveTurnSummary()
        {
            StringBuilder sb = new StringBuilder(1024);
            sb.AppendLine("========== [LiveTurn] COMPLETE ==========");
            sb.AppendLine($"provider: {OrDash(Provider)} / {OrDash(Model)}");
            sb.AppendLine($"pedagogy: {MathMentor.AI.TutorPromptCatalog.FormatMetaLine(PromptName, UnitCardId)}");
            sb.AppendLine($"stt: {OrDash(SttSource)}  tts: {OrDash(TtsPath)}");
            sb.AppendLine(
                $"face: signal={(string.IsNullOrEmpty(StudentState) ? "(none)" : StudentState)}  " +
                $"snap={Yn(FaceSnapSent)}{(FaceSnapSent ? $" ({OrDash(FaceSnapReason)})" : string.Empty)}  " +
                $"snapSession={FaceSnapSessionCount}  " +
                $"history: seeded={Yn(HistorySeeded)} turns={HistoryTurns}");
            sb.AppendLine(
                $"paper: sent={Yn(PaperSent)} skipped={Yn(PaperSkipped)} verdict={OrNa(PaperVerdict)} " +
                $"reason={OrDash(PaperReason)}{(PaperSsim >= 0f ? $" ssim={PaperSsim:F3}" : string.Empty)}");
            sb.AppendLine(
                $"tools: saveNote={Yn(SaveNoteTool)} emotion={Yn(SetEmotionTool)} " +
                $"markCompleted={Yn(MarkCompletedTool)} " +
                $"fallbacks: saveNote={Yn(SaveNoteFallback)}");
            sb.AppendLine($"timing: speakMs={SpeakMs:F0} inputToDoneMs={InputToDoneMs:F0} pcmChunks={AudioChunks}");
            sb.AppendLine($"user: {Truncate(UserText, 200)}");
            sb.AppendLine($"tutor: {Truncate(TutorSpeech, 240)}");
            sb.AppendLine("=========================================");
            MmLog.Log(LogChannel.Turn, sb.ToString());
        }

        private static string Yn(bool value) => value ? "yes" : "no";

        private static string OrNa(string value) => string.IsNullOrEmpty(value) ? "n/a" : value;

        private static string OrDash(string value) => string.IsNullOrEmpty(value) ? "-" : value;

        private static string Truncate(string value, int max)
        {
            if (string.IsNullOrEmpty(value))
            {
                return "(empty)";
            }

            return value.Length <= max ? value : value.Substring(0, max) + "...";
        }
    }
}
