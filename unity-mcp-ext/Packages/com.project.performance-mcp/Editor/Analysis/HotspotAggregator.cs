using System;
using System.Collections.Generic;
using System.Linq;

namespace PerformanceMCP.Editor
{
    public static class Statistics
    {
        public static Distribution Describe(IEnumerable<double?> values)
        {
            var sorted = values.Where(v => v.HasValue && !double.IsNaN(v.Value) && !double.IsInfinity(v.Value)).Select(v => v.Value).OrderBy(v => v).ToArray();
            if (sorted.Length == 0) return new Distribution();
            return new Distribution { count = sorted.Length, mean = sorted.Average(), p50 = Rank(sorted, .50), p95 = Rank(sorted, .95), p99 = Rank(sorted, .99), max = sorted[sorted.Length - 1] };
        }
        static double Rank(double[] sorted, double p) => sorted[Math.Max(0, (int)Math.Ceiling(p * sorted.Length) - 1)];
    }

    public sealed class HotspotAggregator
    {
        readonly Dictionary<string, Hotspot> hotspots = new Dictionary<string, Hotspot>(StringComparer.Ordinal);
        readonly List<FrameData> frames = new List<FrameData>(); // Metadata only, samples are streamed to disk.
        readonly HashSet<string> luaFrames = new HashSet<string>();
        int luaValidFrames;
        public int DroppedKeys { get; private set; }
        public int MaxKeys = 100000;
        public void Add(FrameData frame)
        {
            frames.Add(frame);
            if (!frame.valid) return;
            var seen = new HashSet<string>();
            foreach (var thread in frame.threads)
                foreach (var node in thread.hierarchy)
                    AddNode("unity", thread.threadId, node.name, node.path, node.category, node.totalMs, node.selfMs, node.calls, node.gcAllocBytes,
                        node.sourcePath, node.line, frame.frameIndex, node.nodeId, null, seen);
            foreach (var lua in frame.luaFrames)
            {
                if (!luaFrames.Add(lua.targetId + "|" + lua.sessionId + "|" + lua.frameId)) continue;
                luaValidFrames++;
                var luaSeen = new HashSet<string>();
                var byId = lua.nodes.ToDictionary(n => n.nodeId);
                foreach (var node in lua.nodes)
                {
                    if (!node.totalMs.HasValue) continue;
                    var path = LuaPath(node, byId);
                    var thread = node.vmId + "/" + node.coroutineId + "/" + node.threadId;
                    AddNode("lua", thread, node.functionName, path, node.kind, node.totalMs.Value, node.selfMs, node.callCount, node.allocBytes,
                        node.sourcePath, node.line, frame.frameIndex, node.nodeId, lua.frameId, luaSeen);
                }
            }
        }
        public static string LuaPath(LuaFunctionNode node, Dictionary<int, LuaFunctionNode> nodes)
        {
            var parts = new List<string>(); var seen = new HashSet<int>();
            for (var n = node; n != null;)
            {
                if (!seen.Add(n.nodeId)) throw new PerfException("INVALID_ARGUMENT", "Lua provider returned a cyclic hierarchy");
                if (parts.Count >= 512) throw new PerfException("LIMIT_EXCEEDED", "Lua hierarchy exceeds maximum depth");
                parts.Add(n.functionName + "@" + n.sourcePath + ":" + n.line);
                n = n.parentId.HasValue && nodes.TryGetValue(n.parentId.Value, out var parent) ? parent : null;
            }
            parts.Reverse(); return string.Join("/", parts);
        }
        void AddNode(string source, string thread, string name, string path, string category, double total, double? self, long? calls, long? gc,
            string sourcePath, int? line, int frame, int node, long? lua, HashSet<string> seen)
        {
            string key = PerfJson.Hash(source + "\0" + thread + "\0" + path);
            if (!hotspots.TryGetValue(key, out var h))
            {
                if (hotspots.Count >= MaxKeys) { DroppedKeys++; return; }
                h = new Hotspot { key = key, source = source, threadId = thread, name = name, path = path, category = category, selfMs = self.HasValue ? 0 : (double?)null,
                    calls = calls.HasValue ? 0 : (long?)null, gcAllocBytes = gc.HasValue ? 0 : (long?)null, sourcePath = sourcePath, line = line };
                hotspots.Add(key, h);
            }
            h.totalMs += total;
            h.selfMs = h.selfMs.HasValue && self.HasValue ? h.selfMs + self : null;
            h.calls = h.calls.HasValue && calls.HasValue ? h.calls + calls : null;
            h.gcAllocBytes = h.gcAllocBytes.HasValue && gc.HasValue ? h.gcAllocBytes + gc : null;
            if (seen.Add(key)) h.activeFrames++;
            if (h.evidence.Count < 64) h.evidence.Add(new HotspotEvidence { frameIndex = frame, nodeId = node, luaFrameId = lua });
        }
        public List<Hotspot> FinishHotspots()
        {
            int valid = frames.Count(f => f.valid);
            foreach (var h in hotspots.Values)
            {
                h.validFrames = h.source == "lua" ? luaValidFrames : valid;
                h.meanTotalMs = h.validFrames == 0 ? 0 : h.totalMs / h.validFrames;
                h.meanSelfMs = h.validFrames == 0 ? null : h.selfMs / h.validFrames;
                h.activeMeanTotalMs = h.totalMs / h.activeFrames;
                h.activeMeanSelfMs = h.selfMs / h.activeFrames;
            }
            return hotspots.Values.OrderBy(h => h.key, StringComparer.Ordinal).ToList();
        }
        public CaptureSummary Summary(int requested, int missing)
        {
            var valid = frames.Where(f => f.valid).ToList();
            var s = new CaptureSummary
            {
                frameCount = requested, validFrameCount = valid.Count, missingFrameCount = missing,
                mappedFrameCount = valid.Count(f => f.luaFrameId.HasValue), syncPointCount = valid.Count(f => f.runtimeFrame.HasValue),
                duplicateMappings = valid.Count(f => f.mappingConfidence == "ambiguous"),
                unmappedFrameCount = valid.Count(f => !f.luaFrameId.HasValue), missingRuntimeFrameCount = valid.Count(f => !f.runtimeFrame.HasValue),
                mappingResidualsMs = Statistics.Describe(valid.Select(f => f.mappingResidualMs)),
                frameTimeMs = Statistics.Describe(valid.Select(f => f.frameIntervalMs)), mainThreadMs = Statistics.Describe(valid.Select(f => f.mainThreadMs)),
                renderThreadMs = Statistics.Describe(valid.Select(f => f.renderThreadMs)), gpuTimeMs = Statistics.Describe(valid.Select(f => f.gpuMs)),
                gcAllocBytes = Statistics.Describe(valid.Select(f => (double?)f.gcAllocBytes)), luaAvailable = luaValidFrames > 0,
                slowFrames = valid.Where(f => f.frameIntervalMs.HasValue).OrderByDescending(f => f.frameIntervalMs).Take(10).Select(f => f.frameIndex).ToList()
            };
            s.mappingResidualMs = s.mappingResidualsMs.max;
            // Group by units and source domain as well as name; absent counters are unknown, not zero.
            s.counters = valid.SelectMany(f => f.counters).GroupBy(c => Tuple.Create(c.name, c.unit, c.domain))
                .OrderBy(g => g.Key.Item1, StringComparer.Ordinal).ThenBy(g => g.Key.Item2, StringComparer.Ordinal).ThenBy(g => g.Key.Item3, StringComparer.Ordinal)
                .Select(g => {
                    var distribution = Statistics.Describe(valid.Select(f => f.counters.FirstOrDefault(c => c.name == g.Key.Item1 && c.unit == g.Key.Item2 && c.domain == g.Key.Item3)?.value));
                    return new CounterSummary { name = g.Key.Item1, unit = g.Key.Item2, domain = g.Key.Item3,
                        distribution = distribution, missingFrameCount = valid.Count - distribution.count };
                }).ToList();
            s.fps = s.frameTimeMs.mean > 0 ? 1000 / s.frameTimeMs.mean : null;
            var top = hotspots.Values.Where(h => h.source == "unity").OrderByDescending(h => h.selfMs).Take(20).ToList();
            if (top.Any(h => h.category == "wait")) s.bottleneckCandidates.Add("Waiting is prominent; inspect flow links, frame pacing and GPU evidence before attributing a GPU bottleneck.");
            if (top.Any(h => h.name != null && (h.name.Contains("Rebuild") || h.name.Contains("Canvas")))) s.bottleneckCandidates.Add("UI rebuild markers appear in CPU self-time hotspots; inspect the evidence frames and call paths.");
            if (s.gcAllocBytes.max > 0) s.bottleneckCandidates.Add("Managed allocations observed; inspect GC allocation hotspots and collection markers separately.");
            if (top.Any(h => h.category == "cross_language")) s.bottleneckCandidates.Add("Instrumented C#/Lua boundaries observed; inclusive time may already contain Lua work.");
            return s;
        }
    }
}
