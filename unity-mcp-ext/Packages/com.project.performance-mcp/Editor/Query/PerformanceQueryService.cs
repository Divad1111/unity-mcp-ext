using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace PerformanceMCP.Editor
{
    public static class PerformanceQueryService
    {
        public static JObject Execute(string tool, JObject parameters)
        {
            try
            {
                var response = Dispatch(tool, new Args(parameters));
                if (Encoding.UTF8.GetByteCount(response.ToString(Newtonsoft.Json.Formatting.None)) > 64 * 1024)
                    return PerfJson.Error("LIMIT_EXCEEDED", "Response exceeds 64 KiB; use narrower filters, pagination, or export");
                return response;
            }
            catch (PerfException e) { return PerfJson.Error(e.Code, e.Message); }
            catch (Exception e) { return PerfJson.Error("INTERNAL_ERROR", e.GetType().Name + ": " + e.Message); }
        }
        static JObject Dispatch(string tool, Args a)
        {
            var store = CaptureCoordinator.Store;
            if (tool == "perf_get_capabilities") return Capabilities();
            if (tool == "perf_configure_lua")
            {
                if (a.Json["deep_lua"] == null || a.Json["deep_lua"].Type == JTokenType.Null) throw new PerfException("INVALID_ARGUMENT", "deep_lua is required and must be true or false");
                bool? local = a.Json["local"] == null || a.Json["local"].Type == JTokenType.Null ? null : (bool?)a.Bool("local");
                return PerfJson.Success(MikuProfilerControl.Configure(a.Bool("deep_lua"), local), warnings: new[] { "Miku startup settings saved. Sampling begins only after entering Play Mode and creating a real Lua VM; no Play transition was requested." });
            }
            if (tool == "perf_list_captures")
            {
                // Freeze a listing identity in the query hash so changes invalidate continuation.
                var captures = store.List();
                return Pagination.Page(captures, store.InstanceId, "captures:" + string.Join(",", captures.Select(c => c.captureId + c.state)), a);
            }
            if (tool == "perf_snapshot_existing")
            {
                int? start = a.Json["start_frame"] == null || a.Json["start_frame"].Type == JTokenType.Null ? null : (int?)a.Int("start_frame", 0, 0);
                int? end = a.Json["end_frame"] == null || a.Json["end_frame"].Type == JTokenType.Null ? null : (int?)a.Int("end_frame", 0, 0);
                var m = CaptureCoordinator.Snapshot(start, end, a.Bool("include_lua", true));
                return PerfJson.Success(new { m.jobId, m.captureId, m.state }, m.captureId, m.warnings);
            }
            if (tool == "perf_start_capture")
            {
                if (a.Bool("start_lua") && !a.Bool("include_lua", true)) throw new PerfException("INVALID_ARGUMENT", "start_lua requires include_lua=true");
                Dictionary<string, string> conditions = null;
                if (a.Json["conditions"] != null)
                {
                    if (!(a.Json["conditions"] is JObject obj) || obj.Properties().Any(p => p.Value.Type != JTokenType.String)) throw new PerfException("INVALID_ARGUMENT", "conditions must be an object of string values");
                    conditions = obj.ToObject<Dictionary<string, string>>();
                }
                var m = CaptureCoordinator.Start(a.Int("frame_limit", 300, 1), a.Number("duration_seconds", 10, .01), a.Bool("include_lua", true), a.String("target"),
                    a.Bool("start_lua", false), a.Bool("archive_raw", false), conditions);
                return PerfJson.Success(new { m.captureId, m.jobId, m.state }, m.captureId, m.warnings);
            }
            if (tool == "perf_get_status") return PerfJson.Success(CaptureCoordinator.Status(a.String("capture_id"), a.String("job_id")), a.String("capture_id"));
            if (tool == "perf_cancel_job") return PerfJson.Success(CaptureCoordinator.Cancel(a.String("job_id", required: true)));
            if (tool == "perf_stop_capture") return PerfJson.Success(CaptureCoordinator.Stop(a.String("capture_id", required: true)), a.String("capture_id"));
            if (tool == "perf_list_targets") return Pagination.Page(ProfilerTargets.List(), store.InstanceId, "targets", a);
            if (tool == "perf_connect_target")
            {
                if (!a.Bool("confirm")) throw new PerfException("PERMISSION_DENIED", "confirm=true is required to change the Profiler target");
                ProfilerTargets.Connect(a.String("target_id", required: true));
                return PerfJson.Success(new { targetId = ProfilerTargets.CurrentId });
            }
            if (tool == "perf_import_raw")
            {
                if (!a.Bool("confirm_replace_history")) throw new PerfException("PERMISSION_DENIED", "Import replaces current Profiler history; explicitly set confirm_replace_history=true");
                string path = store.ControlledPath("Imports", a.String("path", required: true));
                if (!path.EndsWith(".raw", StringComparison.OrdinalIgnoreCase)) throw new PerfException("INVALID_ARGUMENT", "Only Unity .raw Profiler files are supported");
                if (!File.Exists(path)) throw new PerfException("NO_DATA", "Place the raw file under Library/PerformanceMCP/Imports first");
                if (new FileInfo(path).Length > PerformanceSettings.instance.maxCaptureBytes) throw new PerfException("LIMIT_EXCEEDED", "Import exceeds configured capture size limit");
                ProfilerTargets.Import(path);
                var m = CaptureCoordinator.Snapshot(null, null, a.Bool("include_lua", true), path);
                return PerfJson.Success(new { m.captureId, m.jobId, m.state }, m.captureId, new[] { "Current Profiler history was replaced by an explicitly authorized import" });
            }
            if (tool == "perf_compare_captures" || tool == "perf_check_regression")
                return CaptureComparison.Compare(store, a.String("baseline_id", required: true), a.String("candidate_id", required: true), a, tool == "perf_check_regression");
            string id = a.String("capture_id", required: true);
            var meta = store.Metadata(id, true);
            if (tool == "perf_get_summary")
            {
                var summary = store.ReadArtifact<CaptureSummary>(id, "summary.json");
                if (summary.validFrameCount == 0) throw new PerfException("NO_DATA", "No valid frames were copied; inspect capture status and missing-frame coverage");
                return PerfJson.Success(new { summary, coverage = Coverage(meta), conditions = meta.conditions, targetId = meta.targetId }, id, meta.warnings);
            }
            if (tool == "perf_get_frames")
            {
                string sort = a.Choice("sort", "frame_index", "frame_index", "frame_ms", "gc_bytes", "main_thread_ms");
                var headers = store.FrameHeaders(id);
                var values = sort == "frame_index" ? headers.OrderBy(f => f.frameIndex) : sort == "gc_bytes" ? headers.OrderByDescending(f => f.gcAllocBytes).ThenBy(f => f.frameIndex)
                    : sort == "main_thread_ms" ? headers.OrderByDescending(f => f.mainThreadMs).ThenBy(f => f.frameIndex) : headers.OrderByDescending(f => f.frameIntervalMs).ThenBy(f => f.frameIndex);
                return Pagination.Page(values.ToList(), id, tool + ":" + sort, a, meta.warnings);
            }
            if (tool == "perf_get_hotspots")
            {
                string source = a.Choice("source", "unity", "unity", "lua"), sort = a.Choice("sort", "self_ms", "self_ms", "total_ms", "calls", "gc_bytes"), thread = a.String("thread");
                var values = store.ReadArtifact<List<Hotspot>>(id, "hotspots.json").Where(h => h.source == source && (thread == null || h.threadId == thread));
                if (source == "lua" && !store.ReadArtifact<CaptureSummary>(id, "summary.json").luaAvailable) throw new PerfException("PROVIDER_UNAVAILABLE", "This capture contains no real Lua profiler frames");
                Func<Hotspot, double?> key = h => sort == "calls" ? h.calls : sort == "gc_bytes" ? h.gcAllocBytes : sort == "total_ms" ? h.totalMs : h.selfMs;
                return Pagination.Page(values.OrderByDescending(key).ThenBy(h => h.key, StringComparer.Ordinal).ToList(), id, tool + ":" + source + ":" + sort + ":" + thread, a, meta.warnings);
            }
            if (tool == "perf_get_cpu_hierarchy" || tool == "perf_get_cpu_timeline")
            {
                int frame = a.Int("frame_index", -1, 0);
                if (frame < 0) throw new PerfException("INVALID_ARGUMENT", "frame_index is required");
                string threadId = a.String("thread_id", required: true);
                var f = store.Frame(id, frame); var t = f.threads.FirstOrDefault(th => th.threadId == threadId);
                if (t == null) throw new PerfException("NO_DATA", "Thread not present in requested frame; enumerate perf_get_frames first");
                if (tool == "perf_get_cpu_hierarchy")
                {
                    if (t.hierarchy.Count == 0) throw new PerfException("NO_DATA", "CPU hierarchy is unavailable for this thread/frame");
                    int? parent = a.Json["parent_id"] == null || a.Json["parent_id"].Type == JTokenType.Null ? null : (int?)a.Int("parent_id", 0);
                    if (parent.HasValue && !t.hierarchy.Any(n => n.nodeId == parent)) throw new PerfException("NO_DATA", "Parent node does not exist");
                    return Pagination.Page(t.hierarchy.Where(n => n.parentId == parent).ToList(), id, tool + ":" + frame + ":" + threadId + ":" + parent, a, f.warnings);
                }
                double start = a.Number("start_ms", 0, 0), end = a.Number("end_ms", double.MaxValue, 0);
                if (t.timeline.Count == 0) throw new PerfException("NO_DATA", "CPU timeline is unavailable for this thread/frame");
                if (end < start) throw new PerfException("INVALID_ARGUMENT", "end_ms must be >= start_ms");
                return Pagination.Page(t.timeline.Where(n => n.startMs + n.durationMs >= start && n.startMs <= end).ToList(), id,
                    tool + ":" + frame + ":" + threadId + ":" + start.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + ":" + end.ToString("R", System.Globalization.CultureInfo.InvariantCulture), a, f.warnings);
            }
            if (tool == "perf_get_lua_hierarchy")
            {
                long luaId = a.Long("lua_frame_id"); string vm = a.String("vm_id");
                var entry = store.Index(id).FirstOrDefault(e => e.luaIds.Contains(luaId));
                if (entry == null) throw new PerfException("PROVIDER_UNAVAILABLE", "Lua frame not available in this capture");
                var f = store.Frame(id, entry.frameIndex).luaFrames.First(l => l.frameId == luaId);
                int? parent = a.Json["parent_id"] == null || a.Json["parent_id"].Type == JTokenType.Null ? null : (int?)a.Int("parent_id", 0);
                if (parent.HasValue && !f.nodes.Any(n => n.nodeId == parent && (vm == null || n.vmId == vm))) throw new PerfException("NO_DATA", "Lua parent node does not exist in the requested VM");
                return Pagination.Page(f.nodes.Where(n => n.parentId == parent && (vm == null || n.vmId == vm)).ToList(), id, tool + ":" + luaId + ":" + vm + ":" + parent, a, meta.warnings);
            }
            if (tool == "perf_get_wait_analysis")
            {
                var f = store.Frame(id, a.Int("frame_index", -1, 0));
                var waits = new List<object>();
                foreach (var t in f.threads)
                    foreach (var n in t.timeline.Where(n => n.category == "wait" || n.crossLanguageBoundary))
                    {
                        var links = t.flows.Where(l => l.nodeId == n.nodeId).ToList();
                        var related = f.threads.SelectMany(th => th.flows.Select(fl => new { threadId = th.threadId, flow = fl })).Where(x => links.Any(l => l.flowId == x.flow.flowId) && (x.threadId != t.threadId || x.flow.nodeId != n.nodeId)).ToList();
                        waits.Add(new { threadId = t.threadId, sample = n, flowEvidence = related, confidence = related.Count > 0 ? "shared_unity_flow_id" : "marker_only", cause = (string)null });
                    }
                return Pagination.Page(waits, id, tool + ":" + f.frameIndex, a, new[] { "A wait marker alone does not prove a GPU bottleneck or cross-thread causality. Shared flow IDs are explicit Unity instrumentation evidence." });
            }
            if (tool == "perf_export_capture") return PerfJson.Success(CaptureCoordinator.Export(id, a.Choice("format", "json", "json", "raw")), id);
            throw new PerfException("INVALID_ARGUMENT", "Unknown performance tool: " + tool);
        }
        static object Coverage(CaptureMetadata m) => new { requestedFrames = m.requestedFrames, copiedFrames = m.copiedFrames, missingFrames = m.missingFrames, droppedSamplesLowerBound = m.droppedSamples, m.state };
        public static JObject Capabilities()
        {
            var lua = LuaProfilerRegistry.Provider;
            var settings = PerformanceSettings.instance;
            return PerfJson.Success(new
            {
                unityVersion = Application.unityVersion, mcpVersion = ProfilerTargets.McpVersion, packageVersion = ProfilerTargets.PackageVersion, instanceId = CaptureCoordinator.Store.InstanceId,
                targetId = ProfilerTargets.CurrentId, editorPlayMode = EditorApplication.isPlaying,
                unity = new { hierarchy = true, timeline = true, gcAllocBytes = true, stableFrames = new { first = UnityProfilerReader.FirstFrame, last = UnityProfilerReader.StableLastFrame },
                    frameSync = "frame metadata GUID + runtime frame + runtime session", flowLinks = true, rawImport = ProfilerTargets.CanImport, remoteConnection = ProfilerTargets.CanConnect,
                    gpuTiming = "nullable; target/platform dependent", detailedGpuPassTiming = false, sourceMapping = "markers are not necessarily methods; unknown without provider evidence",
                    luaBoundaries = "Owned local include_lua captures instrument existing LuaUpdater lifecycle delegates; other bridges require explicit instrumentation" },
                lua = new { providerId = lua.ProviderId, capabilities = lua.GetCapabilities(), isRecording = lua.IsRecording },
                limits = new { maxFrames = settings.maxFrames, maxDurationSeconds = settings.maxDurationSeconds, maxCaptureBytes = settings.maxCaptureBytes,
                    maxSamplesPerThread = settings.maxSamplesPerThread, responseBytes = 65536, defaultPageSize = 50, maxPageSize = 200 },
                defaults = new { mode = "read-existing", frameLimit = 300, durationSeconds = 10, deepProfile = false, allocationCallstacks = false, startLua = false },
                upstreamReuse = new[] { "manage_profiler/get_frame_timing", "manage_profiler/get_counters", "manage_profiler/get_object_memory", "manage_profiler/memory_*", "manage_profiler/frame_debugger_*" },
                limitations = new[] { "Do not run upstream profiler_start/stop/set_areas while an owned capture is active", "Remote Editor/Player clocks cannot be compared", "No arbitrary code execution or extra server", "Historical GPU data may be unavailable", "No automatic capture deletion; Library is local-only" }
            }, warnings: CaptureCoordinator.RecoveryWarnings);
        }
    }
}
