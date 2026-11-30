# Unity Performance MCP — Codex 开发设计文档

版本：1.0｜核查日期：2026-11-30｜目标环境：Unity 2022.x（以 2022.3 LTS 为基线）、Windows/macOS Editor、现有 CoplayDev/unity-mcp。

## 0. 给 Codex 的执行指令

按照本文在现有 Unity 工程中开发独立 UPM Package `com.project.performance-mcp`（包名可按项目命名规范调整）。目标是让 AI 读取 Unity Profiler 和现有 Lua Profiler 的真实采样，自动定位性能瓶颈，并支持优化前后对比。优先读取已有 Profiler 数据，再实现受控采集。不要新建 MCP Server，不要修改上游 unity-mcp 源码，不要自动修改业务代码。先检查实际安装的 Unity 与 MCP 版本、Lua Profiler 源码及程序集引用；记录发现结果，按阶段实现、编译和测试。若 Lua Profiler 缺失或接口无法确认，返回明确的不可用状态，完成 Unity 部分，不得伪造 Lua 数据。

## 1. 上游能力与开发边界

已核查官方生成的工具文档与 main 分支 `Server/src/services/tools/manage_profiler.py`。该 Python 入口有明确的 action 白名单：

| 能力 | 现有 action | 处理方式 |
|---|---|---|
| 采集控制、模块 | profiler_start / profiler_stop / profiler_status / profiler_set_areas | 复用；由统一采集协调器处理状态所有权 |
| CPU/GPU 帧计时 | get_frame_timing | 复用，不能当作完整历史帧序列 |
| 性能计数器 | get_counters | 复用单帧查询；跨帧采集需要扩展 |
| 对象内存 | get_object_memory | 复用 |
| 内存快照 | memory_take_snapshot / memory_list_snapshots / memory_compare_snapshots | 复用；依赖 Memory Profiler 包 |
| Frame Debugger | frame_debugger_enable / frame_debugger_disable / frame_debugger_get_events | 复用；独立诊断，不能在基准采集中开启 |
| CPU 调用树、Timeline、多帧热点 | 无专用 action | 新增 |
| Lua Profiler 数据、帧关联 | 无专用 action | 新增 |

现有 profiler_start 支持 .raw 文件及分配调用栈配置，但无直接读取该文件中完整函数树的 MCP action。execute_code 可用于验证 API，不作为正式产品的数据通道。上游支持 C# attribute 自定义工具，优先走动态注册；若客户端不展示动态工具，则根据本地版本使用其 `execute_custom_tool` 包装入口。不要添加未经验证的 action 到 manage_profiler。

## 2. 功能范围与架构

```mermaid
flowchart TD
    A[Codex / Cursor] --> B[现有 MCP Server]
    B --> C[现有 Unity MCP Plugin]
    C --> D[原生 manage_profiler]
    C --> E[Performance MCP Custom Tools]
    E --> F[Capture Coordinator / Query Service]
    F --> G[Unity Profiler Reader]
    F --> H[Lua Profiler Adapter]
    F --> I[Frame Correlation / Aggregation]
    I --> J[Capture Store]
```

P0：读取现有 CPU Profiler 帧、线程、Hierarchy、热点、GC；接入已有 Lua Profiler；采集会话、帧关联、摘要及分页。P1：CPU Timeline、跨线程等待分析、跨语言调用、真机导入/连接、基线对比。P2：长时间采集与性能回归测试。GPU 详细 shader/pass 时间、Lua 分配调用栈等必须按实际平台能力实现，不承诺 Unity Profiler 能提供所有 GPU 底层指标。

## 3. Package 布局

