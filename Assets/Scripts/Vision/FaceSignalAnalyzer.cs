using System.Collections;
using System.Collections.Generic;
using System.IO;
using MathMentor.Camera;
using MathMentor.Utils;
using Mediapipe;
using Mediapipe.Tasks.Vision.Core;
using Mediapipe.Tasks.Vision.FaceLandmarker;
using TMPro;
using UnityEngine;

namespace MathMentor.Vision
{
    // Face WebCamTexture를 MediaPipe FaceLandmarker로 분석해
    // looking_at_paper / looking_away / face_missing / unknown 신호를 만든다.
    // 얼굴 JPEG는 외부로 보내지 않는다.
    public class FaceSignalAnalyzer : MonoBehaviour
    {
        private const string DefaultModelRelativePath = "MediaPipe/face_landmarker_v2.bytes";

        // MediaPipe Face Landmarker landmark indices
        private const int NoseTipIndex = 1;
        private const int LeftEyeIndex = 33;
        private const int RightEyeIndex = 263;

        [Header("Dependencies")]
        [SerializeField] private DualCameraManager dualCameraManager;
        [SerializeField] private TextMeshProUGUI debugLabel;

        [Header("Sampling")]
        [SerializeField] [Range(2f, 8f)] private float analysisFps = 4f;
        [SerializeField] [Range(0.5f, 3f)] private float aggregateWindowSeconds = 1.5f;

        [Header("Frame orientation (MediaPipe/Unity webcam)")]
        [Tooltip("Unity WebCamTexture / MediaPipe 입력 시 세로 뒤집기. Windows에선 보통 true.")]
        [SerializeField] private bool flipVertically = true;
        [Tooltip("셀카/미러 뷰일 때 가로 뒤집기. Face 캠이 mirror면 true.")]
        [SerializeField] private bool flipHorizontally = true;

        [Header("Head Heuristics (eye-distance normalized, relative to neutral)")]
        [SerializeField] private float lookDownPitchDelta = 0.08f;
        [SerializeField] private float lookAwayYawDelta = 0.18f;
        [SerializeField] private float lookUpPitchDelta = 0.08f;

        [Header("Calibration")]
        [Tooltip("얼굴이 잡힌 뒤 이 시간 동안의 자세를 중립으로 잡는다. 그동안에도 신호는 나온다.")]
        [SerializeField] private float calibrationSeconds = 2f;

        [Header("Detection dropout")]
        [SerializeField] private float faceMissingHoldSeconds = 1.5f;

        [Header("Debug")]
        [SerializeField] private bool logSignalChanges = true;
        [SerializeField] private bool logEverySample;
        [SerializeField] private float heartbeatLogSeconds = 2f;

        private FaceLandmarker faceLandmarker;
        private Texture2D frameTexture;
        private RenderTexture blitRt;
        private readonly Queue<TimedSignal> recentSignals = new Queue<TimedSignal>();
        private Coroutine analysisLoop;
        private string lastLoggedSignal = string.Empty;
        private bool isReady;
        private long nextTimestampMs = 1;
        private float currentSignalSinceTime = -1f;

        private bool isCalibrated;
        private int calibrationSamples;
        private float calibrationPitchSum;
        private float calibrationYawSum;
        private float neutralPitch = 0.45f;
        private float neutralYaw;

        private string lastDetectedPose = StudentStateTags.Unknown;
        private float lastDetectedTime = -999f;
        private float lastHeartbeatLogTime = -999f;
        private int detectHitCount;
        private int detectMissCount;
        private bool lastDetected;

        public string CurrentSignal { get; private set; } = StudentStateTags.Unknown;
        public float Confidence { get; private set; }
        public bool IsReady => isReady;
        public string LastRawSignal { get; private set; } = StudentStateTags.Unknown;
        public float LastPitch { get; private set; }
        public float LastYaw { get; private set; }

        // CurrentSignal이 바뀌지 않고 유지된 시간(초).
        public float StableDurationSeconds =>
            currentSignalSinceTime < 0f
                ? 0f
                : Time.realtimeSinceStartup - currentSignalSinceTime;

        private struct TimedSignal
        {
            public string Signal;
            public float Time;
        }

