using UnityEditor;
using UnityEngine;

namespace PerformanceMCP.Editor
{
    static class PerformanceSettingsUI
    {
        [SettingsProvider]
        public static SettingsProvider Create() => new SettingsProvider("Project/Performance MCP", SettingsScope.Project)
        {
            label = "Performance MCP",
            guiHandler = _ =>
            {
                var s = PerformanceSettings.instance;
                EditorGUILayout.HelpBox("Limits apply to future captures. Long captures stream DTOs to disk; target history may still roll over before copying.", MessageType.Info);
                using (new EditorGUI.DisabledScope(CaptureCoordinator.IsBusy))
                {
                    EditorGUI.BeginChangeCheck();
                    int frames = Mathf.Clamp(EditorGUILayout.IntField("Maximum frames", s.maxFrames), 1, 100000);
                    double seconds = System.Math.Max(.1, System.Math.Min(86400, EditorGUILayout.DoubleField("Maximum duration (seconds)", s.maxDurationSeconds)));
                    long mib = System.Math.Max(16, System.Math.Min(16384, EditorGUILayout.LongField("Capture budget (MiB)", s.maxCaptureBytes / 1048576)));
                    int perThread = Mathf.Clamp(EditorGUILayout.IntField("Nodes per thread", s.maxSamplesPerThread), 100, 1000000);
                    int perFrame = Mathf.Clamp(EditorGUILayout.IntField("Nodes per frame", s.maxNodesPerFrame), 100, 2000000);
                    int threads = Mathf.Clamp(EditorGUILayout.IntField("Threads per frame", s.maxThreadsPerFrame), 1, 1024);
                    int queue = Mathf.Clamp(EditorGUILayout.IntField("Writer queue (frames)", s.writerQueueFrames), 1, 32);
                    int luaFrames = Mathf.Clamp(EditorGUILayout.IntField("Lua frame limit", s.maxLuaFrames), 1, 100000);
                    double budget = System.Math.Max(.5, System.Math.Min(20, EditorGUILayout.DoubleField("Editor update budget (ms)", s.editorUpdateBudgetMs)));
                    if (EditorGUI.EndChangeCheck())
                    {
                        s.maxFrames = frames; s.maxDurationSeconds = seconds; s.maxCaptureBytes = mib * 1048576;
                        s.maxSamplesPerThread = perThread; s.maxNodesPerFrame = perFrame; s.maxThreadsPerFrame = threads;
                        s.writerQueueFrames = queue; s.maxLuaFrames = luaFrames; s.editorUpdateBudgetMs = budget; s.SaveSettings();
                    }
                }
            }
        };
    }
}
