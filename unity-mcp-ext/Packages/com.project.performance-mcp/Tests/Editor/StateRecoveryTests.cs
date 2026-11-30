using System.Collections.Generic;
using System.Collections;
using NUnit.Framework;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine.Profiling;
using UnityEngine.TestTools;

namespace PerformanceMCP.Editor.Tests
{
    public sealed class StateRecoveryTests
    {
        [UnityTest, Timeout(30000)] public IEnumerator RealDomainReloadRestoresActiveProfilerJournal()
        {
            if(Profiler.enabled || ProfilerDriver.enabled) Assert.Ignore("Requires idle Profiler");
            // Initialize the recovery subscriber before creating a live journal.
            Assert.IsNotNull(CaptureCoordinator.Store);
            SessionState.SetBool("PerformanceMCP.Test.PreviousCpu",Profiler.GetAreaEnabled(ProfilerArea.CPU));
            var guard=new ProfilerStateGuard(null);
            Assert.IsTrue(Profiler.enabled);
            EditorUtility.RequestScriptReload();
            yield return new WaitForDomainReload();
            Assert.IsFalse(Profiler.enabled); Assert.IsFalse(ProfilerDriver.enabled);
            Assert.AreEqual(SessionState.GetBool("PerformanceMCP.Test.PreviousCpu",false),Profiler.GetAreaEnabled(ProfilerArea.CPU));
            Assert.IsFalse(FrameSyncMarker.Enabled);
            Assert.IsFalse(System.IO.File.Exists("Library/PerformanceMCP/profiler-state.json"));
            SessionState.EraseBool("PerformanceMCP.Test.PreviousCpu");
        }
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
