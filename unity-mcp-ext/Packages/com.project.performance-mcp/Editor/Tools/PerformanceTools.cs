using MCPForUnity.Editor.Tools;
using Newtonsoft.Json.Linq;

namespace PerformanceMCP.Editor.Tools
{
    [McpForUnityTool("perf_get_capabilities", Description = "Report actual Unity, MCP, Lua capabilities and limits.")]
    public static class PerfGetCapabilitiesTool
    {
        public sealed class Parameters
        {
        }
        public static object HandleCommand(JObject args) => PerformanceQueryService.Execute("perf_get_capabilities", args);
    }

    [McpForUnityTool("perf_configure_lua", Description = "Configure Miku Deep Lua before Play Mode. Persists settings; never starts, stops or restarts Play Mode.")]
    public static class PerfConfigureLuaTool
    {
        public sealed class Parameters
        {
            [ToolParameter("Enable or disable Miku Deep Lua for the next Play session.", Required = true)]
            public bool deep_lua { get; set; }
            [ToolParameter("Optional Miku delivery mode; true for Editor-local samples. Omit to preserve the current mode.", Required = false)]
            public bool? local { get; set; }
        }
        public static object HandleCommand(JObject args) => PerformanceQueryService.Execute("perf_configure_lua", args);
    }

    [McpForUnityTool("perf_list_captures", Description = "Page capture history belonging to this Unity project.")]
    public static class PerfListCapturesTool
    {
        public sealed class Parameters
        {
            [ToolParameter("Opaque cursor for the identical capture/query; expires on reload.", Required = false)]
            public string cursor { get; set; }
            [ToolParameter("Default 50; range 1 to 200.", Required = false)]
            public int? page_size { get; set; }
        }
        public static object HandleCommand(JObject args) => PerformanceQueryService.Execute("perf_list_captures", args);
    }

    [McpForUnityTool("perf_snapshot_existing", Description = "Copy stable existing Profiler frames read-only; returns a job ID.")]
    public static class PerfSnapshotExistingTool
    {
        public sealed class Parameters
        {
            [ToolParameter("Start frame.", Required = false)]
            public int? start_frame { get; set; }
            [ToolParameter("End frame.", Required = false)]
            public int? end_frame { get; set; }
            [ToolParameter("Include lua.", Required = false)]
            public bool? include_lua { get; set; }
        }
        public static object HandleCommand(JObject args) => PerformanceQueryService.Execute("perf_snapshot_existing", args);
    }

    [McpForUnityTool("perf_start_capture", Description = "Explicitly start an owned bounded capture; does not enter Play Mode. Poll perf_get_status.")]
    public static class PerfStartCaptureTool
    {
        public sealed class Parameters
        {
            [ToolParameter("Frame limit.", Required = false)]
            public int? frame_limit { get; set; }
            [ToolParameter("Duration seconds.", Required = false)]
            public double? duration_seconds { get; set; }
            [ToolParameter("Include lua.", Required = false)]
            public bool? include_lua { get; set; }
            [ToolParameter("Target.", Required = false)]
            public string target { get; set; }
            [ToolParameter("Explicitly start a real idle provider; default false.", Required = false)]
            public bool? start_lua { get; set; }
            [ToolParameter("Archive local raw logging in addition to streamed DTOs; default false.", Required = false)]
            public bool? archive_raw { get; set; }
            [ToolParameter("String-valued conditions: scene, warmup, revision, device etc.", Required = false)]
            public object conditions { get; set; }
        }
        public static object HandleCommand(JObject args) => PerformanceQueryService.Execute("perf_start_capture", args);
    }

    [McpForUnityTool("perf_stop_capture", Description = "Stop only a recording owned by Performance MCP and finalize.")]
    public static class PerfStopCaptureTool
    {
        public sealed class Parameters
        {
            [ToolParameter("Immutable capture ID returned by snapshot/start.", Required = true)]
            public string capture_id { get; set; }
        }
        public static object HandleCommand(JObject args) => PerformanceQueryService.Execute("perf_stop_capture", args);
    }

    [McpForUnityTool("perf_get_status", Description = "Poll capture/export state, progress and coverage.")]
    public static class PerfGetStatusTool
    {
        public sealed class Parameters
        {
            [ToolParameter("Immutable capture ID returned by snapshot/start.", Required = false)]
            public string capture_id { get; set; }
            [ToolParameter("Job id.", Required = false)]
            public string job_id { get; set; }
        }
        public static object HandleCommand(JObject args) => PerformanceQueryService.Execute("perf_get_status", args);
    }

    [McpForUnityTool("perf_get_summary", Description = "Read distributions, FPS evidence, coverage and bottleneck candidates.")]
    public static class PerfGetSummaryTool
    {
        public sealed class Parameters
        {
            [ToolParameter("Immutable capture ID returned by snapshot/start.", Required = true)]
            public string capture_id { get; set; }
        }
        public static object HandleCommand(JObject args) => PerformanceQueryService.Execute("perf_get_summary", args);
    }

