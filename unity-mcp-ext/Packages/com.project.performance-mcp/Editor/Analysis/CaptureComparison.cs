using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace PerformanceMCP.Editor
{
    public static class CaptureComparison
    {
        public static JObject Compare(CaptureStore store, string baseline, string candidate, Args args, bool regression)
        {
            var a = store.Metadata(baseline, true); var b = store.Metadata(candidate, true);
            var sa = store.ReadArtifact<CaptureSummary>(baseline, "summary.json"); var sb = store.ReadArtifact<CaptureSummary>(candidate, "summary.json");
            var warnings = new List<string>();
            var required = new[] { "device", "scene", "quality", "resolution", "v_sync_count", "target_frame_rate", "warmup", "capture_mode", "deep_profile", "allocation_callstacks", "target_platform", "unity_version" };
            foreach (var key in required.Union(a.conditions.Keys).Union(b.conditions.Keys).Distinct())
            {
                if (key == "revision") continue; // Expected to differ for an optimization.
                bool av = a.conditions.TryGetValue(key, out var x), bv = b.conditions.TryGetValue(key, out var y);
                if (!av || !bv || string.IsNullOrWhiteSpace(x) || string.IsNullOrWhiteSpace(y) || x == "unknown" || y == "unknown" || x.EndsWith(":unknown",StringComparison.Ordinal) || y.EndsWith(":unknown",StringComparison.Ordinal)) warnings.Add("Comparison condition unknown: " + key);
                else if (x != y) warnings.Add("Comparison condition differs: " + key + " (" + x + " / " + y + ")");
            }
            if (a.state != CaptureState.Ready || b.state != CaptureState.Ready) warnings.Add("At least one capture has partial, failed or canceled coverage");
            if (sa.validFrameCount != sb.validFrameCount) warnings.Add("Different valid frame counts; compare normalized distributions, not totals");
            var metrics = new JObject();
            void Add(string name, double? x, double? y)
            {
                metrics[name] = new JObject { ["baseline"] = x, ["candidate"] = y, ["absoluteChange"] = y - x,
                    ["percentChange"] = x.HasValue && y.HasValue && x.Value != 0 ? (y - x) / Math.Abs(x.Value) * 100 : null };
            }
            Add("frame_mean_ms", sa.frameTimeMs.mean, sb.frameTimeMs.mean); Add("frame_p95_ms", sa.frameTimeMs.p95, sb.frameTimeMs.p95);
            Add("frame_p99_ms", sa.frameTimeMs.p99, sb.frameTimeMs.p99); Add("main_thread_mean_ms", sa.mainThreadMs.mean, sb.mainThreadMs.mean);
            Add("render_thread_mean_ms", sa.renderThreadMs.mean, sb.renderThreadMs.mean); Add("gpu_mean_ms", sa.gpuTimeMs.mean, sb.gpuTimeMs.mean);
            Add("gc_mean_bytes", sa.gcAllocBytes.mean, sb.gcAllocBytes.mean);
            var data = new JObject { ["baselineId"] = baseline, ["candidateId"] = candidate, ["comparable"] = warnings.Count == 0, ["metrics"] = metrics };
            if (regression)
            {
                double percent = args.Number("max_regression_percent", 5, 0, 10000), absolute = args.Number("min_absolute_ms", .1, 0, 10000);
                var failures = new JArray(); int evaluated = 0;
                foreach (var property in metrics.Properties().Where(p => p.Name.EndsWith("_ms", StringComparison.Ordinal)))
                {
                    var p = property.Value["percentChange"]; var delta = property.Value["absoluteChange"];
                    if (p.Type == JTokenType.Null || delta.Type == JTokenType.Null) continue;
                    evaluated++;
                    if (p.Value<double>() > percent && delta.Value<double>() > absolute) failures.Add(property.Name);
                }
                data["thresholdPercent"] = percent; data["minAbsoluteMs"] = absolute; data["failedMetrics"] = failures;
                data["evaluatedMetrics"] = evaluated;
                data["verdict"] = warnings.Count > 0 || evaluated == 0 ? "inconclusive" : failures.Count > 0 ? "regression" : "passed";
            }
            return PerfJson.Success(data, candidate, warnings);
        }
    }
}
