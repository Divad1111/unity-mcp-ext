using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;

namespace PerformanceMCP.Editor
{
    public sealed class PerfException : Exception
    {
        public readonly string Code;
        public PerfException(string code, string message) : base(message) { Code = code; }
    }

    public static class PerfJson
    {
        public static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            NullValueHandling = NullValueHandling.Include,
            FloatFormatHandling = FloatFormatHandling.DefaultValue,
            Converters = { new StringEnumConverter() }
        };
        public static string Serialize(object value) => JsonConvert.SerializeObject(value, Settings);
        public static T Read<T>(string text) => JsonConvert.DeserializeObject<T>(text, Settings);
        public static JToken Token(object value) => value == null ? JValue.CreateNull() : JToken.FromObject(value, JsonSerializer.Create(Settings));
        public static string Hash(string text)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "").ToLowerInvariant();
        }
        public static JObject Success(object data, string captureId = null, IEnumerable<string> warnings = null, string cursor = null)
            => new JObject { ["success"] = true, ["schemaVersion"] = 1, ["captureId"] = captureId,
                ["data"] = Token(data), ["warnings"] = new JArray((warnings ?? Enumerable.Empty<string>()).Distinct()), ["nextCursor"] = cursor };
        public static JObject Error(string code, string message) => new JObject
        { ["success"] = false, ["schemaVersion"] = 1, ["error"] = new JObject { ["code"] = code, ["message"] = message }, ["warnings"] = new JArray(), ["nextCursor"] = null };
    }

    public sealed class Args
    {
        public readonly JObject Json;
        public Args(JObject json) { Json = json ?? new JObject(); }
        public string String(string key, string fallback = null, bool required = false)
        {
            var t = Json[key];
            if (t != null && t.Type != JTokenType.Null && t.Type != JTokenType.String) throw new PerfException("INVALID_ARGUMENT", key + " must be a string");
            var s = t?.Value<string>() ?? fallback;
            if (required && string.IsNullOrWhiteSpace(s)) throw new PerfException("INVALID_ARGUMENT", key + " is required");
            return s;
        }
        public int Int(string key, int fallback, int min = int.MinValue, int max = int.MaxValue)
        {
            var t = Json[key];
            if (t == null || t.Type == JTokenType.Null) return fallback;
            if (t.Type != JTokenType.Integer || !long.TryParse(t.ToString(), out var n) || n < min || n > max)
                throw new PerfException("INVALID_ARGUMENT", key + " must be an integer in [" + min + ", " + max + "]");
            return (int)n;
        }
        public long Long(string key)
        {
            var t = Json[key];
            if (t == null || t.Type != JTokenType.Integer || !long.TryParse(t.ToString(), out var n)) throw new PerfException("INVALID_ARGUMENT", key + " is required and must be an integer");
            return n;
        }
        public double Number(string key, double fallback, double min = 0, double max = double.MaxValue)
        {
            var t = Json[key];
            if (t == null || t.Type == JTokenType.Null) return fallback;
            if ((t.Type != JTokenType.Float && t.Type != JTokenType.Integer) || !double.TryParse(t.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n)
                || double.IsNaN(n) || double.IsInfinity(n) || n < min || n > max) throw new PerfException("INVALID_ARGUMENT", key + " is out of range");
            return n;
        }
        public bool Bool(string key, bool fallback = false)
        {
            var t = Json[key];
            if (t == null || t.Type == JTokenType.Null) return fallback;
            if (t.Type != JTokenType.Boolean) throw new PerfException("INVALID_ARGUMENT", key + " must be a boolean");
            return t.Value<bool>();
        }
        public string Choice(string key, string fallback, params string[] choices)
        {
            var s = String(key, fallback);
            if (!choices.Contains(s)) throw new PerfException("INVALID_ARGUMENT", key + " must be one of: " + string.Join(", ", choices));
            return s;
        }
    }

    public sealed class PageCursor
    {
        public string captureId, queryHash;
        public int offset;
    }

    public static class Pagination
    {
        // Opaque signed cursor: a client cannot change the offset, capture, or filters.
        static readonly byte[] Secret = Guid.NewGuid().ToByteArray();
        static string Sign(string payload)
        { using (var h = new HMACSHA256(Secret)) return Convert.ToBase64String(h.ComputeHash(Encoding.UTF8.GetBytes(payload))); }
        public static string Encode(string captureId, string query, int offset)
        {
            var p = Convert.ToBase64String(Encoding.UTF8.GetBytes(PerfJson.Serialize(new PageCursor { captureId = captureId, queryHash = PerfJson.Hash(query), offset = offset })));
            return p + "." + Sign(p);
        }
        public static int Offset(string cursor, string captureId, string query)
        {
            if (string.IsNullOrEmpty(cursor)) return 0;
            try
            {
                var parts = cursor.Split('.');
                if (parts.Length != 2 || Sign(parts[0]) != parts[1]) throw new FormatException();
                var c = PerfJson.Read<PageCursor>(Encoding.UTF8.GetString(Convert.FromBase64String(parts[0])));
                if (c.captureId != captureId || c.queryHash != PerfJson.Hash(query) || c.offset < 0) throw new FormatException();
                return c.offset;
            }
            catch { throw new PerfException("INVALID_ARGUMENT", "Cursor is invalid, expired after reload, or belongs to another capture/query"); }
        }
        public static JObject Page<T>(IReadOnlyList<T> values, string captureId, string query, Args args, IEnumerable<string> warnings = null)
        {
            int size = args.Int("page_size", 50, 1, 200), offset = Offset(args.String("cursor"), captureId, query);
            if (offset > values.Count) throw new PerfException("INVALID_ARGUMENT", "Cursor offset exceeds result count");
            var items = new JArray();
            var notes = (warnings ?? Enumerable.Empty<string>()).ToList();
            int next = offset;
            // Reserve room for the envelope, warnings and the signed cursor.
            int bytes = 0;
            while (next < values.Count && items.Count < size)
            {
                var token = PerfJson.Token(values[next]);
                int n = Encoding.UTF8.GetByteCount(token.ToString(Formatting.None));
                if (bytes + n > 54 * 1024 && items.Count > 0) break;
                if (n > 54 * 1024)
                {
                    token = new JObject { ["truncated"] = true, ["reason"] = "Node exceeds response budget", ["itemIndex"] = next };
                    n = 120;
                    notes.Add("Oversized node omitted; use JSON export for full data");
                }
                items.Add(token); bytes += n; next++;
            }
            return PerfJson.Success(new { items, total = values.Count, offset, returned = items.Count }, captureId, notes,
                next < values.Count ? Encode(captureId, query, next) : null);
        }
    }
}
