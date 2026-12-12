# 实测与验收报告

环境：Unity 2022.3.62f2，Windows Editor。工具注册测试使用 MCP for Unity 10.3.0 / commit `81542a7e86292b5c4c21b1782c5af23b567f45ce`。

## 1.2.0 网络日志查询性能优化（2026-12-12，发布前验证）

- 隔离工程 EditMode **95/95**、Honor 独立桥接检查 **6/6** 通过。最新摘要与源码、补丁、DLL 哈希记录在 [Verification-NetworkLogs.json](Verification-NetworkLogs.json)。
- 版本升为 1.2.0 后重新验证：首次为 94/95，原有 `RecordReadQueryAndRestoreRealProfilerData` 采集实测未取得有效帧（`copiedFrames=0`）；相同源码和测试重跑后 95/95 通过，没有放宽断言。首次失败记录已保留，尚未判定其采样失败的根因。
- 查询调度改为有运行中任务时订阅更新回调，任务结束或失败后取消订阅。实际 Honor 程序集集成用例验证了任务启动/结束的订阅状态；空闲 Pump 在无历史任务和已完成任务两种状态下各调用 10000 次，线程托管分配计数均为 **0 字节**。
- 新查询先固定记录成员并预留额度，原始字节按 **64 KiB** 分块复制。300000 字符负载的用例验证首步只复制一个块、未提前扫描，并验证提交后源列表清空和新增记录不改变查询范围。
- 单条详情用例从总负载超过 64 MiB 的来源中只读取和解码目标记录；回复详情只读取同来源、同连接对应请求的元数据。另验证了复制阶段的详情读取和未完成复制时的总额度预留。
- Erl 共用解析方法直接返回字符串，仅查询入口创建结构化结果对象；原展示路径不再创建该对象。反射访问器复用，同一快照记录的字节哈希只计算一次。
- 两个 Honor DLL 已重编译并复制到隔离验证工程，构建后业务工程复制事件保持关闭。业务工程未自动更新。以上是受控功能与分配验证，不代表业务游戏整体帧率或所有查询的耗时上限；来源成员固定、单个数组分配、原生 PB 解码、最终排序和同步详情仍存在不可抢占的工作。

## 网络日志查询（2026-12-11，开发阶段历史记录）

- 隔离工程 EditMode **88/88** 通过，其中包括 31 项网络日志查询用例、4 个 `netmsg_*` 工具的注册检查，以及使用重新编译的 Honor DLL 执行的 2 项实际程序集集成用例。可复查的测试统计和文件摘要见 [Verification-NetworkLogs.json](Verification-NetworkLogs.json)，原始结果保留在仓库本地 `TestResults/EditMode.xml`。
- 查询用例覆盖本地按需解码、默认只返回计数、消息数与文本出现次数、组合条件和未知结果、JSON 路径与类型、分组聚合、冻结快照翻页、有序批量详情、解析缓存及正则超时。实际程序集用例覆盖运行时缓存和窗口列表两个来源、逐条返回详情错误，以及不修改原记录的展示缓存或采集开关。
- 独立 Honor 桥接检查 **6/6** 通过。使用实际 Honor 源码及 `HonorCore` 的 Erl 序列化/解析实现，验证 JSON/Erl 解码、未知二进制的部分解析状态、回复上下文、PB 映射/原生库缺失诊断及缓存版本更新。复跑入口为 `scripts/Test-NetMsgBridge.ps1`。
- `HonorNetMsgLogger.patch` 的 7 个目标文件与 G 盘现有源码逐一核对一致（忽略 CRLF/LF 差异），已通过逆向应用检查；保留补丁用于将两个外部模块的集成改动随本包交付。构建产物位于仓库本地 `.utmp/NetMsgBuild/`，构建时关闭了原工程指向 E 盘的构建后复制事件。
- 本次验证没有覆盖已初始化游戏 Lua VM/PB schema 的实际业务 PB 完整解码，也没有替换业务工程 DLL 或通过客户端重连验证新的工具。PB 条件无法完整判断时返回未知数量和原因，不作为未命中。PlayMode **2/2** 是 2026-12-10 的历史结果，本次未重跑。
- 当时功能仅在本地源码中完成，后续随 1.2.0 交付。使用方式和全部参数见 [Network-Logs.md](Network-Logs.md)。

