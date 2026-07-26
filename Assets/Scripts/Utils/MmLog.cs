using UnityEngine;

namespace MathMentor.Utils
{
    // Console 로그 집중 모드. Admin(E) 패널에서 채널별 ON/OFF.
    public enum LogChannel
    {
        Ai = 0,
        Tts = 1,
        Face = 2,
        Paper = 3,
        Camera = 4,
        Turn = 5,
        System = 6
    }

    public static class MmLog
    {
        private static readonly bool[] Enabled =
        {
            true, // Ai
            true, // Tts
            true, // Face
            true, // Paper
            true, // Camera
            true, // Turn
            true  // System
        };

        public static int ChannelCount => Enabled.Length;

        public static bool IsEnabled(LogChannel channel)
        {
            int index = (int)channel;
            return index >= 0 && index < Enabled.Length && Enabled[index];
        }

        public static void SetEnabled(LogChannel channel, bool enabled)
        {
            int index = (int)channel;
            if (index < 0 || index >= Enabled.Length)
            {
                return;
            }

            Enabled[index] = enabled;
        }

        public static void SetAll(bool enabled)
        {
            for (int i = 0; i < Enabled.Length; i++)
            {
                Enabled[i] = enabled;
            }
        }

        public static string ShortName(LogChannel channel)
        {
            switch (channel)
            {
                case LogChannel.Ai: return "AI";
                case LogChannel.Tts: return "TTS";
                case LogChannel.Face: return "Face";
                case LogChannel.Paper: return "Paper";
                case LogChannel.Camera: return "Cam";
                case LogChannel.Turn: return "Turn";
                case LogChannel.System: return "Sys";
                default: return channel.ToString();
            }
        }

        public static void Log(LogChannel channel, string message)
        {
            if (!IsEnabled(channel))
            {
                return;
            }

            Debug.Log(message);
        }

        public static void Warn(LogChannel channel, string message)
        {
            if (!IsEnabled(channel))
            {
                return;
            }

            Debug.LogWarning(message);
        }

        // Error는 집중 모드와 무관하게 항상 출력 (놓치면 디버깅이 어려움).
        public static void Error(string message)
        {
            Debug.LogError(message);
        }
    }
}
