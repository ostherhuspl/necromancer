# Necromancer hardware acceptance

Use the GitHub Actions artifact named `Necromancer-1.0.0-rc.3-win-x64` from the exact candidate commit. The outer GitHub download contains a portable ZIP, a test-signed acceptance MSIX, its public certificate and `SHA256SUMS.txt`. Verify the files against the hashes. Extract the portable ZIP and choose `Necromancer.exe` from the extracted directory. `BUILD.txt` lists the source revision, .NET runtime and PresentMon version. The portable executable is unsigned and requires no certificate import.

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
| MSIX | Install using the instructions below. Launch Necromancer from Start, run a capture and confirm the recovery location and persistence through an app restart. Restore any repair before uninstalling. |

Use the **portable** build first if you want to test without package installation. Collect actual pass/fail observations and machine, driver and build details before clearing release gates.

## Install the acceptance MSIX

Do this only on a machine where you approve adding a test certificate to Windows trust. Use the certificate and MSIX from the same GitHub Actions artifact. In the extracted artifact folder, open **Windows PowerShell as Administrator** and compare these hashes with `SHA256SUMS.txt` and the successful Windows workflow log.

```powershell
Get-FileHash -Algorithm SHA256 -LiteralPath .\Necromancer-1.0.0-rc.3-Acceptance.cer, .\Necromancer-1.0.0-rc.3-Acceptance-x64.msix
```

If they match, import the public certificate into **Local Machine Trusted People** and install the signed package. This adds trust for that certificate to the machine. The certificate is temporary and intended for acceptance testing.

```powershell
Import-Certificate -FilePath .\Necromancer-1.0.0-rc.3-Acceptance.cer -CertStoreLocation 'Cert:\LocalMachine\TrustedPeople'
Add-AppxPackage -Path .\Necromancer-1.0.0-rc.3-Acceptance-x64.msix
```

After testing and restoring any active repairs, uninstall the acceptance app and remove the exact certificate you added. Keep the public certificate file until cleanup is complete.

```powershell
Get-AppxPackage -Name 'Necromancer.HardwareAcceptance' | Remove-AppxPackage
$cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new(
    (Resolve-Path '.\Necromancer-1.0.0-rc.3-Acceptance.cer').Path)
Remove-Item -LiteralPath "Cert:\LocalMachine\TrustedPeople\$($cert.Thumbprint)"
```

[Microsoft instructions for testing a self-signed MSIX](https://learn.microsoft.com/en-us/windows/msix/package/sign-msix-package-guide#testing-distribute-to-testers-with-a-self-signed-certificate)
