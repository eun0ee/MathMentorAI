using UnityEngine;

namespace MathMentor.Utils
{
    // 종이 변경 판별 v2.
    // 고정 ROI crop / 그레이 다운샘플/블러 / SSIM + 잉크(필기) 마스크 델타 / 지속성(히스테리시스)
    // / Changed / Unchanged / Uncertain.
    // 정책: Changed/Uncertain은 전송(fail-open), Unchanged만 JPEG 생략.
    public enum PaperChangeVerdict
    {
        Changed,
        Unchanged,
        Uncertain
    }

    public class PaperChangeDetector
    {
        // 작은 손글씨(숫자 한두 개)도 잡히도록 해상도를 올림 (96x72 / 192x144).
        private const int SampleWidth = 192;
        private const int SampleHeight = 144;
        private const int BlockSize = 12;
        // SSIM이 높아도 국소 블록이 이만큼 변하면 "작은 필기 가능" / Uncertain(전송).
        private const int MinChangedBlocksForUncertain = 2;

        // v1 호환 기본값 (MAD/블록은 ROI 샘플 기준 보조 진단으로 유지).
        private const float DefaultGlobalThreshold = 0.085f;
        private const float DefaultBlockThreshold = 0.10f;
        private const float DefaultChangedBlockRatio = 0.18f;

        // v2 기본값.
        private const float DefaultSsimHigh = 0.97f;   // 이 이상이면 unchanged 후보
        private const float DefaultSsimLow = 0.92f;    // 이 이하이면 changed 후보 (필기 조금도 Changed로)
        private const float DefaultInkChangeDelta = 0.01f; // 잉크 비율 증가가 이만큼이면 필기로 본다
        private const byte DefaultInkLumaThreshold = 110; // 이보다 어두우면 잉크로 간주

        private float globalThreshold;
        private float blockThreshold;
        private float changedBlockRatioRequired;

        private float ssimHigh;
        private float ssimLow;
        private float inkChangeDelta;
        private byte inkLumaThreshold;

        // 정규화 ROI (0~1). 기본 거의 전체(가장자리 5% 잘라 웹캠 비네팅/손 가림 완화).
        private Rect roi = new Rect(0.05f, 0.05f, 0.9f, 0.9f);

        private byte[] lastSample;
        private float lastInkRatio = -1f;
        private bool hasBaseline;

        // 지속성: 직전 verdict를 기억해 한 번 튀는 경계값은 완화한다.
        private PaperChangeVerdict previousVerdict = PaperChangeVerdict.Unchanged;
        private bool hasPreviousVerdict;

        public PaperChangeDetector(
            float globalThreshold = DefaultGlobalThreshold,
            float blockThreshold = DefaultBlockThreshold,
            float changedBlockRatioRequired = DefaultChangedBlockRatio)
        {
            this.globalThreshold = Mathf.Clamp01(globalThreshold);
            this.blockThreshold = Mathf.Clamp01(blockThreshold);
            this.changedBlockRatioRequired = Mathf.Clamp01(changedBlockRatioRequired);

            ssimHigh = DefaultSsimHigh;
            ssimLow = DefaultSsimLow;
            inkChangeDelta = DefaultInkChangeDelta;
            inkLumaThreshold = DefaultInkLumaThreshold;
        }

        public bool HasBaseline => hasBaseline;
        public float Threshold => globalThreshold;
        public float LastMeanAbsDiff { get; private set; } = -1f;
        public float LastChangedBlockRatio { get; private set; } = -1f;
        public bool LastChanged { get; private set; }
        public string LastReason { get; private set; } = string.Empty;

        // v2 진단값.
        public float LastSsim { get; private set; } = -1f;
        public float LastInkDelta { get; private set; } = -1f;
        // baseline 대비 잉크 비율 증가(+면 필기가 늘음). Abs가 아닌 signed.
        public float LastInkGrowth { get; private set; }
        public PaperChangeVerdict LastVerdict { get; private set; } = PaperChangeVerdict.Unchanged;

        // Inspector 값 주입 (ConversationManager에서 호출).
        public void Configure(
            Rect normalizedRoi,
            float ssimHighThreshold,
            float ssimLowThreshold,
            float inkChangeDeltaThreshold,
            byte inkLumaThresholdValue,
            float globalThresholdValue,
            float blockThresholdValue,
            float changedBlockRatioValue)
        {
            roi = ClampRoi(normalizedRoi);
            ssimLow = Mathf.Clamp01(Mathf.Min(ssimLowThreshold, ssimHighThreshold));
            ssimHigh = Mathf.Clamp01(Mathf.Max(ssimLowThreshold, ssimHighThreshold));
            inkChangeDelta = Mathf.Clamp01(inkChangeDeltaThreshold);
            inkLumaThreshold = inkLumaThresholdValue;
            globalThreshold = Mathf.Clamp01(globalThresholdValue);
            blockThreshold = Mathf.Clamp01(blockThresholdValue);
            changedBlockRatioRequired = Mathf.Clamp01(changedBlockRatioValue);
        }

