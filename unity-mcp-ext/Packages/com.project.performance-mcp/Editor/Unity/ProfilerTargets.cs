using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditorInternal;

namespace PerformanceMCP.Editor
{
    // These internal Editor APIs vary by patch. Resolve exact signatures and report capabilities.
    public static class ProfilerTargets
    {
        const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        static readonly Type Driver = typeof(ProfilerDriver);
        static readonly PropertyInfo Connected = Driver.GetProperty("connectedProfiler", Flags);
        static readonly MethodInfo Available = Driver.GetMethod("GetAvailableProfilers", Flags, null, Type.EmptyTypes, null);
        static readonly MethodInfo Identifier = Driver.GetMethod("GetConnectionIdentifier", Flags, null, new[] { typeof(int) }, null);
        static readonly MethodInfo Load = Driver.GetMethod("LoadProfile", Flags, null, new[] { typeof(string), typeof(bool) }, null);
        public static bool CanConnect => Connected?.CanWrite == true && Available != null && Identifier != null;
        public static bool CanImport => Load != null;
        public static bool IsCurrentAvailable => Available != null && Connected?.GetValue(null) is int id && ((int[])Available.Invoke(null, null)).Contains(id);
        public static string CurrentId => Connected == null ? "editor:unknown" : "profiler:" + Connected.GetValue(null);
        public static bool IsEditor
        {
            get
            {
                if (Connected == null || Identifier == null) return false;
                var name = (string)Identifier.Invoke(null, new[] { Connected.GetValue(null) });
                return name != null && (name.StartsWith("Editor", StringComparison.OrdinalIgnoreCase) || name.Contains("(Editor)"));
            }
        }
        public static object[] List()
        {
            if (!CanConnect) throw new PerfException("UNSUPPORTED", "Profiler target APIs unavailable in this Editor patch");
            return ((int[])Available.Invoke(null, null)).Select(id => (object)new
            { targetId = "profiler:" + id, name = (string)Identifier.Invoke(null, new object[] { id }), connected = CurrentId == "profiler:" + id }).ToArray();
        }
        public static void Connect(string targetId)
        {
            if (!CanConnect) throw new PerfException("UNSUPPORTED", "Profiler connection API unavailable");
            if (CaptureCoordinator.IsBusy || UnityEngine.Profiling.Profiler.enabled || ProfilerDriver.enabled) throw new PerfException("CAPTURE_BUSY", "Stop recording/capture jobs before switching target");
            if (targetId == null || !targetId.StartsWith("profiler:") || !int.TryParse(targetId.Substring(9), out var id) || !((int[])Available.Invoke(null, null)).Contains(id))
                throw new PerfException("INVALID_ARGUMENT", "Unknown/disconnected profiler target");
            Connected.SetValue(null, id);
        }
        public static void Import(string path)
        {
            if (!CanImport) throw new PerfException("UNSUPPORTED", "LoadProfile(string, bool) not found in this Editor patch");
            if (CaptureCoordinator.IsBusy || UnityEngine.Profiling.Profiler.enabled || ProfilerDriver.enabled) throw new PerfException("CAPTURE_BUSY", "Stop capture jobs and recording before importing");
            var result = Load.Invoke(null, new object[] { path, false });
            if (result is bool b && !b) throw new PerfException("NO_DATA", "Unity rejected the raw profiler file");
        }
        public static string McpVersion => UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages().FirstOrDefault(p => p.name == "com.coplaydev.unity-mcp")?.version;
        public static string PackageVersion => UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(ProfilerTargets).Assembly)?.version ?? "unknown";
    }
}
