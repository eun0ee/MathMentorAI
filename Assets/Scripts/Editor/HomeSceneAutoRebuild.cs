#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace MathMentor.Tools
{
    // 스크립트 리컴파일 후 HomeScene에 LoginCanvas가 없으면 한 번 자동 빌드한다.
    [InitializeOnLoad]
    internal static class HomeSceneAutoRebuild
    {
        private const string HomeScenePath = "Assets/Scenes/HomeScene.unity";
        private const string PrefKey = "MathMentor.HomeScene.AutoRebuildPending";

        static HomeSceneAutoRebuild()
        {
            EditorApplication.delayCall += TryRebuildOnce;
        }

        private static void TryRebuildOnce()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return;
            }

            // 메뉴/코드가 플래그를 세우거나, 씬에 캔버스가 없을 때만.
            bool pending = EditorPrefs.GetBool(PrefKey, true);
            if (!pending)
            {
                return;
            }

            if (!System.IO.File.Exists(HomeScenePath))
            {
                return;
            }

            var active = EditorSceneManager.GetActiveScene();
            if (active.path != HomeScenePath)
            {
                // 다른 씬을 덮지 않는다. 사용자가 Home을 열었을 때만.
                return;
            }

            var controller = Object.FindFirstObjectByType<MathMentor.UI.HomeScreenController>();
            if (controller == null)
            {
                return;
            }

            if (controller.transform.Find("LoginCanvas") != null)
            {
                EditorPrefs.SetBool(PrefKey, false);
                return;
            }

            MainSceneBuilder.RebuildHomeUiIntoScene();
            EditorPrefs.SetBool(PrefKey, false);
            Debug.Log("[HomeSceneAutoRebuild] LoginCanvas was missing - rebuilt into open HomeScene.");
        }

        [MenuItem("MathMentor/Mark Home UI Needs Rebuild")]
        private static void MarkNeedsRebuild()
        {
            EditorPrefs.SetBool(PrefKey, true);
            Debug.Log("[HomeSceneAutoRebuild] Next open of HomeScene will rebuild LoginCanvas if missing.");
        }
    }
}
#endif

