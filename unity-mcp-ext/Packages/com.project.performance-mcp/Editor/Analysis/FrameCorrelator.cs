using System;
using System.Collections.Generic;
using System.Linq;

namespace PerformanceMCP.Editor
{
    public static class FrameCorrelator
    {
        public static void Correlate(FrameData frame, IEnumerable<LuaFrameData> candidates)
        {
            frame.luaFrameId = null;
            frame.mappingConfidence = "unmapped";
            if (!frame.runtimeFrame.HasValue || string.IsNullOrEmpty(frame.sessionId) || string.IsNullOrEmpty(frame.targetId)) return;
            var matches = candidates.Where(l => l.runtimeFrame == frame.runtimeFrame && l.targetId == frame.targetId && l.sessionId == frame.sessionId).ToList();
            if (matches.Count == 1)
            {
                frame.luaFrameId = matches[0].frameId;
                frame.mappingConfidence = "exact_runtime_frame_and_session";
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