2026-12-12 注释更新：将本次新增及桥接代码中的英文注释改为中文，同步更新 Honor 补丁。14 个 C# 文件逐行检查确认仅注释变化，补丁正向应用后与 7 个 Honor 目标文件一致，逆向应用检查通过。上面的 88/88 和 6/6 仍为 2026-12-11 的功能测试记录；本次未重跑功能测试，原 DLL 构建产物未重新编译。性能影响按代码路径核对，尚未做网络查询 CPU/GC 基准测试。

## 1.1.1 Miku 启动配置（2026-12-10 复核）

- 独立工程 EditMode **54/54**、PlayMode **2/2** 通过，注册测试发现 **21** 个 `perf_*` 工具。
- 在单独的 Unity 工程使用业务插件原版的两个设置类，以 `Deep Lua=false`、远程模式为起点调用 `perf_configure_lua({"deep_lua":true,"local":true})`。退出并重新启动该 Editor 后，原生设置的 Deep Lua 和本地模式仍为 true，Deep Mono 保持原值；Clean Mode 开启时拒绝关闭 Deep Lua。
- 真实业务 Play 会话中，已验证原 Miku Sample 与适配结果在同一帧同一函数上的调用次数、总耗时和自身耗时一致。另用实际 Miku 程序集验证运行中配置会被拒绝、设置值未变。没有在业务工程修改设置、切换 Play 或替换已安装的包来做这次验证。
- 本版支持在启动前配置本地深采样。已加载的 Lua 函数不能通过切换开关补采；远程 Player 的采样启动仍由远端控制。以下保留 2026-11-30 的历史验收记录。

## 1.1.0 补齐与复验

- EditMode **47/47**、PlayMode **2/2** 通过；可复查的版本化结果见 [Verification-1.1.0.json](Verification-1.1.0.json)。测试工程同时编译导入后的 Demo（含可选 XLuaDemoProbe），在没有 XLua/Miku 的环境仍可正常编译。
- 已补齐原 Miku 窗口已有 history 回读、历史与实时来源隔离、计数器摘要/缺失覆盖、共享帧锚点频率与映射残差、延迟映射结果持久化，以及 20000 帧索引关联压力用例。
- 本地 Lua-inclusive 新采集会为实际项目 LuaUpdater 的现有委托加边界 marker；参数、异常、重复挂接、VM 重绑与恢复行为通过测试。其它 bridge 和反向 LuaToCSharp 仍依赖明确的项目埋点，未宣称全面覆盖所有跨语言调用。
- 同一真实采样的 Timeline 起点和 duration 已对照原生 RawFrameDataView；Hierarchy 数值对照继续通过。实际脚本域重载时的激活 Profiler journal 恢复用例通过；未将人工 GUI 对照、强杀/断电全部故障组合计为通过。
- 在同一隔离 Unity 工程内完成两组真实 Profiler 采集，改变受控分配量；工具读到真实 GC 均值增加。两组均复制 37/40 帧并报告 Partial，比较正确返回 comparable=false、verdict=inconclusive；完整指标见版本化 JSON。该实验验证了真实 A/B 数据链路及不完整采样拒绝通过，不代表业务优化收益。
- 包版本升至 **1.1.0**，capabilities 从实际安装 PackageInfo 读取版本。新增 Git 标签安装说明、只更新本包依赖的 manifest 脚本（备份/重复执行/其它依赖隔离已验证），以及新 Unity 工程 Git 安装验证脚本。
- 环境限制：业务 Lua VM 的原窗口真数据对照、macOS、远程硬件 Player/GPU、独立 Miku CPU/GC/IO 开销及多小时实测仍待相应环境。原 Miku 远程协议缺少时钟/会话数据时继续明确返回未知，不用本机频率冒充远程证据。

## 已通过的自动验证

