using System;
using System.Collections;
using System.Text;
using MathMentor.Utils;
using UnityEngine;
using UnityEngine.UI;

namespace MathMentor.Camera
{
    // Face(e2eSoft iVCam)와 Paper(Insta360 Virtual Camera) WebCamTexture를 분리 관리한다.
    public class DualCameraManager : MonoBehaviour
    {
        [Serializable]
        private class RoleSettings
        {
            public CameraRole role = CameraRole.Face;
            public string[] deviceKeywords = Array.Empty<string>();
            public string manualDeviceName = string.Empty;
            public bool mirrorHorizontal;
            public int extraRotationDegrees;
            public int width = 640;
            public int height = 480;
            public int frameRate = 30;
        }

        [Header("Shared")]
        [SerializeField] private int deviceScanRetryCount = 5;
        [SerializeField] private float deviceScanRetryIntervalSeconds = 1f;
        [SerializeField] private float streamReadyTimeoutSeconds = 8f;

        [Header("Reconnect")]
        [Tooltip("If true, overlapping reconnect requests are ignored while a scan is running.")]
        [SerializeField] private bool ignoreReconnectWhileStarting = true;

        [Header("Split Preview (toggle with V)")]
        [SerializeField] private KeyCode splitPreviewToggleKey = KeyCode.V;
        [SerializeField] private int splitPreviewSortOrder = 5000;

        [Header("Face Camera (e2eSoft iVCam)")]
        [SerializeField] private RoleSettings faceSettings = new RoleSettings
        {
            role = CameraRole.Face,
            deviceKeywords = new[]
            {
                "e2eSoft iVCam",
                "iVCam",
                "e2eSoft",
                "Osmo Mobile 8P",
                "Osmo",
                "iPhone",
                "Camo"
            },
            mirrorHorizontal = true,
            width = 640,
            height = 480,
            frameRate = 30
        };

        [Header("Paper Camera (Insta360 Virtual Camera)")]
        [SerializeField] private RoleSettings paperSettings = new RoleSettings
        {
            role = CameraRole.Paper,
            deviceKeywords = new[]
            {
                "Insta360 Virtual Camera",
                "Insta360 Link 2",
                "Insta360 Link",
                "Insta360"
            },
            mirrorHorizontal = false,
            width = 1280,
            height = 720,
            frameRate = 30
        };

        private RawImage faceView;
        private RawImage paperView;
        private WebCamTexture faceTexture;
        private WebCamTexture paperTexture;
        private string faceDeviceName = string.Empty;
        private string paperDeviceName = string.Empty;
        private string paperImageBase64 = string.Empty;
        private Texture2D paperPreviewTexture;
        private Texture2D facePreviewTexture;
        private Coroutine startCoroutine;
        private bool isStarting;
        private string lastStatusMessage = string.Empty;

        private GameObject splitPreviewRoot;
        private RawImage splitFaceView;
        private RawImage splitPaperView;
        private bool splitPreviewVisible;

        public bool HasCapturedPaperImage => !string.IsNullOrEmpty(paperImageBase64);
        public string CurrentPaperImageBase64 => paperImageBase64;
        public Texture2D FacePreviewTexture => facePreviewTexture;
        public Texture2D PaperPreviewTexture => paperPreviewTexture;
        public WebCamTexture FaceWebcamTexture => faceTexture;
        public bool IsFaceReady => IsTextureReady(faceTexture);
        public bool IsPaperReady => IsTextureReady(paperTexture);
        public bool AreBothReady => IsFaceReady && IsPaperReady;
        public string FaceDeviceName => faceDeviceName;
        public string PaperDeviceName => paperDeviceName;

        // Legacy-compatible aliases used by ConversationManager capture/send path.
        public bool HasCapturedImage => HasCapturedPaperImage;
        public string CurrentImageBase64 => CurrentPaperImageBase64;

        /// <summary>Live face snapshot: capture face cam, downscale, return base64 JPEG (not stored on disk).</summary>
        public bool TryCaptureFaceJpegBase64(out string base64Jpeg, int maxEdgePixels = 320, int jpgQuality = 60)
        {
            base64Jpeg = string.Empty;
            if (!IsFaceReady)
            {
                return false;
            }

            Texture2D frame = BuildCaptureTexture(faceTexture, faceSettings);
            if (frame == null)
            {
                return false;
            }

            Texture2D scaled = ScaleTextureToMaxEdge(frame, maxEdgePixels);
            if (scaled != frame)
            {
                Destroy(frame);
            }

            byte[] imageBytes = scaled.EncodeToJPG(Mathf.Clamp(jpgQuality, 1, 100));
            Destroy(scaled);
            if (imageBytes == null || imageBytes.Length == 0)
            {
                return false;
            }

            base64Jpeg = Convert.ToBase64String(imageBytes);
            return true;
        }

