// 将此文件和重新编译的 Honor DLL 复制到独立的 ValidationProject~ 工程后，运行这些集成检查。
using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Text;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PerformanceMCP.Editor.NetworkLogs;
using UnityEngine;
using UnityEngine.TestTools;

public sealed class HonorNetLogEditorChecks
{
    static Type TypeOf(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(x => x.GetType(name, false)).FirstOrDefault(x => x != null);
    Type recordType, managerType;
    [SetUp] public void Setup()
    {
        Assert.IsTrue(Application.dataPath.Replace('\\', '/').EndsWith("/ValidationProject~/Assets"), "Integration fixture is restricted to the isolated validation project");
        recordType = TypeOf("NetMsgLogger.NetMsgRecord");
        managerType = TypeOf("NetMsgLogger.Data.NetMsgDataManager");
        Assert.IsNotNull(recordType); Assert.IsNotNull(managerType);
        Assert.IsFalse(Enabled());
        managerType.GetMethod("Clear").Invoke(null, null);
    }
    [TearDown] public void Cleanup() { managerType?.GetMethod("Clear").Invoke(null, null); }
    static bool Enabled() => (bool)TypeOf("NetMsgLogger.Injection.NetMsgInjector").GetProperty("Enabled").GetValue(null);
    object Record(long id, byte[] raw)
    {
        var record = Activator.CreateInstance(recordType);
        recordType.GetField("Id").SetValue(record, id);
        recordType.GetField("Cmd").SetValue(record, "bridge_test");
        recordType.GetField("Timestamp").SetValue(record, 1000L + id);
        recordType.GetField("RawData").SetValue(record, raw);
        recordType.GetField("DataType").SetValue(record, Enum.ToObject(TypeOf("NetMsgLogger.ENetDataType"), 2));
        return record;
    }
    static JObject Finish(NetLogQueryEngine engine, string tool, JObject args)
    {
        var response = engine.Execute(tool, args);
        Assert.IsTrue(response["success"].Value<bool>(), response.ToString());
        string id = response["data"]["query_id"].Value<string>();
        engine.Pump(100, 1000);
        return engine.Execute(tool, new JObject { ["query_id"] = id });
    }
    [Test] public void RealRuntimeHistoryUsesPublicBridgeAndDoesNotModifyOriginalParseCache()
    {
        var direction = Enum.ToObject(TypeOf("NetMsgLogger.ENetDataType"), 2);
        var parser = Enum.ToObject(TypeOf("NetMsgLogger.ENetMsgParserType"), 0);
        managerType.GetMethod("AddRecord").Invoke(null, new object[] { 1, direction, "bridge_test", Encoding.UTF8.GetBytes("{\"text\":\"城池 城池\"}"), parser, 1, 0, 0 });
        var records = (IList)managerType.GetMethod("GetAllRecords").Invoke(null, null);
        var original = records[0];
        var source = new HonorNetLogSource();
        Assert.IsTrue(source.ListSources().Any(x => x["source_id"].Value<string>() == "runtime"));
        var engine = new NetLogQueryEngine(source);
        var result = Finish(engine, "netmsg_get_log_stats", JObject.Parse("{source_id:'runtime',text_counts:[{text:'城池'}]}"));
        Assert.AreEqual("completed", result["data"]["state"].Value<string>(), result.ToString());
        Assert.AreEqual(2, result["data"]["groups"][0]["text_counts"][0]["occurrence_count"].Value<int>());
        Assert.IsNull(recordType.GetField("ParsedJson").GetValue(original));
        Assert.IsNull(recordType.GetField("TempData").GetValue(original));
        Assert.IsFalse(Enabled());
        Assert.AreEqual(1, ((IList)managerType.GetMethod("GetAllRecords").Invoke(null, null)).Count);
    }
    [Test] public void WindowSnapshotAndBatchDetailsUseTheWindowInsteadOfRuntimeHistory()
    {
        var windowType = TypeOf("NetMsgLogger.Editor.NetMsgLoggerWindow");
        var window = ScriptableObject.CreateInstance(windowType);
        try
        {
            var list = (IList)Activator.CreateInstance(typeof(System.Collections.Generic.List<>).MakeGenericType(recordType));
            list.Add(Record(100, Encoding.UTF8.GetBytes("{\"text\":\"窗口内容\"}")));
            list.Add(Record(200, new byte[] { 0xff, 0, 0xfe }));
            windowType.GetMethod("ReplaceImportedRecords").Invoke(window, new object[] { list });
            var source = new HonorNetLogSource();
            string id = "window:" + window.GetInstanceID();
            Assert.AreEqual(2, source.ListSources().Single(x => x["source_id"].Value<string>() == id)["record_count"].Value<int>());
            var engine = new NetLogQueryEngine(source);
            var count = Finish(engine, "netmsg_query_logs", new JObject { ["source_id"] = id });
            Assert.AreEqual(2, count["data"]["matched_message_count"].Value<int>());
            Assert.AreEqual(0, ((IList)managerType.GetMethod("GetAllRecords").Invoke(null, null)).Count);
            var detail = engine.Execute("netmsg_get_log_detail", new JObject {
                ["query_id"] = count["data"]["query_id"], ["record_ids"] = new JArray(200, 404, 100)
            });
            Assert.AreEqual("partial", detail["data"]["items"][0]["parse_status"].Value<string>());
            Assert.AreEqual("RECORD_NOT_FOUND", detail["data"]["items"][1]["error_code"].Value<string>());
            Assert.AreEqual("窗口内容", detail["data"]["items"][2]["content"]["text"].Value<string>());
            Assert.IsFalse(Enabled());
        }
        finally { UnityEngine.Object.DestroyImmediate(window); }
    }
    [UnityTest] public IEnumerator QueryServiceSubscribesOnlyWhileWorkIsPending()
    {
        Assert.IsFalse(NetLogQueryService.IsUpdateSubscribed);
        var response = NetLogQueryService.Execute("netmsg_query_logs", new JObject { ["source_id"] = "runtime" });
        Assert.IsTrue(response["success"].Value<bool>(), response.ToString());
        Assert.IsTrue(NetLogQueryService.IsUpdateSubscribed);
        string id = response["data"]["query_id"].Value<string>();
        for (int i = 0; i < 120 && NetLogQueryService.IsUpdateSubscribed; i++) yield return null;
        Assert.IsFalse(NetLogQueryService.IsUpdateSubscribed);
        Assert.AreEqual("completed", NetLogQueryService.Execute("netmsg_get_status",
            new JObject { ["query_id"] = id })["data"]["state"].Value<string>());
    }
}
