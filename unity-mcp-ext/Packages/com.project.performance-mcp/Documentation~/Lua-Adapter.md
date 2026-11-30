# 接入真实 Lua Profiler

当前工程没有 Lua runtime/profiler，不能针对 Miku、XLua 或 ToLua 猜接口。默认 MissingLuaProfilerProvider 是明确不可用状态；不存在生产 Fake adapter。

项目侧单独 Editor asmdef 引用 PerformanceMCP.Runtime、PerformanceMCP.Editor 和真实 Lua 插件程序集；在 InitializeOnLoad 注册 `LuaProfilerRegistry.Register(provider)`。这种薄桥接避免基础包硬依赖任意 Lua 插件。真实运行时的采样仍由已有采集器负责，本包不调用 debug.sethook，不复制采集器或远程协议。

接入前检查窗口数据仓库、采集状态所有权、主线程/队列/远程消息、帧号和单位；先从已有缓存或事件读取。Provider 必须在主线程返回脱离原仓库的 DTO（本包再复制校验），不返回 native/window/Unity 对象。接收线程需要先把 DTO 通过原插件的主线程队列移交。

实现 `ILuaProfilerProvider`：

1. GetCapabilities 如实声明 hierarchy、timeline、selfTime、callCount、allocBytes、netMemoryDelta、sourceLocation、runtimeFrame、remotePlayer、captureControl 和 version；未知保持 false/null。
2. GetAvailableFrames 返回真实 Lua ID 范围，不把 Profiler index 或估计运行帧当作 Lua frame ID。
3. TryReadFrame 返回 ms/bytes 单位；total/self 未知为 null。allocBytes 与 netMemoryDeltaBytes 互不替代；负的净增量合法。源码只传项目相对路径及实际行号。
4. nodeId 在同一 LuaFrameData 内唯一，parentId 可回查且无环。保留 vmId/coroutineId/threadId、kind/semantics（native/匿名函数/尾调用/yield/resume/递归）信息。异步或重叠时不能用父减子推导 self。
5. 仅有真正 captureControl 才允许 StartCapture/StopCapture；`start_lua=true` 是显式开启请求。采集器已有录制只读消费，本包不停止外部拥有的 Lua 会话。
6. 本地 FrameSync 的 `FrameSyncMarker.RuntimeSessionId` 标识 Play session；在同一帧边界/原采集器保存真实 Time.frameCount，并保存同一 targetId、sessionId。`FrameSyncMarker.Emitted` 可为现有 sidecar 队列提供同步点。不要跨线程调用 UnityEngine.Time。
7. 远程 targetId 使用当前 Profiler 标识，sessionId 必须从同一 Player 的 frame metadata 或现有远程协议获得。不能将 Editor Stopwatch 与 Player 时钟直接比较；没有共同证据则保留独立帧，mappingConfidence=unmapped。

样本边界可在真实桥接处使用：

```csharp
using (CrossLanguageBoundary.EnterCSharpToLua())
{
    // 调用项目现有的真实 Lua bridge。
}
```

这只说明 Unity timeline 中的真实边界；没有共同起止时钟时不声明 sample 级一对一关系。Lua 耗时可能已在该 Unity marker 内，禁止直接加总。

验收：对同一真实函数、帧、VM、协程核对原窗口的时间、calls、GC 语义；覆盖递归、匿名/native 函数、tail call、yield/resume、丢帧和重复帧。提供真实插件源码/程序集后才能完成该插件的特定 adapter；当前未完成的是外部插件对接和真数据对照，接口与缺失场景测试已经交付。
