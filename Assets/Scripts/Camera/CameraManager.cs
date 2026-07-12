using System;
using System.Collections;
using System.Text;
using UnityEngine;
using UnityEngine.UI;

namespace MathMentor.Camera
{
    // WebCamTexture 기반 카메라 프리뷰 및 캡처를 담당한다.
    public class CameraManager : MonoBehaviour
    {
        private static readonly string[] FallbackDeviceNames =
        {
            "e2eSoft iVCam",
            "iVCam",
            "e2eSoft"
        };

        [Header("Webcam Settings")]
        [SerializeField] private int webcamWidth = 640;
        [SerializeField] private int webcamHeight = 480;
        [SerializeField] private int targetFrameRate = 30;
        [SerializeField] private string preferredDeviceKeyword = "iVCam";
        [SerializeField] private int deviceScanRetryCount = 5;
        [SerializeField] private float deviceScanRetryIntervalSeconds = 1f;
        [SerializeField] private float streamReadyTimeoutSeconds = 8f;

        [Header("Device Override")]
        [SerializeField] private string manualDeviceName;

        private RawImage liveCameraView;
        private WebCamTexture webcamTexture;
        private string currentImageBase64;
        private Texture2D capturedPreviewTexture;
        private Coroutine webcamStartCoroutine;
        private string activeDeviceName;

        public bool HasCapturedImage => !string.IsNullOrEmpty(currentImageBase64);
        public string CurrentImageBase64 => currentImageBase64;
        public bool IsWebcamReady => webcamTexture != null && webcamTexture.isPlaying && webcamTexture.width > 16;
        public string ActiveDeviceName => activeDeviceName;

        public event Action<string, Texture2D> ImageCaptured;
        public event Action<string> CaptureFailed;
        public event Action<string> WebcamFailed;

        // 캡처 Base64와 UI 프리뷰 텍스처를 모두 초기화한다.
        public void ClearCaptureState()
        {
            currentImageBase64 = string.Empty;
            ReleaseCapturedPreviewTexture();
        }

        // 전송에 사용한 Base64 이미지 데이터만 비운다. UI 프리뷰 텍스처는 유지한다.
        public void ClearStoredImage()
        {
            currentImageBase64 = string.Empty;
        }

        private void OnDestroy()
        {
            StopWebcam();
            ReleaseCapturedPreviewTexture();
        }

        // UI RawImage에 실시간 웹캠 프리뷰를 연결한다.
        public void BindLiveCameraView(RawImage view)
        {
            liveCameraView = view;
            UpdateLiveCameraView();
        }

        // Camo 우선 선택 후 웹캠 스트림을 시작한다.
        public void StartWebcamPreview()
        {
            if (webcamStartCoroutine != null)
            {
                StopCoroutine(webcamStartCoroutine);
            }

            webcamStartCoroutine = StartCoroutine(StartWebcamPreviewCoroutine());
        }

        public void StopWebcam()
        {
            if (webcamStartCoroutine != null)
            {
                StopCoroutine(webcamStartCoroutine);
                webcamStartCoroutine = null;
            }

            ReleaseWebcamTexture();
        }

        // 현재 프레임을 JPG Base64로 저장하고 프리뷰 텍스처를 반환한다.
        public void CaptureCurrentFrame()
        {
            if (!IsWebcamReady)
            {
                CaptureFailed?.Invoke("Webcam is not ready yet.");
                return;
            }

            Texture2D frame = BuildCaptureTexture(webcamTexture);
            if (frame == null)
            {
                CaptureFailed?.Invoke("Failed to read webcam frame.");
                return;
            }

            StoreCapturedFrame(frame);
        }

        public WebCamTexture GetActiveWebcamTexture()
        {
            return webcamTexture;
        }

        public string BuildDeviceDiagnosticReport()
        {
            WebCamDevice[] devices = WebCamTexture.devices;
            StringBuilder report = new StringBuilder();
            report.AppendLine($"Unity detected devices: {devices.Length}");

            for (int i = 0; i < devices.Length; i++)
            {
                report.AppendLine($"[{i}] {devices[i].name} (front={devices[i].isFrontFacing})");
            }

            if (!string.IsNullOrEmpty(activeDeviceName))
            {
                report.AppendLine($"Active device: {activeDeviceName}");
            }

            return report.ToString();
        }

