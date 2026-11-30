using System;
using System.Collections.Generic;
using System.Linq;

namespace PerformanceMCP.Editor
{
    public static class FrameCorrelator
    {
        public static void Correlate(FrameData frame, IEnumerable<LuaFrameData> candidates)
        {
            var matches = candidates.Where(l => l.runtimeFrame == frame.runtimeFrame && l.targetId == frame.targetId && l.sessionId == frame.sessionId).ToList();
            Apply(frame, matches);
        }
        public static void CorrelateAll(IEnumerable<FrameData> frames, IEnumerable<LuaFrameData> candidates)
        {
            var index = candidates.Where(l => l.runtimeFrame.HasValue && !string.IsNullOrEmpty(l.targetId) && !string.IsNullOrEmpty(l.sessionId))
                .ToLookup(l => Tuple.Create(l.targetId, l.sessionId, l.runtimeFrame.Value));
            foreach (var frame in frames)
                Apply(frame, frame.runtimeFrame.HasValue ? index[Tuple.Create(frame.targetId, frame.sessionId, frame.runtimeFrame.Value)].ToList() : new List<LuaFrameData>());
        }
        static void Apply(FrameData frame, List<LuaFrameData> matches)
        {
            frame.luaFrameId = null;
            frame.mappingConfidence = "unmapped";
            frame.mappingResidualMs = null;
            frame.mappingResidualReason = "No unique matching target/session/runtime frame";
            if (!frame.runtimeFrame.HasValue || string.IsNullOrEmpty(frame.sessionId) || string.IsNullOrEmpty(frame.targetId)) return;
            if (matches.Count == 1)
            {
                frame.luaFrameId = matches[0].frameId;
                frame.mappingConfidence = "exact_runtime_frame_and_session";
                var lua = matches[0];
                if (frame.monotonicTimestamp.HasValue && lua.monotonicTimestamp.HasValue && frame.monotonicFrequency > 0 &&
                    frame.monotonicFrequency == lua.monotonicFrequency && !string.IsNullOrEmpty(frame.monotonicClockDomain) && frame.monotonicClockDomain == lua.monotonicClockDomain)
                {
                    frame.mappingResidualMs = Math.Abs((double)frame.monotonicTimestamp.Value - lua.monotonicTimestamp.Value) * 1000 / frame.monotonicFrequency.Value;
                    frame.mappingResidualReason = "Shared frame-anchor clock";
                }
                else frame.mappingResidualReason = "Matching frame identity; shared timestamp/frequency/clock evidence unavailable";
            }
            else if (matches.Count > 1)
            {
                frame.mappingConfidence = "ambiguous";
                frame.warnings.Add("Duplicate Lua frames for the same runtime frame/session; mapping withheld");
            }
        }
        public static string Classify(string name)
        {
            if (string.IsNullOrEmpty(name)) return "unknown";
            if (name.StartsWith("PerformanceMCP.Boundary", StringComparison.Ordinal)) return "cross_language";
            if (name == "PerformanceMCP.Copy" || name == FrameSyncMarker.MarkerName || name.StartsWith("PerformanceMCP.Internal.", StringComparison.Ordinal)) return "plugin_overhead";
            if (name.IndexOf("Wait", StringComparison.OrdinalIgnoreCase) >= 0 || name.Contains("Semaphore") || name.Contains("VSync") || name.Contains("PresentFrame")) return "wait";
            if (name == "GC.Alloc") return "allocation";
            if (name.StartsWith("GC.Collect", StringComparison.Ordinal)) return "gc";
            return "work";
        }
    }
}
