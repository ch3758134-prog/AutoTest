# Initial scenario ledger

Contract: [`docs/project-management/UI-REBUILD-20261224.md`](../project-management/UI-REBUILD-20261224.md). This ledger reports executable evidence and remaining gaps. `PARTIAL` means a real UI path or supporting lower-level check exists, while at least one required branch or lifecycle invariant remains unverified.

## Scenario status

| ID | Status | Evidence in this candidate | Remaining gap |
|---|---|---|---|
| S01 | PARTIAL | Fresh Playwright contexts open Engineering and Production independently; initial Engineering is disconnected. Both Windows hosts started with separate WebView2 profiles. | Windows reopen and isolation across persisted host data have not been exercised through host windows. |
| S02 | PARTIAL | Engineering E2E enumerates virtual stations, selects a second station, connects, disconnects and reconnects; module-lab E2E deterministically injects `connected → lost`, displays the distinct lost reason, interrupts the active periodic task, reconnects without reviving the old task, and verifies manual disconnect cancels a pending fault; Production E2E injects the same fault during a waiting TEST step and verifies the active case is interrupted, later cases remain pending, and a reasoned aggregate record is written. | Persisted host-session isolation and real process recovery remain unverified. |
| S03 | PARTIAL | Engineering E2E covers frame edit, copy/delete, single send, ID filtering, raw/aggregate observation, periodic start, stopping one task separately from stop-all, pause and history paging. A concurrent wave capture plus TEST CAN send/wait path keeps the capture active and links samples to actual virtual RX frame sequence numbers. 100k virtual frame path is measured in module-lab. | Real CAN behavior and multi-session ownership outside the isolated virtual instance remain unverified. |
| S04 | PARTIAL | DBC text import/parse, message/signal tables, Factor/Offset editing, save/reopen, raw extension/comment/enumeration preservation, decode, and live signal-to-exact-CAN-frame navigation are covered. | Broader representative external DBC format boundaries and reference/version mismatch recovery remain incomplete. |
| S05 | PARTIAL | Engineering E2E sets K1 and K20, sends mask `0x80001`, observes virtual feedback, toggles IGN, and checks the evidence caveat. | Repeated action definitions and correlated ECU response behavior are not yet covered; state is explicitly virtual. |
| S06 | PARTIAL | UDS UI edits and saves a multi-step preset, executes in order, and shows per-request responses. Module-lab E2E drives timeout, partial and explicitly expected negative outcomes. | Diagnostic history reuse, recovery from each outcome, and complete response matching rules remain incomplete. |
| S07 | PARTIAL | Firmware selection and the isolated virtual flash task/status surface are present. Production E2E injects a deterministic flash verification failure, observes progress and confirms the test stage is blocked. | Standalone flash progress, stop, success and recovery paths are not all covered. No real erase/security algorithm exists. |
| S08 | PARTIAL | Waveform E2E starts and stops isolated groups, checks source and signal separation, cursor A/B values, explicit reference comparison, raw capture export/import and malformed archive rejection. | Long capture recovery, missing-signal/common-window coverage, and broader multi-signal tolerance cases remain incomplete. |
| S09 | PARTIAL | Independent waveform groups retain separate CAN0/CAN1 source, capture, signal selection, cursors and reference comparison. An E2E round trip verifies data does not bleed across groups. | Full multi-signal display, aligned negative/zero time-axis and per-signal tolerance behavior still need scenario coverage. |
| S10 | PARTIAL | E2E creates an empty project, adds a case and step, saves, reloads, and edits the saved content. | Promoting a live CAN/DBC/bench/wave action into a project and resolving missing referenced files are incomplete. |
| S11 | PARTIAL | Ordered cases, action insertion, branch-specific IF/SWITCH/LOOP editing, collapse/search, staged editing, undo/redo, eight-case reordering and save/reopen are covered by the editor and E2E paths. | Full evidence-reference authoring remains incomplete. |
| S12 | PARTIAL | E2E covers run-to, skip, structured pause/resume, step result, immutable input snapshot, stopping a running case as interrupted, and retrying into a distinct run record. | Recovery after application/process failure and durable continuation from persisted run history remain unverified. |
| S13 | PARTIAL | Save/reopen, duplicate, import/export and staged draft behavior have executable coverage. | Shared-vs-independent copies, missing-reference repair, crash recovery and long-lived return behavior remain open. |
| S14 | PARTIAL | E2E proves a periodic CAN task stays alive across a module view change, observer pause is separate from task stop, and an active waveform capture shares the explicit virtual service instance while a TEST performs CAN send/wait. | Explicit incompatible-operation conflict handling, multi-instance contention and recovery paths remain incomplete. |
| S15 | PARTIAL | Engineering export is imported in a separate Production browser context, the test content is reused, and Production writes its own case/aggregate records while Engineering history remains unchanged. | File/version mismatch, same-name different project, missing dependency and round-trip export-back checks remain open. |
| S16 | PARTIAL | Production E2E covers no-match, overlapping mappings that block START and recover after editing the mapping, stale mapping to a missing imported project that blocks START and recovers after re-import, complete scan-text retention, unique match and explicit START. A deterministic preparation-timeout path blocks START completion and archives a not-run record. | Recovery from incompatible exchange versions and missing required external file content remains incomplete. |
| S17 | PARTIAL | Production E2E follows virtual scan, explicit START, successful preflash, ordered cases, result and record. A retest repeats preflash and the full test and keeps two independent records. | Station cleanup semantics and long-running station recovery are not fully covered. |
| S18 | PARTIAL | Virtual runtime tests assert non-pass outcomes and storage failure behavior. Production UI E2E covers preparation timeout, preflash failure, operator stop, and unexpected connection loss. The disconnect path stops the active TEST, leaves later cases pending, persists the loss reason in the aggregate interrupted record, and does not show PASS. | Process exit recovery and restart from a durable interrupted production record remain unverified end to end. |
| S19 | PARTIAL | Engineering record E2E covers execution record, case name, detail, note, search, export and confirmed delete. The cross-app exchange E2E confirms Production-owned records do not appear in Engineering history. | Historical definition/source evidence navigation remains incomplete. |
| S20 | PARTIAL | Runtime tests exercise 100k bounded CAN history and pagination. The latest module-lab run measured 100,000 virtual TX in 24.96 s and retained 100,000 of 100,001 sequence numbers; heap delta was 50.5 MiB, with prior values varying. Viewport tests cover 1366x768, 1920x1080 and 2560x1440. | Heap delta is variable and not a memory bound. Windows 100/125/150% scale, running-task resize, memory reclamation, abnormal browser exit/reopen and stored-setting recovery remain unverified. This virtual measurement is not a hardware timing claim. |

