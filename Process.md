# NPCPathSystem 工程说明（Process.md）

> **本文件目的**：记录整个工程的代码结构、类间调用关系与关键机制，供 AI 新会话快速理解工程，避免逐文件翻阅源码、节省额度。
> **使用方法**：新对话开始时，把本文件路径（或内容）给 AI：`请阅读 G:\AIWork\Hermes\Unity\NPCPathSystem\Process.md，基于它回答我的问题`。
> 文件随工程一起拷贝到 `Assets/NPCPathSystem/`（不影响 Unity 编译）。

---

## 一、系统职责

Unity 路人 NPC 路径行走系统：在场景中打点编辑多条行走路径（保存为 ScriptableObject），运行时路人通过 **Animator RootMotion** 沿路径行走、到点待机、随机换路。

**10 条核心需求（均已实现）**：
1. RootMotion 动画自带位移（Animator 勾选 Apply Root Motion）
2. 场景打点连曲线（Catmull-Rom，经过每个点，拐弯圆润），自动贴地（向下射线吸附），支持斜坡/楼梯；每点可配待机时间/待机动画参数/待机世界角度
3. 支持多条路径
4. 保存为 ScriptableObject（NPCPathData）
5. 路人随机选路径行走
6. RootMotion 位移方向由路径决定 → 紧贴路径线
7. 到点执行待机行为
8. 走完释放路径，随机新路径（排除刚走完的）
9. 被占用路径其他路人不可选（互斥）
10. 旋转只绕 Y 轴，角色永远垂直站立、绝不倾斜

**后续新增**：玩家可见性防穿帮（机制10）——玩家相机能看到路径起点/终点（或距离 <5m）时：起点不分配新路人（防当面刷新）、走完的路人冻结在终点待机直到玩家移开视线（防当面消失）。

---

## 二、文件清单与职责

