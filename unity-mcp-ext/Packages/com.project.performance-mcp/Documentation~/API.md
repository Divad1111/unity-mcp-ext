# MCP API v1

21 个 `perf_*` 工具和 4 个 `netmsg_*` 工具通过上游 attribute 注册；各参数的类型和 required 标志见 `tools.json`。性能工具参数 snake_case，业务 DTO camelCase，schemaVersion 始终为 1；网络日志工具的字段与协议见 [Network-Logs.md](Network-Logs.md)。

## 响应与任务

成功：`{success:true,schemaVersion:1,captureId,data,warnings:[],nextCursor:null}`。失败：`{success:false,schemaVersion:1,error:{code,message},warnings:[],nextCursor:null}`。长操作立即返回 jobId；用 status 轮询。异步任务本身失败时 status 的 data.state=Failed，data.error 或 failureCode/failureMessage 描述原因。

状态枚举：Idle、Recording、Finalizing、Ready、Failed、Canceled、Partial。所有样本/统计查询要求 capture 进入终态；mutable capture 返回 CAPTURE_BUSY。Partial/Canceled 可以读取已提交数据；没有形成对应 artifact 时明确 NO_DATA。

分页 data：`{items:[],total,offset,returned}`。默认 page_size=50，允许 1..200。cursor 与 capture、过滤条件、排序绑定，重载后失效。64 KiB 上限按 UTF-8 字节计算；过大单节点返回 truncated 标记，不静默裁掉字段，可通过 JSON 导出完整获取。

## 工具

- `perf_configure_lua(deep_lua,local?)`：1.1.1 新增；在 Edit Mode 保存项目 Miku Deep Lua 启动设置。deep_lua 必须明确传 true/false；local 省略时保留原模式。活动采集返回 CAPTURE_BUSY，Play/过渡中返回 TARGET_NOT_READY，不自动退出/进入 Play。完成后正常进入 Play 并等待真实 Hook/VM 就绪，再调用采集工具。

- `perf_get_capabilities()`：实际版本、当前目标、稳定帧范围、Lua provider 能力、连接/导入 API 探测与限制。不会开始录制。
- `perf_list_captures(cursor?,page_size?)`：当前项目历史，包括状态和覆盖；列表发生变化时旧 continuation 会被拒绝，需重新查询。
- `perf_snapshot_existing(start_frame?,end_frame?,include_lua=true)`：闭区间，默认最近最多 300 个稳定帧。返回 captureId/jobId。没有稳定数据时 NO_DATA，不开启 Play Mode/录制，不清空历史。
- `perf_start_capture(frame_limit=300,duration_seconds=10,include_lua=true,target?,start_lua=false,archive_raw=false,conditions?)`：明确受控新采集，帧/时长任一先到停止。默认 1800 帧/60 秒/512 MiB 上限；已有手动录制或本包会话时 CAPTURE_BUSY。conditions 为 string-valued object，建议补充 warmup、revision、实际远程设备/设置。start_lua 仅控制可启动且原来未录制的真实 provider。
- `perf_stop_capture(capture_id)`：只允许停止本包创建的 recording，进入 Finalizing；不能停止外部录制或 read-existing 作业。
- `perf_get_status(capture_id? 或 job_id?)`：状态、copiedFrames、missingFrames、droppedSamples、warnings。capture_id 优先；jobId 可用于导出。missingFrameIndices 最多保留 256 个证据，完整数量在 missingFrames。
- `perf_get_summary(capture_id)`：data.summary 为分布/FPS/慢帧/瓶颈候选，data.coverage 为完整性，另含 conditions 和 targetId。
- `perf_get_frames(capture_id,sort=frame_index,cursor?,page_size?)`：排序 frame_index/frame_ms/gc_bytes/main_thread_ms。每帧列出 thread identities、运行帧/Profiler/Lua ID、clockDomain 和映射置信度。
- `perf_get_hotspots(capture_id,source=unity,sort=self_ms,thread?,cursor?,page_size?)`：降序 self_ms/total_ms/calls/gc_bytes。thread 是 exact threadId。Lua 必须来自 capture 中真实 provider 数据，无数据为 PROVIDER_UNAVAILABLE。
- `perf_get_cpu_hierarchy(capture_id,frame_index,thread_id,parent_id?,cursor?,page_size?)`：根查询省略 parent_id，展开时传 capture 内 nodeId。按同名同父路径合并 calls，递归层级仍独立。返回 ms、bytes、calls、childrenCount、markerId、source evidence；未知 sourcePath/line=null。
- `perf_get_cpu_timeline(capture_id,frame_index,thread_id,start_ms=0,end_ms?,cursor?,page_size?)`：返回与时间区间相交的样本，含原始 startNs、线程帧相对 startMs、durationMs、depth/parentId/markerId、clockDomain。
- `perf_get_lua_hierarchy(capture_id,lua_frame_id,vm_id?,parent_id?,cursor?,page_size?)`：Lua 节点的实际 VM/协程/线程、源文件/行、calls、total/self、allocBytes、netMemoryDeltaBytes。没有真实数据明确报错。
- `perf_compare_captures(baseline_id,candidate_id)`：分布指标的 baseline/candidate/absoluteChange/percentChange，零基线的百分比为 null；条件未知/不同、部分覆盖、不同样本数量产生 comparability warnings。
- `perf_export_capture(capture_id,format=json)`：json/raw，异步返回 jobId，完成时 data.result 有受控路径、SHA-256、bytes。raw 要求原始文件实际存在，否则 job 以 UNSUPPORTED 失败。
- `perf_cancel_job(job_id)`：取消本包采集或导出，尝试恢复已改变的 Profiler/Lua 状态。
- `perf_list_targets(cursor?,page_size?)`：Unity 已发现的 Profiler targets；不建立新网络服务。
- `perf_connect_target(target_id,confirm=true)`：明确切换现有 Unity Profiler 连接；录制/复制期间拒绝。变动 API 不可用时 UNSUPPORTED。
- `perf_import_raw(path,confirm_replace_history=true,include_lua=true)`：path 相对 `Library/PerformanceMCP/Imports`。明确替换当前历史，使用核实的 LoadProfile 签名，然后创建快照和后台 raw 归档。没有确认时 PERMISSION_DENIED。导入设备/设置不会冒用 Editor 信息。
- `perf_check_regression(baseline_id,candidate_id,max_regression_percent=5,min_absolute_ms=0.1)`：同时超过百分比和绝对 ms 才标记 regression。条件不明、不一致、部分覆盖或无可评估数据时 inconclusive；其它情况 passed。
- `perf_get_wait_analysis(capture_id,frame_index,cursor?,page_size?)`：等待和真实跨语言边界样本、关联的原生 flow ID、证据置信度；无因果证据时 cause=null。

