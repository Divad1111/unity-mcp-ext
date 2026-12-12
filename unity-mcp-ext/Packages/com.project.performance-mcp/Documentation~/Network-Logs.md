# 网络日志本地查询

这四个 `netmsg_*` MCP 工具查询 HonorNetMsgLogger 已有记录。AI 只提交条件；二进制解析、内容匹配、计数和分组在 Unity 内完成。默认响应没有日志正文、原始字节、记录列表或命中片段。工具不启停采集、不建立远端连接、不打开/清空窗口、不加载文件、不修改 CMD→PB 配置。

## 接入

1. 安装本包及 MCP for Unity。Honor 程序集为可选依赖；没有 Honor 时，状态接口返回空数据源，其他接口明确报告不可用。
2. 更新 `HonorNetMsgLogger` 和 `HonorNetMsgLoggerEditor`：
   - Runtime 增加 `NetMsgParserRegistry.ParseForQuery(record, requestCmd, requestFailure)`、`QueryRevision` 和结构化解析结果；复用原解析器。
   - Editor 窗口增加公开只读 `GetQuerySnapshot`、`QueryRecordCount` 和 `QuerySourceAddress`。
   - 对应源码补丁见同目录 `HonorNetMsgLogger.patch`。在 ComLib 根目录先执行 `git apply --check --ignore-space-change <补丁路径>`，再执行 `git apply --ignore-space-change <补丁路径>`，兼容现有 CRLF 文件。已经更新过的源码不要重复应用。
   - 将 `Runtime/Data/Parser/NetMsgQueryParseResult.cs` 纳入 Runtime 工程；补丁已更新 csproj。
   - 重新编译两个 DLL，并按项目既有流程更新游戏工程插件。检查项目的构建后复制路径；本次验证构建关闭了旧工程中指向 E 盘项目的 PostBuildEvent，产物位于仓库 `.utmp/NetMsgBuild/`。
3. MCP 通过公开 API 的反射适配，不硬引用 Honor DLL，不反射窗口私有 `_records`。
4. 用 `netmsg_get_status` 检查 `structured_parser_available`、窗口的 `snapshot_available`。旧 DLL 仍可查询运行时元数据，但正文返回 `STRUCTURED_PARSER_BRIDGE_REQUIRED`，不会把旧的错误 JSON 或不完整 PB 展示当作正文。

本功能随 `v1.2.0` 交付。桥接补丁保留两个外部 Honor 模块的对应集成改动；安装 UPM 包不会自动修改外部源码或替换游戏工程内的 Honor DLL，需按上述步骤同步更新。

## 四个工具

| 工具 | 输入 | 结果 |
|---|---|---|
| `netmsg_get_status` | 可选 `query_id` | 数据源/能力/上限，或查询状态与覆盖情况 |
| `netmsg_query_logs` | 新查询：`source_id`、`filter` 等；取结果：`query_id`、`page_size`、`cursor` | 默认计数；显式 `ids` 或 `samples` 可返回有界结果 |
| `netmsg_get_log_stats` | 同一套 `filter`，以及分组/文本次数/字段聚合定义 | 分组统计，默认不返回正文 |
| `netmsg_get_log_detail` | `source_id` 或 `query_id` 二选一，`record_ids` 数组 | 按请求顺序返回指定记录；逐条报告失败 |

使用上游 `execute_custom_tool` 时，把工具名放在 `tool_name`，以下 JSON 放在 `parameters`。

## 查询生命周期与数据范围

新查询先固定当前来源的记录成员并预留快照额度，返回 `data.query_id` 和 `state=running`。`phase=copying` 时主线程 Editor update 按 64 KiB 字节块复制快照；复制完成后进入 `phase=scanning`，分批解析与扫描。源记录注入后元数据和原始字节保持不变，展示缓存的变化不参与查询。轮询 `netmsg_get_status({"query_id":"..."})`；到 `completed` 后，再调用原查询/统计工具 `{"query_id":"...","page_size":50}` 读取结果。`failed` 时查看 `error_code`，不能把已扫描部分当作全量结果。

翻页只传同一 `query_id`、`page_size` 和顶层 `nextCursor` 对应的 `cursor`，不能重新附加 filter。新增日志、清空窗口不会改变这份查询结果；脚本重载会使查询 ID 和游标失效。

数据源：

- `runtime`：本机 `NetMsgDataManager` 最近最多 10000 条记录，不等于窗口列表。
- `window:<instanceId>`：已经打开的窗口当前列表，可以是本地、远端或导入的记录。`address` 只是窗口当前连接模式，不证明列表中每条记录的来源。
- 完整性只针对选定的数据源快照。不会声称覆盖已被淘汰、被入口过滤、未采集或未传到窗口的历史日志。