        // v1 호환: Unchanged가 아니면 "보낼 만한 변경"으로 본다 (Uncertain 포함 / fail-open).
        public bool HasMeaningfulChange(Texture2D current)
        {
            return Evaluate(current) != PaperChangeVerdict.Unchanged;
        }

        public PaperChangeVerdict Evaluate(Texture2D current)
        {
            LastMeanAbsDiff = -1f;
            LastChangedBlockRatio = -1f;
            LastSsim = -1f;
            LastInkDelta = -1f;
            LastInkGrowth = 0f;
            LastChanged = false;
            LastReason = string.Empty;

            if (current == null)
            {
                LastReason = "current_null";
                LastVerdict = PaperChangeVerdict.Unchanged;
                LastChanged = false;
                return LastVerdict;
            }

            byte[] sample = BuildNormalizedSample(current, out float inkRatio);

            if (!hasBaseline || lastSample == null || lastSample.Length != sample.Length)
            {
                LastChanged = true;
                LastVerdict = PaperChangeVerdict.Changed;
                LastReason = "no_baseline_first_send";
                LastInkDelta = 0f;
                LastInkGrowth = 0f;
                MmLog.Log(LogChannel.Paper, "[PaperChangeDetector] No baseline yet / Changed (will send image).");
                return LastVerdict;
            }

            LastMeanAbsDiff = MeanAbsoluteDifference(lastSample, sample);
            LastChangedBlockRatio = ComputeChangedBlockRatio(
                lastSample, sample, out int changedBlocks, out int totalBlocks, out int sensitiveBlocks);
            LastSsim = ComputeSsim(lastSample, sample);
            LastInkGrowth = lastInkRatio < 0f ? 0f : (inkRatio - lastInkRatio);
            LastInkDelta = Mathf.Abs(LastInkGrowth);

            PaperChangeVerdict raw = FuseVerdict(LastSsim, LastInkGrowth, LastChangedBlockRatio, sensitiveBlocks);
            PaperChangeVerdict stabilized = ApplyPersistence(raw);

            // Evaluate마다 직전 verdict 갱신 (Paper Check 반복 시 히스테리시스가 먹히도록).
            previousVerdict = stabilized;
            hasPreviousVerdict = true;

            LastVerdict = stabilized;
            LastChanged = stabilized != PaperChangeVerdict.Unchanged;
            LastReason = BuildReason(raw, stabilized, sensitiveBlocks);

            MmLog.Log(LogChannel.Paper, 
                $"[PaperChangeDetector] ssim={LastSsim:F4}(low {ssimLow:F2}/high {ssimHigh:F2}) " +
                $"inkGrowth={LastInkGrowth:+0.0000;-0.0000} (need>={inkChangeDelta:F4}) " +
                $"MAD={LastMeanAbsDiff:F4} blocks={changedBlocks}/{totalBlocks} sensitive={sensitiveBlocks} " +
                $"ratio={LastChangedBlockRatio:F3} raw={raw} verdict={LastVerdict} reason={LastReason}");
            return LastVerdict;
        }

        private PaperChangeVerdict FuseVerdict(
            float ssim, float inkGrowth, float changedBlockRatio, int sensitiveBlocks)
        {
            // 필기가 늘었는지(+). 조명만 변하면 inkGrowth≈0에 가깝다.
            bool inkWroteMore = inkGrowth >= inkChangeDelta;
            bool blocksHot = changedBlockRatio >= changedBlockRatioRequired;
            // 전체적으론 거의 같아도 민감 블록(절반 임계) 몇 개가 튀면 "숫자 한두 개 새로 씀" 가능성.
            bool smallLocalChange = sensitiveBlocks >= MinChangedBlocksForUncertain;

            if (ssim <= ssimLow)
            {
                return PaperChangeVerdict.Changed;
            }

            // 필기가 명확히 늘었으면 SSIM이 애매/높아도 Changed.
            // (빈 종이 baseline 대비 한 줄만 써도 SSIM은 0.93~0.96에 자주 머무름)
            if (inkWroteMore)
            {
                return PaperChangeVerdict.Changed;
            }

            if (ssim >= ssimHigh)
            {
                // 거의 동일. 국소 블록이 조금이라도 튀면 Uncertain(전송) - 답 한 개 놓치면
                // AI가 종이를 못 본 채 답변해 오답 판정 사고가 나므로 fail-open.
                return smallLocalChange ? PaperChangeVerdict.Uncertain : PaperChangeVerdict.Unchanged;
            }

            // SSIM 중간대: 블록 변화가 있으면 Changed, 없으면 조명/노이즈 / Uncertain.
            if (blocksHot)
            {
                return PaperChangeVerdict.Changed;
            }

            return PaperChangeVerdict.Uncertain;
        }

