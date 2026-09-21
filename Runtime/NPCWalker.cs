using UnityEngine;

namespace NPCPathSystem
{
    /// <summary>
    /// 路人行走控制器（挂在每个路人身上）：
    /// - 位置完全由 Animator 原生 RootMotion 驱动（Animator 勾选 Apply Root Motion，代码不接管位置 → 无滑步）
    /// - 代码只负责旋转：朝向"前方 lookAheadDistance 处"的路径点（前瞻转向），让动画位移自然贴合路径线
    /// - 旋转永远只绕 Y 轴（角色始终垂直站立，绝不倾斜）
    /// - 到达配置了待机的路径点：播放待机动画 + 转到指定角度 + 等待指定时长
    /// - 非循环路径走完 → 释放路径 → 随机选择新路径（被占用的路径不会被选中）
    /// - 走完且暂无新路径：临时把世界坐标同步到管理器 idlePointTrans 的位置等待（只改坐标，不改变父节点）
    /// - 防穿帮：终点在玩家视野内时冻结在终点待机（HeldAtEnd），玩家看不到后才换路；
    ///   起点在玩家视野内的路径不参与分配（由 NPCPathManager 过滤）→ 玩家不会看到 NPC 当面消失/刷新
    /// </summary>
    public class NPCWalker : MonoBehaviour
    {
        public enum WalkerState
        {
            Moving,        // 沿路径行走
            Idling,        // 路径点待机
            AwaitingPath,  // 等待分配新路径
            HeldAtEnd      // 走完但终点在玩家视野内：冻结在终点一直待机，等玩家移开视线后再换路（防当面消失）
        }

        [Header("引用")]
        [Tooltip("Animator 组件（不填自动获取）")]
        public Animator animator;
        [Tooltip("路人管理器（不填自动查找场景中的 NPCPathManager）")]
        public NPCPathManager manager;

        [Header("动画参数 - 行走")]
        [Tooltip("行走动画参数名（与 Animator 参数一致），如 walking；留空 = 不设置")]
        public string walkAnimParamName = "";
        public AnimParamType walkAnimParamType = AnimParamType.Bool;
        public bool walkAnimParamBool = true;
        public int walkAnimParamInt = 1;
        public float walkAnimParamFloat = 1f;

        [Header("动画参数 - 默认待机")]
        [Tooltip("待机动画参数名，如 idle；留空 = 待机时只关闭行走参数（动画默认状态即可）")]
        public string idleAnimParamName = "";
        public AnimParamType idleAnimParamType = AnimParamType.Bool;
        public bool idleAnimParamBool = true;
        public int idleAnimParamInt = 1;
        public float idleAnimParamFloat = 1f;

        [Header("移动")]
        [Tooltip("速度倍率：通过 Animator.speed 加速整个动画（含 RootMotion 位移）。1 = 动画原始速度")]
        [Range(0.1f, 5f)]
        public float speedMultiplier = 1f;
        [Tooltip("转向速度（度/秒），越大转弯越跟手。路径拐弯急可调大")]
        [Range(30f, 720f)]
        public float rotationSpeed = 240f;
        [Tooltip("路径前瞻距离（米）：朝前方该距离处的路径点转向。转弯更平滑自然，速度越快可适当调大（如 1.2）")]
        [Min(0.1f)]
        public float lookAheadDistance = 0.8f;
        [Tooltip("到达判定距离（米）：与目标路径点的水平距离小于该值即视为到达。位置由动画控制，无法精确落在点上，用该阈值判定")]
        [Min(0.05f)]
        public float arriveDistance = 0.3f;

        [Header("路径行为")]
        [Tooltip("所有路径都被占用时，每隔多久重试一次（秒）")]
        public float pathRetryInterval = 3f;
        [Tooltip("选中新路径后是否瞬移到路径起点；关闭则从当前位置走向起点")]
        public bool teleportToPathStart = true;

