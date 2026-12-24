# AutoTest UI-Rebuild

An isolated, virtual-only candidate containing two independent applications: Engineering and Production. It is not the formal AutoTest production software and has no real USB, CAN, UDS, FLASH, ECU, scanner, fixture, firmware, production database, or legacy project-format integration.

## Start the two Windows applications

Requirements are Node.js 24, npm 11, .NET 10, and the evergreen WebView2 Runtime.

From this repository root, use one of the independent launchers:

```powershell
.\Start-Engineering.cmd
.\Start-Production.cmd
```

Each launcher builds its own web bundle and opens its own WPF/WebView2 host. The hosts use separate WebView2 user-data directories under `%LOCALAPPDATA%\AutoTest\UI-Rebuild\engineering` and `%LOCALAPPDATA%\AutoTest\UI-Rebuild\production`.

Browser development and verification:

```powershell
npm ci
npm run start:engineering
npm run start:production
npm run start:module-lab
npm run verify
```

`module-lab` is a developer-only instance isolation and load-test environment. It is not included in either product entry point.

## Verified on 2026-12-24

- Source root commit: `e8c7624698b346f49fb3c99736cb5c11da303746` (parentless root on local `UI-Rebuild`).
- The final `npm run verify` completed successfully: boundary checks and TypeScript checks, 23 unit tests, 1 module test, all three Vite production builds, and 12 Playwright tests.
- `hosts/windows/AutoTest.Engineering/AutoTest.Engineering.csproj` Release build completed with 0 warnings and 0 errors.
- `hosts/windows/AutoTest.Production/AutoTest.Production.csproj` Release build completed with 0 warnings and 0 errors.
- Both Release Windows processes were started from their build output directories. Their separate windows, executable paths, WebView2 child processes, and isolated user-data folders were observed.
- Browser viewport checks and screenshots cover 1366x768, 1920x1080, and 2560x1440. The 1366x768 Engineering home, test editor, and Production screen were visually inspected. This does not cover Windows display scaling or all interactive visual states.
- The module-lab 100,000-frame public-port test completed twice in 25.87 s and 25.10 s, retaining 100,000 of 100,001 total sequence numbers. Reported JavaScript heap deltas varied from 36.4 MiB to 152.2 MiB, so this is not a stable memory bound. These are local virtual load measurements, not CAN hardware throughput claims.
- Vite reports minified chunks above 500 kB in all three app builds. The warning is retained as a performance gap rather than hidden by changing the threshold.

Full verification log: `C:\Users\ming\AppData\Local\Temp\AutoTest-UI-Rebuild-Verification\verify-final-2.log`.
Engineering host log: `C:\Users\ming\AppData\Local\Temp\AutoTest-UI-Rebuild-Verification\AutoTest.engineering-release-2.log`.
Production host log: `C:\Users\ming\AppData\Local\Temp\AutoTest-UI-Rebuild-Verification\AutoTest.production-release-2.log`.
Browser screenshots: `test-results/visual/` (ignored local evidence, not committed).

Remote publication is pending. The selected GitHub account is `ch3758134-prog`, while this Windows Git SSH session authenticates as `3105696055`; no push was made using the unselected identity.

## Current boundary

The UI and deterministic virtual runtime are usable for the evidenced paths, but the complete S01-S20 operating contract is not yet closed. The detailed gaps are in [the scenario ledger](docs/scenarios/SCENARIO_LEDGER.md). In particular, complete DBC fidelity, multi-group waveform workflows, all diagnostic/flash failure branches in the UI, test-editor structural operations and recovery, all production fault/retest paths, and Windows scaling/interaction review remain open. Do not infer formal production readiness or physical behavior from these virtual results.