```text
Packages/com.project.performance-mcp/
  package.json
  README.md
  Runtime/
    PerformanceMCP.Runtime.asmdef
    FrameSyncMarker.cs
    Lua/ILuaProfilerProvider.cs
    Models/
  Editor/
    PerformanceMCP.Editor.asmdef
    Tools/
    Capture/CaptureCoordinator.cs
    Capture/ProfilerStateGuard.cs
    Unity/UnityProfilerReader.cs
    Lua/LuaProfilerRegistry.cs
    Lua/Adapters/
    Analysis/HotspotAggregator.cs
    Analysis/FrameCorrelator.cs
    Storage/CaptureStore.cs
    Query/PerformanceQueryService.cs
  Tests/Editor/
  Tests/Runtime/
  Samples~/Demo/
```

Runtime 不引用 UnityEditor 或 MCP Editor 程序集。Editor asmdef 引用实际安装包的 asmdef 名称及 Newtonsoft.Json；以本地 package.json/asmdef 为准，不猜测引用名。Lua adapter 单独程序集或项目侧桥接，避免没有 Lua 插件时编译失败。运行时埋点仅开发环境启用，不进入正式 Release 包（或默认完全禁用）。

## 4. Unity 数据读取实现

### 4.1 优先支持已有采集数据

不要求 AI 再运行游戏。先通过 `ProfilerDriver.firstFrameIndex/lastFrameIndex` 获取当前有效范围，再查询线程和采样；若数据为空返回 NO_DATA。对正在录制的 Profiler 只读取稳定、完整帧，不能清空历史。导入 `.raw` 使用 Unity 版本支持的 ProfilerDriver Load API（先检查实际签名），仅在明确授权时改变当前 Profiler 数据集；导入前提示现有历史可能被替换。不能自己猜测 .raw 二进制格式。

### 4.2 关键 API

- `UnityEditorInternal.ProfilerDriver.GetHierarchyFrameDataView`：聚合调用树。
- `UnityEditorInternal.ProfilerDriver.GetRawFrameDataView`：原始样本、线程、时间轴、父子关系。
- `Unity.Profiling.ProfilerRecorder`：当前目标支持的计数器；检查有效性、单位与实际采样域，Dispose。
- `FrameTimingManager`：可用时记录 CPU/GPU 时序；不能把无效 GPU timing 当作 0ms。
- `ProfilerMarker`：运行帧映射和有限的 C#/Lua 边界标记。

Hierarchy 读取骨架（需针对实际 Unity patch 编译验证）：

```csharp
using System.Collections.Generic;
using UnityEditor.Profiling;
using UnityEditorInternal;

static void ReadFrame(int frame, int thread)
{
    using (var view = ProfilerDriver.GetHierarchyFrameDataView(
        frame, thread, HierarchyFrameDataView.ViewModes.Default,
        HierarchyFrameDataView.columnTotalTime, false))
    {
        if (!view.valid) return;
        var children = new List<int>();
        view.GetItemChildren(view.GetRootItemID(), children);
        foreach (int item in children)
        {
            var name = view.GetItemName(item);
            var totalMs = view.GetItemColumnDataAsFloat(item,
                HierarchyFrameDataView.columnTotalTime);
            var selfMs = view.GetItemColumnDataAsFloat(item,
                HierarchyFrameDataView.columnSelfTime);
            // 写入 DTO；实际实现迭代遍历子树并读取 Calls、GC Alloc。
        }
    }
}
```

不要把线程 index=0 硬编码为 Main Thread。枚举目标帧中的所有有效线程，使用 thread group/name/id 标识，避免跨帧 index 变化。RawFrameDataView 使用 sampleCount、GetSampleName、GetSampleStartTimeMs、GetSampleTimeMs、GetSampleChildrenCount 等实际版本可用 API；按样本顺序及子节点计数恢复树，并校验结构。不可假定样本 ID 跨帧稳定。所有 native data view 在主线程按生命周期释放，不缓存句柄。后台线程只能处理拷贝完成的纯 DTO。大范围查询分批执行，每次 Editor update 设置预算，避免一次性遍历导致编辑器卡死。

