using UnityEditor;
using UnityEditor.SceneManagement;

namespace MathMentor.Tools
{
    /// <summary>CLI: Unity -executeMethod MathMentor.Tools.LiveRegressionLauncher.EnterMainScenePlay</summary>
    public static class LiveRegressionLauncher
    {
        public static void EnterMainScenePlay()
        {
            EditorSceneManager.OpenScene("Assets/Scenes/MainScene.unity");
            EditorApplication.isPlaying = true;
        }
    }
}
