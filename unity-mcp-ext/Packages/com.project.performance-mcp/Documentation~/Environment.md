# Phase 0 核查记录（2026-11-30）

工作工程：`F:/OpenSource/unity-mcp-ext/unity-mcp-ext`。

- `ProjectSettings/ProjectVersion.txt`：Unity 2022.3.62f2 (7670c08855a9)。本机 Editor 路径 `C:/Program Files/Unity 2022.3.62f2/Editor/Unity.exe`，Windows Editor 可用。
- 原始 manifest/PackageCache 无 CoplayDev MCP，无 Lua Profiler/runtime。Assets/Packages 搜索 LuaProfiler、Miku、LuaProfilerWindow、LuaEnv、XLua、ToLua、Profiler.BeginSample 未命中。没有读取或修改其它工程的业务代码。
- 核查官方 main 源码，固定 commit `81542a7e86292b5c4c21b1782c5af23b567f45ce`，`MCPForUnity/package.json` 10.3.0。clone 默认分支实际为 beta，因此显式切换 main 后核查，未将 beta 当作安装基线。
- 实际 asmdef：`MCPForUnity.Editor`、`MCPForUnity.Runtime`；JSON 为 `com.unity.nuget.newtonsoft-json` 3.0.2 / `Newtonsoft.Json.dll`。本包 Tools 单独 asmdef 引用真实 Editor 程序集，Runtime 不依赖它。
- `CommandRegistry` 和 `ToolDiscoveryService` 都以 `TypeCache.GetTypesWithAttribute<McpForUnityToolAttribute>()` 发现工具；无 Assets 路径过滤，支持独立 UPM。同步 handler 为 `public static object HandleCommand(JObject)`，参数来自 nested Parameters + ToolParameter，AutoRegister 默认 true。本包任务立即返回 jobId，由独立 status 查询轮询，不持有跨 reload 的未完成 MCP 请求。
- `SessionOps` 确认原生 profiler start/stop/areas 直接改 UnityEngine Profiler，无外部锁 API；本包不会改该源码。自己的 guard 管理 Editor receiver 与 Profiler 状态，拒绝外部已在录制，并监控后续变化。无法对所有外部代码强制加全局锁。
- Unity 2022.3 reference source 与实际 Editor 编译核实 GetHierarchyFrameDataView、GetRawFrameDataView、GetItemColumnDataAsDouble、columnCalls/columnGcMemory、frameStartTimeNs、sample metadata、flow events、GetFrameMetaData<T>、ProfilerFrameDataIterator.GetThreadCount。
- 核实 `ProfilerDriver.LoadProfile(string,bool)`、GetAvailableProfilers、GetConnectionIdentifier、connectedProfiler 的精确签名。变动风险较高的连接/导入入口仍按签名反射探测，缺失则 UNSUPPORTED。
- 固定名称 FrameSync marker 配合 `Profiler.EmitFrameMetaData(Guid,int,Array)` 数值 frame metadata。NativeArray 从 FrameDataView 借用，随 view 释放，不另 Dispose、不缓存 native handles。无需猜测 marker 泛型 metadata 支持情况。

官方参考：

- [Custom tools](https://coplaydev.github.io/unity-mcp/guides/custom-tools)
- [Pinned upstream](https://github.com/CoplayDev/unity-mcp/tree/81542a7e86292b5c4c21b1782c5af23b567f45ce)
- [Unity 2022.3 reference source](https://github.com/Unity-Technologies/UnityCsReference/tree/2022.3/Modules/ProfilerEditor/Public)
- [HierarchyFrameDataView](https://docs.unity3d.com/2022.3/Documentation/ScriptReference/Profiling.HierarchyFrameDataView.html)
- [RawFrameDataView](https://docs.unity3d.com/2022.3/Documentation/ScriptReference/Profiling.RawFrameDataView.html)

本核查不意味着已经获得真实 Lua provider、远程设备、macOS Editor 或全部 GPU 指标；这些需要在实际目标上验收。
