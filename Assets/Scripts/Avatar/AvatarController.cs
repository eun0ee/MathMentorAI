using System.Collections;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UniVRM10;

namespace MathMentor.Avatar
{
    public class AvatarController : MonoBehaviour, IAvatarFeedback
    {
        private const float CrossFadeDuration = 0.25f;
        private const int MixerSlots = 2;

        [Header("Model")]
        [SerializeField] private GameObject avatarModelPrefab;
        [SerializeField] private AvatarClipSet clipSet;

        [Header("Runtime")]
        [SerializeField] private Animator animator;
        [SerializeField] private AvatarPlaybackMode playbackMode = AvatarPlaybackMode.AnimatorController;
        [SerializeField] private RuntimeAnimatorController animatorController;
        [SerializeField] private bool pinHips = false;
        [SerializeField] private bool autoReturnToIdle = true;

        private PlayableGraph playableGraph;
        private AnimationMixerPlayable mixerPlayable;
        private AnimationClipPlayable clipPlayable;
        private AnimationPlayableOutput playableOutput;
        private int currentMixerSlot;
        private bool graphInitialized;
        private bool hasPlayedAnimatorState;
        private string currentEmotion = AvatarEmotions.Idle;
        private Coroutine returnToIdleCoroutine;
        private Coroutine holdPoseCoroutine;
        private Coroutine mixerFadeCoroutine;
        private bool isInitialized;
        private Vector3 lockedHipsLocalPosition;
        private bool hasLockedHips;

        public AvatarClipSet ClipSet => clipSet;

        public AvatarPlaybackMode PlaybackMode
        {
            get => playbackMode;
            set
            {
                if (playbackMode == value)
                {
                    return;
                }

                playbackMode = value;
                if (isInitialized && animator != null)
                {
                    PrepareAnimator();
                    if (!string.IsNullOrEmpty(currentEmotion))
                    {
                        PlayEmotion(currentEmotion);
                    }
                }
            }
        }

        public bool PinHips
        {
            get => pinHips;
            set => pinHips = value;
        }

        public bool AutoReturnToIdle
        {
            get => autoReturnToIdle;
            set => autoReturnToIdle = value;
        }

        private void Start()
        {
            StartCoroutine(InitializeAvatarRoutine());
        }

        private void OnDestroy()
        {
            CancelReturnToIdle();
            CancelHoldPose();
            CancelMixerFade();
            DestroyPlayableGraph();
        }

        private void LateUpdate()
        {
            PinHipsToPlace();
        }

        public void EnterIdle()
        {
            PlayEmotion(AvatarEmotions.Idle);
        }

        public void EnterThinking()
        {
            PlayEmotion(AvatarEmotions.Thinking, restartIfSame: false);
        }

        public void EnterSpeaking(string responseText)
        {
            PlayEmotion(AvatarEmotions.Teaching);
        }

        public void PlayEmotion(string emotionTag)
        {
            PlayEmotion(emotionTag, restartIfSame: true);
        }

        public void StopPlayback()
        {
            CancelReturnToIdle();
            CancelHoldPose();
            CancelMixerFade();
            if (playbackMode == AvatarPlaybackMode.AnimatorController && animator != null)
            {
                animator.Play(AvatarEmotions.Idle, 0, 0f);
            }
            else
            {
                DestroyPlayableGraph();
            }

            currentEmotion = string.Empty;
        }