        public event Action<string, Texture2D> ImageCaptured;
        public event Action<string> CaptureFailed;
        public event Action<string> WebcamFailed;
        public event Action BothCamerasReady;
        public event Action<string> CameraStatusChanged;
        public bool IsStarting => isStarting;
        public bool IsSplitPreviewVisible => splitPreviewVisible;

        private void Update()
        {
            if (!WasSplitPreviewToggleKeyPressed())
            {
                return;
            }

            ToggleSplitPreview();
        }

        public void BindFaceCameraView(RawImage view)
        {
            faceView = view;
            UpdateView(CameraRole.Face);
        }

        public void BindPaperCameraView(RawImage view)
        {
            paperView = view;
            UpdateView(CameraRole.Paper);
        }

        public void ToggleSplitPreview()
        {
            SetSplitPreviewVisible(!splitPreviewVisible);
        }

        public void SetSplitPreviewVisible(bool visible)
        {
            EnsureSplitPreviewUi();
            splitPreviewVisible = visible;
            if (splitPreviewRoot != null)
            {
                splitPreviewRoot.SetActive(visible);
            }

            if (visible)
            {
                UpdateView(CameraRole.Face);
                UpdateView(CameraRole.Paper);
                EmitStatus(
                    $"Split preview ON (V) — Face: {(string.IsNullOrEmpty(faceDeviceName) ? "(없음)" : faceDeviceName)} / " +
                    $"Paper: {(string.IsNullOrEmpty(paperDeviceName) ? "(없음)" : paperDeviceName)}");
            }
            else
            {
                EmitStatus("Split preview OFF (V)");
            }
        }

        public void StartDualWebcamPreview()
        {
            if (startCoroutine != null)
            {
                StopCoroutine(startCoroutine);
            }

            startCoroutine = StartCoroutine(StartDualWebcamPreviewCoroutine(isReconnect: false));
        }

        // Admin/UI: Stop / rescan devices / rematch keywords / Play.
        public void RefreshDevicesAndReconnect()
        {
            if (ignoreReconnectWhileStarting && isStarting)
            {
                MmLog.Log(LogChannel.Camera, "[DualCameraManager] Reconnect ignored (already starting).");
                EmitStatus("카메라 연결 중... 잠시 후 다시 시도하세요.");
                return;
            }

            MmLog.Log(LogChannel.Camera, "[DualCameraManager] RefreshDevicesAndReconnect requested.");
            EmitStatus("카메라 재연결 중...");

            if (startCoroutine != null)
            {
                StopCoroutine(startCoroutine);
                startCoroutine = null;
            }

            ReleaseRole(CameraRole.Face);
            ReleaseRole(CameraRole.Paper);

            startCoroutine = StartCoroutine(StartDualWebcamPreviewCoroutine(isReconnect: true));
        }

        public void StopAllWebcams()
        {
            if (startCoroutine != null)
            {
                StopCoroutine(startCoroutine);
                startCoroutine = null;
            }

            isStarting = false;
            ReleaseRole(CameraRole.Face);
            ReleaseRole(CameraRole.Paper);
        }

        public void ClearCaptureState()
        {
            paperImageBase64 = string.Empty;
            ReleasePaperPreviewTexture();
            ReleaseFacePreviewTexture();
        }

        public void ClearStoredImage()
        {
            paperImageBase64 = string.Empty;
        }

        public Texture2D CaptureFaceFrame()
        {
            if (!IsFaceReady)
            {
                CaptureFailed?.Invoke("Face camera is not ready yet.");
                return null;
            }

            return BuildCaptureTexture(faceTexture, faceSettings);
        }

        public Texture2D CapturePaperFrame()
        {
            if (!IsPaperReady)
            {
                CaptureFailed?.Invoke("Paper camera is not ready yet.");
                return null;
            }

            return BuildCaptureTexture(paperTexture, paperSettings);
        }