Hierarchy 字段：name、markerId（有则返回）、nodeId、parentId、totalMs、selfMs、calls、gcAllocBytes、threadId、childrenCount。GC 字段以 Unity API 的实际单位校验，不可将字符串显示值或内存净变化当作分配量。原始 Timeline 记录 startNs（可用时）或相对 startMs、duration、depth、parentId；保留时钟域，等待类 marker 单独分类。Marker 不一定对应 C# 方法或源代码行，源码映射必须注明证据/置信度。

### 4.3 跨帧统计

提供帧数、有效帧数、缺失帧数、均值、P50/P95/P99、最大值、慢帧列表、每帧 GC、CPU 主线程/渲染线程/GPU 数据（实际可用时）。百分位采用 nearest-rank：排序后取 ceil(p*N)-1；空集合返回 null。FPS 以 1000/平均真实帧间隔表示，不把 main thread 工作时间直接当作 FPS。主线程、渲染线程并行，禁止简单相加。

热点分组键包含线程、marker 或完整调用路径；分别提供按 self、inclusive、calls、GC 排名。无出现的有效帧在每帧平均值中计 0，缺失帧不计入分母；区分“活跃帧平均”。递归/嵌套 inclusive 不做无意义相加；保留调用路径与重复计算说明。记录热点出现的帧和可回查 nodeId。

## 5. Lua Profiler 接入

首先在项目中搜索 LuaProfiler、Miku、LuaProfilerWindow、Sample、LuaEnv、XLua、ToLua、Profiler.BeginSample 等，检查窗口所用的数据仓库、采集控制、线程/消息队列、远程 Player 接收协议、是否保存帧号、源码文件/行、时间单位及 GC 语义。不要仅凭 XLua/ToLua 名称假设其具备完整 Profiler API。优先读取已存在的采样缓存或公开事件；必要时在项目侧做薄桥接，不复制整套采集器。

```csharp
public interface ILuaProfilerProvider
{
    string ProviderId { get; }
    LuaProfilerCapabilities GetCapabilities();
    bool IsRecording { get; }
    void StartCapture(LuaCaptureOptions options);
    void StopCapture();
    LuaFrameRange GetAvailableFrames();
    bool TryReadFrame(long frameId, out LuaFrameData frame);
}
```

以上为待实现契约，不是现有 Lua Profiler 接口。能力声明至少区分 hierarchy、timeline、selfTime、callCount、allocBytes、netMemoryDelta、sourceLocation、runtimeFrame、remotePlayer。未知字段 null，不支持字段明确标记。若采集器已在运行，仅以只读方式消费或经授权接管，不可擅自停止。提供 MissingLuaProfilerProvider 和测试 FakeProvider；Fake 仅用于测试，禁止默认返回伪数据。实际适配器以找到的源码为准，若未找到，交付清晰的接入说明与未完成项。

Lua 函数节点：functionName、sourcePath（项目相对路径）、line、vmId、coroutineId、threadId、callCount、totalMs、selfMs、allocBytes、netMemoryDeltaBytes、parentId。分配量与净增量独立；C/Lua native 函数、匿名函数、尾调用、协程 yield/resume、递归需保留语义。只有时间定义允许时才从父节点减去子节点推导 self；重叠或异步情况返回未知。避免默认开启高开销的 debug.sethook 或逐函数字符串分配。

## 6. Unity / Lua 帧同步

不能假设 Unity `Time.frameCount` 等于 `ProfilerDriver` frameIndex。统一采集 sessionId、targetId、runtimeFrame、profilerFrameIndex、luaFrameId、clockDomain、monotonic timestamp、mappingConfidence。首选现有 Lua 样本中的真实运行帧号；若没有则在同一 Player 的帧边界加入固定名称 `PerformanceMCP.FrameSync` marker，按 Unity 版本验证是否支持数值 metadata；否则保存 sidecar 同步序号及时间锚点。记录同步点数量、映射残差、缺失/重复帧；无法可靠匹配时独立分析两个来源，不伪造一对一映射。Editor 与远程 Player 时钟不能直接比较。Lua 耗时可能包含于 Unity CPU marker，严禁直接相加。首次只实现帧级映射，只有具备共同时间基准和边界证据后才承诺 sample 级关联。