        private void Awake()
        {
            if (dualCameraManager == null)
            {
                dualCameraManager = GetComponent<DualCameraManager>();
            }

            if (dualCameraManager == null)
            {
                dualCameraManager = FindFirstObjectByType<DualCameraManager>();
            }
        }

        private void OnEnable()
        {
            analysisLoop = StartCoroutine(AnalysisLoop());
        }

        private void OnDisable()
        {
            if (analysisLoop != null)
            {
                StopCoroutine(analysisLoop);
                analysisLoop = null;
            }
        }

        private void OnDestroy()
        {
            DisposeLandmarker();
            ReleaseFrameBuffers();
        }

        private IEnumerator AnalysisLoop()
        {
            yield return EnsureLandmarkerReady();
            if (!isReady)
            {
                CurrentSignal = StudentStateTags.Unknown;
                UpdateDebugLabel();
                yield break;
            }

            // Face 웹캠이 뜰 때까지 대기 (그 전에는 face_missing 스팸하지 않음)
            float waitDeadline = Time.realtimeSinceStartup + 20f;
            while (enabled && !IsFaceCamReady())
            {
                CurrentSignal = StudentStateTags.Unknown;
                LastRawSignal = StudentStateTags.Unknown;
                UpdateDebugLabel();
                if (Time.realtimeSinceStartup > waitDeadline)
                {
                    MmLog.Warn(LogChannel.Face, "[FaceSignalAnalyzer] Face webcam not ready after 20s.");
                    break;
                }

                yield return new WaitForSeconds(0.25f);
            }

            if (IsFaceCamReady())
            {
                MmLog.Log(LogChannel.Face, 
                    $"[FaceSignalAnalyzer] Face webcam ready: {dualCameraManager.FaceDeviceName} " +
                    $"{dualCameraManager.FaceWebcamTexture.width}x{dualCameraManager.FaceWebcamTexture.height} " +
                    $"mirroredV={dualCameraManager.FaceWebcamTexture.videoVerticallyMirrored} " +
                    $"rot={dualCameraManager.FaceWebcamTexture.videoRotationAngle}");
            }

            float interval = 1f / Mathf.Max(1f, analysisFps);
            WaitForSeconds wait = new WaitForSeconds(interval);

            while (enabled)
            {
                SampleOnce();
                AggregateSignals();
                MaybeHeartbeatLog();
                UpdateDebugLabel();
                yield return wait;
            }
        }

        private IEnumerator EnsureLandmarkerReady()
        {
            string modelPath = Path.Combine(Application.streamingAssetsPath, DefaultModelRelativePath);
            if (!File.Exists(modelPath))
            {
                MmLog.Error(
                    "[FaceSignalAnalyzer] Model not found: " + modelPath +
                    ". Expected Assets/StreamingAssets/MediaPipe/face_landmarker_v2.bytes");
                isReady = false;
                yield break;
            }

            byte[] modelBytes;
            try
            {
                modelBytes = File.ReadAllBytes(modelPath);
            }
            catch (System.Exception ex)
            {
                MmLog.Error("[FaceSignalAnalyzer] Failed to read model: " + ex.Message);
                isReady = false;
                yield break;
            }

            yield return null;

            try
            {
                var options = new FaceLandmarkerOptions(
                    new Mediapipe.Tasks.Core.BaseOptions(
                        Mediapipe.Tasks.Core.BaseOptions.Delegate.CPU,
                        modelAssetBuffer: modelBytes),
                    runningMode: RunningMode.VIDEO,
                    numFaces: 1,
                    minFaceDetectionConfidence: 0.3f,
                    minFacePresenceConfidence: 0.3f,
                    minTrackingConfidence: 0.3f,
                    outputFaceBlendshapes: false,
                    outputFaceTransformationMatrixes: false);

                faceLandmarker = FaceLandmarker.CreateFromOptions(options);
                isReady = true;
                MmLog.Log(LogChannel.Face, "[FaceSignalAnalyzer] FaceLandmarker ready (CPU, VIDEO mode).");
            }
            catch (System.Exception ex)
            {
                MmLog.Error("[FaceSignalAnalyzer] Failed to create FaceLandmarker: " + ex.Message);
                isReady = false;
            }
        }

        private bool IsFaceCamReady()
        {
            return dualCameraManager != null && dualCameraManager.IsFaceReady;
        }

