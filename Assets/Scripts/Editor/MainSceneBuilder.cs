using MathMentor.Avatar;
using MathMentor.AI;
using MathMentor.Audio;
using MathMentor.Camera;
using MathMentor.Managers;
using MathMentor.PromptLab;
using MathMentor.UI;
using MathMentor.Vision;
using TMPro;
using UniVRM10;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

namespace MathMentor.Tools
{
    public static class MainSceneBuilder
    {
        private const string ScenePath = "Assets/Scenes/MainScene.unity";
        private const string HomeScenePath = "Assets/Scenes/HomeScene.unity";
        private const string TtsCompareScenePath = "Assets/Scenes/TtsCompareScene.unity";
        private const string PromptLabScenePath = "Assets/Scenes/PromptLabScene.unity";
        private const string VrmAnimLabScenePath = "Assets/Scenes/VrmAnimLabScene.unity";
        private const string AvatarClipSetPath = "Assets/Models/AvatarClipSet.asset";
        private const string AvatarAnimatorPath = "Assets/Models/AvatarAnimator.controller";
        private const string AvatarAnimatorResourcesPath = "Assets/Resources/AvatarAnimator.controller";
        private const string AvatarModelPath = "Assets/Models/math_tutor_fix.vrm";
        private const string AvatarModelFallbackPath = "Assets/Models/mdl_avatar_tutor_v006.vrm";
        private const string VrmTestModelPath = "Assets/Models/mdl_avatar_tutor_v002.vrm";

        private static GameObject LoadAvatarModelPrefab()
        {
            return AssetDatabase.LoadAssetAtPath<GameObject>(AvatarModelPath)
                ?? AssetDatabase.LoadAssetAtPath<GameObject>(AvatarModelFallbackPath);
        }

        private static TMP_FontAsset GetDefaultFontAsset()
        {
            return AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(AppFonts.CookieRunSdfAssetPath);
        }

        [MenuItem("MathMentor/Apply Claymorphism Style")]
        public static void ApplyClaymorphismStyleMenu()
        {
            UIManager uiManager = Object.FindFirstObjectByType<UIManager>();
            if (uiManager == null)
            {
                Debug.LogWarning("[MainSceneBuilder] UIManager not found. Open MainScene first.");
                return;
            }

            uiManager.EnsureThreeLeftCameraPanels();
            uiManager.ApplyClaymorphismStyle();
            EditorUtility.SetDirty(uiManager);
            EditorSceneManager.MarkSceneDirty(uiManager.gameObject.scene);
            EditorSceneManager.SaveOpenScenes();
            Debug.Log("[MainSceneBuilder] Applied claymorphism style and 3 left camera panels.");
        }

        [MenuItem("MathMentor/Apply Stitch Dashboard UI")]
        public static void ApplyStitchDashboardUi()
        {
            UIManager uiManager = Object.FindFirstObjectByType<UIManager>();
            if (uiManager == null)
            {
                Debug.LogWarning("[MainSceneBuilder] UIManager not found. Open MainScene first.");
                return;
            }

            TMP_FontAsset font = GetDefaultFontAsset();
            SerializedObject serializedObject = new SerializedObject(uiManager);
            serializedObject.FindProperty("defaultFont").objectReferenceValue = font;
            serializedObject.FindProperty("rebuildStitchLayoutOnAwake").boolValue = true;
            serializedObject.FindProperty("ensureThreeLeftPanelsOnAwake").boolValue = false;
            serializedObject.FindProperty("applyClayStyleOnAwake").boolValue = false;
            serializedObject.ApplyModifiedPropertiesWithoutUndo();

            uiManager.BuildStitchDashboard();
            EditorUtility.SetDirty(uiManager);
            EditorSceneManager.MarkSceneDirty(uiManager.gameObject.scene);
            EditorSceneManager.SaveOpenScenes();

            Debug.Log("[MainSceneBuilder] Applied Figma StudyScreen UI. Play will rebuild cleanly.");
        }

        [MenuItem("MathMentor/Setup Main Scene")]
        public static void SetupMainScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

            var eventSystem = Object.FindFirstObjectByType<EventSystem>();
            if (eventSystem == null)
            {
                var eventSystemObject = new GameObject("EventSystem");
                eventSystemObject.AddComponent<EventSystem>();
                eventSystemObject.AddComponent<InputSystemUIInputModule>();
            }

            var canvasObject = CreateCanvas();
            var uiManager = canvasObject.AddComponent<UIManager>();

            var liveCameraView = CreateRawImage("LiveCameraView", canvasObject.transform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(220, 0), new Vector2(400, 300));
            var capturedImageView = CreateRawImage("CapturedImageView", canvasObject.transform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(220, -320), new Vector2(400, 220));

            var statusText = CreateText("StatusText", canvasObject.transform, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0, -30), new Vector2(760, 40), 18, FontStyles.Normal);
            statusText.alignment = TextAlignmentOptions.Center;

            var outputText = CreateText("OutputText", canvasObject.transform, new Vector2(0.55f, 0.5f), new Vector2(0.55f, 0.5f), new Vector2(0, 40), new Vector2(760, 320), 20, FontStyles.Normal);
            outputText.alignment = TextAlignmentOptions.TopLeft;

            var inputField = CreateInputField(canvasObject.transform);
            var sendButton = CreateButton("SendButton", canvasObject.transform, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(200, 40), new Vector2(160, 44), "Send");
            var captureButton = CreateButton("CaptureButton", canvasObject.transform, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(-200, 40), new Vector2(160, 44), "Capture");

            WireUiManager(uiManager, liveCameraView, capturedImageView, inputField, sendButton, captureButton, outputText, statusText);

            var appSystems = new GameObject("AppSystems");
            var geminiManager = appSystems.AddComponent<GeminiManager>();
            var openAiTutorClient = appSystems.AddComponent<OpenAiTutorClient>();
            var cameraManager = appSystems.AddComponent<CameraManager>();
            var dualCameraManager = appSystems.AddComponent<DualCameraManager>();
            var faceSignalAnalyzer = appSystems.AddComponent<FaceSignalAnalyzer>();
            var geminiTts = appSystems.AddComponent<GeminiTTSManager>();
            var cloudTts = appSystems.AddComponent<GoogleCloudTtsManager>();
            var audioOutputController = appSystems.AddComponent<AudioOutputController>();
            var conversationManager = appSystems.AddComponent<ConversationManager>();