        // 한 번만 튀는 경계값 완화: 직전이 Unchanged인데 이번이 Uncertain이면 그대로 Uncertain(전송)
        // 유지하되, Changed는 항상 신뢰(놓치면 튜터링이 깨지므로).
        private PaperChangeVerdict ApplyPersistence(PaperChangeVerdict raw)
        {
            if (!hasPreviousVerdict)
            {
                return raw;
            }

            // Changed는 즉시 신뢰. Uncertain/Unchanged 사이 진동만 안정화.
            if (raw == PaperChangeVerdict.Changed)
            {
                return raw;
            }

            // 직전이 Changed였고 이번이 Uncertain이면, 연속 편집 중일 수 있어 Uncertain 유지(전송).
            if (previousVerdict == PaperChangeVerdict.Changed && raw == PaperChangeVerdict.Uncertain)
            {
                return PaperChangeVerdict.Uncertain;
            }

            return raw;
        }

        private string BuildReason(
            PaperChangeVerdict raw,
            PaperChangeVerdict stabilized,
            int sensitiveBlocks)
        {
            string baseReason;
            if (LastSsim <= ssimLow)
            {
                baseReason = "ssim_low_changed";
            }
            else if (LastInkGrowth >= inkChangeDelta)
            {
                baseReason = "ink_grew_changed";
            }
            else if (LastSsim >= ssimHigh)
            {
                baseReason = sensitiveBlocks >= MinChangedBlocksForUncertain
                    ? "ssim_high_local_uncertain"
                    : "ssim_high_unchanged";
            }
            else
            {
                baseReason = LastChangedBlockRatio >= changedBlockRatioRequired
                    ? "mid_blocks_changed"
                    : "mid_uncertain";
            }

            return raw == stabilized
                ? baseReason
                : baseReason + $"|persist({previousVerdict}->{stabilized})";
        }

        public void Remember(Texture2D current)
        {
            if (current == null)
            {
                return;
            }

            lastSample = BuildNormalizedSample(current, out float inkRatio);
            lastInkRatio = inkRatio;
            hasBaseline = true;

            // baseline을 새로 잡을 때 verdict 히스토리도 갱신.
            previousVerdict = LastVerdict;
            hasPreviousVerdict = true;
            MmLog.Log(LogChannel.Paper, "[PaperChangeDetector] Baseline remembered after successful paper send.");
        }

        public void Reset()
        {
            lastSample = null;
            lastInkRatio = -1f;
            hasBaseline = false;
            LastMeanAbsDiff = -1f;
            LastChangedBlockRatio = -1f;
            LastSsim = -1f;
            LastInkDelta = -1f;
            LastInkGrowth = 0f;
            LastChanged = false;
            LastVerdict = PaperChangeVerdict.Unchanged;
            previousVerdict = PaperChangeVerdict.Unchanged;
            hasPreviousVerdict = false;
            LastReason = "reset";
            MmLog.Log(LogChannel.Paper, "[PaperChangeDetector] Baseline reset.");
        }

        private static Rect ClampRoi(Rect r)
        {
            float x = Mathf.Clamp01(r.x);
            float y = Mathf.Clamp01(r.y);
            float w = Mathf.Clamp(r.width, 0.05f, 1f - x);
            float h = Mathf.Clamp(r.height, 0.05f, 1f - y);
            return new Rect(x, y, w, h);
        }

        private byte[] BuildNormalizedSample(Texture2D source, out float inkRatio)
        {
            Color32[] pixels = DownsampleRoiToColor(source);
            byte[] gray = new byte[pixels.Length];
            int inkCount = 0;
            for (int i = 0; i < pixels.Length; i++)
            {
                // BT.601 luma
                byte luma = (byte)((pixels[i].r * 30 + pixels[i].g * 59 + pixels[i].b * 11) / 100);
                gray[i] = luma;
                if (luma < inkLumaThreshold)
                {
                    inkCount++;
                }
            }

            inkRatio = pixels.Length == 0 ? 0f : inkCount / (float)pixels.Length;
            return BoxBlur3x3(gray, SampleWidth, SampleHeight);
        }