    [McpForUnityTool("perf_get_frames", Description = "Page frame metadata, thread identities and Unity/Lua mapping.")]
    public static class PerfGetFramesTool
    {
        public sealed class Parameters
        {
            [ToolParameter("Immutable capture ID returned by snapshot/start.", Required = true)]
            public string capture_id { get; set; }
            [ToolParameter("Frames: frame_index/frame_ms/gc_bytes/main_thread_ms. Hotspots: self_ms/total_ms/calls/gc_bytes.", Required = false)]
            public string sort { get; set; }
            [ToolParameter("Opaque cursor for the identical capture/query; expires on reload.", Required = false)]
            public string cursor { get; set; }
            [ToolParameter("Default 50; range 1 to 200.", Required = false)]
            public int? page_size { get; set; }
        }
        public static object HandleCommand(JObject args) => PerformanceQueryService.Execute("perf_get_frames", args);
    }

    [McpForUnityTool("perf_get_hotspots", Description = "Page real Unity/Lua hotspots grouped by thread and complete call path.")]
    public static class PerfGetHotspotsTool
    {
        public sealed class Parameters
        {
            [ToolParameter("Immutable capture ID returned by snapshot/start.", Required = true)]
            public string capture_id { get; set; }
            [ToolParameter("Source.", Required = false)]
            public string source { get; set; }
            [ToolParameter("Frames: frame_index/frame_ms/gc_bytes/main_thread_ms. Hotspots: self_ms/total_ms/calls/gc_bytes.", Required = false)]
            public string sort { get; set; }
            [ToolParameter("Thread.", Required = false)]
            public string thread { get; set; }
            [ToolParameter("Opaque cursor for the identical capture/query; expires on reload.", Required = false)]
            public string cursor { get; set; }
            [ToolParameter("Default 50; range 1 to 200.", Required = false)]
            public int? page_size { get; set; }
        }
        public static object HandleCommand(JObject args) => PerformanceQueryService.Execute("perf_get_hotspots", args);
    }

    [McpForUnityTool("perf_get_cpu_hierarchy", Description = "Page direct children in a captured CPU hierarchy.")]
    public static class PerfGetCpuHierarchyTool
    {
        public sealed class Parameters
        {
            [ToolParameter("Immutable capture ID returned by snapshot/start.", Required = true)]
            public string capture_id { get; set; }
            [ToolParameter("Unity Profiler frame index, distinct from runtime frame.", Required = true)]
            public int frame_index { get; set; }
            [ToolParameter("Exact group/name#native-id from perf_get_frames.", Required = true)]
            public string thread_id { get; set; }
            [ToolParameter("Direct children of this node; omit for roots.", Required = false)]
            public int? parent_id { get; set; }
            [ToolParameter("Opaque cursor for the identical capture/query; expires on reload.", Required = false)]
            public string cursor { get; set; }
            [ToolParameter("Default 50; range 1 to 200.", Required = false)]
            public int? page_size { get; set; }
        }
        public static object HandleCommand(JObject args) => PerformanceQueryService.Execute("perf_get_cpu_hierarchy", args);
    }

    [McpForUnityTool("perf_get_cpu_timeline", Description = "Page CPU timeline samples, parent IDs and clock domain.")]
    public static class PerfGetCpuTimelineTool
    {
        public sealed class Parameters
        {
            [ToolParameter("Immutable capture ID returned by snapshot/start.", Required = true)]
            public string capture_id { get; set; }
            [ToolParameter("Unity Profiler frame index, distinct from runtime frame.", Required = true)]
            public int frame_index { get; set; }
            [ToolParameter("Exact group/name#native-id from perf_get_frames.", Required = true)]
            public string thread_id { get; set; }
            [ToolParameter("Start ms.", Required = false)]
            public double? start_ms { get; set; }
            [ToolParameter("End ms.", Required = false)]
            public double? end_ms { get; set; }
            [ToolParameter("Opaque cursor for the identical capture/query; expires on reload.", Required = false)]
            public string cursor { get; set; }
            [ToolParameter("Default 50; range 1 to 200.", Required = false)]
            public int? page_size { get; set; }
        }
        public static object HandleCommand(JObject args) => PerformanceQueryService.Execute("perf_get_cpu_timeline", args);
    }

    [McpForUnityTool("perf_get_lua_hierarchy", Description = "Page real provider Lua functions; unavailable sources return errors.")]
    public static class PerfGetLuaHierarchyTool
    {
        public sealed class Parameters
        {
            [ToolParameter("Immutable capture ID returned by snapshot/start.", Required = true)]
            public string capture_id { get; set; }
            [ToolParameter("Lua frame id.", Required = true)]
            public long lua_frame_id { get; set; }
            [ToolParameter("Vm id.", Required = false)]
            public string vm_id { get; set; }
            [ToolParameter("Direct children of this node; omit for roots.", Required = false)]
            public int? parent_id { get; set; }
            [ToolParameter("Opaque cursor for the identical capture/query; expires on reload.", Required = false)]
            public string cursor { get; set; }
            [ToolParameter("Default 50; range 1 to 200.", Required = false)]
            public int? page_size { get; set; }
        }
        public static object HandleCommand(JObject args) => PerformanceQueryService.Execute("perf_get_lua_hierarchy", args);
    }