        private void PlayEmotion(string emotionTag, bool restartIfSame)
        {
            if (!isInitialized)
            {
                Debug.LogWarning("[AvatarController] Avatar animation is not initialized yet.");
                return;
            }

            if (clipSet == null)
            {
                Debug.LogWarning("[AvatarController] AvatarClipSet is not assigned. Please assign it in the Inspector.");
                return;
            }

            string normalizedEmotion = NormalizeEmotion(emotionTag);
            AnimationClip clip = clipSet.GetClip(normalizedEmotion);
            if (clip == null)
            {
                Debug.LogWarning($"[AvatarController] No clip mapped for emotion: {normalizedEmotion}. Check AvatarClipSet asset.");
                return;
            }

            if (!clip.humanMotion && animator != null && animator.avatar != null)
            {
                Debug.LogWarning(
                    $"[AvatarController] Clip '{clip.name}' is NOT humanoid — it will not retarget to VRM. " +
                    "Run MathMentor/Fix Mixamo Clips (Humanoid) in Unity.");
            }

            CancelReturnToIdle();

            if (!restartIfSame && IsSameEmotionPlaying(normalizedEmotion))
            {
                Debug.Log($"[AvatarController] Emotion '{normalizedEmotion}' already playing, skipping restart.");
                return;
            }

            Debug.Log($"[AvatarController] Playing emotion: {normalizedEmotion} (clip: {clip.name}, duration: {clip.length:F2}s, mode: {playbackMode})");
            currentEmotion = normalizedEmotion;

            if (playbackMode == AvatarPlaybackMode.AnimatorController)
            {
                PlayViaAnimatorController(normalizedEmotion);
            }
            else
            {
                PlayClip(clip);
            }

            if (autoReturnToIdle && !IsLoopEmotion(normalizedEmotion))
            {
                float delay = clip.length > CrossFadeDuration
                    ? clip.length - CrossFadeDuration
                    : clip.length;
                returnToIdleCoroutine = StartCoroutine(ReturnToIdleAfterDelay(delay));
            }
        }

        private bool IsSameEmotionPlaying(string normalizedEmotion)
        {
            if (normalizedEmotion != currentEmotion)
            {
                return false;
            }

            if (playbackMode == AvatarPlaybackMode.AnimatorController)
            {
                return animator != null && animator.enabled;
            }

            return graphInitialized
                && playableGraph.IsValid()
                && playableGraph.IsPlaying();
        }

        private IEnumerator InitializeAvatarRoutine()
        {
            EnsureAnimatorReference();

            if (animator == null)
            {
                Debug.LogError("[AvatarController] Assign SampleModel Animator in the Inspector, or place the model under Avatar.");
                yield break;
            }

            if (!animator.gameObject.activeInHierarchy)
            {
                animator.gameObject.SetActive(true);
            }

            if (!animator.enabled)
            {
                animator.enabled = true;
            }

            DisableVrmRuntimeOverride();
            PrepareAnimator();
            TutorEyeMaterialFix.Apply(transform);

            yield return null;

            isInitialized = true;
            EnterIdle();

            yield return null;
            CaptureHipsAnchor();
        }

        private void EnsureAnimatorReference()
        {
            if (animator != null)
            {
                return;
            }

            Animator[] animators = GetComponentsInChildren<Animator>(true);
            for (int i = 0; i < animators.Length; i++)
            {
                if (animators[i].avatar != null)
                {
                    animator = animators[i];
                    return;
                }
            }

            if (animators.Length > 0)
            {
                animator = animators[0];
                return;
            }

            if (avatarModelPrefab == null)
            {
                return;
            }

            GameObject instance = Instantiate(avatarModelPrefab, transform);
            instance.transform.localPosition = Vector3.zero;
            instance.transform.localRotation = Quaternion.identity;
            instance.transform.localScale = Vector3.one;
            animator = instance.GetComponentInChildren<Animator>(true);
        }

        private void DisableVrmRuntimeOverride()
        {
            Vrm10Instance[] instances = GetComponentsInChildren<Vrm10Instance>(true);
            for (int i = 0; i < instances.Length; i++)
            {
                if (instances[i] != null)
                {
                    instances[i].UpdateType = Vrm10Instance.UpdateTypes.None;
                }
            }
        }

        private void PrepareAnimator()
        {
            hasPlayedAnimatorState = false;
            if (playbackMode == AvatarPlaybackMode.AnimatorController)
            {
                DestroyPlayableGraph();
                if (animatorController == null)
                {
                    animatorController = Resources.Load<RuntimeAnimatorController>("AvatarAnimator");
                }

                animator.runtimeAnimatorController = animatorController;
            }
            else
            {
                animator.runtimeAnimatorController = null;
            }

            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.updateMode = AnimatorUpdateMode.Normal;
            animator.speed = 1f;
        }

