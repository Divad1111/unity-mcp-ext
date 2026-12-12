using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PerformanceMCP.Editor.NetworkLogs
{
    public sealed class NetLogRecord
    {
        public long Id, Timestamp, SerialNumber;
        public int Connection, UserData, ParserType;
        public string Cmd, Direction;
        public byte[] Raw;
        public object Native;
        internal string RawHash;
        public NetLogRecord CopyMetadata() => new NetLogRecord {
            Id = Id, Timestamp = Timestamp, SerialNumber = SerialNumber, Connection = Connection,
            UserData = UserData, ParserType = ParserType, Cmd = Cmd, Direction = Direction, Native = Native
        };
        public JObject Metadata() => new JObject {
            ["record_id"] = Id, ["timestamp"] = Timestamp, ["cmd"] = Cmd,
            ["direction"] = Direction, ["tcp_connection_id"] = Connection,
            ["serial_number"] = SerialNumber, ["user_data"] = UserData,
            ["parser_type"] = ParserType, ["raw_data_length"] = Raw?.Length ?? 0
        };
        public JToken Value(string field)
        {
            switch (field)
            {
                case "record_id": return new JValue(Id);
                case "timestamp": return new JValue(Timestamp);
                case "cmd": return new JValue(Cmd ?? "");
                case "direction": return new JValue(Direction);
                case "tcp_connection_id": return new JValue(Connection);
                case "serial_number": return new JValue(SerialNumber);
                case "user_data": return new JValue(UserData);
                case "parser_type": return new JValue(ParserType);
                case "raw_data_length": return new JValue(Raw?.Length ?? 0);
                default: throw new PerfException("INVALID_ARGUMENT", "Unknown metadata field: " + field);
            }
        }
        public static readonly HashSet<string> Fields = new HashSet<string> {
            "record_id", "timestamp", "cmd", "direction", "tcp_connection_id",
            "serial_number", "user_data", "parser_type", "raw_data_length"
        };
    }

    public sealed class NetLogDecoded
    {
        public string Status, Kind, Reason;
        public JToken Content;
        public bool Complete => Status == "complete";
        public static NetLogDecoded Unavailable(string reason) =>
            new NetLogDecoded { Status = "unavailable", Kind = "binary", Reason = reason };
        public static NetLogDecoded FromText(string status, string kind, string content, string reason)
        {
            var result = new NetLogDecoded { Status = status, Kind = kind, Reason = reason };
            if (content == null)
            {
                if (status == "complete") { result.Status = "failed"; result.Reason = "EMPTY_PARSER_RESULT"; }
                return result;
            }
            try
            {
                using (var text = new StringReader(content))
                using (var reader = new JsonTextReader(text) { DateParseHandling = DateParseHandling.None, MaxDepth = 64 })
                {
                    result.Content = JToken.ReadFrom(reader);
                    if (reader.Read()) throw new JsonReaderException("Trailing data");
                }
            }
            catch (JsonException)
            {
                result.Status = "failed";
                result.Reason = "INVALID_DECODED_JSON";
                result.Content = null;
            }
            return result;
        }
    }

    /// <summary>所有方法均在编辑器主线程调用；数据源实现不主动启动采集或建立连接。</summary>
    public interface INetLogSource
    {
        JArray ListSources();
        string ContextVersion { get; }
        NetLogSourceSnapshot Capture(string sourceId, int maxRecords, long maxBytes);
        NetLogDecoded Decode(NetLogRecord record, string requestCmd, string requestFailure);
    }

    public enum NetLogTruth { False, True, Unknown }

    public sealed class NetLogEvaluation
    {
        readonly Func<NetLogDecoded> decoder;
        NetLogDecoded decoded;
        public readonly NetLogRecord Record;
        public readonly HashSet<string> Reasons = new HashSet<string>();
        public NetLogEvaluation(NetLogRecord record, Func<NetLogDecoded> decoder)
        { Record = record; this.decoder = decoder; }
        public NetLogDecoded Decoded => decoded ?? (decoded = decoder());
        public void Unknown(string reason) { Reasons.Add(reason ?? "CONTENT_UNAVAILABLE"); }
    }
}
