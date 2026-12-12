using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PerformanceMCP.Editor.NetworkLogs
{
    // JSON 路径仅支持属性、数组下标和 [*]，以限制查询复杂度。
    // 不支持脚本、递归下降、JSONPath 条件表达式或反射。
    public sealed class NetLogPath
    {
        readonly List<object> parts = new List<object>();
        public NetLogPath(string path)
        {
            if (string.IsNullOrEmpty(path) || path[0] != '$' || path.Length > 256)
                throw new PerfException("INVALID_ARGUMENT", "path must start with $ and be at most 256 characters");
            int pos = 1;
            while (pos < path.Length)
            {
                if (parts.Count >= 32) throw new PerfException("INVALID_ARGUMENT", "Path is too deep");
                if (path[pos] == '.')
                {
                    int start = ++pos;
                    while (pos < path.Length && (char.IsLetterOrDigit(path[pos]) || path[pos] == '_' || path[pos] == '-')) pos++;
                    if (pos == start) throw new PerfException("INVALID_ARGUMENT", "Invalid property path");
                    parts.Add(path.Substring(start, pos - start));
                }
                else if (path[pos] == '[')
                {
                    pos++;
                    if (pos >= path.Length) throw new PerfException("INVALID_ARGUMENT", "Unclosed path");
                    if (path[pos] == '\'' || path[pos] == '"')
                    {
                        char quote = path[pos++];
                        int start = pos;
                        while (pos < path.Length && path[pos] != quote)
                        {
                            if (path[pos] == '\\') throw new PerfException("INVALID_ARGUMENT", "Escapes are not supported in property paths");
                            pos++;
                        }
                        if (pos >= path.Length) throw new PerfException("INVALID_ARGUMENT", "Unclosed property path");
                        parts.Add(path.Substring(start, pos++ - start));
                    }
                    else if (path[pos] == '*') { parts.Add(null); pos++; }
                    else
                    {
                        int start = pos;
                        while (pos < path.Length && char.IsDigit(path[pos])) pos++;
                        if (!int.TryParse(path.Substring(start, pos - start), out int index))
                            throw new PerfException("INVALID_ARGUMENT", "Invalid array index");
                        parts.Add(index);
                    }
                    if (pos >= path.Length || path[pos++] != ']') throw new PerfException("INVALID_ARGUMENT", "Unclosed array path");
                }
                else throw new PerfException("INVALID_ARGUMENT", "Unsupported path syntax");
            }
        }
        public List<JToken> Select(JToken root)
        {
            var nodes = root == null ? new List<JToken>() : new List<JToken> { root };
            foreach (var part in parts)
            {
                var next = new List<JToken>();
                foreach (var node in nodes)
                {
                    if (part == null && node is JArray array) next.AddRange(array);
                    else if (part is int index && node is JArray list && index < list.Count) next.Add(list[index]);
                    else if (part is string key && node is JObject obj && obj.TryGetValue(key, StringComparison.Ordinal, out var value)) next.Add(value);
                    if (next.Count > 10000) throw new PerfException("CONTENT_LIMIT", "Path expanded to more than 10000 values");
                }
                nodes = next;
            }
            return nodes;
        }
    }

    public abstract class NetLogFilter
    {
        public abstract bool NeedsContent { get; }
        public abstract NetLogTruth Evaluate(NetLogEvaluation context, JArray hits, int maxHits);
        public static NetLogFilter Compile(JToken json)
        {
            int count = 0;
            return Compile(json, 0, ref count);
        }
        static NetLogFilter Compile(JToken json, int depth, ref int count)
        {
            if (++count > 64 || depth > 8) throw new PerfException("INVALID_ARGUMENT", "Filter exceeds 64 nodes or 8 levels");
            if (json == null || json.Type == JTokenType.Null) return new Group(true, new List<NetLogFilter>());
            if (!(json is JObject obj)) throw new PerfException("INVALID_ARGUMENT", "filter must be an object");
            foreach (var op in new[] { "all", "any", "not" })
            {
                if (obj[op] == null) continue;
                if (obj.Count != 1) throw new PerfException("INVALID_ARGUMENT", "A Boolean node must contain exactly one operator");
                if (op == "not") return new Negation(Compile(obj[op], depth + 1, ref count));
                if (!(obj[op] is JArray array) || array.Count == 0)
                    throw new PerfException("INVALID_ARGUMENT", op + " requires a non-empty array");
                var children = new List<NetLogFilter>();
                foreach (var child in array) children.Add(Compile(child, depth + 1, ref count));
                return new Group(op == "all", children.OrderBy(x => x.NeedsContent).ToList());
            }
            return new NetLogCondition(obj);
        }
        sealed class Group : NetLogFilter
        {
            readonly bool all;
            readonly List<NetLogFilter> children;
            public Group(bool all, List<NetLogFilter> children) { this.all = all; this.children = children; }
            public override bool NeedsContent => children.Any(x => x.NeedsContent);
            public override NetLogTruth Evaluate(NetLogEvaluation context, JArray hits, int maxHits)
            {
                bool unknown = false;
                foreach (var child in children)
                {
                    var value = child.Evaluate(context, hits, maxHits);
                    if (all && value == NetLogTruth.False) return NetLogTruth.False;
                    if (!all && value == NetLogTruth.True) return NetLogTruth.True;
                    unknown |= value == NetLogTruth.Unknown;
                }
                return unknown ? NetLogTruth.Unknown : all ? NetLogTruth.True : NetLogTruth.False;
            }
        }
        sealed class Negation : NetLogFilter
        {
            readonly NetLogFilter child;
            public Negation(NetLogFilter child) { this.child = child; }
            public override bool NeedsContent => child.NeedsContent;
            public override NetLogTruth Evaluate(NetLogEvaluation context, JArray hits, int maxHits)
            {
                var result = child.Evaluate(context, null, 0);
                return result == NetLogTruth.Unknown ? result : result == NetLogTruth.True ? NetLogTruth.False : NetLogTruth.True;
            }
        }
    }

    public sealed class NetLogCondition : NetLogFilter
    {
        readonly string field, op, scope, quantifier;
        readonly JToken expected;
        readonly NetLogPath path;
        readonly StringComparison comparison;
        readonly Regex regex;
        public override bool NeedsContent => field == "content";
        public NetLogCondition(JObject json)
        {
            NetLogArguments.Only(json, "field", "path", "op", "value", "scope", "case_sensitive", "quantifier");
            var args = new Args(json);
            field = args.String("field", required: true);
            if (field != "content" && !NetLogRecord.Fields.Contains(field))
                throw new PerfException("INVALID_ARGUMENT", "Unknown filter field: " + field);
            op = args.Choice("op", "eq", "eq", "ne", "in", "contains", "starts_with", "ends_with", "regex", "gt", "gte", "lt", "lte", "exists", "is_null");
            scope = args.Choice("scope", "values", "values", "keys", "json");
            quantifier = args.Choice("quantifier", "any", "any", "all");
            if (field != "content" && (json["path"] != null || json["scope"] != null))
                throw new PerfException("INVALID_ARGUMENT", "path/scope require field=content");
            if (json["path"] != null) path = new NetLogPath(args.String("path", required: true));
            comparison = args.Bool("case_sensitive", false) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            expected = json["value"];
            if (op == "exists" || op == "is_null")
            {
                if (expected != null && expected.Type != JTokenType.Boolean)
                    throw new PerfException("INVALID_ARGUMENT", op + " value must be Boolean");
            }
            else if (op == "in")
            {
                if (!(expected is JArray values) || values.Count == 0 || values.Count > 100 || values.Any(x => !(x is JValue)))
                    throw new PerfException("INVALID_ARGUMENT", "in requires 1 to 100 scalar values");
            }
            else if (!(expected is JValue)) throw new PerfException("INVALID_ARGUMENT", "value must be a scalar");
            if (IsText)
            {
                if (expected?.Type != JTokenType.String || string.IsNullOrEmpty(expected.Value<string>()) || expected.Value<string>().Length > 1024)
                    throw new PerfException("INVALID_ARGUMENT", "Text patterns must contain 1 to 1024 characters");
                if (op == "regex")
                {
                    try { regex = new Regex(expected.Value<string>(), RegexOptions.CultureInvariant |
                        (comparison == StringComparison.OrdinalIgnoreCase ? RegexOptions.IgnoreCase : RegexOptions.None), TimeSpan.FromMilliseconds(20)); }
                    catch (ArgumentException) { throw new PerfException("INVALID_ARGUMENT", "Invalid regular expression"); }
                }
            }
            if (new[] { "gt", "gte", "lt", "lte" }.Contains(op) && !Number(expected, out _))
                throw new PerfException("INVALID_ARGUMENT", "Numeric comparisons require a numeric value");
        }
        bool IsText => op == "contains" || op == "starts_with" || op == "ends_with" || op == "regex";
        public override NetLogTruth Evaluate(NetLogEvaluation context, JArray hits, int maxHits)
        {
            try
            {
                var nodes = Select(context);
                if (nodes == null) return NetLogTruth.Unknown;
                if (op == "exists") return Bool((nodes.Count > 0) == (expected?.Value<bool>() ?? true));
                if (nodes.Count == 0) return NetLogTruth.False; // 缺失字段不满足 ne 或 is_null 条件。
                var values = IsText ? TextValues(nodes, scope) : nodes;
                bool any = false;
                foreach (var token in values)
                {
                    bool match = Matches(token, out int offset, out int length);
                    any |= match;
                    if (match && hits != null && hits.Count < maxHits)
                    {
                        string text = Text(token);
                        int start = Math.Max(0, offset - 50);
                        hits.Add(new JObject {
                            ["field"] = field, ["path"] = NeedsContent ? Location(token) : field,
                            ["snippet"] = text.Substring(Math.Min(start, text.Length), Math.Min(180, Math.Max(0, text.Length - start))),
                            ["match_offset"] = offset, ["match_length"] = length
                        });
                    }
                    if (!match && quantifier == "all") return NetLogTruth.False;
                }
                return Bool(any);
            }
            catch (RegexMatchTimeoutException) { context.Unknown("REGEX_TIMEOUT"); return NetLogTruth.Unknown; }
            catch (PerfException e) when (e.Code == "CONTENT_LIMIT") { context.Unknown(e.Code); return NetLogTruth.Unknown; }
        }
        List<JToken> Select(NetLogEvaluation context)
        {
            if (!NeedsContent) return new List<JToken> { context.Record.Value(field) };
            var decoded = context.Decoded;
            if (!decoded.Complete) { context.Unknown(decoded.Reason); return null; }
            return path == null ? new List<JToken> { decoded.Content ?? JValue.CreateNull() } : path.Select(decoded.Content);
        }
        public long? CountOccurrences(NetLogEvaluation context)
        {
            var nodes = Select(context);
            if (nodes == null) return null;
            long total = 0;
            try
            {
                foreach (var token in TextValues(nodes, scope))
                {
                    var text = Text(token);
                    if (regex != null)
                    {
                        for (var match = regex.Match(text); match.Success; match = match.NextMatch())
                        {
                            if (++total > 100000) throw new PerfException("CONTENT_LIMIT", "Too many text occurrences");
                        }
                    }
                    else
                    {
                        var value = expected.Value<string>();
                        int pos = 0, hit;
                        while (pos <= text.Length - value.Length && (hit = text.IndexOf(value, pos, comparison)) >= 0)
                        {
                            total++;
                            pos = hit + value.Length;
                        }
                    }
                }
                return total;
            }
            catch (RegexMatchTimeoutException) { context.Unknown("REGEX_TIMEOUT"); return null; }
            catch (PerfException e) when (e.Code == "CONTENT_LIMIT") { context.Unknown(e.Code); return null; }
        }
        bool Matches(JToken token, out int offset, out int length)
        {
            offset = 0; length = 0;
            if (op == "is_null") return (token.Type == JTokenType.Null) == (expected?.Value<bool>() ?? true);
            if (op == "eq") return Equal(token, expected);
            if (op == "ne") return !Equal(token, expected);
            if (op == "in") return ((JArray)expected).Any(x => Equal(token, x));
            if (IsText)
            {
                string text = Text(token), value = expected.Value<string>();
                length = value.Length;
                if (op == "contains") { offset = text.IndexOf(value, comparison); return offset >= 0; }
                if (op == "starts_with") return text.StartsWith(value, comparison);
                if (op == "ends_with") { offset = text.Length - value.Length; return text.EndsWith(value, comparison); }
                var match = regex.Match(text); offset = match.Index; length = match.Length; return match.Success;
            }
            if (!Number(token, out var a) || !Number(expected, out var b)) return false;
            return op == "gt" ? a > b : op == "gte" ? a >= b : op == "lt" ? a < b : a <= b;
        }
        bool Equal(JToken a, JToken b)
        {
            if (a.Type == JTokenType.String && b?.Type == JTokenType.String)
                return string.Equals(a.Value<string>(), b.Value<string>(), comparison);
            if (Number(a, out var left) && Number(b, out var right)) return left == right;
            return JToken.DeepEquals(a, b);
        }
        public static bool Number(JToken token, out decimal value)
        {
            value = 0;
            return token != null && (token.Type == JTokenType.Integer || token.Type == JTokenType.Float) &&
                decimal.TryParse(token.ToString(Formatting.None), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
        public static string Text(JToken token) => token?.Type == JTokenType.String ? token.Value<string>() : token?.ToString(Formatting.None) ?? "";
        public static string Location(JToken token) => token.Annotation<string>() ??
            (string.IsNullOrEmpty(token.Path) ? "$" : token.Path.StartsWith("[", StringComparison.Ordinal) ? "$" + token.Path : "$." + token.Path);
        static NetLogTruth Bool(bool value) => value ? NetLogTruth.True : NetLogTruth.False;
        public static List<JToken> TextValues(IEnumerable<JToken> roots, string scope)
        {
            var result = new List<JToken>();
            int visited = 0;
            foreach (var root in roots)
            {
                if (scope == "json")
                {
                    var value = new JValue(root.ToString(Formatting.None)); value.AddAnnotation(Location(root));
                    result.Add(value); continue;
                }
                var stack = new Stack<JToken>();
                stack.Push(root);
                while (stack.Count > 0)
                {
                    var node = stack.Pop();
                    if (++visited > 100000) throw new PerfException("CONTENT_LIMIT", "Content exceeds 100000 nodes");
                    if (node is JProperty property)
                    {
                        if (scope == "keys")
                        {
                            var value = new JValue(property.Name); value.AddAnnotation(Location(property));
                            result.Add(value);
                        }
                        stack.Push(property.Value);
                    }
                    else if (node is JContainer container)
                        foreach (var child in container.Children().Reverse()) stack.Push(child);
                    else if (scope == "values" && node.Type != JTokenType.Null) result.Add(node);
                }
            }
            return result;
        }
    }

    public static class NetLogArguments
    {
        public static void Only(JObject args, params string[] allowed)
        {
            var unknown = args.Properties().FirstOrDefault(x => !allowed.Contains(x.Name));
            if (unknown != null) throw new PerfException("INVALID_ARGUMENT", "Unknown argument: " + unknown.Name);
        }
        public static JArray Array(JObject args, string key, int max, bool required = false)
        {
            if (args[key] == null || args[key].Type == JTokenType.Null)
            {
                if (required) throw new PerfException("INVALID_ARGUMENT", key + " is required");
                return new JArray();
            }
            if (!(args[key] is JArray array) || array.Count > max || (required && array.Count == 0))
                throw new PerfException("INVALID_ARGUMENT", key + " must be an array with at most " + max + " entries");
            return array;
        }
    }
}