        private void SampleOnce()
        {
            if (!isReady || faceLandmarker == null || dualCameraManager == null)
            {
                EnqueueSignal(StudentStateTags.Unknown);
                return;
            }

            WebCamTexture faceCam = dualCameraManager.FaceWebcamTexture;
            if (faceCam == null || !faceCam.isPlaying || faceCam.width < 16)
            {
                EnqueueSignal(StudentStateTags.Unknown);
                return;
            }

            try
            {
                CopyWebcamFrame(faceCam);

                using Image image = new Image(ImageFormat.Types.Format.Srgba, frameTexture);
                var result = FaceLandmarkerResult.Alloc(1);
                long timestampMs = System.Math.Max(
                    nextTimestampMs,
                    (long)(Time.realtimeSinceStartup * 1000f));
                bool detected = faceLandmarker.TryDetectForVideo(
                    image,
                    timestampMs,
                    null,
                    ref result);
                nextTimestampMs = timestampMs + 1;

                bool hasLandmarks =
                    detected &&
                    result.faceLandmarks != null &&
                    result.faceLandmarks.Count > 0 &&
                    result.faceLandmarks[0].landmarks != null &&
                    result.faceLandmarks[0].landmarks.Count > RightEyeIndex;

                lastDetected = hasLandmarks;
                if (hasLandmarks)
                {
                    detectHitCount++;
                }
                else
                {
                    detectMissCount++;
                }

                if (!hasLandmarks)
                {
                    LastPitch = 0f;
                    LastYaw = 0f;

                    // 고개를 숙이면 검출이 자주 끊긴다. 직전에 종이를 보고 있었다면 잠시 유지.
                    if (lastDetectedPose == StudentStateTags.LookingAtPaper &&
                        Time.realtimeSinceStartup - lastDetectedTime < faceMissingHoldSeconds)
                    {
                        LastRawSignal = StudentStateTags.LookingAtPaper;
                        EnqueueSignal(StudentStateTags.LookingAtPaper);
                    }
                    else
                    {
                        LastRawSignal = StudentStateTags.FaceMissing;
                        EnqueueSignal(StudentStateTags.FaceMissing);
                    }
                    return;
                }

                string raw = ClassifyFromLandmarks(result.faceLandmarks[0].landmarks);
                LastRawSignal = raw;
                if (raw == StudentStateTags.LookingAtPaper || raw == StudentStateTags.LookingAway)
                {
                    lastDetectedPose = raw;
                    lastDetectedTime = Time.realtimeSinceStartup;
                }

                EnqueueSignal(raw);

                if (logEverySample)
                {
                    MmLog.Log(LogChannel.Face, 
                        $"[FaceSignalAnalyzer] raw={raw} pitch={LastPitch:F3} yaw={LastYaw:F3} " +
                        $"calibrated={isCalibrated} neutralP={neutralPitch:F3} neutralY={neutralYaw:F3}");
                }
            }
            catch (System.Exception ex)
            {
                MmLog.Warn(LogChannel.Face, "[FaceSignalAnalyzer] Sample failed: " + ex.Message);
                EnqueueSignal(StudentStateTags.Unknown);
            }
        }

        private void CopyWebcamFrame(WebCamTexture faceCam)
        {
            // MediaPipe 샘플과 동일: Blit으로 방향 보정 후 CPU Texture2D로 읽기
            EnsureBlitRt(faceCam.width, faceCam.height);
            EnsureFrameTexture(faceCam.width, faceCam.height);

            Vector2 scale = new Vector2(
                flipHorizontally ? -1f : 1f,
                flipVertically ? -1f : 1f);
            Vector2 offset = new Vector2(
                flipHorizontally ? 1f : 0f,
                flipVertically ? 1f : 0f);

            Graphics.Blit(faceCam, blitRt, scale, offset);

            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = blitRt;
            frameTexture.ReadPixels(new UnityEngine.Rect(0, 0, blitRt.width, blitRt.height), 0, 0);
            frameTexture.Apply(false, false);
            RenderTexture.active = previous;
        }