        [Header("贴地（爬坡/走楼梯）")]
        [Tooltip("每帧向下射线把角色 Y 吸附到地面。RootMotion 位移是水平的，不贴地则爬坡会飘、下楼梯悬空。只改 Y，不影响水平动画位移（无滑步）")]
        public bool snapToGround = true;
        [Tooltip("贴地检测层级（默认所有层；若与墙体等冲突可指定只含地面的 Layer）")]
        public LayerMask groundLayer = ~0;
        [Tooltip("向下检测地面的最大距离（米）")]
        public float groundSnapDistance = 20f;
        [Tooltip("贴地平滑速度（米/秒）：越大贴得越紧；越小越平滑。楼梯建议 6~10，斜坡/平地可调大（如 30）")]
        [Min(0f)]
        public float groundSnapSmooth = 8f;

        // ---------- 运行时状态 ----------
        private WalkerState _state = WalkerState.AwaitingPath;
        private PathDefinition _currentDef;
        private Vector3[] _samples;
        private int[] _pointSampleIndices;
        private int _currentPathIndex = -1;
        private int _lastFinishedPathIndex = -1;
        private int _targetIndex;        // 下一个要到达的采样点索引
        private int _loopCount;          // 循环路径已走的圈数
        private float _idleTimer;
        private float _idleRotationY;
        private float _retryTimer;
        private float _currentYaw;       // 代码完全控制的朝向（度）。旋转 100% 由本类驱动，动画 deltaRotation 不参与

        public WalkerState State { get { return _state; } }
        public int CurrentPathIndex { get { return _currentPathIndex; } }

        private void Awake()
        {
            if (animator == null) animator = GetComponent<Animator>();
            if (animator == null)
            {
                Debug.LogError("[NPCWalker] 未找到 Animator 组件！", this);
                enabled = false;
                return;
            }
            if (manager == null) manager = FindObjectOfType<NPCPathManager>();
            if (manager == null)
            {
                Debug.LogError("[NPCWalker] 场景中没有 NPCPathManager（路人管理器），请先创建！", this);
                enabled = false;
                return;
            }
            if (!animator.applyRootMotion)
            {
                Debug.LogWarning("[NPCWalker] Animator 未勾选 Apply Root Motion，走路动画的位移不会生效！请在 Animator 组件上勾选。", this);
            }
        }

        private void Start()
        {
            _currentYaw = transform.eulerAngles.y;   // 以初始朝向为起点
            RequestNewPath(-1);
        }

        private void Update()
        {
            switch (_state)
            {
                case WalkerState.Moving:
                    CheckArrival();
                    RotateTowardPath();
                    break;

                case WalkerState.Idling:
                    RotateToIdleYaw();
                    _idleTimer -= Time.deltaTime;
                    if (_idleTimer <= 0f) OnIdleFinished();
                    break;

                case WalkerState.AwaitingPath:
                    _retryTimer -= Time.deltaTime;
                    if (_retryTimer <= 0f) RequestNewPath(_lastFinishedPathIndex);
                    break;

                case WalkerState.HeldAtEnd:
                    RotateToIdleYaw();
                    // 终点已不在玩家视野内（且距离足够远）→ 解除冻结，走正常释放+换路流程
                    if (manager == null || !manager.IsEndVisible(_currentPathIndex))
                        FinishPath();
                    break;
            }
        }

        /// <summary>
        /// 位置由 Unity 原生 RootMotion 应用，代码不接管。
        /// 这里只做"目标采样点推进"：角色接近目标点（水平距离 &lt; arriveDistance 或已越过）即视为到达。
        /// </summary>
        private void CheckArrival()
        {
            if (_samples == null || _samples.Length == 0) return;
            if (_targetIndex >= _samples.Length) { HandlePathEnd(); return; }

            Vector3 target = _samples[_targetIndex];
            Vector3 toTarget = target - transform.position;
            toTarget.y = 0f;

            // 水平距离足够近 → 到达；或目标点已在身后（被越过，防急弯卡死）→ 到达
            bool reached = toTarget.sqrMagnitude <= arriveDistance * arriveDistance
                        || Vector3.Dot(toTarget, transform.forward) < -0.01f;
            if (!reached) return;

            if (IsPathPoint(_targetIndex))
            {
                HandlePointReached(_targetIndex);   // 可能进入待机（内部自行推进 _targetIndex）
                return;
            }
            _targetIndex++;
            if (_targetIndex >= _samples.Length) HandlePathEnd();
        }

