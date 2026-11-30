using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor.Profiling;
using UnityEditorInternal;
using UnityEngine.Profiling;

namespace PerformanceMCP.Editor
{
    public sealed class UnityProfilerReader
    {
        static readonly PropertyInfo RuntimeSession = typeof(FrameDataView).GetProperty("runtimeSessionId", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        public static int FirstFrame => ProfilerDriver.firstFrameIndex;
        // Newest frame may still receive samples while recording.
        public static int StableLastFrame => ProfilerDriver.lastFrameIndex - (ProfilerDriver.enabled || Profiler.enabled ? 1 : 0);
        public static FrameCopy Begin(int frame, string targetId) => new FrameCopy(frame, targetId);

        public sealed class FrameCopy
        {
            public readonly FrameData Frame;
            int nextThread, threadCount;
            readonly int nodeLimit;
            int copiedNodes;
            public bool Done { get; private set; }
            public FrameCopy(int frame, string targetId)
            {
                Frame = new FrameData { frameIndex = frame, targetId = targetId, clockDomain = "unverified-unity-profiler:" + targetId };
                nodeLimit = PerformanceSettings.instance.maxSamplesPerThread;
                if (frame < FirstFrame || frame > StableLastFrame) { Frame.warnings.Add("FRAME_EXPIRED: frame outside stable history"); Done = true; return; }
                using (var iterator = new ProfilerFrameDataIterator()) threadCount = iterator.GetThreadCount(frame);
                if (threadCount > PerformanceSettings.instance.maxThreadsPerFrame)
                {
                    threadCount = PerformanceSettings.instance.maxThreadsPerFrame;
                    Frame.truncated = true; Frame.warnings.Add("Thread count exceeded configured bound");
                }
                Done = threadCount == 0;
            }
            // One native thread at a time; no native handles survive an Editor update.
            public void Step()
            {
                if (Done) return;
                if (Frame.frameIndex < FirstFrame) { Frame.warnings.Add("FRAME_EXPIRED: history overwritten during copy"); Frame.truncated = true; Done = true; return; }
                int index = nextThread++;
                using (var raw = ProfilerDriver.GetRawFrameDataView(Frame.frameIndex, index))
                {
                    if (raw.valid)
                    {
                        if (!Frame.profilerRuntimeSessionId.HasValue && RuntimeSession?.GetValue(raw) is uint session && session != 0)
                        { Frame.profilerRuntimeSessionId = session; Frame.clockDomain = "unity-profiler-runtime:" + session; }
                        var t = new ThreadData { threadIndex = index, name = raw.threadName, group = raw.threadGroupName,
                            threadId = raw.threadGroupName + "/" + raw.threadName + "#" + raw.threadId, role = Role(raw.threadName) };
                        Frame.valid = true;
                        if (t.role == "main")
                        {
                            Frame.mainThreadMs = raw.frameTimeMs >= 0 ? raw.frameTimeMs : (double?)null;
                            Frame.frameStartMs = raw.frameStartTimeMs;
                            Frame.gpuMs = raw.frameGpuTimeMs > 0 ? raw.frameGpuTimeMs : (double?)null;
                            ReadSync(raw);
                            ReadCounters(raw);
                        }
                        else if (t.role == "render") Frame.renderThreadMs = raw.frameTimeMs >= 0 ? raw.frameTimeMs : (double?)null;
                        ReadTimeline(raw, t);
                        ReadHierarchy(index, t);
                        Frame.threads.Add(t);
                    }
                }
                if (nextThread >= threadCount)
                {
                    Done = true;
                    // GC.Alloc metadata is bytes. Counter is preferred, no inclusive-node summation.
                    if (!Frame.gcAllocBytes.HasValue)
                    {
                        long total = 0; bool found = false;
                        foreach (var t in Frame.threads)
                            foreach (var n in t.hierarchy.Where(n => n.name == "GC.Alloc"))
                                if (n.gcAllocBytes.HasValue) { total += n.gcAllocBytes.Value; found = true; }
                        if (found) Frame.gcAllocBytes = total;
                    }
                }
            }
            static string Role(string name) => name == "Main Thread" ? "main" : name == "Render Thread" || name == "UnityGfxDeviceWorker" ? "render" : "worker";
            void ReadSync(RawFrameDataView raw)
            {
                if (raw.GetFrameMetaDataCount(FrameSyncMarker.MetadataGuid, FrameSyncMarker.MetadataTag) != 1) return;
                // This NativeArray borrows the native view's storage; never dispose or retain it.
                var sync = raw.GetFrameMetaData<FrameSyncData>(FrameSyncMarker.MetadataGuid, FrameSyncMarker.MetadataTag);
                if (sync.Length != 1) { Frame.warnings.Add("Duplicate/invalid frame sync metadata"); return; }
                Frame.runtimeFrame = sync[0].runtimeFrame;
                Frame.monotonicTimestamp = sync[0].monotonicTimestamp;
                byte[] bytes = new byte[16];
                Buffer.BlockCopy(BitConverter.GetBytes(sync[0].sessionHigh), 0, bytes, 0, 8);
                Buffer.BlockCopy(BitConverter.GetBytes(sync[0].sessionLow), 0, bytes, 8, 8);
                Frame.sessionId = new Guid(bytes).ToString("N");
                Frame.monotonicClockDomain = "runtime-stopwatch:" + Frame.sessionId;
                if (raw.GetFrameMetaDataCount(FrameSyncMarker.MetadataGuid, FrameSyncMarker.ClockMetadataTag) == 1)
                {
                    var clock = raw.GetFrameMetaData<FrameSyncClockData>(FrameSyncMarker.MetadataGuid, FrameSyncMarker.ClockMetadataTag);
                    if (clock.Length == 1 && clock[0].frequency > 0) Frame.monotonicFrequency = clock[0].frequency;
                }
            }
            void ReadCounters(RawFrameDataView raw)
            {
                foreach (var name in new[] { "GC Allocated In Frame", "Total Used Memory", "Total Reserved Memory", "Draw Calls Count", "Batches Count", "SetPass Calls Count" })
                {
                    int marker = raw.GetMarkerId(name);
                    long? value = marker >= 0 && raw.HasCounterValue(marker) ? raw.GetCounterValueAsLong(marker) : (long?)null;
                    string unit = name.Contains("Count") ? "count" : "bytes";
                    Frame.counters.Add(new CounterValue { name = name, unit = unit, domain = "profiled-target-frame", value = value });
                    if (name == "GC Allocated In Frame" && value >= 0) Frame.gcAllocBytes = value;
                }
            }
            void ReadHierarchy(int index, ThreadData thread)
            {
                int remaining = Math.Max(0, Math.Min(nodeLimit, PerformanceSettings.instance.maxNodesPerFrame - copiedNodes));
                if (remaining == 0) { Frame.truncated = true; Frame.warnings.Add("Frame node budget exhausted; hierarchy omitted for " + thread.threadId); return; }
                using (var view = ProfilerDriver.GetHierarchyFrameDataView(Frame.frameIndex, index, HierarchyFrameDataView.ViewModes.MergeSamplesWithTheSameName, HierarchyFrameDataView.columnDontSort, false))
                {
                    if (!view.valid) { Frame.warnings.Add("Hierarchy unavailable for thread " + thread.threadId); return; }
                    int root = view.GetRootItemID();
                    var stack = new Stack<Tuple<int, int?, string>>();
                    var children = new List<int>();
                    view.GetItemChildren(root, children);
                    for (int i = children.Count - 1; i >= 0; i--) stack.Push(Tuple.Create(children[i], (int?)null, ""));
                    while (stack.Count > 0 && thread.hierarchy.Count < remaining)
                    {
                        var item = stack.Pop(); int id = item.Item1;
                        string name = view.GetItemName(id), path = item.Item3 + "/" + Escape(name);
                        if (view.GetItemDepth(id) > PerformanceSettings.instance.maxCallDepth || path.Length > 8192)
                        { Frame.truncated = true; Frame.warnings.Add("Hierarchy depth/path length limit exceeded"); continue; }
                        children.Clear(); view.GetItemChildren(id, children);
                        thread.hierarchy.Add(new SampleNode
                        {
                            nodeId = id, parentId = item.Item2, name = name, path = path, markerId = view.GetItemMarkerID(id), threadId = thread.threadId,
                            totalMs = view.GetItemColumnDataAsDouble(id, HierarchyFrameDataView.columnTotalTime),
                            selfMs = view.GetItemColumnDataAsDouble(id, HierarchyFrameDataView.columnSelfTime),
                            calls = (long)view.GetItemColumnDataAsDouble(id, HierarchyFrameDataView.columnCalls),
                            gcAllocBytes = (long)view.GetItemColumnDataAsDouble(id, HierarchyFrameDataView.columnGcMemory),
                            childrenCount = children.Count, category = FrameCorrelator.Classify(name)
                        });
                        for (int i = children.Count - 1; i >= 0; i--) stack.Push(Tuple.Create(children[i], (int?)id, path));
                    }
                    if (stack.Count > 0) { Frame.truncated = true; Frame.warnings.Add("Hierarchy truncated at node bound for " + thread.threadId); }
                    copiedNodes += thread.hierarchy.Count;
                }
            }
            public static string Escape(string name) => (name ?? "").Replace("~", "~0").Replace("/", "~1");
            void ReadTimeline(RawFrameDataView raw, ThreadData thread)
            {
                var stack = new Stack<Tuple<int, int>>(); // sample id and exclusive subtree end
                int count = Math.Max(0, Math.Min(raw.sampleCount, Math.Min(nodeLimit, PerformanceSettings.instance.maxNodesPerFrame - copiedNodes)));
                var flows = new List<RawFrameDataView.FlowEvent>();
                for (int i = 0; i < count; i++)
                {
                    while (stack.Count > 0 && i >= stack.Peek().Item2) stack.Pop();
                    if (stack.Count > PerformanceSettings.instance.maxCallDepth) { Frame.truncated = true; Frame.warnings.Add("Timeline depth limit exceeded"); break; }
                    int recursive = raw.GetSampleChildrenCountRecursive(i), direct = raw.GetSampleChildrenCount(i);
                    if (recursive < direct || i + (long)recursive >= raw.sampleCount || (stack.Count > 0 && i + recursive >= stack.Peek().Item2))
                    { Frame.truncated = true; Frame.warnings.Add("Invalid raw sample tree; timeline stopped"); break; }
                    string name = raw.GetSampleName(i);
                    thread.timeline.Add(new TimelineSample { nodeId = i, parentId = stack.Count == 0 ? null : (int?)stack.Peek().Item1,
                        depth = stack.Count, markerId = raw.GetSampleMarkerId(i), name = name, threadId = thread.threadId,
                        startNs = raw.GetSampleStartTimeNs(i), startMs = raw.GetSampleStartTimeMs(i) - raw.frameStartTimeMs,
                        durationMs = raw.GetSampleTimeMs(i), category = FrameCorrelator.Classify(name), clockDomain = Frame.clockDomain,
                        crossLanguageBoundary = name?.StartsWith("PerformanceMCP.Boundary", StringComparison.Ordinal) == true });
                    flows.Clear(); raw.GetSampleFlowEvents(i, flows);
                    foreach (var f in flows) thread.flows.Add(new FlowLink { nodeId = i, flowId = f.FlowId, flowType = f.FlowEventType.ToString() });
                    if (direct > 0) stack.Push(Tuple.Create(i, i + recursive + 1));
                }
                if (raw.sampleCount > count) { Frame.truncated = true; Frame.warnings.Add("Timeline truncated at node bound for " + thread.threadId); }
                copiedNodes += thread.timeline.Count;
            }
        }
    }
}
