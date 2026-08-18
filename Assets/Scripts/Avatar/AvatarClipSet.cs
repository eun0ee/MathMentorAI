using UnityEngine;

namespace MathMentor.Avatar
{
    [CreateAssetMenu(fileName = "AvatarClipSet", menuName = "MathMentor/Avatar Clip Set")]
    public class AvatarClipSet : ScriptableObject
    {
        public AnimationClip Idle;
        public AnimationClip Thinking;
        public AnimationClip Teaching;
        public AnimationClip Happy;
        public AnimationClip Concerned;
        public AnimationClip Angry;

        public AnimationClip GetClip(string emotion)
        {
            if (string.IsNullOrWhiteSpace(emotion))
            {
                return Idle != null ? Idle : Teaching;
            }

            switch (emotion.Trim().ToLowerInvariant())
            {
                case AvatarEmotions.Idle:
                    return Idle;
                case AvatarEmotions.Thinking:
                    return Thinking;
                case AvatarEmotions.Teaching:
                    return Teaching;
                case AvatarEmotions.Happy:
                    return Happy != null ? Happy : Teaching;
                case AvatarEmotions.Concerned:
                    return Concerned != null ? Concerned : Teaching;
                case AvatarEmotions.Angry:
                    return Angry != null ? Angry : Teaching;
                default:
                    return Teaching != null ? Teaching : Idle;
            }
        }
    }
}