        /// <summary>到达一个路径点：有待机配置则进入待机，否则继续走</summary>
        private void HandlePointReached(int sampleIndex)
        {
            int pointIndex = GetPathPointIndex(sampleIndex);
            if (pointIndex < 0 || _currentDef == null) { _targetIndex++; return; }

            PathPointData pt = _currentDef.points[pointIndex];
            if (!pt.enableIdle) { _targetIndex++; return; }

            _state = WalkerState.Idling;
            _idleTimer = pt.waitTime;
            _idleRotationY = pt.idleRotationY;
            ApplySpeed(false);             // 待机恢复动画原始速度
            SetWalkParams(false);          // 关闭行走动画
            SetIdleParams(true, pt);       // 触发待机动画（路径点参数优先）
        }

        /// <summary>
        /// 路径走完：循环则进入下一圈，否则释放路径并随机新路径。
        /// 防穿帮：走完瞬间终点仍在玩家视野内（或距相机过近）时，先冻结在终点待机（HeldAtEnd），
        /// 等玩家移开视线后再释放+换路，避免 NPC 在玩家面前突然消失。
        /// 循环路径圈数未走完时直接下一圈，不做冻结检查。
        /// </summary>
        private void HandlePathEnd()
        {
            if (_currentDef == null) { _targetIndex = 0; return; }

            if (_currentDef.isLoop)
            {
                _loopCount++;
                if (_currentDef.loopRounds <= 0 || _loopCount < _currentDef.loopRounds)
                {
                    _targetIndex = 0;      // 进入下一圈
                    return;
                }
                // 指定圈数已走完 → 按非循环路径处理，释放
            }

            // 终点在玩家视野内 → 冻结在终点一直待机，等玩家看不到时再换路
            if (manager != null && manager.IsEndVisible(_currentPathIndex))
            {
                EnterEndHold();
                return;
            }

            FinishPath();
        }

        /// <summary>
        /// 进入终点冻结（HeldAtEnd）：关行走动画，一直播放终点待机。
        /// 终点路径点配置了待机（enableIdle）→ 用该点的待机参数和待机角度；
        /// 未配置 → 用 Walker 默认待机参数，保持当前朝向。
        /// </summary>
        private void EnterEndHold()
        {
            _state = WalkerState.HeldAtEnd;
            ApplySpeed(false);             // 待机恢复动画原始速度
            SetWalkParams(false);          // 关闭行走动画

            PathPointData endPt = GetEndPoint();
            if (endPt != null && endPt.enableIdle)
            {
                _idleRotationY = endPt.idleRotationY;
                SetIdleParams(true, endPt);    // 终点配置了其他动作则播放该动作
            }
            else
            {
                _idleRotationY = _currentYaw;  // 未配置：保持当前朝向
                SetIdleParams(true, null);     // Walker 默认待机
            }
        }

        /// <summary>终点路径点数据（无则返回 null）</summary>
        private PathPointData GetEndPoint()
        {
            if (_currentDef == null || _currentDef.points == null || _currentDef.points.Count == 0)
                return null;
            return _currentDef.points[_currentDef.points.Count - 1];
        }

