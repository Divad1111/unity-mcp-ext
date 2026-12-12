using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PerformanceMCP.Editor.NetworkLogs
{
    public sealed class NetLogStatistics
    {
        sealed class Term
        {
            public string Name;
            public NetLogCondition Condition;
        }
        sealed class Aggregate
        {
            public string Name, Op, Field;
            public NetLogPath Path;
        }
        sealed class Accumulator
        {
            public long Count, Missing, NonNumeric, Unknown;
            public decimal Sum, Min, Max;
            public readonly HashSet<string> Distinct = new HashSet<string>();
        }
        sealed class Bucket
        {
            public JObject Key;
            public long Count, Bytes;
            public long[] TermMessages, TermOccurrences, TermUnknown;
            public Accumulator[] Aggregates;
        }
        readonly List<string> groups = new List<string>();
        readonly List<NetLogPath> groupPaths = new List<NetLogPath>();
        readonly List<Term> terms = new List<Term>();
        readonly List<Aggregate> aggregates = new List<Aggregate>();
        readonly Dictionary<string, Bucket> buckets = new Dictionary<string, Bucket>();
        readonly HashSet<string> metrics;
        readonly int timeBucket;
        public long GroupUnknown { get; private set; }
        public long UnknownOperations { get; private set; }
        public int GroupCount => buckets.Count;
        public NetLogStatistics(JObject args)
        {
            metrics = new HashSet<string>(ReadStrings(NetLogArguments.Array(args, "metrics", 2), "metrics"));
            if (metrics.Count == 0) { metrics.Add("message_count"); metrics.Add("payload_bytes"); }
            if (metrics.Any(x => x != "message_count" && x != "payload_bytes"))
                throw new PerfException("INVALID_ARGUMENT", "metrics supports message_count and payload_bytes");
            timeBucket = new Args(args).Int("time_bucket_ms", 0, 0, 86400000);
            foreach (var name in ReadStrings(NetLogArguments.Array(args, "group_by", 4), "group_by"))
            {
                if (groups.Contains(name)) throw new PerfException("INVALID_ARGUMENT", "Duplicate group_by");
                if (!name.StartsWith("$", StringComparison.Ordinal) && !NetLogRecord.Fields.Contains(name))
                    throw new PerfException("INVALID_ARGUMENT", "group_by must be a metadata field or scalar JSON path");
                groups.Add(name);
                groupPaths.Add(name.StartsWith("$", StringComparison.Ordinal) ? new NetLogPath(name) : null);
            }
            foreach (var item in NetLogArguments.Array(args, "text_counts", 16))
            {
                if (!(item is JObject obj)) throw new PerfException("INVALID_ARGUMENT", "text_counts entries must be objects");
                NetLogArguments.Only(obj, "name", "text", "mode", "scope", "path", "case_sensitive");
                var a = new Args(obj);
                string text = a.String("text", required: true), name = a.String("name", text);
                if (name.Length > 128 || terms.Any(x => x.Name == name)) throw new PerfException("INVALID_ARGUMENT", "Text count names must be unique and at most 128 characters");
                var condition = new JObject {
                    ["field"] = "content", ["op"] = a.Choice("mode", "contains", "contains", "regex"), ["value"] = text,
                    ["case_sensitive"] = a.Bool("case_sensitive"), ["scope"] = a.Choice("scope", "values", "values", "keys", "json")
                };
                if (obj["path"] != null) condition["path"] = obj["path"].DeepClone();
                terms.Add(new Term { Name = name, Condition = new NetLogCondition(condition) });
            }
            foreach (var item in NetLogArguments.Array(args, "aggregations", 8))
            {
                if (!(item is JObject obj)) throw new PerfException("INVALID_ARGUMENT", "aggregations entries must be objects");
                NetLogArguments.Only(obj, "name", "op", "field", "path");
                var a = new Args(obj);
                string name = a.String("name", required: true), field = a.String("field", "content");
                if (name.Length > 64 || aggregates.Any(x => x.Name == name)) throw new PerfException("INVALID_ARGUMENT", "Aggregate names must be unique and at most 64 characters");
                if (field != "content" && !NetLogRecord.Fields.Contains(field)) throw new PerfException("INVALID_ARGUMENT", "Invalid aggregate field");
                if (field != "content" && obj["path"] != null) throw new PerfException("INVALID_ARGUMENT", "Aggregate path requires content");
                aggregates.Add(new Aggregate {
                    Name = name, Field = field, Op = a.Choice("op", "sum", "sum", "avg", "min", "max", "count_distinct"),
                    Path = field == "content" ? new NetLogPath(a.String("path", required: true)) : null
                });
            }
        }
        public static List<string> ReadStrings(JArray items, string name)
        {
            if (items.Any(x => x.Type != JTokenType.String)) throw new PerfException("INVALID_ARGUMENT", name + " entries must be strings");
            return items.Select(x => x.Value<string>()).ToList();
        }
        public void Add(NetLogEvaluation context)
        {
            var key = new JObject();
            for (int i = 0; i < groups.Count; i++)
            {
                if (groupPaths[i] == null) { key[groups[i]] = context.Record.Value(groups[i]); continue; }
                if (!context.Decoded.Complete) { GroupUnknown++; UnknownOperations++; context.Unknown(context.Decoded.Reason); return; }
                var selected = groupPaths[i].Select(context.Decoded.Content);
                if (selected.Count > 1 || (selected.Count == 1 && !(selected[0] is JValue)))
                { GroupUnknown++; UnknownOperations++; context.Unknown("GROUP_VALUE_NOT_SCALAR"); return; }
                key[groups[i]] = selected.Count == 0 ? new JObject { ["missing"] = true } : selected[0].DeepClone();
            }
            if (timeBucket > 0) key["time_bucket_start"] = context.Record.Timestamp - ((context.Record.Timestamp % timeBucket + timeBucket) % timeBucket);
            string identity = key.ToString(Formatting.None);
            if (!buckets.TryGetValue(identity, out var bucket))
            {
                if (buckets.Count >= 5000) throw new PerfException("LIMIT_EXCEEDED", "Statistics exceed 5000 groups; narrow filter or group_by.");
                bucket = new Bucket {
                    Key = key, TermMessages = new long[terms.Count], TermOccurrences = new long[terms.Count], TermUnknown = new long[terms.Count],
                    Aggregates = aggregates.Select(_ => new Accumulator()).ToArray()
                };
                buckets.Add(identity, bucket);
            }
            bucket.Count++;
            bucket.Bytes += context.Record.Raw?.Length ?? 0;
            for (int i = 0; i < terms.Count; i++)
            {
                long? count = terms[i].Condition.CountOccurrences(context);
                if (!count.HasValue) { bucket.TermUnknown[i]++; UnknownOperations++; continue; }
                if (count > 0) bucket.TermMessages[i]++;
                bucket.TermOccurrences[i] += count.Value;
            }
            for (int i = 0; i < aggregates.Count; i++)
            {
                var spec = aggregates[i];
                var acc = bucket.Aggregates[i];
                if (spec.Path != null && !context.Decoded.Complete)
                { acc.Unknown++; UnknownOperations++; context.Unknown(context.Decoded.Reason); continue; }
                var values = spec.Path == null ? new List<JToken> { context.Record.Value(spec.Field) } : spec.Path.Select(context.Decoded.Content);
                if (values.Count == 0) { acc.Missing++; continue; }
                foreach (var value in values)
                {
                    if (spec.Op == "count_distinct")
                    {
                        if (!(value is JValue)) { acc.NonNumeric++; continue; }
                        acc.Distinct.Add(value.Type + ":" + value.ToString(Formatting.None));
                        if (acc.Distinct.Count > 10000) throw new PerfException("LIMIT_EXCEEDED", "Distinct aggregation exceeds 10000 values");
                        acc.Count++;
                    }
                    else if (NetLogCondition.Number(value, out var number))
                    {
                        try { acc.Sum = checked(acc.Sum + number); }
                        catch (OverflowException) { acc.Unknown++; UnknownOperations++; context.Unknown("NUMERIC_OVERFLOW"); continue; }
                        if (acc.Count == 0) acc.Min = acc.Max = number;
                        else { acc.Min = Math.Min(acc.Min, number); acc.Max = Math.Max(acc.Max, number); }
                        acc.Count++;
                    }
                    else acc.NonNumeric++;
                }
            }
        }
        public List<JObject> Rows(string sortField, bool ascending)
        {
            if (sortField != "message_count" && sortField != "payload_bytes" && !aggregates.Any(x => x.Name == sortField))
                throw new PerfException("INVALID_ARGUMENT", "Statistics sort must be message_count, payload_bytes or an aggregation name");
            if (sortField == "payload_bytes" && !metrics.Contains("payload_bytes"))
                throw new PerfException("INVALID_ARGUMENT", "Sorting by payload_bytes requires that metric");
            var rows = buckets.Values.Select(bucket =>
            {
                var row = new JObject { ["group"] = bucket.Key.DeepClone() };
                // 即使只请求其他指标，每个分组仍返回消息数量。
                row["message_count"] = bucket.Count;
                if (metrics.Contains("payload_bytes")) row["payload_bytes"] = bucket.Bytes;
                var texts = new JArray();
                for (int i = 0; i < terms.Count; i++)
                    texts.Add(new JObject {
                        ["name"] = terms[i].Name, ["matched_message_count"] = bucket.TermMessages[i],
                        ["occurrence_count"] = bucket.TermOccurrences[i], ["unknown_count"] = bucket.TermUnknown[i],
                        ["result_exact"] = bucket.TermUnknown[i] == 0
                    });
                if (texts.Count > 0) row["text_counts"] = texts;
                var results = new JObject();
                for (int i = 0; i < aggregates.Count; i++)
                {
                    var spec = aggregates[i]; var acc = bucket.Aggregates[i];
                    JToken value = spec.Op == "count_distinct" ? new JValue(acc.Distinct.Count) :
                        acc.Count == 0 ? JValue.CreateNull() : new JValue(spec.Op == "sum" ? acc.Sum :
                        spec.Op == "avg" ? acc.Sum / acc.Count : spec.Op == "min" ? acc.Min : acc.Max);
                    results[spec.Name] = new JObject {
                        ["value"] = value, ["value_count"] = acc.Count, ["missing_message_count"] = acc.Missing,
                        ["skipped_value_count"] = acc.NonNumeric, ["unknown_count"] = acc.Unknown,
                        ["result_exact"] = acc.Unknown == 0
                    };
                }
                if (results.Count > 0) row["aggregations"] = results;
                return row;
            }).ToList();
            Func<JObject, decimal> order = row => NetLogCondition.Number(row[sortField] ?? row["aggregations"]?[sortField]?["value"], out var n) ? n : decimal.MinValue;
            return (ascending ? rows.OrderBy(order) : rows.OrderByDescending(order)).ThenBy(x => x["group"].ToString(Formatting.None), StringComparer.Ordinal).ToList();
        }
    }
}
