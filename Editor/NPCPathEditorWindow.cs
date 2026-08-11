using UnityEditor;
using UnityEngine;

namespace NPCPathSystem
{
    /// <summary>
    /// 独立路径编辑器窗口（推荐入口）：
    /// 顶部菜单 Tools → NPC → 路径编辑器 打开。
    /// - 不依赖场景空物体，直接编辑 NPCPathData 资产
    /// - 路径总览：所有路径以不同颜色在 Scene 视图同时显示
    /// - 打点 / 点列表 / 待机配置 / 手柄微调 与场景内编辑功能一致
    /// </summary>
    public class NPCPathEditorWindow : EditorWindow
    {
        private const string PrefsPathKey = "NPCPathSystem.PathEditor.PathData";
        private const float InsertOffsetDistance = 0.5f;   // 插入/复制的新点沿路径方向偏移距离（避免与源点完全重叠）

        // 路径总览调色板（超过 10 条自动循环）
        private static readonly Color[] PathColors =
        {
            new Color(1f, 0.42f, 0.42f),    // 红
            new Color(0.42f, 1f, 0.5f),     // 绿
            new Color(0.45f, 0.6f, 1f),     // 蓝
            new Color(1f, 0.82f, 0.3f),     // 黄
            new Color(0.85f, 0.45f, 1f),    // 紫
            new Color(0.35f, 0.95f, 0.95f), // 青
            new Color(1f, 0.62f, 0.3f),     // 橙
            new Color(0.65f, 0.9f, 0.35f),  // 黄绿
            new Color(1f, 0.52f, 0.72f),    // 粉
            new Color(0.55f, 0.7f, 0.4f),   // 墨绿
        };

        [MenuItem("Tools/NPC/路径编辑器 (Path Editor)")]
        public static void OpenWindow()
        {
            NPCPathEditorWindow w = GetWindow<NPCPathEditorWindow>("NPC 路径编辑器");
            w.minSize = new Vector2(380, 480);
            w.Show();
        }

        [MenuItem("Assets/NPC/在路径编辑器中打开", false, 20)]
        public static void OpenFromAsset()
        {
            NPCPathData so = Selection.activeObject as NPCPathData;
            if (so == null) return;
            OpenWindow();
            NPCPathEditorWindow w = GetWindow<NPCPathEditorWindow>();
            w.pathData = so;
            w.SavePrefs();
        }

        [MenuItem("Assets/NPC/在路径编辑器中打开", true)]
        private static bool OpenFromAssetValidate()
        {
            return Selection.activeObject is NPCPathData;
        }

        // ================================================================
        // 编辑状态
        // ================================================================
        public NPCPathData pathData;
        public int editingPathIndex = 0;
        public bool showAllPaths = true;   // 总览：Scene 显示所有路径（多色）

        private int selectedPointIndex = -1;   // 当前选中的路径点索引
        private int selectedPathIndex = -1;    // 选中点所属路径索引
        private bool addPointMode = false;
        private bool insertPointMode = false;  // 插入模式：点击曲线在两点之间插入新点（与打点模式互斥）
        private LayerMask groundLayer = ~0;
        private bool snapToGround = true;
        private float snapMaxDistance = 100f;
        private Vector2 scrollPos;

        private void OnEnable()
        {
            SceneView.duringSceneGui += OnSceneGUI;
            // 恢复上次编辑的资产
            string assetPath = EditorPrefs.GetString(PrefsPathKey, "");
            if (!string.IsNullOrEmpty(assetPath))
                pathData = AssetDatabase.LoadAssetAtPath<NPCPathData>(assetPath);
        }

        private void OnDisable()
        {
            SceneView.duringSceneGui -= OnSceneGUI;
            SavePrefs();
        }

        private void SavePrefs()
        {
            string assetPath = pathData != null ? AssetDatabase.GetAssetPath(pathData) : "";
            EditorPrefs.SetString(PrefsPathKey, assetPath);
        }

        /// <summary>路径索引 → 总览颜色</summary>
        public static Color GetPathColor(int index)
        {
            return PathColors[index % PathColors.Length];
        }

