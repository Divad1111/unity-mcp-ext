using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;

namespace PerformanceMCP.Editor
{
    // Main-thread, bounded snapshot of the original window's existing List<Sample>.
    public sealed class MikuHistoryReader
    {
        public int ExcludedFrames { get; private set; }
        public List<LuaFrameData> Read(IList history, MikuSampleReader reader, bool sourceActive, int maxFrames, int maxNodes, int totalNodeBudget)
        {
            ExcludedFrames = 0;
            var result = new List<LuaFrameData>(); int end = history.Count, totalNodes = 0, inspected = 0;
            while (end > 0 && result.Count < maxFrames && inspected < totalNodeBudget)
            {
                long runtime = reader.RuntimeFrame(history[end - 1]); int start = end - 1;
                while (start > 0 && reader.RuntimeFrame(history[start - 1]) == runtime && inspected + end - start < totalNodeBudget) start--;
                inspected += end - start;
                // The last live frame and a group cut by the scan budget cannot be claimed complete.
                bool cut = start > 0 && reader.RuntimeFrame(history[start - 1]) == runtime;
                if ((sourceActive && end == history.Count) || cut) { ExcludedFrames++; end = start; continue; }
                var data = new LuaFrameData { runtimeFrame = runtime, clockDomain = "miku:history:unknown" };
                bool invalid = false;
                for (int i = start; i < end; i++)
                {
                    try
                    {
                        bool local = reader.HasLocalTimestamp(history[i]);
                        var root = reader.Read(history[i], local, local ? Stopwatch.Frequency : 0);
                        if (data.nodes.Count + root.nodes.Count > maxNodes) { invalid = true; break; }
                        int offset = data.nodes.Count;
                        foreach (var node in root.nodes)
                        { node.nodeId += offset; if (node.parentId.HasValue) node.parentId += offset; data.nodes.Add(node); }
                    }
                    catch (NotSupportedException) { invalid = true; break; }
                }
                if (invalid) ExcludedFrames++;
                else if (data.nodes.Count > 0)
                {
                    if (totalNodes + data.nodes.Count > totalNodeBudget) break;
                    totalNodes += data.nodes.Count; result.Add(data);
                }
                end = start;
            }
            result.Reverse(); return result;
        }
    }
}
