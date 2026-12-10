# Changelog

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