        // ================================================================
        // 窗口面板
        // ================================================================
        private void OnGUI()
        {
            DrawAssetBar();
            if (pathData == null)
            {
                EditorGUILayout.HelpBox("请创建或拖入一个 NPC Path Data 资产。\n也可以：Project 窗口右键 → Create → NPC → 路径数据 (Path Data)", MessageType.Info);
                return;
            }

            DrawPathOverview();
            EditorGUILayout.Space();

            PathDefinition def = CurrentDef();
            if (def != null)
            {
                DrawPathSettings(def);
                EditorGUILayout.Space();
                DrawPointButtons(def);
                DrawPointList(def);
                if (selectedPointIndex >= 0 && selectedPathIndex == editingPathIndex)
                    DrawSelectedPointDetails(def);
            }

            EditorGUILayout.Space();
            DrawSceneSettings();

            if (GUI.changed && pathData != null)
                EditorUtility.SetDirty(pathData);
        }

        private void DrawAssetBar()
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.PrefixLabel("路径数据资产");
            pathData = (NPCPathData)EditorGUILayout.ObjectField(pathData, typeof(NPCPathData), false);
            if (GUILayout.Button("选择…", GUILayout.Width(56)))
                EditorGUIUtility.ShowObjectPicker<NPCPathData>(pathData, false, "", 0);
            EditorGUILayout.EndHorizontal();
            if (GUILayout.Button("＋ 新建路径数据资产 (Create Path Data)"))
                CreateNewPathData();
            EditorGUILayout.Space();
        }

        private void OnObjectPickerClosed(int id)
        {
            Object picked = EditorGUIUtility.GetObjectPickerObject();
            if (picked is NPCPathData) pathData = (NPCPathData)picked;
        }

        /// <summary>路径总览：列出全部路径，色块 + 名称，点击切换当前编辑路径</summary>
        private void DrawPathOverview()
        {
            EditorGUILayout.LabelField("路径总览（共 " + pathData.paths.Count + " 条）", EditorStyles.boldLabel);
            showAllPaths = EditorGUILayout.ToggleLeft("Scene 视图显示所有路径（不同颜色区分）", showAllPaths);

            if (pathData.paths.Count > 0)
            {
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                for (int i = 0; i < pathData.paths.Count; i++)
                {
                    PathDefinition def = pathData.paths[i];
                    bool isEditing = (i == editingPathIndex);
                    EditorGUILayout.BeginHorizontal();

                    // 颜色块
                    Rect colorRect = GUILayoutUtility.GetRect(16, 16, GUILayout.Width(18), GUILayout.Height(18));
                    EditorGUI.DrawRect(colorRect, GetPathColor(i));
                    GUILayout.Space(6);

                    // 路径名（点击 = 设为当前编辑路径）
                    string label = def.pathName
                        + "（" + def.points.Count + "点"
                        + (def.isLoop ? " 循环" : "")
                        + (isEditing ? " ◀编辑中" : "") + "）";
                    if (GUILayout.Button(label, isEditing ? EditorStyles.boldLabel : EditorStyles.label))
                    {
                        editingPathIndex = i;
                        selectedPointIndex = -1;
                        selectedPathIndex = -1;
                    }

                    if (GUILayout.Button("X", GUILayout.Width(22)))
                        RemovePath(i);

                    EditorGUILayout.EndHorizontal();
                }
                EditorGUILayout.EndVertical();
            }

            if (GUILayout.Button("＋ 添加路径"))
                AddPath();
        }

        private void DrawPathSettings(PathDefinition def)
        {
            EditorGUILayout.LabelField("当前编辑路径设置", EditorStyles.boldLabel);

            string newName = EditorGUILayout.TextField("路径名", def.pathName);
            bool newLoop = EditorGUILayout.Toggle("循环路径（首尾相连）", def.isLoop);
            int newRounds = def.loopRounds;
            if (newLoop)
                newRounds = EditorGUILayout.IntField("循环圈数（0=无限）", def.loopRounds);
            float newSpacing = EditorGUILayout.FloatField("采样间距（米）", def.sampleSpacing);
            int newSegs = EditorGUILayout.IntField("每段曲线细分", def.segmentsPerSegment);

            if (newName != def.pathName || newLoop != def.isLoop || newRounds != def.loopRounds
                || !Mathf.Approximately(newSpacing, def.sampleSpacing) || newSegs != def.segmentsPerSegment)
            {
                Undo.RecordObject(pathData, "修改路径设置");
                def.pathName = newName;
                def.isLoop = newLoop;
                def.loopRounds = newRounds;
                def.sampleSpacing = newSpacing;
                def.segmentsPerSegment = newSegs;
                EditorUtility.SetDirty(pathData);
            }
        }

