# 接入真实 Lua Profiler

## 已实现：项目 MikuLuaProfiler

适配源码已核查：`Assets/Editor/LuaProfiler` 的窗口/网络接收端，以及 `Assets/UnityExtends/LuaProfiler` 的 `LuaProfiler.cs`、`Sample.cs`、`LuaHookSetup.cs`。包内 `MikuLuaProfilerProvider` 通过已核实的字段签名反射接入，兼容插件在预定义程序集或自定义 asmdef 内的情况。没有插件或签名不兼容时仍为 MissingProvider，不安装模拟采集器。

操作顺序：

1.1.1 的启动配置工具为 `perf_configure_lua`。Deep Lua 为 false 时，在 Edit Mode 显式调用 `{"deep_lua":true,"local":true}`，保存原生启动配置，再开始新的 Play 会话。Miku 在 BeforeSceneLoad 安装 native/load-buffer hook，开关不能给已加载的 Lua 函数补埋点；运行中配置会被拒绝，不会自动停止游戏。能力查询中的 deepSamplingEnabled/hookInstalled/luaVmReady 给出实际前置状态，configurationControl 与 captureControl 分开声明。

1. 在目标项目安装 `v1.1.1` Git 标签（URL 见 README），或从磁盘安装本地 `package.json`。
2. 调用 `perf_get_capabilities`，确认 `lua.providerId=miku-lua-profiler`、`available=true`；这一步激活观察器，不启动采样。
3. 打开原 Miku Lua Profiler，按项目已有流程启用 Lua 深度采样/本地或远程连接。如果需要重新进入 Play 才能安装原 profiler 的 hook，按原插件流程操作。仅打开窗口不会创建 Lua VM 或开启其 hook。
4. 有真实采样后，调用 `perf_snapshot_existing(include_lua=true)` 或 `perf_start_capture(include_lua=true,start_lua=false)`；完成后通过 `perf_get_hotspots(source=lua,sort=total_ms)`、`perf_get_lua_hierarchy` 读取。

采样与所有权：

- 只观察 `LuaProfiler.m_onReceiveSample` 和 `NetWorkServer.m_onReceiveSample` 已有消费者；观察器在原回调前复制树，原回调照常执行。没有原消费者时不成为唯一消费者，避免改变样本池释放责任。
- 激活时从静态 `LuaProfilerWindow.m_TreeView.history` 回读最近完整帧，受帧数、节点和扫描预算约束；活跃来源的最后一帧暂不导入。随后观察实时回调，避免历史与实时重复计入。历史中保留正值 `currentTime` 的本地 Clone 可使用本机 Stopwatch 频率；文件/网络历史没有这个证据时耗时保持 null，运行会话和 targetId 始终不从当前连接推断。
- 原插件注册回调采用赋值而非事件；每 250 ms 检查是否被窗口重注册并恢复观察。窗口重注册到重新挂接之间可能丢样，当前无法给出这类丢样的精确数量；分析时应结合原窗口和采样覆盖。损坏历史会报告诊断，实时观察继续工作。
- 不读写原窗口聚合树，不改变插件采集状态和配置，不覆盖注册给引用/差异消息的回调。`captureControl=false`；停止 MCP 采集不会停止原 LuaProfiler。`isRecording` 由已有回调及本地 VM/远程连接状态判断，不是完整性保证。
- 网络线程仅复制普通托管对象，不调用 Unity API；缓存受锁保护，对查询返回独立 DTO。错误不会打断游戏和原回调。卸载/域重载只移除自身回调，保留窗口后续替换的消费者。
- 同来源、同会话、同真实 `Sample.frameCount` 的多个根合并为一帧，遇到下一帧才发布。空名称包仅提供边界；最后一帧没有下一帧证据时保留为未完成，不猜测。`frameId` 是缓存内单调序号，`runtimeFrame` 才是插件实际帧号；两者都不是 Unity Profiler index。
- 有界缓存最多 `maxLuaFrames` 帧，总节点预算 `max(maxSamplesPerThread,maxNodesPerFrame)`，单帧 `maxSamplesPerThread`、单树 `maxCallDepth`。超过节点限制或解析失败时整帧排除，不发布残缺树；诊断通过 capabilities.reason 和 capture warnings 暴露。已发布旧帧被覆盖后，采集器按实际范围报告缺失。

字段语义：

- 本地 `costTime` 来源是 `Stopwatch.GetTimestamp`，按实际 Frequency 换算 ms。`selfMs` 使用原 `Sample.selfCostTime`（减去已保留的子节点且钳制到 0），其精度受到原插件合并/丢弃无效样本的影响；不表示异步 span 的自耗时。
- 原插件按同名子节点合并调用，不能重建每次调用的 Timeline；`timeline=false`，`startMs=null`，VM/协程/线程标识没有证据时保留 null。函数名完整保留；`[lua]:函数,路径&line:行号` 提取相对路径和正整数行号。
- `costLuaGC` 来源为调用前后 Lua 内存差。仅未合并的本地调用（calls=1）填 `netMemoryDeltaBytes`，允许负数。`AddSample` 对合并调用的内存变化进行了正值累加，远程反序列化也会改写 GC，故这些场景净增量为 null；`allocBytes` 始终 null，绝不把它当作 GC 分配量。
- 本地实时主线程回调带实际运行会话，并仅在当前 Unity Profiler 指向 Editor 时带该 targetId，结合真实 runtimeFrame 关联 Unity。订阅实际 `FrameSyncMarker.Emitted` 的帧锚点后，才填 monotonicTimestamp、monotonicFrequency、monotonicClockDomain；与 Unity 同一帧锚点的残差可测量，缺证据时残差保持 null。没有共同身份的历史/远程数据保持 unmapped。
- 远程协议不传 Stopwatch.Frequency、运行 session 和 Unity targetId。保留层级、帧号、calls、源码，但 `totalMs/selfMs`、targetId、sessionId 为 null，因此远程数据当前可查层级，不能产生耗时热点排名。原窗口硬编码 `/10000` 不能证明目标真实时钟频率。

## 其它 Lua Profiler 的扩展契约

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

验收：对同一真实函数、帧、VM、协程核对原窗口的时间、calls、GC 语义；覆盖递归、匿名/native 函数、tail call、yield/resume、丢帧和重复帧。Miku 已有具体适配器；其它插件仍需要核实真实源码。Miku 真实运行数据的验收状态见 Validation.md。
