using System;
using System.Collections.Generic;
using UnityEngine;

namespace NPCPathSystem
{
    /// <summary>
    /// 所有路人路径的数据资产（ScriptableObject）。
    /// 在 Project 窗口右键 → Create → NPC → 路径数据 (Path Data) 创建。
    /// 场景中的"路人管理器"和"路径编辑器"都引用它。
    /// </summary>
    [CreateAssetMenu(fileName = "NPC Path Data", menuName = "NPC/路径数据 (Path Data)")]
    public class NPCPathData : ScriptableObject
    {
        [Tooltip("全部路径列表")]
        public List<PathDefinition> paths = new List<PathDefinition>();
    }
}