        private string ClassifyFromLandmarks(List<Mediapipe.Tasks.Components.Containers.NormalizedLandmark> landmarks)
        {
            var nose = landmarks[NoseTipIndex];
            var leftEye = landmarks[LeftEyeIndex];
            var rightEye = landmarks[RightEyeIndex];

            float eyeMidX = (leftEye.x + rightEye.x) * 0.5f;
            float eyeMidY = (leftEye.y + rightEye.y) * 0.5f;
            float eyeDist = Mathf.Sqrt(
                (rightEye.x - leftEye.x) * (rightEye.x - leftEye.x) +
                (rightEye.y - leftEye.y) * (rightEye.y - leftEye.y));
            if (eyeDist < 0.01f)
            {
                LastPitch = 0f;
                LastYaw = 0f;
                return StudentStateTags.Unknown;
            }

            float pitchRatio = (nose.y - eyeMidY) / eyeDist;
            float yawRatio = (nose.x - eyeMidX) / eyeDist;

            // 얼굴이 잡히는 동안만 중립을 모은다. 그동안에도 delta로 신호는 바로 낸다.
            if (!isCalibrated)
            {
                calibrationPitchSum += pitchRatio;
                calibrationYawSum += yawRatio;
                calibrationSamples++;

                // 진행 중인 평균을 임시 중립으로 사용 (첫 샘플부터 신호 가능)
                neutralPitch = calibrationPitchSum / calibrationSamples;
                neutralYaw = calibrationYawSum / calibrationSamples;

                int needed = Mathf.Max(3, Mathf.RoundToInt(calibrationSeconds * analysisFps));
                if (calibrationSamples >= needed)
                {
                    isCalibrated = true;
                    MmLog.Log(LogChannel.Face, 
                        $"[FaceSignalAnalyzer] Calibrated neutral: pitch={neutralPitch:F3} yaw={neutralYaw:F3} " +
                        $"({calibrationSamples} face samples)");
                }
            }

            float pitchDelta = pitchRatio - neutralPitch;
            float yawDelta = yawRatio - neutralYaw;
            LastPitch = pitchDelta;
            LastYaw = yawDelta;

            if (Mathf.Abs(yawDelta) >= lookAwayYawDelta)
            {
                return StudentStateTags.LookingAway;
            }

            if (pitchDelta >= lookDownPitchDelta)
            {
                return StudentStateTags.LookingAtPaper;
            }

            if (pitchDelta <= -lookUpPitchDelta)
            {
                return StudentStateTags.LookingAway;
            }

            // 정면(캘리브 자세) = 종이가 아니라 카메라/튜터 쪽을 보는 중으로 본다.
            return StudentStateTags.LookingAway;
        }

        [ContextMenu("Recalibrate Neutral Pose")]
        public void RecalibrateNeutralPose()
        {
            isCalibrated = false;
            calibrationSamples = 0;
            calibrationPitchSum = 0f;
            calibrationYawSum = 0f;
            MmLog.Log(LogChannel.Face, "[FaceSignalAnalyzer] Recalibrating: 카메라를 정면으로 보고 2초 유지하세요.");
        }

        [ContextMenu("Toggle Flip Vertically")]
        private void ToggleFlipVertically()
        {
            flipVertically = !flipVertically;
            MmLog.Log(LogChannel.Face, $"[FaceSignalAnalyzer] flipVertically={flipVertically}");
        }

        [ContextMenu("Toggle Flip Horizontally")]
        private void ToggleFlipHorizontally()
        {
            flipHorizontally = !flipHorizontally;
            MmLog.Log(LogChannel.Face, $"[FaceSignalAnalyzer] flipHorizontally={flipHorizontally}");
        }

        private void EnqueueSignal(string signal)
        {
            recentSignals.Enqueue(new TimedSignal
            {
                Signal = signal,
                Time = Time.realtimeSinceStartup
            });

            float cutoff = Time.realtimeSinceStartup - aggregateWindowSeconds;
            while (recentSignals.Count > 0 && recentSignals.Peek().Time < cutoff)
            {
                recentSignals.Dequeue();
            }
        }

