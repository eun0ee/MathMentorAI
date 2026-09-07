using System.Diagnostics;
using UnityEditor;
using UnityEngine;

namespace MathMentor.Tools
{
    public static class TutorVrmTexturePatcher
    {
        private const string SourceVrm = "Assets/Models/mdl_avatar_tutor_v004.vrm";
        private const string TexDir = "Assets/Models/1_tex";
        private const string BakedVrm = "Assets/Models/mdl_avatar_tutor_v005.vrm";
        private const string WebVrm = "docs/AI Virtual Math Tutor UI/public/models/math_tutor_fix.vrm";
        private const string ProductVrm = "Assets/Models/math_tutor_fix.vrm";
        private const string SceneGuidSlotVrm = "Assets/Models/mdl_avatar_tutor_v006.vrm";

        [MenuItem("MathMentor/Patch Tutor VRM Textures (v004 + 1_tex → v005)")]
        public static void PatchFromMenu()
        {
            string root = Application.dataPath.Replace("/Assets", "").Replace("\\Assets", "");
            string script = $"{root}/docs/scripts/patch_vrm_textures.py";
            var psi = new ProcessStartInfo
            {
                FileName = "python",
                Arguments = $"\"{script}\" \"{SourceVrm}\" \"{TexDir}\" \"{BakedVrm}\"",
                WorkingDirectory = root,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };

            using Process proc = Process.Start(psi);
            string stdout = proc.StandardOutput.ReadToEnd();
            string stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit();
            if (proc.ExitCode != 0)
            {
                UnityEngine.Debug.LogError($"[TutorVrmTexturePatcher] failed exit={proc.ExitCode}\n{stderr}\n{stdout}");
                return;
            }

            UnityEngine.Debug.Log($"[TutorVrmTexturePatcher] {stdout.Trim()}");
            AssetDatabase.ImportAsset(BakedVrm, ImportAssetOptions.ForceUpdate);
            System.IO.File.Copy(
                System.IO.Path.Combine(root, BakedVrm.Replace('/', System.IO.Path.DirectorySeparatorChar)),
                System.IO.Path.Combine(root, WebVrm.Replace('/', System.IO.Path.DirectorySeparatorChar)),
                true);
            System.IO.File.Copy(
                System.IO.Path.Combine(root, BakedVrm.Replace('/', System.IO.Path.DirectorySeparatorChar)),
                System.IO.Path.Combine(root, ProductVrm.Replace('/', System.IO.Path.DirectorySeparatorChar)),
                true);
            System.IO.File.Copy(
                System.IO.Path.Combine(root, BakedVrm.Replace('/', System.IO.Path.DirectorySeparatorChar)),
                System.IO.Path.Combine(root, SceneGuidSlotVrm.Replace('/', System.IO.Path.DirectorySeparatorChar)),
                true);
            AssetDatabase.ImportAsset(ProductVrm, ImportAssetOptions.ForceUpdate);
            AssetDatabase.ImportAsset(SceneGuidSlotVrm, ImportAssetOptions.ForceUpdate);
            UnityEngine.Debug.Log("[TutorVrmTexturePatcher] Synced bake → math_tutor_fix + v006 scene slot + web.");
        }

        [MenuItem("MathMentor/Fix Tutor Eye Materials In Scene")]
        public static void FixEyeMaterialsInScene()
        {
            int total = 0;
            foreach (MathMentor.Avatar.AvatarController controller in Object.FindObjectsByType<MathMentor.Avatar.AvatarController>(FindObjectsSortMode.None))
            {
                total += MathMentor.Avatar.TutorEyeMaterialFix.Apply(controller.transform);
            }

            UnityEngine.Debug.Log($"[TutorVrmTexturePatcher] Updated {total} eye material(s). Play to verify pupil/face textures.");
        }
    }
}
