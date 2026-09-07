using System.Text.RegularExpressions;
using UnityEngine;

namespace MathMentor.Avatar
{
    /// <summary>
    /// Runtime fix for tutor eye materials: matte eyes (Metallic 0 / Smoothness 0) after VRM import.
    /// </summary>
    public static class TutorEyeMaterialFix
    {
        private static readonly Regex EyeMaterialName = new Regex(
            @"eye|iris|pupil|sclera|eyeball",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static int Apply(Transform root)
        {
            if (root == null)
            {
                return 0;
            }

            int count = 0;
            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
            for (int r = 0; r < renderers.Length; r++)
            {
                Renderer renderer = renderers[r];
                if (renderer == null)
                {
                    continue;
                }

                Material[] mats = renderer.materials;
                bool changed = false;
                for (int i = 0; i < mats.Length; i++)
                {
                    Material mat = mats[i];
                    if (mat == null || !EyeMaterialName.IsMatch(mat.name))
                    {
                        continue;
                    }

                    if (mat.HasProperty("_Metallic"))
                    {
                        mat.SetFloat("_Metallic", 0f);
                    }

                    if (mat.HasProperty("_Smoothness"))
                    {
                        mat.SetFloat("_Smoothness", 0f);
                    }

                    if (mat.HasProperty("_Glossiness"))
                    {
                        mat.SetFloat("_Glossiness", 0f);
                    }

                    if (mat.HasProperty("_Roughness"))
                    {
                        mat.SetFloat("_Roughness", 1f);
                    }

                    changed = true;
                    count++;
                }

                if (changed)
                {
                    renderer.materials = mats;
                }
            }

            return count;
        }
    }
}