        private void AggregateSignals()
        {
            if (recentSignals.Count == 0)
            {
                CurrentSignal = StudentStateTags.Unknown;
                Confidence = 0f;
                return;
            }

            int lookingPaper = 0;
            int lookingAway = 0;
            int faceMissing = 0;
            int unknown = 0;
            int total = 0;

            foreach (TimedSignal sample in recentSignals)
            {
                total++;
                switch (sample.Signal)
                {
                    case StudentStateTags.LookingAtPaper:
                        lookingPaper++;
                        break;
                    case StudentStateTags.LookingAway:
                        lookingAway++;
                        break;
                    case StudentStateTags.FaceMissing:
                        faceMissing++;
                        break;
                    default:
                        unknown++;
                        break;
                }
            }

            int bestCount = lookingPaper;
            string best = StudentStateTags.LookingAtPaper;
            if (lookingAway > bestCount)
            {
                bestCount = lookingAway;
                best = StudentStateTags.LookingAway;
            }

            if (faceMissing > bestCount)
            {
                bestCount = faceMissing;
                best = StudentStateTags.FaceMissing;
            }

            if (unknown > bestCount)
            {
                bestCount = unknown;
                best = StudentStateTags.Unknown;
            }

            if (best != CurrentSignal || currentSignalSinceTime < 0f)
            {
                currentSignalSinceTime = Time.realtimeSinceStartup;
            }

            CurrentSignal = best;
            Confidence = total > 0 ? (float)bestCount / total : 0f;

            if (logSignalChanges && CurrentSignal != lastLoggedSignal)
            {
                lastLoggedSignal = CurrentSignal;
                MmLog.Log(LogChannel.Face, 
                    $"[FaceSignalAnalyzer] signal={CurrentSignal} conf={Confidence:F2} " +
                    $"stable={StableDurationSeconds:F1}s pitch={LastPitch:F3} yaw={LastYaw:F3} " +
                    $"detected={lastDetected} window={recentSignals.Count}");
            }
        }

        private void MaybeHeartbeatLog()
        {
            if (heartbeatLogSeconds <= 0f)
            {
                return;
            }

            if (Time.realtimeSinceStartup - lastHeartbeatLogTime < heartbeatLogSeconds)
            {
                return;
            }

            lastHeartbeatLogTime = Time.realtimeSinceStartup;
            int total = detectHitCount + detectMissCount;
            float hitRate = total > 0 ? (float)detectHitCount / total : 0f;
            MmLog.Log(LogChannel.Face, 
                $"[FaceSignalAnalyzer] heartbeat signal={CurrentSignal} detected={lastDetected} " +
                $"hitRate={hitRate:P0} ({detectHitCount}/{total}) " +
                $"pitch={LastPitch:F3} yaw={LastYaw:F3} calibrated={isCalibrated} " +
                $"flipV={flipVertically} flipH={flipHorizontally}");
            detectHitCount = 0;
            detectMissCount = 0;
        }

        private void EnsureFrameTexture(int width, int height)
        {
            if (frameTexture != null && frameTexture.width == width && frameTexture.height == height)
            {
                return;
            }

            if (frameTexture != null)
            {
                Destroy(frameTexture);
            }

            frameTexture = new Texture2D(width, height, TextureFormat.RGBA32, false);
        }

        private void EnsureBlitRt(int width, int height)
        {
            if (blitRt != null && blitRt.width == width && blitRt.height == height)
            {
                return;
            }

            if (blitRt != null)
            {
                blitRt.Release();
                Destroy(blitRt);
            }

            blitRt = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32);
            blitRt.Create();
        }

        private void UpdateDebugLabel()
        {
            if (debugLabel == null)
            {
                return;
            }

            if (!isReady)
            {
                debugLabel.text = "signal: (analyzer not ready)";
            }
            else if (!IsFaceCamReady())
            {
                debugLabel.text = "signal: (waiting face cam)";
            }
            else if (!isCalibrated)
            {
                debugLabel.text = $"signal: {CurrentSignal} (calib {calibrationSamples})";
            }
            else
            {
                debugLabel.text = $"signal: {CurrentSignal} ({Confidence:P0})";
            }
        }

        private void ReleaseFrameBuffers()
        {
            if (frameTexture != null)
            {
                Destroy(frameTexture);
                frameTexture = null;
            }

            if (blitRt != null)
            {
                blitRt.Release();
                Destroy(blitRt);
                blitRt = null;
            }
        }

        private void DisposeLandmarker()
        {
            if (faceLandmarker == null)
            {
                return;
            }

            faceLandmarker.Close();
            faceLandmarker = null;
            isReady = false;
        }
    }
}
