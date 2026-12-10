using System;
using System.Collections.Generic;

namespace PerformanceMCP
{
    // Providers must return detached DTOs on the calling thread. Never return live plugin nodes.
    public interface ILuaProfilerProvider
    {
        string ProviderId { get; }
        LuaProfilerCapabilities GetCapabilities();
        bool IsRecording { get; }
        void StartCapture(LuaCaptureOptions options);
        void StopCapture();
        LuaFrameRange GetAvailableFrames();
        bool TryReadFrame(long frameId, out LuaFrameData frame);
    }

    [Serializable]
    public sealed class LuaProfilerCapabilities
    {
        public bool available, hierarchy, timeline, selfTime, callCount, allocBytes, netMemoryDelta;
        public bool sourceLocation, runtimeFrame, remotePlayer, captureControl;
        public bool configurationControl;
        public bool? deepSamplingEnabled, hookInstalled, luaVmReady;
        public bool requiresPlayModeRestart;
        public string version, reason;
    }

    [Serializable]
    public sealed class LuaCaptureOptions
    {
        public string sessionId, targetId;
        public int frameLimit;
        public double durationSeconds;
    }

    [Serializable]
    public sealed class LuaFrameRange
    {
        public bool available;
        public long first, last;
    }

    [Serializable]
    public sealed class LuaFrameData
    {
        public long frameId;
        public long? runtimeFrame, monotonicTimestamp;
        public long? monotonicFrequency;
        public string monotonicClockDomain;
        public string targetId, sessionId, clockDomain;
        public List<LuaFunctionNode> nodes = new List<LuaFunctionNode>();
    }

    [Serializable]
    public sealed class LuaFunctionNode
    {
        public int nodeId;
        public int? parentId, line;
        public string functionName, sourcePath, vmId, coroutineId, threadId;
        public string kind, semantics; // native / Lua / anonymous / tail call / yield / resume, as reported.
        public long? callCount, allocBytes, netMemoryDeltaBytes;
        public double? totalMs, selfMs, startMs;
    }

    public sealed class MissingLuaProfilerProvider : ILuaProfilerProvider
    {
        public string ProviderId => "unavailable";
        public bool IsRecording => false;
        public LuaProfilerCapabilities GetCapabilities() => new LuaProfilerCapabilities
        { reason = "No real Lua Profiler provider registered. See Documentation~/Lua-Adapter.md." };
        public LuaFrameRange GetAvailableFrames() => new LuaFrameRange();
        public bool TryReadFrame(long frameId, out LuaFrameData frame) { frame = null; return false; }
        public void StartCapture(LuaCaptureOptions options) => throw new NotSupportedException(GetCapabilities().reason);
        public void StopCapture() => throw new NotSupportedException(GetCapabilities().reason);
    }
}