        /// <summary>
        /// 走完后的正常收尾：释放路径，随机申请新路径（排除刚走完的）。
        /// 暂无新路径可用时，临时把世界坐标同步到管理器 idlePointTrans 的位置等待（只改坐标，不改变父节点）。
        /// </summary>
        private void FinishPath()
        {
            int finished = _currentPathIndex;
            manager.ReleasePath(finished);
            _lastFinishedPathIndex = finished;
            _currentPathIndex = -1;
            _currentDef = null;
            _samples = null;
            _pointSampleIndices = null;
            if (!RequestNewPath(finished))   // 排除刚走完的路径，避免立即重复
                MoveToIdlePoint();           // 无新路径：临时移动到 idlePointTrans 世界坐标等待
        }

        /// <summary>
        /// 走完路径且没有新路径可用：把世界坐标同步到管理器 idlePointTrans 的位置，临时等待重试。
        /// 只赋值 transform.position（不改变父节点）；移动后立即贴地一次（与瞬移到路径起点一致）。
        /// idlePointTrans 未配置时不动，保持原地等待。
        /// </summary>
        private void MoveToIdlePoint()
        {
            if (manager == null || !manager.TryGetIdlePointPosition(out Vector3 pos)) return;
            transform.position = pos;   // 只同步世界坐标，不改变父节点
            SnapToGround(true);          // 立即贴地，避免悬空（同瞬移到路径起点）
        }

        /// <summary>待机结束，继续沿路径走</summary>
        private void OnIdleFinished()
        {
            _state = WalkerState.Moving;
            ApplySpeed(true);
            SetWalkParams(true);
            SetIdleParams(false, null);
            _targetIndex++;
            if (_targetIndex >= _samples.Length) HandlePathEnd();
        }

        /// <summary>向管理器申请一条未被占用的新路径。返回 false = 暂无可用路径（已进入 AwaitingPath 等待重试）</summary>
        private bool RequestNewPath(int excludeIndex)
        {
            if (manager == null) { enabled = false; return false; }

            if (!manager.TryGetAvailablePath(excludeIndex, out int pathIndex))
            {
                // 全部路径被占用：原地待机，稍后重试
                _state = WalkerState.AwaitingPath;
                _retryTimer = pathRetryInterval + Random.Range(0f, 2f);
                ApplySpeed(false);
                SetWalkParams(false);
                SetIdleParams(true, null);
                return false;
            }

            _currentPathIndex = pathIndex;
            _currentDef = manager.GetDefinition(pathIndex);
            _samples = manager.GetSamples(pathIndex);
            _pointSampleIndices = manager.GetPointIndices(pathIndex);

            if (_samples == null || _samples.Length < 2)
            {
                Debug.LogWarning("[NPCWalker] 路径 \"" + _currentDef.pathName + "\" 至少需要 2 个路径点才能行走，已释放。", this);
                manager.ReleasePath(pathIndex);
                _currentPathIndex = -1;
                _state = WalkerState.AwaitingPath;
                _retryTimer = pathRetryInterval;
                return false;
            }

            if (teleportToPathStart)
            {
                transform.position = _samples[0];   // 瞬移到起点
                SnapToGround(true);                 // 立即贴地，避免从空中飘落
            }

            // 从起点开始：起点配置了待机也会正常触发
            _targetIndex = 0;
            _loopCount = 0;
            _state = WalkerState.Moving;
            ApplySpeed(true);
            SetWalkParams(true);
            SetIdleParams(false, null);
            return true;
        }

        // ================================================================
        // 旋转：永远只绕 Y 轴 → 角色始终保持垂直站立，绝不倾斜
        // ================================================================
        /// <summary>
        /// 朝向"前方 lookAheadDistance 处的采样点"转向（前瞻转向）。
        /// 若直接朝下一个采样点转，采样点切换时方向会阶梯跳变 → 转弯卡顿；
        /// 看前方较远的点，方向随角色前进连续变化，弯道提前预判，旋转平滑。
        /// 位移方向 = 角色朝向 × RootMotion 位移 → 自然贴合路径线。
        /// </summary>
        private void RotateTowardPath()
        {
            if (_samples == null || _samples.Length < 2) return;

            Vector3 target = GetLookAheadPoint();
            Vector3 dir = target - transform.position;
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.0001f) return;

