using System;
using System.Collections.Generic;

namespace PerformanceMCP
{
    public enum CaptureState { Idle, Recording, Finalizing, Ready, Failed, Canceled, Partial }

    [Serializable]
    public sealed class CaptureMetadata
    {
        public int schemaVersion = 1;
        public string captureId, jobId, instanceId, sessionId, targetId, createdUtc, completedUtc;
        public string mode, unityVersion, mcpVersion, luaProviderId, platform, originalRawPath;
        public CaptureState state;
        public int requestedFrames, copiedFrames, missingFrames, droppedSamples;
        public long storedBytes;
        public bool includeLua, includesPluginOverhead = true;
        public Dictionary<string, string> conditions = new Dictionary<string, string>();
        public List<string> warnings = new List<string>();
        public List<int> missingFrameIndices = new List<int>();
        public string failureCode, failureMessage;
    }

    [Serializable]
    public sealed class FrameData
    {
        public int frameIndex;
        public bool valid, truncated;
        public string targetId, sessionId, clockDomain;
        public long? runtimeFrame, luaFrameId, monotonicTimestamp;
        public long? monotonicFrequency;
        public string monotonicClockDomain, mappingResidualReason;
        public double? mappingResidualMs;
        public uint? profilerRuntimeSessionId;
        public double? frameStartMs, frameIntervalMs, mainThreadMs, renderThreadMs, gpuMs;
        public long? gcAllocBytes;
        public string mappingConfidence = "unmapped";
        public List<ThreadData> threads = new List<ThreadData>();
        public List<LuaFrameData> luaFrames = new List<LuaFrameData>();
        public List<CounterValue> counters = new List<CounterValue>();
        public List<string> warnings = new List<string>();
    }

    [Serializable]
    public sealed class ThreadData
    {
        public string threadId, group, name, role;
        public int threadIndex;
        public List<SampleNode> hierarchy = new List<SampleNode>();
        public List<TimelineSample> timeline = new List<TimelineSample>();
        public List<FlowLink> flows = new List<FlowLink>();
    }

    [Serializable]
    public sealed class SampleNode
    {
        public int nodeId;
        public int? parentId, markerId;
        public string name, path, threadId, category, sourcePath;
        public int? line;
        public string sourceConfidence = "unknown";
        public double totalMs;
        public double? selfMs;
        public long? calls, gcAllocBytes;
        public int childrenCount;
    }

    [Serializable]
    public sealed class TimelineSample
    {
        public int nodeId, depth;
        public int? parentId, markerId;
        public string name, category, threadId, clockDomain;
        public ulong startNs;
        public double startMs, durationMs;
        public bool crossLanguageBoundary;
    }

    [Serializable]
    public sealed class FlowLink
    {
        public int nodeId;
        public uint flowId;
        public string flowType;
    }

    [Serializable]
    public sealed class CounterValue
    {
        public string name, unit, domain;
        public double? value;
    }

    [Serializable]
    public sealed class Distribution
    {
        public int count;
        public double? mean, p50, p95, p99, max;
    }

    [Serializable]
    public sealed class CounterSummary
    {
        public string name, unit, domain;
        public int missingFrameCount;
        public Distribution distribution;
    }

    [Serializable]
    public sealed class CaptureSummary
    {
        public int frameCount, validFrameCount, missingFrameCount, mappedFrameCount, duplicateMappings, syncPointCount;
        public double? mappingResidualMs, fps;
        public int unmappedFrameCount, missingRuntimeFrameCount;
        public Distribution mappingResidualsMs;
        public string mappingResidualEvidence = "Absolute difference of matching frame anchors in the same monotonic clock; unknown without shared clock evidence.";
        public List<CounterSummary> counters = new List<CounterSummary>();
        public Distribution frameTimeMs, mainThreadMs, renderThreadMs, gpuTimeMs, gcAllocBytes;
        public List<int> slowFrames = new List<int>();
        public List<string> bottleneckCandidates = new List<string>();
        public bool luaAvailable, includesPluginOverhead = true;
        public string percentileMethod = "nearest-rank", frameTimeEvidence = "consecutive Profiler frame start timestamps";
        public string timingCaveat = "CPU threads overlap. Lua may be included in Unity CPU time. Do not add them.";
    }

    [Serializable]
    public sealed class Hotspot
    {
        public string key, source, name, path, threadId, category, sourcePath;
        public int? line;
        public double totalMs;
        public double? selfMs;
        public long? calls, gcAllocBytes;
        public int activeFrames, validFrames;
        public double meanTotalMs, activeMeanTotalMs;
        public double? meanSelfMs, activeMeanSelfMs;
        public List<HotspotEvidence> evidence = new List<HotspotEvidence>();
        public string inclusiveCaveat = "Grouped by complete call path; ancestor and descendant inclusive times overlap.";
    }

    [Serializable]
    public sealed class HotspotEvidence
    {
        public int frameIndex, nodeId;
        public long? luaFrameId;
    }
}
