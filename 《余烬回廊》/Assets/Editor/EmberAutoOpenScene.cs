using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace EmberCorridor.EditorTools
{
    /// <summary>
    /// 打开工程时如果当前是空的未命名场景，自动打开 Main.unity，省去手动找场景的步骤。
    /// </summary>
    [InitializeOnLoad]
    public static class EmberAutoOpenScene
    {
        static EmberAutoOpenScene()
        {
            EditorApplication.delayCall += TryOpenMainScene;
        }

        private static void TryOpenMainScene()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            Scene active = SceneManager.GetActiveScene();
            if (!string.IsNullOrEmpty(active.path)) return;
            if (!File.Exists(EmberSceneBuilder.ScenePath)) return;
            EditorSceneManager.OpenScene(EmberSceneBuilder.ScenePath, OpenSceneMode.Single);
        }
    }
}