            float targetYaw = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
            RotateYTowards(targetYaw, rotationSpeed * Time.deltaTime);
        }

        /// <summary>
        /// 沿曲线从角色位置出发累积 lookAheadDistance 弧长，返回**插值出的连续前瞻点**。
        /// 关键：前瞻点随角色前进在曲线上连续滑动 → 目标角度每帧连续微调，无采样点切换跳变 → 旋转绝对平滑。
        /// 旧实现返回"距离≥阈值的那个固定采样点"，切换瞬间目标角度跳变，clamp 追赶 → 一卡一卡。
        /// </summary>
        private Vector3 GetLookAheadPoint()
        {
            if (_samples == null || _samples.Length == 0) return transform.position;

            int count = _samples.Length;
            int start = Mathf.Min(_targetIndex, count - 1);
            bool isLoop = _currentDef != null && _currentDef.isLoop;
            float need = lookAheadDistance;

            // 以"角色位置→起始采样点"的直线距离作为累积起点（角色偏离路径时方向仍指向路径）
            float accumulated = Vector3.Distance(transform.position, _samples[start]);
            if (accumulated >= need) return _samples[start];

            Vector3 prev = _samples[start];
            int idx = start;
            for (int i = 0; i < count; i++)
            {
                int next = isLoop ? (idx + 1) % count : idx + 1;
                if (next >= count) return _samples[count - 1];   // 非循环：剩余不足，用终点

                Vector3 p = _samples[next];
                float seg = Vector3.Distance(prev, p);
                if (accumulated + seg >= need)
                {
                    float t = (need - accumulated) / Mathf.Max(seg, 0.0001f);
                    return Vector3.Lerp(prev, p, t);             // 段内线性插值 → 连续
                }
                accumulated += seg;
                prev = p;
                idx = next;
            }
            return _samples[count - 1];
        }

        private void RotateToIdleYaw()
        {
            RotateYTowards(_idleRotationY, rotationSpeed * Time.deltaTime);
        }

        /// <summary>
        /// 只旋转 Y 轴（yaw）：朝 _currentYaw 渐进逼近 targetYaw，X/Z 恒为 0 → 站立不倾斜。
        /// 动画的 deltaRotation 不参与最终朝向（见 LateUpdate 覆盖）。
        /// </summary>
        private void RotateYTowards(float targetYaw, float maxDelta)
        {
            float diff = Mathf.DeltaAngle(_currentYaw, targetYaw);
            float step = Mathf.Clamp(diff, -maxDelta, maxDelta);
            _currentYaw += step;
            ApplyRotation();
        }

        /// <summary>把代码控制的朝向写入 transform（只设 Y，绝无 X/Z）</summary>
        private void ApplyRotation()
        {
            transform.rotation = Quaternion.Euler(0f, _currentYaw, 0f);
        }

        /// <summary>
        /// 每帧动画更新阶段 Unity 会把 RootMotion 的 deltaRotation 叠加到 transform 上
        /// （走路动画根骨骼的微小摆动，如每帧 ±0.5°），若放任不管，朝向会在目标角度附近
        /// 高频抖动 → 视觉上的"卡顿"。
        /// 因此这里在 LateUpdate 无条件覆盖旋转：**旋转 100% 由代码控制**，
        /// 动画的 deltaRotation 完全无效；位移（deltaPosition）方向仍跟随本朝向，不受影响。
        /// 随后执行贴地：只改 Y 吸附地面（爬坡/走楼梯）。
        /// </summary>
        private void LateUpdate()
        {
            ApplyRotation();

            if (snapToGround)
                SnapToGround(false);
        }

