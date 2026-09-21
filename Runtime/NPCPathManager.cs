using System.Collections.Generic;
using UnityEngine;

namespace NPCPathSystem
{
    /// <summary>
    /// 路人管理器（挂场景中的空物体）：
    /// - 持有 NPCPathData 数据资产，运行时构建所有路径的采样点缓存
    /// - 维护路径占用表：一条路径同一时间只允许一个路人使用
    /// - 为路人随机分配"未被占用"的路径
    /// - 可见性防穿帮：定时检测各路径起点/终点是否被玩家相机看到（或距离过近），
    ///   起点可见的路径不参与分配（防当面刷新），终点可见时路人冻结在终点待机（防当面消失）
    /// </summary>
    public class NPCPathManager : MonoBehaviour
    {
        [Header("路径数据")]
        [Tooltip("所有路径的 ScriptableObject 资产")]
        public NPCPathData pathData;

        [Header("玩家可见性（防穿帮）")]
        [Tooltip("玩家相机（不填自动用 Camera.main）。用于判断玩家是否能看到路径起点/终点")]
        public Camera playerCamera;
        [Tooltip("起点/终点与相机距离小于该值（米）即视为\"玩家能看到\"（即使在视锥外，如背后回头瞬间）")]
        [Min(0f)]
        public float endpointHideDistance = 5f;
        [Tooltip("可见性检测间隔（秒），每隔该时间重算一次所有路径起点/终点的可见性")]
        [Min(0.05f)]
        public float visibilityCheckInterval = 0.25f;

        [Header("临时待机点")]
        [Tooltip("外部引用点：路人走完路径且没有新路径可走时，临时把世界坐标同步到该点等待（只改坐标，不改变父节点）。留空 = 路人在原地等待")]
        public Transform idlePointTrans;

        private bool[] _occupied;            // 路径占用表
        private Vector3[][] _sampleCache;    // 每条路径的采样点缓存
        private int[][] _pointIndexCache;    // 每条路径的路径点→采样点索引缓存
        private bool[] _startVisible;        // 各路径起点是否被玩家看到（或距离过近）
        private bool[] _endVisible;          // 各路径终点是否被玩家看到（或距离过近）
        private float _visibilityTimer;      // 可见性检测计时器

        private void Awake()
        {
            RebuildCache();
        }

        private void Update()
        {
            _visibilityTimer -= Time.deltaTime;
            if (_visibilityTimer > 0f) return;
            _visibilityTimer = visibilityCheckInterval;
            RefreshVisibility();
        }

        /// <summary>（重新）构建所有路径的采样缓存。编辑器里修改路径数据后，重新 Play 即自动生效。</summary>
        public void RebuildCache()
        {
            if (pathData == null)
            {
                Debug.LogError("[NPCPathManager] pathData 未赋值！请把 NPC Path Data 资产拖到 Inspector 中。", this);
                return;
            }
            int n = pathData.paths.Count;
            _occupied = new bool[n];
            _sampleCache = new Vector3[n][];
            _pointIndexCache = new int[n][];
            _startVisible = new bool[n];
            _endVisible = new bool[n];
            for (int i = 0; i < n; i++)
            {
                PathDefinition def = pathData.paths[i];
                def.BuildSamples();
                _sampleCache[i] = def.samples;
                _pointIndexCache[i] = def.pointSampleIndices;
            }
        }

        /// <summary>路径总数</summary>
        public int PathCount { get { return pathData != null ? pathData.paths.Count : 0; } }

        /// <summary>
        /// 随机获取一条未被占用、不是 excludeIndex、且**起点当前未被玩家看到**的路径
        /// （起点可见时瞬移过去 = 当面刷新，故跳过；全部可用路径起点都可见时返回 false，路人原地待机重试）。
        /// 成功时该路径被标记为占用，返回 pathIndex；无可用路径时返回 false。
        /// </summary>
        public bool TryGetAvailablePath(int excludeIndex, out int pathIndex)
        {
            pathIndex = -1;
            if (pathData == null || _occupied == null) return false;

            List<int> available = new List<int>();
            for (int i = 0; i < pathData.paths.Count; i++)
            {
                if (!_occupied[i] && i != excludeIndex && !IsStartVisible(i))
                    available.Add(i);
            }
            if (available.Count == 0) return false;

            pathIndex = available[Random.Range(0, available.Count)];
            _occupied[pathIndex] = true;
            return true;
        }

