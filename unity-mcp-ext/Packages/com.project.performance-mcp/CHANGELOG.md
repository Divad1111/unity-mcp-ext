# Changelog

## 1.2.0 — 2026-12-12

- 新增 4 个可选 `netmsg_*` 工具，查询现有 Honor 网络日志。二进制解码、条件筛选和计数聚合在本地执行，默认响应不包含日志正文。
- 支持三值内容条件、元数据与 JSON 路径、正则超时、消息数与文本出现次数、分组与数值统计，以及冻结快照分页。
- 支持按请求顺序读取最多 20 个指定 ID 的详情、显式原始字节分块、逐条错误和 64 KiB 响应上限。
- 随包提供 Honor 公开快照与结构化解析桥接补丁，支持限定来源的回复上下文、有界解析缓存，以及部分解析和无法解析的诊断。
- 网络日志查询仅在有任务时挂接编辑器更新；快照按 64 KiB 分块复制并预留额度，详情仅复制所选负载和必要的请求元数据。复用反射访问器及快照内哈希，原 Erl 展示路径不再创建查询结果对象。

## 1.1.1 — 2026-12-10

- Add `perf_configure_lua` to persist original Miku Deep Lua/local startup settings in Edit Mode before creating the Lua VM.
- Expose actual Deep Lua, hook, VM and restart prerequisites. Explicit `start_lua=true` fails before Unity recording changes when Miku is not ready.
- Preserve externally owned native sampling and refuse runtime configuration changes instead of silently toggling a flag that cannot instrument already-loaded scripts.
- Normalize Miku absolute chunk paths inside the current project to relative source paths while preserving source line evidence.
- Verify real game Sample/adapter calls, total and self timing equality and the live-session configuration guard against the actual Miku assembly.

## 1.1.0 — 2026-11-30

- Backfill existing Miku window history with bounded copies, conservative timing provenance and independent runtime identity.
- Add summary counter distributions and missing-frame coverage, grouped by name, unit and source domain.
- Persist shared-clock frame-anchor frequency and measured Unity/Lua residuals; retain compatibility with existing raw frame-sync metadata.
- Index cross-source frame correlation for large captures, preserving duplicate and unmatched evidence.
- Instrument existing XLua LuaUpdater lifecycle callbacks during owned local Lua-inclusive captures and restore original delegates on completion/cancellation/reload.
- Add an optional real-XLua Demo probe, native Timeline comparisons, real controlled A/B capture tests and package-install verification.
- Read packageVersion from the installed UPM package. Publish the immutable `v1.1.0` Git revision and provide a manifest updater for projects locked to an older Git commit.

Known limits: vanilla remote Miku packets lack clock/session metadata; Lua Timeline/allocation stacks and automatic sample-level cross-language mapping remain capability-dependent. macOS, hardware Player/GPU and independent Miku overhead still require their target environments.