        /// <summary>
        /// 向下射线贴地：把角色 Y 吸附到脚下地面高度。
        /// RootMotion 位移是水平的（Y≈0），不贴地则斜坡/楼梯无法行走。
        /// force = true 时直接吸附（用于瞬移到起点后）；否则按 groundSnapSmooth 平滑移动。
        /// </summary>
        private void SnapToGround(bool force)
        {
            Vector3 origin = transform.position + Vector3.up * 0.5f;   // 起点抬高，避免射线从地面内部发射
            if (!Physics.Raycast(origin, Vector3.down, out RaycastHit hit, groundSnapDistance, groundLayer.value))
                return;

            Vector3 pos = transform.position;
            float targetY = hit.point.y;
            if (force || groundSnapSmooth <= 0f)
                pos.y = targetY;
            else
                pos.y = Mathf.MoveTowards(pos.y, targetY, groundSnapSmooth * Time.deltaTime);
            transform.position = pos;
        }

        // ================================================================
        // 速度控制（通过 Animator.speed，不影响动画本身品质）
        // ================================================================
        private void ApplySpeed(bool walking)
        {
            if (animator != null)
                animator.speed = walking ? speedMultiplier : 1f;
        }

        // ================================================================
        // Animator 参数控制
        // ================================================================
        private void SetWalkParams(bool enable)
        {
            if (string.IsNullOrEmpty(walkAnimParamName) || animator == null) return;
            switch (walkAnimParamType)
            {
                case AnimParamType.Bool:
                    animator.SetBool(walkAnimParamName, enable ? walkAnimParamBool : !walkAnimParamBool);
                    break;
                case AnimParamType.Int:
                    animator.SetInteger(walkAnimParamName, enable ? walkAnimParamInt : 0);
                    break;
                case AnimParamType.Float:
                    animator.SetFloat(walkAnimParamName, enable ? walkAnimParamFloat : 0f);
                    break;
                case AnimParamType.Trigger:
                    if (enable) animator.SetTrigger(walkAnimParamName);
                    else animator.ResetTrigger(walkAnimParamName);
                    break;
            }
        }

        private void SetIdleParams(bool enable, PathPointData overridePt)
        {
            // 路径点可覆盖默认待机参数
            string name = idleAnimParamName;
            AnimParamType type = idleAnimParamType;
            bool bVal = idleAnimParamBool;
            int iVal = idleAnimParamInt;
            float fVal = idleAnimParamFloat;
            if (overridePt != null && !string.IsNullOrEmpty(overridePt.idleAnimParamName))
            {
                name = overridePt.idleAnimParamName;
                type = overridePt.idleAnimParamType;
                bVal = overridePt.idleAnimParamBool;
                iVal = overridePt.idleAnimParamInt;
                fVal = overridePt.idleAnimParamFloat;
            }
            if (string.IsNullOrEmpty(name) || animator == null) return;
            switch (type)
            {
                case AnimParamType.Bool:
                    animator.SetBool(name, enable ? bVal : !bVal);
                    break;
                case AnimParamType.Int:
                    animator.SetInteger(name, enable ? iVal : 0);
                    break;
                case AnimParamType.Float:
                    animator.SetFloat(name, enable ? fVal : 0f);
                    break;
                case AnimParamType.Trigger:
                    if (enable) animator.SetTrigger(name);
                    else animator.ResetTrigger(name);
                    break;
            }
        }

        // ================================================================
        // 工具
        // ================================================================
        private bool IsPathPoint(int sampleIndex)
        {
            if (_pointSampleIndices == null) return false;
            for (int i = 0; i < _pointSampleIndices.Length; i++)
                if (_pointSampleIndices[i] == sampleIndex) return true;
            return false;
        }

        private int GetPathPointIndex(int sampleIndex)
        {
            if (_pointSampleIndices == null) return -1;
            for (int i = 0; i < _pointSampleIndices.Length; i++)
                if (_pointSampleIndices[i] == sampleIndex) return i;
            return -1;
        }
    }
}
