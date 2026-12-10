using System;
using NUnit.Framework;
using Newtonsoft.Json.Linq;

namespace PerformanceMCP.Editor.Tests
{
    public sealed class MikuProfilerControlTests
    {
        sealed class Settings { public bool isDeepLuaProfiler, isLocal=true, isDeepMonoProfiler=true; }
        [Test] public void EnableDeepLuaPersistsOnlyRequestedSettings()
        {
            var settings=new Settings(); int saved=0;
            MikuProfilerControl.ApplySettings(settings,true,null,false,false,()=>saved++);
            Assert.IsTrue(settings.isDeepLuaProfiler); Assert.IsTrue(settings.isLocal); Assert.IsTrue(settings.isDeepMonoProfiler); Assert.AreEqual(1,saved);
            MikuProfilerControl.ApplySettings(settings,false,false,false,false,()=>saved++);
            Assert.IsFalse(settings.isDeepLuaProfiler); Assert.IsFalse(settings.isLocal); Assert.IsTrue(settings.isDeepMonoProfiler); Assert.AreEqual(2,saved);
        }
        [Test] public void RefuseLiveOrBusyConfigurationBeforeAnyMutation()
        {
            var settings=new Settings();
            var live=Assert.Throws<PerfException>(()=>MikuProfilerControl.ApplySettings(settings,true,null,true,false,()=>Assert.Fail("Must not save live settings")));
            Assert.AreEqual("TARGET_NOT_READY",live.Code); Assert.IsFalse(settings.isDeepLuaProfiler);
            var busy=Assert.Throws<PerfException>(()=>MikuProfilerControl.ApplySettings(settings,true,null,false,true,()=>Assert.Fail("Must not save while capturing")));
            Assert.AreEqual("CAPTURE_BUSY",busy.Code); Assert.IsFalse(settings.isDeepLuaProfiler);
        }
        [Test] public void FailedPersistenceRestoresPreviousSettingValues()
        {
            var settings=new Settings();
            Assert.Throws<InvalidOperationException>(()=>MikuProfilerControl.ApplySettings(settings,true,false,false,false,()=>throw new InvalidOperationException("save failed")));
            Assert.IsFalse(settings.isDeepLuaProfiler); Assert.IsTrue(settings.isLocal);
        }
        static MikuProfilerReadiness Ready() => new MikuProfilerReadiness { configurationAvailable=true,deepLua=true,local=true,hookInstalled=true,luaVmReady=true,sampleConsumerConnected=true };
        [Test] public void FlagAloneDoesNotClaimReadyUntilHooksVmAndConsumerExist()
        {
            var ready=Ready(); MikuProfilerControl.ValidateStart(ready);
            ready.deepLua=false; var disabled=Assert.Throws<PerfException>(()=>MikuProfilerControl.ValidateStart(ready)); Assert.AreEqual("TARGET_NOT_READY",disabled.Code); StringAssert.Contains("perf_configure_lua",disabled.Message);
            ready=Ready(); ready.hookInstalled=false; var unhooked=Assert.Throws<PerfException>(()=>MikuProfilerControl.ValidateStart(ready)); StringAssert.Contains("fresh Play",unhooked.Message);
            ready=Ready(); ready.luaVmReady=false; Assert.Throws<PerfException>(()=>MikuProfilerControl.ValidateStart(ready));
            ready=Ready(); ready.sampleConsumerConnected=false; var noConsumer=Assert.Throws<PerfException>(()=>MikuProfilerControl.ValidateStart(ready)); StringAssert.Contains("window",noConsumer.Message);
        }
        [Test] public void EditorSettingDoesNotPretendToStartRemotePlayer()
        {
            var remote=Ready(); remote.local=false;
            Assert.AreEqual("UNSUPPORTED",Assert.Throws<PerfException>(()=>MikuProfilerControl.ValidateStart(remote)).Code);
            StringAssert.Contains("Player",MikuProfilerControl.Guidance(remote));
        }
        [Test] public void ConfigureRequiresAnExplicitDeepLuaArgument()
        {
            var result=PerformanceQueryService.Execute("perf_configure_lua",new JObject());
            Assert.IsFalse(result["success"].Value<bool>()); Assert.AreEqual("INVALID_ARGUMENT",result["error"]["code"].Value<string>());
            result=PerformanceQueryService.Execute("perf_configure_lua",new JObject{{"deep_lua",JValue.CreateNull()}});
            Assert.IsFalse(result["success"].Value<bool>()); Assert.AreEqual("INVALID_ARGUMENT",result["error"]["code"].Value<string>());
        }
    }
}
