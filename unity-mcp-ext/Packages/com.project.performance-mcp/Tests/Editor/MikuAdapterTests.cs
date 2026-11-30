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
    }
}