## query_logs 条件与参数

```json
{
  "source_id": "runtime",
  "filter": {
    "all": [
      {"field":"direction","op":"eq","value":"receive"},
      {"field":"content","op":"contains","value":"城池"},
      {"not":{"field":"content","op":"contains","value":"测试"}}
    ]
  },
  "return_mode": "count"
}
```

单个条件支持：

- 元数据 field：`record_id`、`timestamp`（UTC 毫秒）、`cmd`、`direction`（send/receive）、`tcp_connection_id`、`serial_number`、`user_data`、`parser_type`、`raw_data_length`。
- 正文：`field=content`，触发本地按需解码；可选 `path` 指定 JSON 子树/字段。
- 操作：`eq`、`ne`、`in`、`contains`、`starts_with`、`ends_with`、`regex`、`gt`、`gte`、`lt`、`lte`、`exists`、`is_null`。
- `case_sensitive=false` 默认使用 OrdinalIgnoreCase；字段名和 path 的属性名始终精确匹配。
- 文本 `scope=values` 默认搜索标量值（包括数值/布尔值的文本形式）；`keys` 搜索属性名；`json` 搜索紧凑 JSON 序列化文本。
- JSON path：`$`、`$.role.id`、`$.items[0].name`、`$.items[*].id`、`$['name.with.dots']`。不支持表达式、递归下降、过滤脚本或引号内转义。
- 数组条件 `quantifier=any` 默认命中任一选中值；`all` 要求所有选中值满足。空集合不满足普通比较。
- 数值比较不把字符串 `"123"` 自动转换为数字。`eq` 对数字采用数值比较，对其他值保留 JSON 类型。
- `exists` 不传 value 等于 true，传 false 查缺失。`is_null` 只检查存在的字段。缺失字段不满足 `ne`；要查询“缺失或不等于”，显式用 `any`。
- 组合：`{"all":[...]}`、`{"any":[...]}`、`{"not":{...}}`；最多 64 个条件节点、8 层。

查询附加参数：

| 参数 | 语义 |
|---|---|
| `return_mode` | 默认 `count`；`ids` 返回 ID；`samples` 返回元数据摘要 |
| `sort` | `{"field":"timestamp","order":"desc"}` 默认；仅支持元数据排序，记录 ID 作为次级顺序 |
| `fields` | samples 返回的元数据字段；record_id 始终保留；不能选择正文 |
| `include_matches` | 默认 false，仅 samples 可以开启，返回有限命中片段 |
| `max_matches_per_record` | 默认 3，最多 10；这是片段数量限制，不是文本出现次数 |
| `refresh_parse` | 默认 false；显式绕过成功解析缓存 |
| `page_size` | 结果读取默认 50、最大 200；samples 默认 10、最大 20 |

`count` 返回 `matched_message_count`，不返回 items。`ids`/`samples` 仅在扫描完成后分页返回 items。全文使用显式详情接口。

## 本地统计

统计与查询共享 filter；分页不改变统计总体。以下示例分别统计两个词的消息数和不重叠出现次数：

```json
{
  "source_id": "runtime",
  "filter": {"field":"direction","op":"eq","value":"receive"},
  "group_by": ["cmd"],
  "text_counts": [
    {"name":"timeout","text":"超时","mode":"contains"},
    {"name":"failed","text":"失败","mode":"contains"}
  ],
  "metrics": ["message_count","payload_bytes"],
  "sort": {"field":"message_count","order":"desc"}
}
```

- 每个 term 返回 `matched_message_count`、`occurrence_count`、`unknown_count`、`result_exact`。一条消息重复出现同一个词，消息数仍只计 1。
- 多个词分别计数，不能把各词消息数相加当作去重消息数。去重的“任一/全部包含”用 filter 的 any/all，再读总 matched_message_count。
- `text_counts` 最多 16 项，支持 `name`、`text`、`mode=contains|regex`、`scope`、`path`、`case_sensitive`；每个标量分别匹配，不跨字段边界拼接。
- `group_by` 最多 4 项，可使用元数据名或标量 JSON path（例如 `$.result.code`）。缺失与 null 分组区分；数组/对象不是标量分组值，报告未分组数量。
- `time_bucket_ms` 可叠加 UTC 时间桶，1～86400000 毫秒。
- `payload_bytes` 是 RawData 的记录负载大小，不是压缩/加密后线路流量。
- `aggregations` 最多 8 项：`{"name":"cost","op":"avg","field":"content","path":"$.cost"}`。op 支持 sum/avg/min/max/count_distinct；元数据字段省略 path。
- 数值聚合返回实际 value_count、missing_message_count、skipped_value_count、unknown_count。数组路径逐值聚合；非数值不参与数值计算。count_distinct 保留 JSON 类型。
- 排序支持 message_count、已请求的 payload_bytes 或 aggregation 名称，asc/desc；最多保留 5000 个组，每个 distinct 聚合最多 10000 个值，超出则失败并标明不完整。

