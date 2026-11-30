# Unity Performance MCP

独立 UPM 包位于 [com.project.performance-mcp](unity-mcp-ext/Packages/com.project.performance-mcp/README.md)，示例 Unity 工程位于 `unity-mcp-ext/`，基线为 Unity **2022.3.62f2**。

扩展现有 CoplayDev/unity-mcp，提供真实 CPU Hierarchy、Timeline、GC、流事件与等待分析、不可变采集、分页、Lua Provider 接口、基线对比和回归检查。没有新增服务端，没有修改上游源码。

工程 manifest 固定 upstream 10.3.0 的 Git commit，打开工程后让 Package Manager 完成解析。独立包也可通过 Package Manager → Add package from disk 安装。详细安装、调用顺序、限制和验证结果见包内 README 与 `Documentation~`。

已提供 MikuLuaProfiler 只读适配器：检测项目中的真实插件后自动注册，保留原窗口回调并缓存真实采样。插件缺失时仍返回 `PROVIDER_UNAVAILABLE`。使用步骤与字段语义见包内 [Lua-Adapter.md](unity-mcp-ext/Packages/com.project.performance-mcp/Documentation~/Lua-Adapter.md)。