        // SEND 시점: 얼굴/종이 프레임을 연속 캡처한다. 종이만 Base64로 저장한다.
        public bool CaptureFramesForSend(out Texture2D facePreview, out Texture2D paperPreview)
        {
            facePreview = null;
            paperPreview = null;

            if (IsFaceReady)
            {
                Texture2D faceFrame = BuildCaptureTexture(faceTexture, faceSettings);
                if (faceFrame != null)
                {
                    ReleaseFacePreviewTexture();
                    facePreviewTexture = faceFrame;
                    facePreview = facePreviewTexture;
                }
            }
            else
            {
                CaptureFailed?.Invoke("Face camera is not ready yet.");
            }

            if (IsPaperReady)
            {
                Texture2D paperFrame = BuildCaptureTexture(paperTexture, paperSettings);
                if (paperFrame != null)
                {
                    StorePaperFrame(paperFrame, raiseEvent: false);
                    paperPreview = paperPreviewTexture;
                }
            }
            else
            {
                CaptureFailed?.Invoke("Paper camera is not ready yet.");
            }

            return facePreview != null || paperPreview != null;
        }

        // Capture Problem 버튼 호환: 종이 카메라 프레임을 Base64로 저장한다.
        public void CaptureCurrentFrame()
        {
            Texture2D frame = CapturePaperFrame();
            if (frame == null)
            {
                return;
            }

            StorePaperFrame(frame, raiseEvent: true);
        }

        public string BuildDeviceDiagnosticReport()
        {
            WebCamDevice[] devices = WebCamTexture.devices;
            StringBuilder report = new StringBuilder();
            report.AppendLine($"[DualCameraManager] Unity detected devices: {devices.Length}");

            for (int i = 0; i < devices.Length; i++)
            {
                report.AppendLine($"[{i}] {devices[i].name} (front={devices[i].isFrontFacing})");
            }

            report.AppendLine($"Face camera: {(string.IsNullOrEmpty(faceDeviceName) ? "(not selected)" : faceDeviceName)}");
            report.AppendLine($"Paper camera: {(string.IsNullOrEmpty(paperDeviceName) ? "(not selected)" : paperDeviceName)}");
            return report.ToString();
        }

        private void OnDestroy()
        {
            StopAllWebcams();
            ReleasePaperPreviewTexture();
            ReleaseFacePreviewTexture();
            if (splitPreviewRoot != null)
            {
                Destroy(splitPreviewRoot);
                splitPreviewRoot = null;
            }
        }