        private void PlayViaAnimatorController(string normalizedEmotion)
        {
            if (animator == null || animator.runtimeAnimatorController == null)
            {
                Debug.LogWarning("[AvatarController] AnimatorController mode requires AvatarAnimator in Resources.");
                return;
            }

            DestroyPlayableGraph();
            if (!hasPlayedAnimatorState)
            {
                animator.Play(normalizedEmotion, 0, 0f);
                animator.Update(0f);
                hasPlayedAnimatorState = true;
                return;
            }

            animator.CrossFadeInFixedTime(normalizedEmotion, CrossFadeDuration, 0, 0f);
        }

        private void CaptureHipsAnchor()
        {
            Transform hips = animator.GetBoneTransform(HumanBodyBones.Hips);
            if (hips == null)
            {
                return;
            }

            lockedHipsLocalPosition = hips.localPosition;
            hasLockedHips = true;
        }

        // Mixamo 클립의 Hips 이동만 막고, 씬에 배치한 위치는 건드리지 않는다.
        private void PinHipsToPlace()
        {
            if (!pinHips || !hasLockedHips || animator == null)
            {
                return;
            }

            Transform hips = animator.GetBoneTransform(HumanBodyBones.Hips);
            if (hips == null)
            {
                return;
            }

            hips.localPosition = lockedHipsLocalPosition;
        }

        private void PlayClip(AnimationClip clip)
        {
            if (animator == null)
            {
                return;
            }

            EnsurePlayableGraph();
            CancelHoldPose();
            CancelMixerFade();

            bool hasCurrent = mixerPlayable.IsValid()
                && mixerPlayable.GetInput(currentMixerSlot).IsValid()
                && mixerPlayable.GetInputWeight(currentMixerSlot) > 0.001f;
            int nextSlot = hasCurrent ? 1 - currentMixerSlot : currentMixerSlot;

            DisconnectMixerSlot(nextSlot);

            clipPlayable = AnimationClipPlayable.Create(playableGraph, clip);
            clipPlayable.SetApplyFootIK(true);
            clipPlayable.SetTime(0);
            clipPlayable.SetSpeed(1f);
            playableGraph.Connect(clipPlayable, 0, mixerPlayable, nextSlot);

            if (hasCurrent)
            {
                mixerPlayable.SetInputWeight(currentMixerSlot, 1f);
                mixerPlayable.SetInputWeight(nextSlot, 0f);
                mixerFadeCoroutine = StartCoroutine(FadeMixerWeights(currentMixerSlot, nextSlot, CrossFadeDuration));
            }
            else
            {
                mixerPlayable.SetInputWeight(nextSlot, 1f);
                mixerPlayable.SetInputWeight(1 - nextSlot, 0f);
            }

            currentMixerSlot = nextSlot;

            if (!clip.isLooping && !autoReturnToIdle)
            {
                holdPoseCoroutine = StartCoroutine(HoldPlayablePoseAtEnd(clip.length));
            }
        }

        private void EnsurePlayableGraph()
        {
            if (graphInitialized && playableGraph.IsValid() && mixerPlayable.IsValid())
            {
                return;
            }

            DestroyPlayableGraph();

            playableGraph = PlayableGraph.Create("AvatarPlayableGraph");
            playableGraph.SetTimeUpdateMode(DirectorUpdateMode.GameTime);
            mixerPlayable = AnimationMixerPlayable.Create(playableGraph, MixerSlots);
            playableOutput = AnimationPlayableOutput.Create(playableGraph, "AvatarAnimation", animator);
            playableOutput.SetSourcePlayable(mixerPlayable);
            currentMixerSlot = 0;
            graphInitialized = true;
            playableGraph.Play();
        }

