using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace PerformanceMCP.Editor.NetworkLogs
{
    /// <summary>通过公开接口适配可选的 Honor 模块；未安装 Honor 程序集时，本包仍可编译。</summary>
    public sealed class HonorNetLogSource : INetLogSource
    {
        const BindingFlags PublicStatic = BindingFlags.Public | BindingFlags.Static;
        static Type managerType, registryType, windowType;
        static MethodInfo initializeMappings;
        static PropertyInfo queryRevision;
        static MethodInfo parseForQuery;
        sealed class RecordAccess
        {
            public readonly Type Type;
            public readonly FieldInfo Id, Timestamp, Connection, Direction, Cmd, Serial, Parser, UserData, Raw, Temp;
            readonly object send, receive;
            public RecordAccess(Type type)
            {
                Type = type;
                Id = type.GetField("Id"); Timestamp = type.GetField("Timestamp");
                Connection = type.GetField("TcpConnectionId"); Direction = type.GetField("DataType");
                Cmd = type.GetField("Cmd"); Serial = type.GetField("SerialNumber");
                Parser = type.GetField("ParserType"); UserData = type.GetField("UserData");
                Raw = type.GetField("RawData"); Temp = type.GetField("TempData");
                send = Enum.ToObject(Direction.FieldType, 1); receive = Enum.ToObject(Direction.FieldType, 2);
            }
            public NetLogRecord Read(object value, bool includeRaw = true) => new NetLogRecord {
                Id = (long)Id.GetValue(value), Timestamp = (long)Timestamp.GetValue(value),
                Connection = (int)Connection.GetValue(value), Cmd = Cmd.GetValue(value) as string ?? "",
                Direction = Convert.ToInt32(Direction.GetValue(value)) == 1 ? "send" : "receive",
                SerialNumber = Convert.ToInt64(Serial.GetValue(value)), UserData = (int)UserData.GetValue(value),
                ParserType = Convert.ToInt32(Parser.GetValue(value)),
                Raw = includeRaw ? Raw.GetValue(value) as byte[] ?? Array.Empty<byte>() : null, Native = this
            };
            public object Create(NetLogRecord record)
            {
                var value = Activator.CreateInstance(Type);
                Id.SetValue(value, record.Id); Timestamp.SetValue(value, record.Timestamp);
                Connection.SetValue(value, record.Connection); Cmd.SetValue(value, record.Cmd);
                Direction.SetValue(value, record.Direction == "send" ? send : receive);
                Serial.SetValue(value, Convert.ChangeType(record.SerialNumber, Serial.FieldType));
                UserData.SetValue(value, record.UserData); Parser.SetValue(value, Enum.ToObject(Parser.FieldType, record.ParserType));
                Raw.SetValue(value, record.Raw);
                return value;
            }
        }
        static readonly Dictionary<Type, RecordAccess> Accessors = new Dictionary<Type, RecordAccess>();
        static RecordAccess Access(object value)
        {
            var type = value.GetType();
            if (!Accessors.TryGetValue(type, out var access)) Accessors[type] = access = new RecordAccess(type);
            return access;
        }
        static Type Find(string name)
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                var type = assembly.GetType(name, false);
                if (type != null) return type;
            }
            return null;
        }
        static Type Manager => managerType ?? (managerType = Find("NetMsgLogger.Data.NetMsgDataManager"));
        static Type Registry => registryType ?? (registryType = Find("NetMsgLogger.Data.Parser.NetMsgParserRegistry"));
        static Type Window => windowType ?? (windowType = Find("NetMsgLogger.Editor.NetMsgLoggerWindow"));
        public string ContextVersion
        {
            get
            {
                // 在确定本次查询的解析版本前加载映射，避免查询过程中初始化导致版本变化。
                if (initializeMappings == null)
                    initializeMappings = Find("NetMsgLogger.Data.CmdProtoRegistry")?.GetMethod("EnsureInitialized", PublicStatic);
                initializeMappings?.Invoke(null, null);
                if (queryRevision == null) queryRevision = Registry?.GetProperty("QueryRevision", PublicStatic);
                return queryRevision?.GetValue(null)?.ToString() ?? "legacy";
            }
        }
        static object Get(object value, string field) => value.GetType().GetField(field)?.GetValue(value);
        static object Call(MethodInfo method, object target, params object[] args)
        {
            if (method == null) throw new PerfException("PROVIDER_UNAVAILABLE", "Install the HonorNetMsgLogger query bridge; see Network-Logs.md.");
            try { return method.Invoke(target, args); }
            catch (TargetInvocationException e)
            {
                var message = e.InnerException?.Message ?? e.Message;
                throw new PerfException(message.StartsWith("SOURCE_") ? "LIMIT_EXCEEDED" : "PROVIDER_ERROR", message);
            }
        }
        public JArray ListSources()
        {
            var sources = new JArray();
            if (Manager != null)
                sources.Add(new JObject {
                    ["source_id"] = "runtime", ["kind"] = "runtime",
                    ["description"] = "Local runtime history (last 10000 records); independent of window Clear/Import.",
                    ["recording_enabled"] = Find("NetMsgLogger.Injection.NetMsgInjector")?.GetProperty("Enabled", PublicStatic)?.GetValue(null) as bool?,
                    ["structured_parser_available"] = Registry?.GetMethod("ParseForQuery", PublicStatic) != null
                });
            var window = Window;
            if (window != null)
                foreach (var item in Resources.FindObjectsOfTypeAll(window))
                    sources.Add(new JObject {
                        ["source_id"] = "window:" + item.GetInstanceID(), ["kind"] = "window",
                        ["label"] = item.name,
                        ["record_count"] = window.GetProperty("QueryRecordCount")?.GetValue(item) is int count ? new JValue(count) : JValue.CreateNull(),
                        ["address"] = window.GetProperty("QuerySourceAddress")?.GetValue(item)?.ToString(),
                        ["snapshot_available"] = window.GetMethod("GetQuerySnapshot") != null,
                        ["structured_parser_available"] = Registry?.GetMethod("ParseForQuery", PublicStatic) != null
                    });
            return sources;
        }
        public NetLogSourceSnapshot Capture(string sourceId, int maxRecords, long maxBytes)
        {
            IList values;
            if (sourceId == "runtime")
                values = (IList)Call(Manager?.GetMethod("GetAllRecords", PublicStatic), null);
            else if (sourceId != null && sourceId.StartsWith("window:", StringComparison.Ordinal) &&
                int.TryParse(sourceId.Substring(7), out var id) && Window != null)
            {
                var window = Resources.FindObjectsOfTypeAll(Window).FirstOrDefault(x => x.GetInstanceID() == id);
                if (window == null) throw new PerfException("SOURCE_NOT_FOUND", "The requested log window is no longer open.");
                values = (IList)Call(Window.GetMethod("GetQuerySnapshot"), window, maxRecords, maxBytes);
            }
            else throw new PerfException("SOURCE_NOT_FOUND", "Use a source_id returned by netmsg_get_status.");

            var records = new List<object>(values.Count);
            long bytes = 0;
            foreach (var value in values)
            {
                if (value == null) continue;
                var raw = Access(value).Raw.GetValue(value) as byte[] ?? Array.Empty<byte>();
                bytes += raw.LongLength + 256;
                if (records.Count >= maxRecords || bytes > maxBytes)
                    throw new PerfException("LIMIT_EXCEEDED", "Source exceeds query snapshot limits; use a smaller log window.");
                records.Add(value);
            }
            // 固定记录成员，后续按帧复制字节；不保留窗口对象，也不访问原记录的展示缓存。
            return new NetLogSourceSnapshot(sourceId, records.Count, bytes,
                index => Access(records[index]).Read(records[index]),
                index => (long)Access(records[index]).Id.GetValue(records[index]),
                (index, keys) => {
                    var value = records[index]; var access = Access(value);
                    if (Convert.ToInt32(access.Direction.GetValue(value)) != 1) return null;
                    int userData = (int)access.UserData.GetValue(value);
                    if (userData == 0 || !keys.Contains((int)access.Connection.GetValue(value) + ":" + userData)) return null;
                    return access.Read(value, false);
                });
        }
        public NetLogDecoded Decode(NetLogRecord record, string requestCmd, string requestFailure)
        {
            var method = parseForQuery ?? (parseForQuery = Registry?.GetMethod("ParseForQuery", PublicStatic));
            if (method == null) return NetLogDecoded.Unavailable("STRUCTURED_PARSER_BRIDGE_REQUIRED");
            var access = (RecordAccess)record.Native;
            var native = access.Create(record);
            try
            {
                var parsed = Call(method, null, native, requestCmd, requestFailure);
                return NetLogDecoded.FromText(Get(parsed, "Status") as string, Get(parsed, "ContentKind") as string,
                    Get(parsed, "Content") as string, Get(parsed, "Reason") as string);
            }
            finally
            {
                // 查询快照仅保留原始字节，释放临时 Erl 对象，避免额外保留不受限的解析对象。
                access.Temp?.SetValue(native, null);
            }
        }
    }
}