2026-11-30 Miku 适配补充验证（以下旧版本数据保留为原验收记录）：

- 新版 EditMode **36/36** 通过（新增 8 项适配测试）；PlayMode **2/2** 通过。复跑输出位于仓库 `TestResults/EditMode.xml` 与 `PlayMode.xml`（本地忽略目录）。覆盖 ticks/ms、真实字段语义、层级及源码解析、池化对象隔离、回调替换/卸载、同帧多根及未完成边界、损坏/超限整帧排除、缓存淘汰、接收线程及远程重连隔离。
- 通过 Unity MCP 在 `E:/sanguo_svn/develop/UnityProject` 对新增适配源文件进行内存编译，真实插件类型识别成功，providerId 为 `miku-lua-profiler`；保留原窗口消费者，增加且仅增加一个观察器；卸载后原回调完整恢复。未在业务工程落入临时脚本或修改原 profiler。
- 实际采样类型来自 `BuildInclude.UnityExtends`，子集合为 `MikuLuaProfiler.MList<Sample>`，核实 Count/Item/selfCostTime 与回调签名。以实际 Sample/MList 类型构造结构验证：2 个同名子调用被原插件合并为 calls=2，转换后 total=3 ms、self=2 ms、root net=-16 bytes、合并子 net=null，源码路径和行号正确。这是**结构测试数据，不是游戏性能采样**。
- 业务工程当前真实 `Stopwatch.Frequency=10000000`，但 `LuaProfiler.m_hasL=false`、无远程接收连接，因此本次未取得真实 Lua VM 运行采样，未宣称完成与原窗口的同函数真数据对照。内存验证后已卸载临时观察器；业务工程的 Git 包引用没有改成开发机绝对路径，使用时需更新到包含此实现的包版本或从磁盘安装本地包。
- 远程层级保留，但协议不提供时钟频率与运行身份，因此远程耗时、热点排名和精确 Unity 帧关联仍未支持；本地 Timeline/allocBytes 同样不冒充已支持。适配开销未做独立基准测试。

- EditMode：**28/28 通过**，结束时间 2026-11-30 04:41:32Z（UTC）。明细：[Editor-TestResults.xml](Editor-TestResults.xml)。
- PlayMode：**2/2 通过**，结束时间 2026-11-30 04:37:04Z（UTC）。明细：[Runtime-TestResults.xml](Runtime-TestResults.xml)。
- 无 MCP 环境：独立 core-validation 工程只有本包及其 JSON 依赖，核心 Runtime/Editor 和导入的 Demo 均编译成功，Unity 正常退出 code 0。工具程序集在没有 MCP 时正确排除。
- 上游 ToolDiscoveryService 和 CommandRegistry 自动发现并调用全部 **20** 个 perf 工具；conditions 参数被发现为 object，参数缺失返回结构化错误。
- 空统计、nearest-rank、递归/同名不同路径、缺失帧分母、FPS 证据、分页完整性、跨查询游标/签名拒绝、UTF-8 预算、超大节点标记、存储身份/路径/配额、最后不完整 index 行恢复通过。
- MissingProvider、测试专用 FakeProvider、Lua 环/未知字段/alloc 与净增量、同目标同 session 帧匹配、重复拒绝、延迟 Lua 帧最终关联通过。生产不会注册 Fake。
- 真实采集、并发拒绝、只读快照、显式取消、真实 raw 归档/导出/授权导入、退出 Play Mode 后恢复、journal 恢复、Lua 启动异常后的 Unity/Lua 状态恢复通过。
- 基线变化百分比、零基线、阈值与条件不一致/未知时 inconclusive 通过。

## 同帧真实数据核对

来源是独立 Unity 测试工程中实际运行的 PerformanceTestProbe，不是构造的性能 DTO。

