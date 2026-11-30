using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Profiling;

namespace PerformanceMCP
{
    [StructLayout(LayoutKind.Sequential)]
    public struct FrameSyncData
    {
        public long runtimeFrame, monotonicTimestamp;
        public long sessionHigh, sessionLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FrameSyncClockData { public long frequency; }

    // Explicitly enabled by an owned local capture or a development Player bootstrap.
    // No automatic GameObject or per-frame work is installed in release builds.
    public static class FrameSyncMarker
    {
        public static readonly Guid MetadataGuid = new Guid("dcafeb4a-508c-4dbb-94df-4e3e9c941805");
        public const int MetadataTag = 1;
        // Separate tag preserves the binary layout of existing .raw captures.
        public const int ClockMetadataTag = 2;
        public const string MarkerName = "PerformanceMCP.FrameSync";
        public static bool Enabled { get; set; }
        public static string RuntimeSessionId { get; private set; }
        static long sessionHigh, sessionLow;
        static FrameSyncMarker() { ResetSession(); }
        public static event Action<FrameSyncData> Emitted;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetSession()
        {
            var session = Guid.NewGuid(); RuntimeSessionId = session.ToString("N");
            byte[] bytes = session.ToByteArray(); sessionHigh = BitConverter.ToInt64(bytes, 0); sessionLow = BitConverter.ToInt64(bytes, 8);
        }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        static readonly ProfilerMarker Marker = new ProfilerMarker(MarkerName);
        static readonly FrameSyncData[] Buffer = new FrameSyncData[1];
        static readonly FrameSyncClockData[] ClockBuffer = { new FrameSyncClockData { frequency = Stopwatch.Frequency } };
        [Conditional("UNITY_EDITOR"), Conditional("DEVELOPMENT_BUILD")]
        public static void Emit()
        {
            if (!Enabled) return;
            using (Marker.Auto())
            {
                Buffer[0] = new FrameSyncData { runtimeFrame = Time.frameCount, monotonicTimestamp = Stopwatch.GetTimestamp() };
                Buffer[0].sessionHigh = sessionHigh;
                Buffer[0].sessionLow = sessionLow;
                Profiler.EmitFrameMetaData(MetadataGuid, MetadataTag, Buffer);
                Profiler.EmitFrameMetaData(MetadataGuid, ClockMetadataTag, ClockBuffer);
                Emitted?.Invoke(Buffer[0]);
            }
        }
#else
        [Conditional("UNITY_EDITOR"), Conditional("DEVELOPMENT_BUILD")]
        public static void Emit() { }
#endif
    }
}