        private Color32[] DownsampleRoiToColor(Texture2D source)
        {
            RenderTexture rt = RenderTexture.GetTemporary(SampleWidth, SampleHeight, 0);

            // 정규화 ROI만 잘라 SampleWidth×SampleHeight로 스케일. Blit scale/offset 사용.
            Vector2 scale = new Vector2(roi.width, roi.height);
            Vector2 offset = new Vector2(roi.x, roi.y);
            Graphics.Blit(source, rt, scale, offset);

            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = rt;

            Texture2D sampleTex = new Texture2D(SampleWidth, SampleHeight, TextureFormat.RGB24, false);
            sampleTex.ReadPixels(new Rect(0, 0, SampleWidth, SampleHeight), 0, 0);
            sampleTex.Apply(false, false);

            Color32[] pixels = sampleTex.GetPixels32();
            Object.Destroy(sampleTex);

            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(rt);
            return pixels;
        }

        private static byte[] BoxBlur3x3(byte[] src, int width, int height)
        {
            byte[] dst = new byte[src.Length];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int sum = 0;
                    int count = 0;
                    for (int oy = -1; oy <= 1; oy++)
                    {
                        int yy = y + oy;
                        if (yy < 0 || yy >= height)
                        {
                            continue;
                        }

                        for (int ox = -1; ox <= 1; ox++)
                        {
                            int xx = x + ox;
                            if (xx < 0 || xx >= width)
                            {
                                continue;
                            }

                            sum += src[yy * width + xx];
                            count++;
                        }
                    }

                    dst[y * width + x] = (byte)(sum / count);
                }
            }

            return dst;
        }

        // 전역 SSIM (단일 윈도우 근사). mu/sigma를 전체 샘플에서 계산.
        private static float ComputeSsim(byte[] a, byte[] b)
        {
            int n = a.Length;
            if (n == 0)
            {
                return 1f;
            }

            double sumA = 0, sumB = 0;
            for (int i = 0; i < n; i++)
            {
                sumA += a[i];
                sumB += b[i];
            }

            double muA = sumA / n;
            double muB = sumB / n;

            double varA = 0, varB = 0, cov = 0;
            for (int i = 0; i < n; i++)
            {
                double da = a[i] - muA;
                double db = b[i] - muB;
                varA += da * da;
                varB += db * db;
                cov += da * db;
            }

            varA /= n;
            varB /= n;
            cov /= n;

            // 8-bit 동적 범위 기준 SSIM 상수.
            const double L = 255.0;
            const double k1 = 0.01, k2 = 0.03;
            double c1 = (k1 * L) * (k1 * L);
            double c2 = (k2 * L) * (k2 * L);

            double numerator = (2 * muA * muB + c1) * (2 * cov + c2);
            double denominator = (muA * muA + muB * muB + c1) * (varA + varB + c2);
            if (denominator <= 0)
            {
                return 1f;
            }

            return (float)(numerator / denominator);
        }

        private float ComputeChangedBlockRatio(
            byte[] a,
            byte[] b,
            out int changedBlocks,
            out int totalBlocks,
            out int sensitiveBlocks)
        {
            int blocksX = SampleWidth / BlockSize;
            int blocksY = SampleHeight / BlockSize;
            totalBlocks = blocksX * blocksY;
            changedBlocks = 0;
            sensitiveBlocks = 0;
            // 작은 필기(숫자 한두 개)용: 정식 임계값의 절반만 넘어도 "민감 블록"으로 센다.
            float sensitiveThreshold = blockThreshold * 0.5f;

            for (int by = 0; by < blocksY; by++)
            {
                for (int bx = 0; bx < blocksX; bx++)
                {
                    long sum = 0;
                    int count = BlockSize * BlockSize;
                    int startX = bx * BlockSize;
                    int startY = by * BlockSize;

                    for (int y = 0; y < BlockSize; y++)
                    {
                        int row = (startY + y) * SampleWidth + startX;
                        for (int x = 0; x < BlockSize; x++)
                        {
                            sum += Mathf.Abs(a[row + x] - b[row + x]);
                        }
                    }

                    float blockMad = sum / (count * 255f);
                    if (blockMad >= blockThreshold)
                    {
                        changedBlocks++;
                    }
                    if (blockMad >= sensitiveThreshold)
                    {
                        sensitiveBlocks++;
                    }
                }
            }

            return totalBlocks == 0 ? 0f : changedBlocks / (float)totalBlocks;
        }

        private static float MeanAbsoluteDifference(byte[] a, byte[] b)
        {
            long total = 0;
            for (int i = 0; i < a.Length; i++)
            {
                total += Mathf.Abs(a[i] - b[i]);
            }

            return total / (a.Length * 255f);
        }
    }
}
