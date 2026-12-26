# AutoTest UI-Rebuild

An isolated, virtual-only candidate containing two independent applications: Engineering and Production. It is not the formal AutoTest production software and has no real USB, CAN, UDS, FLASH, ECU, scanner, fixture, firmware, production database, or legacy project-format integration.

## Iteration entry point

Read the [iteration guide](docs/UI-ITERATION.md) and [scenario ledger](docs/scenarios/SCENARIO_LEDGER.md). Run `npm run ui:cycle -- list` to see focused paths, then `npm run ui:cycle -- observe --group foundation` for one path in each application and the isolation lab.

## Try the current UI-Rebuild branch

Start Engineering with no project. Edit a frame and select **将当前帧加入测试**. Create the project and first case together. Return through **打开收发**, change the data and add another frame. Reopen the project to compare the two steps. A virtual connection is only needed for sending. To try Production, import a compatible exported test project, map a scan marker in **工位设置**, then match a code and start. Changing the code requires a new match.

See the [scenario ledger](docs/scenarios/SCENARIO_LEDGER.md) for current evidence and open paths. Windows evidence below applies to an earlier revision.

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

## Previous Windows verification on 2026-12-24

- Source root commit: `e8c7624698b346f49fb3c99736cb5c11da303746` is a genuine parentless root on local `UI-Rebuild`; implementation and verification updates are ordinary descendants.
- That round’s full `npm run verify` passed boundary and TypeScript checks, 31 unit tests across 7 files, 2 module tests, all three Vite production builds, and 39 Playwright tests.
- Additional Engineering E2E cases prove IF branches, SWITCH cases and LOOP bodies can be edited independently and survive save/reopen; unapplied inspector drafts survive browser reload and can be discarded back to saved values; changes made after a run starts affect only the next input snapshot; CAN frame copy/delete, eight-case ordering and save/reopen, CAN ID filtering, raw/aggregate observation, two periodic tasks, per-task stop and stop-all work through the public service. Stopping an active test archives an interrupted result, and retry creates a separate run record. Adding a case while its save is pending no longer loses a subsequently typed case name.
- Production E2E coverage exercises preparation timeout, preflash verification failure, successful preflash followed by ordered cases, operator stop, and unexpected link loss during a TEST wait. Link loss stops the active case, leaves subsequent cases pending, preserves the cause in the aggregate record, and never presents PASS. The successful preflash path exposed and fixed a terminal progress snapshot bug that left the UI at 90% after the task completed.
- Wave capture now has a validated v1 JSON archive export/import path for raw samples. A Playwright path runs three isolated groups, verifies CAN1 samples do not bleed into the CAN0 group, saves/compares an explicit A/B reference, exports the raw archive, reloads the UI, imports the archive into the new virtual session, and rejects malformed metadata. Another path keeps waveform capture alive while switching to an Engineering project and running CAN send/wait steps, and verifies samples link back to actual virtual RX frames. Runtime tests prove test-stop interruption plus independent retry history. UDS module-lab E2E covers timeout, partial response, and an explicitly expected negative response. Flash module-lab E2E covers completed, injected verification failure, and operator-requested stop with manual virtual time.
- The developer-only module lab now has an independently registered read-only CAN frame-delta capability. It compares two recorded raw frames, uses the scoped public CAN port, keeps two instances isolated, and leaves an existing periodic task running when the view is closed. It is not exposed as an Engineering tool or TEST action.
- A module-lab screenshot of the comparison result was visually reviewed at 1366x768. Moving the result above the raw-frame table keeps the selected byte delta visible before scrolling. The screenshot is `test-results/visual/module-lab-can-frame-delta-verified-1366x768.png` and is ignored local evidence.
- `hosts/windows/AutoTest.Engineering/AutoTest.Engineering.csproj` Release build completed with 0 warnings and 0 errors.
- `hosts/windows/AutoTest.Production/AutoTest.Production.csproj` Release build completed with 0 warnings and 0 errors.
- After the T7 changes, both Release hosts were rebuilt and started from their exact output directories. Engineering PID 9292 showed `AutoTest · 工程调试` and Production PID 31688 showed `AutoTest · 生产检测`; both had nonzero window handles and reported responsive. EXE and DLL SHA-256 values are in the runtime log below, and the packaged Vite assets match the current builds. They retain separate WebView2 profiles under `%LOCALAPPDATA%\AutoTest\UI-Rebuild\engineering|production`.
- Browser viewport checks and screenshots cover 1366x768, 1920x1080, and 2560x1440. The 1366x768 Engineering home, test editor, and Production screen were visually inspected. This does not cover Windows display scaling or all interactive visual states.
- That round’s full module-lab 100,000-frame public-port test completed in 24.07 s, retaining 100,000 of 100,001 total sequence numbers. Its reported JavaScript heap delta was 107.5 MiB; earlier measurements varied, so this is not a stable memory bound. These are local virtual load measurements, not CAN hardware throughput claims.
- Vite reports minified chunks above 500 kB in all three app builds. The warning is retained as a performance gap rather than hidden by changing the threshold.

Full verification log: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\verify-t7-can-frame-delta-final.log`.
Engineering host log: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\AutoTest.Engineering-release-t7-retry.log`.
Production host log: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\AutoTest.Production-release-t7-retry.log`.
Windows runtime log: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\windows-runtime-t7.log`.
Packaged WebView2 asset parity log: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\host-asset-parity-t7.log`.
Browser screenshots: `test-results/visual/` (ignored local evidence, not committed).

## Current boundary

The UI and deterministic virtual runtime are usable for the evidenced paths, but the complete S01-S20 operating contract is not yet closed. The detailed gaps are in [the scenario ledger](docs/scenarios/SCENARIO_LEDGER.md). In particular, representative external DBC boundaries, full multi-signal/time-axis waveform comparisons, diagnostic history reuse, editor stop/crash recovery, production ambiguity/missing-dependency recovery, long-session recovery, and Windows scaling/interactive visual review remain open. Do not infer formal production readiness or physical behavior from these virtual results.
