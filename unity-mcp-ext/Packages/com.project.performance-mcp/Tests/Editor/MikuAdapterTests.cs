using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;

namespace PerformanceMCP.Editor.Tests
{
    public sealed class MikuAdapterTests
    {
        // Schema fixtures only: deliberately outside MikuLuaProfiler so auto-discovery cannot find them.
        public sealed class Sample
        {
            public string name;
            public int frameCount, calls = 1, costTime, costLuaGC;
            public long currentTime;
            public List<Sample> childs = new List<Sample>();
            public int selfCostTime { get { int v = costTime; foreach (var c in childs) v -= c.costTime; return Math.Max(0, v); } }
        }
        static class Slots { public static Action<Sample> local, remote; public static object tcpClient; }
        static FieldInfo Slot(string name) => typeof(Slots).GetField(name, BindingFlags.Static | BindingFlags.Public);
        static Sample Make(int frame, string name = "[lua]:Tick,@Assets/Lua/Test.lua&line:42", int ticks = 10000) =>
            new Sample { frameCount = frame, name = name, costTime = ticks };
        MikuLuaProfilerProvider provider;
        int consumed, oldFrameLimit, oldNodeLimit, oldBufferLimit;

        [SetUp] public void Setup()
        {
            Slots.local = s => consumed++; Slots.remote = s => consumed++;
            Slots.tcpClient = new object();
            var settings = PerformanceSettings.instance;
            oldFrameLimit = settings.maxLuaFrames; oldNodeLimit = settings.maxSamplesPerThread; oldBufferLimit = settings.maxNodesPerFrame;
            consumed = 0;
        }
        void Create()
        {
            provider = (MikuLuaProfilerProvider)Activator.CreateInstance(typeof(MikuLuaProfilerProvider),
                BindingFlags.Instance | BindingFlags.NonPublic, null, new object[] { typeof(Sample), Slot("local"), Slot("remote") }, null);
        }
        [TearDown] public void Teardown()
        {
            provider?.Dispose(); provider = null; Slots.local = Slots.remote = null; Slots.tcpClient = null;
            var settings = PerformanceSettings.instance;
            settings.maxLuaFrames = oldFrameLimit; settings.maxSamplesPerThread = oldNodeLimit; settings.maxNodesPerFrame = oldBufferLimit;
        }