    [McpForUnityTool("perf_compare_captures", Description = "Compare baseline/candidate distributions with comparability warnings.")]
    public static class PerfCompareCapturesTool
    {
        public sealed class Parameters
        {
            [ToolParameter("Baseline id.", Required = true)]
            public string baseline_id { get; set; }
            [ToolParameter("Candidate id.", Required = true)]
            public string candidate_id { get; set; }
        }
        public static object HandleCommand(JObject args) => PerformanceQueryService.Execute("perf_compare_captures", args);
    }

    [McpForUnityTool("perf_export_capture", Description = "Start a background JSON/raw export in the controlled local directory.")]
    public static class PerfExportCaptureTool
    {
        public sealed class Parameters
        {
            [ToolParameter("Immutable capture ID returned by snapshot/start.", Required = true)]
            public string capture_id { get; set; }
            [ToolParameter("Format.", Required = false)]
            public string format { get; set; }
        }
        public static object HandleCommand(JObject args) => PerformanceQueryService.Execute("perf_export_capture", args);
    }

    [McpForUnityTool("perf_cancel_job", Description = "Cancel an owned job and restore changed Profiler state.")]
    public static class PerfCancelJobTool
    {
        public sealed class Parameters
        {
            [ToolParameter("Job id.", Required = true)]
            public string job_id { get; set; }
        }
        public static object HandleCommand(JObject args) => PerformanceQueryService.Execute("perf_cancel_job", args);
    }

    [McpForUnityTool("perf_list_targets", Description = "List targets advertised by the Unity Profiler connection API.")]
    public static class PerfListTargetsTool
    {
        public sealed class Parameters
        {
            [ToolParameter("Opaque cursor for the identical capture/query; expires on reload.", Required = false)]
            public string cursor { get; set; }
            [ToolParameter("Default 50; range 1 to 200.", Required = false)]
            public int? page_size { get; set; }
        }
        public static object HandleCommand(JObject args) => PerformanceQueryService.Execute("perf_list_targets", args);
    }

    [McpForUnityTool("perf_connect_target", Description = "Explicitly change Profiler target; confirm=true required.")]
    public static class PerfConnectTargetTool
    {
        public sealed class Parameters
        {
            [ToolParameter("Target id.", Required = true)]
            public string target_id { get; set; }
            [ToolParameter("Confirm.", Required = true)]
            public bool confirm { get; set; }
        }
        public static object HandleCommand(JObject args) => PerformanceQueryService.Execute("perf_connect_target", args);
    }

    [McpForUnityTool("perf_import_raw", Description = "Import from Library/PerformanceMCP/Imports. REPLACES HISTORY; explicit confirmation required.")]
    public static class PerfImportRawTool
    {
        public sealed class Parameters
        {
            [ToolParameter("Relative raw path within Library/PerformanceMCP/Imports.", Required = true)]
            public string path { get; set; }
            [ToolParameter("Confirm replace history.", Required = true)]
            public bool confirm_replace_history { get; set; }
            [ToolParameter("Include lua.", Required = false)]
            public bool? include_lua { get; set; }
        }
        public static object HandleCommand(JObject args) => PerformanceQueryService.Execute("perf_import_raw", args);
    }

    [McpForUnityTool("perf_check_regression", Description = "Evaluate timing thresholds; uncertain comparisons are inconclusive.")]
    public static class PerfCheckRegressionTool
    {
        public sealed class Parameters
        {
            [ToolParameter("Baseline id.", Required = true)]
            public string baseline_id { get; set; }
            [ToolParameter("Candidate id.", Required = true)]
            public string candidate_id { get; set; }
            [ToolParameter("Max regression percent.", Required = false)]
            public double? max_regression_percent { get; set; }
            [ToolParameter("Min absolute ms.", Required = false)]
            public double? min_absolute_ms { get; set; }
        }
        public static object HandleCommand(JObject args) => PerformanceQueryService.Execute("perf_check_regression", args);
    }

    [McpForUnityTool("perf_get_wait_analysis", Description = "Inspect wait/boundary samples and shared Unity flow IDs without assuming causality.")]
    public static class PerfGetWaitAnalysisTool
    {
        public sealed class Parameters
        {
            [ToolParameter("Immutable capture ID returned by snapshot/start.", Required = true)]
            public string capture_id { get; set; }
            [ToolParameter("Unity Profiler frame index, distinct from runtime frame.", Required = true)]
            public int frame_index { get; set; }
            [ToolParameter("Opaque cursor for the identical capture/query; expires on reload.", Required = false)]
            public string cursor { get; set; }
            [ToolParameter("Default 50; range 1 to 200.", Required = false)]
            public int? page_size { get; set; }
        }
        public static object HandleCommand(JObject args) => PerformanceQueryService.Execute("perf_get_wait_analysis", args);
    }

}
