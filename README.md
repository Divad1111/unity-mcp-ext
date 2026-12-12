# Unity Performance MCP

独立 UPM 包位于 [com.project.performance-mcp](unity-mcp-ext/Packages/com.project.performance-mcp/README.md)，示例 Unity 工程位于 `unity-mcp-ext/`，基线为 Unity **2022.3.62f2**。

当前发布版本 **1.2.0**。其它 Unity 工程在 Package Manager → Add package from Git URL 使用：

```text
https://github.com/Divad1111/unity-mcp-ext.git?path=/unity-mcp-ext/Packages/com.project.performance-mcp#v1.2.0
```

旧 Git URL 会被项目 `packages-lock.json` 锁在已解析的提交；修改包内版本号不会自动刷新该引用。将 URL 切到新标签后 Unity 会重新解析。也可运行 `scripts/Update-PerformanceMCP.ps1 -ProjectPath '你的 Unity 工程路径'`：仅更新本包依赖并备份原 manifest。发布包的新工程验证入口为 `scripts/Test-PublishedPackage.ps1`。

2026-11-30 已在全新 Unity 2022.3.62f2 工程验证 `#v1.1.0`：UPM 来源为 Git、锁定提交 `69b5cdf`、实际安装版本及 capabilities 均为 `1.1.0`，Runtime/Editor 在未安装 MCP 或 Lua 插件时编译通过。包内测试为 EditMode 47/47、PlayMode 2/2 通过。

扩展现有 CoplayDev/unity-mcp，提供真实 CPU Hierarchy、Timeline、GC、流事件与等待分析、不可变采集、分页、Lua Provider 接口、基线对比和回归检查。没有新增服务端，没有修改上游源码。

1.2.0 新增 4 个 Honor 网络日志只读查询工具：AI 提交条件，Unity 本地解析二进制并完成筛选/统计，默认只返回结果摘要；支持按多个记录 ID 获取详情。查询只在有任务时订阅编辑器更新，负载按块复制。使用正文查询需同时更新两个 Honor 模块；接口与桥接补丁见 [Network-Logs.md](unity-mcp-ext/Packages/com.project.performance-mcp/Documentation~/Network-Logs.md)。隔离工程 EditMode 95/95、Honor 桥接检查 6/6 通过，详细证据见包内验证报告。

工程 manifest 固定 upstream 10.3.0 的 Git commit，打开工程后让 Package Manager 完成解析。独立包也可通过 Package Manager → Add package from disk 安装。详细安装、调用顺序、限制和验证结果见包内 README 与 `Documentation~`。

已接入 MikuLuaProfiler。`Deep Lua=false` 时，在 Edit Mode 调用 `perf_configure_lua({"deep_lua":true,"local":true})`，打开原 Lua Profiler 窗口，再进入 Play 并加载游戏 Lua。适配器保留原窗口回调，读取同一份真实采样；已经加载的 Lua 函数不能热开启深采样。使用步骤与字段语义见 [Lua-Adapter.md](unity-mcp-ext/Packages/com.project.performance-mcp/Documentation~/Lua-Adapter.md)。