## Architecture evidence

- **T0 dependency boundary:** `npm run check` runs `scripts/check-boundaries.mjs`; it checks 76 source files and confirms injected contract violations and package cycles are rejected. Strict TypeScript checks passed for all workspaces.
- **T1 contracts/runtime:** `npm run test:unit` passed 30 tests across 6 files, covering deterministic clock, isolated storage, typed port outcomes, runtime state, frame history pagination, evidence event ranges, capture-to-RX linkage, interrupted-run history and independent retry.
- **T2 isolated modules:** `npm run test:module` passed 1 React module test. The module-lab E2E separately checks two capability instances with isolated connection, CAN and bench state. This does not yet meet the contract's per-feature failure/long-data matrix.
- **T3 composition:** the Engineering-to-Production exchange E2E and module-lab instance isolation test passed. The new concurrent wave capture plus TEST CAN send/wait path also passed and verified sample-to-RX linkage. Two-wave-group and cross-process persistence composition remain open.
- **T4 end-to-end:** latest `npm run verify` passed 37 tests in isolated Playwright contexts, including production no-match/ambiguous/missing-project mapping recovery, preparation timeout, preflash failure, successful preflash with ordered cases, retest, operator-stop and connection-loss records, Engineering editor/DBC/CAN/bench/UDS/waveform paths, CAN frame copy/delete, eight-case reorder persistence, interrupted-run retry, module isolation and responsive geometry. It exercises browser products, not a device or the WebView2 DOM.
- **T5 visual/performance:** `tests/e2e/visual.spec.ts` saved three viewport screenshots for each product and a 1366x768 editor screenshot. The 1366x768 Engineering and Production images were visually reviewed; the single-page shell fills the viewport and the captured states show no horizontal page overflow. Geometry assertions also cover 1920x1080 and 2560x1440. The 100k-frame timing and varying heap deltas are recorded above. Windows DPI scaling and all interactive visual states are not measured.
- **T6 Windows hosts:** both .NET 10 Release builds passed with 0 warnings/0 errors after the current scenario changes. Fresh processes PID 2360 and PID 17904 were started from the Engineering and Production Release output paths. Their main titles were `AutoTest · 工程调试` and `AutoTest · 生产检测`, both had nonzero window handles and reported responsive. Exact EXE/DLL SHA-256 evidence is in `windows-runtime-post-scenario.log`. Saving/reopening workflows through these host windows are not exercised.
- **T7 extensibility/fault detection:** static boundary mutation rejection and module-lab public-port load/isolation are evidenced. A complete new-action/new-capability/service-replacement proof and the required controlled layout/source/task-close fault cases are not complete.

## Verification record

Date: 2026-12-24
Source root commit: `e8c7624698b346f49fb3c99736cb5c11da303746` (parentless root on local `UI-Rebuild`; current implementation commits are descendants). The selected owner-account GitHub connector cannot create a parentless commit because its commit API requires a parent SHA. Local SSH authenticates as `3105696055`, not the selected owner, and was not used. No remote ref was changed.

Commands:

```text
npm run verify
dotnet build hosts/windows/AutoTest.Engineering/AutoTest.Engineering.csproj -c Release --no-restore
dotnet build hosts/windows/AutoTest.Production/AutoTest.Production.csproj -c Release --no-restore
```

Results:

- `npm run verify`: exit 0; boundary/type checks pass; 30 unit tests pass; 1 module test passes; Engineering, Production and module-lab Vite builds pass; 37 Playwright tests pass.
- Each WPF host Release build: exit 0, 0 warnings, 0 errors.
- Vite build emits its existing >500 kB minified chunk warning for all three apps; this was not suppressed.
- Visual evidence: local ignored directory `test-results/visual/`.
- Full log: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\verify-ui-scenarios-missing-dependency.log`.
- Host logs: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\AutoTest.Engineering-release-post-scenario.log` and `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\AutoTest.Production-release-post-scenario.log`.
- Windows runtime log: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\windows-runtime-post-scenario.log`.

This evidence establishes a useful virtual UI candidate, not completion of all S01-S20 or formal production readiness. Hardware and real-world behavior remain outside this branch's scope.
