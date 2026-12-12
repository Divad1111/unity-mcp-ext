# Unity Performance MCP

Unity 2022.3 的 Profiler 数据读取与受控采集扩展。通过现有 MCP for Unity 的 attribute 自定义工具注册，提供 21 个 `perf_*` 工具。运行时程序集不引用 UnityEditor、MCP 或 Newtonsoft.Json；Editor 核心可以在没有 MCP 的工程编译，工具程序集仅在检测到 `com.coplaydev.unity-mcp >= 10.0.0` 时启用。

1.2.0 新增 4 个可选 `netmsg_*` 工具，查询项目已有 Honor 网络日志。二进制解析、条件匹配、文本计数与分组聚合在 Unity 本地完成；默认只返回计数，批量详情仅处理显式指定的记录 ID。使用正文查询需同时更新两个 Honor 模块，接入桥接、参数和准确性口径见 [Network-Logs.md](Documentation~/Network-Logs.md)。

## 安装

当前版本 **1.2.0**。推荐在 Package Manager → Add package from Git URL 输入：

```text
https://github.com/Divad1111/unity-mcp-ext.git?path=/unity-mcp-ext/Packages/com.project.performance-mcp#v1.2.0
```

更新旧工程时，把 manifest 中旧 URL 改为上面的带标签 URL，等待 Unity 更新 `packages-lock.json`。Git 依赖按提交锁定，不会因为仓库内 `package.json` 版本改变而自动升级。详见 [Unity Git dependencies](https://docs.unity3d.com/2022.3/Documentation/Manual/upm-git.html#git-locks)。`perf_get_capabilities.data.packageVersion` 直接读取实际安装包版本，可用于确认更新结果。

1. 用 Unity 2022.3.62f2 打开本仓库 `unity-mcp-ext/` 工程。manifest 已固定 `com.coplaydev.unity-mcp` 10.3.0，commit `81542a7e86292b5c4c21b1782c5af23b567f45ce`；等待包解析和脚本编译。
2. 其它工程在 Package Manager → Add package from disk 选择本包的 `package.json`，并安装 MCP for Unity。无需改写上游源码或添加 Python tool。
3. 按上游说明连接现有 MCP Server，选择正确的 Unity 实例。重新连接客户端，使其重新发现 `perf_get_capabilities` 等工具。
4. 客户端无法展示动态工具时，使用上游 `execute_custom_tool`：`{"tool_name":"perf_get_capabilities","parameters":{}}`。上游 CLI 亦支持 `unity-mcp editor custom-tool "perf_get_capabilities"`。

本包不自动安装或启动 Python Server，不改客户端全局配置。上游同时提供的计数器、对象内存、Memory Profiler 快照和 Frame Debugger 继续通过 `manage_profiler` 使用；基准采集期间禁止开启 Frame Debugger。不要在本包采集期间调用上游 start/stop/set_areas；检测到外部状态改变时本包结束采集并恢复已改变状态。

## 首选读取已有数据

依次调用：

```json
{"tool":"perf_get_capabilities","parameters":{}}
{"tool":"perf_snapshot_existing","parameters":{"include_lua":true}}
{"tool":"perf_get_status","parameters":{"job_id":"上一步的 jobId"}}
{"tool":"perf_get_summary","parameters":{"capture_id":"上一步的 captureId"}}
{"tool":"perf_get_hotspots","parameters":{"capture_id":"...","source":"unity","sort":"self_ms","page_size":20}}
{"tool":"perf_get_frames","parameters":{"capture_id":"...","sort":"frame_ms","page_size":10}}
```

示例中的 `tool`/`parameters` 是调用说明，不是另建的 MCP 路由。对实际工具传入 `parameters` 内的参数即可。默认快照最近最多 300 个稳定帧；可提供 `start_frame`、`end_frame`（闭区间）。快照不要求 Play Mode，不清空历史，不停止外部录制；没有数据返回 `NO_DATA`。录制期间不读取最新的潜在未完成帧。

`perf_get_frames` 返回每帧 `threads` 中的 name/group/role/threadId，按实际名字识别 Main/Render Thread；不能假定 thread index=0。将 exact `threadId` 和 Profiler `frameIndex` 传给 Hierarchy/Timeline。根节点查询省略 `parent_id`，展开时传该层 `nodeId`。nodeId 只在同一 capture/frame/thread/view 内有效。

## 明确请求新采集

先手动进入 Play Mode；本包不会切换。调用：

```json
{"frame_limit":300,"duration_seconds":10,"include_lua":true,"start_lua":false,"archive_raw":false,"conditions":{"warmup":"完成场景加载后 120 帧","revision":"版本号"}}
```

`perf_start_capture` 返回 captureId/jobId，300 个运行帧或 10 秒任一先到即停止，再轮询至终态。可用 `perf_stop_capture` 提前停止，或 `perf_cancel_job` 取消。插件只控制自己开启的录制；已有手动录制返回 `CAPTURE_BUSY`，可用只读快照。

本地采集在 PostLateUpdate 注入一个固定 FrameSync marker 与数值 frame metadata。停止时移除。Domain Reload、退出 Play Mode、退出 Editor 都尝试恢复 enabled、receiver、CPU area、callstacks、binary logging、logFile 和 Deep Profile；恢复失败的诊断保留于 warnings/journal。正常未采集时不挂逐帧重逻辑。

默认上限：1800 帧、60 秒、每会话 512 MiB；有界 writer 队列 8 帧；每线程 50000 节点，每帧 100000 节点；Editor update 预算 4 ms，在原生线程视图之间让出执行。单个 native API/线程复制不能硬抢占，极大单线程仍可能超过预算。`PerformanceSettings.instance` 可在项目 Editor 代码中调整并 `SaveSettings()`，保存至 `ProjectSettings/PerformanceMCP.asset`。长采集显式增大帧数、时长和 Lua 缓存上限；磁盘/节点预算与丢失报告仍然生效。不会自动删除历史。

配置界面：**Edit → Project Settings → Performance MCP**。这里可调整长采集的帧数、时长、磁盘预算、节点预算、Lua 帧数和 update 预算；采集期间禁用编辑。

## Lua 接入

**Deep Lua=false 时先配置，再进入 Play。** 1.1.1 新增 `perf_configure_lua({"deep_lua":true,"local":true})`，只能在没有活动采集的 Edit Mode 调用。它保存 Miku 原生设置，不自动切换 Play、不热挂 Hook、不重建业务 VM。然后打开原 Lua Profiler 窗口，正常进入 Play 并加载游戏 Lua VM。

`perf_get_capabilities` 会返回 `configurationControl`、`deepSamplingEnabled`、`hookInstalled`、`luaVmReady`、`requiresPlayModeRestart`。`start_lua=true` 对 Miku 会检查真实前置状态；关闭深采样、未安装 Hook、VM 未创建、窗口未接收时返回明确错误，避免继续空采。Miku 的采样生命周期仍由原插件管理，`captureControl=false` 与配置能力相互独立。

已内置针对项目实际 MikuLuaProfiler 源码的只读适配器，无需新增 asmdef 引用或修改插件。首次查询能力时自动检测并注册，providerId 为 `miku-lua-profiler`。会先从原窗口 `history` 回读有界的已有采样，再观察新样本。历史数据没有运行身份时保持 unmapped；仅有可证实的本地 ticks 才换算耗时。以 `include_lua=true` 快照或采集，以 `source=lua` 查询热点。

适配器保留原窗口接收回调，在样本被修改/归还池前复制完整树；采样读取不启动或停止原生采样，`captureControl=false`；启动设置通过显式 `perf_configure_lua` 配置。本地 ticks 按实际 `Stopwatch.Frequency` 转为 ms；分配量和 Timeline 未知；远程协议缺少时钟频率与身份，远程时间、Unity 帧映射保持未知。无真实 Lua 数据时查询仍明确报错。插件缺失/源码签名不符时保留 MissingProvider。详见 [Lua-Adapter.md](Documentation~/Lua-Adapter.md)。

## Timeline、对比、真机与导出

`perf_get_cpu_timeline` 支持时间区间与分页，时间是目标 Profiler 时钟域，`startMs` 相对当前线程 frame start，`startNs` 为目标原始时间戳。`perf_get_wait_analysis` 展示等待/跨语言边界 marker 和 Unity flow ID 证据；无证据时 cause=null。等待 marker 不能独立证明 GPU 瓶颈。`CrossLanguageBoundary` 可用于项目侧真实 C#/Lua bridge；仅启用开发环境，并不自动提供 sample 级跨语言映射。

本地 `record-new` 且 `include_lua=true` 时，会在采集生命周期内为项目现有 `LuaUpdater` 的 Update/LateUpdate/FixedUpdate 等已初始化委托增加真实 `CSharpToLua` marker，停止/取消/reload 后恢复；不改业务脚本。其它调用入口和 LuaToCSharp 仍使用显式边界埋点。`summary.counters` 提供按名称/单位/目标域分组的计数器分布与缺失帧数。同步残差使用同一帧锚点、相同时钟域和频率计算绝对差；无时钟证据保留 null 并给出原因，summary 同时提供残差分布和未映射帧数。

`perf_compare_captures` 提供绝对/百分比变化和可比性警告；`perf_check_regression` 默认阈值为超过 5% 且增加 0.1 ms，条件不明/不一致或数据不足给 `inconclusive`，不误报通过。必须在同设备、场景、画质、分辨率、帧率设置、预热和采集配置下比较，conditions 支持记录 warmup/revision 等。CPU 主线程、渲染线程及 Lua 耗时不能直接相加。

用 Unity 自己的 Profiler/Player Connection 连接 Development Player，或 `perf_list_targets` 后显式 `perf_connect_target(confirm=true)`。本包不另建远程采集协议。远程 counters、GC、GPU 取决于目标是否录入；Editor 的硬件/帧率设置不会冒充远程设置，需填真实 conditions。Editor/Player 时钟不直接比较。远程采集支持 JSON；原始数据用 Unity 自身保存后导入。

把 Unity 保存的 `.raw` 放在 `Library/PerformanceMCP/Imports/`，`perf_import_raw` 传相对 path，并显式 `confirm_replace_history=true`。这会替换 Profiler 当前历史；导入使用核实的 Unity `LoadProfile(string,bool)`，不解析私有二进制。随后生成不可变快照并后台保留原文件。

`perf_export_capture(format=json/raw)` 返回后台 jobId。轮询后得到项目相对路径、SHA-256 与字节数。目录固定在 `Library/PerformanceMCP/Exports/`；不存在原文件时 raw 返回明确失败，不伪造 raw。`archive_raw=true` 为本地新采集启用 Unity 的原生 binary logger。所有导出采用唯一名称；拒绝路径穿越、绝对路径与 junction/symlink，不覆盖用户已有文件。

## 数据语义与限制

- schemaVersion=1；工具参数 snake_case，响应 DTO camelCase；时间 ms、分配 bytes。未知字段 null，GPU 无效时间不会作为 0 ms。
- nearest-rank 百分位；FPS 来自连续 Profiler frame start 的真实间隔均值；仅有 main-thread 时间时 FPS=null。无效帧不进分母，热点未出现的有效帧计 0，并另列活跃帧均值。
- 热点按线程 + 完整调用路径聚合，保留最多 64 条证据。递归层级分开，inclusive 不跨层相加。热点存在缺失/截断时必须结合 coverage 和 warnings 解读。
- GC 使用 numeric Hierarchy bytes 和实际分配 counter；Lua alloc 与 netMemoryDelta 分开。没有可靠时间定义不推导 self time。
- 帧关联要求同 target、runtime session 和真实 runtimeFrame；支持延迟到达的 Lua 样本，重复/缺失保持 unmapped/ambiguous。残差没有可比时钟证据时为 null。没有 runtime frame 的两个来源仍可独立查询。
- 游标签名绑定 capture 与查询条件；默认 50、最大 200；64 KiB 响应预算；单节点过大标记 truncated，可通过 JSON 导出完整获取。游标在 Domain Reload 后失效。
- Profiler marker 不一定是 C# 方法；没有源码证据时 sourcePath/line=null，不猜测调用源文件。详细 GPU shader/pass 分析与 Lua 分配堆栈必须由真实平台/provider 提供。
- 分批复制和后台 JSON/排序/IO 会产生额外开销，采集内标记 `PerformanceMCP.Copy`，结果明确 includesPluginOverhead=true。无 0GC/零开销承诺。
- 存储位于 `Library/PerformanceMCP/Captures/<id>/`：metadata、frames/unity_samples/lua_samples/index JSONL、summary、hotspots 和可选 unity.raw。终态后才允许查询；进程异常终止保留已提交 index，summary 可能不可用。
- 本包不执行任意代码，不修改业务代码，不上传数据。上游其它高权限工具仍受客户端权限控制；本包的只读查询无法限制它们。

## 验证

Package Manager 导入 Performance Demo，或通过 Unity Test Runner 运行 Editor 和 Runtime Tests。示例工程 manifest 已将本包列入 testables。运行批处理时使用 `-runTests -testPlatform EditMode` / `PlayMode`，不要同时加 `-quit`；测试结束后 Test Runner 会退出。

实际本机环境、自动化结果和人工验收限制记录于 [Validation.md](Documentation~/Validation.md)，开发前核查记录见 [Environment.md](Documentation~/Environment.md)，接口语义见 [API.md](Documentation~/API.md)，完整参数定义见 [tools.json](Documentation~/tools.json)。仓库根目录的 `scripts/Test-PerformanceMCP.ps1` 可在独立验证工程中重跑测试。
