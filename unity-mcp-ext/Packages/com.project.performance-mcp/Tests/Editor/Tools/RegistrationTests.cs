using System.Linq;
using MCPForUnity.Editor.Services;
using MCPForUnity.Editor.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace PerformanceMCP.Editor.Tests
{
    public sealed class RegistrationTests
    {
        [Test] public void DiscoversAllFourReadOnlyNetworkLogTools()
        {
            var tools = new ToolDiscoveryService().DiscoverAllTools().Where(t => t.Name.StartsWith("netmsg_")).ToArray();
            Assert.AreEqual(4, tools.Length);
            Assert.IsTrue(tools.Single(t => t.Name == "netmsg_get_log_detail").Parameters.Any(p => p.Name == "record_ids"));
            Assert.IsTrue(tools.Single(t => t.Name == "netmsg_query_logs").Parameters.Any(p => p.Name == "filter"));
            CommandRegistry.Initialize();
            foreach (var tool in tools) Assert.IsNotNull(CommandRegistry.GetHandler(tool.Name));
            var status = (JObject)CommandRegistry.GetHandler("netmsg_get_status")(new JObject());
            Assert.IsTrue(status["success"].Value<bool>());
            Assert.IsNotNull(status["data"]["sources"]);
        }
        [Test] public void UpstreamDiscoversAndInvokesAllTwentyOneTools()
        {
            var tools = new ToolDiscoveryService().DiscoverAllTools().Where(t=>t.Name.StartsWith("perf_")).ToArray();
            Assert.AreEqual(21,tools.Length);
            Assert.IsTrue(tools.Single(t=>t.Name=="perf_configure_lua").Parameters.Any(p=>p.Name=="deep_lua"));
            Assert.AreEqual("object",tools.Single(t=>t.Name=="perf_start_capture").Parameters.Single(p=>p.Name=="conditions").Type);
            CommandRegistry.Initialize();
            foreach (var tool in tools)
            {
                var handler=CommandRegistry.GetHandler(tool.Name);
                Assert.IsNotNull(handler,tool.Name);
                // Exercise every registered entry point with bounded, non-mutating arguments.
                // Read-only listing/capabilities succeed; mutation/query handlers reject invalid IDs/limits.
                var routed=handler(new JObject { ["capture_id"]="invalid",["job_id"]="invalid",["frame_limit"]=-1,["start_frame"]=-1,["page_size"]=1 });
                Assert.IsInstanceOf<JObject>(routed,tool.Name);
                Assert.AreEqual(1,((JObject)routed)["schemaVersion"].Value<int>(),tool.Name);
                Assert.AreEqual(JTokenType.Boolean,((JObject)routed)["success"].Type,tool.Name);
            }
            var result = (JObject)CommandRegistry.GetHandler("perf_get_capabilities")(new JObject());
            Assert.IsTrue(result["success"].Value<bool>()); Assert.AreEqual(1,result["schemaVersion"].Value<int>());
        }
        [Test] public void InvalidCallsReturnStructuredErrors()
        {
            var r=PerformanceQueryService.Execute("perf_get_summary",new JObject());
            Assert.IsFalse(r["success"].Value<bool>()); Assert.AreEqual("INVALID_ARGUMENT",r["error"]["code"].Value<string>());
        }
    }
}
