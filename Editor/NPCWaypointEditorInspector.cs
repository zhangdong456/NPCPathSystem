using UnityEditor;
using UnityEngine;

namespace NPCPathSystem
{
    /// <summary>
    /// 路径编辑器的自定义 Inspector + Scene 视图交互：
    /// - Inspector：路径管理（添加/删除/选择）、路径点列表、选中点待机配置
    /// - Scene 视图：打点模式（点击地面加点、自动吸附）、点选择、黄色手柄拖动微调、曲线预览
    /// </summary>
    [CustomEditor(typeof(NPCWaypointEditor))]
    public class NPCWaypointEditorInspector : Editor
    {
        private NPCWaypointEditor comp;

        private SerializedProperty pathDataProp;
        private SerializedProperty editingPathIndexProp;
        private SerializedProperty addPointModeProp;
        private SerializedProperty insertPointModeProp;
        private SerializedProperty groundLayerProp;
        private SerializedProperty snapMaxDistanceProp;
        private SerializedProperty snapToGroundProp;

        private int selectedPointIndex = -1;   // 当前选中的路径点索引
        private int selectedPathIndex = -1;    // 选中点所属的路径索引（切换路径时重置）
        private Vector2 scrollPos;

        private const float InsertOffsetDistance = 0.5f;   // 插入/复制的新点沿路径方向偏移距离（避免与源点完全重叠）

        private void OnEnable()
        {
            comp = (NPCWaypointEditor)target;
            pathDataProp = serializedObject.FindProperty("pathData");
            editingPathIndexProp = serializedObject.FindProperty("editingPathIndex");
            addPointModeProp = serializedObject.FindProperty("addPointMode");
            insertPointModeProp = serializedObject.FindProperty("insertPointMode");
            groundLayerProp = serializedObject.FindProperty("groundLayer");
            snapMaxDistanceProp = serializedObject.FindProperty("snapMaxDistance");
            snapToGroundProp = serializedObject.FindProperty("snapToGround");
        }

        // ================================================================
        // Inspector
        // ================================================================
        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            EditorGUILayout.PropertyField(pathDataProp, new GUIContent("路径数据资产"));
            if (GUILayout.Button("＋ 新建路径数据资产 (Create Path Data)"))
                CreateNewPathData();

            if (comp.pathData == null)
            {
                EditorGUILayout.HelpBox("请创建或拖入一个 NPC Path Data 资产：\nProject 窗口右键 → Create → NPC → 路径数据 (Path Data)", MessageType.Info);
                serializedObject.ApplyModifiedProperties();
                return;
            }

            DrawPathSelector();
            PathDefinition def = CurrentDef();
            if (def != null) DrawPathSettings(def);

            EditorGUILayout.Space();
            DrawPathButtons();
            if (def != null)
            {
                DrawPointList(def);
                if (selectedPointIndex >= 0 && selectedPathIndex == comp.editingPathIndex)
                    DrawSelectedPointDetails(def);
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("地面检测设置", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(groundLayerProp, new GUIContent("地面层级"));
            EditorGUILayout.PropertyField(snapToGroundProp, new GUIContent("打点自动吸附地面"));
            EditorGUILayout.PropertyField(snapMaxDistanceProp, new GUIContent("吸附最大距离"));

            serializedObject.ApplyModifiedProperties();
            if (GUI.changed && comp.pathData != null)
                EditorUtility.SetDirty(comp.pathData);
        }

        private void DrawPathSelector()
        {
            if (comp.pathData.paths.Count == 0)
            {
                EditorGUILayout.HelpBox("还没有路径，点击下方 [添加路径] 创建第一条。", MessageType.Info);
                return;
            }
            if (comp.editingPathIndex < 0 || comp.editingPathIndex >= comp.pathData.paths.Count)
                comp.editingPathIndex = 0;

            string[] names = new string[comp.pathData.paths.Count];
            for (int i = 0; i < names.Length; i++)
                names[i] = (i + 1) + ". " + comp.pathData.paths[i].pathName;

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.PrefixLabel("当前编辑路径");
            int newIdx = EditorGUILayout.Popup(comp.editingPathIndex, names);
            if (newIdx != comp.editingPathIndex)
            {
                comp.editingPathIndex = newIdx;
                selectedPointIndex = -1;
                selectedPathIndex = -1;
            }
            EditorGUILayout.EndHorizontal();
        }

        private void DrawPathSettings(PathDefinition def)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("路径设置", EditorStyles.boldLabel);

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
                Undo.RecordObject(comp.pathData, "修改路径设置");
                def.pathName = newName;
                def.isLoop = newLoop;
                def.loopRounds = newRounds;
                def.sampleSpacing = newSpacing;
                def.segmentsPerSegment = newSegs;
                EditorUtility.SetDirty(comp.pathData);
            }
        }

