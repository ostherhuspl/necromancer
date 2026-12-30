# Necromancer hardware acceptance

Download **Necromancer-1.0.0-rc.5-Windows-x64.exe** from the successful Windows workflow for the candidate commit. The workflow log records the source revision and SHA-256. Open the downloaded file directly. It includes .NET and PresentMon and uses no installer or test certificate. Windows security policy can warn or block unsigned downloads.

On the first screen, press **Enter** or click **Start capture** to check live hardware readings. The default destination is `%LOCALAPPDATA%\Necromancer\Captures`. Use **Save location** to choose a different folder and **Open capture folder** to review the last capture.
Use a Windows 11 24H2 or newer x64 machine. On a hybrid laptop, test the iGPU and dGPU under idle, load and switchable graphics. Test at least one additional supported driver or vendor configuration if available.

| Area | Acceptance criteria |
| --- | --- |
| Hardware | CPU, available RAM, commit and disk behavior track established Windows tools under idle and load. A missing counter reads Unavailable in the UI and is blank in CSV. |
| GPU | Adapter model names and dedicated capacity reconcile with Windows or vendor inventory. Loads and memory usage change on the expected LUID under each selected workload. Verify the engine metric's scope before comparing it with vendor board utilization. |
| Thermal | Compare exposed WDDM temperatures against a trusted hardware tool on the same adapter. Check idle and load, driver warning reporting, unsupported sensors, and dGPU sleep behavior. |
| Game picker | In a frame capture mode, verify that visible windows appear by title and Start stays disabled until you choose a target. Pick a running game by title, then repeat with Pick active window and the five-second countdown. Verify that Show background processes reveals name-and-PID entries and that a game restart clears a stale choice when refreshed. |
| Frame capture | Capture an actual game for 60 seconds with Frames and hardware. Confirm the selected PID, sample count, expected display FPS, and nearest signed hardware offsets no greater than 750 ms. Inspect a known hitch and verify that the report describes timing and evidence without claiming causation. |
| Failure modes | Test an inaccessible ETW session, an ended process, a stopped capture and hardware-only mode. Ensure useful status, no synthesized frame data, and no left-over raw CSV after a normal stop. |
| Benchmark | Record matched runs in the same scene with the same label, settings, duration and AC state. Compare before and after a repair and repeat with Frames only vs. Frames and hardware. Check that a mismatch blocks comparison. |
| Repairs | On a machine with built-in Power saver active, preview and cancel, then apply Balanced and verify the Windows plan. Restart Necromancer and restore the original plan. For priority use a disposable game/test process at Below normal or Idle. Cancel once, then apply and restore. Verify that an unrelated change or exited process blocks automatic restoration. |
| Desktop | Verify tab order, keyboard use, high contrast, 100% and 150% scaling, report scrolling and window resize. Confirm that saving, loading and exporting work offline. |
| Store packaging | Windows CI separately signs and registers a test MSIX. A future Store build should be checked for Start menu launch, capture and recovery persistence under its own Store identity. |

Collect actual pass/fail observations and machine, driver and build details before clearing release gates.
