using System.Collections.Generic;
using UnityEngine;

namespace NPCPathSystem
{
    /// <summary>
    /// 路人管理器（挂场景中的空物体）：
    /// - 持有 NPCPathData 数据资产，运行时构建所有路径的采样点缓存
    /// - 维护路径占用表：一条路径同一时间只允许一个路人使用
    /// - 为路人随机分配"未被占用"的路径
    /// </summary>
    public class NPCPathManager : MonoBehaviour
    {
        [Header("路径数据")]
        [Tooltip("所有路径的 ScriptableObject 资产")]
        public NPCPathData pathData;

        private bool[] _occupied;            // 路径占用表
        private Vector3[][] _sampleCache;    // 每条路径的采样点缓存
        private int[][] _pointIndexCache;    // 每条路径的路径点→采样点索引缓存

        private void Awake()
        {
            RebuildCache();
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
        /// 随机获取一条未被占用、且不是 excludeIndex 的路径。
        /// 成功时该路径被标记为占用，返回 pathIndex；全部占用时返回 false。
        /// </summary>
        public bool TryGetAvailablePath(int excludeIndex, out int pathIndex)
        {
            pathIndex = -1;
            if (pathData == null || _occupied == null) return false;

            List<int> available = new List<int>();
            for (int i = 0; i < pathData.paths.Count; i++)
            {
                if (!_occupied[i] && i != excludeIndex)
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
    }
}
