using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace PerformanceMCP.Editor.Tests
{
    public sealed class StorageTests
    {
        string root;
        CaptureStore store;
        [SetUp] public void SetUp() { root = Path.Combine(Path.GetTempPath(),"PerformanceMCP-tests-"+Guid.NewGuid().ToString("N")); store = new CaptureStore(root); }
        [TearDown] public void TearDown() { if (Directory.Exists(root)) Directory.Delete(root,true); }
        CaptureMetadata Metadata() => new CaptureMetadata { captureId=Guid.NewGuid().ToString("N"),instanceId=store.InstanceId,createdUtc=DateTime.UtcNow.ToString("o"),state=CaptureState.Ready };
        [Test] public void PathsRejectTraversalAndAbsolutePaths()
        {
            Assert.Throws<PerfException>(()=>store.ControlledPath("Exports","../../escape.json"));
            Assert.Throws<PerfException>(()=>store.ControlledPath("Exports",Path.GetFullPath("escape.json")));
            Assert.Throws<PerfException>(()=>store.CaptureDirectory("../bad"));
            StringAssert.StartsWith(store.Root,store.ControlledPath("Exports","safe.json"));
        }
        [Test] public void CaptureOwnershipIsEnforced()
        { var m=Metadata(); m.instanceId="other-project"; store.Save(m); Assert.Throws<PerfException>(()=>store.Metadata(m.captureId)); }
        [Test] public void MutableCapturesCannotBeQueried()
        { var m=Metadata(); m.state=CaptureState.Recording; store.Save(m); Assert.Throws<PerfException>(()=>store.Index(m.captureId)); }
        [Test] public void AtomicWriteReplacesExistingFile()
        {
            var m=Metadata(); store.Save(m); m.state=CaptureState.Partial; store.Save(m);
            Assert.AreEqual(CaptureState.Partial,store.Metadata(m.captureId).state);
        }
        [Test] public void WriterRoundTripsDataAndKeepsSourcesSeparate()
        {
            var m=Metadata(); store.Save(m);
            var writer=new CaptureWriter(store.CaptureDirectory(m.captureId),2,1024*1024,4);
            var f=new FrameData {frameIndex=10,valid=true,frameStartMs=100,threads=new List<ThreadData> {new ThreadData {threadId="worker",hierarchy=new List<SampleNode>{new SampleNode{nodeId=1,name="真实",path="/真实",totalMs=2,selfMs=2}}}}};
            Assert.IsTrue(writer.TryAdd(f)); Assert.IsTrue(writer.TryAdd(new FrameData {frameIndex=11,valid=true,frameStartMs=120}));
            writer.Finish(0); Assert.IsTrue(writer.Completion.Wait(TimeSpan.FromSeconds(10)));
            Assert.AreEqual("真实",store.Frame(m.captureId,10).threads[0].hierarchy[0].name);
            Assert.AreEqual(20,store.Frame(m.captureId,10).frameIntervalMs);
            Assert.IsNull(store.Frame(m.captureId,11).frameIntervalMs);
            Assert.AreEqual(50,store.ReadArtifact<CaptureSummary>(m.captureId,"summary.json").fps);
            Assert.Throws<PerfException>(()=>store.Frame(m.captureId,12));
            var exported=store.Export(m.captureId,"json",()=>false); Assert.IsNotNull(exported);
            Assert.AreEqual(1,Directory.GetFiles(Path.Combine(store.Root,"Exports"),"*.json").Length);
            Assert.Throws<PerfException>(()=>store.Export(m.captureId,"raw",()=>false));
        }
        [Test] public void ByteLimitFailsExplicitly()
        {
            var m=Metadata(); store.Save(m); var writer=new CaptureWriter(store.CaptureDirectory(m.captureId),1,10,2);
            Assert.IsTrue(writer.TryAdd(new FrameData {frameIndex=1,valid=true})); writer.Finish(0);
            Assert.Throws<AggregateException>(()=>writer.Completion.Wait(TimeSpan.FromSeconds(5)));
            Assert.IsInstanceOf<PerfException>(writer.Completion.Exception.GetBaseException());
        }
        [Test] public void InterruptedLastIndexRowDoesNotHideCommittedFrames()
        {
            var m=Metadata();store.Save(m);var writer=new CaptureWriter(store.CaptureDirectory(m.captureId),1,1024*1024,2);
            writer.TryAdd(new FrameData {frameIndex=1,valid=true});writer.Finish(0);Assert.IsTrue(writer.Completion.Wait(TimeSpan.FromSeconds(5)));
            File.AppendAllText(Path.Combine(store.CaptureDirectory(m.captureId),"index.jsonl"),"{interrupted");
            Assert.AreEqual(1,store.Index(m.captureId).Count);
            Assert.AreEqual(1,store.FrameHeaders(m.captureId).Count);
        }
    }
}