- capture：`86befb47606d417aab402455959bc54c`；目标 `profiler:-1`。
- 请求 20 个运行帧，复制 17 个，缺失 3 个，状态 **Partial**，failureCode=None。启动/接收末尾的覆盖损失如实报告，没有声称采满。完整原始测试记录：[Integration-Report.json](Integration-Report.json)。
- 证据 Profiler frame **0**，线程 `/Main Thread#43916`，marker `PerformanceMCP.Test.Child`。
- calls = **3**；total = **0.005399999999999999 ms**；self = **0.0049 ms**；GC Alloc = **3168 bytes**；该线程 Timeline 有 **406** 个真实样本。
- 重新打开同帧原生 HierarchyFrameDataView，按完整调用路径重新定位行，比较 numeric total-time/GC 列并通过。nodeId 不跨 native view 复用。采用 MergeSamplesWithTheSameName 合并同父路径重复调用；Timeline 保留每次原始调用。
- Profiler 时钟域来自实际 frame runtime session（可用时）。帧间隔归属于 `[start(F),start(F+1))` 的 F，最后一帧不猜测。GPU/Render Thread 在此 Null Device 环境不可用时保留 null。

## 三组开销观测及适用边界

设备：XPS 8940 (Dell Inc.)；CPU：11th Gen Intel(R) Core(TM) i7-11700 @ 2.50GHz；GPU：Null Device；batchmode=true。测试代码包含固定分配、Unity Test Runner、计数器和后台写盘，样本数量不同，是一次有噪声的 Headless 观测，不能据此承诺游戏真机的固定开销。

- 未采集基线：帧间隔均值 0.47531 ms，GC 分配均值 3607.1 bytes，帧间隔样本数 20。
- read-existing：帧间隔均值 2.50712 ms，GC 分配均值 13217.81526 bytes，帧间隔样本数 747，采集 artifact 约 611218 bytes。
- record-new：帧间隔均值 1.77569 ms，GC 分配均值 12700.88235 bytes，间隔样本数 16，artifact 约 7434973 bytes。

这里是端到端观测，不把三组差值冒充已经分离的插件 CPU 或 GC 因果开销。`PerformanceMCP.Copy` 标记位于 Editor update，Play-only Profiler 数据未必收录它；本次收录的 Copy 热点数量为 0，不能将未收录解释成 0 ms。IO 数值是文件字节数，不是 OS 吞吐量。未测得独立插件 CPU 成本，因此没有 0GC/零开销或硬 4 ms 保证。

## 按阶段的交付与待验证项

Phase 0：实际版本、程序集、注册签名已核查；Unity 内注册调用通过。当前 Codex 会话没有连接该新工程的 Unity MCP 工具，因此客户端工具展示和跨 MCP Server 的完整调用仍需重连验证。

Phase 1/2：真实 CPU 帧、线程、Hierarchy、GC、Timeline、持久化、摘要、热点、分页及单元测试完成。已自动对照同帧 Profiler 原生 numeric API；未人工逐项对照 Profiler GUI 截图。

Phase 3：Provider 契约、缺失处理、校验、只读所有权和同步机制完成。新增项目 MikuLuaProfiler 具体适配器与 8 项测试，已在真实插件程序集内核查签名、结构和回调生命周期。原窗口真数据对照仍待 Lua VM hook 启用；使用方式和限制见 Lua-Adapter.md。

Phase 4：受控采集、取消、异常、持久化、只读、配额与恢复测试通过。退出 Play Mode 经过真实 reload；单独在录制中强制脚本重载、Editor 崩溃/强杀、断电等所有故障组合没有逐一实测。journal 和 committed-index 的恢复路径均有针对性测试。

Phase 5/P2：Timeline、flow 等待证据、跨语言边界埋点、原生 raw 导入、目标连接、A/B 对比、回归工具、长采集配置及重复运行脚本已交付。**macOS、远程真机、详细 GPU shader/pass、真实 Lua 跨语言 sample 级关联及数小时压力测试没有验收**。远程 target/settings/clock 未知会明确标记；raw 导入不推断当前 Editor 为原设备。

本报告不宣称全部平台/全部人工验收通过。复跑入口为仓库 `scripts/Test-PerformanceMCP.ps1 -Platform EditMode` 和 `-Platform PlayMode`。客户端连接、真实 Lua 和真机环境具备后，按 Design.md 阶段验收继续核对。