        private void DrawPointButtons(PathDefinition def)
        {
            EditorGUILayout.LabelField("路径点管理（" + def.pathName + "）", EditorStyles.boldLabel);
            // 打点/插入两模式互斥：勾选任一自动关闭另一个
            bool oldAdd = addPointMode, oldInsert = insertPointMode;
            addPointMode = EditorGUILayout.ToggleLeft(
                "打点模式：在 Scene 视图点击地面添加路径点（Esc 退出）", addPointMode);
            insertPointMode = EditorGUILayout.ToggleLeft(
                "插入模式：在 Scene 视图点击曲线，在最近的两点之间插入路径点（Esc 退出）", insertPointMode);
            if (addPointMode && insertPointMode)
            {
                if (addPointMode != oldAdd) insertPointMode = false;      // 刚勾选打点 → 关插入
                else if (insertPointMode != oldInsert) addPointMode = false; // 刚勾选插入 → 关打点
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("清空所有点"))
            {
                if (def.points.Count > 0)
                {
                    Undo.RecordObject(pathData, "清空路径点");
                    def.points.Clear();
                    selectedPointIndex = -1;
                    EditorUtility.SetDirty(pathData);
                }
            }
            if (GUILayout.Button("删除最后一个点"))
            {
                if (def.points.Count > 0)
                {
                    Undo.RecordObject(pathData, "删除路径点");
                    def.points.RemoveAt(def.points.Count - 1);
                    if (selectedPointIndex >= def.points.Count) selectedPointIndex = -1;
                    EditorUtility.SetDirty(pathData);
                }
            }
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.LabelField("当前路径点数：" + def.points.Count);
        }

        private void DrawPointList(PathDefinition def)
        {
            if (def.points.Count == 0)
            {
                EditorGUILayout.HelpBox("当前路径还没有路径点。\n① 勾选上方[打点模式] ② 在 Scene 视图点击地面添加（自动吸附地面）。", MessageType.Info);
                return;
            }
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            scrollPos = EditorGUILayout.BeginScrollView(scrollPos, GUILayout.MaxHeight(150));
            for (int i = 0; i < def.points.Count; i++)
            {
                PathPointData pt = def.points[i];
                bool isSel = (i == selectedPointIndex && selectedPathIndex == editingPathIndex);
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button((isSel ? "▶ " : "") + "点" + i, GUILayout.Width(58)))
                {
                    selectedPointIndex = i;
                    selectedPathIndex = editingPathIndex;
                }
                GUILayout.Label(pt.position.ToString("F1") + (pt.enableIdle ? "  [待机" + pt.waitTime + "s]" : ""));
                if (GUILayout.Button("X", GUILayout.Width(24)))
                {
                    Undo.RecordObject(pathData, "删除路径点");
                    def.points.RemoveAt(i);
                    if (selectedPointIndex == i) selectedPointIndex = -1;
                    EditorUtility.SetDirty(pathData);
                }
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();
        }

        private void DrawSelectedPointDetails(PathDefinition def)
        {
            if (selectedPointIndex >= def.points.Count)
            {
                selectedPointIndex = -1;
                return;
            }
            PathPointData pt = def.points[selectedPointIndex];
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("选中点：点" + selectedPointIndex + "（Scene 视图拖动黄色手柄可微调位置）", EditorStyles.boldLabel);

            // 插入 / 复制操作（新点自动选中，可立即拖手柄微调）
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("插入到点之前"))
                InsertPointRelative(def, selectedPointIndex, -1);
            if (GUILayout.Button("插入到点之后"))
                InsertPointRelative(def, selectedPointIndex, +1);
            if (GUILayout.Button("复制该点"))
                DuplicatePoint(def, selectedPointIndex);
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.LabelField("新点沿路径方向偏移 " + InsertOffsetDistance + "m，插入后自动选中（黄色手柄可微调）", EditorStyles.miniLabel);

