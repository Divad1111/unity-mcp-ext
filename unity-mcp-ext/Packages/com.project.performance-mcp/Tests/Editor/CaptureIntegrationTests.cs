using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PerformanceMCP.Tests;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.TestTools;
using UnityEditor.Profiling;
using Unity.Profiling;

namespace PerformanceMCP.Editor.Tests
{
    public sealed class CaptureIntegrationTests
    {
        [UnityTest, Timeout(90000)]
        public IEnumerator CompareRealCapturesUnderTheSameConditions()
        {
            if(EditorApplication.isPlaying) yield return new ExitPlayMode();
            Profiler.enabled=false; ProfilerDriver.enabled=false; Profiler.enableBinaryLog=false;
            ProfilerDriver.connectedProfiler=ProfilerDriver.GetAvailableProfilers().First(id=>ProfilerDriver.GetConnectionIdentifier(id).StartsWith("Editor",StringComparison.OrdinalIgnoreCase));
            yield return new EnterPlayMode();
            new GameObject("Performance MCP A-B probe").AddComponent<PerformanceTestProbe>();
            var captures=new List<string>();
            try
            {
                foreach(int allocation in new[]{1024,16384})
                {
                    PerformanceTestProbe.allocationBytes=allocation;
                    for(int i=0;i<10;i++) yield return null;
                    var capture=CaptureCoordinator.Start(40,10,false,null,false,false,new Dictionary<string,string>{{"warmup","10 frames"},{"revision",allocation.ToString()}});
                    float deadline=Time.realtimeSinceStartup+25;
                    while(CaptureCoordinator.IsBusy && Time.realtimeSinceStartup<deadline) yield return null;
                    Assert.IsFalse(CaptureCoordinator.IsBusy,"A-B capture did not finalize");
                    var meta=CaptureCoordinator.Store.Metadata(capture.captureId);
                    Assert.That(meta.state,Is.EqualTo(CaptureState.Ready).Or.EqualTo(CaptureState.Partial),meta.failureMessage);
                    captures.Add(capture.captureId);
                }
                var comparison=PerformanceQueryService.Execute("perf_compare_captures",new JObject{{"baseline_id",captures[0]},{"candidate_id",captures[1]}});
                Assert.IsTrue(comparison["success"].Value<bool>(),comparison.ToString());
                Assert.Greater(comparison["data"]["metrics"]["gc_mean_bytes"]["absoluteChange"].Value<double>(),20000,"Controlled per-frame allocation increase must be visible in real recorded GC");
                var regression=PerformanceQueryService.Execute("perf_check_regression",new JObject{{"baseline_id",captures[0]},{"candidate_id",captures[1]}});
                if(captures.Any(id=>CaptureCoordinator.Store.Metadata(id).state!=CaptureState.Ready))
                    Assert.AreEqual("inconclusive",regression["data"]["verdict"].Value<string>(),"Partial captures must never become a passing benchmark");
                CaptureStore.AtomicWrite("Library/PerformanceMCP/real-ab-report.json",new { comparison,regression,baseline=CaptureCoordinator.Store.Metadata(captures[0]),candidate=CaptureCoordinator.Store.Metadata(captures[1]) });
                Assert.IsFalse(Profiler.enabled); Assert.IsFalse(FrameSyncMarker.Enabled);
            }
            finally { PerformanceTestProbe.allocationBytes=1024; }
            yield return new ExitPlayMode();
        }
        static readonly string Report = "Library/PerformanceMCP/integration-report.json";
        [UnityTest, Timeout(90000)]
        public IEnumerator RecordReadQueryAndRestoreRealProfilerData()
        {
            if (EditorApplication.isPlaying) yield return new ExitPlayMode();
            Profiler.enabled = false;
            ProfilerDriver.enabled = false;
            Profiler.enableBinaryLog = false;
            Profiler.enableAllocationCallstacks = false;
            ProfilerDriver.connectedProfiler = ProfilerDriver.GetAvailableProfilers().First(id => ProfilerDriver.GetConnectionIdentifier(id).StartsWith("Editor",StringComparison.OrdinalIgnoreCase));
            Assert.IsTrue(ProfilerTargets.IsEditor);
            var notReady=PerformanceQueryService.Execute("perf_start_capture",new JObject());
            Assert.AreEqual("TARGET_NOT_READY",notReady["error"]["code"].Value<string>());
            yield return new EnterPlayMode();
            yield return CaptureChecks();
            yield return new ExitPlayMode();
            Assert.IsFalse(Profiler.enabled); Assert.IsFalse(FrameSyncMarker.Enabled);
        }
        static IEnumerator CaptureChecks()
        {
            new GameObject("Performance MCP integration probe").AddComponent<PerformanceTestProbe>();
            for(int i=0;i<5;i++) yield return null;
            var baselineIntervals=new List<double?>();var baselineGc=new List<double?>();
            using(var gc=ProfilerRecorder.StartNew(ProfilerCategory.Memory,"GC Allocated In Frame",1))
            {
                for(int i=0;i<20;i++) { yield return null; baselineIntervals.Add(Time.unscaledDeltaTime*1000.0); baselineGc.Add(gc.Valid && gc.Count>0 && gc.UnitType.ToString()=="Bytes" ? gc.LastValue : (double?)null); }
            }
            bool previousEnabled=Profiler.enabled, previousCpu=Profiler.GetAreaEnabled(ProfilerArea.CPU);
            var m=CaptureCoordinator.Start(20,10,false,null,false,false,new Dictionary<string,string>{{"warmup","5 frames"}});
            Assert.Throws<PerfException>(()=>CaptureCoordinator.Start(5,1,false,null,false,false,null));
            float deadline=Time.realtimeSinceStartup+45;
            CaptureMetadata done;
            do { yield return null; done=(CaptureMetadata)CaptureCoordinator.Status(m.captureId,null); }
            while((done.state==CaptureState.Recording || done.state==CaptureState.Finalizing) && Time.realtimeSinceStartup<deadline);
            Assert.That(done.state,Is.EqualTo(CaptureState.Ready).Or.EqualTo(CaptureState.Partial),done.failureMessage);
            Assert.Greater(done.copiedFrames,0,done.failureMessage);
            Assert.AreEqual(previousEnabled,Profiler.enabled); Assert.AreEqual(previousCpu,Profiler.GetAreaEnabled(ProfilerArea.CPU)); Assert.IsFalse(FrameSyncMarker.Enabled);
            var summary=PerformanceQueryService.Execute("perf_get_summary",new JObject{{"capture_id",m.captureId}});
            Assert.IsTrue(summary["success"].Value<bool>(),summary.ToString());
            var hotspots=CaptureCoordinator.Store.ReadArtifact<List<Hotspot>>(m.captureId,"hotspots.json");
            Assert.IsNotNull(hotspots,"Hotspot artifact returned null");
            Assert.IsTrue(hotspots.All(h=>h!=null),"Hotspot artifact contains null entries");
            var child=hotspots.FirstOrDefault(h=>h?.name=="PerformanceMCP.Test.Child"); Assert.IsNotNull(child,"Real marker missing from capture");
            Assert.Greater(child.calls,0); Assert.Greater(child.totalMs,0);
            var evidence=child.evidence.First();
            var frame=CaptureCoordinator.Store.Frame(m.captureId,evidence.frameIndex);
            var thread=frame.threads.First(t=>t.threadId==child.threadId);
            var node=thread.hierarchy.First(n=>n.nodeId==evidence.nodeId);
            Assert.AreEqual(3,node.calls,"Demo child must be called exactly three times per frame");
            Assert.AreEqual(System.Diagnostics.Stopwatch.Frequency,frame.monotonicFrequency,"Frame sync must preserve the target clock frequency");
            // Compare detached DTO against the same native frame/row API that the Profiler UI uses.
            using(var native=ProfilerDriver.GetHierarchyFrameDataView(frame.frameIndex,thread.threadIndex,HierarchyFrameDataView.ViewModes.MergeSamplesWithTheSameName,HierarchyFrameDataView.columnDontSort,false))
            {
                Assert.IsTrue(native.valid);
                int nativeId=FindPath(native,node.path);
                Assert.GreaterOrEqual(nativeId,0,"Reopening a native view requires resolving its local IDs from the call path");
                Assert.AreEqual(native.GetItemColumnDataAsDouble(nativeId,HierarchyFrameDataView.columnTotalTime),node.totalMs,0.0001);
                Assert.AreEqual(native.GetItemColumnDataAsDouble(nativeId,HierarchyFrameDataView.columnGcMemory),node.gcAllocBytes);
            }
            Assert.IsTrue(thread.timeline.Any(t=>t.name=="PerformanceMCP.Test.Child" && t.parentId.HasValue));
            using(var nativeTimeline=ProfilerDriver.GetRawFrameDataView(frame.frameIndex,thread.threadIndex))
                foreach(var sample in thread.timeline.Where(t=>t.name=="PerformanceMCP.Test.Child"))
                {
                    Assert.AreEqual(nativeTimeline.GetSampleStartTimeNs(sample.nodeId),sample.startNs);
                    Assert.AreEqual(nativeTimeline.GetSampleTimeMs(sample.nodeId),sample.durationMs,.000001);
                }
            var lua=PerformanceQueryService.Execute("perf_get_hotspots",new JObject{{"capture_id",m.captureId},{"source","lua"}});
            Assert.AreEqual("PROVIDER_UNAVAILABLE",lua["error"]["code"].Value<string>());
            var snapshot=CaptureCoordinator.Snapshot(frame.frameIndex,frame.frameIndex,false);
            var readIntervals=new List<double?>();var readGc=new List<double?>();
            deadline=Time.realtimeSinceStartup+20;
            using(var gc=ProfilerRecorder.StartNew(ProfilerCategory.Memory,"GC Allocated In Frame",1))
                while(CaptureCoordinator.IsBusy && Time.realtimeSinceStartup<deadline)
                { yield return null; readIntervals.Add(Time.unscaledDeltaTime*1000.0);readGc.Add(gc.Valid && gc.Count>0 && gc.UnitType.ToString()=="Bytes" ? gc.LastValue : (double?)null); }
            Assert.IsFalse(Profiler.enabled,"Read-existing must not start recording");
            Assert.Greater(CaptureCoordinator.Store.Metadata(snapshot.captureId).copiedFrames,0);
            var recordedFrames=CaptureCoordinator.Store.FrameHeaders(m.captureId);
            var copyHotspots=hotspots.Where(h=>h.name=="PerformanceMCP.Copy").ToList();
            CaptureStore.AtomicWrite(Report,new {capture=done,summary,checkedFrame=frame.frameIndex,thread=thread.threadId,node=node,realTimelineSamples=thread.timeline.Count,
                overheadObservation=new {device=SystemInfo.deviceModel,cpu=SystemInfo.processorType,gpu=SystemInfo.graphicsDeviceName,batchMode=Application.isBatchMode,
                    baseline=new {frameIntervalMs=Statistics.Describe(baselineIntervals),gcAllocBytes=Statistics.Describe(baselineGc)},
                    readExisting=new {frameIntervalMs=Statistics.Describe(readIntervals),gcAllocBytes=Statistics.Describe(readGc),artifactBytes=CaptureCoordinator.Store.Metadata(snapshot.captureId).storedBytes},
                    recordNew=new {frameIntervalMs=Statistics.Describe(recordedFrames.Select(f=>f.frameIntervalMs)),gcAllocBytes=Statistics.Describe(recordedFrames.Select(f=>(double?)f.gcAllocBytes)),artifactBytes=done.storedBytes,copyMarkerHotspots=copyHotspots},
                    limitation="One noisy headless Editor test run. Baseline/read values include test harness; raw counters may be unavailable. Artifact sizes are observed bytes, not OS IO throughput. No general overhead guarantee."}});
            var cancel=CaptureCoordinator.Start(100,10,false,null,false,false,null);
            for(int i=0;i<3;i++) yield return null;
            CaptureCoordinator.Cancel(cancel.jobId);
            deadline=Time.realtimeSinceStartup+20;
            while(CaptureCoordinator.IsBusy && Time.realtimeSinceStartup<deadline) yield return null;
            Assert.AreEqual(CaptureState.Canceled,CaptureCoordinator.Store.Metadata(cancel.captureId).state); Assert.IsFalse(Profiler.enabled);
            var failingProvider=new FakeProvider {failStart=true}; LuaProfilerRegistry.Register(failingProvider);
            try
            {
                Assert.Throws<InvalidOperationException>(()=>CaptureCoordinator.Start(100,10,true,null,true,false,null));
                Assert.IsFalse(Profiler.enabled); Assert.IsFalse(ProfilerDriver.enabled);
                Assert.IsFalse(failingProvider.IsRecording); Assert.AreEqual(1,failingProvider.stopCalls);
            }
            finally { LuaProfilerRegistry.Unregister(failingProvider); }
            var raw=CaptureCoordinator.Start(10,5,false,null,false,true,null);
            deadline=Time.realtimeSinceStartup+30;
            while(CaptureCoordinator.IsBusy && Time.realtimeSinceStartup<deadline) yield return null;
            var rawMeta=CaptureCoordinator.Store.Metadata(raw.captureId);
            Assert.IsNull(rawMeta.failureCode,rawMeta.failureMessage);
            string rawPath=Path.Combine(CaptureCoordinator.Store.CaptureDirectory(raw.captureId),"unity.raw");
            Assert.IsTrue(File.Exists(rawPath)); Assert.Greater(new FileInfo(rawPath).Length,0);
            var export=PerformanceQueryService.Execute("perf_export_capture",new JObject{{"capture_id",raw.captureId},{"format","raw"}});
            Assert.IsTrue(export["success"].Value<bool>(),export.ToString());
            string exportId=export["data"]["jobId"].Value<string>(); JToken exportStatus;
            do { yield return null; exportStatus=PerfJson.Token(CaptureCoordinator.Status(null,exportId)); } while(exportStatus["state"].Value<string>()=="Finalizing" && Time.realtimeSinceStartup<deadline);
            Assert.AreEqual("Ready",exportStatus["state"].Value<string>(),exportStatus.ToString());
            string importPath=CaptureCoordinator.Store.ControlledPath("Imports","integration-"+Guid.NewGuid().ToString("N")+".raw");
            File.Copy(rawPath,importPath);
            var denied=PerformanceQueryService.Execute("perf_import_raw",new JObject{{"path",Path.GetFileName(importPath)}});
            Assert.AreEqual("PERMISSION_DENIED",denied["error"]["code"].Value<string>());
            var imported=PerformanceQueryService.Execute("perf_import_raw",new JObject{{"path",Path.GetFileName(importPath)},{"confirm_replace_history",true},{"include_lua",false}});
            Assert.IsTrue(imported["success"].Value<bool>(),imported.ToString());
            deadline=Time.realtimeSinceStartup+30;
            while(CaptureCoordinator.IsBusy && Time.realtimeSinceStartup<deadline) yield return null;
            Assert.Greater(CaptureCoordinator.Store.Metadata(imported["data"]["captureId"].Value<string>()).copiedFrames,0);
            var exit=CaptureCoordinator.Start(100,10,false,null,false,false,null);
            yield return null;
        }
        static int FindPath(HierarchyFrameDataView view,string wanted)
        {
            var stack=new Stack<Tuple<int,string>>();var children=new List<int>();
            view.GetItemChildren(view.GetRootItemID(),children);
            foreach(int id in children) stack.Push(Tuple.Create(id,""));
            while(stack.Count>0)
            {
                var item=stack.Pop();string path=item.Item2+"/"+UnityProfilerReader.FrameCopy.Escape(view.GetItemName(item.Item1));
                if(path==wanted) return item.Item1;
                children.Clear();view.GetItemChildren(item.Item1,children);
                foreach(int id in children) stack.Push(Tuple.Create(id,path));
            }
            return -1;
        }
    }
}
