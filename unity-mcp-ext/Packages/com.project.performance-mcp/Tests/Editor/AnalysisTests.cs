using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace PerformanceMCP.Editor.Tests
{
    public sealed class AnalysisTests
    {
        [Test] public void EmptyStatisticsAreNull()
        { var s = Statistics.Describe(new double?[] { null }); Assert.AreEqual(0, s.count); Assert.IsNull(s.mean); Assert.IsNull(s.p95); }
        [Test] public void NearestRankIsNotInterpolation()
        { var s = Statistics.Describe(new double?[] { 1, 2, 3, 4 }); Assert.AreEqual(2, s.p50); Assert.AreEqual(4, s.p95); Assert.AreEqual(2.5, s.mean); }
        [Test] public void InvalidFloatingPointValuesAreExcluded()
        { Assert.AreEqual(1, Statistics.Describe(new double?[] { double.NaN, double.PositiveInfinity, 2 }).count); }
        static FrameData Frame(int i, params SampleNode[] nodes)
        { return new FrameData { frameIndex = i, valid = true, threads = new List<ThreadData> { new ThreadData { threadId = "main", hierarchy = nodes.ToList() } } }; }
        static SampleNode Node(int id, string path, double total, double self) => new SampleNode { nodeId = id, name = "Same", path = path, totalMs = total, selfMs = self, calls = 1, gcAllocBytes = 0 };
        [Test] public void SameNamesAndRecursivePathsStaySeparate()
        {
            var a = new HotspotAggregator(); a.Add(Frame(1, Node(1,"/A/Same",10,2), Node(2,"/A/Same/Same",8,8), Node(3,"/B/Same",2,2)));
            var h = a.FinishHotspots(); Assert.AreEqual(3, h.Count); Assert.AreEqual(10, h.First(n => n.path == "/A/Same").totalMs);
        }
        [Test] public void AbsentValidFramesCountAsZeroMissingFramesDoNot()
        {
            var a = new HotspotAggregator(); a.Add(Frame(1, Node(1,"/A",10,5))); a.Add(Frame(2)); a.Add(new FrameData { frameIndex = 3, valid = false });
            var h = a.FinishHotspots().Single(); Assert.AreEqual(2, h.validFrames); Assert.AreEqual(5,h.meanTotalMs); Assert.AreEqual(10,h.activeMeanTotalMs);
        }
        [Test] public void FpsRequiresActualFrameIntervals()
        {
            var a = new HotspotAggregator(); var f = Frame(1); f.mainThreadMs = 10; a.Add(f);
            Assert.IsNull(a.Summary(1,0).fps);
        }
        [Test] public void MappingRequiresSameTargetAndSession()
        {
            var f = new FrameData { targetId = "A", sessionId = "S", runtimeFrame = 5 };
            FrameCorrelator.Correlate(f,new[] { new LuaFrameData { frameId = 100, targetId = "B", sessionId = "S", runtimeFrame = 5 } }); Assert.IsNull(f.luaFrameId);
            FrameCorrelator.Correlate(f,new[] { new LuaFrameData { frameId = 101, targetId = "A", sessionId = "S", runtimeFrame = 5 } }); Assert.AreEqual(101,f.luaFrameId);
        }
        [Test] public void DuplicateMappingsRemainUnknown()
        {
            var f = new FrameData { targetId = "A", sessionId = "S", runtimeFrame = 5 };
            FrameCorrelator.Correlate(f,new[] { new LuaFrameData { frameId = 1, targetId = "A", sessionId = "S", runtimeFrame = 5 }, new LuaFrameData { frameId = 2,targetId="A",sessionId="S",runtimeFrame=5 } });
            Assert.IsNull(f.luaFrameId); Assert.AreEqual("ambiguous",f.mappingConfidence);
        }
        [Test] public void CursorBindsCaptureAndQuery()
        {
            var c = Pagination.Encode("a","self:unity",2); Assert.AreEqual(2, Pagination.Offset(c,"a","self:unity"));
            Assert.Throws<PerfException>(() => Pagination.Offset(c,"b","self:unity"));
            Assert.Throws<PerfException>(() => Pagination.Offset(c,"a","calls:unity"));
            Assert.Throws<PerfException>(() => Pagination.Offset(c+"x","a","self:unity"));
        }
        [Test] public void PaginationHasNoDuplicatesOrGaps()
        {
            var result = new List<int>(); string cursor = null;
            do
            {
                var r = Pagination.Page(Enumerable.Range(0,123).ToArray(),"capture","query",new Args(new JObject { ["page_size"] = 17,["cursor"] = cursor }));
                result.AddRange(r["data"]["items"].Values<int>()); cursor = r["nextCursor"].Value<string>();
            } while (cursor != null);
            CollectionAssert.AreEqual(Enumerable.Range(0,123),result);
        }
        [Test] public void Utf8ResponseBudgetAndOversizedNodes()
        {
            var r = Pagination.Page(new[] {new string('中',40000),"small"},"capture","q",new Args(new JObject()));
            Assert.IsTrue(r["data"]["items"][0]["truncated"].Value<bool>());
            Assert.Less(Encoding.UTF8.GetByteCount(r.ToString()),65536);
        }
        [Test] public void InvalidArgumentsAreErrors()
        {
            Assert.Throws<PerfException>(() => new Args(new JObject { ["page_size"] = 201 }).Int("page_size",50,1,200));
            Assert.Throws<PerfException>(() => new Args(new JObject { ["include_lua"] = "true" }).Bool("include_lua"));
            Assert.Throws<PerfException>(() => new Args(new JObject { ["frame_index"] = 1.5 }).Int("frame_index",0));
        }
        [Test] public void LuaValidationRejectsCyclesAndKeepsUnknownFieldsNull()
        {
            var frame = new LuaFrameData { nodes = new List<LuaFunctionNode> { new LuaFunctionNode {nodeId=1,parentId=2},new LuaFunctionNode {nodeId=2,parentId=1} } };
            Assert.Throws<PerfException>(() => LuaProfilerRegistry.ValidateAndCopy(frame));
            frame.nodes = new List<LuaFunctionNode> { new LuaFunctionNode {nodeId=1,totalMs=1,netMemoryDeltaBytes=-5} };
            var copy = LuaProfilerRegistry.ValidateAndCopy(frame); Assert.IsNull(copy.nodes[0].selfMs); Assert.IsNull(copy.nodes[0].allocBytes); Assert.AreEqual(-5,copy.nodes[0].netMemoryDeltaBytes);
        }
        [Test] public void MarkerClassificationDoesNotAttributeGpuCause()
        { Assert.AreEqual("wait",FrameCorrelator.Classify("Gfx.WaitForPresentOnGfxThread")); Assert.AreEqual("work",FrameCorrelator.Classify("Canvas.BuildBatch")); }
    }
}
