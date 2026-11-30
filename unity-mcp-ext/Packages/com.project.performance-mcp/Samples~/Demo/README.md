# Performance Demo

Import this sample from Package Manager and open `PerformanceDemo.unity`.
Enter Play Mode yourself, then call `perf_start_capture` or record in the Profiler and call `perf_snapshot_existing`.

`PerformanceMCP.Demo.Parent` contains exactly `callsPerFrame` Child samples (default 3). The component allocates 4096 bytes plus array overhead per running frame, stalls for 20 ms every 120 runtime frames, and signals a registered worker thread. These are intentional diagnostics, not production code. GC allocation totals also include Unity and the test environment, so compare the same node/frame with the Profiler.

No Lua runtime is bundled. Register the project's real provider and invoke its real function from the demo to check Lua counts. Do not substitute synthetic Lua samples in a production provider.