        private IEnumerator StartWebcamPreviewCoroutine()
        {
            yield return EnsureWebcamAuthorization();

#if UNITY_ANDROID || UNITY_IOS
            if (!Application.HasUserAuthorization(UserAuthorization.WebCam))
            {
                WebcamFailed?.Invoke("Webcam permission was denied.");
                webcamStartCoroutine = null;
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

            if (!string.IsNullOrWhiteSpace(manualDeviceName))
            {
                bool opened = false;
                yield return TryOpenWebcam(manualDeviceName.Trim(), result => opened = result);
                if (opened)
                {
                    webcamStartCoroutine = null;
                    yield break;
                }
            }

            if (devices != null && devices.Length > 0)
            {
                string selectedDeviceName = SelectCameraDevice(devices);
                bool opened = false;
                yield return TryOpenWebcam(selectedDeviceName, result => opened = result);
                if (opened)
                {
                    webcamStartCoroutine = null;
                    yield break;
                }
            }

            for (int i = 0; i < FallbackDeviceNames.Length; i++)
            {
                bool opened = false;
                yield return TryOpenWebcam(FallbackDeviceNames[i], result => opened = result);
                if (opened)
                {
                    webcamStartCoroutine = null;
                    yield break;
                }
            }

            bool defaultOpened = false;
            yield return TryOpenWebcam(string.Empty, result => defaultOpened = result);
            if (defaultOpened)
            {
                webcamStartCoroutine = null;
                yield break;
            }

            WebcamFailed?.Invoke(BuildWebcamFailureMessage(devices));
            webcamStartCoroutine = null;
        }

        private static IEnumerator EnsureWebcamAuthorization()
        {
            if (Application.HasUserAuthorization(UserAuthorization.WebCam))
            {
                yield break;
            }

            yield return Application.RequestUserAuthorization(UserAuthorization.WebCam);
        }

        private IEnumerator TryOpenWebcam(string deviceName, Action<bool> onComplete)
        {
            ReleaseWebcamTexture();

            webcamTexture = string.IsNullOrEmpty(deviceName)
                ? new WebCamTexture(webcamWidth, webcamHeight, targetFrameRate)
                : new WebCamTexture(deviceName, webcamWidth, webcamHeight, targetFrameRate);

            activeDeviceName = string.IsNullOrEmpty(deviceName) ? "Default" : deviceName;
            webcamTexture.Play();

            float timeout = streamReadyTimeoutSeconds;
            while (webcamTexture.width <= 16 && timeout > 0f)
            {
                timeout -= Time.unscaledDeltaTime;
                yield return null;
            }

            if (webcamTexture.width > 16)
            {
                Debug.Log(
                    $"[CameraManager] Webcam ready: {activeDeviceName}, " +
                    $"{webcamTexture.width}x{webcamTexture.height}");
                UpdateLiveCameraView();
                onComplete?.Invoke(true);
                yield break;
            }

            Debug.LogWarning($"[CameraManager] Failed to open webcam: {activeDeviceName}");
            ReleaseWebcamTexture();
            onComplete?.Invoke(false);
        }

        private void LogDetectedDevices(WebCamDevice[] devices, int attempt)
        {
            Debug.Log($"[CameraManager] Scan attempt {attempt}: detected {devices.Length} device(s).");

            for (int i = 0; i < devices.Length; i++)
            {
                Debug.Log($"[CameraManager] Device[{i}]: {devices[i].name}");
            }
        }

        private string BuildWebcamFailureMessage(WebCamDevice[] devices)
        {
            if (devices == null || devices.Length == 0)
            {
                return "Unity detected 0 webcams. Start iVCam and allow camera access for Unity in Windows Settings, then press Play again.";
            }

                return "Webcam stream did not become ready. Check iVCam connection and retry.";
        }

        // 이름에 preferredDeviceKeyword(iVCam)가 포함된 장치를 우선 선택한다.
        private string SelectCameraDevice(WebCamDevice[] devices)
        {
            if (!string.IsNullOrEmpty(preferredDeviceKeyword))
            {
                for (int i = 0; i < devices.Length; i++)
                {
                    if (devices[i].name.IndexOf(preferredDeviceKeyword, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return devices[i].name;
                    }
                }
            }

            return devices[0].name;
        }

        private void ReleaseWebcamTexture()
        {
            if (webcamTexture == null)
            {
                return;
            }

            if (webcamTexture.isPlaying)
            {
                webcamTexture.Stop();
            }

            Destroy(webcamTexture);
            webcamTexture = null;
            activeDeviceName = string.Empty;

            if (liveCameraView != null)
            {
                liveCameraView.texture = null;
            }
        }

        private void UpdateLiveCameraView()
        {
            if (liveCameraView == null || webcamTexture == null)
            {
                return;
            }

            liveCameraView.texture = webcamTexture;
            liveCameraView.color = Color.white;

            float rotation = webcamTexture.videoRotationAngle;
            liveCameraView.rectTransform.localEulerAngles = new Vector3(0f, 0f, -rotation);

            // 웹캠 해상도 비율에 맞춰 카드 안에서 늘어나지 않게 표시한다.
            MathMentor.UI.UIManager.ApplyAspectRatio(
                liveCameraView,
                webcamTexture.width,
                webcamTexture.height,
                rotation);
        }

        private Texture2D BuildCaptureTexture(WebCamTexture source)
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

            Texture2D rotatedFrame = RotateTexture(frame, source.videoRotationAngle);
            if (rotatedFrame != frame)
            {
                Destroy(frame);
            }

            if (source.videoVerticallyMirrored)
            {
                rotatedFrame = FlipTextureVertically(rotatedFrame);
            }

            return rotatedFrame;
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

        private static Texture2D RotateTexture(Texture2D source, int rotationAngle)
        {
            if (rotationAngle == 0)
            {
                return source;
            }

            int width = source.width;
            int height = source.height;
            Color[] sourcePixels = source.GetPixels();
            Color[] rotatedPixels;
            int rotatedWidth;
            int rotatedHeight;

            switch (rotationAngle)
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

        private void StoreCapturedFrame(Texture2D frame)
        {
            byte[] imageBytes = frame.EncodeToJPG(85);
            currentImageBase64 = Convert.ToBase64String(imageBytes);

            ReleaseCapturedPreviewTexture();

            capturedPreviewTexture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            capturedPreviewTexture.LoadImage(imageBytes);
            capturedPreviewTexture.Apply(false, false);

            Destroy(frame);
            ImageCaptured?.Invoke(currentImageBase64, capturedPreviewTexture);
        }

        private void ReleaseCapturedPreviewTexture()
        {
            if (capturedPreviewTexture == null)
            {
                return;
            }

            Destroy(capturedPreviewTexture);
            capturedPreviewTexture = null;
        }
    }
}
