using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace NPCPathSystem
{
    /// <summary>
    /// 单条路径：由一串路径点构成，点之间用 Catmull-Rom 样条平滑连接（曲线经过每一个点）。
    /// 运行时 BuildSamples() 会把曲线按弧长均匀采样成点列，供 NPCWalker 逐点行走。
    /// </summary>
    [Serializable]
    public class PathDefinition
    {
        [Header("路径信息")]
        [Tooltip("路径名字")]
        public string pathName = "新路径";

        [Tooltip("勾选后路径首尾相连，路人循环行走")]
        public bool isLoop = false;

        [Tooltip("循环路径最多走几圈后释放；0 = 无限循环（一直占用该路径）")]
        public int loopRounds = 0;

        [Header("曲线采样")]
        [Tooltip("每两个路径点之间曲线的细分段数，越大曲线越平滑")]
        public int segmentsPerSegment = 20;

        [Tooltip("最终采样点间距（米）。越小走位越贴线、越精细，但计算量略增。默认 0.15 即可")]
        public float sampleSpacing = 0.15f;

        [Header("路径点列表")]
        public List<PathPointData> points = new List<PathPointData>();

        // ---------- 运行时采样结果（不参与序列化） ----------
        [NonSerialized] public Vector3[] samples;          // 弧长均匀采样点列（含全部路径点）
        [NonSerialized] public int[] pointSampleIndices;   // 每个原始路径点在 samples 中的索引
        [NonSerialized] public float totalLength;          // 曲线总长度（米）

        // ---------- 采样缓存失效检查（性能：编辑器 Scene 视图每帧调用 BuildSamples，输入未变则不重算） ----------
        [NonSerialized] private Vector3[] _cachedPositions;   // 上次采样时的路径点位置快照
        [NonSerialized] private bool _cachedIsLoop;
        [NonSerialized] private int _cachedSegments;
        [NonSerialized] private float _cachedSpacing;

        public int PointCount { get { return points == null ? 0 : points.Count; } }

        /// <summary>
        /// 构建采样点列。点数 &lt; 2 时 samples 为空（无法行走）。
        /// 路径点会被强制保留在采样列表中，保证走到路径点时能精确触发待机行为。
        /// 若路径点/采样参数自上次调用以来未变化，直接复用上次结果（不重算）。
        /// </summary>
        public void BuildSamples()
        {
            if (!NeedsRebuild()) return;   // 输入未变 → 复用上次采样结果（编辑器每帧调用不再全量重算）

            samples = null;
            pointSampleIndices = null;
            totalLength = 0f;

            if (points == null || points.Count < 2) { UpdateCache(); return; }
            int n = points.Count;

            // ---------- 1. Catmull-Rom 密集采样 ----------
            List<Vector3> dense = new List<Vector3>(n * segmentsPerSegment);
            if (isLoop)
            {
                // 循环：每段的四个控制点都取真实点（首尾环绕）
                for (int i = 0; i < n; i++)
                {
                    Vector3 p0 = points[(i - 1 + n) % n].position;
                    Vector3 p1 = points[i].position;
                    Vector3 p2 = points[(i + 1) % n].position;
                    Vector3 p3 = points[(i + 2) % n].position;
                    for (int s = 0; s < segmentsPerSegment; s++)
                    {
                        float t = (float)s / segmentsPerSegment;
                        dense.Add(CatmullRom(p0, p1, p2, p3, t));
                    }
                }
                dense.Add(points[0].position); // 闭合
            }
            else
            {
                // 非循环：边界段重复使用端点作为控制点
                for (int i = 0; i < n - 1; i++)
                {
                    Vector3 p0 = points[Mathf.Max(0, i - 1)].position;
                    Vector3 p1 = points[i].position;
                    Vector3 p2 = points[i + 1].position;
                    Vector3 p3 = points[Mathf.Min(n - 1, i + 2)].position;
                    for (int s = 0; s < segmentsPerSegment; s++)
                    {
                        float t = (float)s / segmentsPerSegment;
                        dense.Add(CatmullRom(p0, p1, p2, p3, t));
                    }
                }
                dense.Add(points[n - 1].position); // 终点
            }

            // ---------- 2. 累积弧长 ----------
            int dCount = dense.Count;
            float[] cumLen = new float[dCount];
            cumLen[0] = 0f;
            for (int i = 1; i < dCount; i++)
                cumLen[i] = cumLen[i - 1] + Vector3.Distance(dense[i - 1], dense[i]);
            totalLength = cumLen[dCount - 1];
            if (totalLength < 0.0001f)
            {
                samples = new Vector3[] { dense[0] };
                pointSampleIndices = new int[0];
                UpdateCache();
                return;
            }

            // ---------- 3. 按弧长均匀采样 ----------
            float spacing = Mathf.Max(0.01f, sampleSpacing);
            List<ArcSample> merged = new List<ArcSample>(dCount);
            for (float s = 0f; s < totalLength; s += spacing)
                merged.Add(new ArcSample(s, SampleAt(dense, cumLen, s)));
            merged.Add(new ArcSample(totalLength, dense[dCount - 1]));

            // ---------- 4. 路径点强制插入（保证待机触发点不被均匀化跳过） ----------
            for (int i = 0; i < n; i++)
            {
                float arc = ArcLengthOf(dense, cumLen, points[i].position);
                merged.Add(new ArcSample(arc, points[i].position, true));
            }
            // 稳定排序（相同弧长时 anchor 排在均匀点后面，避免 anchor 被均匀点挤掉）
            merged = merged.OrderBy(a => a.arcLen).ToList();

            // ---------- 5. 去重：均匀点可丢弃，路径点(anchor)和首尾端点必须保留 ----------
            List<Vector3> final = new List<Vector3>(merged.Count);
            List<int> anchors = new List<int>();
            float minGap = spacing * 0.35f;
            float lastKept = float.NegativeInfinity;
            for (int i = 0; i < merged.Count; i++)
            {
                ArcSample s = merged[i];
                bool isEndpoint = (s.arcLen <= 0.001f) || (s.arcLen >= totalLength - 0.001f);
                if (final.Count > 0 && (s.arcLen - lastKept) < minGap && !s.isAnchor && !isEndpoint)
                    continue; // 均匀点与上一个点弧长太近，丢弃（路径点/首尾端点强制保留，保证闭合与待机触发）
                final.Add(s.pos);
                if (s.isAnchor) anchors.Add(final.Count - 1);
                lastKept = s.arcLen;
            }

            samples = final.ToArray();
            pointSampleIndices = anchors.ToArray();
            UpdateCache();
        }

        /// <summary>采样输入（路径点位置 + 采样参数）是否与上次不同；不同才需要重算</summary>
        private bool NeedsRebuild()
        {
            int n = points == null ? 0 : points.Count;
            if (_cachedPositions == null || _cachedPositions.Length != n) return true;
            if (_cachedIsLoop != isLoop || _cachedSegments != segmentsPerSegment
                || _cachedSpacing != sampleSpacing) return true;
            for (int i = 0; i < n; i++)
                if (_cachedPositions[i] != points[i].position) return true;
            return false;
        }

        /// <summary>记录当前采样输入快照，供下次 BuildSamples 判断是否需要重算</summary>
        private void UpdateCache()
        {
            int n = points == null ? 0 : points.Count;
            _cachedPositions = new Vector3[n];
            if (points != null)
                for (int i = 0; i < n; i++) _cachedPositions[i] = points[i].position;
            _cachedIsLoop = isLoop;
            _cachedSegments = segmentsPerSegment;
            _cachedSpacing = sampleSpacing;
        }

        /// <summary>Catmull-Rom 样条求值（t ∈ [0,1]）</summary>
        public static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float t2 = t * t;
            float t3 = t2 * t;
            return 0.5f * (
                2f * p1 +
                (-p0 + p2) * t +
                (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 +
                (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
        }

        /// <summary>在密集采样线上取弧长 s 处的点（线性插值）</summary>
        private static Vector3 SampleAt(List<Vector3> dense, float[] cumLen, float s)
        {
            if (s <= 0f) return dense[0];
            int last = cumLen.Length - 1;
            if (s >= cumLen[last]) return dense[last];
            // 二分查找所在段
            int lo = 0, hi = last;
            while (lo < hi - 1)
            {
                int mid = (lo + hi) / 2;
                if (cumLen[mid] <= s) lo = mid; else hi = mid;
            }
            float segLen = cumLen[hi] - cumLen[lo];
            float t = segLen > 0.0001f ? (s - cumLen[lo]) / segLen : 0f;
            return Vector3.Lerp(dense[lo], dense[hi], t);
        }

        /// <summary>求路径点在密集采样线上的弧长位置（取最近采样点的弧长）</summary>
        private static float ArcLengthOf(List<Vector3> dense, float[] cumLen, Vector3 target)
        {
            float bestDist = float.PositiveInfinity;
            int bestIdx = 0;
            for (int i = 0; i < dense.Count; i++)
            {
                float d = (dense[i] - target).sqrMagnitude;
                if (d < bestDist) { bestDist = d; bestIdx = i; }
            }
            return cumLen[bestIdx];
        }

        /// <summary>采样条目：弧长 + 位置 + 是否路径点(anchor)</summary>
        private struct ArcSample
        {
            public float arcLen;
            public Vector3 pos;
            public bool isAnchor;
            public ArcSample(float arc, Vector3 p, bool anchor = false)
            {
                arcLen = arc;
                pos = p;
                isAnchor = anchor;
            }
        }
    }
}