## 批量详情

```json
{
  "query_id": "netq_...",
  "record_ids": [10234,10235,10236],
  "json_paths": ["$.result","$.role.id"],
  "include_raw": false
}
```

`record_ids` 必须为 1～20 个不重复的整数。单条也传单元素数组。可以使用现有 source_id，或先前 query_id 中的冻结快照；两者不能同时提供。

返回顺序与请求一致。不存在、重复 ID 有歧义、解析失败都按条返回，不掩盖其他成功记录。json_paths 只返回选中子树；省略时返回指定消息完整解析内容。部分解析正文只能作为明确选择的详情查看，不能当作完整内容参与搜索。

使用 source_id 时，仅复制所选记录的原始字节；回复关联只补充同一来源中相关请求的元数据。未选记录的负载不计入本次详情复制额度。使用 query_id 时，已完成复制的查询复用快照；仍在 copying 阶段时从提交时固定的来源按 ID 读取，不强制复制其余记录。失败查询返回 QUERY_FAILED，需要重新选择来源。

原始字节仅在 include_raw=true 时返回 Base64；`raw_offset=0`、`raw_length=1024` 默认，每条最大 8192 字节。总响应不超过 64 KiB；过大正文标记 content_omitted/DETAIL_RESPONSE_BUDGET，要求缩小 ID 列表或选择子树，不截断成无效 JSON。

## 解析与准确性

每条记录按自身 ParserType 使用原解析器，查询不调用 PrevParse，不改变 SerialNumber，不覆盖窗口 ParsedJson，也不把诊断 JSON 当作业务内容。

- complete：可以执行正文条件。
- partial：例如只有 Erl 外层/十六进制展示，PB 正文未解码。
- unavailable：Lua/PB/解析器或结构化桥接不可用。
- failed：解码或 JSON 结构失败。

非完整正文的条件采用三值逻辑 Unknown；`not Unknown` 仍是 Unknown。结合已知元数据可以短路判定，例如 CMD 已不匹配时不必解码。

`r_ok` 仅使用同一快照、同一连接、相同 UserData 且时间不晚于回复的唯一发送记录。请求缺失或多条有歧义时明确未知；不借用本机其他来源的运行时缓存。快照没有可靠的进程/连接代际标识，无法证明的跨重连关系不做猜测。

成功解析有有界缓存；失败结果不永久缓存。CMD 映射/解析器注册变化更新 QueryRevision，Play Mode 变化清缓存并中止运行中的查询。Lua VM 内部热更新 PB schema 没有现成通知，需使用 refresh_parse=true；运行中检测到解析版本变化时查询失败，避免混合口径。

覆盖字段：

- candidate_count：选定源快照的记录数。
- phase：copying/scanning，或查询的终态；copied_record_count 和 copied_payload_bytes 分别报告完成复制的记录数与已复制的负载字节数。
- scanned_count：完成判断的记录数。
- matched_message_count：已确认满足 filter 的记录数。
- unknown_count：filter 无法判断的记录数。
- statistics_unknown_operations：文本次数/字段聚合中的未知操作数，同条消息可能计多次。
- ungrouped_message_count：分组字段不可判定或不是标量的消息数。
- scan_complete：扫描是否完成。
- result_exact：完整扫描且筛选/统计无未知。为 false 时命中消息数只代表已确认部分。

## 执行限制与验证

查询快照最多 50000 条/64 MiB（包含固定记录开销估算）；同时最多 8 个查询、快照合计 128 MiB。成功解码缓存估算上限 32 MiB、最多 4096 项。查询 10 分钟未使用过期，单个扫描最多 120 秒。进程内临时保存，不落盘、不上传。

Editor update 默认最多 32 个处理步骤/约 5 ms；复制阶段每步最多 64 KiB，扫描阶段每步一条记录。现有原生 PB API 单次调用不能硬抢占。正则单次匹配超时 20 ms；JSON 深度 64，路径展开最多 10000 项，正文遍历最多 100000 节点。极大内容应缩小条件/范围。

