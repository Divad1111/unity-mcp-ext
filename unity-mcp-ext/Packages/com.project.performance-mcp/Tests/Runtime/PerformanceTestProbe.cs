using System;
using Unity.Profiling;
using UnityEngine;

namespace PerformanceMCP.Tests
{
    public sealed class PerformanceTestProbe : MonoBehaviour
    {
        static readonly ProfilerMarker Parent = new ProfilerMarker("PerformanceMCP.Test.Parent");
        static readonly ProfilerMarker Child = new ProfilerMarker("PerformanceMCP.Test.Child");
        public static int ticks;
        static byte[] sink;
        void Update()
        {
            using (Parent.Auto())
            {
                for (int i = 0; i < 3; i++) using (Child.Auto()) { sink = new byte[1024]; sink[0] = (byte)i; }
                ticks++;
            }
        }
    }
}
