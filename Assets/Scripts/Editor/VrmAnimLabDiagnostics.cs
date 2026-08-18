using MathMentor.Avatar;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace MathMentor.Tools
{
    public static class VrmAnimLabDiagnostics
    {
        private const string ScenePath = "Assets/Scenes/VrmAnimLabScene.unity";
        private const string ClipSetPath = "Assets/Models/AvatarClipSet.asset";

        [MenuItem("MathMentor/Diagnostics/Run VRM Anim Lab Compare")]
        public static void RunCompareMenu()
        {
            VrmAnimLabDiagnostics.RunCompareAllClips();
        }

        public static void RunCompareAllClips()
        {
            if (!System.IO.File.Exists(ScenePath))
            {
                MainSceneBuilder.SetupVrmAnimLabScene();
            }

            EditorSceneManager.OpenScene(ScenePath);
            AvatarClipSet clipSet = AssetDatabase.LoadAssetAtPath<AvatarClipSet>(ClipSetPath);
            if (clipSet == null)
            {
                Debug.LogError("[VrmAnimLabDiagnostics] AvatarClipSet missing.");
                return;
            }

            AnimationClip[] clips =
            {
                clipSet.Idle,
                clipSet.Thinking,
                clipSet.Teaching,
                clipSet.Happy,
                clipSet.Concerned,
                clipSet.Angry,
            };

            string[] names = { "idle", "thinking", "teaching", "happy", "concerned", "angry" };

            for (int i = 0; i < clips.Length; i++)
            {
                AnimationClip clip = clips[i];
                if (clip == null)
                {
                    Debug.LogWarning($"[VrmAnimLabDiagnostics] clip missing: {names[i]}");
                    continue;
                }

                Debug.Log(
                    $"[VrmAnimLabDiagnostics] {names[i]} clip={clip.name} humanMotion={clip.humanMotion} len={clip.length:F2}s loop={clip.isLooping}");
            }

            RunCompare();
        }

        public static void RunCompare()
        {
            if (!System.IO.File.Exists(ScenePath))
            {
                MainSceneBuilder.SetupVrmAnimLabScene();
            }

            EditorSceneManager.OpenScene(ScenePath);
            AvatarClipSet clipSet = AssetDatabase.LoadAssetAtPath<AvatarClipSet>(ClipSetPath);
            AnimationClip teachingClip = clipSet != null ? clipSet.Teaching : null;
            if (teachingClip == null)
            {
                Debug.LogError("[VrmAnimLabDiagnostics] Teaching clip missing from AvatarClipSet.");
                return;
            }

            AvatarController[] avatars = Object.FindObjectsByType<AvatarController>(
                FindObjectsInactive.Include,
                FindObjectsSortMode.None);

            if (avatars.Length == 0)
            {
                Debug.LogError("[VrmAnimLabDiagnostics] No AvatarController in scene.");
                return;
            }

            Debug.Log($"[VrmAnimLabDiagnostics] Comparing {avatars.Length} avatar(s) with clip '{teachingClip.name}'.");

            AnimationMode.StartAnimationMode();
            try
            {
                for (int i = 0; i < avatars.Length; i++)
                {
                    SampleAvatar(avatars[i], teachingClip, sampleTime: 0f);
                    SampleAvatar(avatars[i], teachingClip, sampleTime: 0.5f);
                }
            }
            finally
            {
                AnimationMode.StopAnimationMode();
            }

            Debug.Log("[VrmAnimLabDiagnostics] Done. legDelta ~0 means legs are not moving for that clip/sample.");
        }

        private static void SampleAvatar(AvatarController avatar, AnimationClip clip, float sampleTime)
        {
            Animator animator = avatar.GetComponentInChildren<Animator>(true);
            if (animator == null)
            {
                Debug.LogWarning($"[VrmAnimLabDiagnostics] {avatar.name}: no Animator.");
                return;
            }

            GameObject sampleRoot = animator.gameObject;
            AnimationMode.BeginSampling();
            AnimationMode.SampleAnimationClip(sampleRoot, clip, sampleTime);
            AnimationMode.EndSampling();

            Transform leftUpperLeg = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
            Transform rightUpperLeg = animator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
            Transform leftLowerLeg = animator.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
            Transform hips = animator.GetBoneTransform(HumanBodyBones.Hips);

            Vector3 leftUpper = leftUpperLeg != null ? leftUpperLeg.localRotation.eulerAngles : Vector3.zero;
            Vector3 rightUpper = rightUpperLeg != null ? rightUpperLeg.localRotation.eulerAngles : Vector3.zero;
            Vector3 leftLower = leftLowerLeg != null ? leftLowerLeg.localRotation.eulerAngles : Vector3.zero;
            Vector3 hipsPos = hips != null ? hips.localPosition : Vector3.zero;

            Debug.Log(
                $"[VrmAnimLabDiagnostics] {avatar.name} t={sampleTime:F2}s " +
                $"LUpperLeg={FormatVec(leftUpper)} RUpperLeg={FormatVec(rightUpper)} " +
                $"LLowerLeg={FormatVec(leftLower)} HipsLocal={FormatVec(hipsPos)} " +
                $"avatar={(animator.avatar != null ? animator.avatar.name : "null")}");
        }

        private static string FormatVec(Vector3 v)
        {
            return $"({v.x:F1},{v.y:F1},{v.z:F1})";
        }
    }
}