        private void DrawPathButtons()
        {
            EditorGUILayout.LabelField("路径管理", EditorStyles.boldLabel);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("＋ 添加路径")) AddPath();
            if (GUILayout.Button("－ 删除当前路径")) RemoveCurrentPath();
            EditorGUILayout.EndHorizontal();

            PathDefinition def = CurrentDef();
            if (def == null) return;

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("路径点管理", EditorStyles.boldLabel);
            // 打点/插入两模式互斥：勾选任一自动关闭另一个
            bool oldAdd = addPointModeProp.boolValue, oldInsert = insertPointModeProp.boolValue;
            addPointModeProp.boolValue = EditorGUILayout.ToggleLeft(
                "打点模式：在 Scene 视图点击地面添加路径点（Esc 退出）", addPointModeProp.boolValue);
            insertPointModeProp.boolValue = EditorGUILayout.ToggleLeft(
                "插入模式：在 Scene 视图点击曲线，在最近的两点之间插入路径点（Esc 退出）", insertPointModeProp.boolValue);
            if (addPointModeProp.boolValue && insertPointModeProp.boolValue)
            {
                if (addPointModeProp.boolValue != oldAdd) insertPointModeProp.boolValue = false;      // 刚勾选打点 → 关插入
                else if (insertPointModeProp.boolValue != oldInsert) addPointModeProp.boolValue = false; // 刚勾选插入 → 关打点
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("清空所有点"))
            {
                if (def.points.Count > 0)
                {
                    Undo.RecordObject(comp.pathData, "清空路径点");
                    def.points.Clear();
                    selectedPointIndex = -1;
                    EditorUtility.SetDirty(comp.pathData);
                }
            }
            if (GUILayout.Button("删除最后一个点"))
            {
                if (def.points.Count > 0)
                {
                    Undo.RecordObject(comp.pathData, "删除路径点");
                    def.points.RemoveAt(def.points.Count - 1);
                    if (selectedPointIndex >= def.points.Count) selectedPointIndex = -1;
                    EditorUtility.SetDirty(comp.pathData);
                }
            }
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.LabelField("当前路径点数：" + def.points.Count);
        }

        private void DrawPointList(PathDefinition def)
        {
            if (def.points.Count == 0)
            {
                EditorGUILayout.HelpBox("当前路径还没有路径点。\n① 点击上方 [打点模式] ② 在 Scene 视图点击地面添加（自动吸附到地面）。", MessageType.Info);
                return;
            }
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            scrollPos = EditorGUILayout.BeginScrollView(scrollPos, GUILayout.MaxHeight(160));
            for (int i = 0; i < def.points.Count; i++)
            {
                PathPointData pt = def.points[i];
                bool isSel = (i == selectedPointIndex && selectedPathIndex == comp.editingPathIndex);
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button((isSel ? "▶ " : "") + "点" + i, GUILayout.Width(58)))
                {
                    selectedPointIndex = i;
                    selectedPathIndex = comp.editingPathIndex;
                }
                GUILayout.Label(pt.position.ToString("F1") + (pt.enableIdle ? "  [待机" + pt.waitTime + "s]" : ""));
                if (GUILayout.Button("X", GUILayout.Width(24)))
                {
                    Undo.RecordObject(comp.pathData, "删除路径点");
                    def.points.RemoveAt(i);
                    if (selectedPointIndex == i) selectedPointIndex = -1;
                    EditorUtility.SetDirty(comp.pathData);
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
                Undo.RecordObject(comp.pathData, "修改路径点");
                pt.position = newPos;
                pt.enableIdle = newEnable;
                pt.waitTime = newWait;
                pt.idleAnimParamName = newAnimName;
                pt.idleAnimParamType = newAnimType;
                pt.idleAnimParamBool = newAnimBool;
                pt.idleAnimParamInt = newAnimInt;
                pt.idleAnimParamFloat = newAnimFloat;
                pt.idleRotationY = newRotationY;
                EditorUtility.SetDirty(comp.pathData);
            }
        }

        // ================================================================
        // 数据操作
        // ================================================================
        private PathDefinition CurrentDef()
        {
            if (comp.pathData == null || comp.pathData.paths.Count == 0) return null;
            if (comp.editingPathIndex < 0 || comp.editingPathIndex >= comp.pathData.paths.Count)
                comp.editingPathIndex = 0;
            return comp.pathData.paths[comp.editingPathIndex];
        }

        private void AddPath()
        {
            if (comp.pathData == null) return;
            Undo.RecordObject(comp.pathData, "添加路径");
            PathDefinition def = new PathDefinition();
            def.pathName = "路径 " + (comp.pathData.paths.Count + 1);
            comp.pathData.paths.Add(def);
            comp.editingPathIndex = comp.pathData.paths.Count - 1;
            selectedPointIndex = -1;
            selectedPathIndex = -1;
            EditorUtility.SetDirty(comp.pathData);
        }

        private void RemoveCurrentPath()
        {
            if (comp.pathData == null || comp.pathData.paths.Count == 0) return;
            Undo.RecordObject(comp.pathData, "删除路径");
            comp.pathData.paths.RemoveAt(comp.editingPathIndex);
            if (comp.pathData.paths.Count > 0)
                comp.editingPathIndex = Mathf.Clamp(comp.editingPathIndex, 0, comp.pathData.paths.Count - 1);
            selectedPointIndex = -1;
            selectedPathIndex = -1;
            EditorUtility.SetDirty(comp.pathData);
        }

        private void CreateNewPathData()
        {
            string path = EditorUtility.SaveFilePanelInProject("保存路径数据", "NPC Path Data", "asset", "选择保存位置");
            if (string.IsNullOrEmpty(path)) return;
            NPCPathData so = ScriptableObject.CreateInstance<NPCPathData>();
            AssetDatabase.CreateAsset(so, path);
            AssetDatabase.SaveAssets();
            comp.pathData = so;
            EditorUtility.SetDirty(comp);
        }

        private void AddPointAt(Vector3 worldPos)
        {
            PathDefinition def = CurrentDef();
            if (def == null)
            {
                Debug.LogWarning("[路径编辑器] 请先在 Inspector 中添加/选择一条路径，再打点。");
                return;
            }
            Undo.RecordObject(comp.pathData, "添加路径点");
            def.points.Add(new PathPointData { position = worldPos });
            selectedPointIndex = def.points.Count - 1;
            selectedPathIndex = comp.editingPathIndex;
            EditorUtility.SetDirty(comp.pathData);
        }

        /// <summary>在指定索引处插入新点（自动吸附地面 + 自动选中新点）</summary>
        private void InsertPointAt(PathDefinition def, int index, Vector3 pos)
        {
            if (def == null) return;
            Undo.RecordObject(comp.pathData, "插入路径点");
            def.points.Insert(Mathf.Clamp(index, 0, def.points.Count), new PathPointData { position = pos });
            selectedPointIndex = Mathf.Clamp(index, 0, def.points.Count - 1);
            selectedPathIndex = comp.editingPathIndex;
            EditorUtility.SetDirty(comp.pathData);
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
            if (comp.snapToGround) pos = SnapToGround(pos);
            int insertIndex = pointIndex + (dir > 0 ? 1 : 0);
            InsertPointAt(def, insertIndex, pos);
        }

        /// <summary>复制选中点的全部属性（位置 + 待机配置），紧跟选中点之后插入，自动选中</summary>
        private void DuplicatePoint(PathDefinition def, int pointIndex)
        {
            if (def == null || pointIndex < 0 || pointIndex >= def.points.Count) return;
            Undo.RecordObject(comp.pathData, "复制路径点");
            PathPointData src = def.points[pointIndex];
            PathPointData copy = src.Clone();
            // 沿路径方向偏移，避免与源点完全重叠
            Vector3 fwd = ForwardDirAt(def, pointIndex);
            if (fwd.sqrMagnitude > 0.0001f)
                copy.position = src.position + fwd.normalized * InsertOffsetDistance;
            if (comp.snapToGround) copy.position = SnapToGround(copy.position);
            def.points.Insert(pointIndex + 1, copy);
            selectedPointIndex = pointIndex + 1;
            selectedPathIndex = comp.editingPathIndex;
            EditorUtility.SetDirty(comp.pathData);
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
            if (Physics.Raycast(origin, Vector3.down, out RaycastHit hit, comp.snapMaxDistance, comp.groundLayer.value))
                return hit.point;
            return pos;
        }

        // ================================================================
        // Scene 视图
        // ================================================================
        private void OnSceneGUI()
        {
            if (comp == null || comp.pathData == null) return;

            DrawAllPathCurves();
            DrawCurrentPathPoints();
            HandleSceneInput();
            if (comp.addPointMode || comp.insertPointMode) DrawModeHint();
        }

        /// <summary>绘制所有路径的曲线预览：当前编辑路径黄色，其余灰色</summary>
        private void DrawAllPathCurves()
        {
            for (int i = 0; i < comp.pathData.paths.Count; i++)
            {
                PathDefinition def = comp.pathData.paths[i];
                if (def.points.Count < 2) continue;
                def.BuildSamples();
                if (def.samples == null || def.samples.Length < 2) continue;

                bool isEditing = (i == comp.editingPathIndex);
                Handles.color = isEditing ? new Color(1f, 0.8f, 0.2f, 1f) : new Color(0.5f, 0.5f, 0.5f, 0.55f);
                Handles.DrawPolyLine(def.samples);

                // 路径方向箭头（帮助理解行走方向）
                Handles.color = isEditing ? Color.yellow : new Color(0.7f, 0.7f, 0.7f, 0.6f);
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
        }

        /// <summary>绘制当前路径的路径点（可点击选中），并显示选中点的拖动手柄</summary>
        private void DrawCurrentPathPoints()
        {
            PathDefinition def = CurrentDef();
            if (def == null) return;

            for (int i = 0; i < def.points.Count; i++)
            {
                PathPointData pt = def.points[i];
                Vector3 pos = pt.position;
                bool isSel = (i == selectedPointIndex && selectedPathIndex == comp.editingPathIndex);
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
                        if (!comp.addPointMode && !comp.insertPointMode)
                        {
                            selectedPointIndex = i;
                            selectedPathIndex = comp.editingPathIndex;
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
                        if (!comp.addPointMode && !comp.insertPointMode)
                        {
                            selectedPointIndex = i;
                            selectedPathIndex = comp.editingPathIndex;
                        }
                    }
                }
                else
                {
                    Handles.color = isSel ? Color.yellow : Color.cyan;
                    if (Handles.Button(pos, Quaternion.identity, size, size, Handles.SphereHandleCap))
                    {
                        if (!comp.addPointMode && !comp.insertPointMode)
                        {
                            selectedPointIndex = i;
                            selectedPathIndex = comp.editingPathIndex;
                        }
                    }
                }

                // 起点文字标签
                if (isStart)
                {
                    GUI.color = new Color(0.3f, 1f, 0.55f, 1f);
                    Handles.Label(pos + Vector3.up * (size * (pt.enableIdle ? 6.5f : 5.5f)), "Start");
                    GUI.color = Color.white;
                }
            }

            // 选中点拖动手柄（打点/插入模式下隐藏，避免误拖）
            if (!comp.addPointMode && !comp.insertPointMode && selectedPointIndex >= 0 && selectedPathIndex == comp.editingPathIndex
                && selectedPointIndex < def.points.Count)
            {
                PathPointData pt = def.points[selectedPointIndex];
                EditorGUI.BeginChangeCheck();
                Vector3 newPos = Handles.PositionHandle(pt.position, Quaternion.identity);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(comp.pathData, "移动路径点");
                    pt.position = newPos;
                    EditorUtility.SetDirty(comp.pathData);
                }
            }
        }

        /// <summary>Scene 视图输入：打点、插入、Esc 退出模式（右键保留给视角操作）</summary>
        private void HandleSceneInput()
        {
            Event e = Event.current;

            // 打点/插入模式：左键点击地面（插入模式点击曲线附近位置，插到最近的两点之间）
            if ((comp.addPointMode || comp.insertPointMode) && e.type == EventType.MouseDown && e.button == 0)
            {
                Ray ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
                if (Physics.Raycast(ray, out RaycastHit hit, 2000f, comp.groundLayer.value))
                {
                    Vector3 pos = hit.point;
                    if (comp.snapToGround && hit.normal.y > 0.3f)
                        pos = SnapToGround(pos);   // 向下吸附贴地（斜坡/楼梯）
                    if (comp.addPointMode) AddPointAt(pos);
                    else InsertPointNearClick(CurrentDef(), pos);
                    e.Use();
                }
                else
                {
                    Debug.LogWarning("[路径编辑器] 点击位置没有命中碰撞体，请检查 Inspector 的[地面层级]是否包含地面所在 Layer。");
                }
                return;
            }

            // Esc：退出打点/插入模式（右键保留给 Scene 视图旋转/移动视角用）
            if ((comp.addPointMode || comp.insertPointMode) && e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
            {
                comp.addPointMode = false;
                comp.insertPointMode = false;
                e.Use();
            }
        }

        private void DrawModeHint()
        {
            Handles.BeginGUI();
            GUI.color = Color.yellow;
            GUILayout.BeginArea(new Rect(12, 12, 400, 72));
            if (comp.addPointMode)
                GUILayout.Label("● 打点模式：左键点击地面添加路径点（自动吸附地面）\n   Esc 退出打点模式", GUI.skin.box);
            else if (comp.insertPointMode)
                GUILayout.Label("● 插入模式：左键点击曲线附近，在最近的两个路径点之间插入新点\n   Esc 退出插入模式", GUI.skin.box);
            GUILayout.EndArea();
            GUI.color = Color.white;
            Handles.EndGUI();
        }
    }
}
