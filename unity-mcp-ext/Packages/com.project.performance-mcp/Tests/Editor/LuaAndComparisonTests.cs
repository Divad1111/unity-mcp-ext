using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace PerformanceMCP.Editor.Tests
{
    // Test fixture only; never registered by initialization or included in production assemblies.
    sealed class FakeProvider : ILuaProfilerProvider
    {
        public string ProviderId => "test-only";
        public bool IsRecording { get; private set; }
        public bool failStart;
        public int stopCalls;
        public LuaProfilerCapabilities GetCapabilities() => new LuaProfilerCapabilities { available=true,hierarchy=true,callCount=true,runtimeFrame=true,captureControl=true };
        public void StartCapture(LuaCaptureOptions options) { IsRecording=true; if(failStart) throw new InvalidOperationException("test-only provider start failure"); }
        public void StopCapture() { IsRecording=false; stopCalls++; }
        public LuaFrameRange GetAvailableFrames() => new LuaFrameRange { available=true,first=200,last=200 };
        public bool TryReadFrame(long id,out LuaFrameData frame)
        {
            frame=id==200 ? new LuaFrameData { frameId=200,runtimeFrame=7,targetId="target",sessionId="session",nodes=new List<LuaFunctionNode>{new LuaFunctionNode {nodeId=1,functionName="real-provider-contract-test",totalMs=2,callCount=3}}} : null;
            return frame!=null;
        }
    }
    public sealed class LuaAndComparisonTests
    {
        string root; CaptureStore store;
        [SetUp] public void Setup() { root=Path.Combine(Path.GetTempPath(),"PerformanceMCP-tests-"+Guid.NewGuid().ToString("N"));store=new CaptureStore(root); }
        [TearDown] public void Teardown() { if(Directory.Exists(root)) Directory.Delete(root,true); }
        CaptureMetadata Make(double time,string scene="demo",bool conditions=true)
        {
            var m=new CaptureMetadata {captureId=Guid.NewGuid().ToString("N"),instanceId=store.InstanceId,state=CaptureState.Ready};
            if(conditions)
                foreach(var key in new[]{"device","scene","quality","resolution","v_sync_count","target_frame_rate","warmup","capture_mode","deep_profile","allocation_callstacks","target_platform","unity_version"}) m.conditions[key]=key=="scene"?scene:"same";
            store.Save(m);
            var d=new Distribution {count=10,mean=time,p95=time,p99=time};
            CaptureStore.AtomicWrite(Path.Combine(store.CaptureDirectory(m.captureId),"summary.json"),new CaptureSummary {validFrameCount=10,frameTimeMs=d,mainThreadMs=d,renderThreadMs=new Distribution(),gpuTimeMs=new Distribution(),gcAllocBytes=new Distribution()});
            return m;
        }
        [Test] public void RegressionThresholdsAndZeroBaselinesAreExplicit()
        {
            var a=Make(10);var b=Make(12);
            var r=CaptureComparison.Compare(store,a.captureId,b.captureId,new Args(new JObject()),true);
            Assert.AreEqual("regression",r["data"]["verdict"].Value<string>());
            Assert.AreEqual(20,r["data"]["metrics"]["frame_mean_ms"]["percentChange"].Value<double>(),.0001);
            var zero=Make(0);var z=CaptureComparison.Compare(store,zero.captureId,b.captureId,new Args(new JObject()),true);
            Assert.AreEqual(JTokenType.Null,z["data"]["metrics"]["frame_mean_ms"]["percentChange"].Type);
            Assert.AreEqual("inconclusive",z["data"]["verdict"].Value<string>());
        }
        [Test] public void DifferentOrUnknownConditionsCannotPassRegression()
        {
            var a=Make(10);var b=Make(10,"other");var unknown=Make(10,conditions:false);
            foreach(var id in new[]{b.captureId,unknown.captureId})
            {
                var r=CaptureComparison.Compare(store,a.captureId,id,new Args(new JObject()),true);
                Assert.IsFalse(r["data"]["comparable"].Value<bool>()); Assert.AreEqual("inconclusive",r["data"]["verdict"].Value<string>());
            }
        }
        [Test] public void DelayedLuaFramesMapUsingRuntimeEvidenceAfterFinalization()
        {
            var m=Make(10);
            var writer=new CaptureWriter(store.CaptureDirectory(m.captureId),2,1024*1024,4);
            writer.TryAdd(new FrameData {frameIndex=10,valid=true,runtimeFrame=7,targetId="target",sessionId="session"});
            var provider=new FakeProvider(); Assert.IsTrue(provider.TryReadFrame(200,out var lua));
            writer.TryAdd(new FrameData {frameIndex=11,valid=true,luaFrames=new List<LuaFrameData>{lua}});
            writer.Finish(0); Assert.IsTrue(writer.Completion.Wait(TimeSpan.FromSeconds(10)));
            Assert.AreEqual(200,store.Frame(m.captureId,10).luaFrameId);
            Assert.AreEqual(1,store.ReadArtifact<CaptureSummary>(m.captureId,"summary.json").mappedFrameCount);
            var h=store.ReadArtifact<List<Hotspot>>(m.captureId,"hotspots.json").Single(x=>x.source=="lua");
            Assert.AreEqual(3,h.calls);Assert.IsNull(h.selfMs);Assert.IsNull(h.gcAllocBytes);
        }
    }
}
