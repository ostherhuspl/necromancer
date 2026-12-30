# Necromancer

Necromancer is a local Windows gaming performance diagnostic tool. The current desktop build is **1.0.0-rc.5** for hardware acceptance. The commercial target is a one-time **USD 7.99** Microsoft Store purchase, with no subscriptions, ads or account requirement.

## Windows desktop

Open the successful **Windows release candidate** run in [GitHub Actions](https://github.com/ostherhuspl/necromancer/actions/workflows/desktop.yml) for the candidate commit. Download **Necromancer-1.0.0-rc.5-Windows-x64.exe** and open it directly on Windows 11 24H2 or newer on x64. It includes the desktop runtime, PresentMon, and their license notices. Windows security policy can warn or block unsigned downloads.

1. Press **Enter** or click **Start capture** for a hardware capture. For game frames, select **Frames and hardware** or **Frames only**, then choose the game by its window title. If the title is difficult to find, choose **Pick active window**, switch to the running game and leave it active for five seconds. Return to Necromancer, check the selected title and start the capture. Use **Show background processes** to select a process by name and ID when needed.
2. Captures are saved automatically in `%LOCALAPPDATA%\Necromancer\Captures` by default. Use **Save location** to change the destination and **Open capture folder** to review the last capture. The folder contains the hardware and per-adapter tables when enabled, the displayed-frame table when valid frames are available, and text and JSON reports.
3. Results opens automatically with the findings and a detailed report. If Windows denies a frame trace, Results offers a separate repeat test with your approval through Windows UAC. The app does not change ETW permissions or group membership.
4. Choose **Review and apply fixes** for the Windows changes currently available. It previews the observed setting and requested change, and applies the eligible batch only after you confirm. It can switch built-in Power saver to Balanced or restore a selected game from Idle or Below normal to Normal. Each change is verified and has its own recovery record. Use **Repairs** to restore the previous settings. Memory pressure gets in-app guidance and a Task Manager shortcut so you can choose which apps to close.
5. Use **Repeat test** and play the same route with the same game settings. When both runs have usable matching frame data, see the before-and-after comparison in **Benchmark**. You can also load an earlier `benchmark-run.json` there.

### How to read the measurements

- CPU and RAM come from Windows APIs. On systems with more than 64 logical processors, CPU utilization covers the primary Windows processor group. Disk activity, disk-backed paging and GPU usage come from Windows PDH. GPU metrics match the DXGI adapter LUID. Engine load is the busiest engine aggregated across processes on that adapter. Dedicated and shared allocations are separate from physical capacity, process budget or eviction evidence. Integrated adapters may expose little or no dedicated capacity.
- WDDM reports the primary temperature sensor on physical index 0 for each logical adapter. Driver support determines availability. The report uses a driver warning threshold only when the driver supplies one. CPU package, GPU hot-spot, VRAM junction and additional linked-device sensors are outside this build.
- The pinned PresentMon console measures displayed-frame duration. The app discards undisplayed rows, requires a dominant swap chain and joins display time to the nearest reliable hardware sample within 750 ms using Windows QPC. Wall-clock time is for display and export. Correlation is host-wide context and cannot establish causation or identify the renderer GPU.
- Average display FPS is 1000 divided by mean displayed duration. The 1% low is 1000 divided by the mean of the slowest ceil(1%) durations. Benchmark comparisons require at least 120 valid frames, at least 80% planned timestamp span, similar measured spans and matching workload metadata. Compare repeated runs to account for run-to-run variation.
- Missing readings appear as Unavailable and are blank in CSV. Some Windows ETW configurations restrict frame capture. Necromancer never elevates itself, changes ETW permissions or installs a sensor driver.

## Browser analyzer and PowerShell collector

Open `index.html` in a browser or run `python -m http.server 8000` in the repository. The web analyzer imports one CSV at a time, including HWiNFO, PresentMon, and the desktop's hardware and frame files. Verify detected columns, choose FPS or milliseconds, and select per-frame mode only for individual frame rows. Filter to the game process if present. Review the timeline, export JSON or print to PDF. Synchronization across native captures is a desktop feature. The browser supports CSV, TSV and semicolon-delimited input, UTF-8 with Windows-1252 fallback, and a 100 MB file limit. Synthetic demo data is labeled.

The standalone `collector.ps1` still captures Windows CIM performance counters and hardware inventory independently of the desktop. Run `powershell -NoProfile -File .\collector.ps1 -Seconds 120` from its directory. Import the generated CSV in the browser analyzer.

## Build and verification

- `node test.js` runs the web analyzer regression suite.
- `dotnet run --project tests/Necromancer.Tests.csproj -c Release` runs regression tests. On Windows it also reads native counters, runs a capture through report export, and verifies priority rollback on a disposable process.
- On Windows, run `.\packaging\Build-Windows.ps1` with the pinned SDK from `global.json` to build the standalone EXE. The Windows SDK is required for the separate MSIX build. CI runs the standalone file from an isolated directory and verifies startup, the default capture button, and the embedded PresentMon. With `-BuildTestPackage`, CI also signs and installs a separate test MSIX on its own runner. The hardware-test download contains the standalone EXE.
- To build a Store staging MSIX, supply `-StoreIdentityName`, `-StorePublisher` and `-StorePublisherDisplayName` from the exact Partner Center product identity. Set `-PackageVersion` for the intended submission. The script creates the package locally. It does not sign, submit, or publish it.

[Hardware acceptance](HARDWARE_ACCEPTANCE.md) · [Release checklist](RELEASE_CHECKLIST.md) · [Privacy](PRIVACY.md) · [Dependency licenses](THIRD_PARTY_NOTICES.md)