        private IEnumerator FadeMixerWeights(int fromSlot, int toSlot, float durationSeconds)
        {
            if (durationSeconds <= 0f)
            {
                ApplyMixerWeights(fromSlot, toSlot, 1f);
                DisconnectMixerSlot(fromSlot);
                mixerFadeCoroutine = null;
                yield break;
            }

            float elapsed = 0f;
            while (elapsed < durationSeconds)
            {
                elapsed += Time.deltaTime;
                float weight = Mathf.Clamp01(elapsed / durationSeconds);
                if (!mixerPlayable.IsValid())
                {
                    mixerFadeCoroutine = null;
                    yield break;
                }

                ApplyMixerWeights(fromSlot, toSlot, weight);
                yield return null;
            }

            if (mixerPlayable.IsValid())
            {
                ApplyMixerWeights(fromSlot, toSlot, 1f);
                DisconnectMixerSlot(fromSlot);
            }

            mixerFadeCoroutine = null;
        }

        private void ApplyMixerWeights(int fromSlot, int toSlot, float toWeight)
        {
            mixerPlayable.SetInputWeight(toSlot, toWeight);
            mixerPlayable.SetInputWeight(fromSlot, 1f - toWeight);
        }

        private void DisconnectMixerSlot(int slot)
        {
            if (!mixerPlayable.IsValid())
            {
                return;
            }

            Playable input = mixerPlayable.GetInput(slot);
            if (!input.IsValid())
            {
                return;
            }

            playableGraph.Disconnect(mixerPlayable, slot);
            input.Destroy();
        }

        private IEnumerator HoldPlayablePoseAtEnd(float durationSeconds)
        {
            if (durationSeconds <= 0f)
            {
                durationSeconds = 0.1f;
            }

            yield return new WaitForSeconds(durationSeconds);

            if (clipPlayable.IsValid())
            {
                clipPlayable.SetTime(durationSeconds - 0.001f);
                clipPlayable.SetSpeed(0);
            }

            holdPoseCoroutine = null;
        }

        private void CancelHoldPose()
        {
            if (holdPoseCoroutine == null)
            {
                return;
            }

            StopCoroutine(holdPoseCoroutine);
            holdPoseCoroutine = null;
        }

        private void CancelMixerFade()
        {
            if (mixerFadeCoroutine == null)
            {
                return;
            }

            StopCoroutine(mixerFadeCoroutine);
            mixerFadeCoroutine = null;
        }

        private void DestroyPlayableGraph()
        {
            CancelHoldPose();
            CancelMixerFade();
            if (graphInitialized && playableGraph.IsValid())
            {
                playableGraph.Destroy();
            }

            graphInitialized = false;
            currentMixerSlot = 0;
        }

        private static string NormalizeEmotion(string emotionTag)
        {
            if (string.IsNullOrWhiteSpace(emotionTag))
            {
                return AvatarEmotions.Idle;
            }

            return emotionTag.Trim().ToLowerInvariant();
        }

        private static bool IsLoopEmotion(string emotionTag)
        {
            return emotionTag == AvatarEmotions.Idle;
        }

        private IEnumerator ReturnToIdleAfterDelay(float delaySeconds)
        {
            if (delaySeconds <= 0f)
            {
                delaySeconds = 0.1f;
            }

            yield return new WaitForSeconds(delaySeconds);

            if (currentEmotion != AvatarEmotions.Idle)
            {
                EnterIdle();
            }

            returnToIdleCoroutine = null;
        }

        private void CancelReturnToIdle()
        {
            if (returnToIdleCoroutine == null)
            {
                return;
            }

            StopCoroutine(returnToIdleCoroutine);
            returnToIdleCoroutine = null;
        }
    }

    public static class AvatarEmotions
    {
        public const string Idle = "idle";
        public const string Thinking = "thinking";
        public const string Teaching = "teaching";
        public const string Happy = "happy";
        public const string Concerned = "concerned";
        public const string Angry = "angry";
    }
}