## 网络日志查询

新增 `netmsg_get_status`、`netmsg_query_logs`、`netmsg_get_log_stats` 和支持 `record_ids` 数组的 `netmsg_get_log_detail`。查询默认返回计数；解析和统计均在 Unity 内执行。参数、三值逻辑、统计与批量详情见 [Network-Logs.md](Network-Logs.md)。网络日志 data 内字段使用 snake_case，顶层沿用 schemaVersion/success/data/warnings/nextCursor。

## 指标解释

Distribution 有 count、mean、p50/p95/p99、max；空集合的统计值全部 null。nearest-rank 为 `ceil(p*N)-1`。frameIntervalMs 属于 `[start(frame),start(nextFrame))` 的前一帧；最后一帧、缺帧或不同时钟域不推断间隔。FPS=`1000/平均真实帧间隔`，不是 `1000/CPU工作耗时`。

1.1.0 增量字段：`summary.counters[]` 含 name/unit/domain/distribution/missingFrameCount；缺失计数器不当作 0。`FrameData` 和 `LuaFrameData` 的 monotonicFrequency/monotonicClockDomain 描述帧锚点时钟。`FrameData.mappingResidualMs` 为共享时钟锚点的绝对差，mappingResidualReason 解释证据或缺失原因；`summary.mappingResidualMs` 为可测最大值，mappingResidualsMs 为分布，unmappedFrameCount/missingRuntimeFrameCount 为覆盖诊断。旧 capture 没有新增字段时按未知处理。

profilerRuntimeSessionId 来自实际原生 frame view 的 runtime session（版本允许时），用于标识 Profiler 时钟域。采集 metadata.sessionId 是收集会话；FrameData.sessionId 是 FrameSync 中的运行会话证据，二者作用不同。Unity/Lua 精确映射要求同目标、运行会话和 runtimeFrame；重复保持 ambiguous，没有共同证据保持 unmapped，不直接跨 Editor/Player 比较时间戳。

Hotspot 的 total/self/calls/GC 是同一线程和完整路径的累计量；mean* 按有效帧分母，activeMean* 按出现帧分母。Lua 分母为实际有效 Lua 帧。evidence 最多 64 条，是 capture 内 frame/node 回查证据，不是可以跨 native view 复用的行句柄。inclusive 总量不能跨父子路径、线程或 C#/Lua 直接相加。

Unity 历史计数器从原始目标帧读取，标注 unit/domain；未记录为 null，不用当前 Editor 的计数器替代远程/历史值。GPU 完整 shader/pass 时间不在能力承诺中。Lua 净内存变化与分配量独立，异步/重叠时 self 不推导。

## 错误码

NO_DATA、INVALID_ARGUMENT、FRAME_EXPIRED、UNSUPPORTED、PROVIDER_UNAVAILABLE、CAPTURE_BUSY、TARGET_NOT_READY、PERMISSION_DENIED、JOB_NOT_FOUND、LIMIT_EXCEEDED、INTERNAL_ERROR。部分采集保留 warnings/coverage；不以空数组或零冒充不可用数据。

## 存储与权限

`Library/PerformanceMCP/Captures/<captureId>/` 包含 metadata、frames/unity_samples/lua_samples/index JSONL、独立原子 frame_mappings、summary、hotspots，以及可选 unity.raw。独立映射文件使延迟 Lua 关联不必重写已提交的文件偏移，进程异常时仍可读已提交索引。查询要求相同项目身份，不跨项目共享 cache；客户端仍需选对 MCP Unity 实例。

进程崩溃后读取已提交 index，忽略最后不完整 index 行；没有最终 summary 时明确不可用。保留策略是用户显式管理本地 Library，插件不自动删除。JSON/raw 导出不上传第三方、不执行代码、不覆盖现有用户文件。本包权限不能限制上游其它高权限工具。
