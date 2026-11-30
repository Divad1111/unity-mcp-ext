using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEngine.Profiling;
using UnityEditorInternal;

namespace PerformanceMCP.Editor
{
    [Serializable]
    public sealed class ProfilerSavedState
    {
        public bool enabled, driverEnabled, cpuArea, driverCpuArea, callstacks, binaryLog, deepProfile;
        public string logFile, rawPath;
        public int receiverMemoryRecordMode;
        public bool frameSync;
    }

    public sealed class ProfilerStateGuard
    {
        const string Journal = "Library/PerformanceMCP/profiler-state.json";
        static readonly PropertyInfo Deep = typeof(ProfilerDriver).GetProperty("deepProfiling", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        readonly ProfilerSavedState previous;
        bool restored;
        public ProfilerStateGuard(string rawPath)
        {
            if (Profiler.enabled || ProfilerDriver.enabled) throw new PerfException("CAPTURE_BUSY", "Profiler is already recording. Snapshot existing data or stop it explicitly first.");
            if (Profiler.enableBinaryLog) throw new PerfException("CAPTURE_BUSY", "External binary logger is active");
            previous = new ProfilerSavedState { enabled = Profiler.enabled, driverEnabled = ProfilerDriver.enabled, driverCpuArea = ProfilerDriver.IsAreaEnabled(ProfilerArea.CPU), cpuArea = Profiler.GetAreaEnabled(ProfilerArea.CPU), callstacks = Profiler.enableAllocationCallstacks,
                binaryLog = Profiler.enableBinaryLog, logFile = Profiler.logFile, deepProfile = Deep?.GetValue(null) is bool b && b, frameSync = FrameSyncMarker.Enabled, rawPath = rawPath };
            previous.receiverMemoryRecordMode = (int)ProfilerDriver.memoryRecordMode;
            CaptureStore.AtomicWrite(Journal, previous); // Journal before any mutation, also survives Editor termination.
            try
            {
                if (Deep?.CanWrite == true && previous.deepProfile) Deep.SetValue(null, false);
                Profiler.enableAllocationCallstacks = false;
                ProfilerDriver.memoryRecordMode = ProfilerMemoryRecordMode.None;
                Profiler.SetAreaEnabled(ProfilerArea.CPU, true);
                ProfilerDriver.SetAreaEnabled(ProfilerArea.CPU, true);
                if (rawPath != null) { Profiler.logFile = rawPath; Profiler.enableBinaryLog = true; }
                FrameSyncMarker.Enabled = true;
                Profiler.enabled = true;
                ProfilerDriver.enabled = true;
            }
            catch { Restore(new List<string>()); throw; }
        }
        public bool StillOwned(string expectedTarget) => !restored && Profiler.enabled && ProfilerDriver.enabled && !Profiler.enableAllocationCallstacks && ProfilerDriver.memoryRecordMode == ProfilerMemoryRecordMode.None && ProfilerDriver.IsAreaEnabled(ProfilerArea.CPU) && !ProfilerDriver.deepProfiling &&
            ProfilerTargets.CurrentId == expectedTarget && (previous.rawPath == null || (Profiler.enableBinaryLog && Profiler.logFile == previous.rawPath));
        public void Restore(List<string> warnings)
        {
            if (restored) return;
            restored = true;
            RestoreState(previous, warnings);
        }
        static void RestoreState(ProfilerSavedState s, List<string> warnings)
        {
            var failures = new List<string>();
            void Try(Action action, string name) { try { action(); } catch (Exception e) { failures.Add("Restore " + name + ": " + e.Message); } }
            // Restore only the properties this package changed, all independently.
            Try(() => Profiler.enabled = s.enabled, "enabled");
            Try(() => ProfilerDriver.enabled = s.driverEnabled, "Editor receiver recording");
            Try(() => Profiler.SetAreaEnabled(ProfilerArea.CPU, s.cpuArea), "CPU area");
            Try(() => ProfilerDriver.SetAreaEnabled(ProfilerArea.CPU, s.driverCpuArea), "Editor receiver CPU area");
            Try(() => Profiler.enableAllocationCallstacks = s.callstacks, "callstacks");
            Try(() => ProfilerDriver.memoryRecordMode = (ProfilerMemoryRecordMode)s.receiverMemoryRecordMode, "receiver callstacks");
            if (s.rawPath != null)
            {
                Try(() => Profiler.enableBinaryLog = false, "binary logger stop");
                Try(() => Profiler.logFile = s.logFile, "log file");
                Try(() => Profiler.enableBinaryLog = s.binaryLog, "binary logger");
            }
            if (s.deepProfile && Deep?.CanWrite == true) Try(() => Deep.SetValue(null, true), "Deep Profile");
            FrameSyncMarker.Enabled = s.frameSync;
            warnings.AddRange(failures);
            if (failures.Count == 0 && File.Exists(Journal)) File.Delete(Journal);
        }
        public static void Recover(List<string> warnings)
        {
            if (!File.Exists(Journal)) return;
            try { RestoreState(PerfJson.Read<ProfilerSavedState>(File.ReadAllText(Journal)), warnings); }
            catch (Exception e) { warnings.Add("Profiler state recovery failed: " + e.Message); }
        }
    }
}
