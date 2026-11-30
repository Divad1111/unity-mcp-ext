using System.Collections.Generic;
using NUnit.Framework;
using UnityEditorInternal;
using UnityEngine.Profiling;

namespace PerformanceMCP.Editor.Tests
{
    public sealed class StateRecoveryTests
    {
        [Test] public void PersistedJournalRestoresOnlyChangedState()
        {
            if(Profiler.enabled || ProfilerDriver.enabled) Assert.Ignore("Requires idle Profiler");
            bool cpu=Profiler.GetAreaEnabled(ProfilerArea.CPU),receiverCpu=ProfilerDriver.IsAreaEnabled(ProfilerArea.CPU);
            bool callstacks=Profiler.enableAllocationCallstacks,deep=ProfilerDriver.deepProfiling;
            var mode=ProfilerDriver.memoryRecordMode;
            var guard=new ProfilerStateGuard(null);var warnings=new List<string>();
            try
            {
                Assert.IsTrue(Profiler.enabled);Assert.IsTrue(ProfilerDriver.enabled);
                Assert.AreEqual(ProfilerMemoryRecordMode.None,ProfilerDriver.memoryRecordMode);
                ProfilerStateGuard.Recover(warnings);
                Assert.IsFalse(Profiler.enabled);Assert.IsFalse(ProfilerDriver.enabled);
                Assert.AreEqual(cpu,Profiler.GetAreaEnabled(ProfilerArea.CPU));Assert.AreEqual(receiverCpu,ProfilerDriver.IsAreaEnabled(ProfilerArea.CPU));
                Assert.AreEqual(callstacks,Profiler.enableAllocationCallstacks);Assert.AreEqual(mode,ProfilerDriver.memoryRecordMode);Assert.AreEqual(deep,ProfilerDriver.deepProfiling);
                Assert.IsEmpty(warnings);
            }
            finally { guard.Restore(warnings); }
        }
    }
}
