using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PerformanceMCP.Editor.NetworkLogs;

namespace PerformanceMCP.Editor.Tests
{
    public sealed class NetworkLogQueryTests
    {
        sealed class Source : INetLogSource
        {
            public readonly List<NetLogRecord> Records = new List<NetLogRecord>();
            public readonly List<string> Requests = new List<string>();
            public int DecodeCalls, ReadCalls, RequestMetadataReads;
            public string Version = "1";
            public string ContextVersion => Version;
            public JArray ListSources() => new JArray(new JObject { ["source_id"] = "test" });
            public NetLogSourceSnapshot Capture(string id, int max, long bytes)
            {
                if (id != "test") throw new PerfException("SOURCE_NOT_FOUND", "test source only");
                var records = Records.ToArray();
                long size = records.Sum(x => (x.Raw?.LongLength ?? 0) + 256);
                if (records.Length > max || size > bytes) throw new PerfException("LIMIT_EXCEEDED", "Source exceeds limits");
                return new NetLogSourceSnapshot(id, records.Length, size,
                    index => { ReadCalls++; return records[index]; },
                    index => records[index].Id,
                    (index, keys) => {
                        var record = records[index];
                        if (record.Direction != "send" || !keys.Contains(NetLogSourceSnapshot.RequestKey(record))) return null;
                        RequestMetadataReads++;
                        return record.CopyMetadata();
                    });
            }
            public NetLogDecoded Decode(NetLogRecord record, string requestCmd, string requestFailure)
            {
                DecodeCalls++; Requests.Add(requestCmd);
                if (record.Cmd == "r_ok" && requestCmd == null) return NetLogDecoded.Unavailable(requestFailure);
                if (record.ParserType == 99) return NetLogDecoded.Unavailable("LUA_NOT_READY");
                return NetLogDecoded.FromText("complete", "json", Encoding.UTF8.GetString(record.Raw), null);
            }
            public void Add(long id, string json, string cmd = "battle", string direction = "receive", int parser = 0, int connection = 1, int userData = 0)
            {
                Records.Add(new NetLogRecord { Id = id, Timestamp = 1000 + id, Cmd = cmd, Direction = direction,
                    Connection = connection, ParserType = parser, UserData = userData, Raw = Encoding.UTF8.GetBytes(json) });
            }
        }
        Source source;
        NetLogQueryEngine engine;
        [SetUp] public void Setup() { source = new Source(); engine = new NetLogQueryEngine(source); }
        static JObject Parse(string json) => JObject.Parse(json);
        JObject Start(string tool, JObject args)
        {
            args["source_id"] = "test";
            var result = engine.Execute(tool, args);
            Assert.IsTrue(result["success"].Value<bool>(), result.ToString());
            return result;
        }
        JObject Finish(string tool, JObject args)
        {
            var start = Start(tool, args);
            string id = start["data"]["query_id"].Value<string>();
            for (int i = 0; i < 100; i++)
            {
                engine.Pump(1000, 1000);
                var status = engine.Execute("netmsg_get_status", new JObject { ["query_id"] = id });
                if (status["data"]["state"].Value<string>() != "running")
                    return engine.Execute(tool, new JObject { ["query_id"] = id });
            }
            Assert.Fail("Query did not complete"); return null;
        }
        JObject Query(string json = "{}") => Finish("netmsg_query_logs", Parse(json));
        JObject Stats(string json = "{}") => Finish("netmsg_get_log_stats", Parse(json));
        [Test] public void DefaultCountsNeverReturnBodiesIdsOrDecodeMetadataOnlyRecords()
        {
            source.Add(1, "{\"secret\":\"not-for-model\"}");
            var result = Query();
            Assert.AreEqual(1, result["data"]["matched_message_count"].Value<int>());
            Assert.IsTrue(result["data"]["result_exact"].Value<bool>());
            Assert.IsNull(result["data"]["items"]);
            Assert.IsFalse(result.ToString().Contains("not-for-model"));
            Assert.AreEqual(0, source.DecodeCalls);
        }
        [Test] public void ContentIsDecodedLocallyAndCountsMessagesNotOccurrences()
        {
            source.Add(1, "{\"message\":\"城池 城池\"}");
            source.Add(2, "{\"message\":\"其他\"}");
            var result = Query("{filter:{field:'content',op:'contains',value:'城池'}}");
            Assert.AreEqual(1, result["data"]["matched_message_count"].Value<int>());
            Assert.AreEqual(2, source.DecodeCalls);
            Assert.IsFalse(result.ToString().Contains("城池"));
        }
        [Test] public void MetadataConjunctionShortCircuitsBinaryDecoding()
        {
            source.Add(1, "broken", parser:99);
            var result = Query("{filter:{all:[{field:'content',op:'contains',value:'x'},{field:'cmd',op:'eq',value:'other'}]}}");
            Assert.AreEqual(0, source.DecodeCalls);
            Assert.AreEqual(0, result["data"]["unknown_count"].Value<int>());
            Assert.IsTrue(result["data"]["result_exact"].Value<bool>());
        }
        [Test] public void UnavailableContentUnderNotRemainsUnknown()
        {
            source.Add(1, "{\"error\":\"x\"}", parser:99);
            source.Add(2, "{\"value\":\"safe\"}");
            var result = Query("{filter:{not:{field:'content',op:'contains',value:'x'}}}");
            Assert.AreEqual(1, result["data"]["matched_message_count"].Value<int>());
            Assert.AreEqual(1, result["data"]["unknown_count"].Value<int>());
            Assert.IsTrue(result["data"]["scan_complete"].Value<bool>());
            Assert.IsFalse(result["data"]["result_exact"].Value<bool>());
        }
        [Test] public void AnyKnownTrueResolvesUnknownWithoutInventingFailure()
        {
            source.Add(1, "broken", parser:99);
            var result = Query("{filter:{any:[{field:'content',op:'contains',value:'x'},{field:'cmd',op:'eq',value:'battle'}]}}");
            Assert.AreEqual(1, result["data"]["matched_message_count"].Value<int>());
            Assert.AreEqual(0, source.DecodeCalls);
        }
        [Test] public void MissingFieldIsDifferentFromNullAndNotEqual()
        {
            source.Add(1, "{}"); source.Add(2, "{\"code\":null}"); source.Add(3, "{\"code\":7}");
            var ne = Query("{filter:{field:'content',path:'$.code',op:'ne',value:0}}");
            Assert.AreEqual(2, ne["data"]["matched_message_count"].Value<int>());
            var nil = Query("{filter:{field:'content',path:'$.code',op:'is_null'}}");
            Assert.AreEqual(1, nil["data"]["matched_message_count"].Value<int>());
            var missing = Query("{filter:{field:'content',path:'$.code',op:'exists',value:false}}");
            Assert.AreEqual(1, missing["data"]["matched_message_count"].Value<int>());
        }
        [Test] public void ArraysHaveExplicitAnyAndAllSemantics()
        {
            source.Add(1, "{\"items\":[{\"count\":2},{\"count\":9}]}");
            source.Add(2, "{\"items\":[{\"count\":8},{\"count\":9}]}");
            Assert.AreEqual(2, Query("{filter:{field:'content',path:'$.items[*].count',op:'gt',value:5}}")["data"]["matched_message_count"].Value<int>());
            Assert.AreEqual(1, Query("{filter:{field:'content',path:'$.items[*].count',op:'gt',value:5,quantifier:'all'}}")["data"]["matched_message_count"].Value<int>());
        }
        [Test] public void TextScopesAndCaseSensitivityAreExplicit()
        {
            source.Add(1, "{\"secretKey\":\"HELLO\"}");
            Assert.AreEqual(0, Query("{filter:{field:'content',op:'contains',value:'secretKey'}}")["data"]["matched_message_count"].Value<int>());
            Assert.AreEqual(1, Query("{filter:{field:'content',op:'contains',value:'secretKey',scope:'keys'}}")["data"]["matched_message_count"].Value<int>());
            Assert.AreEqual(1, Query("{filter:{field:'content',op:'contains',value:'hello'}}")["data"]["matched_message_count"].Value<int>());
            Assert.AreEqual(0, Query("{filter:{field:'content',op:'contains',value:'hello',case_sensitive:true}}")["data"]["matched_message_count"].Value<int>());
        }
        [Test] public void StatisticsSeparateMessageCountsOccurrencesAndUnknowns()
        {
            source.Add(1, "{\"text\":\"失败 失败 超时\"}");
            source.Add(2, "{\"text\":\"失败\"}");
            source.Add(3, "binary", parser:99);
            var result = Stats("{group_by:['cmd'],text_counts:[{text:'失败'},{text:'超时'}]}");
            var group = result["data"]["groups"][0];
            Assert.AreEqual(3, group["message_count"].Value<int>());
            Assert.AreEqual(2, group["text_counts"][0]["matched_message_count"].Value<int>());
            Assert.AreEqual(3, group["text_counts"][0]["occurrence_count"].Value<int>());
            Assert.AreEqual(1, group["text_counts"][0]["unknown_count"].Value<int>());
            Assert.IsFalse(result["data"]["result_exact"].Value<bool>());
            Assert.IsFalse(result.ToString().Contains("失败 失败 超时"));
        }
        [Test] public void NumericAggregationAndDistinctValuesUseTypedJsonPaths()
        {
            source.Add(1, "{\"cost\":2,\"id\":\"01\"}");
            source.Add(2, "{\"cost\":4,\"id\":1}");
            source.Add(3, "{\"cost\":\"5\",\"id\":\"01\"}");
            var result = Stats("{aggregations:[{name:'mean',op:'avg',path:'$.cost'},{name:'ids',op:'count_distinct',path:'$.id'}]}");
            var aggregates = result["data"]["groups"][0]["aggregations"];
            Assert.AreEqual(3, aggregates["mean"]["value"].Value<int>());
            Assert.AreEqual(1, aggregates["mean"]["skipped_value_count"].Value<int>());
            Assert.AreEqual(2, aggregates["ids"]["value"].Value<int>());
        }
        [Test] public void ScalarJsonGroupingReportsUnparseableRows()
        {
            source.Add(1, "{\"code\":3}"); source.Add(2, "{\"code\":3}"); source.Add(3, "binary", parser:99);
            var result = Stats("{group_by:['$.code']}");
            Assert.AreEqual(2, result["data"]["groups"][0]["message_count"].Value<int>());
            Assert.AreEqual(1, result["data"]["ungrouped_message_count"].Value<int>());
            Assert.IsFalse(result["data"]["result_exact"].Value<bool>());
        }
        [Test] public void PagingUsesFrozenPopulationAndNeverChangesCount()
        {
            source.Add(1, "{}"); source.Add(2, "{}"); source.Add(3, "{}");
            var result = Query("{return_mode:'ids'}");
            string id = result["data"]["query_id"].Value<string>();
            source.Add(4, "{}");
            var first = engine.Execute("netmsg_query_logs", new JObject { ["query_id"]=id, ["page_size"]=1 });
            var second = engine.Execute("netmsg_query_logs", new JObject { ["query_id"]=id, ["page_size"]=1, ["cursor"]=first["nextCursor"] });
            Assert.AreEqual(3, first["data"]["matched_message_count"].Value<int>());
            Assert.AreEqual(3, first["data"]["items"][0]["record_id"].Value<int>());
            Assert.AreEqual(2, second["data"]["items"][0]["record_id"].Value<int>());
            Assert.AreEqual(0, source.DecodeCalls);
        }
        [Test] public void DetailBatchPreservesOrderAndIndependentErrors()
        {
            source.Add(1, "{\"data\":\"yes\"}"); source.Add(2, "broken", parser:99);
            var result = engine.Execute("netmsg_get_log_detail", Parse("{source_id:'test',record_ids:[2,404,1]}"));
            Assert.IsTrue(result["success"].Value<bool>());
            var items = result["data"]["items"];
            Assert.AreEqual("unavailable", items[0]["parse_status"].Value<string>());
            Assert.AreEqual("RECORD_NOT_FOUND", items[1]["error_code"].Value<string>());
            Assert.AreEqual("yes", items[2]["content"]["data"].Value<string>());
            Assert.IsNull(items[2]["raw_base64"]);
        }
        [Test] public void DetailSupportsSubtreesAndExplicitRawChunks()
        {
            source.Add(1, "{\"wanted\":{\"x\":2},\"secret\":\"not-requested\"}");
            var result = engine.Execute("netmsg_get_log_detail", Parse("{source_id:'test',record_ids:[1],json_paths:['$.wanted'],include_raw:true,raw_offset:1,raw_length:3}"));
            var row = result["data"]["items"][0];
            Assert.AreEqual(2, row["content"]["$.wanted"][0]["x"].Value<int>());
            Assert.AreEqual(3, row["raw_returned_bytes"].Value<int>());
            Assert.IsFalse(result.ToString().Contains("not-requested"));
        }
        [Test] public void OversizedDetailsAreOmittedInsteadOfDumped()
        {
            source.Add(1, "{\"text\":\"" + new string('x', 100000) + "\"}");
            var result = engine.Execute("netmsg_get_log_detail", Parse("{source_id:'test',record_ids:[1]}"));
            Assert.IsTrue(result["data"]["items"][0]["content_omitted"].Value<bool>());
            Assert.IsNull(result["data"]["items"][0]["content"]);
            Assert.Less(Encoding.UTF8.GetByteCount(result.ToString()), 65536);
        }
        [Test] public void SuccessfulDecodeCacheCanBeRefreshedAndInvalidated()
        {
            source.Add(1, "{\"text\":\"abc\"}");
            const string condition = "{filter:{field:'content',op:'contains',value:'abc'}}";
            Query(condition); Query(condition); Assert.AreEqual(1, source.DecodeCalls);
            Query("{filter:{field:'content',op:'contains',value:'abc'},refresh_parse:true}");
            Assert.AreEqual(2, source.DecodeCalls);
            source.Version = "2"; Query(condition); Assert.AreEqual(3, source.DecodeCalls);
        }
        [Test] public void ParserContextChangeStopsRunningQuery()
        {
            source.Add(1, "{}"); source.Add(2, "{}");
            var start = Start("netmsg_query_logs", new JObject());
            engine.Pump(1, 1000); source.Version = "2"; engine.Pump();
            var status = engine.Execute("netmsg_get_status", new JObject { ["query_id"]=start["data"]["query_id"] });
            Assert.AreEqual("failed", status["data"]["state"].Value<string>());
            Assert.IsFalse(status["data"]["result_exact"].Value<bool>());
        }
        [Test] public void ReplyContextUsesWholeSnapshotAndSameConnection()
        {
            source.Add(1, "{}", "wrong", "send", connection:2, userData:7);
            source.Add(2, "{}", "correct", "send", connection:1, userData:7);
            source.Add(3, "{\"text\":\"yes\"}", "r_ok", userData:7);
            var result = Query("{filter:{all:[{field:'direction',op:'eq',value:'receive'},{field:'content',op:'contains',value:'yes'}]}}");
            Assert.AreEqual(1, result["data"]["matched_message_count"].Value<int>());
            Assert.AreEqual("correct", source.Requests.Single());
        }
        [Test] public void AmbiguousRequestsAreNotGuessed()
        {
            source.Add(1, "{}", "a", "send", userData:7);
            source.Add(2, "{}", "b", "send", userData:7);
            source.Add(3, "{\"text\":\"yes\"}", "r_ok", userData:7);
            var result = Query("{filter:{all:[{field:'direction',op:'eq',value:'receive'},{field:'content',op:'contains',value:'yes'}]}}");
            Assert.AreEqual(1, result["data"]["unknown_count"].Value<int>());
        }
        [TestCase("{filter:{field:'unknown',op:'eq',value:1}}")]
        [TestCase("{filter:{field:'content',path:'$..secret',op:'eq',value:1}}")]
        [TestCase("{filter:{field:'content',op:'regex',value:'['}}")]
        [TestCase("{filter:{field:'content',op:'contains',value:''}}")]
        [TestCase("{filter:{field:'timestamp',op:'gt',value:'123'}}")]
        [TestCase("{filter:{all:[]}}")]
        [TestCase("{include_matches:true}")]
        [TestCase("{fields:['content']}")]
        [TestCase("{return_mode:'samples',page_size:21}")]
        public void InvalidQueriesAreRejectedBeforeScanning(string json)
        {
            var args = Parse(json); args["source_id"] = "test";
            var result = engine.Execute("netmsg_query_logs", args);
            Assert.IsFalse(result["success"].Value<bool>(), result.ToString());
            Assert.AreEqual("INVALID_ARGUMENT", result["error"]["code"].Value<string>());
            Assert.AreEqual(0, source.DecodeCalls);
        }
        [Test] public void RegexTimeoutIsUnknownRatherThanAnAbsence()
        {
            source.Add(1, "{\"text\":\"" + new string('a', 100000) + "!\"}");
            var result = Query("{filter:{field:'content',op:'regex',value:'^(a+)+$'}}");
            Assert.AreEqual(1, result["data"]["unknown_count"].Value<int>());
        }
        [Test] public void ExplicitSamplesAreBoundedAndIncludeMatchPaths()
        {
            source.Add(1, "{\"message\":\"城池 城池\"}");
            var result = Query("{return_mode:'samples',include_matches:true,filter:{field:'content',op:'contains',value:'城池'}}");
            var row = result["data"]["items"][0];
            Assert.AreEqual("$.message", row["matches"][0]["path"].Value<string>());
            Assert.IsNull(row["content"]);
            Assert.IsNull(row["raw_base64"]);
        }
        [Test] public void DuplicateIdsCannotReturnAnArbitraryDetailRecord()
        {
            source.Add(1, "{}"); source.Add(1, "{}");
            var result = engine.Execute("netmsg_get_log_detail", Parse("{source_id:'test',record_ids:[1]}"));
            Assert.AreEqual("AMBIGUOUS_RECORD_ID", result["data"]["items"][0]["error_code"].Value<string>());
        }
        [Test] public void LargeSnapshotCopiesInChunksAndRetainsSubmissionPopulation()
        {
            source.Add(1, "{\"text\":\"" + new string('x', 300000) + "\"}");
            var start = Start("netmsg_query_logs", Parse("{return_mode:'ids'}"));
            string id = start["data"]["query_id"].Value<string>();
            Assert.AreEqual(0, source.ReadCalls);
            Assert.AreEqual("copying", start["data"]["phase"].Value<string>());
            source.Records.Clear(); source.Add(2, "{}");
            engine.Pump(1, 1000);
            var progress = engine.Execute("netmsg_get_status", new JObject { ["query_id"] = id })["data"];
            Assert.AreEqual(NetLogSnapshotBuilder.ChunkBytes, progress["copied_payload_bytes"].Value<long>());
            Assert.AreEqual(0, progress["copied_record_count"].Value<int>());
            Assert.AreEqual(0, progress["scanned_count"].Value<int>());
            engine.Pump(100, 1000);
            var result = engine.Execute("netmsg_query_logs", new JObject { ["query_id"] = id })["data"];
            Assert.AreEqual("completed", result["state"].Value<string>());
            Assert.AreEqual(1, result["items"][0]["record_id"].Value<int>());
            Assert.AreEqual(1, source.ReadCalls);
        }
        [Test] public void SelectedDetailsDoNotCopyUnrelatedPayloadsOrApplyWholeSourceByteLimit()
        {
            source.Add(1, "{\"text\":\"wanted\"}");
            var shared = new byte[1024 * 1024];
            for (int i = 2; i <= 80; i++) source.Records.Add(new NetLogRecord { Id = i, Raw = shared, Direction = "receive" });
            var result = engine.Execute("netmsg_get_log_detail", Parse("{source_id:'test',record_ids:[1]}"));
            Assert.IsTrue(result["success"].Value<bool>(), result.ToString());
            Assert.AreEqual("wanted", result["data"]["items"][0]["content"]["text"].Value<string>());
            Assert.AreEqual(1, source.ReadCalls);
            Assert.AreEqual(1, source.DecodeCalls);
        }
        [Test] public void SelectedReplyDetailsReadSameSourceRequestMetadataWithoutCopyingOtherBodies()
        {
            source.Add(1, "{}", "wrong", "send", connection:2, userData:7);
            source.Add(2, "{}", "correct", "send", connection:1, userData:7);
            source.Add(3, "{\"text\":\"reply\"}", "r_ok", userData:7);
            var result = engine.Execute("netmsg_get_log_detail", Parse("{source_id:'test',record_ids:[3]}"));
            Assert.AreEqual("reply", result["data"]["items"][0]["content"]["text"].Value<string>());
            Assert.AreEqual("correct", source.Requests.Single());
            Assert.AreEqual(1, source.ReadCalls);
            Assert.AreEqual(1, source.RequestMetadataReads);
        }
        [Test] public void DetailsDuringCopyUseTheFrozenSourceAndDoNotForceWholeSnapshotCopy()
        {
            source.Add(1, "{}"); source.Add(2, "{\"text\":\"old\"}");
            var start = Start("netmsg_query_logs", new JObject());
            source.Records.Clear(); source.Add(3, "{}");
            var result = engine.Execute("netmsg_get_log_detail", new JObject {
                ["query_id"] = start["data"]["query_id"], ["record_ids"] = new JArray(2)
            });
            Assert.AreEqual("old", result["data"]["items"][0]["content"]["text"].Value<string>());
            Assert.AreEqual(1, source.ReadCalls);
            Assert.AreEqual(0, start["data"]["copied_record_count"].Value<int>());
        }
        [Test] public void PendingCopiesReserveMemoryBeforePayloadAllocation()
        {
            var shared = new byte[1024 * 1024];
            for (int i = 0; i < 50; i++) source.Records.Add(new NetLogRecord { Id = i, Raw = shared, Direction = "receive" });
            Start("netmsg_query_logs", new JObject());
            Start("netmsg_query_logs", new JObject());
            var denied = engine.Execute("netmsg_query_logs", Parse("{source_id:'test'}"));
            Assert.AreEqual("LIMIT_EXCEEDED", denied["error"]["code"].Value<string>());
            Assert.AreEqual(0, source.ReadCalls);
        }
        [Test] public void IdlePumpDoesNotAllocateBeforeOrAfterCompletedWork()
        {
            var method = typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread", Type.EmptyTypes);
            if (method == null) Assert.Ignore("当前运行时不提供线程分配计数器");
            var allocated = (Func<long>)Delegate.CreateDelegate(typeof(Func<long>), method);
            Action check = () => {
                engine.Pump();
                long before = allocated();
                for (int i = 0; i < 10000; i++) engine.Pump();
                long bytes = allocated() - before;
                TestContext.WriteLine("空闲 Pump 10000 次分配字节数：" + bytes);
                Assert.AreEqual(0, bytes);
            };
            check();
            source.Add(1, "{}"); Query();
            Assert.IsFalse(engine.HasPendingWork);
            check();
        }
    }
}
