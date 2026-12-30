# Commercial release checklist

## Candidate preparation

- [x] Native Windows hardware counters, per-adapter DXGI capacity and WDDM sensor support implemented with unavailable states.
- [x] Pinned PresentMon console integration, process selection, and QPC alignment implemented.
- [x] Local evidence reports, matched benchmarks, confirmation and persistent rollback implemented.
- [x] Browser analyzer and standalone PowerShell capture retained.
- [x] Privacy and runtime dependency redistribution notices prepared.
- [x] Direct standalone EXE upload and a separate test-signed MSIX deployment check configured in GitHub Actions.

## Acceptance and commercial release

- [ ] Windows candidate workflow green on the exact candidate commit. Record the run and artifact.
- [ ] Final Windows hardware acceptance passed on the target machine. Verify hybrid GPU mapping, available WDDM readings, real ETW capture and both repairs using the hardware acceptance plan.
- [ ] Standard-user and approved packaged install behavior verified. Record compatibility and unsupported cases.
- [ ] Project ownership, product name and rights to commercial distribution confirmed by the owner.
- [ ] Partner Center product identity and public privacy policy URL verified. Set the one-time USD 7.99 price for the US market and review regional price equivalents.
- [ ] Store-identity MSIX validated with the Windows App Certification Kit and Partner Center. Record certification and signing status with the submitted build.
- [ ] Owner approves Store submission and publication.

Keep acceptance evidence with the exact source SHA and artifact checksums.
