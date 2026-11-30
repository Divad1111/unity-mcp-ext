# Changelog

## 1.1.0 — 2026-11-30

- Backfill existing Miku window history with bounded copies, conservative timing provenance and independent runtime identity.
- Add summary counter distributions and missing-frame coverage, grouped by name, unit and source domain.
- Persist shared-clock frame-anchor frequency and measured Unity/Lua residuals; retain compatibility with existing raw frame-sync metadata.
- Index cross-source frame correlation for large captures, preserving duplicate and unmatched evidence.
- Instrument existing XLua LuaUpdater lifecycle callbacks during owned local Lua-inclusive captures and restore original delegates on completion/cancellation/reload.
- Add an optional real-XLua Demo probe, native Timeline comparisons, real controlled A/B capture tests and package-install verification.
- Read packageVersion from the installed UPM package. Publish the immutable `v1.1.0` Git revision and provide a manifest updater for projects locked to an older Git commit.

Known limits: vanilla remote Miku packets lack clock/session metadata; Lua Timeline/allocation stacks and automatic sample-level cross-language mapping remain capability-dependent. macOS, hardware Player/GPU and independent Miku overhead still require their target environments.
