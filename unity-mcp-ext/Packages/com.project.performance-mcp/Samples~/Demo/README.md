# Performance Demo

Import this sample from Package Manager and open `PerformanceDemo.unity`.
Enter Play Mode yourself, then call `perf_start_capture` or record in the Profiler and call `perf_snapshot_existing`.

`PerformanceMCP.Demo.Parent` contains exactly `callsPerFrame` Child samples (default 3). The component allocates 4096 bytes plus array overhead per running frame, stalls for 20 ms every 120 runtime frames, and signals a registered worker thread. These are intentional diagnostics, not production code. GC allocation totals also include Unity and the test environment, so compare the same node/frame with the Profiler.

No Lua runtime is bundled. In a separate Demo scene with the project's real XLua runtime installed, explicitly add `XLuaDemoProbe` to run a real Lua function exactly `callsPerFrame` times per frame (default 3); each Root invokes Child 3 times, so the default expected counts are Root=3 and Child=9. The probe creates and disposes its own Demo LuaEnv. Enable the existing Miku hook according to the project's normal workflow before creating that VM. CSharpToLua boundary scopes surround the real `LuaFunction.Call`, and the Miku provider must supply the actual samples. If XLua is absent the component reports unavailable and disables itself; it never substitutes synthetic Lua samples.
