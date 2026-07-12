namespace MathMentor.Audio
{
    public interface IAudioOutput
    {
        void Speak(string text);
        void StopSpeaking();
    }
}
