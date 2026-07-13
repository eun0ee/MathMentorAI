using System;
using System.IO;
using UnityEngine;

namespace MathMentor.Audio
{
    // 마이크 녹음을 담당한다. iVCam 마이크를 우선 탐색하고, 없으면 기본 장치를 사용한다.
    public class AudioInputManager : MonoBehaviour
    {
        private static readonly string[] PreferredDeviceKeywords =
        {
            "iVCam",
            "e2eSoft"
        };

        private const int DefaultSampleRate = 16000;
        private const int MaxRecordingSeconds = 60;

        [Header("Recording Settings")]
        [SerializeField] private int sampleRate = DefaultSampleRate;
        [SerializeField] private int maxRecordSeconds = MaxRecordingSeconds;

        private AudioClip recordedClip;
        private string activeDeviceName;
        private bool isRecording;
        private float recordingStartTime;

        public bool IsRecording => isRecording;
        public bool HasRecordedAudio => recordedClip != null;
        public string ActiveDeviceName => activeDeviceName;

        public event Action RecordingStarted;
        public event Action<float> RecordingStopped;
        public event Action<string> RecordingFailed;

        private void OnDestroy()
        {
            StopRecordingInternal();
            ReleaseRecordedClip();
        }

        // 녹음을 시작한다. 이미 녹음 중이면 무시한다.
        public void StartRecording()
        {
            if (isRecording)
            {
                return;
            }

            string deviceName = SelectMicrophoneDevice();
            if (deviceName == null)
            {
                RecordingFailed?.Invoke("No microphone device found.");
                return;
            }

            ReleaseRecordedClip();

            activeDeviceName = deviceName;
            recordedClip = Microphone.Start(activeDeviceName, false, maxRecordSeconds, sampleRate);

            if (recordedClip == null)
            {
                RecordingFailed?.Invoke($"Failed to start microphone: {activeDeviceName}");
                return;
            }

            isRecording = true;
            recordingStartTime = Time.realtimeSinceStartup;
            Debug.Log($"[AudioInputManager] Recording started on: {activeDeviceName}");
            RecordingStarted?.Invoke();
        }

        // 녹음을 중지하고 클립을 저장한다.
        public void StopRecording()
        {
            if (!isRecording)
            {
                return;
            }

            float duration = StopRecordingInternal();
            Debug.Log($"[AudioInputManager] Recording stopped. Duration: {duration:F2}s");
            RecordingStopped?.Invoke(duration);
        }

        // 녹음된 오디오를 Base64로 인코딩한 WAV 문자열로 반환한다.
        public string GetRecordedAudioBase64()
        {
            if (recordedClip == null)
            {
                return string.Empty;
            }

            byte[] wavBytes = ConvertToWav(recordedClip);
            return Convert.ToBase64String(wavBytes);
        }

        // 녹음 데이터를 비운다. 전송 후 호출하여 다음 턴에 중복 전송을 방지한다.
        public void ClearRecordedAudio()
        {
            ReleaseRecordedClip();
        }

        // 감지된 마이크 장치 목록을 로그로 출력한다.
        public string BuildDeviceDiagnosticReport()
        {
            string[] devices = Microphone.devices;
            System.Text.StringBuilder report = new System.Text.StringBuilder();
            report.AppendLine($"[AudioInputManager] Detected microphones: {devices.Length}");

            for (int i = 0; i < devices.Length; i++)
            {
                report.AppendLine($"  [{i}] {devices[i]}");
            }

            if (!string.IsNullOrEmpty(activeDeviceName))
            {
                report.AppendLine($"  Active device: {activeDeviceName}");
            }

            return report.ToString();
        }

        // iVCam 키워드가 포함된 장치를 우선 선택한다.
        private static string SelectMicrophoneDevice()
        {
            string[] devices = Microphone.devices;
            if (devices.Length == 0)
            {
                return null;
            }

            for (int k = 0; k < PreferredDeviceKeywords.Length; k++)
            {
                string keyword = PreferredDeviceKeywords[k];
                for (int i = 0; i < devices.Length; i++)
                {
                    if (devices[i].IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return devices[i];
                    }
                }
            }

            return devices[0];
        }

        private float StopRecordingInternal()
        {
            if (!isRecording)
            {
                return 0f;
            }

            int lastPosition = Microphone.GetPosition(activeDeviceName);
            Microphone.End(activeDeviceName);
            isRecording = false;

            float duration = Time.realtimeSinceStartup - recordingStartTime;

            if (recordedClip != null && lastPosition > 0)
            {
                recordedClip = TrimClip(recordedClip, lastPosition);
            }

            return duration;
        }

        // 녹음된 샘플 길이만큼 클립을 잘라낸다.
        private AudioClip TrimClip(AudioClip original, int sampleCount)
        {
            if (original == null || sampleCount <= 0)
            {
                return original;
            }

            int channels = original.channels;
            float[] samples = new float[sampleCount * channels];
            original.GetData(samples, 0);

            AudioClip trimmed = AudioClip.Create(
                "TrimmedRecording",
                sampleCount,
                channels,
                original.frequency,
                false);
            trimmed.SetData(samples, 0);

            Destroy(original);
            return trimmed;
        }

        private void ReleaseRecordedClip()
        {
            if (recordedClip == null)
            {
                return;
            }

            Destroy(recordedClip);
            recordedClip = null;
        }

        // AudioClip을 WAV 바이트 배열로 변환한다.
        private static byte[] ConvertToWav(AudioClip clip)
        {
            int sampleCount = clip.samples;
            int channels = clip.channels;
            int frequency = clip.frequency;

            float[] samples = new float[sampleCount * channels];
            clip.GetData(samples, 0);

            using MemoryStream stream = new MemoryStream();
            using BinaryWriter writer = new BinaryWriter(stream);

            int byteRate = frequency * channels * 2;
            int blockAlign = channels * 2;
            int subChunk2Size = sampleCount * channels * 2;

            // RIFF 헤더
            writer.Write(new char[] { 'R', 'I', 'F', 'F' });
            writer.Write(36 + subChunk2Size);
            writer.Write(new char[] { 'W', 'A', 'V', 'E' });

            // fmt 서브청크
            writer.Write(new char[] { 'f', 'm', 't', ' ' });
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)channels);
            writer.Write(frequency);
            writer.Write(byteRate);
            writer.Write((short)blockAlign);
            writer.Write((short)16);

            // data 서브청크
            writer.Write(new char[] { 'd', 'a', 't', 'a' });
            writer.Write(subChunk2Size);

            // PCM 샘플 쓰기
            for (int i = 0; i < samples.Length; i++)
            {
                float sample = Mathf.Clamp(samples[i], -1f, 1f);
                short pcmSample = (short)(sample * short.MaxValue);
                writer.Write(pcmSample);
            }

            return stream.ToArray();
        }
    }
}
