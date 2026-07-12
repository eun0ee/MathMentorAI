namespace MathMentor.Avatar
{
    public interface IAvatarFeedback
    {
        void EnterIdle();
        void EnterThinking();
        void EnterSpeaking(string responseText);
        void PlayEmotion(string emotionTag);
    }
}
