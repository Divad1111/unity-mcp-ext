using System;
using System.Collections.Generic;
using System.Linq;

namespace PerformanceMCP.Editor
{
    public static class LuaProfilerRegistry
    {
        static ILuaProfilerProvider provider = new MissingLuaProfilerProvider();
        public static ILuaProfilerProvider Provider
        {
            get
            {
                // Optional integration: predefined Assembly-CSharp cannot be referenced by a UPM asmdef.
                if (provider is MissingLuaProfilerProvider && !CaptureCoordinator.IsBusy &&
                    MikuLuaProfilerProvider.TryCreate(out var miku)) provider = miku;
                return provider;
            }
        }
        public static void Register(ILuaProfilerProvider realProvider)
        {
            if (realProvider == null) throw new ArgumentNullException(nameof(realProvider));
            if (CaptureCoordinator.IsBusy) throw new PerfException("CAPTURE_BUSY", "Cannot replace Lua provider during a capture");
            if (ReferenceEquals(provider, realProvider)) return;
            (provider as MikuLuaProfilerProvider)?.Dispose();
            provider = realProvider;
        }
        public static void Unregister(ILuaProfilerProvider current)
        {
            if (!ReferenceEquals(provider, current)) return;
            if (CaptureCoordinator.IsBusy) throw new PerfException("CAPTURE_BUSY", "Cannot remove provider during a capture");
            (provider as MikuLuaProfilerProvider)?.Dispose();
            provider = new MissingLuaProfilerProvider();
        }
        public static LuaFrameData ValidateAndCopy(LuaFrameData frame)
        {
            if (frame == null || frame.nodes == null) throw new PerfException("PROVIDER_UNAVAILABLE", "Lua provider returned null data");
            if (frame.nodes.Count > PerformanceSettings.instance.maxSamplesPerThread) throw new PerfException("LIMIT_EXCEEDED", "Lua frame exceeds node limit");
            var copy = new LuaFrameData { frameId = frame.frameId, runtimeFrame = frame.runtimeFrame, monotonicTimestamp = frame.monotonicTimestamp,
                monotonicFrequency = frame.monotonicFrequency, monotonicClockDomain = frame.monotonicClockDomain,
                targetId = frame.targetId, sessionId = frame.sessionId, clockDomain = frame.clockDomain,
                nodes = frame.nodes.Select(n => new LuaFunctionNode { nodeId = n.nodeId, parentId = n.parentId, line = n.line, functionName = n.functionName,
                    sourcePath = n.sourcePath, vmId = n.vmId, coroutineId = n.coroutineId, threadId = n.threadId, kind = n.kind, semantics = n.semantics,
                    callCount = n.callCount, allocBytes = n.allocBytes, netMemoryDeltaBytes = n.netMemoryDeltaBytes, totalMs = n.totalMs, selfMs = n.selfMs, startMs = n.startMs }).ToList() };
            var ids = new HashSet<int>();
            foreach (var n in copy.nodes)
            {
                if (!ids.Add(n.nodeId)) throw new PerfException("PROVIDER_UNAVAILABLE", "Duplicate Lua node ID");
                if (n.totalMs < 0 || n.selfMs < 0 || n.allocBytes < 0 || n.callCount < 0 ||
                    (n.totalMs.HasValue && !Finite(n.totalMs.Value)) || (n.selfMs.HasValue && !Finite(n.selfMs.Value)))
                    throw new PerfException("PROVIDER_UNAVAILABLE", "Invalid Lua timing/allocation units");
                if (n.sourcePath != null)
                {
                    n.sourcePath = n.sourcePath.Replace('\\', '/');
                    if (n.sourcePath.StartsWith("@", StringComparison.Ordinal)) n.sourcePath = n.sourcePath.Substring(1);
                    if (System.IO.Path.IsPathRooted(n.sourcePath) || n.sourcePath.Split('/').Contains("..")) n.sourcePath = null;
                }
            }
            var byId = copy.nodes.ToDictionary(n => n.nodeId);
            foreach (var n in copy.nodes)
            {
                if (n.parentId.HasValue && !ids.Contains(n.parentId.Value)) throw new PerfException("PROVIDER_UNAVAILABLE", "Missing Lua parent node");
                HotspotAggregator.LuaPath(n, byId);
            }
            return copy;
        }
        static bool Finite(double n) => !double.IsNaN(n) && !double.IsInfinity(n);
    }
}