            WireAudioOutput(audioOutputController, cloudTts, geminiTts);
            WireFaceSignalAnalyzer(faceSignalAnalyzer, dualCameraManager);

            // P4: product VRM is web (@pixiv/three-vrm). Do not spawn scene Avatar.
            WireConversationManager(
                conversationManager,
                geminiManager,
                openAiTutorClient,
                dualCameraManager,
                cameraManager,
                uiManager,
                null,
                audioOutputController,
                faceSignalAnalyzer);

            EditorSceneManager.SaveScene(scene, ScenePath);
            AddSceneToBuildSettings(ScenePath);
            AssetDatabase.Refresh();

            Debug.Log($"[MainSceneBuilder] Created {ScenePath}. Set MainScene as the active development scene.");
        }

        // Gemini TTS와 Google Cloud TTS를 비교하는 PoC 씬을 생성한다.
        // UI는 TtsCompareController가 Play 시 코드로 생성하므로 씬은 최소 구성만 저장한다.
        [MenuItem("MathMentor/Setup TTS Compare Scene")]
        public static void SetupTtsCompareScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

            var root = new GameObject("TtsCompare");

            var geminiObject = new GameObject("GeminiTTS");
            geminiObject.transform.SetParent(root.transform, false);
            var geminiTts = geminiObject.AddComponent<GeminiTTSManager>();

            var cloudObject = new GameObject("CloudTTS");
            cloudObject.transform.SetParent(root.transform, false);
            var cloudTts = cloudObject.AddComponent<GoogleCloudTtsManager>();

            var controller = root.AddComponent<TtsCompareController>();
            var serializedController = new SerializedObject(controller);
            serializedController.FindProperty("geminiTts").objectReferenceValue = geminiTts;
            serializedController.FindProperty("cloudTts").objectReferenceValue = cloudTts;
            serializedController.FindProperty("uiFont").objectReferenceValue = GetDefaultFontAsset();
            serializedController.ApplyModifiedPropertiesWithoutUndo();

            var serializedCloud = new SerializedObject(cloudTts);
            serializedCloud.FindProperty("selectedVoice").enumValueIndex = (int)GoogleCloudTtsManager.CloudTtsVoice.StandardB;
            serializedCloud.ApplyModifiedPropertiesWithoutUndo();

            EditorSceneManager.SaveScene(scene, TtsCompareScenePath);
            AssetDatabase.Refresh();

            Debug.Log($"[MainSceneBuilder] Created {TtsCompareScenePath}. Open that scene and press Play.");
        }

        [MenuItem("MathMentor/Setup Home Scene")]
        public static void SetupHomeScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

            var eventSystem = Object.FindFirstObjectByType<EventSystem>();
            if (eventSystem == null)
            {
                var eventSystemObject = new GameObject("EventSystem");
                eventSystemObject.AddComponent<EventSystem>();
                eventSystemObject.AddComponent<InputSystemUIInputModule>();
            }

            var root = new GameObject("Home");
            var controller = root.AddComponent<HomeScreenController>();

            var serialized = new SerializedObject(controller);
            serialized.FindProperty("uiFont").objectReferenceValue = GetDefaultFontAsset();
            serialized.FindProperty("mainSceneName").stringValue = "MainScene";
            // Hierarchy에 LoginCanvas를 저장하므로 Play 시 재생성하지 않는다.
            serialized.FindProperty("rebuildOnAwake").boolValue = false;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            controller.RebuildUi();
            EditorUtility.SetDirty(controller);
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene, HomeScenePath);
            AddOrPromoteSceneInBuildSettings(HomeScenePath, promoteToFirst: true);
            EnsureSceneEnabledInBuildSettings(ScenePath);
            AssetDatabase.Refresh();

            Selection.activeGameObject = controller.transform.Find("LoginCanvas") != null
                ? controller.transform.Find("LoginCanvas").gameObject
                : root;

            Debug.Log(
                $"[MainSceneBuilder] Created {HomeScenePath} with LoginCanvas in Hierarchy. " +
                "Hierarchy에서 RectTransform 수정 가능. Play →「시작하기」→ MainScene.");
        }

        [MenuItem("MathMentor/Rebuild Home UI Into Scene")]
        public static void RebuildHomeUiIntoScene()
        {
            if (!EnsureHomeSceneOpen())
            {
                return;
            }

            var controller = Object.FindFirstObjectByType<HomeScreenController>();
            if (controller == null)
            {
                var root = new GameObject("Home");
                controller = root.AddComponent<HomeScreenController>();
            }

            var serialized = new SerializedObject(controller);
            if (serialized.FindProperty("uiFont").objectReferenceValue == null)
            {
                serialized.FindProperty("uiFont").objectReferenceValue = GetDefaultFontAsset();
            }

            serialized.FindProperty("mainSceneName").stringValue = "MainScene";
            serialized.FindProperty("rebuildOnAwake").boolValue = false;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            Undo.RegisterFullObjectHierarchyUndo(controller.gameObject, "Rebuild Home UI");
            controller.RebuildUi();
            EditorUtility.SetDirty(controller);
            EditorSceneManager.MarkSceneDirty(controller.gameObject.scene);
            EditorSceneManager.SaveOpenScenes();
            EditorPrefs.SetBool("MathMentor.HomeScene.AutoRebuildPending", false);

            Transform canvas = controller.transform.Find("LoginCanvas");
            Selection.activeGameObject = canvas != null ? canvas.gameObject : controller.gameObject;
            Debug.Log(
                "[MainSceneBuilder] LoginCanvas rebuilt into HomeScene Hierarchy and saved. " +
                "Scene 뷰/Inspector에서 수정한 뒤 Ctrl+S.");
        }

        [MenuItem("MathMentor/Open Home Scene")]
        public static void OpenHomeScene()
        {
            if (!System.IO.File.Exists(HomeScenePath))
            {
                SetupHomeScene();
                return;
            }

            EditorSceneManager.OpenScene(HomeScenePath);
            Debug.Log("[MainSceneBuilder] Opened HomeScene. Use Rebuild Home UI Into Scene if LoginCanvas is missing.");
        }

        private static bool EnsureHomeSceneOpen()
        {
            var active = EditorSceneManager.GetActiveScene();
            if (active.path == HomeScenePath)
            {
                return true;
            }

            if (!System.IO.File.Exists(HomeScenePath))
            {
                SetupHomeScene();
                return true;
            }

            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            {
                return false;
            }

            EditorSceneManager.OpenScene(HomeScenePath);
            return true;
        }

        // 튜터 프롬프트/모델/리즈닝 A/B 테스트 씬.
        // UI는 Hierarchy에 저장되어 RectTransform으로 직접 조정 가능 (메뉴로 생성).
        [MenuItem("MathMentor/Setup Prompt Lab Scene")]
        public static void SetupPromptLabScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

            var root = new GameObject("PromptLab");

            var openAi = root.AddComponent<OpenAiTutorClient>();
            var gemini = root.AddComponent<GeminiManager>();
            var dualCam = root.AddComponent<DualCameraManager>();
            var face = root.AddComponent<FaceSignalAnalyzer>();
            var audioIn = root.AddComponent<AudioInputManager>();
            var controller = root.AddComponent<PromptLabController>();

            WireFaceSignalAnalyzer(face, dualCam);

            var serializedController = new SerializedObject(controller);
            serializedController.FindProperty("openAiTutorClient").objectReferenceValue = openAi;
            serializedController.FindProperty("geminiManager").objectReferenceValue = gemini;
            serializedController.FindProperty("dualCameraManager").objectReferenceValue = dualCam;
            serializedController.FindProperty("faceSignalAnalyzer").objectReferenceValue = face;
            serializedController.FindProperty("audioInputManager").objectReferenceValue = audioIn;
            serializedController.FindProperty("uiFont").objectReferenceValue = GetDefaultFontAsset();
            serializedController.ApplyModifiedPropertiesWithoutUndo();

            controller.RebuildUi();
            EditorUtility.SetDirty(controller);

            EditorSceneManager.SaveScene(scene, PromptLabScenePath);
            AddSceneToBuildSettings(PromptLabScenePath);
            AssetDatabase.Refresh();

            Debug.Log(
                $"[MainSceneBuilder] Created {PromptLabScenePath} with PromptLabCanvas in Hierarchy. " +
                "Adjust RectTransforms in the Editor, or use MathMentor/Rebuild Prompt Lab UI Into Scene.");
        }

        [MenuItem("MathMentor/Rebuild Prompt Lab UI Into Scene")]
        public static void RebuildPromptLabUiIntoScene()
        {
            var controller = Object.FindFirstObjectByType<PromptLabController>();
            if (controller == null)
            {
                EditorUtility.DisplayDialog(
                    "Prompt Lab",
                    "열린 씬에 PromptLabController가 없습니다.\n먼저 Assets/Scenes/PromptLabScene.unity 를 여세요.",
                    "OK");
                return;
            }

            Undo.RegisterFullObjectHierarchyUndo(controller.gameObject, "Rebuild Prompt Lab UI");
            controller.RebuildUi();
            EditorUtility.SetDirty(controller);
            if (controller.gameObject.scene.IsValid())
            {
                EditorSceneManager.MarkSceneDirty(controller.gameObject.scene);
            }

            Selection.activeGameObject = controller.transform.Find("PromptLabCanvas") != null
                ? controller.transform.Find("PromptLabCanvas").gameObject
                : controller.gameObject;
            Debug.Log(
                "[MainSceneBuilder] PromptLabCanvas rebuilt under PromptLab. " +
                "Hierarchy에서 Left/Mid/Right/Bottom RectTransform을 조정한 뒤 씬을 저장하세요.");
        }

        // v002 + v006 나란히 비교 + emotion 버튼 동시 재생.
        [MenuItem("MathMentor/Setup VRM Anim Lab Scene")]
        public static void SetupVrmAnimLabScene()
        {
            CreateOrUpdateAvatarClipSet();
            CreateOrUpdateAvatarAnimator();

            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

            UnityEngine.Camera mainCamera = UnityEngine.Camera.main;
            if (mainCamera != null)
            {
                mainCamera.transform.position = new Vector3(0f, 1.15f, 3.2f);
                mainCamera.transform.rotation = Quaternion.Euler(10f, 180f, 0f);
                mainCamera.backgroundColor = new Color(0.12f, 0.14f, 0.16f, 1f);
            }

            var eventSystem = Object.FindFirstObjectByType<EventSystem>();
            if (eventSystem == null)
            {
                var eventSystemObject = new GameObject("EventSystem");
                eventSystemObject.AddComponent<EventSystem>();
                eventSystemObject.AddComponent<InputSystemUIInputModule>();
            }

            var root = new GameObject("VrmAnimLab");
            var lab = root.AddComponent<VrmAnimLabController>();

            AvatarClipSet clipSet = AssetDatabase.LoadAssetAtPath<AvatarClipSet>(AvatarClipSetPath);
            RuntimeAnimatorController animatorController =
                AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(AvatarAnimatorResourcesPath);

            GameObject vrmTestPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(VrmTestModelPath);
            GameObject samplePrefab = LoadAvatarModelPrefab();

            AvatarController vrmtestController = CreateLabAvatar(
                root.transform,
                "Avatar_v002",
                "mdl_avatar_tutor_v002",
                vrmTestPrefab,
                new Vector3(-1.1f, 0f, 0f),
                clipSet,
                animatorController);

            AvatarController sampleController = CreateLabAvatar(
                root.transform,
                "Avatar_fix",
                "math_tutor_fix",
                samplePrefab,
                new Vector3(1.1f, 0f, 0f),
                clipSet,
                animatorController);

            var labSerialized = new SerializedObject(lab);
            labSerialized.FindProperty("compareAvatars").arraySize = 2;
            labSerialized.FindProperty("compareAvatars").GetArrayElementAtIndex(0).objectReferenceValue = vrmtestController;
            labSerialized.FindProperty("compareAvatars").GetArrayElementAtIndex(1).objectReferenceValue = sampleController;
            labSerialized.FindProperty("clipSet").objectReferenceValue = clipSet;
            labSerialized.FindProperty("uiFont").objectReferenceValue = GetDefaultFontAsset();
            labSerialized.FindProperty("playbackMode").enumValueIndex = (int)AvatarPlaybackMode.AnimatorController;
            labSerialized.FindProperty("rebuildOnAwake").boolValue = false;
            labSerialized.ApplyModifiedPropertiesWithoutUndo();

            lab.RebuildUi();
            EditorUtility.SetDirty(lab);
            EditorUtility.SetDirty(vrmtestController);
            EditorUtility.SetDirty(sampleController);

            EditorSceneManager.SaveScene(scene, VrmAnimLabScenePath);
            AddSceneToBuildSettings(VrmAnimLabScenePath);
            AssetDatabase.Refresh();

            Selection.activeGameObject = root;
            Debug.Log(
                $"[MainSceneBuilder] Created {VrmAnimLabScenePath} with v002 + v006 side-by-side. " +
                "Open that scene and press Play.");
        }

        private static AvatarController CreateLabAvatar(
            Transform parent,
            string objectName,
            string modelName,
            GameObject prefab,
            Vector3 localPosition,
            AvatarClipSet clipSet,
            RuntimeAnimatorController animatorController)
        {
            var avatarObject = new GameObject(objectName);
            avatarObject.transform.SetParent(parent, false);
            avatarObject.transform.localPosition = localPosition;

            var avatarController = avatarObject.AddComponent<AvatarController>();
            Animator sceneAnimator = null;

            if (prefab != null)
            {
                GameObject model = (GameObject)PrefabUtility.InstantiatePrefab(prefab, avatarObject.transform);
                model.name = modelName;
                model.transform.localPosition = Vector3.zero;
                model.transform.localRotation = Quaternion.identity;
                model.transform.localScale = Vector3.one;
                sceneAnimator = model.GetComponentInChildren<Animator>(true);

                Vrm10Instance vrmInstance = model.GetComponentInChildren<Vrm10Instance>(true);
                if (vrmInstance != null)
                {
                    // 외부 Mixamo 클립 재생 시 VRM LateUpdate가 본을 덮어쓰지 않게 기본 OFF.
                    vrmInstance.UpdateType = Vrm10Instance.UpdateTypes.None;
                }
            }
            else
            {
                Debug.LogWarning($"[MainSceneBuilder] Missing prefab for {objectName}.");
            }

            CreateWorldLabel(avatarObject.transform, modelName, new Vector3(0f, 1.85f, 0f));

            var avatarSerialized = new SerializedObject(avatarController);
            avatarSerialized.FindProperty("avatarModelPrefab").objectReferenceValue = prefab;
            avatarSerialized.FindProperty("clipSet").objectReferenceValue = clipSet;
            avatarSerialized.FindProperty("animator").objectReferenceValue = sceneAnimator;
            avatarSerialized.FindProperty("animatorController").objectReferenceValue = animatorController;
            avatarSerialized.FindProperty("playbackMode").enumValueIndex = (int)AvatarPlaybackMode.AnimatorController;
            avatarSerialized.FindProperty("pinHips").boolValue = false;
            avatarSerialized.FindProperty("autoReturnToIdle").boolValue = true;
            avatarSerialized.ApplyModifiedPropertiesWithoutUndo();

            return avatarController;
        }

        private static void CreateWorldLabel(Transform parent, string label, Vector3 localPosition)
        {
            var labelObject = new GameObject("Label");
            labelObject.transform.SetParent(parent, false);
            labelObject.transform.localPosition = localPosition;
            labelObject.transform.localRotation = Quaternion.identity;

            TextMeshPro text = labelObject.AddComponent<TextMeshPro>();
            text.text = label;
            text.fontSize = 4f;
            text.alignment = TextAlignmentOptions.Center;
            text.color = Color.white;

            TMP_FontAsset font = GetDefaultFontAsset();
            if (font != null)
            {
                text.font = font;
            }
        }

        [MenuItem("MathMentor/Rebuild VRM Anim Lab UI Into Scene")]
        public static void RebuildVrmAnimLabUiIntoScene()
        {
            var lab = Object.FindFirstObjectByType<VrmAnimLabController>();
            if (lab == null)
            {
                EditorUtility.DisplayDialog(
                    "VRM Anim Lab",
                    "열린 씬에 VrmAnimLabController가 없습니다.\n먼저 MathMentor/Setup VRM Anim Lab Scene 을 실행하세요.",
                    "OK");
                return;
            }

            CreateOrUpdateAvatarClipSet();
            Undo.RegisterFullObjectHierarchyUndo(lab.gameObject, "Rebuild VRM Anim Lab UI");

            var labSerialized = new SerializedObject(lab);
            if (labSerialized.FindProperty("uiFont").objectReferenceValue == null)
            {
                labSerialized.FindProperty("uiFont").objectReferenceValue = GetDefaultFontAsset();
            }

            labSerialized.FindProperty("clipSet").objectReferenceValue =
                AssetDatabase.LoadAssetAtPath<AvatarClipSet>(AvatarClipSetPath);
            labSerialized.FindProperty("rebuildOnAwake").boolValue = false;
            labSerialized.ApplyModifiedPropertiesWithoutUndo();

            lab.RebuildUi();
            EditorUtility.SetDirty(lab);
            if (lab.gameObject.scene.IsValid())
            {
                EditorSceneManager.MarkSceneDirty(lab.gameObject.scene);
            }

            Selection.activeGameObject = lab.transform.Find("VrmAnimLabCanvas") != null
                ? lab.transform.Find("VrmAnimLabCanvas").gameObject
                : lab.gameObject;
            Debug.Log(
                "[MainSceneBuilder] VrmAnimLabCanvas rebuilt. Hierarchy에서 RectTransform 조정 후 씬 저장.");
        }

        [MenuItem("MathMentor/Open VRM Anim Lab Scene")]
        public static void OpenVrmAnimLabScene()
        {
            if (!System.IO.File.Exists(VrmAnimLabScenePath))
            {
                SetupVrmAnimLabScene();
                return;
            }

            EditorSceneManager.OpenScene(VrmAnimLabScenePath);
            Debug.Log("[MainSceneBuilder] Opened VrmAnimLabScene.");
        }

        [MenuItem("MathMentor/Setup Avatar Clip Set")]
        public static void SetupAvatarClipSet()
        {
            CreateOrUpdateAvatarClipSet();
            Debug.Log($"[MainSceneBuilder] Created/updated {AvatarClipSetPath}");
        }

        [MenuItem("MathMentor/Setup Avatar Animator")]
        public static void SetupAvatarAnimatorMenu()
        {
            CreateOrUpdateAvatarClipSet();
            RuntimeAnimatorController controller = CreateOrUpdateAvatarAnimator();
            Debug.Log($"[MainSceneBuilder] Created/updated avatar animator at {AvatarAnimatorResourcesPath}");
        }

        [MenuItem("MathMentor/Wire Avatar In Current Scene")]
        public static void WireAvatarInCurrentScene()
        {
            CreateOrUpdateAvatarClipSet();
            CreateOrUpdateAvatarAnimator();

            AvatarController avatarController = Object.FindFirstObjectByType<AvatarController>();
            if (avatarController == null)
            {
                Debug.LogWarning("[MainSceneBuilder] AvatarController not found in the current scene.");
                return;
            }

            WireAvatarController(avatarController);
            EditorSceneManager.MarkSceneDirty(avatarController.gameObject.scene);
            Debug.Log("[MainSceneBuilder] Wired AvatarController with math_tutor_fix and AvatarClipSet.");
        }

        [MenuItem("MathMentor/Enable Main Scene Avatar Playback")]
        public static void EnableMainSceneAvatarPlayback()
        {
            var scene = EditorSceneManager.OpenScene(ScenePath);
            CreateOrUpdateAvatarClipSet();
            CreateOrUpdateAvatarAnimator();

            AvatarController avatarController = Object.FindFirstObjectByType<AvatarController>(
                FindObjectsInactive.Include);
            if (avatarController == null)
            {
                EditorUtility.DisplayDialog(
                    "Main Scene Avatar",
                    "MainScene에 AvatarController가 없습니다.",
                    "OK");
                return;
            }

            avatarController.gameObject.SetActive(true);
            WireAvatarController(avatarController);

            ConversationManager[] conversations = Object.FindObjectsByType<ConversationManager>(
                FindObjectsInactive.Include,
                FindObjectsSortMode.None);
            for (int i = 0; i < conversations.Length; i++)
            {
                var so = new SerializedObject(conversations[i]);
                so.FindProperty("avatarController").objectReferenceValue = avatarController;
                so.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(conversations[i]);
            }

            EditorUtility.SetDirty(avatarController);
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            Debug.Log(
                "[MainSceneBuilder] MainScene Avatar ON — AnimatorController Idle, VRM LateUpdate OFF, ConversationManager wired.");
        }

        [MenuItem("MathMentor/Disable Scene VRM For Web Shell (P4)")]
        public static void DisableSceneVrmForWebShell()
        {
            AvatarController[] avatars = Object.FindObjectsByType<AvatarController>(
                FindObjectsInactive.Include,
                FindObjectsSortMode.None);
            for (int i = 0; i < avatars.Length; i++)
            {
                avatars[i].gameObject.SetActive(false);
            }

            ConversationManager[] conversations = Object.FindObjectsByType<ConversationManager>(
                FindObjectsInactive.Include,
                FindObjectsSortMode.None);
            for (int i = 0; i < conversations.Length; i++)
            {
                var so = new SerializedObject(conversations[i]);
                so.FindProperty("avatarController").objectReferenceValue = null;
                so.ApplyModifiedPropertiesWithoutUndo();
            }

            if (avatars.Length > 0 || conversations.Length > 0)
            {
                EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
            }

            Debug.Log(
                $"[MainSceneBuilder] P4: disabled {avatars.Length} scene Avatar(s), " +
                $"cleared avatarController on {conversations.Length} ConversationManager(s). " +
                "Product VRM stays on the web shell.");
        }

        private static GameObject CreateCanvas()
        {
            var canvasObject = new GameObject("Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            var canvas = canvasObject.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;

            var scaler = canvasObject.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);

            return canvasObject;
        }

        private static TextMeshProUGUI CreateText(
            string objectName,
            Transform parent,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 anchoredPosition,
            Vector2 sizeDelta,
            float fontSize,
            FontStyles fontStyle)
        {
            var textObject = new GameObject(objectName, typeof(RectTransform), typeof(TextMeshProUGUI));
            textObject.transform.SetParent(parent, false);

            var rectTransform = textObject.GetComponent<RectTransform>();
            rectTransform.anchorMin = anchorMin;
            rectTransform.anchorMax = anchorMax;
            rectTransform.pivot = new Vector2(0.5f, 0.5f);
            rectTransform.anchoredPosition = anchoredPosition;
            rectTransform.sizeDelta = sizeDelta;

            var text = textObject.GetComponent<TextMeshProUGUI>();
            text.font = GetDefaultFontAsset();
            text.fontSize = fontSize;
            text.fontStyle = fontStyle;
            text.text = objectName;
            text.color = Color.white;
            text.textWrappingMode = TextWrappingModes.Normal;

            return text;
        }

        private static TMP_InputField CreateInputField(Transform parent)
        {
            var inputObject = new GameObject("InputField", typeof(RectTransform), typeof(Image), typeof(TMP_InputField));
            inputObject.transform.SetParent(parent, false);

            var rectTransform = inputObject.GetComponent<RectTransform>();
            rectTransform.anchorMin = new Vector2(0.5f, 0f);
            rectTransform.anchorMax = new Vector2(0.5f, 0f);
            rectTransform.pivot = new Vector2(0.5f, 0f);
            rectTransform.anchoredPosition = new Vector2(0, 100);
            rectTransform.sizeDelta = new Vector2(760, 44);

            var background = inputObject.GetComponent<Image>();
            background.color = new Color(1f, 1f, 1f, 0.12f);

            var textArea = new GameObject("Text Area", typeof(RectTransform));
            textArea.transform.SetParent(inputObject.transform, false);
            var textAreaRect = textArea.GetComponent<RectTransform>();
            textAreaRect.anchorMin = Vector2.zero;
            textAreaRect.anchorMax = Vector2.one;
            textAreaRect.offsetMin = new Vector2(12, 8);
            textAreaRect.offsetMax = new Vector2(-12, -8);

            var placeholder = CreateText("Placeholder", textArea.transform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero, 18, FontStyles.Italic);
            var placeholderRect = placeholder.rectTransform;
            placeholderRect.anchorMin = Vector2.zero;
            placeholderRect.anchorMax = Vector2.one;
            placeholderRect.offsetMin = Vector2.zero;
            placeholderRect.offsetMax = Vector2.zero;
            placeholder.text = "선생님, 이 문제 어떻게 풀어야 해요?";
            placeholder.color = new Color(1f, 1f, 1f, 0.45f);

            var inputText = CreateText("Text", textArea.transform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero, 18, FontStyles.Normal);
            var inputTextRect = inputText.rectTransform;
            inputTextRect.anchorMin = Vector2.zero;
            inputTextRect.anchorMax = Vector2.one;
            inputTextRect.offsetMin = Vector2.zero;
            inputTextRect.offsetMax = Vector2.zero;
            inputText.text = string.Empty;

            var inputField = inputObject.GetComponent<TMP_InputField>();
            inputField.textViewport = textAreaRect;
            inputField.textComponent = inputText;
            inputField.placeholder = placeholder;
            inputField.lineType = TMP_InputField.LineType.SingleLine;
            inputField.fontAsset = GetDefaultFontAsset();

            return inputField;
        }

        private static Button CreateButton(
            string objectName,
            Transform parent,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 anchoredPosition,
            Vector2 sizeDelta,
            string label)
        {
            var buttonObject = new GameObject(objectName, typeof(RectTransform), typeof(Image), typeof(Button));
            buttonObject.transform.SetParent(parent, false);

            var rectTransform = buttonObject.GetComponent<RectTransform>();
            rectTransform.anchorMin = anchorMin;
            rectTransform.anchorMax = anchorMax;
            rectTransform.pivot = new Vector2(0.5f, 0f);
            rectTransform.anchoredPosition = anchoredPosition;
            rectTransform.sizeDelta = sizeDelta;

            var image = buttonObject.GetComponent<Image>();
            image.color = new Color(0.2f, 0.45f, 0.85f, 1f);

            var labelText = CreateText("Label", buttonObject.transform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero, 18, FontStyles.Bold);
            var labelRect = labelText.rectTransform;
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = Vector2.zero;
            labelRect.offsetMax = Vector2.zero;
            labelText.alignment = TextAlignmentOptions.Center;
            labelText.text = label;

            return buttonObject.GetComponent<Button>();
        }

        private static RawImage CreateRawImage(
            string objectName,
            Transform parent,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 anchoredPosition,
            Vector2 sizeDelta)
        {
            var rawImageObject = new GameObject(objectName, typeof(RectTransform), typeof(RawImage));
            rawImageObject.transform.SetParent(parent, false);

            var rectTransform = rawImageObject.GetComponent<RectTransform>();
            rectTransform.anchorMin = anchorMin;
            rectTransform.anchorMax = anchorMax;
            rectTransform.pivot = new Vector2(0.5f, 0.5f);
            rectTransform.anchoredPosition = anchoredPosition;
            rectTransform.sizeDelta = sizeDelta;

            var rawImage = rawImageObject.GetComponent<RawImage>();
            rawImage.color = Color.white;
            return rawImage;
        }

        private static void WireUiManager(
            UIManager uiManager,
            RawImage liveCameraView,
            RawImage capturedImageView,
            TMP_InputField inputField,
            Button sendButton,
            Button captureButton,
            TextMeshProUGUI outputText,
            TextMeshProUGUI statusText)
        {
            var serializedObject = new SerializedObject(uiManager);
            serializedObject.FindProperty("liveCameraView").objectReferenceValue = liveCameraView;
            serializedObject.FindProperty("capturedImageView").objectReferenceValue = capturedImageView;
            serializedObject.FindProperty("defaultFont").objectReferenceValue = GetDefaultFontAsset();
            serializedObject.FindProperty("inputField").objectReferenceValue = inputField;
            serializedObject.FindProperty("sendButton").objectReferenceValue = sendButton;
            serializedObject.FindProperty("captureButton").objectReferenceValue = captureButton;
            serializedObject.FindProperty("outputText").objectReferenceValue = outputText;
            serializedObject.FindProperty("statusText").objectReferenceValue = statusText;
            serializedObject.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void WireConversationManager(
            ConversationManager conversationManager,
            GeminiManager geminiManager,
            OpenAiTutorClient openAiTutorClient,
            DualCameraManager dualCameraManager,
            CameraManager cameraManager,
            UIManager uiManager,
            AvatarController avatarController,
            AudioOutputController audioOutputController,
            FaceSignalAnalyzer faceSignalAnalyzer)
        {
            var serializedObject = new SerializedObject(conversationManager);
            serializedObject.FindProperty("geminiManager").objectReferenceValue = geminiManager;
            serializedObject.FindProperty("openAiTutorClient").objectReferenceValue = openAiTutorClient;
            serializedObject.FindProperty("tutorProvider").enumValueIndex = (int)TutorLlmProvider.OpenAI;
            serializedObject.FindProperty("useGeminiSttWithOpenAi").boolValue = true;
            serializedObject.FindProperty("dualCameraManager").objectReferenceValue = dualCameraManager;
            serializedObject.FindProperty("cameraManager").objectReferenceValue = cameraManager;
            serializedObject.FindProperty("uiManager").objectReferenceValue = uiManager;
            serializedObject.FindProperty("avatarController").objectReferenceValue = avatarController;
            serializedObject.FindProperty("audioOutputController").objectReferenceValue = audioOutputController;
            serializedObject.FindProperty("faceSignalAnalyzer").objectReferenceValue = faceSignalAnalyzer;
            serializedObject.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void WireFaceSignalAnalyzer(
            FaceSignalAnalyzer faceSignalAnalyzer,
            DualCameraManager dualCameraManager)
        {
            var serializedObject = new SerializedObject(faceSignalAnalyzer);
            serializedObject.FindProperty("dualCameraManager").objectReferenceValue = dualCameraManager;
            serializedObject.ApplyModifiedPropertiesWithoutUndo();
        }

        // Cloud TTS를 기본 제공자로 두고 Gemini는 선택 가능하게 연결한다.
        private static void WireAudioOutput(
            AudioOutputController audioOutputController,
            GoogleCloudTtsManager cloudTts,
            GeminiTTSManager geminiTts)
        {
            var serializedObject = new SerializedObject(audioOutputController);
            serializedObject.FindProperty("provider").enumValueIndex =
                (int)AudioOutputController.TtsProvider.GoogleCloud;
            serializedObject.FindProperty("cloudTtsManager").objectReferenceValue = cloudTts;
            serializedObject.FindProperty("ttsManager").objectReferenceValue = geminiTts;
            serializedObject.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void TryWireAvatarClipSet(AvatarController avatarController)
        {
            CreateOrUpdateAvatarClipSet();
            WireAvatarController(avatarController);
        }

        private static void WireAvatarController(AvatarController avatarController)
        {
            AvatarClipSet clipSet = AssetDatabase.LoadAssetAtPath<AvatarClipSet>(AvatarClipSetPath);
            GameObject sampleModelPrefab = LoadAvatarModelPrefab();
            RuntimeAnimatorController animatorController =
                AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(AvatarAnimatorResourcesPath);

            SerializedObject serializedObject = new SerializedObject(avatarController);
            serializedObject.FindProperty("clipSet").objectReferenceValue = clipSet;
            serializedObject.FindProperty("avatarModelPrefab").objectReferenceValue = sampleModelPrefab;
            serializedObject.FindProperty("animatorController").objectReferenceValue = animatorController;
            serializedObject.FindProperty("playbackMode").enumValueIndex = (int)AvatarPlaybackMode.AnimatorController;
            serializedObject.FindProperty("pinHips").boolValue = false;
            serializedObject.FindProperty("autoReturnToIdle").boolValue = true;

            Animator sceneAnimator = avatarController.GetComponentInChildren<Animator>(true);
            if (sceneAnimator != null)
            {
                serializedObject.FindProperty("animator").objectReferenceValue = sceneAnimator;
            }

            serializedObject.ApplyModifiedPropertiesWithoutUndo();

            Vrm10Instance[] vrmInstances = avatarController.GetComponentsInChildren<Vrm10Instance>(true);
            for (int i = 0; i < vrmInstances.Length; i++)
            {
                vrmInstances[i].UpdateType = Vrm10Instance.UpdateTypes.None;
                EditorUtility.SetDirty(vrmInstances[i]);
            }
        }

        private static void CreateOrUpdateAvatarClipSet()
        {
            ConfigureAllMixamoClipsHumanoid();
            CreateOrUpdateAvatarClipSetWithoutReimport();
        }

        private static void CreateOrUpdateAvatarClipSetWithoutReimport()
        {
            AvatarClipSet clipSet = AssetDatabase.LoadAssetAtPath<AvatarClipSet>(AvatarClipSetPath);
            if (clipSet == null)
            {
                if (AssetDatabase.LoadMainAssetAtPath(AvatarClipSetPath) != null)
                {
                    AssetDatabase.DeleteAsset(AvatarClipSetPath);
                }

                clipSet = ScriptableObject.CreateInstance<AvatarClipSet>();
                AssetDatabase.CreateAsset(clipSet, AvatarClipSetPath);
            }

            clipSet.Idle = LoadAnimationClip("Assets/Models/Animation/Standing Idle.fbx");
            clipSet.Thinking = LoadAnimationClip("Assets/Models/Animation/Thinking.fbx");
            clipSet.Teaching = LoadAnimationClip("Assets/Models/Animation/teaching.fbx");
            clipSet.Happy = LoadAnimationClip("Assets/Models/Animation/Clapping(happy).fbx");
            clipSet.Concerned = LoadAnimationClip("Assets/Models/Animation/Rejected.fbx");
            clipSet.Angry = LoadAnimationClip("Assets/Models/Animation/Angry.fbx");

            EditorUtility.SetDirty(clipSet);
            AssetDatabase.SaveAssets();
        }

        private static RuntimeAnimatorController CreateOrUpdateAvatarAnimator()
        {
            AvatarClipSet clipSet = AssetDatabase.LoadAssetAtPath<AvatarClipSet>(AvatarClipSetPath);
            if (clipSet == null)
            {
                Debug.LogWarning("[MainSceneBuilder] AvatarClipSet is missing. Run Setup Avatar Clip Set first.");
                return null;
            }

            EnsureResourcesFolder();

            AnimatorController controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(AvatarAnimatorResourcesPath);
            if (controller == null)
            {
                controller = AnimatorController.CreateAnimatorControllerAtPath(AvatarAnimatorResourcesPath);
            }

            AnimatorStateMachine stateMachine = controller.layers[0].stateMachine;
            ClearStateMachine(stateMachine);

            AnimatorState idleState = CreateEmotionState(stateMachine, AvatarEmotions.Idle, clipSet.Idle);
            CreateEmotionState(stateMachine, AvatarEmotions.Thinking, clipSet.Thinking);
            CreateEmotionState(stateMachine, AvatarEmotions.Teaching, clipSet.Teaching);
            CreateEmotionState(stateMachine, AvatarEmotions.Happy, clipSet.Happy);
            CreateEmotionState(stateMachine, AvatarEmotions.Concerned, clipSet.Concerned);
            CreateEmotionState(stateMachine, AvatarEmotions.Angry, clipSet.Angry);

            stateMachine.defaultState = idleState;

            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            if (AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(AvatarAnimatorPath) != null)
            {
                AssetDatabase.DeleteAsset(AvatarAnimatorPath);
            }

            return controller;
        }

        private static void EnsureResourcesFolder()
        {
            if (!AssetDatabase.IsValidFolder("Assets/Resources"))
            {
                AssetDatabase.CreateFolder("Assets", "Resources");
            }
        }

        private static void ClearStateMachine(AnimatorStateMachine stateMachine)
        {
            ChildAnimatorState[] states = stateMachine.states;
            for (int i = states.Length - 1; i >= 0; i--)
            {
                stateMachine.RemoveState(states[i].state);
            }
        }

        private static AnimatorState CreateEmotionState(
            AnimatorStateMachine stateMachine,
            string stateName,
            AnimationClip clip)
        {
            AnimatorState state = stateMachine.AddState(stateName);
            state.motion = clip;
            return state;
        }

        [MenuItem("MathMentor/Fix Mixamo Clips (Humanoid)")]
        public static void FixMixamoClipsHumanoidMenu()
        {
            ConfigureAllMixamoClipsHumanoid();
            CreateOrUpdateAvatarClipSetWithoutReimport();
            CreateOrUpdateAvatarAnimator();
            Debug.Log("[MainSceneBuilder] Reimported Mixamo FBX clips as Humanoid. Happy/Angry/etc. should retarget now.");
        }

        private static void ConfigureAllMixamoClipsHumanoid()
        {
            ConfigureMixamoClipHumanoid("Assets/Models/Animation/Standing Idle.fbx", "StandingIdle", true);
            ConfigureMixamoClipHumanoid("Assets/Models/Animation/Thinking.fbx", "Thinking", true);
            ConfigureMixamoClipHumanoid("Assets/Models/Animation/teaching.fbx", "teaching", true);
            ConfigureMixamoClipHumanoid("Assets/Models/Animation/Clapping(happy).fbx", "Clapping", false);
            ConfigureMixamoClipHumanoid("Assets/Models/Animation/Rejected.fbx", "Rejected", false);
            ConfigureMixamoClipHumanoid("Assets/Models/Animation/Angry.fbx", "Angry", false);
        }

        private static void ConfigureMixamoClipHumanoid(string assetPath, string clipLabel, bool loopTime)
        {
            ModelImporter importer = AssetImporter.GetAtPath(assetPath) as ModelImporter;
            if (importer == null)
            {
                Debug.LogWarning($"[MainSceneBuilder] ModelImporter not found: {assetPath}");
                return;
            }

            importer.animationType = ModelImporterAnimationType.Human;
            importer.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
            importer.importAnimation = true;

            ModelImporterClipAnimation[] clips = importer.clipAnimations;
            if (clips == null || clips.Length == 0)
            {
                clips = importer.defaultClipAnimations;
            }

            for (int i = 0; i < clips.Length; i++)
            {
                if (!string.IsNullOrEmpty(clipLabel))
                {
                    clips[i].name = clipLabel;
                }

                clips[i].loopTime = loopTime;
                clips[i].loopPose = loopTime;
                clips[i].keepOriginalPositionY = true;
                clips[i].keepOriginalPositionXZ = true;
                clips[i].keepOriginalOrientation = true;
            }

            importer.clipAnimations = clips;
            importer.SaveAndReimport();

            AnimationClip clip = LoadAnimationClip(assetPath);
            if (clip == null)
            {
                Debug.LogWarning($"[MainSceneBuilder] Clip missing after reimport: {assetPath}");
                return;
            }

            Debug.Log(
                $"[MainSceneBuilder] {System.IO.Path.GetFileName(assetPath)} " +
                $"clip={clip.name} humanMotion={clip.humanMotion} len={clip.length:F2}s loop={loopTime}");
        }

        private static void SetClipLoop(string assetPath, string clipName, bool loopTime)
        {
            ModelImporter importer = AssetImporter.GetAtPath(assetPath) as ModelImporter;
            if (importer == null)
            {
                Debug.LogWarning($"[MainSceneBuilder] ModelImporter not found: {assetPath}");
                return;
            }

            ModelImporterClipAnimation[] clips = importer.clipAnimations;
            if (clips == null || clips.Length == 0)
            {
                clips = importer.defaultClipAnimations;
            }

            bool updated = false;
            for (int i = 0; i < clips.Length; i++)
            {
                if (clips[i].name.IndexOf(clipName, System.StringComparison.OrdinalIgnoreCase) >= 0
                    || clips[i].takeName.IndexOf("mixamo", System.StringComparison.OrdinalIgnoreCase) >= 0
                    || clips.Length == 1)
                {
                    clips[i].loopTime = loopTime;
                    clips[i].loopPose = loopTime;
                    clips[i].keepOriginalPositionY = true;
                    clips[i].keepOriginalPositionXZ = true;
                    clips[i].keepOriginalOrientation = true;
                    updated = true;
                }
            }

            if (!updated && clips.Length > 0)
            {
                clips[0].loopTime = loopTime;
                clips[0].loopPose = loopTime;
                clips[0].keepOriginalPositionY = true;
                clips[0].keepOriginalPositionXZ = true;
                clips[0].keepOriginalOrientation = true;
                updated = true;
            }

            if (!updated)
            {
                return;
            }

            importer.clipAnimations = clips;
            importer.SaveAndReimport();
        }

        private static AnimationClip LoadAnimationClip(string assetPath)
        {
            Object[] assets = AssetDatabase.LoadAllAssetsAtPath(assetPath);
            for (int i = 0; i < assets.Length; i++)
            {
                if (assets[i] is AnimationClip clip && !clip.name.StartsWith("__preview", System.StringComparison.Ordinal))
                {
                    return clip;
                }
            }

            Debug.LogWarning($"[MainSceneBuilder] Animation clip not found at {assetPath}");
            return null;
        }

        private static void AddSceneToBuildSettings(string scenePath)
        {
            var scenes = new System.Collections.Generic.List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            bool alreadyAdded = false;

            for (int i = 0; i < scenes.Count; i++)
            {
                if (scenes[i].path == scenePath)
                {
                    scenes[i] = new EditorBuildSettingsScene(scenePath, true);
                    alreadyAdded = true;
                    continue;
                }

                scenes[i] = new EditorBuildSettingsScene(scenes[i].path, scenes[i].path != scenePath);
            }

            if (!alreadyAdded)
            {
                scenes.Insert(0, new EditorBuildSettingsScene(scenePath, true));
            }

            EditorBuildSettings.scenes = scenes.ToArray();
        }

        // Home처럼 다른 씬을 끄지 않고 맨 앞에 올린다.
        private static void AddOrPromoteSceneInBuildSettings(string scenePath, bool promoteToFirst)
        {
            var scenes = new System.Collections.Generic.List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            int existing = scenes.FindIndex(s => s.path == scenePath);
            if (existing >= 0)
            {
                scenes.RemoveAt(existing);
            }

            var entry = new EditorBuildSettingsScene(scenePath, true);
            if (promoteToFirst)
            {
                scenes.Insert(0, entry);
            }
            else
            {
                scenes.Add(entry);
            }

            EditorBuildSettings.scenes = scenes.ToArray();
        }

        private static void EnsureSceneEnabledInBuildSettings(string scenePath)
        {
            var scenes = new System.Collections.Generic.List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            for (int i = 0; i < scenes.Count; i++)
            {
                if (scenes[i].path == scenePath)
                {
                    scenes[i] = new EditorBuildSettingsScene(scenePath, true);
                    EditorBuildSettings.scenes = scenes.ToArray();
                    return;
                }
            }

            scenes.Add(new EditorBuildSettingsScene(scenePath, true));
            EditorBuildSettings.scenes = scenes.ToArray();
        }

        [MenuItem("MathMentor/Diagnostics/List Webcam Devices")]
        public static void ListWebcamDevices()
        {
            WebCamDevice[] devices = WebCamTexture.devices;
            Debug.Log($"[WebcamDiagnostics] Detected {devices.Length} device(s).");

            if (devices.Length == 0)
            {
                Debug.LogWarning(
                    "[WebcamDiagnostics] No devices found. " +
                    "Start iVCam and allow camera access for Unity Editor.");
                return;
            }

            for (int i = 0; i < devices.Length; i++)
            {
                Debug.Log($"[WebcamDiagnostics] [{i}] {devices[i].name} (front={devices[i].isFrontFacing})");
            }
        }
    }
}
