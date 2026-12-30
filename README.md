# NECROMANCER
Local-first gaming telemetry diagnostics. Version 0.5.0 MVP.

## Run
Open `index.html` in a modern browser, or serve this directory using `python -m http.server 8000`. For GitHub Pages, publish the repository root from Settings > Pages. No dependencies or network requests. Start with the synthetic demo.

## Workflow
Export sensor logs from HWiNFO or frame logs from PresentMon as CSV. Import one file, verify detected columns, choose FPS or milliseconds and select per-frame mode only for actual individual frame rows. Filter to the game process if present. Review findings and export JSON or print to PDF. Separate captures are not synchronized or merged in this version. Same-row associations require metrics in the same CSV. The timeline is sample-index based, not time based. Thresholds are generic screening heuristics, not hardware-specific limits. 1% low is 1000 divided by the mean of the slowest ceil(1% of frames) frame times. Periodic FPS samples cannot establish true per-frame 1% lows. Input supports comma, semicolon and tab delimiters and decimal commas in quoted or semicolon-separated fields. UTF-8 with Windows-1252 fallback. HWiNFO date/time captures exclude non-data footer rows. Native presented frame time is preferred. Reported window 1% lows are distinct from session per-frame 1% lows. Duplicate sensor names show column numbers. Timestamps are shown in the event table and chart cursor. No settings are changed. Large captures can be slow; 100 MB input limit.

## Capture
Download `collector.ps1` and inspect its source. Run from PowerShell: `powershell -NoProfile -File .\collector.ps1 -Seconds 120`. It samples Windows CIM performance counters and writes a CSV and hardware inventory JSON to a new directory in the current folder. No administrator access, driver installation or execution policy changes are requested. If local policy blocks scripts, use an approved execution method. The collector prints live CPU/RAM/disk metrics to the console; it does not capture FPS, temperatures or GPU telemetry. Import the resulting CSV into the web application. Hardware models and a verified thermal limit can be entered manually. Session comparison is in-memory and requires comparable captures.

## Tests
`node test.js` (Node.js required only for tests). Browser integration and real-world exporter compatibility still require validation. Synthetic demo is not real telemetry.

## Roadmap
Timestamp alignment across sources, baseline comparison, hardware-specific thresholds, Windows event log importer, browser integration tests, localization, and larger-capture streaming.

## Privacy
No telemetry is transmitted by the application. Exported reports can contain source filenames and process names. Review before sharing.
## Desktop preview
Windows x64 portable WinForms application. Download the artifact from a successful Desktop build in Actions (GitHub sign-in required), extract the ZIP and open Necromancer.exe. No PowerShell or .NET installation required. Unsigned preview may trigger SmartScreen; verify the source and build before running. Native Windows API CPU and physical memory sampling, monotonic timing, live display, CSV export and optional browser analysis. No FPS, GPU sensors, temperatures or disk counters yet in this preview; use the existing collector or external CSVs for those metrics. No automatic upload. Runtime testing on Windows is pending.

## Desktop 0.5 preview
Live CPU/RAM chart (purple/blue), Windows PDH disk activity and busiest GPU engine estimate, collector CPU and working set, local text report. GPU metric is the busiest engine aggregated across processes, not dedicated GPU board utilization; unavailable counters are blank. VRAM, thermal sensors, FPS and automatic repairs remain unimplemented. Windows runtime validation pending. No settings modified.

## Desktop 0.6 preview
Background timer with serialized sampling and measured intervals; pages input/sec and page reads/sec (disk-backed hard faults, not necessarily pagefile); available physical memory and system commit load; aggregate dedicated/shared GPU memory across adapters in MiB (not per-GPU capacity or VRAM percentage); last periodic top private-memory process snapshot in local report. RAM threshold durations are interval estimates. Process names remain local unless the user shares the report. FPS, temperature, per-adapter capacity and repair remain pending. No system changes.

## 0.6.1 analyzer correction
Strict frame header matching; native collector captures must not infer frame timing from unrelated columns. New memory and collector metrics are visible in the web analyzer. Regression tests cover the native schema.