## 7. 采集与生命周期

`Idle -> Recording -> Finalizing -> Ready / Failed / Canceled / Partial`。一个 Editor 对同一目标同时只允许一个由插件拥有的 capture。支持 read-existing（默认，只读）与 record-new（明确请求才开启）。新采集默认 300 个运行帧或 10 秒，任一先达即停止；如未进入 Play Mode 则返回 TARGET_NOT_READY，不擅自切换。最大帧数/时长/磁盘空间可配置（初始上限 1800 帧、60 秒、每会话 512 MiB，按实际验证调整）。

采集前保存原状态（enabled、areas、logFile、binary logging、callstacks 等实际可读取项），仅修改必要项。统一协调器不得与原生 manage_profiler 同时争抢控制；若用户已手动开启采集，默认只读，未经授权不接管。Deep Profile 和分配调用栈默认关闭。异常、超时、取消、退出 Play Mode、Domain Reload、Editor 退出均尝试恢复本插件所改变的状态；若恢复失败保存明确诊断。长操作使用 jobId 和轮询，不阻塞 MCP 请求。按官方自定义工具指南核查异步及 reload 机制。若历史缓冲环覆盖帧，必须标记丢失；可使用 .raw 归档或分批复制，避免宣称采满 300 帧但只有最后几帧。

## 8. MCP API 设计

工具名称与参数为本项目新增规范。所有查询必须支持 captureId；读取活动历史可先生成一个不可变快照 ID。统一使用 snake_case，响应 schemaVersion=1；业务数据使用明确单位 ms、bytes，缺失返回 null。默认 page_size=50，最大 200；响应预算默认 64 KiB，单节点过大时返回截断标记，游标绑定不可变 capture 和查询条件。不同 Unity 实例的 capture 不得串读。

| Tool | 参数（主要） | 返回 |
|---|---|---|
| perf_get_capabilities | 无 | Unity/MCP/Lua版本、数据能力、限制 |
| perf_list_captures | cursor, page_size | 采集历史 |
| perf_snapshot_existing | start_frame?, end_frame?, include_lua=true | jobId，只读复制当前数据 |
| perf_start_capture | frame_limit=300, duration_seconds=10, include_lua=true, target? | captureId、状态 |
| perf_stop_capture | capture_id | 停止本插件拥有的采集 |
| perf_get_status | capture_id 或 job_id | 状态、进度、缺失帧 |
| perf_get_summary | capture_id | 帧统计、计数器、瓶颈候选 |
| perf_get_frames | capture_id, sort?, cursor?, page_size? | 帧列表及映射 |
| perf_get_hotspots | capture_id, source=unity/lua, sort=self_ms, thread?, cursor?, page_size? | 聚合热点及证据帧 |
| perf_get_cpu_hierarchy | capture_id, frame_index, thread_id, parent_id?, cursor?, page_size? | 指定层调用树 |
| perf_get_cpu_timeline | capture_id, frame_index, thread_id, start_ms?, end_ms?, cursor? | 时间轴采样 |
| perf_get_lua_hierarchy | capture_id, lua_frame_id, vm_id?, parent_id?, cursor? | Lua 调用树 |
| perf_compare_captures | baseline_id, candidate_id | 指标绝对变化/百分比、可比性警告 |
| perf_export_capture | capture_id, format=json/raw | 受控目录下的导出路径、hash、大小 |
| perf_cancel_job | job_id | 取消本插件拥有的任务 |

P0 必须实现除 timeline、compare 之外的主要读取和采集路径；export 至少支持 JSON 和保留原始采集文件（存在时）。P1 实现 timeline、compare。`perf_get_hotspots` 的 source=lua 必须使用真实 adapter。

