using System;
using System.Collections.Generic;
using System.Reflection;

namespace PerformanceMCP.Editor
{
    // Reads the inspected Miku Sample schema without depending on Assembly-CSharp or pooling live nodes.
    public sealed class MikuSampleReader
    {
        readonly FieldInfo name, calls, frame, cost, memory, children;
        readonly FieldInfo timestamp;
        readonly PropertyInfo childCount, childItem, selfCost;
        readonly int maxNodes, maxDepth;
        readonly string projectRoot;

        public MikuSampleReader(Type sampleType, int maxNodes, int maxDepth) : this(sampleType, maxNodes, maxDepth, null) { }
        public MikuSampleReader(Type sampleType, int maxNodes, int maxDepth, string projectRoot)
        {
            this.maxNodes = Math.Max(1, maxNodes); this.maxDepth = Math.Max(1, maxDepth);
            this.projectRoot = (projectRoot ?? System.IO.Path.GetFullPath(System.IO.Path.Combine(UnityEngine.Application.dataPath, ".."))).Replace('\\', '/').TrimEnd('/');
            name = Field(sampleType, "name", typeof(string));
            calls = Field(sampleType, "calls", typeof(int));
            frame = Field(sampleType, "frameCount", typeof(int));
            cost = Field(sampleType, "costTime", typeof(int));
            memory = Field(sampleType, "costLuaGC", typeof(int));
            timestamp = sampleType.GetField("currentTime");
            children = sampleType.GetField("childs") ?? throw new NotSupportedException("Miku Sample.childs missing");
            childCount = children.FieldType.GetProperty("Count");
            childItem = children.FieldType.GetProperty("Item", new[] { typeof(int) });
            selfCost = sampleType.GetProperty("selfCostTime");
            if (childCount?.PropertyType != typeof(int) || childItem == null || selfCost?.PropertyType != typeof(int))
                throw new NotSupportedException("Miku sample collection/selfCostTime schema differs from the inspected version");
        }

        static FieldInfo Field(Type type, string key, Type expected)
        {
            var field = type.GetField(key);
            if (field?.FieldType != expected) throw new NotSupportedException("Miku Sample." + key + " schema mismatch");
            return field;
        }

        public LuaFrameData Read(object sample, bool local, long tickFrequency)
        {
            if (sample == null) throw new ArgumentNullException(nameof(sample));
            var result = new LuaFrameData { runtimeFrame = (int)frame.GetValue(sample) };
            // Empty samples are frame-boundary packets, not functions.
            if (string.IsNullOrEmpty((string)name.GetValue(sample))) return result;
            var seen = new HashSet<object>();
            var stack = new Stack<Tuple<object, int?, int>>();
            stack.Push(Tuple.Create(sample, (int?)null, 0));
            while (stack.Count > 0)
            {
                var entry = stack.Pop(); var value = entry.Item1;
                if (!seen.Add(value)) throw new NotSupportedException("Cyclic/shared Miku Sample tree");
                if (entry.Item3 >= maxDepth || result.nodes.Count >= maxNodes)
                    throw new NotSupportedException("Miku sample exceeds configured node/depth budget");
                int ticks = (int)cost.GetValue(value), count = (int)calls.GetValue(value);
                if (ticks < 0 || count < 0) throw new NotSupportedException("Miku timing/call count overflow");
                string label = (string)name.GetValue(value) ?? "";
                var node = new LuaFunctionNode { nodeId = result.nodes.Count, parentId = entry.Item2,
                    functionName = label, callCount = count, kind = label.StartsWith("[lua]:", StringComparison.Ordinal) ? "Lua" : null,
                    totalMs = tickFrequency > 0 ? (double?)((double)ticks * 1000 / tickFrequency) : null,
                    // AddSample clamps negative deltas on merged calls; the remote deserializer also rewrites GC.
                    netMemoryDeltaBytes = local && count == 1 ? (long?)(int)memory.GetValue(value) : null,
                    semantics = "Miku merged hierarchy; self time reported by Sample.selfCostTime; alloc/timeline unknown; memory delta only for unmerged local calls" };
                // The collector merges children and discards invalid samples: use its own self-time semantics.
                int self = (int)selfCost.GetValue(value);
                if (tickFrequency > 0 && self >= 0) node.selfMs = (double)self * 1000 / tickFrequency;
                ParseLocation(label, node);
                result.nodes.Add(node);
                var list = children.GetValue(value);
                int size = (int)childCount.GetValue(list);
                if (size < 0 || size > maxNodes - result.nodes.Count - stack.Count)
                    throw new NotSupportedException("Miku child count exceeds remaining tree budget");
                for (int i = size - 1; i >= 0; i--)
                    stack.Push(Tuple.Create(childItem.GetValue(list, new object[] { i }), (int?)node.nodeId, entry.Item3 + 1));
            }
            return result;
        }

        public long RuntimeFrame(object sample) => (int)frame.GetValue(sample);
        // The inspected local Clone retains currentTime; network/file deserialization does not transmit it.
        public bool HasLocalTimestamp(object sample) => timestamp?.FieldType == typeof(long) && (long)timestamp.GetValue(sample) > 0;

        void ParseLocation(string label, LuaFunctionNode node)
        {
            if (!label.StartsWith("[lua]:", StringComparison.Ordinal)) return;
            int comma = label.IndexOf(','), suffix = label.LastIndexOf("&line:", StringComparison.Ordinal);
            if (comma < 0 || suffix <= comma || !int.TryParse(label.Substring(suffix + 6), out int line) || line < 1) return;
            string path = label.Substring(comma + 1, suffix - comma - 1).Trim().Replace('\\', '/').TrimStart('@');
            node.line = line;
            var comparison = projectRoot.Contains(":") || projectRoot.StartsWith("//", StringComparison.Ordinal) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (path.StartsWith(projectRoot + "/", comparison)) path = path.Substring(projectRoot.Length + 1);
            if (string.IsNullOrEmpty(path) || path.StartsWith("/", StringComparison.Ordinal) || path.Contains(":") || Array.IndexOf(path.Split('/'), "..") >= 0) return;
            node.sourcePath = path; node.line = line;
        }
    }
}
