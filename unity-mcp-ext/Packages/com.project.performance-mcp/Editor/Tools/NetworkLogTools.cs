using MCPForUnity.Editor.Tools;
using Newtonsoft.Json.Linq;
using PerformanceMCP.Editor.NetworkLogs;

namespace PerformanceMCP.Editor.Tools
{
    [McpForUnityTool("netmsg_get_status", Description = "List existing Honor network-log sources, or poll a local query by query_id. Never starts recording or opens/connects a window. No log bodies returned.")]
    public static class NetMsgGetStatusTool
    {
        public sealed class Parameters
        {
            [ToolParameter("Optional query ID to inspect progress, confirmed matches and unknown counts.", Required = false)]
            public string query_id { get; set; }
        }
        public static object HandleCommand(JObject args) => NetLogQueryService.Execute("netmsg_get_status", args);
    }

    [McpForUnityTool("netmsg_query_logs", Description = "Execute filters locally against existing network logs. Binary payloads are decoded locally only when required. Default returns counts, NEVER log bodies. Returns query_id; poll status then call this tool with query_id to retrieve results.")]
    public static class NetMsgQueryLogsTool
    {
        public sealed class Parameters
        {
            [ToolParameter("Existing source ID from netmsg_get_status. Required for a new query.", Required = false)]
            public string source_id { get; set; }
            [ToolParameter("Retrieve a previously submitted query; only cursor/page_size may accompany this.", Required = false)]
            public string query_id { get; set; }
            [ToolParameter("Nested all/any/not, or {field,op,value,path?,scope?,case_sensitive?,quantifier?}. content triggers local binary decoding. See Network-Logs.md.", Required = false)]
            public object filter { get; set; }
            [ToolParameter("count (default), ids, or explicit bounded samples. No full bodies in any mode.", Required = false)]
            public string return_mode { get; set; }
            [ToolParameter("{field,order:asc|desc}; metadata fields only; default timestamp descending.", Required = false)]
            public object sort { get; set; }
            [ToolParameter("Selected metadata field names for samples. record_id always retained.", Required = false)]
            public string[] fields { get; set; }
            [ToolParameter("Default false. Requires samples; return bounded matching snippets only.", Required = false)]
            public bool? include_matches { get; set; }
            [ToolParameter("Default 3; range 1 to 10.", Required = false)]
            public int? max_matches_per_record { get; set; }
            [ToolParameter("Re-decode instead of reusing successful content caches. Default false.", Required = false)]
            public bool? refresh_parse { get; set; }
            [ToolParameter("Default 50 (samples 10); maximum 200 (samples 20).", Required = false)]
            public int? page_size { get; set; }
            [ToolParameter("Opaque nextCursor from the same completed query.", Required = false)]
            public string cursor { get; set; }
        }
        public static object HandleCommand(JObject args) => NetLogQueryService.Execute("netmsg_query_logs", args);
    }

    [McpForUnityTool("netmsg_get_log_stats", Description = "Filter, decode and aggregate network logs entirely inside Unity. Returns aggregate counts only, never raw log bodies. Counts messages and text occurrences separately; reports incomplete decoding. Submit then poll query_id.")]
    public static class NetMsgGetLogStatsTool
    {
        public sealed class Parameters
        {
            [ToolParameter("Existing source ID. Required for a new statistics query.", Required = false)]
            public string source_id { get; set; }
            [ToolParameter("Retrieve existing statistics; only cursor/page_size may accompany this.", Required = false)]
            public string query_id { get; set; }
            [ToolParameter("Same declarative filter as netmsg_query_logs.", Required = false)]
            public object filter { get; set; }
            [ToolParameter("Up to 4 metadata fields or scalar JSON paths, e.g. cmd or $.result.code.", Required = false)]
            public string[] group_by { get; set; }
            [ToolParameter("Optional UTC millisecond time bucket; 1 to 86400000.", Required = false)]
            public int? time_bucket_ms { get; set; }
            [ToolParameter("Up to 16 {text,name?,mode:contains|regex,scope?,path?,case_sensitive?}; each counts matching messages and non-overlapping occurrences.", Required = false)]
            public object[] text_counts { get; set; }
            [ToolParameter("message_count, payload_bytes. Byte counts are recorded payload sizes, not wire traffic.", Required = false)]
            public string[] metrics { get; set; }
            [ToolParameter("Up to 8 {name,op:sum|avg|min|max|count_distinct,field:content|metadata,path?}. Array paths aggregate selected values.", Required = false)]
            public object[] aggregations { get; set; }
            [ToolParameter("{field:message_count|payload_bytes|aggregation_name,order:asc|desc}.", Required = false)]
            public object sort { get; set; }
            [ToolParameter("Bypass successful parse caches for this query. Default false.", Required = false)]
            public bool? refresh_parse { get; set; }
            [ToolParameter("Default 50; range 1 to 200. Pagination never limits the scanned population.", Required = false)]
            public int? page_size { get; set; }
            [ToolParameter("Opaque nextCursor from the same statistics query.", Required = false)]
            public string cursor { get; set; }
        }
        public static object HandleCommand(JObject args) => NetLogQueryService.Execute("netmsg_get_log_stats", args);
    }

    [McpForUnityTool("netmsg_get_log_detail", Description = "Read details ONLY for 1 to 20 explicitly selected record_ids, in request order. Decodes locally. Per-record failures do not hide successful records. Full query results are never dumped.")]
    public static class NetMsgGetLogDetailTool
    {
        public sealed class Parameters
        {
            [ToolParameter("Existing source ID; use exactly one of source_id/query_id.", Required = false)]
            public string source_id { get; set; }
            [ToolParameter("Read the frozen source snapshot of an earlier query.", Required = false)]
            public string query_id { get; set; }
            [ToolParameter("1 to 20 unique integer record IDs; use a one-element array for one record.", Required = true)]
            public long[] record_ids { get; set; }
            [ToolParameter("Optional JSON paths selecting subtrees instead of the full decoded content.", Required = false)]
            public string[] json_paths { get; set; }
            [ToolParameter("Explicit opt-in for bounded raw Base64. Default false.", Required = false)]
            public bool? include_raw { get; set; }
            [ToolParameter("Raw byte offset, default 0.", Required = false)]
            public int? raw_offset { get; set; }
            [ToolParameter("Raw byte length, default 1024, maximum 8192 per record.", Required = false)]
            public int? raw_length { get; set; }
            [ToolParameter("Re-decode selected records. Default false.", Required = false)]
            public bool? refresh_parse { get; set; }
        }
        public static object HandleCommand(JObject args) => NetLogQueryService.Execute("netmsg_get_log_detail", args);
    }
}