        [Test] public void ReaderCopiesHierarchyUnitsLocationAndUnmergedMemoryWithoutPoolingReferences()
        {
            var root = Make(17, ticks: 20000); root.costLuaGC = -32;
            root.childs.Add(Make(17, "[lua]:Child,Assets/Lua/Test.lua&line:44", 5000));
            var reader = new MikuSampleReader(typeof(Sample), 10, 10);
            var data = reader.Read(root, true, 10000000);
            root.name = "pooled"; root.childs.Clear();
            Assert.AreEqual(17, data.runtimeFrame); Assert.AreEqual(2, data.nodes.Count);
            Assert.AreEqual(2, data.nodes[0].totalMs); Assert.AreEqual(1.5, data.nodes[0].selfMs);
            Assert.AreEqual(-32, data.nodes[0].netMemoryDeltaBytes); Assert.IsNull(data.nodes[0].allocBytes);
            Assert.AreEqual("Assets/Lua/Test.lua", data.nodes[0].sourcePath); Assert.AreEqual(42, data.nodes[0].line);
            Assert.AreEqual(0, data.nodes[1].parentId); Assert.IsNull(data.nodes[0].startMs);
        }
        [Test] public void ReaderDoesNotInventRemoteTimingOrMergedAllocationAndRejectsUnsafeLocations()
        {
            var sample = Make(2, "[lua]:f,@../secret.lua&line:1"); sample.calls = 3; sample.costLuaGC = 100;
            var reader = new MikuSampleReader(typeof(Sample), 10, 10);
            var merged = reader.Read(sample, true, Stopwatch.Frequency).nodes[0];
            Assert.IsNull(merged.netMemoryDeltaBytes); Assert.IsNull(merged.sourcePath); Assert.IsNull(merged.allocBytes);
            var remote = reader.Read(sample, false, 0).nodes[0];
            Assert.IsNull(remote.totalMs); Assert.IsNull(remote.selfMs); Assert.IsNull(remote.netMemoryDeltaBytes);
        }
        [Test] public void ReaderRejectsCyclesOverflowAndOversizedTrees()
        {
            var root = Make(1); root.childs.Add(root);
            Assert.Throws<NotSupportedException>(() => new MikuSampleReader(typeof(Sample), 10, 10).Read(root, true, 10000000));
            root.childs.Clear(); root.costTime = -1;
            Assert.Throws<NotSupportedException>(() => new MikuSampleReader(typeof(Sample), 10, 10).Read(root, true, 10000000));
            root.costTime = 10; root.childs.Add(Make(1));
            Assert.Throws<NotSupportedException>(() => new MikuSampleReader(typeof(Sample), 1, 10).Read(root, true, 10000000));
        }
        [Test] public void ActualMikuAbsoluteChunkPathsBecomeProjectRelativeWithoutAcceptingForeignRoots()
        {
            var reader=new MikuSampleReader(typeof(Sample),10,10,"E:/Game/UnityProject");
            var frame=reader.Read(Make(1,"[lua]:Update,E:/Game/UnityProject/Assets/LuaScripts/Ticker&line:202"),true,10000000);
            Assert.AreEqual("Assets/LuaScripts/Ticker",frame.nodes[0].sourcePath); Assert.AreEqual(202,frame.nodes[0].line);
            var foreign=reader.Read(Make(1,"[lua]:f,E:/OtherProject/Assets/Lua/Test&line:12"),true,10000000);
            Assert.IsNull(foreign.nodes[0].sourcePath); Assert.AreEqual(12,foreign.nodes[0].line);
        }
        [Test] public void TapPreservesReplacedConsumerAndDoesNotBecomeSoleConsumer()
        {
            int copied = 0; Action<Sample> original = Slots.local;
            using (var tap = new MikuSampleTap(Slot("local"), s => copied++))
            {
                tap.Refresh(); tap.Refresh(); Slots.local(Make(1));
                Assert.AreEqual(1, copied); Assert.AreEqual(1, consumed);
                Slots.local = s => consumed += 10;
                tap.Refresh(); Slots.local(Make(2));
                Assert.AreEqual(2, copied); Assert.AreEqual(11, consumed);
            }
            Slots.local(Make(3)); Assert.AreEqual(21, consumed);
            Slots.local = null;
            using (var tap = new MikuSampleTap(Slot("local"), s => copied++)) { tap.Refresh(); Assert.IsFalse(tap.Attached); Assert.IsNull(Slots.local); }
        }
        [Test] public void ProviderCombinesRootsWaitsForBoundaryAndReturnsDetachedFrames()
        {
            Create(); var first = Make(7); Slots.local(first); first.name = "pooled";
            var second = Make(7); second.childs.Add(Make(7)); Slots.local(second);
            Assert.IsFalse(provider.GetAvailableFrames().available);
            Slots.local(Make(8, ""));
            Assert.IsTrue(provider.TryReadFrame(provider.GetAvailableFrames().first, out var data));
            Assert.AreEqual(3, data.nodes.Count); Assert.AreEqual(1, data.nodes[2].parentId);
            Assert.AreNotEqual("pooled", data.nodes[0].functionName);
            data.nodes.Clear(); Assert.IsTrue(provider.TryReadFrame(data.frameId, out var again)); Assert.AreEqual(3, again.nodes.Count);
            Assert.AreEqual(3, consumed);
            Assert.Throws<NotSupportedException>(() => provider.StopCapture()); Assert.IsFalse(provider.GetCapabilities().captureControl);
        }
        [Test] public void ProviderBoundsRingAndNeverPublishesPartialCorruptFrames()
        {
            PerformanceSettings.instance.maxLuaFrames = 2; PerformanceSettings.instance.maxSamplesPerThread = 2;
            PerformanceSettings.instance.maxNodesPerFrame = 2; Create();
            for (int i = 1; i <= 5; i++) Slots.local(Make(i));
            var range = provider.GetAvailableFrames(); Assert.AreEqual(2, range.last - range.first + 1);
            Assert.IsFalse(provider.TryReadFrame(range.first - 1, out _));
            var invalid = Make(6, ticks: -1); Slots.local(invalid); Slots.local(Make(6)); Slots.local(Make(7));
            range = provider.GetAvailableFrames(); provider.TryReadFrame(range.last, out var last);
            Assert.AreEqual(5, last.runtimeFrame); Assert.That(provider.GetCapabilities().reason, Does.Contain("Dropped"));
        }
        [Test] public void RemoteThreadCopiesBeforeOriginalConsumerRestoresSampleAndDoesNotClaimUnityIdentity()
        {
            Slots.remote = s => { consumed++; s.name = "restored"; s.childs.Clear(); };
            Create();
            Assert.IsTrue(Task.Run(() => { Slots.remote(Make(30)); Slots.remote(Make(31)); }).Wait(TimeSpan.FromSeconds(5)));
            Assert.IsTrue(provider.TryReadFrame(provider.GetAvailableFrames().first, out var data));
            Assert.AreEqual(30, data.runtimeFrame); Assert.IsNull(data.sessionId); Assert.IsNull(data.targetId);
            Assert.IsNull(data.nodes[0].totalMs); Assert.AreNotEqual("restored", data.nodes[0].functionName); Assert.AreEqual(2, consumed);
        }
        [Test] public void RemoteReconnectCannotCombineEqualRuntimeFramesFromDifferentPlayers()
        {
            Create(); Slots.remote(Make(10, "previous player"));
            Slots.tcpClient = new object();
            Slots.remote(Make(10, "new player")); Slots.remote(Make(11));
            Assert.IsTrue(provider.TryReadFrame(provider.GetAvailableFrames().first, out var data));
            Assert.AreEqual(1, data.nodes.Count); Assert.AreEqual("new player", data.nodes[0].functionName);
            Assert.IsNull(data.sessionId); Assert.That(provider.GetCapabilities().reason, Does.Contain("Dropped"));
        }
        [Test] public void ExistingHistoryKeepsCompleteFramesAndDoesNotInventSessionOrRemoteTiming()
        {
            var local = Make(1); local.currentTime = 100;
            var remote = Make(2);
            var history = new List<Sample> { local, remote, Make(3) };
            var reader = new MikuHistoryReader();
            var frames = reader.Read(history, new MikuSampleReader(typeof(Sample), 20, 10), true, 10, 20, 100);
            Assert.AreEqual(2, frames.Count); Assert.AreEqual(1, reader.ExcludedFrames);
            Assert.AreEqual(1, frames[0].runtimeFrame); Assert.Greater(frames[0].nodes[0].totalMs, 0);
            Assert.IsNull(frames[0].sessionId); Assert.IsNull(frames[0].targetId); Assert.IsNull(frames[0].monotonicTimestamp);
            Assert.IsNull(frames[1].nodes[0].totalMs);
            history.Clear(); Assert.AreEqual(1, frames[0].nodes.Count);
        }
        [Test] public void StoppedHistoryIncludesLastFrameAndBoundsRecentFramesWithoutSplittingRoots()
        {
            var history = new List<Sample> { Make(1), Make(2), Make(2), Make(3) };
            var frames = new MikuHistoryReader().Read(history, new MikuSampleReader(typeof(Sample), 10, 10), false, 2, 10, 10);
            Assert.AreEqual(2, frames.Count); Assert.AreEqual(2, frames[0].runtimeFrame);
            Assert.AreEqual(2, frames[0].nodes.Count); Assert.AreEqual(3, frames[1].runtimeFrame);
            var bounded = new MikuHistoryReader().Read(history, new MikuSampleReader(typeof(Sample), 10, 10), false, 10, 10, 2);
            Assert.AreEqual(1, bounded.Count); Assert.AreEqual(3, bounded[0].runtimeFrame);
        }
        [Test] public void LiveSamplesUseRealFrameAnchorsWhenSyncIsEmitted()
        {
            Create(); bool previous = FrameSyncMarker.Enabled;
            try
            {
                FrameSyncMarker.Enabled = true; FrameSyncMarker.Emit();
                // The real runtime identity is only assigned during Play Mode. Test anchor transfer separately
                // using the same private pending DTO path, without fabricating a production provider.
                var frame = new LuaFrameData { runtimeFrame = UnityEngine.Time.frameCount, sessionId = FrameSyncMarker.RuntimeSessionId };
                typeof(MikuLuaProfilerProvider).GetMethod("ApplyAnchor", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(provider, new object[] { frame });
                Assert.IsNotNull(frame.monotonicTimestamp); Assert.AreEqual(Stopwatch.Frequency, frame.monotonicFrequency);
                Assert.AreEqual("runtime-stopwatch:" + frame.sessionId, frame.monotonicClockDomain);
            }
            finally { FrameSyncMarker.Enabled = previous; }
        }
    }
}
