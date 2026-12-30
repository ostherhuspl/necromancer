# Necromancer hardware acceptance

Use the GitHub Actions artifact named `Necromancer-1.0.0-rc.1-win-x64` from the exact candidate commit. The outer GitHub download contains a portable ZIP, one acceptance MSIX and `SHA256SUMS.txt`. Verify the hashes of both inner packages. Extract the portable ZIP and choose `Necromancer.exe` from the extracted directory. `BUILD.txt` lists the source revision, .NET runtime and PresentMon version. The acceptance binaries are unsigned.

Use a Windows 11 24H2 or newer x64 machine. On a hybrid laptop, test the iGPU and dGPU under idle, load and switchable graphics. Test at least one additional supported driver or vendor configuration if available.

| Area | Acceptance criteria |
| --- | --- |
| Hardware | CPU, available RAM, commit and disk behavior track established Windows tools under idle and load. A missing counter reads Unavailable in the UI and is blank in CSV. |
| GPU | Adapter model names and dedicated capacity reconcile with Windows or vendor inventory. Loads and memory usage change on the expected LUID under each selected workload. Verify the engine metric's scope before comparing it with vendor board utilization. |
| Thermal | Compare exposed WDDM temperatures against a trusted hardware tool on the same adapter. Check idle and load, driver warning reporting, unsupported sensors, and dGPU sleep behavior. |
| Frame capture | Capture an actual game for 60 seconds with Frames and hardware. Confirm the selected PID, sample count, expected display FPS, and nearest signed hardware offsets no greater than 750 ms. Inspect a known hitch and verify that the report describes timing and evidence without claiming causation. |
| Failure modes | Test an inaccessible ETW session, an ended process, a stopped capture and hardware-only mode. Ensure useful status, no synthesized frame data, and no left-over raw CSV after a normal stop. |
| Benchmark | Record matched runs in the same scene with the same label, settings, duration and AC state. Compare before and after a repair and repeat with Frames only vs. Frames and hardware. Check that a mismatch blocks comparison. |
| Repairs | On a machine with built-in Power saver active, preview and cancel, then apply Balanced and verify the Windows plan. Restart Necromancer and restore the original plan. For priority use a disposable game/test process at Below normal or Idle. Cancel once, then apply and restore. Verify that an unrelated change or exited process blocks automatic restoration. |
| Desktop | Verify tab order, keyboard use, high contrast, 100% and 150% scaling, report scrolling and window resize. Confirm that saving, loading and exporting work offline. |
| MSIX | On an approved test machine, install the acceptance package using `Add-AppxPackage -Path "<acceptance.msix>" -AllowUnsigned` in elevated PowerShell, if local policy permits. Launch the package, run a capture and confirm the recovery location and persistence through an app restart. Restore any repair before uninstalling. |

Use the **portable** build first if you want to test without package installation. Collect actual pass/fail observations and machine, driver and build details before clearing release gates.
