# Initial scenario ledger

Contract: [`docs/project-management/UI-REBUILD-20261224.md`](../project-management/UI-REBUILD-20261224.md). This ledger reports executable evidence and remaining gaps. `PARTIAL` means a real UI path or supporting lower-level check exists, while at least one required branch or lifecycle invariant remains unverified.

## Scenario status

| ID | Status | Evidence in this candidate | Remaining gap |
|---|---|---|---|
| S01 | PARTIAL | Fresh Playwright contexts open Engineering and Production independently; initial Engineering is disconnected. Both Windows hosts started with separate WebView2 profiles. | Windows reopen and isolation across persisted host data have not been exercised through host windows. |
| S02 | PARTIAL | Module-lab checks two capability instances with separate connection state. Production E2E covers station mapping and a successful scan match. | Full enumerate/select/connect/disconnect/reconnect and unexpected disconnect recovery are not covered end to end. |
| S03 | PARTIAL | Engineering E2E covers CAN frame edit, single send, periodic start/stop, pausing the observer, paging history, and leaving/returning while a periodic task remains active. 100k virtual frame path is measured in module-lab. | Aggregate filtering, explicit stop-all, copy/delete editing, and concurrent capture/test ownership remain incomplete. |
| S04 | PARTIAL | DBC text import/parse, message/signal tables, Factor/Offset editing, save/apply, decode surface, and codec/runtime unit checks exist. | Representative real-text round-trip, format-boundary errors, old raw-byte immutability, and E2E signal-to-frame navigation are not yet evidenced. |
| S05 | PARTIAL | Engineering E2E sets K1 and K20, sends mask `0x80001`, observes virtual feedback, toggles IGN, and checks the evidence caveat. | Repeated action definitions and correlated ECU response behavior are not yet covered; state is explicitly virtual. |
| S06 | PARTIAL | UDS UI edits and saves a multi-step preset, executes in order, and shows per-request response results. Runtime unit cases cover protocol outcome classes. | Timeout/NRC/partial response branches are not all driven and recovered through the UI; diagnostic history reuse is incomplete. |
| S07 | PARTIAL | Firmware selection and the isolated virtual flash task/status surface are present. Production E2E injects a deterministic flash verification failure, observes progress and confirms the test stage is blocked. | Standalone flash progress, stop, success and recovery paths are not all covered. No real erase/security algorithm exists. |
| S08 | PARTIAL | Waveform UI and virtual sample/reference surfaces exist. | Multi-signal acquisition, trigger/stop, negative relative time, crop and saved-reference lifecycle do not yet form a fully evidenced path. |
| S09 | NOT IMPLEMENTED | No complete independent multi-wave-group comparison path is evidenced. | Independent source, signal definition, cursor, scale, saved comparison, and frame navigation across two groups. |
| S10 | PARTIAL | E2E creates an empty project, adds a case and step, saves, reloads, and edits the saved content. | Promoting a live CAN/DBC/bench/wave action into a project and resolving missing referenced files are incomplete. |
| S11 | PARTIAL | Ordered cases, action insertion, nested target selection, staged editing, undo/redo and save paths are implemented in the editor surface. | Eight-case-scale reordering, branch-specific editing across all IF/SWITCH/LOOP forms, collapse/search, and full evidence-reference authoring lack E2E coverage. |
| S12 | PARTIAL | E2E runs an edited case and reads step results. UI exposes run-to, skip, pause/resume, stop controls. | Dedicated run-to/skip/pause/stop/failed-run paths and next-run input snapshot behavior are not all covered end to end. |
| S13 | PARTIAL | Save/reopen, duplicate, import/export and staged draft behavior have executable coverage. | Shared-vs-independent copies, missing-reference repair, crash recovery and long-lived return behavior remain open. |
| S14 | PARTIAL | E2E proves a periodic CAN task stays alive across a module view change and observer pause is separate from task stop. | Simultaneous test/capture conflicts and ownership/recovery paths are not complete. |
| S15 | PARTIAL | Engineering export is imported in a separate Production browser context and the test content is reused. | File/version mismatch, same-name different project, missing dependency and round-trip export-back checks remain open. |
| S16 | PARTIAL | Production E2E configures a station mapping, retains complete scan text, matches uniquely, and remains waiting for explicit START. A deterministic preparation-timeout path blocks START completion and archives a not-run record. | Ambiguous-match, missing-dependency and mismatch recovery paths still need UI E2E coverage. |
| S17 | PARTIAL | Production E2E follows a successful virtual scan, explicit START, test execution, result and record path. It also injects preflash verification failure before test execution. | Full successful fixture/IGN/ECU-ready/preflash chain, complete ordered multi-case flow, retest and station cleanup semantics are not fully covered. |
| S18 | PARTIAL | Virtual runtime tests assert non-pass outcomes and storage failure behavior. Production UI E2E covers preparation timeout and preflash failure as distinct records. | Test failure, operator stop, disconnect, exit and recovery paths remain unverified end to end. |
| S19 | PARTIAL | Engineering record E2E covers execution record, case name, detail, note, search, export and confirmed delete. | Cross-application record isolation and historical definition/source evidence navigation are incomplete. |
| S20 | PARTIAL | Runtime tests exercise 100k bounded CAN history and pagination. Two module-lab runs measured 100,000 virtual TX in 25.87 s and 25.10 s, each retaining 100,000 of 100,001 total sequence numbers. JavaScript heap deltas varied between 152.2 MiB and 36.4 MiB. Viewport tests and screenshots cover 1366x768, 1920x1080 and 2560x1440; 1366x768 screens were visually inspected. | Heap delta is variable and not a memory bound. Windows 100/125/150% scale, running-task resize, memory reclamation, abnormal browser exit/reopen and stored-setting recovery remain unverified. This virtual measurement is not a hardware timing claim. |

