#!/bin/bash
# NPCPathSystem canonical offline verification (git-bash on Windows):
#   bash verify.sh [unity-editor-root]
#   1) compiles Runtime + Editor sources against the Unity installation's UnityEngine/UnityEditor APIs
#   2) runs BuildSamples cache-behavior asserts against the freshly built NPCRuntime.dll
# Equivalent to Process.md §6 compile commands, plus real-DLL behavior asserts.
# Exit code 0 = all checks pass.
set -e
SRC="$(cd "$(dirname "$0")" && pwd)"
EDITOR_ROOT="${1:-/g/SoftWare/Unity}"   # Unity 6 (6000.6.0f1)；其他机器传自己的 Unity 根目录覆盖
MONO="$(cygpath -w "$EDITOR_ROOT/Editor/Data/MonoBleedingEdge/bin/mono.exe")"
CSC="$(cygpath -w "$EDITOR_ROOT/Editor/Data/MonoBleedingEdge/lib/mono/4.5/csc.exe")"
UE="$(cygpath -w "$EDITOR_ROOT/Editor/Data/Managed/UnityEngine")"
NS="$(cygpath -w "$EDITOR_ROOT/Editor/Data/MonoBleedingEdge/lib/mono/4.5/Facades/netstandard.dll")"
CORE="$(cygpath -w "$EDITOR_ROOT/Editor/Data/Managed/UnityEngine/UnityEngine.CoreModule.dll")"
TMP="$(cygpath -w "$(mktemp -d)")"
trap 'rm -rf "$(cygpath -u "$TMP")"' EXIT
REF="-r:$NS"; for f in "$UE"/*.dll; do REF="$REF -r:$(cygpath -w "$f")"; done

cd "$SRC"
echo "== [1/2] compile Runtime + Editor =="
"$MONO" "$CSC" -nologo -target:library -out:"$TMP/NPCRuntime.dll" -langversion:latest $REF Runtime/*.cs
"$MONO" "$CSC" -nologo -target:library -out:"$TMP/NPCEditor.dll" -langversion:latest -r:"$TMP/NPCRuntime.dll" $REF Editor/*.cs
echo "COMPILE_OK_RUNTIME_AND_EDITOR"

cat > "$TMP/verify_cache.cs" <<'EOF'
using System;
using NPCPathSystem;
using UnityEngine;

public static class VerifyBuildSamplesCache
{
    static int _fails;

    static void Check(string name, bool ok)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + name);
        if (!ok) _fails++;
    }

    static PathDefinition MakePath(int n)
    {
        PathDefinition def = new PathDefinition { sampleSpacing = 0.5f, segmentsPerSegment = 8 };
        for (int i = 0; i < n; i++)
            def.points.Add(new PathPointData { position = new Vector3(i, 0f, 0f) });
        return def;
    }

    public static void Main()
    {
        PathDefinition def = MakePath(5);
        def.BuildSamples();
        Vector3[] s1 = def.samples;
        Check("first build produces samples", s1 != null && s1.Length > 0);
        Check("pointSampleIndices anchors all 5 points", def.pointSampleIndices != null && def.pointSampleIndices.Length == 5);

        def.BuildSamples();
        Check("no-change 2nd call reuses array (no rebuild)", ReferenceEquals(def.samples, s1));

        def.points[2].position += new Vector3(0f, 1f, 0f);
        def.BuildSamples();
        Check("position change -> rebuild (new array)", !ReferenceEquals(def.samples, s1) && def.samples != null);

        Vector3[] s2 = def.samples;
        def.sampleSpacing = 0.25f;
        def.BuildSamples();
        Check("spacing change -> rebuild (new array)", !ReferenceEquals(def.samples, s2) && def.samples != null);

        def.points.Clear();
        def.BuildSamples();
        Check("cleared points -> null samples", def.samples == null);
        def.BuildSamples();
        Check("cleared points stays cached (no crash)", def.samples == null);

        Console.WriteLine(_fails == 0 ? "ALL_PASS" : "FAILURES=" + _fails);
        Environment.ExitCode = _fails == 0 ? 0 : 1;
    }
}
EOF

echo "== [2/2] BuildSamples cache behavior asserts (against real NPCRuntime.dll) =="
"$MONO" "$CSC" -nologo -target:exe -out:"$TMP/verify_cache.exe" -langversion:latest -r:"$NS" -r:"$CORE" -r:"$TMP/NPCRuntime.dll" "$TMP/verify_cache.cs"
MONO_PATH="$UE;$TMP" "$MONO" "$TMP/verify_cache.exe"
echo "VERIFY_DONE"
