using System;
using System.Collections.Generic;

namespace MathMentor.Utils
{
    [Serializable]
    public class ChatMessage
    {
        public string Role;
        public string Text;
        public bool HasImage;
        public bool HasAudio;

        public ChatMessage(string role, string text, bool hasImage = false, bool hasAudio = false)
        {
            Role = role;
            Text = text;
            HasImage = hasImage;
            HasAudio = hasAudio;
        }
    }

    public enum ConversationState
    {
        Idle,
        WaitingForImage,
        Ready,
        Processing,
        Responding
    }
}