| 文件 | 类型 | 职责 |
|------|------|------|
| `Runtime/NPCPathData.cs` | ScriptableObject | 数据资产，`paths: List<PathDefinition>`（右键 Create → NPC → 路径数据 创建） |
| `Runtime/PathDefinition.cs` | [Serializable] 数据+算法 | 单条路径：点列表、isLoop/loopRounds、采样参数；**BuildSamples() 核心采样算法** |
| `Runtime/PathPointData.cs` | [Serializable] 数据 | 单个路径点：position + enableIdle/waitTime/idleAnimParam*/idleRotationY |
| `Runtime/NPCPathManager.cs` | MonoBehaviour | 路人管理器：运行时采样缓存、路径占用表、随机分配（**过滤起点可见路径**）、玩家可见性定时检测（起/终点）、临时待机点 idlePointTrans |
| `Runtime/NPCWalker.cs` | MonoBehaviour | 路人控制器：RootMotion 行走、状态机（Moving/Idling/AwaitingPath/**HeldAtEnd**）、前瞻转向、Animator 参数控制 |
| `Runtime/NPCWaypointEditor.cs` | MonoBehaviour | 场景内编辑组件（可选方式，窗口方式更推荐） |
| `Editor/NPCPathEditorWindow.cs` | EditorWindow | **推荐入口**：Tools → NPC → 路径编辑器；路径总览多色显示；SceneView.duringSceneGui 打点 |
| `Editor/NPCWaypointEditorInspector.cs` | CustomEditor | 场景组件的 Inspector + Scene 交互（可选方式） |

---

## 三、类间调用关系

### 依赖方向
```
NPCWalker ──调用──▶ NPCPathManager ──读取──▶ NPCPathData ──包含──▶ PathDefinition ──包含──▶ PathPointData
(运行时)      TryGetAvailablePath()   (SO资产)      paths[]                    points[]
              GetSamples/GetPointIndices              BuildSamples() 采样
              ReleasePath()

编辑器脚本 ──读写──▶ NPCPathData / PathDefinition / PathPointData（直接改字段 + Undo + SetDirty）
(NPCPathEditorWindow / NPCWaypointEditorInspector)
```

### 运行期时序（关键调用链）
```
Play
└─ NPCPathManager.Awake → RebuildCache()
│    for each path: pathData.paths[i].BuildSamples()   ← 采样点列缓存
│    产出: _sampleCache[i] (Vector3[] 采样点), _pointIndexCache[i] (int[] 路径点→采样点索引)
└─ NPCWalker.Awake → 缓存 animator / FindObjectOfType<NPCPathManager>()
└─ NPCWalker.Start → RequestNewPath(-1)
│    └─ manager.TryGetAvailablePath(exclude) → 随机选未占用路径, 标记占用
│    └─ 取 _samples/_pointSampleIndices 引用; teleportToPathStart 则瞬移到 samples[0]
│    └─ _targetIndex = 1; 状态 → Moving
└─ 每帧:
│    Update: Moving → RotateTowardPath()（前瞻转向）
│            Idling → RotateToIdleYaw() + 倒计时
│            AwaitingPath → 重试定时
│    OnAnimatorMove: Moving 时步进采样点（见机制1）
│    ├─ 到达路径点(IsPathPoint) → HandlePointReached → 配置待机 → Idling
│    ├─ targetIndex 越界 → HandlePathEnd
│    │    ├─ 循环路径: loopRounds 未满 → _targetIndex=0 下一圈（不检查可见性）
│    │    ├─ 终点玩家可见 → HeldAtEnd 冻结（一直播终点待机，见机制10）
│    │    └─ 否则: FinishPath → manager.ReleasePath → RequestNewPath(排除刚走完的)
│    │         └─ 失败(无可用路径): 世界坐标同步到 manager.idlePointTrans 临时等待（见机制11）
│    └─ HeldAtEnd: 每帧查 manager.IsEndVisible → 不可见 → FinishPath 正常换路
└─ Idling 计时结束 → OnIdleFinished → 恢复行走参数 → Moving
```

另外：NPCPathManager.Update 每 visibilityCheckInterval(0.25s) 重算所有路径起/终点可见性（见机制10）。

---

## 四、核心机制详解

### 机制 1：RootMotion 行走（原生驱动 + 旋转导向，代码不接管位置）
- **前提**：Animator 勾选 Apply Root Motion；走路动画必须带根位移（否则角色不动）
- **核心设计**：**不写 OnAnimatorMove**，位置由 Unity 动画系统原生应用（`animator.deltaPosition` 自动加到 transform）
  - 位移方向 = 角色当前朝向 → 代码只负责把角色**旋转到路径方向**，位移自然贴合路径线
  - **无滑步**：位置完全由动画决定，代码不量化、不贴采样线
- 每帧顺序：Update（前瞻转向，旋转朝向路径）→ 动画更新（RootMotion 位移沿新朝向应用；deltaRotation 叠加被无视）→ LateUpdate（**覆盖旋转：动画 deltaRotation 无效** + 贴地吸附 Y）
- **速度倍率**：通过 `animator.speed`（走路 = speedMultiplier，待机/等待 = 1f），不影响动画品质
- **贴地（SnapToGround）**：RootMotion 位移是水平的（Y≈0），爬坡/走楼梯靠 LateUpdate 中每帧向下射线把角色 Y 吸附到脚下地面（`snapToGround` 默认开，参数：groundLayer / groundSnapDistance / groundSnapSmooth 平滑限速，楼梯建议 6~10）；瞬移到起点后立即强制贴地一次，避免飘落。**贴地只改 Y，不影响水平动画位移 → 无滑步**
- 角色可能不完全落在采样线上（真人走路也会切弯）→ 贴线精度由 前瞻距离 + 转向速度 控制

### 机制 2：曲线采样（PathDefinition.BuildSamples）
流程：Catmull-Rom 密集采样 → 累积弧长 → 按 sampleSpacing 弧长均匀化 → 路径点(anchor)与首尾强制保留
- Catmull-Rom：每段 4 控制点（前后点），**曲线经过每个路径点**；边界段重复端点；循环路径环绕取点
- 弧长均匀化：保证路人**线速度均匀**（否则曲线段疏密不均 → 快慢不均）
- **anchor 强制保留**：均匀化会丢弃过近的点，路径点用 isAnchor 标记强制保留 → 保证待机触发点精确存在（误差 < 0.001m，有单元测试验证）
- **首尾端点强制保留**：否则终点可能被去重丢弃 → 循环路径闭合偏差（修复过的 bug）
- 输出：`samples[]`（行走点列）+ `pointSampleIndices[]`（每个原始路径点在 samples 中的索引）+ `totalLength`
- 备注：Catmull-Rom 直角拐弯曲线外扩，总长略大于折线长度，属正常
- **性能（重要）**：`BuildSamples()` 带缓存失效检查（`NeedsRebuild`/`UpdateCache`：路径点位置/数量 + isLoop/segmentsPerSegment/sampleSpacing 未变则直接复用上次结果）。⚠️ 编辑器 Scene 视图每帧绘制都调用 BuildSamples——20 条 × 80 点全量重算 ≈ 300 万次运算/帧会卡死编辑器；缓存后每帧仅 ~1600 次 Vector3 比较。路径数据变化（打点/拖动/改参数）自动触发重算，实时生效

### 机制 3：路径占用与随机分配（NPCPathManager）
- `bool[] _occupied`：一条路径同一时间只允许一个路人
- `TryGetAvailablePath(int excludeIndex, out pathIndex)`：收集未占用、≠ excludeIndex、**且起点当前未被玩家看到**（机制10）的路径 → 随机 → 标记占用；起点可见的路径被跳过（防当面刷新），全部可用路径起点都可见时返回 false
- 全部占用/全可见 → 返回 false → 路人 AwaitingPath 定时重试（pathRetryInterval + 随机 0~2s）
- 循环路径：走完 `loopRounds` 圈才释放（0 = 无限，永久占用该路径）

### 机制 4：路人状态机（NPCWalker）
```
        ┌─────────── 到达待机路径点 ───────────┐
        ▼                                     │
   Moving ──────────────▶ Idling ──计时结束──▶ Moving
      │                                        ▲
      │ 走完(非循环/圈数满)                     │ RequestNewPath 成功
      ▼                                        │
   终点可见? ──是──▶ HeldAtEnd(终点冻结待机)     │
      │否                 │终点不可见了           │
      ▼                   ▼                    │
   FinishPath(释放路径) ──TryGetAvailablePath 失败──▶ AwaitingPath ──重试──┘
```
- FinishPath 后无新路径：若 Manager 配置了 `idlePointTrans`，Walker 先把世界坐标同步到该点再进入 AwaitingPath 重试（见机制11）
- `_targetIndex`：下一个要到达的采样点索引（单调递增；循环路径走完归零）
- `_loopCount`：循环路径已走圈数
- **到达判定（CheckArrival）**：位置由动画控制无法精确落在采样点，用**水平距离 < arriveDistance（默认0.3m）或目标点已在身后（投影 < 0，防急弯卡死）**判定到达；到达后若该采样点是路径点（∈ _pointSampleIndices）则触发待机

### 机制 5：旋转（NPCWalker，永远只绕 Y 轴）
- 所有旋转只执行 `transform.rotation = Quaternion.Euler(0f, yaw, 0f)` → X/Z 恒 0，物理上不可能倾斜（需求 8）
- **旋转 100% 由代码控制**：维护私有 `_currentYaw`，`RotateYTowards` 对它做 `Mathf.DeltaAngle` 差角 + 每帧 clamp（rotationSpeed 度/秒），再 `ApplyRotation()` 写入 transform
- **LateUpdate 无条件 ApplyRotation()**：动画更新阶段 Unity 会把 RootMotion 的 `deltaRotation`（走路动画根骨骼每帧微小摆动，±0.5°级）叠加到 transform 上，若放任不管，朝向会在目标角附近高频抖动 → **视觉卡顿**；LateUpdate 覆盖后动画的 deltaRotation 完全无效，位移方向仍跟随代码朝向（deltaPosition 应用在动画阶段，方向 = 当时 transform.forward = 代码朝向）
- **Moving 时 = 前瞻转向**（转弯平滑的关键）：
  - 目标 = `GetLookAheadPoint()`：沿曲线从角色位置累积 `lookAheadDistance`(默认0.8m) 弧长，在最后一段**线性插值**出的连续前瞻点
  - 前瞻点随角色前进在曲线上**连续滑动** → 目标角度每帧连续微调，**无任何跳变** → 旋转绝对平滑
  - ⚠️ 旧实现返回"距离≥阈值的固定采样点"，切换瞬间目标角度跳变（急弯可达 10~20°），clamp 限速追赶 → **"转一下停一下"的阶梯卡顿**（已修复）
  - 循环路径 `% count` 绕回；非循环到末尾返回终点；每帧 O(前瞻覆盖点数)≈6 次迭代
- **Idling 时 = 朝 idleRotationY**（世界绝对角度，0=+Z，90=+X）

### 机制 6：待机行为（路径点配置 → 执行）
- 配置在 `PathPointData`：enableIdle / waitTime / idleAnimParamName+Type+Value（Bool/Int/Float/Trigger）/ idleRotationY
- 进入（HandlePointReached）：`SetWalkParams(false)` 关行走动画 → `SetIdleParams(true, pt)` 开待机动画（**路径点参数覆盖 Walker 默认**）→ 旋转到 idleRotationY → 计时
- 结束（OnIdleFinished）：恢复行走参数 → `_targetIndex++` 继续走

### 机制 7：Animator 参数控制
- Walker 上两组可配置：`walkAnimParam*`（行走）、`idleAnimParam*`（默认待机）
- Bool：enable 设配置值 / 关闭设反值；Int/Float：关闭设 0；Trigger：SetTrigger / ResetTrigger
- 参数名为空 = 不设置（用户状态机可只用默认状态切换）

### 机制 8：编辑器窗口（NPCPathEditorWindow，推荐入口）
- `[MenuItem("Tools/NPC/路径编辑器 (Path Editor)")]`；资产右键菜单 `Assets/NPC/在路径编辑器中打开`
- 窗口持有全部编辑状态（pathData/editingPathIndex/selectedPointIndex/addPointMode/groundLayer/showAllPaths），不依赖场景物体
- **Scene 交互通过 `SceneView.duringSceneGui` 静态事件**：OnEnable 注册 / OnDisable 注销（窗口开着即生效，无需选中物体）
- 路径总览：`showAllPaths=true` 时所有路径用 10 色调色板（`GetPathColor(i)`）绘制曲线+箭头+点，当前编辑路径提亮
- **待机点可视化**：`enableIdle` 的点 = 橙色大球（1.5 倍）+ 竖直短线 + 水平光环（比普通点醒目）；`idleRotationY` 非 0（约等于 0 视为 0）时从球边缘在水平面画**黄色箭头**指示待机面朝方向，一直显示（选中与否都显示）；总览模式（showAllPaths）同样绘制（普通点仍按路径色）
- **起点可视化**：每条路径第 1 个点（points[0]）= **亮绿方块**（与圆球节点明显区分）；若该点同时启用待机则为**橙色方块**（保留待机识别，仍带竖线/光环/箭头）；当前编辑路径的起点上方显示 `Start` 文字标签，总览模式只画方块不画文字（避免多条路径文字遮挡）
- 打点：addPointMode 下左键点击 → `HandleUtility.GUIPointToWorldRay` + `Physics.Raycast` → 命中且 normal.y>0.3 → 向下二次射线吸附（SnapToGround）→ AddPointAt；**Esc 退出**（右键保留给 Scene 视角操作）
- **插入**：① 按钮式：选中点后在点面板点「插入到点之前/之后」，新点 = 选中点沿路径方向偏移 0.5m（`ForwardDirAt`：优先 下一点→本点 方向，首尾点用相邻方向；`snapToGround` 开启时再吸附地面），插到 `points` 对应位置；② Scene 式：勾选「插入模式」（与打点模式互斥）后点击曲线附近 → `InsertPointNearClick`：用 `BuildSamples()` 的采样点列 + `pointSampleIndices` 找最近的路径段（循环路径最后一段为采样数组绕回段），新点插在该段第二个锚点之前（循环末段插到末尾）
- **复制**：选中点后面板点「复制该点」→ `PathPointData.Clone()` 深拷贝全部属性（位置+待机配置）→ 紧跟选中点之后插入，位置沿路径方向偏移 0.5m（避免完全重叠）
- 插入/复制的新点一律**自动选中**（`selectedPointIndex` 指向新点，可立即拖手柄微调）；Undo 名称区分「插入路径点」「复制路径点」
- 窗口关闭存 EditorPrefs（资产路径），重开自动恢复
- 地面层级编辑：`EditorGUILayout.MaskField` + `UnityEditorInternal.InternalEditorUtility.layers`（⚠️ LayerMaskField 在该程序集不可用）

### 机制 9：场景组件方式（NPCWaypointEditor + Inspector，可选）
- 与窗口功能等价：选中组件物体时 OnSceneGUI 画线/打点/手柄；Inspector 面板操作；待机点可视化与窗口一致（橙色大球+竖线+水平光环，`idleRotationY` 非 0 画黄色角度箭头），起点为亮绿方块 + `Start` 标签
- 插入/复制与窗口一致：Inspector 选中点面板的「插入到点之前/之后」「复制该点」按钮；组件 Inspector 的「插入模式」开关（`insertPointMode` 字段，与 addPointMode 互斥）在 Scene 点击曲线插入；新点偏移 0.5m 并自动选中
- ⚠️ 两种编辑器勿同时并行改同一资产

### 机制 10：玩家可见性防穿帮（NPCPathManager + NPCWalker，2026-08 新增）
**目的**：防止玩家看到 NPC 在面前突然刷新（瞬移到起点）或突然消失（走完换路瞬移走）。
- **可见性判定（NPCPathManager.RefreshVisibility）**：每 `visibilityCheckInterval`(默认 0.25s) 重算一次，写入 `_startVisible[]`/`_endVisible[]` 缓存，Walker 每帧只读缓存（零开销）。取点用采样缓存：`samples[0]`=起点、`samples[last]`=终点
- **判定规则（IsPointVisibleToPlayer）**：① 与相机距离 < `endpointHideDistance`(默认 5m) → 可见（含背后，防回头瞬间穿帮）；② 否则 `Camera.WorldToViewportPoint` 判断是否在视锥内（z>0 且 x/y∈[0,1]）。**不做遮挡检测**（隔墙也算可见，宁可多等不穿帮）。相机 = `playerCamera` 字段，留空自动 `Camera.main`（每次刷新时重新获取，运行中换相机自动跟随）；**没有相机时全部视为不可见**（不阻止任何刷新/换路）
- **起点防刷新**：`TryGetAvailablePath` 过滤掉起点可见的路径（`!IsStartVisible(i)`）；全部可用路径起点都可见 → 返回 false → 路人 AwaitingPath 原地待机重试（复用现有重试机制）
- **终点防消失**：`HandlePathEnd` 走完时 `IsEndVisible(当前路径)` → 不释放不换路，进入 `HeldAtEnd` 冻结态：关行走动画、一直播放终点待机（终点路径点配置了 enableIdle → 用该点的待机参数+idleRotationY；未配置 → Walker 默认待机参数+保持当前朝向）。每帧查 `IsEndVisible` → 不可见 → `FinishPath()`（原释放+换路逻辑）
- **循环路径**：`loopRounds` 未走完时直接下一圈，**不做可见性检查**；圈数走完按非循环处理（同样会冻结）
- 闭环效果：NPC 消失时玩家必然看不到它的位置；新路径起点玩家也必然看不到 → 永远不会当面刷新/消失

### 机制 11：临时待机点 idlePointTrans（NPCPathManager + NPCWalker，2026-09 新增）
**目的**：走完路径且暂无新路径可走（全被占用/起点全被玩家看到）时，把路人集中临时安放到场景指定点等待，而不是散落在各条路径终点。
- Manager 新增外部引用字段 `idlePointTrans` + 查询方法 `TryGetIdlePointPosition(out pos)`（未赋值返回 false）
- Walker 的 `FinishPath()` 改为检查 `RequestNewPath` 返回值（返回类型改为 bool）：失败 → `MoveToIdlePoint()`：`transform.position = idlePointTrans.position`，**只同步世界坐标、不改变父节点**，随后照常 AwaitingPath 定时重试
- 移动后 `SnapToGround(true)` 强制贴地一次（与瞬移到路径起点一致）；重试成功后按 `teleportToPathStart` 正常出发
- `idlePointTrans` 留空 = 行为与之前完全一致（原地等待）；Start 首次申请失败不触发（仅 FinishPath 路径触发）

---

## 五、关键约束与坑（改代码必读）

1. **走路动画必须带根位移**，否则角色原地不动（RootMotion 位移为 0，旋转无意义）
2. **ApplyRootMotion 必须勾选**（不勾选会警告）
3. **旋转绝不用 LookAt / 绝不设置 X/Z 旋转** —— 用户明确要求永不倾斜（需求 8）；旋转 100% 代码控制（_currentYaw + LateUpdate 覆盖动画 deltaRotation，同时消除抖动卡顿）
4. **不写 OnAnimatorMove**（写了 Unity 就不再自动应用根位移，会退回到代码接管位置）
5. 打点模式下**右键是场景视角操作**，退出只能用 Esc（用户明确要求，曾改过）
6. **撤销顺序**：Inspector/窗口改 SO 数据用"先读局部变量 → 检测变化 → 再 Undo.RecordObject + 赋值"模式；PositionHandle 拖动是"EndChangeCheck 后再 RecordObject"（值未写回，顺序正确）
7. 编辑器所有修改 SO 后必须 `EditorUtility.SetDirty`；结构性操作（增删路径/点）用 Undo.RecordObject
8. 采样间距（sampleSpacing 默认 0.15m）决定曲线精细度；楼梯建议**每级台阶打点**（曲线贴合台阶、方向指引准），斜坡高度由运行时**贴地射线**吸附（不再依赖采样线高度）
9. 路径点少于 2 个的路径会被跳过（采样为空，Walker 警告并释放）
10. 循环路径无限圈 = 永久占用，其他路人不可选
11. **贴地（SnapToGround）只改 Y**：RootMotion 位移是水平的，爬坡/走楼梯靠 LateUpdate 向下射线吸附 Y（参数 groundLayer/groundSnapDistance/groundSnapSmooth）；与水平移动互不干扰
12. 楼梯台阶过渡观感由 groundSnapSmooth 控制：过小会"飘"，过大会"瞬移跳阶"，建议 6~10 实测调
13. **可见性防穿帮依赖 Manager.Update 定时刷新**（0.25s）：玩家高速转身瞬间理论上有最长 0.25s 的检测延迟，但距离判定（<5m 含背后）兜底了近距离情况； HeldAtEnd 冻结期间路径**仍被占用**（其他路人不会选到它）；只有一条路径且起点一直可见时，路人会一直 AwaitingPath 不出现（预期行为）

---

## 六、编译验证命令（Windows git-bash + Unity 6 / 6000.6.0f1）

> **2026-09-21 起本机 Unity 为 6（6000.6.0f1），装在 `G:\SoftWare\Unity`**，工程已在该版本下验证通过（Runtime + Editor 0 错误；唯一警告：`FindObjectOfType` 在 Unity 6 被标记 obsolete → CS0618，位于 NPCWalker.Awake，属弃用提示非错误，如需消除可改为 `FindAnyObjectByType<NPCPathManager>()`（2022.3+ 也有该方法））。旧机 Unity 2022.3.62f3c1 的验证结论仍有效。

**标准入口（推荐）**：工程根目录 `verify.sh` 一键验证：
```bash
cd /g/AIWork/Hermes/Unity/NPCPathSystem
bash verify.sh                       # 默认使用 /g/SoftWare/Unity（Unity 6）
bash verify.sh /d/其他Unity根目录     # Unity 版本/路径不同时传根目录覆盖
```
包含：① Runtime + Editor 离线编译；② 对刚编译出的真实 NPCRuntime.dll 跑 BuildSamples 缓存行为断言（首次构建/anchor 保留/无变化复用数组/位置或间距变化触发重算/清空点安全）。退出码 0 = 全部通过。

等价手工命令：

```bash
cd /g/AIWork/Hermes/Unity/NPCPathSystem
MONO="/g/SoftWare/Unity/Editor/Data/MonoBleedingEdge/bin/mono.exe"
CSC="/g/SoftWare/Unity/Editor/Data/MonoBleedingEdge/lib/mono/4.5/csc.exe"
UE="/d/UnityHub/Editor/2022.3.62f3c1/Editor/Data/Managed/UnityEngine"
NS="$UE/../MonoBleedingEdge/lib/mono/4.5/Facades/netstandard.dll"
REF="-r:$NS"; for f in "$UE"/*.dll; do REF="$REF -r:$f"; done
# Runtime
"$MONO" "$CSC" -nologo -target:library -out:/tmp/NPCRuntime.dll -langversion:latest $REF Runtime/*.cs
# Editor（需先编译 Runtime）
"$MONO" "$CSC" -nologo -target:library -out:/tmp/NPCEditor.dll -langversion:latest -r:/tmp/NPCRuntime.dll $REF Editor/*.cs
```
- 注意：所有路径参数需 cygpath -w 转 Windows 格式（mono 是 Windows 程序）
- 采样算法可用独立 exe 单测（引用 NPCRuntime.dll + UnityEngine 模块 dll，MONO_PATH 指向 UnityEngine 目录），曾验证 6 项：路径点精确保留/循环闭合/斜坡插值/密集点/两点路径/单点容错

---

## 七、扩展点（未实现，可在此基础上加）

- 批量生成路人（Instantiate NPCWalker 预制体，自动经 Manager 分配）
- 路人避让/间距约束（当前靠占用互斥规避，无碰撞避让）
- LineRenderer 运行时显示路径调试