        private IEnumerator StartDualWebcamPreviewCoroutine(bool isReconnect)
        {
            isStarting = true;
            if (isReconnect)
            {
                MmLog.Log(LogChannel.Camera, "[DualCameraManager] reconnecting...");
            }

            yield return EnsureWebcamAuthorization();

#if UNITY_ANDROID || UNITY_IOS
            if (!Application.HasUserAuthorization(UserAuthorization.WebCam))
            {
                WebcamFailed?.Invoke("Webcam permission was denied.");
                FinishStart(success: false, isReconnect: isReconnect);
                yield break;
            }
#endif

            WebCamDevice[] devices = null;
            for (int attempt = 0; attempt < deviceScanRetryCount; attempt++)
            {
                devices = WebCamTexture.devices;
                LogDetectedDevices(devices, attempt + 1);
                if (devices.Length > 0)
                {
                    break;
                }

                if (attempt < deviceScanRetryCount - 1)
                {
                    yield return new WaitForSecondsRealtime(deviceScanRetryIntervalSeconds);
                }
            }

            if (devices == null || devices.Length == 0)
            {
                string zeroMsg =
                    "웹캠 0대. Insta360 Virtual Camera / e2eSoft iVCam을 켠 뒤 Reconnect Cameras를 누르세요.\n" +
                    BuildDeviceDiagnosticReport();
                MmLog.Warn(LogChannel.Camera, zeroMsg);
                WebcamFailed?.Invoke(zeroMsg);
                FinishStart(success: false, isReconnect: isReconnect);
                yield break;
            }

            string selectedPaper = ResolveDeviceName(
                devices,
                paperSettings,
                excludeDeviceName: null,
                competingKeywords: faceSettings.deviceKeywords);
            string selectedFace = ResolveDeviceName(
                devices,
                faceSettings,
                excludeDeviceName: selectedPaper,
                competingKeywords: paperSettings.deviceKeywords);

            if (string.IsNullOrEmpty(selectedFace) && string.IsNullOrEmpty(selectedPaper))
            {
                string mismatchMsg =
                    "Face/Paper 키워드 미스매치. Inspector 키워드를 확인하세요.\n" +
                    BuildDeviceDiagnosticReport();
                MmLog.Warn(LogChannel.Camera, mismatchMsg);
                WebcamFailed?.Invoke(mismatchMsg);
                FinishStart(success: false, isReconnect: isReconnect);
                yield break;
            }

            if (!string.IsNullOrEmpty(selectedFace) &&
                !string.IsNullOrEmpty(selectedPaper) &&
                string.Equals(selectedFace, selectedPaper, StringComparison.OrdinalIgnoreCase))
            {
                string sameMsg =
                    $"Face/Paper가 같은 장치({selectedFace}). 키워드를 분리하세요.\n" +
                    BuildDeviceDiagnosticReport();
                MmLog.Warn(LogChannel.Camera, sameMsg);
                WebcamFailed?.Invoke(sameMsg);
                FinishStart(success: false, isReconnect: isReconnect);
                yield break;
            }

            bool faceOpened = false;
            bool paperOpened = false;

            // Paper first so Insta360 is claimed before Face fallback runs.
            if (!string.IsNullOrEmpty(selectedPaper))
            {
                yield return TryOpenRole(CameraRole.Paper, selectedPaper, result => paperOpened = result);
            }

            if (!string.IsNullOrEmpty(selectedFace))
            {
                yield return TryOpenRole(CameraRole.Face, selectedFace, result => faceOpened = result);
            }

            MmLog.Log(LogChannel.Camera, 
                $"[DualCameraManager] Face camera: {(faceOpened ? faceDeviceName : "(failed)")}\n" +
                $"[DualCameraManager] Paper camera: {(paperOpened ? paperDeviceName : "(failed)")}");

            if (!faceOpened && !paperOpened)
            {
                string bothFail =
                    "Face/Paper 모두 열기 실패. 장치/Windows 카메라 권한을 확인하세요.\n" +
                    BuildDeviceDiagnosticReport();
                MmLog.Warn(LogChannel.Camera, bothFail);
                WebcamFailed?.Invoke(bothFail);
                FinishStart(success: false, isReconnect: isReconnect);
                yield break;
            }

            if (!faceOpened)
            {
                string faceFail =
                    "Paper만 연결됨. Face(Osmo/iPhone/iVCam)를 켠 뒤 Reconnect하세요.\n" +
                    $"Paper: {paperDeviceName}";
                MmLog.Warn(LogChannel.Camera, faceFail);
                WebcamFailed?.Invoke(faceFail);
                EmitStatus("Paper만 준비됨 - Face 없이 SEND 가능(얼굴 신호 없음).");
            }
            else if (!paperOpened)
            {
                string paperFail =
                    "Face만 연결됨. Insta360 Virtual Camera를 켠 뒤 Reconnect하세요.\n" +
                    $"Face: {faceDeviceName}";
                MmLog.Warn(LogChannel.Camera, paperFail);
                WebcamFailed?.Invoke(paperFail);
                EmitStatus("Face만 준비됨 - Paper 없이 텍스트/음성 SEND 가능.");
            }
            else
            {
                if (isReconnect)
                {
                    MmLog.Log(LogChannel.Camera, "[DualCameraManager] recovered");
                    EmitStatus($"카메라 복구 완료 - Face: {faceDeviceName} / Paper: {paperDeviceName}");
                }

                BothCamerasReady?.Invoke();
            }

            FinishStart(success: true, isReconnect: isReconnect);
        }

        private void FinishStart(bool success, bool isReconnect)
        {
            startCoroutine = null;
            isStarting = false;
            if (!success && isReconnect)
            {
                EmitStatus("카메라 재연결 실패. Admin(E) / Reconnect Cameras로 다시 시도하세요.");
            }
        }

        private void EmitStatus(string message)
        {
            if (string.IsNullOrEmpty(message))
            {
                return;
            }

            lastStatusMessage = message;
            MmLog.Log(LogChannel.Camera, $"[DualCameraManager] status: {message}");
            CameraStatusChanged?.Invoke(message);
        }

        private static IEnumerator EnsureWebcamAuthorization()
        {
            if (Application.HasUserAuthorization(UserAuthorization.WebCam))
            {
                yield break;
            }

            yield return Application.RequestUserAuthorization(UserAuthorization.WebCam);
        }

