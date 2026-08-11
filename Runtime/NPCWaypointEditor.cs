using UnityEngine;

namespace NPCPathSystem
{
    /// <summary>
    /// 路径场景编辑器组件（挂在场景空物体上，如"路径编辑器"）：
    /// - 持有 NPCPathData 数据资产，选中后可编辑其中任意一条路径
    /// - 配合自定义 Inspector + Scene 视图手柄使用（见 Editor 目录）
    /// - 打点模式：在 Scene 视图点击地面添加路径点，自动向下吸附到地面
    /// </summary>
    [DisallowMultipleComponent]
    public class NPCWaypointEditor : MonoBehaviour
    {
        [Header("数据资产")]
        [Tooltip("所有路径的 ScriptableObject 资产（右键 Create → NPC → 路径数据）")]
        public NPCPathData pathData;

        [Tooltip("当前正在编辑的路径索引（对应 pathData.paths 中的一条）")]
        public int editingPathIndex = 0;

        [Header("打点设置")]
        [Tooltip("开启后在 Scene 视图点击地面即可添加路径点；按 Esc 退出（右键保留给场景视角操作）")]
        public bool addPointMode = false;

        [Tooltip("开启后在 Scene 视图点击曲线附近，在最近的两个路径点之间插入新点；按 Esc 退出（与打点模式互斥）")]
        public bool insertPointMode = false;

        [Tooltip("打点射线与地面吸附检测使用的层级（默认所有层）")]
        public LayerMask groundLayer = ~0;

        [Tooltip("向下吸附地面时允许的最大检测距离（米）")]
        public float snapMaxDistance = 100f;

        [Tooltip("打点后是否自动向下发射线吸附到地面（斜坡/楼梯贴地必需）")]
        public bool snapToGround = true;
    }
}
