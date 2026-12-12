using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PerformanceMCP.Editor.NetworkLogs
{
    public sealed class NetLogQueryEngine
    {
        public const int MaxRecords = 50000, ResponseBytes = 64 * 1024;
        public const long MaxSnapshotBytes = 64L * 1024 * 1024;
        sealed class Job
        {
            public string Id, Kind, Version, State = "running", Error, ReturnMode, SortField;
            public bool Ascending, Refresh, IncludeMatches;
            public int Offset, MaxHits;
            public int CandidateCount;
            public long ReservedBytes;
            public long Matched, Unknown;
            public NetLogSnapshot Snapshot;
            public NetLogSnapshotBuilder Builder;
            public NetLogFilter Filter;
            public NetLogStatistics Statistics;
            public readonly List<int> Matches = new List<int>();
            public readonly Dictionary<string, long> Reasons = new Dictionary<string, long>();
            public List<JObject> Rows;
            public List<string> Fields;
            public DateTime Created = DateTime.UtcNow, LastAccess = DateTime.UtcNow;
        }
        readonly INetLogSource source;
        readonly NetLogDecoder decoder;
        readonly Dictionary<string, Job> jobs = new Dictionary<string, Job>();
        public NetLogQueryEngine(INetLogSource source) { this.source = source; decoder = new NetLogDecoder(source); }
        public bool HasPendingWork
        {
            get
            {
                foreach (var job in jobs.Values) if (job.State == "running") return true;
                return false;
            }
        }
        static void Fail(Job job, string code)
        {
            job.State = "failed"; job.Error = code;
            job.Builder = null;
        }
        public void EnvironmentChanged()
        {
            decoder.Clear();
            foreach (var job in jobs.Values.Where(x => x.State == "running"))
                Fail(job, "PARSER_CONTEXT_CHANGED");
        }
        public JObject Execute(string tool, JObject input)
        {
            try
            {
                Expire();
                var args = input ?? new JObject();
                JObject result;
                switch (tool)
                {
                    case "netmsg_get_status": result = Status(args); break;
                    case "netmsg_query_logs": result = Query("query", args); break;
                    case "netmsg_get_log_stats": result = Query("stats", args); break;
                    case "netmsg_get_log_detail": result = Detail(args); break;
                    default: throw new PerfException("INVALID_ARGUMENT", "Unknown network log tool");
                }
                if (Bytes(result) > ResponseBytes) return PerfJson.Error("LIMIT_EXCEEDED", "Response exceeds 64 KiB; reduce page_size or requested detail fields.");
                return result;
            }
            catch (PerfException e) { return PerfJson.Error(e.Code, e.Message); }
            catch (Exception e) { return PerfJson.Error("INTERNAL_ERROR", e.GetType().Name); }
        }
        public void Pump(int maxRecords = 32, double budgetMilliseconds = 5)
        {
            // 空闲直接返回；正常调度由服务按需订阅，此处也不创建计时器或 LINQ 临时对象。
            if (!HasPendingWork) return;
            long started = Stopwatch.GetTimestamp();
            double budgetTicks = budgetMilliseconds * Stopwatch.Frequency / 1000;
            int consumed = 0;
            foreach (var job in jobs.Values)
            {
                if (job.State != "running") continue;
                try
                {
                    if (job.Version != source.ContextVersion) { Fail(job, "PARSER_CONTEXT_CHANGED"); continue; }
                    if ((DateTime.UtcNow - job.Created).TotalSeconds > 120) { Fail(job, "QUERY_TIME_LIMIT"); continue; }
                    while (job.Builder != null && !job.Builder.Complete && consumed < maxRecords &&
                        Stopwatch.GetTimestamp() - started < budgetTicks)
                    {
                        job.Builder.Step(); consumed++;
                    }
                    if (job.Builder != null)
                    {
                        if (!job.Builder.Complete) break;
                        // 释放来源引用，仅保留已经复制完毕的快照和请求元数据索引。
                        job.Builder = null;
                    }
                    while (job.Offset < job.Snapshot.Records.Count && consumed < maxRecords &&
                        Stopwatch.GetTimestamp() - started < budgetTicks)
                    {
                        var record = job.Snapshot.Records[job.Offset];
                        var context = Evaluate(job, record);
                        var outcome = job.Filter.Evaluate(context, null, 0);
                        if (outcome == NetLogTruth.True)
                        {
                            job.Matched++;
                            if (job.Kind == "stats")
                            {
                                long before = job.Statistics.UnknownOperations;
                                job.Statistics.Add(context);
                                if (job.Statistics.UnknownOperations > before) AddReasons(job, context);
                            }
                            else if (job.ReturnMode != "count") job.Matches.Add(job.Offset);
                        }
                        else if (outcome == NetLogTruth.Unknown) { job.Unknown++; AddReasons(job, context); }
                        job.Offset++; consumed++;
                    }
                    if (job.Offset == job.Snapshot.Records.Count)
                    {
                        if (job.Kind == "stats") job.Rows = job.Statistics.Rows(job.SortField, job.Ascending);
                        else
                        {
                            job.Matches.Sort((left, right) => Compare(job.Snapshot.Records[left], job.Snapshot.Records[right], job.SortField, job.Ascending));
                        }
                        job.State = "completed";
                    }
                }
                catch (PerfException e) { Fail(job, e.Code); }
                catch (Exception e) { Fail(job, "QUERY_FAILED:" + e.GetType().Name); }
                if (consumed >= maxRecords || Stopwatch.GetTimestamp() - started >= budgetTicks) break;
            }
        }
        NetLogEvaluation Evaluate(Job job, NetLogRecord record) =>
            new NetLogEvaluation(record, () => decoder.Decode(job.Snapshot, record, job.Refresh));
        static void AddReasons(Job job, NetLogEvaluation context)
        {
            foreach (var reason in context.Reasons)
            { job.Reasons.TryGetValue(reason, out var count); job.Reasons[reason] = count + 1; }
        }
        static int Compare(NetLogRecord a, NetLogRecord b, string field, bool ascending)
        {
            var av = a.Value(field); var bv = b.Value(field);
            int cmp = NetLogCondition.Number(av, out var an) && NetLogCondition.Number(bv, out var bn) ? an.CompareTo(bn) :
                string.Compare(NetLogCondition.Text(av), NetLogCondition.Text(bv), StringComparison.Ordinal);
            if (cmp == 0) cmp = a.Id.CompareTo(b.Id);
            return ascending ? cmp : -cmp;
        }
        JObject Status(JObject args)
        {
            NetLogArguments.Only(args, "query_id");
            var id = new Args(args).String("query_id");
            if (id != null) return PerfJson.Success(Summary(GetJob(id)));
            return PerfJson.Success(new {
                sources = source.ListSources(),
                limits = new { max_snapshot_records = MaxRecords, max_snapshot_bytes = MaxSnapshotBytes,
                    max_retained_queries = 8, query_ttl_seconds = 600, response_bytes = ResponseBytes,
                    default_page_size = 50, max_page_size = 200, max_detail_records = 20 },
                defaults = new { return_mode = "count", include_matches = false, include_raw = false },
                active_queries = jobs.Values.Select(x => new { query_id = x.Id, state = x.State, kind = x.Kind }).ToArray()
            });
        }
        JObject Query(string kind, JObject args)
        {
            var a = new Args(args);
            string id = a.String("query_id");
            Job job;
            if (id != null)
            {
                NetLogArguments.Only(args, "query_id", "cursor", "page_size");
                job = GetJob(id);
                if (job.Kind != kind) throw new PerfException("INVALID_ARGUMENT", "query_id belongs to a different tool");
            }
            else
            {
                if (kind == "query")
                    NetLogArguments.Only(args, "source_id", "filter", "return_mode", "sort", "page_size", "fields", "include_matches", "max_matches_per_record", "refresh_parse");
                else
                    NetLogArguments.Only(args, "source_id", "filter", "group_by", "time_bucket_ms", "text_counts", "metrics", "aggregations", "sort", "page_size", "refresh_parse");
                string sourceId = a.String("source_id", required: true);
                var filter = NetLogFilter.Compile(args["filter"]);
                var mode = kind == "query" ? a.Choice("return_mode", "count", "count", "ids", "samples") : "stats";
                var fields = NetLogStatistics.ReadStrings(NetLogArguments.Array(args, "fields", 9), "fields");
                if (fields.Any(x => !NetLogRecord.Fields.Contains(x))) throw new PerfException("INVALID_ARGUMENT", "fields may contain metadata fields only; use get_log_detail for content");
                bool matches = a.Bool("include_matches");
                if (matches && mode != "samples") throw new PerfException("INVALID_ARGUMENT", "include_matches requires return_mode=samples");
                int maxHits = a.Int("max_matches_per_record", 3, 1, 10);
                a.Int("page_size", mode == "samples" ? 10 : 50, 1, mode == "samples" ? 20 : 200);
                var stats = kind == "stats" ? new NetLogStatistics(args) : null;
                string sort = kind == "stats" ? "message_count" : "timestamp";
                bool ascending = false;
                if (args["sort"] != null)
                {
                    if (!(args["sort"] is JObject obj)) throw new PerfException("INVALID_ARGUMENT", "sort must be {field,order}");
                    NetLogArguments.Only(obj, "field", "order");
                    var sa = new Args(obj); sort = sa.String("field", sort);
                    ascending = sa.Choice("order", "desc", "asc", "desc") == "asc";
                }
                if (kind == "query" && !NetLogRecord.Fields.Contains(sort)) throw new PerfException("INVALID_ARGUMENT", "Invalid query sort field");
                if (stats != null) stats.Rows(sort, ascending); // 创建快照前先验证统计排序参数。
                MakeRoom();
                var capture = source.Capture(sourceId, MaxRecords, MaxSnapshotBytes);
                if (capture.Count > MaxRecords || capture.Bytes > MaxSnapshotBytes ||
                    jobs.Values.Sum(x => x.ReservedBytes) + capture.Bytes > 128L * 1024 * 1024)
                    throw new PerfException("LIMIT_EXCEEDED", "Query snapshot storage limit reached");
                var builder = new NetLogSnapshotBuilder(capture);
                job = new Job {
                    Id = "netq_" + Guid.NewGuid().ToString("N"), Kind = kind, Snapshot = builder.Snapshot, Builder = builder,
                    CandidateCount = capture.Count, ReservedBytes = capture.Bytes, Filter = filter,
                    Version = source.ContextVersion, ReturnMode = mode, Statistics = stats, Fields = fields,
                    Refresh = a.Bool("refresh_parse"), IncludeMatches = matches, MaxHits = maxHits, SortField = sort, Ascending = ascending
                };
                jobs.Add(job.Id, job);
                // 提交时只固定来源成员；字节复制和解码均由更新回调分批处理。
            }
            return Result(job, args);
        }
        static JObject Summary(Job job) => new JObject {
            ["query_id"] = job.Id, ["source_id"] = job.Snapshot.SourceId, ["state"] = job.State,
            ["phase"] = job.State != "running" ? job.State : job.Builder != null ? "copying" : "scanning",
            ["candidate_count"] = job.CandidateCount, ["scanned_count"] = job.Offset,
            ["copied_record_count"] = job.Snapshot.Records.Count,
            ["copied_payload_bytes"] = job.Builder != null ? job.Builder.CopiedBytes :
                job.Snapshot.Bytes - (long)job.Snapshot.Records.Count * 256,
            ["matched_message_count"] = job.Matched, ["unknown_count"] = job.Unknown,
            ["scan_complete"] = job.State == "completed",
            ["result_exact"] = job.State == "completed" && job.Unknown == 0 && (job.Statistics?.UnknownOperations ?? 0) == 0,
            ["statistics_unknown_operations"] = job.Statistics?.UnknownOperations ?? 0,
            ["ungrouped_message_count"] = job.Statistics?.GroupUnknown ?? 0,
            ["reasons"] = new JArray(job.Reasons.Select(x => new JObject { ["code"] = x.Key, ["count"] = x.Value })),
            ["error_code"] = job.Error
        };
        JObject Result(Job job, JObject args)
        {
            var data = Summary(job);
            if (job.State != "completed" || job.ReturnMode == "count") return PerfJson.Success(data);
            int size = new Args(args).Int("page_size", job.ReturnMode == "samples" ? 10 : 50, 1, job.ReturnMode == "samples" ? 20 : 200);
            int offset = Pagination.Offset(new Args(args).String("cursor"), job.Id, job.Kind);
            int count = job.Kind == "stats" ? job.Rows.Count : job.Matches.Count;
            if (offset > count) throw new PerfException("INVALID_ARGUMENT", "Cursor exceeds results");
            var rows = new JArray();
            int next = offset;
            while (next < count && rows.Count < size)
            {
                JObject row;
                if (job.Kind == "stats") row = (JObject)job.Rows[next].DeepClone();
                else
                {
                    var record = job.Snapshot.Records[job.Matches[next]];
                    row = job.ReturnMode == "ids" ? new JObject { ["record_id"] = record.Id } : record.Metadata();
                    if (job.Fields.Count > 0 && job.ReturnMode == "samples")
                        foreach (var property in row.Properties().Where(x => x.Name != "record_id" && !job.Fields.Contains(x.Name)).ToList()) property.Remove();
                    if (job.IncludeMatches)
                    {
                        var hits = new JArray();
                        // 即使解析环境已变化，也保留扫描完成时确定的命中记录集合。
                        if (job.Version != source.ContextVersion) row["match_status"] = "parser_context_changed";
                        else
                        {
                            var context = Evaluate(job, record);
                            var outcome = job.Filter.Evaluate(context, hits, job.MaxHits + 1);
                            row["match_status"] = outcome == NetLogTruth.True ? "available" : "unavailable";
                            row["matches"] = new JArray(hits.Take(job.MaxHits));
                            row["matches_truncated"] = hits.Count > job.MaxHits;
                        }
                    }
                }
                if (Bytes(row) > 48 * 1024) throw new PerfException("LIMIT_EXCEEDED", "One group exceeds response budget; request fewer statistics");
                if (Bytes(rows) + Bytes(row) > 48 * 1024 && rows.Count > 0) break;
                rows.Add(row); next++;
            }
            data[job.Kind == "stats" ? "groups" : "items"] = rows;
            data["returned"] = rows.Count;
            data["total_results"] = count;
            return PerfJson.Success(data, cursor: next < count ? Pagination.Encode(job.Id, job.Kind, next) : null);
        }
        JObject Detail(JObject args)
        {
            NetLogArguments.Only(args, "source_id", "query_id", "record_ids", "json_paths", "include_raw", "raw_offset", "raw_length", "refresh_parse");
            var a = new Args(args);
            var ids = NetLogArguments.Array(args, "record_ids", 20, true);
            if (ids.Any(x => x.Type != JTokenType.Integer) || ids.Select(x => x.ToString()).Distinct().Count() != ids.Count)
                throw new PerfException("INVALID_ARGUMENT", "record_ids must contain unique integers");
            var paths = NetLogStatistics.ReadStrings(NetLogArguments.Array(args, "json_paths", 16), "json_paths");
            var selectors = paths.Select(x => new NetLogPath(x)).ToList();
            bool raw = a.Bool("include_raw"), refresh = a.Bool("refresh_parse");
            int rawOffset = a.Int("raw_offset", 0, 0), rawLength = a.Int("raw_length", 1024, 1, 8192);
            string queryId = a.String("query_id"), sourceId = a.String("source_id");
            if ((queryId == null) == (sourceId == null))
                throw new PerfException("INVALID_ARGUMENT", "Provide exactly one of source_id or query_id");
            var selectedIds = new HashSet<long>(ids.Select(x => x.Value<long>()));
            NetLogSnapshot snapshot;
            if (queryId != null)
            {
                var job = GetJob(queryId);
                if (job.State == "failed") throw new PerfException("QUERY_FAILED", "Cannot read details from a failed query; select the source again");
                snapshot = job.Builder != null ? job.Builder.Source.CopyDetails(selectedIds, MaxSnapshotBytes) : job.Snapshot;
            }
            else
                snapshot = source.Capture(sourceId, MaxRecords, long.MaxValue).CopyDetails(selectedIds, MaxSnapshotBytes);
            var rows = new JArray();
            int budget = 48 * 1024;
            foreach (var idToken in ids)
            {
                long id = idToken.Value<long>();
                var found = snapshot.Records.Where(x => x.Id == id).Take(2).ToList();
                var row = new JObject { ["record_id"] = id };
                if (found.Count != 1)
                    row["error_code"] = found.Count == 0 ? "RECORD_NOT_FOUND" : "AMBIGUOUS_RECORD_ID";
                else
                {
                    var record = found[0];
                    var decoded = decoder.Decode(snapshot, record, refresh);
                    row = record.Metadata();
                    row["parse_status"] = decoded.Status; row["parse_reason"] = decoded.Reason; row["content_kind"] = decoded.Kind;
                    if (paths.Count == 0) row["content"] = decoded.Content?.DeepClone();
                    else
                    {
                        var selected = new JObject();
                        try
                        {
                            for (int i = 0; i < paths.Count; i++)
                                selected[paths[i]] = decoded.Content == null ? new JArray() : new JArray(selectors[i].Select(decoded.Content).Select(x => x.DeepClone()));
                        }
                        catch (PerfException e) { selected.RemoveAll(); row["error_code"] = e.Code; }
                        row["content"] = selected;
                    }
                    if (raw)
                    {
                        int count = Math.Min(rawLength, Math.Max(0, record.Raw.Length - rawOffset));
                        row["raw_base64"] = count == 0 ? "" : Convert.ToBase64String(record.Raw, rawOffset, count);
                        row["raw_offset"] = rawOffset; row["raw_returned_bytes"] = count;
                        row["raw_has_more"] = (long)rawOffset + count < record.Raw.Length;
                    }
                    if (Bytes(row) > budget)
                    {
                        row.Remove("content"); row.Remove("raw_base64");
                        if (raw) { row["raw_returned_bytes"] = 0; row["raw_omitted"] = true; }
                        row["content_omitted"] = true;
                        row["error_code"] = "DETAIL_RESPONSE_BUDGET";
                        row["guidance"] = "Request fewer IDs or select json_paths; raw bytes support offset/length.";
                    }
                }
                budget -= Bytes(row);
                rows.Add(row);
            }
            return PerfJson.Success(new JObject { ["source_id"] = snapshot.SourceId, ["items"] = rows });
        }
        Job GetJob(string id)
        {
            if (!jobs.TryGetValue(id, out var job)) throw new PerfException("QUERY_NOT_FOUND", "Query expired or belongs to another Editor session");
            job.LastAccess = DateTime.UtcNow;
            return job;
        }
        void Expire()
        {
            foreach (var job in jobs.Values.Where(x => (DateTime.UtcNow - x.LastAccess).TotalMinutes > 10).ToArray()) jobs.Remove(job.Id);
        }
        void MakeRoom()
        {
            if (jobs.Count < 8) return;
            var old = jobs.Values.Where(x => x.State != "running").OrderBy(x => x.LastAccess).FirstOrDefault();
            if (old == null) throw new PerfException("QUERY_BUSY", "Eight queries are already running");
            jobs.Remove(old.Id);
        }
        static int Bytes(JToken token) => Encoding.UTF8.GetByteCount(token.ToString(Formatting.None));
    }
}