响应示例（仅演示结构，不是真实采集）：

```json
{
  "success": true,
  "schemaVersion": 1,
  "captureId": "demo",
  "data": {
    "validFrameCount": 298,
    "missingFrameCount": 2,
    "frameTimeMs": {"mean": 24.8, "p95": 38.6},
    "gpuTimeMs": null,
    "luaAvailable": false
  },
  "warnings": ["GPU timing unavailable", "Lua provider not configured"],
  "nextCursor": null
}
```

错误码：NO_DATA、INVALID_ARGUMENT、FRAME_EXPIRED、UNSUPPORTED、PROVIDER_UNAVAILABLE、CAPTURE_BUSY、TARGET_NOT_READY、PERMISSION_DENIED、JOB_NOT_FOUND、LIMIT_EXCEEDED、INTERNAL_ERROR。错误不能静默返回空数组或 0；部分成功带 warnings 和 coverage。

### 8.1 自定义工具注册骨架

按官方指南将 handler 放入 Editor assembly；本地验证 attributes、参数元数据和 response 类型，自动注册后重连 Codex。

```csharp
using MCPForUnity.Editor.Helpers;
using MCPForUnity.Editor.Tools;
using Newtonsoft.Json.Linq;

[McpForUnityTool("perf_get_summary")]
public static class GetPerformanceSummaryTool
{
    public class Parameters
    {
        [ToolParameter("Immutable capture ID")]
        public string capture_id { get; set; }
    }

    public static object HandleCommand(JObject args)
    {
        var p = args.ToObject<Parameters>();
        if (string.IsNullOrWhiteSpace(p?.capture_id))
            return new ErrorResponse("capture_id is required");
        // 调用实现的 QueryService，校验当前实例和会话权限。
        return PerformanceQueryService.GetSummary(p.capture_id);
    }
}
```

此代码是接入骨架，不是独立可编译的完整实现。不要添加不必要的 Python 工具注册；若 UPM 里的自定义程序集未被上游扫描，先核查扫描规则与 asmdef，再选择项目内 Editor 薄桥接。

## 9. 存储与性能开销

默认目录 `Library/PerformanceMCP/Captures/<captureId>/`，不提交 Git；metadata.json、frames.jsonl、unity_samples.jsonl、lua_samples.jsonl、summary.json、可选原始 unity.raw。P0 使用流式文件、索引及有界缓存即可，不强制引入 SQLite；P1 若有规模需求再评估。导出路径必须限制在项目允许目录，拒绝路径穿越；原子写入与不完整标记，过期删除需明确策略，不覆盖现有用户文件。采集阶段禁止每样本 JSON、日志、排序及同步磁盘 IO；使用有限容量缓存，达到容量时报告 droppedSamples。Editor 主线程调用 Unity API；后台处理纯数据。用 ProfilerMarker 标记插件自身开销，分析结果明确是否包含该开销。

安全：默认只读历史数据；采集/导入改变编辑器状态须经明确指令。不要执行任意 C#、Lua、Shell，不开放新的公网服务；不上传项目源码或原始性能数据到额外第三方。返回路径尽可能项目相对化。MCP 自身具备其他高权限工具，插件只读模式并不能限制上游其他工具，需结合客户端权限与本地网络隔离。

## 10. Codex 分析工作流

1. 查询 capabilities，确认目标 Editor/Player 和 Lua adapter。
2. 优先快照已有 Profiler 数据；无数据则在用户授权后采集 300 帧并轮询状态。
3. 读取 summary，筛选慢帧和 CPU/GPU/GC 瓶颈候选；区分等待时间、实际工作和 VSync/帧率限制，不能仅凭等待 marker 判定 GPU 瓶颈。
4. 查询热点 Top 20（self/total/calls/GC），再查询具体帧、调用路径和 Timeline（可用时）。
5. 查询 Lua 热点和对应帧；结合 C#/Lua 调用边界、源文件以及项目代码进行因果分析。无法映射时明确不确定性。
6. 输出证据：目标平台、采样范围/覆盖、指标、帧索引、调用路径、源码位置（存在时）、假设、优化建议和验证方法。未经授权不修改代码。
7. 优化后在相同设备、场景、画质、分辨率、帧率限制、预热与采集配置下复测；记录版本和 profiler 开销。差异条件不一致则标记不可直接比较。

