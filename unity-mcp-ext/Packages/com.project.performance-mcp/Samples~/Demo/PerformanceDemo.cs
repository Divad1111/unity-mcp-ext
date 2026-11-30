using System;
using System.Threading;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Profiling;

namespace PerformanceMCP.Demo
{
    public sealed class PerformanceDemo : MonoBehaviour
    {
        public int callsPerFrame = 3;
        public int allocationBytes = 4096;
        public int stallEveryFrames = 120;
        public int stallMilliseconds = 20;
        public bool workerThread = true;
        static readonly ProfilerMarker Parent = new ProfilerMarker("PerformanceMCP.Demo.Parent");
        static readonly ProfilerMarker Child = new ProfilerMarker("PerformanceMCP.Demo.Child");
        static readonly ProfilerMarker Worker = new ProfilerMarker("PerformanceMCP.Demo.Worker");
        static readonly ProfilerMarker Stall = new ProfilerMarker("PerformanceMCP.Demo.Stall");
        byte[] allocation;
        double sink;
        Thread thread;
        AutoResetEvent signal;
        volatile bool stop;
        void OnEnable()
        {
            if (!Application.isPlaying || !workerThread) return;
            stop = false; signal = new AutoResetEvent(false);
            thread = new Thread(Work) { IsBackground = true, Name = "Performance MCP Demo" }; thread.Start();
        }
        void Update()
        {
            using (Parent.Auto())
            {
                for (int i=0;i<Mathf.Clamp(callsPerFrame,0,100);i++)
                    using (Child.Auto()) { for(int j=0;j<1000;j++) sink += Math.Sqrt(j+1); }
                if(allocationBytes>0) allocation=new byte[Mathf.Clamp(allocationBytes,1,1024*1024)];
                if(stallEveryFrames>0 && Time.frameCount%stallEveryFrames==0)
                    using(Stall.Auto()) Thread.Sleep(Mathf.Clamp(stallMilliseconds,0,100));
                signal?.Set();
            }
        }
        void Work()
        {
            Profiler.BeginThreadProfiling("PerformanceMCP.Demo","Demo Worker");
            try { while(!stop) { signal.WaitOne(); if(stop) break; using(Worker.Auto()) Thread.SpinWait(20000); } }
            finally { Profiler.EndThreadProfiling(); }
        }
        void OnDisable()
        {
            stop=true; signal?.Set();
            if(thread!=null && thread.Join(1000)) { thread=null; signal.Dispose(); signal=null; }
        }
    }
}