        /// <summary>释放路径占用（路人走完非循环路径后调用）</summary>
        public void ReleasePath(int pathIndex)
        {
            if (_occupied != null && pathIndex >= 0 && pathIndex < _occupied.Length)
                _occupied[pathIndex] = false;
        }

        /// <summary>
        /// 获取临时待机点的世界坐标（NPCWalker 走完路径且无新路径可用时调用）。
        /// idlePointTrans 未赋值时返回 false，路人在原地等待。
        /// </summary>
        public bool TryGetIdlePointPosition(out Vector3 position)
        {
            if (idlePointTrans == null)
            {
                position = Vector3.zero;
                return false;
            }
            position = idlePointTrans.position;
            return true;
        }

        /// <summary>该路径当前是否被占用</summary>
        public bool IsPathOccupied(int pathIndex)
        {
            return _occupied != null && pathIndex >= 0 && pathIndex < _occupied.Length && _occupied[pathIndex];
        }

        public PathDefinition GetDefinition(int pathIndex)
        {
            return pathData != null && pathIndex >= 0 && pathIndex < pathData.paths.Count
                ? pathData.paths[pathIndex] : null;
        }

        public Vector3[] GetSamples(int pathIndex)
        {
            return _sampleCache != null && pathIndex >= 0 && pathIndex < _sampleCache.Length
                ? _sampleCache[pathIndex] : null;
        }

        public int[] GetPointIndices(int pathIndex)
        {
            return _pointIndexCache != null && pathIndex >= 0 && pathIndex < _pointIndexCache.Length
                ? _pointIndexCache[pathIndex] : null;
        }

        /// <summary>该路径起点当前是否被玩家相机看到（视锥内）或距离相机过近（&lt; endpointHideDistance）</summary>
        public bool IsStartVisible(int pathIndex)
        {
            return _startVisible != null && pathIndex >= 0 && pathIndex < _startVisible.Length && _startVisible[pathIndex];
        }

        /// <summary>该路径终点当前是否被玩家相机看到（视锥内）或距离相机过近（&lt; endpointHideDistance）</summary>
        public bool IsEndVisible(int pathIndex)
        {
            return _endVisible != null && pathIndex >= 0 && pathIndex < _endVisible.Length && _endVisible[pathIndex];
        }

        /// <summary>
        /// 重算所有路径起点/终点的玩家可见性（每 visibilityCheckInterval 秒由 Update 调用一次）。
        /// 判定规则：与相机距离 &lt; endpointHideDistance → 视为可见；否则用 WorldToViewportPoint 判断是否在视锥内。
        /// 不做遮挡检测（隔墙也算可见，宁可多等不可穿帮）。没有相机时全部视为不可见（不阻止刷新/换路）。
        /// </summary>
        private void RefreshVisibility()
        {
            if (_sampleCache == null || _startVisible == null) return;

            Camera cam = playerCamera != null ? playerCamera : Camera.main;
            if (cam == null)
            {
                for (int i = 0; i < _startVisible.Length; i++)
                {
                    _startVisible[i] = false;
                    _endVisible[i] = false;
                }
                return;
            }

            Vector3 camPos = cam.transform.position;
            float hideSqr = endpointHideDistance * endpointHideDistance;
            for (int i = 0; i < _sampleCache.Length; i++)
            {
                Vector3[] s = _sampleCache[i];
                if (s == null || s.Length == 0)
                {
                    _startVisible[i] = false;
                    _endVisible[i] = false;
                    continue;
                }
                _startVisible[i] = IsPointVisibleToPlayer(cam, camPos, s[0], hideSqr);
                _endVisible[i] = IsPointVisibleToPlayer(cam, camPos, s[s.Length - 1], hideSqr);
            }
        }

        /// <summary>单个点是否"玩家能看到"：距离过近（含背后）或在相机视锥内</summary>
        private static bool IsPointVisibleToPlayer(Camera cam, Vector3 camPos, Vector3 point, float hideSqr)
        {
            if ((point - camPos).sqrMagnitude <= hideSqr) return true;   // 距离过近：即使在背后也算（防回头瞬间穿帮）
            Vector3 vp = cam.WorldToViewportPoint(point);
            return vp.z > 0f && vp.x >= 0f && vp.x <= 1f && vp.y >= 0f && vp.y <= 1f;
        }
    }
}