            // 先读局部变量，检测到变化后再统一写回（保证 Undo 正确）
            Vector3 newPos = EditorGUILayout.Vector3Field("位置", pt.position);
            bool newEnable = EditorGUILayout.Toggle("启用待机", pt.enableIdle);
            float newWait = pt.waitTime;
            string newAnimName = pt.idleAnimParamName;
            AnimParamType newAnimType = pt.idleAnimParamType;
            bool newAnimBool = pt.idleAnimParamBool;
            int newAnimInt = pt.idleAnimParamInt;
            float newAnimFloat = pt.idleAnimParamFloat;
            float newRotationY = pt.idleRotationY;
            if (newEnable)
            {
                newWait = EditorGUILayout.FloatField("待机时长（秒）", pt.waitTime);
                EditorGUILayout.LabelField("待机动画参数（触发待机动画用）", EditorStyles.miniBoldLabel);
                newAnimName = EditorGUILayout.TextField("参数名（空=用 NPCWalker 默认）", pt.idleAnimParamName);
                newAnimType = (AnimParamType)EditorGUILayout.EnumPopup("参数类型", pt.idleAnimParamType);
                switch (newAnimType)
                {
                    case AnimParamType.Bool: newAnimBool = EditorGUILayout.Toggle("触发值", pt.idleAnimParamBool); break;
                    case AnimParamType.Int: newAnimInt = EditorGUILayout.IntField("触发值", pt.idleAnimParamInt); break;
                    case AnimParamType.Float: newAnimFloat = EditorGUILayout.FloatField("触发值", pt.idleAnimParamFloat); break;
                }
                newRotationY = EditorGUILayout.FloatField("待机面朝角度（世界 Yaw°）", pt.idleRotationY);
            }

