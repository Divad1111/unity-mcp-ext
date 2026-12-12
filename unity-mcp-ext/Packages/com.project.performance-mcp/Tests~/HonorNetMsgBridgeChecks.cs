// 使用实际 Honor 运行时源码和程序集编译执行的独立集成检查。
// 此文件放在 Unity 编译目录之外，避免将 Main 入口编入 Unity 工程。
using System;
using System.Text;
using HonorCore.IO;
using HonorCore.Net;
using NetMsgLogger;
using NetMsgLogger.Data;
using NetMsgLogger.Data.Parser;
using NetMsgLogger.Injection;

static class HonorNetMsgBridgeChecks
{
    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    static NetMsgRecord Plain(string text) => new NetMsgRecord {
        Id = 1, SerialNumber = 123, Cmd = "query_test", ParserType = ENetMsgParserType.Default,
        RawData = Encoding.UTF8.GetBytes(text), ParsedJson = "{\"cached\":\"stale\"}"
    };
    static NetMsgRecord Erl(string cmd, bool pb = false)
    {
        var message = new ErlKVMessage(cmd);
        message.AddStringValue("message", "城池 查询");
        if (pb) message.AddValue(ErlKVMessage.r_msg, new ErlByteArray(new ByteBuffer(new byte[] { 8, 1 })));
        var buffer = new ByteBuffer();
        message.WriteBytes(buffer);
        return new NetMsgRecord { Id = 4, Cmd = cmd, SerialNumber = 456,
            ParserType = ENetMsgParserType.ErlKVMessage,
            RawData = NetMsgRecord.CopyRawData(buffer.GetArray(), 0, buffer.GetTop()) };
    }
    public static int Main()
    {
        try
        {
            UnityEngine.Resources.MainThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId;
            bool enabled = NetMsgInjector.Enabled;
            int beforeCount = NetMsgDataManager.GetAllRecords().Count;
            var plain = Plain("{\"message\":\"城池 城池\"}");
            var decoded = NetMsgParserRegistry.ParseForQuery(plain);
            Check(decoded.Status == "complete" && decoded.Content.Contains("城池"), "UTF8 JSON decoding");
            Check(plain.SerialNumber == 123 && plain.ParsedJson.Contains("stale"), "query must not run PrevParse or overwrite display cache");
            Console.WriteLine("PASS: existing binary-to-JSON parser, query/display cache isolation");

            var binary = Plain("unused"); binary.RawData = new byte[] { 0xff, 0x00, 0xfe };
            decoded = NetMsgParserRegistry.ParseForQuery(binary);
            Check(decoded.Status == "partial" && decoded.ContentKind == "hex", "unknown binary must not count as decoded text");
            Console.WriteLine("PASS: binary hex fallback is partial, not successful business decoding");

            var erl = Erl("query_unmapped_nonpb");
            decoded = NetMsgParserRegistry.ParseForQuery(erl);
            Check(decoded.Status == "complete" && decoded.Content.Contains("城池"), "real Erl binary decoding: " + decoded.Reason);
            Check(erl.SerialNumber == 456, "Erl query must preserve serial number");
            Console.WriteLine("PASS: actual ErlKVMessage serialization and decode");

            var reply = Erl("r_ok");
            decoded = NetMsgParserRegistry.ParseForQuery(reply);
            Check(decoded.Status == "partial" && decoded.Reason == "REQUEST_CONTEXT_MISSING", "reply must not look up unrelated runtime records");
            decoded = NetMsgParserRegistry.ParseForQuery(reply, "query_unmapped_nonpb");
            Check(decoded.Status == "complete", "explicit reply context");
            Console.WriteLine("PASS: reply parsing requires source-scoped request context");

            var pb = Erl("query_missing_pb", true);
            decoded = NetMsgParserRegistry.ParseForQuery(pb);
            Check(decoded.Status == "partial" && decoded.Reason == "PB_MAPPING_UNAVAILABLE", "PB payload without schema must remain unknown");
            int revision = NetMsgParserRegistry.QueryRevision;
            CmdProtoRegistry.Register("query_missing_pb", "Query.Missing");
            Check(NetMsgParserRegistry.QueryRevision > revision, "mapping changes must invalidate successful query caches");
            decoded = NetMsgParserRegistry.ParseForQuery(pb);
            Check(decoded.Status == "unavailable" && decoded.Reason == "PB_NATIVE_LIBRARY_UNAVAILABLE", "native dependency failure must be preserved: " + decoded.Reason);
            Console.WriteLine("PASS: PB mapping/native dependency diagnostics and mapping revision");

            var unknown = Plain("{}"); unknown.ParserType = (ENetMsgParserType)777;
            decoded = NetMsgParserRegistry.ParseForQuery(unknown);
            Check(decoded.Status == "unavailable" && decoded.Content == null, "unknown parser must not use a misleading default");
            Check(NetMsgInjector.Enabled == enabled && NetMsgDataManager.GetAllRecords().Count == beforeCount,
                "queries changed recording or runtime history");
            Console.WriteLine("PASS: unknown parser and read-only recording/history invariants");
            Console.WriteLine("PASS: all 6 Honor query bridge integration checks");
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
