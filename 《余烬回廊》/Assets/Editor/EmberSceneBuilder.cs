using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace EmberCorridor.EditorTools
{
    /// <summary>
    /// 一键生成主场景（菜单栏：余烬回廊 → 重新生成主场景）。
    ///
    /// 这是真正的 2D 工程：场景里只需要三样东西——
    ///   1. 正交 Main Camera（挂 CameraFollow）
    ///   2. GameManager（LevelManager 与 SpellWorld 会在运行时自动挂上）
    ///   3. HUD（IMGUI）
    /// 关卡地形、玩家、敌人、掉落物、法术效果全部由 LevelManager 在运行时按 LevelDatabase 生成，
    /// 不依赖任何预制体或美术资源，所以场景文件极小，也不会因为丢失引用而坏掉。
    /// </summary>
    public static class EmberSceneBuilder
    {
        private const string RootFolder = "Assets/EmberCorridor";
        private const string SceneFolder = RootFolder + "/Scenes";
        public const string ScenePath = SceneFolder + "/Main.unity";

        [MenuItem("余烬回廊/重新生成主场景")]
        public static void BuildScene()
        {
            // 强制 2D 行为模式（新建对象默认按 2D 处理）
            EditorSettings.defaultBehaviorMode = EditorBehaviorMode.Mode2D;

            EnsureFolder("Assets", "EmberCorridor");
            EnsureFolder(RootFolder, "Scenes");

            // 清掉模板自带的 SampleScene，避免主场景混淆
            if (AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/Scenes/SampleScene.unity") != null)
            {
                AssetDatabase.DeleteAsset("Assets/Scenes/SampleScene.unity");
                if (AssetDatabase.IsValidFolder("Assets/Scenes")) AssetDatabase.DeleteAsset("Assets/Scenes");
            }

            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // ---------- 1. 摄像机（正交，2D） ----------
            GameObject camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            camGo.transform.position = new Vector3(0f, 2.2f, -10f);

            Camera cam = camGo.AddComponent<Camera>();
            cam.orthographic = true;
            cam.orthographicSize = 6.2f;      // 垂直可视范围 12.4 unit
            cam.backgroundColor = new Color(0.05f, 0.06f, 0.09f, 1f);
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 100f;
            camGo.AddComponent<AudioListener>();
            camGo.AddComponent<CameraFollow>();

            // ---------- 2. GameManager（自动补 LevelManager / SpellWorld） ----------
            GameObject gmGo = new GameObject("GameManager");
            gmGo.AddComponent<GameManager>();

            // ---------- 3. HUD ----------
            GameObject hudGo = new GameObject("HUD");
            hudGo.AddComponent<Hud>();

            // ---------- 4. 保存场景并加入 Build Settings ----------
            bool saved = EditorSceneManager.SaveScene(scene, ScenePath);
            if (!saved)
            {
                if (!Application.isBatchMode)
                    EditorUtility.DisplayDialog("余烬回廊", "场景保存失败，请检查 Assets 目录权限。", "好");
                else
                    Debug.LogError("[EmberSceneBuilder] 场景保存失败：" + ScenePath);
                return;
            }

            EditorBuildSettings.scenes = new EditorBuildSettingsScene[]
            {
                new EditorBuildSettingsScene(ScenePath, true)
            };
            AssetDatabase.SaveAssets();
            Selection.activeGameObject = gmGo;

            if (Application.isBatchMode)
            {
                Debug.Log("[EmberSceneBuilder] 2D 主场景已生成：" + ScenePath);
                return;
            }

            EditorUtility.DisplayDialog(
                "余烬回廊",
                "2D 主场景已生成：\n" + ScenePath +
                "\n\n点 Play 进入回廊营地，选关后即可试玩。\n" +
                "  A/D 移动 · 空格 跳跃 · 右键 冲刺\n" +
                "  左键 攻击 · 1-4 选枪 · Q 轮换法术 · R 装填",
                "好");
        }

        private static void EnsureFolder(string parent, string name)
        {
            string path = parent + "/" + name;
            if (!AssetDatabase.IsValidFolder(path)) AssetDatabase.CreateFolder(parent, name);
        }
    }
}