## 性能开销说明（2026-12-12 优化）

- 日志采集：原有 AddRecord/PrevParse 路径未增加逐条查询或额外正文解码。解析器注册表首次初始化时增加映射变化事件订阅，映射或解析器注册变化时递增查询版本。
- 原有窗口展示/导出：共用 Erl 解析方法直接返回字符串，通过输出参数传递状态；仅 ParseForQuery 创建 NetMsgQueryParseResult，原 ToJson 不再额外创建查询结果对象。PB 转换继续使用原来的原生接口和共享缓冲区。
- 编辑器空闲：仅有运行中任务时订阅 EditorApplication.update，完成或失败后自动取消订阅。Pump 空闲分支也不创建 Stopwatch 或 LINQ 临时对象；运行时用时间戳检查预算。该调度服务属于 Editor 程序集，不给正常收发逐条增加查询工作。
- 提交查询：同步固定来源成员并检查原始字节总量，随后按帧分块复制字节，复制期间已预留完整额度。固定成员仍需复制引用列表和遍历记录，但不再一次性复制全部负载或创建全部原生解析记录。
- 正文查询：按需执行 Erl/PB 解码、JSON 对象树构建、条件匹配和聚合。缓存已发现的类型、字段和解析入口；同一快照记录的 SHA-256 只计算一次。新快照首次读取仍需计算哈希，缓存键构造、版本读取和结果处理也有成本。
- 批量详情：按 ID 选择记录后复制正文，只补充回复关联需要的请求元数据。未选正文不复制；来源列表仍需遍历以查找 ID、检测重复记录和查找请求。
- 时间预算：32 个步骤/约 5 ms 是复制与扫描循环的让出目标，不是整次调用的硬上限。固定来源成员、单个字节数组分配、扫描完成后的排序/分组结果构建、同步批量详情，以及单条原生解码仍不能硬抢占。
- 内存限制：保留查询快照合计按 128 MiB、成功解析缓存按约 32 MiB 控制。这些是各部分的预算，不包含所有临时对象、聚合结构或进程总内存；解码和输出仍会产生临时分配。

功能测试覆盖分块复制进度、来源成员固定、未完成复制时的选择性详情、请求关联和额度预留，并检查空闲调度的分配及订阅生命周期。这些是受控验证，不代表业务游戏的整体 CPU/GC 或帧率基准；正文查询仍会产生解码和统计开销。

## 验证记录

`Tests/Editor/NetworkLogQueryTests.cs` 覆盖默认不返回正文、本地解析、三值逻辑、文本次数、类型/数组/缺失字段语义、分页快照、批量详情、缓存、正则超时和来源关联；工具注册测试验证四个入口。`Tests~/HonorNetMsgBridgeChecks.cs` 使用真实 Honor Erl 序列化/解析验证桥接；`Tests~/HonorNetLogEditorChecks.cs` 用重编译 DLL 在隔离 ValidationProject~ 内验证实际窗口/运行时反射适配。

可通过仓库 `scripts/Test-NetMsgBridge.ps1 -ComLibPath <ComLib目录>` 重跑 6 项独立桥接检查；需要 dotnet SDK 和 .NET Framework 4.6.1 引用程序集，输出到 `.utmp/NetMsgBridgeChecks`，不运行原工程的构建后复制事件。

2026-12-11 验证结果：隔离 Unity 工程 EditMode 88/88、独立 Honor 桥接检查 6/6 通过。已覆盖实际程序集的运行时/窗口查询；已初始化游戏 Lua VM/PB schema 的业务 PB 完整解码仍需在接入工程中验证。完整范围和结果摘要见 [Validation.md](Validation.md) 与 [Verification-NetworkLogs.json](Verification-NetworkLogs.json)。

2026-12-12 将本次新增代码和桥接代码中的英文注释改为中文，并同步补丁。逐行检查确认 14 个 C# 文件仅修改注释；更新后的补丁正向应用结果与 7 个 Honor 目标文件一致，逆向应用检查通过。本次未改变运行逻辑、未重新编译 DLL，也未重跑功能测试。

随后完成性能优化并重新编译两个 Honor DLL：EditMode 95/95、独立桥接检查 6/6 通过。新增用例覆盖选择性详情、64 KiB 分块复制、复制期间来源稳定性、额度预留和调度订阅生命周期。空闲 Pump 在无历史任务及已有完成任务两种情况下，各运行 10000 次均测得线程托管分配 0 字节；此结果仅针对该空闲路径。