            if (newPos != pt.position || newEnable != pt.enableIdle || newWait != pt.waitTime
                || newAnimName != pt.idleAnimParamName || newAnimType != pt.idleAnimParamType
                || newAnimBool != pt.idleAnimParamBool || newAnimInt != pt.idleAnimParamInt
                || newAnimFloat != pt.idleAnimParamFloat || newRotationY != pt.idleRotationY)
            {
                Undo.RecordObject(pathData, "修改路径点");
                pt.position = newPos;
                pt.enableIdle = newEnable;
                pt.waitTime = newWait;
                pt.idleAnimParamName = newAnimName;
                pt.idleAnimParamType = newAnimType;
                pt.idleAnimParamBool = newAnimBool;
                pt.idleAnimParamInt = newAnimInt;
                pt.idleAnimParamFloat = newAnimFloat;
                pt.idleRotationY = newRotationY;
                EditorUtility.SetDirty(pathData);
            }
        }

        private void DrawSceneSettings()
        {
            EditorGUILayout.LabelField("地面检测设置", EditorStyles.boldLabel);
            groundLayer = EditorGUILayout.MaskField("地面层级", groundLayer.value,
                UnityEditorInternal.InternalEditorUtility.layers);
            snapToGround = EditorGUILayout.Toggle("打点自动吸附地面", snapToGround);
            snapMaxDistance = EditorGUILayout.FloatField("吸附最大距离", snapMaxDistance);
        }

        // ================================================================
        // 数据操作
        // ================================================================
        private PathDefinition CurrentDef()
        {
            if (pathData == null || pathData.paths.Count == 0) return null;
            if (editingPathIndex < 0 || editingPathIndex >= pathData.paths.Count)
                editingPathIndex = 0;
            return pathData.paths[editingPathIndex];
        }

        private void AddPath()
        {
            if (pathData == null) return;
            Undo.RecordObject(pathData, "添加路径");
            PathDefinition def = new PathDefinition();
            def.pathName = "路径 " + (pathData.paths.Count + 1);
            pathData.paths.Add(def);
            editingPathIndex = pathData.paths.Count - 1;
            selectedPointIndex = -1;
            selectedPathIndex = -1;
            EditorUtility.SetDirty(pathData);
        }

        private void RemovePath(int index)
        {
            if (pathData == null || index < 0 || index >= pathData.paths.Count) return;
            Undo.RecordObject(pathData, "删除路径");
            pathData.paths.RemoveAt(index);
            if (pathData.paths.Count > 0)
                editingPathIndex = Mathf.Clamp(editingPathIndex, 0, pathData.paths.Count - 1);
            else
                editingPathIndex = 0;
            selectedPointIndex = -1;
            selectedPathIndex = -1;
            EditorUtility.SetDirty(pathData);
        }

        private void CreateNewPathData()
        {
            string assetPath = EditorUtility.SaveFilePanelInProject("保存路径数据", "NPC Path Data", "asset", "选择保存位置");
            if (string.IsNullOrEmpty(assetPath)) return;
            NPCPathData so = ScriptableObject.CreateInstance<NPCPathData>();
            AssetDatabase.CreateAsset(so, assetPath);
            AssetDatabase.SaveAssets();
            pathData = so;
            SavePrefs();
        }

        private void AddPointAt(Vector3 worldPos)
        {
            PathDefinition def = CurrentDef();
            if (def == null)
            {
                Debug.LogWarning("[路径编辑器] 请先在窗口的[路径总览]中添加/选择一条路径，再打点。");
                return;
            }
            Undo.RecordObject(pathData, "添加路径点");
            def.points.Add(new PathPointData { position = worldPos });
            selectedPointIndex = def.points.Count - 1;
            selectedPathIndex = editingPathIndex;
            EditorUtility.SetDirty(pathData);
        }

        /// <summary>在指定索引处插入新点（自动吸附地面 + 自动选中新点）</summary>
        private void InsertPointAt(PathDefinition def, int index, Vector3 pos)
        {
            if (def == null) return;
            Undo.RecordObject(pathData, "插入路径点");
            def.points.Insert(Mathf.Clamp(index, 0, def.points.Count), new PathPointData { position = pos });
            selectedPointIndex = Mathf.Clamp(index, 0, def.points.Count - 1);
            selectedPathIndex = editingPathIndex;
            EditorUtility.SetDirty(pathData);
        }

        /// <summary>按钮插入：在选中点之前(-1)/之后(+1)插入新点，沿路径方向偏移 InsertOffsetDistance 避免完全重叠</summary>
        private void InsertPointRelative(PathDefinition def, int pointIndex, int dir)
        {
            if (def == null || pointIndex < 0 || pointIndex >= def.points.Count) return;
            Vector3 basePos = def.points[pointIndex].position;
            Vector3 fwd = ForwardDirAt(def, pointIndex);
            Vector3 pos = fwd.sqrMagnitude > 0.0001f
                ? basePos + fwd.normalized * (InsertOffsetDistance * dir)
                : basePos;
            if (snapToGround) pos = SnapToGround(pos);
            int insertIndex = pointIndex + (dir > 0 ? 1 : 0);
            InsertPointAt(def, insertIndex, pos);
        }

        /// <summary>复制选中点的全部属性（位置 + 待机配置），紧跟选中点之后插入，自动选中</summary>
        private void DuplicatePoint(PathDefinition def, int pointIndex)
        {
            if (def == null || pointIndex < 0 || pointIndex >= def.points.Count) return;
            Undo.RecordObject(pathData, "复制路径点");
            PathPointData src = def.points[pointIndex];
            PathPointData copy = src.Clone();
            // 沿路径方向偏移，避免与源点完全重叠
            Vector3 fwd = ForwardDirAt(def, pointIndex);
            if (fwd.sqrMagnitude > 0.0001f)
                copy.position = src.position + fwd.normalized * InsertOffsetDistance;
            if (snapToGround) copy.position = SnapToGround(copy.position);
            def.points.Insert(pointIndex + 1, copy);
            selectedPointIndex = pointIndex + 1;
            selectedPathIndex = editingPathIndex;
            EditorUtility.SetDirty(pathData);
        }

        /// <summary>路径点 i 处的路径前进方向：优先 下一点→本点，否则 本点→上一点（首尾点时用相邻方向）</summary>
        private Vector3 ForwardDirAt(PathDefinition def, int i)
        {
            int n = def.points.Count;
            if (n < 2) return Vector3.zero;
            if (i + 1 < n) return def.points[i + 1].position - def.points[i].position;
            if (i - 1 >= 0) return def.points[i].position - def.points[i - 1].position;
            return Vector3.zero;
        }

        /// <summary>插入模式：点击曲线位置 → 找最近的路径段（用采样点列判定）→ 把新点插在该段第二个锚点之前</summary>
        private void InsertPointNearClick(PathDefinition def, Vector3 worldPos)
        {
            if (def == null) return;
            def.BuildSamples();
            if (def.samples == null || def.samples.Length < 2
                || def.pointSampleIndices == null || def.pointSampleIndices.Length < 2)
            {
                Debug.LogWarning("[路径编辑器] 当前路径点少于 2 个，无法插入（请先用打点模式添加至少 2 个点）。");
                return;
            }
            int n = def.points.Count;
            int segCount = def.isLoop ? n : n - 1;
            int bestSeg = 0;
            float bestDist = float.PositiveInfinity;
            int sampleCount = def.samples.Length;
            for (int seg = 0; seg < segCount; seg++)
            {
                int a = def.pointSampleIndices[seg];
                int b = def.pointSampleIndices[(seg + 1) % n];
                if (a <= b)
                {
                    for (int s = a; s <= b; s++)
                        bestDist = CloserSegmentSample(def, s, worldPos, bestDist, ref bestSeg, seg);
                }
                else
                {
                    // 循环路径首尾环绕段：采样数组绕回
                    for (int s = a; s < sampleCount; s++)
                        bestDist = CloserSegmentSample(def, s, worldPos, bestDist, ref bestSeg, seg);
                    for (int s = 0; s <= b; s++)
                        bestDist = CloserSegmentSample(def, s, worldPos, bestDist, ref bestSeg, seg);
                }
            }
            // 插入到该段第二个锚点之前；循环路径最后一段 → 末尾
            int insertIndex = bestSeg + 1;
            if (insertIndex > def.points.Count) insertIndex = def.points.Count;
            InsertPointAt(def, insertIndex, worldPos);
        }

        private static float CloserSegmentSample(PathDefinition def, int sampleIndex, Vector3 target,
            float currentBest, ref int bestSeg, int seg)
        {
            float d = (def.samples[sampleIndex] - target).sqrMagnitude;
            if (d < currentBest) { currentBest = d; bestSeg = seg; }
            return currentBest;
        }

        private Vector3 SnapToGround(Vector3 pos)
        {
            Vector3 origin = pos + Vector3.up * 0.5f;
            if (Physics.Raycast(origin, Vector3.down, out RaycastHit hit, snapMaxDistance, groundLayer.value))
                return hit.point;
            return pos;
        }

        // ================================================================
        // Scene 视图交互（窗口打开期间生效，无需选中任何物体）
        // ================================================================
        private void OnSceneGUI(SceneView sceneView)
        {
            if (pathData == null) return;

            if (showAllPaths)
                DrawAllPathsColored();   // 总览：所有路径不同颜色
            else
                DrawEditingPath();       // 只看当前编辑路径（黄色）

            DrawCurrentPathPoints();
            HandleSceneInput();
            if (addPointMode) DrawModeHint();
        }

        /// <summary>总览：所有路径用各自颜色绘制曲线 + 路径点 + 方向箭头</summary>
        private void DrawAllPathsColored()
        {
            for (int i = 0; i < pathData.paths.Count; i++)
            {
                PathDefinition def = pathData.paths[i];
                if (def.points.Count < 2) continue;
                def.BuildSamples();
                if (def.samples == null || def.samples.Length < 2) continue;

                Color col = GetPathColor(i);
                bool isEditing = (i == editingPathIndex);

                // 曲线（当前编辑路径提亮）
                Handles.color = isEditing ? Color.Lerp(col, Color.white, 0.3f) : col;
                Handles.DrawPolyLine(def.samples);

                // 方向箭头
                for (int s = 0; s < def.samples.Length; s += 12)
                {
                    int j = Mathf.Min(s + 1, def.samples.Length - 1);
                    if (j == s) continue;
                    Vector3 dir = def.samples[j] - def.samples[s];
                    if (dir.sqrMagnitude > 0.0001f)
                        Handles.ArrowHandleCap(0, def.samples[s], Quaternion.LookRotation(dir.normalized),
                            HandleUtility.GetHandleSize(def.samples[s]) * 0.35f, EventType.Repaint);
                }

                // 路径点：普通点按路径颜色小球；起点=亮绿方块；待机点=橙色标记（起点方块/其余球）+ 竖线/光环 + 角度箭头
                for (int k = 0; k < def.points.Count; k++)
                {
                    PathPointData pt = def.points[k];
                    Vector3 p = pt.position;
                    float size = HandleUtility.GetHandleSize(p) * 0.1f;
                    bool isStart = (k == 0);   // 起点特殊显示

                    if (pt.enableIdle)
                    {
                        Handles.color = new Color(1f, 0.55f, 0f, 0.9f);
                        if (isStart)
                            Handles.CubeHandleCap(0, p, Quaternion.identity, size * 2.8f, EventType.Repaint);
                        else
                            Handles.SphereHandleCap(0, p, Quaternion.identity, size * 2.6f, EventType.Repaint);
                        Handles.DrawLine(p, p + Vector3.up * size * 4f);
                        Handles.color = new Color(1f, 0.75f, 0.2f, 0.85f);
                        Handles.DrawWireDisc(p + Vector3.up * 0.03f, Vector3.up, size * 2f);

                        if (!Mathf.Approximately(pt.idleRotationY, 0f))
                        {
                            Quaternion rot = Quaternion.Euler(0f, pt.idleRotationY, 0f);
                            Handles.color = Color.yellow;
                            Handles.ArrowHandleCap(0, p + rot * Vector3.forward * (size * 1.2f),
                                rot, size * 3.5f, EventType.Repaint);
                        }
                    }
                    else if (isStart)
                    {
                        // 起点（无待机）：亮绿方块（总览模式不画文字，避免多条路径遮挡）
                        Handles.color = new Color(0.3f, 1f, 0.55f, 0.95f);
                        Handles.CubeHandleCap(0, p, Quaternion.identity, size * 2.4f, EventType.Repaint);
                    }
                    else
                    {
                        Handles.color = col;
                        Handles.SphereHandleCap(0, p, Quaternion.identity, size * 2f, EventType.Repaint);
                    }
                }
            }
        }

        /// <summary>非总览模式：只画当前编辑路径（黄色）</summary>
        private void DrawEditingPath()
        {
            PathDefinition def = CurrentDef();
            if (def == null || def.points.Count < 2) return;
            def.BuildSamples();
            if (def.samples == null || def.samples.Length < 2) return;

            Handles.color = new Color(1f, 0.8f, 0.2f, 1f);
            Handles.DrawPolyLine(def.samples);
            for (int s = 0; s < def.samples.Length; s += 8)
            {
                int j = Mathf.Min(s + 1, def.samples.Length - 1);
                if (j == s) continue;
                Vector3 dir = def.samples[j] - def.samples[s];
                if (dir.sqrMagnitude > 0.0001f)
                    Handles.ArrowHandleCap(0, def.samples[s], Quaternion.LookRotation(dir.normalized),
                        HandleUtility.GetHandleSize(def.samples[s]) * 0.4f, EventType.Repaint);
            }
        }

        /// <summary>当前编辑路径的路径点（可点击选中、有待机标记），选中点显示拖动手柄</summary>
        private void DrawCurrentPathPoints()
        {
            PathDefinition def = CurrentDef();
            if (def == null) return;

            for (int i = 0; i < def.points.Count; i++)
            {
                PathPointData pt = def.points[i];
                Vector3 pos = pt.position;
                bool isSel = (i == selectedPointIndex && selectedPathIndex == editingPathIndex);
                bool isStart = (i == 0);   // 起点特殊显示
                float size = HandleUtility.GetHandleSize(pos) * 0.12f;

                if (pt.enableIdle)
                {
                    // 待机点特殊表现：橙色标记（起点=方块，其余=大球）+ 竖直短线 + 水平光环
                    Handles.color = new Color(1f, 0.55f, 0f, 0.9f);
                    Handles.CapFunction cap;
                    if (isStart) cap = Handles.CubeHandleCap;
                    else cap = Handles.SphereHandleCap;
                    if (Handles.Button(pos, Quaternion.identity, size * 1.5f, size * 1.5f, cap))
                    {
                        if (!addPointMode && !insertPointMode)
                        {
                            selectedPointIndex = i;
                            selectedPathIndex = editingPathIndex;
                        }
                    }
                    Handles.DrawLine(pos, pos + Vector3.up * size * 5f);
                    Handles.color = new Color(1f, 0.75f, 0.2f, 0.85f);
                    Handles.DrawWireDisc(pos + Vector3.up * 0.03f, Vector3.up, size * 2.2f);

                    // 待机面朝角度箭头：idleRotationY 非 0 时黄色箭头（从球边缘出发，水平面指向）
                    if (!Mathf.Approximately(pt.idleRotationY, 0f))
                    {
                        Quaternion rot = Quaternion.Euler(0f, pt.idleRotationY, 0f);
                        Handles.color = Color.yellow;
                        Handles.ArrowHandleCap(0, pos + rot * Vector3.forward * (size * 1.4f),
                            rot, size * 4f, EventType.Repaint);
                    }
                }
                else if (isStart)
                {
                    // 起点（无待机）：亮绿方块
                    Handles.color = new Color(0.3f, 1f, 0.55f, 0.95f);
                    if (Handles.Button(pos, Quaternion.identity, size * 1.4f, size * 1.4f, Handles.CubeHandleCap))
                    {
                        if (!addPointMode && !insertPointMode)
                        {
                            selectedPointIndex = i;
                            selectedPathIndex = editingPathIndex;
                        }
                    }
                }
                else
                {
                    Handles.color = isSel ? Color.yellow : Color.cyan;
                    if (Handles.Button(pos, Quaternion.identity, size, size, Handles.SphereHandleCap))
                    {
                        if (!addPointMode && !insertPointMode)
                        {
                            selectedPointIndex = i;
                            selectedPathIndex = editingPathIndex;
                        }
                    }
                }

                // 起点文字标签（只在当前编辑路径显示）
                if (isStart)
                {
                    GUI.color = new Color(0.3f, 1f, 0.55f, 1f);
                    Handles.Label(pos + Vector3.up * (size * (pt.enableIdle ? 6.5f : 5.5f)), "Start");
                    GUI.color = Color.white;
                }
            }

            // 选中点拖动手柄（打点/插入模式下隐藏，避免误拖）
            if (!addPointMode && !insertPointMode && selectedPointIndex >= 0 && selectedPathIndex == editingPathIndex
                && selectedPointIndex < def.points.Count)
            {
                PathPointData pt = def.points[selectedPointIndex];
                EditorGUI.BeginChangeCheck();
                Vector3 newPos = Handles.PositionHandle(pt.position, Quaternion.identity);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(pathData, "移动路径点");
                    pt.position = newPos;
                    EditorUtility.SetDirty(pathData);
                }
            }
        }

        /// <summary>Scene 视图输入：打点、插入、Esc 退出模式（右键保留给视角操作）</summary>
        private void HandleSceneInput()
        {
            Event e = Event.current;

            // 打点/插入模式：左键点击地面（插入模式点击曲线附近位置，插到最近的两点之间）
            if ((addPointMode || insertPointMode) && e.type == EventType.MouseDown && e.button == 0)
            {
                Ray ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
                if (Physics.Raycast(ray, out RaycastHit hit, 2000f, groundLayer.value))
                {
                    Vector3 pos = hit.point;
                    if (snapToGround && hit.normal.y > 0.3f)
                        pos = SnapToGround(pos);   // 向下吸附贴地（斜坡/楼梯）
                    if (addPointMode) AddPointAt(pos);
                    else InsertPointNearClick(CurrentDef(), pos);
                    e.Use();
                }
                else
                {
                    Debug.LogWarning("[路径编辑器] 点击位置没有命中碰撞体，请检查[地面层级]是否包含地面所在 Layer。");
                }
                return;
            }

            // Esc：退出打点/插入模式（右键保留给 Scene 视图旋转/移动视角用）
            if ((addPointMode || insertPointMode) && e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
            {
                addPointMode = false;
                insertPointMode = false;
                e.Use();
            }
        }

        private void DrawModeHint()
        {
            Handles.BeginGUI();
            GUI.color = Color.yellow;
            GUILayout.BeginArea(new Rect(12, 12, 400, 72));
            if (addPointMode)
                GUILayout.Label("● 打点模式：左键点击地面添加路径点（自动吸附地面）\n   Esc 退出打点模式", GUI.skin.box);
            else if (insertPointMode)
                GUILayout.Label("● 插入模式：左键点击曲线附近，在最近的两个路径点之间插入新点\n   Esc 退出插入模式", GUI.skin.box);
            GUILayout.EndArea();
            GUI.color = Color.white;
            Handles.EndGUI();
        }
    }
}
