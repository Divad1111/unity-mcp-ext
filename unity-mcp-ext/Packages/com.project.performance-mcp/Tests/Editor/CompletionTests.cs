using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace PerformanceMCP.Editor.Tests
{
    public sealed class CompletionTests
    {
        sealed class Callbacks
        {
            public Action<float, float> luaUpdate;
            public Action luaLateUpdate;
            public Action<float> luaFixedUpdate;
        }
        [Test] public void BoundaryBridgePreservesArgumentsExceptionsReplacementAndRestoresOwnedSlots()
        {
            float observed = 0; int late = 0;
            var callbacks = new Callbacks { luaUpdate = (a, b) => observed = a + b, luaLateUpdate = () => late++, luaFixedUpdate = f => throw new InvalidOperationException("from Lua") };
            var original = callbacks.luaUpdate; var replacement = (Action)(() => late += 10);
            using (var bridge = new LuaUpdaterBoundaryBridge())
            {
                bridge.Attach(callbacks); bridge.Attach(callbacks); Assert.AreEqual(3, bridge.AttachedCount);
                callbacks.luaUpdate(2, 3); Assert.AreEqual(5, observed);
                Assert.Throws<InvalidOperationException>(() => callbacks.luaFixedUpdate(1));
                callbacks.luaLateUpdate = replacement; // VM restarted; a replacement must survive disposal.
                callbacks.luaLateUpdate(); Assert.AreEqual(10, late);
            }
            Assert.AreSame(original, callbacks.luaUpdate); Assert.AreSame(replacement, callbacks.luaLateUpdate);
        }
        [Test] public void CounterSummariesSeparateUnitsAndPreserveUnknownFrameCoverage()
        {
            var a = new HotspotAggregator();
            a.Add(new FrameData { valid = true, counters = new List<CounterValue> {
                new CounterValue { name="Draw", unit="count",domain="target",value=10 },
                new CounterValue { name="Memory",unit="bytes",domain="target",value=null } } });
            a.Add(new FrameData { valid = true, counters = new List<CounterValue> {
                new CounterValue { name="Draw",unit="count",domain="target",value=30 },
                new CounterValue { name="Draw",unit="bytes",domain="target",value=100 } } });
            a.Add(new FrameData { valid = true });
            a.Add(new FrameData { valid = false, counters = new List<CounterValue> { new CounterValue { name="Draw",unit="count",domain="target",value=999 } } });
            var s = a.Summary(4,1);
            var draw = s.counters.Single(c => c.name=="Draw" && c.unit=="count");
            Assert.AreEqual(20,draw.distribution.mean); Assert.AreEqual(2,draw.distribution.count); Assert.AreEqual(1,draw.missingFrameCount);
            var memory = s.counters.Single(c => c.name=="Memory"); Assert.IsNull(memory.distribution.mean); Assert.AreEqual(3,memory.missingFrameCount);
            Assert.AreEqual(3,s.counters.Count);
        }
        [Test] public void ResidualRequiresMatchingIdentityClockAndFrequency()
        {
            var f = new FrameData { valid=true, targetId="A",sessionId="S",runtimeFrame=1,monotonicTimestamp=10000,monotonicFrequency=1000000,monotonicClockDomain="shared" };
            var l = new LuaFrameData { frameId=10,targetId="A",sessionId="S",runtimeFrame=1,monotonicTimestamp=12000,monotonicFrequency=1000000,monotonicClockDomain="shared" };
            FrameCorrelator.Correlate(f,new[]{l}); Assert.AreEqual(2,f.mappingResidualMs);
            var aggregate = new HotspotAggregator(); aggregate.Add(f); Assert.AreEqual(2,aggregate.Summary(1,0).mappingResidualMs);
            l.monotonicClockDomain="different player"; FrameCorrelator.Correlate(f,new[]{l}); Assert.IsNull(f.mappingResidualMs); Assert.AreEqual(10,f.luaFrameId);
            l.monotonicClockDomain="shared"; l.monotonicFrequency=null; FrameCorrelator.Correlate(f,new[]{l}); Assert.IsNull(f.mappingResidualMs);
        }
        [Test] public void LargeIndexedCorrelationPreservesDuplicateAndMissingEvidence()
        {
            const int count = 20000;
            var frames = Enumerable.Range(0,count).Select(i=>new FrameData { valid=true,targetId="A",sessionId="S",runtimeFrame=i }).ToList();
            var lua = Enumerable.Range(0,count-1).Select(i=>new LuaFrameData { frameId=i,targetId="A",sessionId="S",runtimeFrame=i }).ToList();
            lua.Add(new LuaFrameData { frameId=count,targetId="A",sessionId="S",runtimeFrame=0 });
            FrameCorrelator.CorrelateAll(frames,lua);
            Assert.AreEqual("ambiguous",frames[0].mappingConfidence); Assert.AreEqual(count-2,frames.Count(f=>f.luaFrameId.HasValue));
            Assert.AreEqual("unmapped",frames[count-1].mappingConfidence);
        }
        [Test] public void ResidualAndCountersSurviveDelayedMappingAndStorageRoundTrip()
        {
            string root=Path.Combine(Path.GetTempPath(),"PerformanceMCP-completion-"+Guid.NewGuid().ToString("N"));
            try
            {
                var store=new CaptureStore(root); string id=Guid.NewGuid().ToString("N");
                store.Save(new CaptureMetadata {captureId=id,instanceId=store.InstanceId,state=CaptureState.Ready});
                var writer=new CaptureWriter(store.CaptureDirectory(id),1,1024*1024,2);
                writer.TryAdd(new FrameData { frameIndex=0,valid=true,targetId="A",sessionId="S",runtimeFrame=1,monotonicTimestamp=100,monotonicFrequency=1000,monotonicClockDomain="shared",
                    counters=new List<CounterValue> {new CounterValue{name="Draw",unit="count",domain="target",value=2}} });
                writer.TryAdd(new FrameData { frameIndex=1,valid=true,luaFrames=new List<LuaFrameData>{new LuaFrameData{frameId=4,targetId="A",sessionId="S",runtimeFrame=1,
                    monotonicTimestamp=103,monotonicFrequency=1000,monotonicClockDomain="shared"}} });
                writer.Finish(0); Assert.IsTrue(writer.Completion.Wait(TimeSpan.FromSeconds(10)));
                Assert.AreEqual(3,store.Frame(id,0).mappingResidualMs);
                var summary=store.ReadArtifact<CaptureSummary>(id,"summary.json"); Assert.AreEqual(3,summary.mappingResidualMs); Assert.AreEqual(2,summary.counters[0].distribution.mean);
            }
            finally { if(Directory.Exists(root)) Directory.Delete(root,true); }
        }
        [Test] public void CapabilitiesUseActualInstalledPackageVersion()
        {
            Assert.AreEqual("1.2.0",ProfilerTargets.PackageVersion);
            Assert.AreEqual(ProfilerTargets.PackageVersion,PerformanceQueryService.Capabilities()["data"]["packageVersion"].Value<string>());
        }
    }
}