        private IEnumerator TryOpenRole(CameraRole role, string deviceName, Action<bool> onComplete)
        {
            ReleaseRole(role);

            RoleSettings settings = GetSettings(role);
            WebCamTexture texture = new WebCamTexture(
                deviceName,
                settings.width,
                settings.height,
                settings.frameRate);

            SetTexture(role, texture);
            SetDeviceName(role, deviceName);
            texture.Play();

            float timeout = streamReadyTimeoutSeconds;
            while (texture.width <= 16 && timeout > 0f)
            {
                timeout -= Time.unscaledDeltaTime;
                yield return null;
            }

            if (texture.width > 16)
            {
                MmLog.Log(LogChannel.Camera, 
                    $"[DualCameraManager] {role} ready: {deviceName}, {texture.width}x{texture.height}");
                UpdateView(role);
                onComplete?.Invoke(true);
                yield break;
            }

            MmLog.Warn(LogChannel.Camera, $"[DualCameraManager] Failed to open {role}: {deviceName}");
            ReleaseRole(role);
            onComplete?.Invoke(false);
        }

        private string ResolveDeviceName(
            WebCamDevice[] devices,
            RoleSettings settings,
            string excludeDeviceName,
            string[] competingKeywords)
        {
            if (!string.IsNullOrWhiteSpace(settings.manualDeviceName))
            {
                string manual = settings.manualDeviceName.Trim();
                if (DeviceExists(devices, manual) &&
                    !string.Equals(manual, excludeDeviceName, StringComparison.OrdinalIgnoreCase))
                {
                    return manual;
                }

                MmLog.Warn(LogChannel.Camera, 
                    $"[DualCameraManager] Manual {settings.role} device '{manual}' not found or already used.");
            }

            for (int k = 0; k < settings.deviceKeywords.Length; k++)
            {
                string keyword = settings.deviceKeywords[k];
                if (string.IsNullOrWhiteSpace(keyword))
                {
                    continue;
                }

                for (int i = 0; i < devices.Length; i++)
                {
                    string name = devices[i].name;
                    if (!string.IsNullOrEmpty(excludeDeviceName) &&
                        string.Equals(name, excludeDeviceName, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        MmLog.Log(LogChannel.Camera, 
                            $"[DualCameraManager] {settings.role} matched keyword '{keyword}' / {name}");
                        return name;
                    }
                }
            }

            // Fallback: unused device that does NOT match the other role's keywords.
            for (int i = 0; i < devices.Length; i++)
            {
                string name = devices[i].name;
                if (!string.IsNullOrEmpty(excludeDeviceName) &&
                    string.Equals(name, excludeDeviceName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (MatchesAnyKeyword(name, competingKeywords))
                {
                    continue;
                }

                MmLog.Warn(LogChannel.Camera, 
                    $"[DualCameraManager] {settings.role} keyword match failed. Falling back to '{name}'.");
                return name;
            }

            MmLog.Warn(LogChannel.Camera, $"[DualCameraManager] No available device left for {settings.role}.");
            return null;
        }

        private static bool MatchesAnyKeyword(string deviceName, string[] keywords)
        {
            if (keywords == null)
            {
                return false;
            }

            for (int i = 0; i < keywords.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(keywords[i]))
                {
                    continue;
                }

                if (deviceName.IndexOf(keywords[i], StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool DeviceExists(WebCamDevice[] devices, string deviceName)
        {
            for (int i = 0; i < devices.Length; i++)
            {
                if (string.Equals(devices[i].name, deviceName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private void LogDetectedDevices(WebCamDevice[] devices, int attempt)
        {
            MmLog.Log(LogChannel.Camera, $"[DualCameraManager] Scan attempt {attempt}: detected {devices.Length} device(s).");
            for (int i = 0; i < devices.Length; i++)
            {
                MmLog.Log(LogChannel.Camera, $"[DualCameraManager] Device[{i}]: {devices[i].name}");
            }
        }

        private void UpdateView(CameraRole role)
        {
            ApplyTextureToView(
                role == CameraRole.Face ? faceView : paperView,
                role == CameraRole.Face ? faceTexture : paperTexture,
                GetSettings(role),
                applyAspectRatio: true);

            if (splitPreviewVisible)
            {
                ApplyTextureToView(
                    role == CameraRole.Face ? splitFaceView : splitPaperView,
                    role == CameraRole.Face ? faceTexture : paperTexture,
                    GetSettings(role),
                    applyAspectRatio: false);
            }
        }

        private static void ApplyTextureToView(
            RawImage view,
            WebCamTexture texture,
            RoleSettings settings,
            bool applyAspectRatio)
        {
            if (view == null || texture == null)
            {
                return;
            }

            view.texture = texture;
            view.color = Color.white;

            float rotation = texture.videoRotationAngle + settings.extraRotationDegrees;
            view.rectTransform.localEulerAngles = new Vector3(0f, 0f, -rotation);

            Vector3 scale = Vector3.one;
            if (settings.mirrorHorizontal)
            {
                scale.x = -1f;
            }

            if (texture.videoVerticallyMirrored)
            {
                scale.y = -1f;
            }

            view.rectTransform.localScale = scale;

            if (applyAspectRatio)
            {
                MathMentor.UI.UIManager.ApplyAspectRatio(
                    view,
                    texture.width,
                    texture.height,
                    rotation);
            }
        }

        private void EnsureSplitPreviewUi()
        {
            if (splitPreviewRoot != null)
            {
                return;
            }

            splitPreviewRoot = new GameObject("DualCameraSplitPreview");
            DontDestroyOnLoad(splitPreviewRoot);

            Canvas canvas = splitPreviewRoot.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = splitPreviewSortOrder;
            splitPreviewRoot.AddComponent<CanvasScaler>().uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            splitPreviewRoot.AddComponent<GraphicRaycaster>();

            GameObject dim = CreateUiRect("Dim", splitPreviewRoot.transform);
            StretchFull(dim.GetComponent<RectTransform>());
            Image dimImage = dim.AddComponent<Image>();
            dimImage.color = new Color(0f, 0f, 0f, 0.92f);
            dimImage.raycastTarget = true;

            splitFaceView = CreateHalfPanel(
                splitPreviewRoot.transform,
                "FaceHalf",
                leftHalf: true,
                title: "Face");
            splitPaperView = CreateHalfPanel(
                splitPreviewRoot.transform,
                "PaperHalf",
                leftHalf: false,
                title: "Paper");

            GameObject hint = CreateUiRect("Hint", splitPreviewRoot.transform);
            RectTransform hintRt = hint.GetComponent<RectTransform>();
            hintRt.anchorMin = new Vector2(0.25f, 0f);
            hintRt.anchorMax = new Vector2(0.75f, 0.06f);
            hintRt.offsetMin = Vector2.zero;
            hintRt.offsetMax = Vector2.zero;
            Text hintText = hint.AddComponent<Text>();
            hintText.text = "V — Face(좌) / Paper(우) 닫기";
            hintText.alignment = TextAnchor.MiddleCenter;
            hintText.color = Color.white;
            hintText.fontSize = 22;
            hintText.raycastTarget = false;
            Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (font == null)
            {
                font = Resources.GetBuiltinResource<Font>("Arial.ttf");
            }

            hintText.font = font;

            splitPreviewRoot.SetActive(false);
        }

        private static RawImage CreateHalfPanel(
            Transform parent,
            string name,
            bool leftHalf,
            string title)
        {
            GameObject panel = CreateUiRect(name, parent);
            RectTransform panelRt = panel.GetComponent<RectTransform>();
            panelRt.anchorMin = new Vector2(leftHalf ? 0f : 0.5f, 0.06f);
            panelRt.anchorMax = new Vector2(leftHalf ? 0.5f : 1f, 1f);
            panelRt.offsetMin = new Vector2(leftHalf ? 8f : 4f, 8f);
            panelRt.offsetMax = new Vector2(leftHalf ? -4f : -8f, -8f);

            Image panelBg = panel.AddComponent<Image>();
            panelBg.color = new Color(0.08f, 0.08f, 0.1f, 1f);
            panelBg.raycastTarget = false;

            GameObject titleGo = CreateUiRect("Title", panel.transform);
            RectTransform titleRt = titleGo.GetComponent<RectTransform>();
            titleRt.anchorMin = new Vector2(0f, 0.92f);
            titleRt.anchorMax = new Vector2(1f, 1f);
            titleRt.offsetMin = Vector2.zero;
            titleRt.offsetMax = Vector2.zero;
            Text titleText = titleGo.AddComponent<Text>();
            titleText.text = title;
            titleText.alignment = TextAnchor.MiddleCenter;
            titleText.color = Color.white;
            titleText.fontSize = 28;
            titleText.fontStyle = FontStyle.Bold;
            titleText.raycastTarget = false;
            Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (font == null)
            {
                font = Resources.GetBuiltinResource<Font>("Arial.ttf");
            }

            titleText.font = font;

            GameObject viewGo = CreateUiRect("View", panel.transform);
            RectTransform viewRt = viewGo.GetComponent<RectTransform>();
            viewRt.anchorMin = new Vector2(0f, 0f);
            viewRt.anchorMax = new Vector2(1f, 0.92f);
            viewRt.offsetMin = new Vector2(8f, 8f);
            viewRt.offsetMax = new Vector2(-8f, -8f);
            RawImage raw = viewGo.AddComponent<RawImage>();
            raw.color = new Color(0.2f, 0.2f, 0.22f, 1f);
            raw.raycastTarget = false;
            return raw;
        }

        private static GameObject CreateUiRect(string name, Transform parent)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            return go;
        }

        private static void StretchFull(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        private bool WasSplitPreviewToggleKeyPressed()
        {
#if ENABLE_INPUT_SYSTEM
            var keyboard = UnityEngine.InputSystem.Keyboard.current;
            if (keyboard == null)
            {
                return false;
            }

            if (splitPreviewToggleKey >= KeyCode.A && splitPreviewToggleKey <= KeyCode.Z)
            {
                int offset = splitPreviewToggleKey - KeyCode.A;
                UnityEngine.InputSystem.Key key = UnityEngine.InputSystem.Key.A + offset;
                return keyboard[key].wasPressedThisFrame;
            }

            return false;
#else
            return Input.GetKeyDown(splitPreviewToggleKey);
#endif
        }

        private Texture2D BuildCaptureTexture(WebCamTexture source, RoleSettings settings)
        {
            RenderTexture renderTexture = RenderTexture.GetTemporary(source.width, source.height, 0);
            Graphics.Blit(source, renderTexture);

            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = renderTexture;

            Texture2D frame = new Texture2D(source.width, source.height, TextureFormat.RGB24, false);
            frame.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0);
            frame.Apply();

            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(renderTexture);

            int rotation = source.videoRotationAngle + settings.extraRotationDegrees;
            Texture2D rotatedFrame = RotateTexture(frame, rotation);
            if (rotatedFrame != frame)
            {
                Destroy(frame);
            }

            if (source.videoVerticallyMirrored)
            {
                rotatedFrame = FlipTextureVertically(rotatedFrame);
            }

            if (settings.mirrorHorizontal)
            {
                rotatedFrame = FlipTextureHorizontally(rotatedFrame);
            }

            return rotatedFrame;
        }

        private void StorePaperFrame(Texture2D frame, bool raiseEvent)
        {
            byte[] imageBytes = frame.EncodeToJPG(85);
            paperImageBase64 = Convert.ToBase64String(imageBytes);

            ReleasePaperPreviewTexture();
            paperPreviewTexture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            paperPreviewTexture.LoadImage(imageBytes);
            paperPreviewTexture.Apply(false, false);

            Destroy(frame);

            if (raiseEvent)
            {
                ImageCaptured?.Invoke(paperImageBase64, paperPreviewTexture);
            }
        }

        private static Texture2D ScaleTextureToMaxEdge(Texture2D source, int maxEdgePixels)
        {
            if (source == null || maxEdgePixels <= 0)
            {
                return source;
            }

            int width = source.width;
            int height = source.height;
            int longest = Mathf.Max(width, height);
            if (longest <= maxEdgePixels)
            {
                return source;
            }

            float scale = maxEdgePixels / (float)longest;
            int targetWidth = Mathf.Max(1, Mathf.RoundToInt(width * scale));
            int targetHeight = Mathf.Max(1, Mathf.RoundToInt(height * scale));

            RenderTexture renderTexture = RenderTexture.GetTemporary(targetWidth, targetHeight, 0);
            Graphics.Blit(source, renderTexture);

            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = renderTexture;

            Texture2D scaled = new Texture2D(targetWidth, targetHeight, TextureFormat.RGB24, false);
            scaled.ReadPixels(new Rect(0, 0, targetWidth, targetHeight), 0, 0);
            scaled.Apply();

            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(renderTexture);
            return scaled;
        }

        private void ReleasePaperPreviewTexture()
        {
            if (paperPreviewTexture == null)
            {
                return;
            }

            Destroy(paperPreviewTexture);
            paperPreviewTexture = null;
        }

        private void ReleaseFacePreviewTexture()
        {
            if (facePreviewTexture == null)
            {
                return;
            }

            Destroy(facePreviewTexture);
            facePreviewTexture = null;
        }

        private void ReleaseRole(CameraRole role)
        {
            WebCamTexture texture = role == CameraRole.Face ? faceTexture : paperTexture;
            RawImage view = role == CameraRole.Face ? faceView : paperView;

            if (texture != null)
            {
                if (texture.isPlaying)
                {
                    texture.Stop();
                }

                Destroy(texture);
            }

            if (role == CameraRole.Face)
            {
                faceTexture = null;
                faceDeviceName = string.Empty;
            }
            else
            {
                paperTexture = null;
                paperDeviceName = string.Empty;
            }

            if (view != null)
            {
                view.texture = null;
            }

            RawImage splitView = role == CameraRole.Face ? splitFaceView : splitPaperView;
            if (splitView != null)
            {
                splitView.texture = null;
                splitView.color = new Color(0.2f, 0.2f, 0.22f, 1f);
            }
        }

        private RoleSettings GetSettings(CameraRole role)
        {
            return role == CameraRole.Face ? faceSettings : paperSettings;
        }

        private void SetTexture(CameraRole role, WebCamTexture texture)
        {
            if (role == CameraRole.Face)
            {
                faceTexture = texture;
            }
            else
            {
                paperTexture = texture;
            }
        }

        private void SetDeviceName(CameraRole role, string deviceName)
        {
            if (role == CameraRole.Face)
            {
                faceDeviceName = deviceName;
            }
            else
            {
                paperDeviceName = deviceName;
            }
        }

        private static bool IsTextureReady(WebCamTexture texture)
        {
            return texture != null && texture.isPlaying && texture.width > 16;
        }

        private static Texture2D FlipTextureVertically(Texture2D source)
        {
            Color[] pixels = source.GetPixels();
            Color[] flipped = new Color[pixels.Length];
            int width = source.width;
            int height = source.height;

            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    flipped[(height - 1 - y) * width + x] = pixels[y * width + x];
                }
            }

            Texture2D flippedTexture = new Texture2D(width, height, TextureFormat.RGB24, false);
            flippedTexture.SetPixels(flipped);
            flippedTexture.Apply();
            Destroy(source);
            return flippedTexture;
        }

        private static Texture2D FlipTextureHorizontally(Texture2D source)
        {
            Color[] pixels = source.GetPixels();
            Color[] flipped = new Color[pixels.Length];
            int width = source.width;
            int height = source.height;

            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    flipped[y * width + (width - 1 - x)] = pixels[y * width + x];
                }
            }

            Texture2D flippedTexture = new Texture2D(width, height, TextureFormat.RGB24, false);
            flippedTexture.SetPixels(flipped);
            flippedTexture.Apply();
            Destroy(source);
            return flippedTexture;
        }

        private static Texture2D RotateTexture(Texture2D source, int rotationAngle)
        {
            int normalized = ((rotationAngle % 360) + 360) % 360;
            if (normalized == 0)
            {
                return source;
            }

            int width = source.width;
            int height = source.height;
            Color[] sourcePixels = source.GetPixels();
            Color[] rotatedPixels;
            int rotatedWidth;
            int rotatedHeight;

            switch (normalized)
            {
                case 90:
                    rotatedWidth = height;
                    rotatedHeight = width;
                    rotatedPixels = new Color[rotatedWidth * rotatedHeight];
                    for (int y = 0; y < height; y++)
                    {
                        for (int x = 0; x < width; x++)
                        {
                            rotatedPixels[(width - 1 - x) * rotatedHeight + y] = sourcePixels[y * width + x];
                        }
                    }
                    break;
                case 180:
                    rotatedWidth = width;
                    rotatedHeight = height;
                    rotatedPixels = new Color[rotatedWidth * rotatedHeight];
                    for (int i = 0; i < sourcePixels.Length; i++)
                    {
                        rotatedPixels[sourcePixels.Length - 1 - i] = sourcePixels[i];
                    }
                    break;
                case 270:
                    rotatedWidth = height;
                    rotatedHeight = width;
                    rotatedPixels = new Color[rotatedWidth * rotatedHeight];
                    for (int y = 0; y < height; y++)
                    {
                        for (int x = 0; x < width; x++)
                        {
                            rotatedPixels[x * rotatedHeight + (height - 1 - y)] = sourcePixels[y * width + x];
                        }
                    }
                    break;
                default:
                    return source;
            }

            Texture2D rotatedTexture = new Texture2D(rotatedWidth, rotatedHeight, TextureFormat.RGB24, false);
            rotatedTexture.SetPixels(rotatedPixels);
            rotatedTexture.Apply();
            Destroy(source);
            return rotatedTexture;
        }
    }
}
