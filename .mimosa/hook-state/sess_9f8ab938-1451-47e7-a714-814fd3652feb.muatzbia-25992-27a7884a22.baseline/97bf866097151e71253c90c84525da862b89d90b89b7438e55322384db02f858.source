using System;
using UnityEngine;

namespace NPCPathSystem
{
    /// <summary>Animator 参数类型（用于触发走路/待机动画）</summary>
    public enum AnimParamType
    {
        Bool,
        Int,
        Float,
        Trigger
    }

    /// <summary>
    /// 单个路径点数据：位置 + 可选的待机行为（等待时间 / 待机动画参数 / 待机面朝角度）。
    /// </summary>
    [Serializable]
    public class PathPointData
    {
        [Tooltip("路径点在世界空间的位置（Scene 视图打点时自动吸附到地面）")]
        public Vector3 position;

        [Header("待机行为")]
        [Tooltip("是否在该点执行待机：等待 waitTime 秒 + 播放待机动画 + 旋转到 idleRotationY 角度")]
        public bool enableIdle = false;

        [Tooltip("待机时长（秒）")]
        public float waitTime = 2f;

        [Tooltip("待机动画参数名（与 Animator 中的参数一致）；留空则使用 NPCWalker 组件上的默认待机参数")]
        public string idleAnimParamName = "";
        public AnimParamType idleAnimParamType = AnimParamType.Bool;
        public bool idleAnimParamBool = true;
        public int idleAnimParamInt = 1;
        public float idleAnimParamFloat = 1f;

        [Tooltip("待机时面朝的世界绝对角度（Yaw，单位度；0 = +Z 方向，90 = +X 方向）")]
        public float idleRotationY = 0f;

        /// <summary>
        /// 深拷贝本路径点的全部属性（位置 + 待机配置），供编辑器"复制路径点"使用。
        /// </summary>
        public PathPointData Clone()
        {
            return new PathPointData
            {
                position = position,
                enableIdle = enableIdle,
                waitTime = waitTime,
                idleAnimParamName = idleAnimParamName,
                idleAnimParamType = idleAnimParamType,
                idleAnimParamBool = idleAnimParamBool,
                idleAnimParamInt = idleAnimParamInt,
                idleAnimParamFloat = idleAnimParamFloat,
                idleRotationY = idleRotationY
            };
        }
    }
}