示例用户指令：读取当前 Unity Profiler 和 Lua Profiler 的最近 300 个有效运行帧。找出最慢的 10 个 C# / Lua 热点及 GC 分配，分析 UGUI Rebuild、Lua/C# 跨语言调用与线程等待，定位源码并给建议，不修改代码。如果数据不足，告知缺失来源。

## 11. 实施任务与验收

| 阶段 | 开发内容 | 必须通过 |
|---|---|---|
| 0 | 检查项目版本、Profiler/Lua 源码、程序集与工具注册 | 实际版本和 adapter 接入点记录；最小自定义工具在 Codex 中可调用 |
| 1 | Unity 已有帧读取、线程、CPU Hierarchy、GC | 与同一帧 Unity Profiler 界面数据比较；不存在的数据明确不可用 |
| 2 | 快照、分页、聚合、摘要 | 单元测试涵盖空帧、递归、同名不同路径、分位数、分页 |
| 3 | Lua adapter、映射 | 对照现有 Lua Profiler 的真实函数、调用数、耗时；测试缺失 adapter 和不匹配帧 |
| 4 | 受控采集、持久化、任务轮询 | 完成/取消/异常/退出 PlayMode/reload 状态恢复；并发拒绝；历史覆盖警告 |
| 5 | Timeline、优化对比、真机适配 | 对照 Profiler Timeline；同条件 A/B；明确远程时钟及 GPU 支持限制 |

建立 Demo 场景：可控 ProfilerMarker 嵌套、固定次数 Lua 函数（如果真实 runtime 可用）、有意 GC 分配、不同线程 marker、单帧卡顿；验证调用次数准确、树结构一致、时间单位及 GC 与 Profiler 界面一致（浮点/显示舍入允许差异）。计时不可用时不得伪造。对比关闭插件、只读、主动采集三组，报告额外 CPU/GC/IO 开销，不用未实测的 0GC 或性能保证。建议无采集时不挂逐帧重逻辑；采集时测量额外开销并明确设备和预算。

最终交付：UPM 源码、README 安装/配置/调用步骤、API 文档、测试与实测报告、Lua 适配说明、已知限制。没有 Unity 实际编译和实机测试环境时，不能宣称全部验收通过。

## 12. 官方参考与核查限制

- 上游 Profiler API：<https://coplaydev.github.io/unity-mcp/reference/tools/profiling/manage_profiler>
- main 分支 Python action 白名单：<https://github.com/CoplayDev/unity-mcp/blob/main/Server/src/services/tools/manage_profiler.py>
- 自定义工具注册：<https://coplaydev.github.io/unity-mcp/guides/custom-tools>
- 上游工具清单：<https://github.com/CoplayDev/unity-mcp/blob/beta/manifest.json>
- Unity 2022.3 HierarchyFrameDataView：<https://docs.unity3d.com/2022.3/Documentation/ScriptReference/Profiling.HierarchyFrameDataView.html>
- Unity 2022.3 RawFrameDataView：<https://docs.unity3d.com/2022.3/Documentation/ScriptReference/Profiling.RawFrameDataView.html>

本设计依据当前官方文档及 Python 工具入口核查；未取得项目实际 Lua Profiler 源码、实际安装的 Unity patch 与 MCP 版本，未编译或执行 Unity。Codex 必须在 Phase 0 核实本地具体实现、C# handler 与 API 签名，不得将本文建议接口误认为上游已经支持的功能。