## Architecture evidence

- **T0 dependency boundary:** `npm run check` runs `scripts/check-boundaries.mjs`; it checks 76 source files and confirms injected contract violations and package cycles are rejected. Strict TypeScript checks passed for all workspaces.
- **T1 contracts/runtime:** `npm run test:unit` passed 23 tests across 6 files, covering deterministic clock, isolated storage, typed port outcomes, runtime state and frame history pagination.
- **T2 isolated modules:** `npm run test:module` passed 1 React module test. The module-lab E2E separately checks two capability instances with isolated connection, CAN and bench state. This does not yet meet the contract's per-feature failure/long-data matrix.
- **T3 composition:** the Engineering-to-Production exchange E2E and module-lab instance isolation test passed. Two-wave-group and capture-to-history composition remain open.
- **T4 end-to-end:** final `npm run test:e2e` passed 12 tests in isolated Playwright contexts, including scan mapping and production preparation-timeout/flash-failure record paths. It exercises browser products, not a device or the WebView2 DOM.
- **T5 visual/performance:** `tests/e2e/visual.spec.ts` saved three viewport screenshots for each product and a 1366x768 editor screenshot. Geometry assertions and image review found no horizontal document overflow in these captured states. The 100k-frame timing and varying heap deltas are recorded above. DPI scale is not measured.
- **T6 Windows hosts:** both .NET 10 Release builds passed with 0 warnings/0 errors. `AutoTest.Engineering.exe` and `AutoTest.Production.exe` were started from their exact Release output paths; process IDs, window titles/handles, WebView2 child processes and separate profile directories were observed. Saving/reopening workflows through these host windows was not exercised.
- **T7 extensibility/fault detection:** static boundary mutation rejection and module-lab public-port load/isolation are evidenced. A complete new-action/new-capability/service-replacement proof and the required controlled layout/source/task-close fault cases are not complete.

## Verification record

Date: 2026-12-24
Source candidate commit: `e8c7624698b346f49fb3c99736cb5c11da303746` (single parentless root commit on local `UI-Rebuild`).
Remote state: branch `UI-Rebuild` was not found. The selected owner account is available through the GitHub connector, but local SSH authenticates as `3105696055`; no push was attempted under that different identity. Publication remains pending an authorized owner credential path.

Commands:

```text
npm run verify
dotnet build hosts/windows/AutoTest.Engineering/AutoTest.Engineering.csproj -c Release
dotnet build hosts/windows/AutoTest.Production/AutoTest.Production.csproj -c Release
```

Results:

- `npm run verify`: exit 0; boundary/type checks pass; 23 unit tests pass; 1 module test passes; Engineering, Production and module-lab Vite builds pass; 12 Playwright tests pass.
- Each WPF host Release build: exit 0, 0 warnings, 0 errors.
- Vite build emits its existing >500 kB minified chunk warning for all three apps; this was not suppressed.
- Visual evidence: local ignored directory `test-results/visual/`.
- Full log: `C:\Users\ming\AppData\Local\Temp\AutoTest-UI-Rebuild-Verification\verify-final-2.log`.
- Host logs: `C:\Users\ming\AppData\Local\Temp\AutoTest-UI-Rebuild-Verification\AutoTest.engineering-release-2.log` and `C:\Users\ming\AppData\Local\Temp\AutoTest-UI-Rebuild-Verification\AutoTest.production-release-2.log`.

This evidence establishes a useful virtual UI candidate, not completion of all S01-S20 or formal production readiness. Hardware and real-world behavior remain outside this branch's scope.
