# Initial scenario ledger

Contract: [`docs/project-management/UI-REBUILD-20261224.md`](../project-management/UI-REBUILD-20261224.md). This ledger reports executable evidence and remaining gaps. `PARTIAL` means a real UI path or supporting lower-level check exists, while at least one required branch or lifecycle invariant remains unverified.

## Scenario status

| ID | Status | Evidence in this candidate | Remaining gap |
|---|---|---|---|
| S01 | PARTIAL | Fresh Playwright contexts open Engineering and Production independently; initial Engineering is disconnected. Both Windows hosts started with separate WebView2 profiles. | Windows reopen and isolation across persisted host data have not been exercised through host windows. |
| S02 | PARTIAL | Engineering E2E enumerates virtual stations, selects a second station, connects, disconnects and reconnects; module-lab E2E deterministically injects `connected → lost`, displays the distinct lost reason, interrupts the active periodic task, reconnects without reviving the old task, and verifies manual disconnect cancels a pending fault; Production E2E injects the same fault during a waiting TEST step and verifies the active case is interrupted, later cases remain pending, and a reasoned aggregate record is written. | Persisted host-session isolation and real process recovery remain unverified. |
| S03 | PARTIAL | Engineering E2E covers frame edit, copy/delete, single send, ID filtering, raw/aggregate observation, periodic start, stopping one task separately from stop-all, pause and history paging. A concurrent wave capture plus TEST CAN send/wait path keeps the capture active and links samples to actual virtual RX frame sequence numbers. Module-lab's isolated read-only frame-delta view compares raw bytes from the same scoped CAN history. 100k virtual frame path is measured in module-lab. | The delta capability is a module-lab experiment and is not yet an Engineering manual or TEST action. Real CAN behavior and multi-session ownership outside the isolated virtual instance remain unverified. |
| S04 | PARTIAL | DBC text import/parse, message/signal tables, Factor/Offset editing, save/reopen, raw extension/comment/enumeration preservation, decode, and live signal-to-exact-CAN-frame navigation are covered. | Broader representative external DBC format boundaries and reference/version mismatch recovery remain incomplete. |
| S05 | PARTIAL | Engineering E2E sets K1 and K20, sends mask `0x80001`, observes virtual feedback, toggles IGN, and checks the evidence caveat. | Repeated action definitions and correlated ECU response behavior are not yet covered; state is explicitly virtual. |
| S06 | PARTIAL | UDS UI creates, saves and reopens multi-step presets, executes in order and retains request/response history; history reuse is covered. A fresh E2E creates an empty project and case, adds a positive-response request into TEST, saves/reopens it, reconnects, verifies the protocol match leaves the run not-run, and only a separate explicit function assertion changes the run to pass. Runtime tests cover a matched expected NRC remaining not-run and a mismatched positive expectation failing. Module-lab E2E covers timeout, partial and explicit negative outcomes. | Recovery and complete response matching across pending, cancellation and unknown outcomes remain incomplete. |
| S07 | PARTIAL | Engineering E2E selects a virtual firmware file, prepares/starts a standalone task, adds its input configuration to TEST, then runs the saved step twice and verifies each execution creates a distinct task ID. A completed virtual task remains `not-run` until a separate function criterion exists. Runtime tests cover deterministic verification failure and operator stop, keeping their actual task snapshots and recording `fail` or `interrupted` rather than passing. Module-lab E2E covers virtual completion, failure and requested stop; Production E2E confirms a failed preflash blocks later tests. | Process/interruption recovery for a TEST-owned flash task and recovery from incomplete firmware metadata remain unverified. Firmware is represented by virtual name/size only; no image parsing, security algorithm, erase or real ECU operation exists. |
| S08 | PARTIAL | Engineering E2E imports and parses a demo DBC, selects `Pressure` and `MotorCurrent`, freezes the DBC revision/message/signal set at capture start, decodes virtual CAN RX samples, exports/imports the raw capture, saves a DBC-bound waveform reference with fixed time-axis metadata and distinct per-signal tolerances (`Pressure ±5`, `MotorCurrent ±1`), and inserts that reference into TEST. A later capture is compared through saved/reopened project state. Missing or incomplete per-signal tolerance configuration produces `not-run`; a multi-signal runtime test proves independent tolerances affect each signal comparison. The latest E2E also exports a raw archive whose selected signal samples have negative offsets relative to the explicitly configured zero point, applies a narrow display crop, and verifies the display shrinks to one point while the raw archive remains at three points. | Long-capture recovery and interruption recovery remain incomplete. |
| S09 | PARTIAL | Two waveform groups remain independent across CAN0/CAN1 source, capture, signal selection, cursors and references. The DBC-bound multi-signal reference round trip carries each configured per-signal tolerance into TEST and evaluates signals independently. The latest E2E verifies negative sample offsets against an explicit zero reference, independent group cursors, display-only crop behavior, raw sample retention, and saved A/B comparison. | Cross-group conflict handling and full host-window visual review remain incomplete. |
| S10 | PARTIAL | E2E creates an empty project, adds a case and step, saves/reloads, and edits saved content. It also adds the selected DBC signal as a project resource and the saved waveform reference as a typed TEST sequence, then executes and inspects the comparison result. | Promoting live CAN/bench actions and repairing missing referenced files remain incomplete. |
| S11 | PARTIAL | Ordered cases, action insertion, branch-specific IF/SWITCH/LOOP editing, collapse/search, staged editing, undo/redo, eight-case reordering, save/reopen, DBC-bound waveform reference insertion and `wave.capture`/`wave.compare` action execution are covered. | Broader evidence-reference authoring and result-to-definition navigation remain incomplete. |
| S12 | PARTIAL | E2E covers run-to, skip, structured pause/resume, step result, immutable input snapshot, stopping a running case as interrupted, and retrying into a distinct run record. | Recovery after application/process failure and durable continuation from persisted run history remain unverified. |
| S13 | PARTIAL | Save/reopen, duplicate, import/export and staged draft behavior have executable coverage. An unapplied inspector draft survives a browser-page reload and can be discarded. A prior v1 waveform reference without raw samples, DBC snapshot or explicit time/tolerance is accepted as incomplete and remains `not-run` instead of becoming a pass or fail. | Shared-vs-independent copies, repairing an incomplete/missing reference, process-crash recovery and long-lived return behavior remain open. |
| S14 | PARTIAL | E2E proves a periodic CAN task stays alive across a module view change, observer pause is separate from task stop, and an active waveform capture shares the explicit virtual service instance while a TEST performs CAN send/wait. | Explicit incompatible-operation conflict handling, multi-instance contention and recovery paths remain incomplete. |
| S15 | PARTIAL | Engineering export is imported in a separate Production browser context, the test content is reused, and Production writes its own case/aggregate records while Engineering history remains unchanged. | File/version mismatch, same-name different project, missing dependency and round-trip export-back checks remain open. |
| S16 | PARTIAL | Production E2E covers no-match, overlapping mappings that block START and recover after editing the mapping, stale mapping to a missing imported project that blocks START and recovers after re-import, complete scan-text retention, unique match and explicit START. A deterministic preparation-timeout path blocks START completion and archives a not-run record. | Recovery from incompatible exchange versions and missing required external file content remains incomplete. |
| S17 | PARTIAL | Production E2E follows virtual scan, explicit START, successful preflash, ordered cases, result and record. A retest repeats preflash and the full test and keeps two independent records. | Station cleanup semantics and long-running station recovery are not fully covered. |
| S18 | PARTIAL | Virtual runtime tests assert non-pass outcomes and storage failure behavior. Production UI E2E covers preparation timeout, preflash failure, operator stop, and unexpected connection loss. The disconnect path stops the active TEST, leaves later cases pending, persists the loss reason in the aggregate interrupted record, and does not show PASS. New lifecycle E2E starts from a persisted running record and recovers it as `unknown` without resuming or reconnecting; normal window close requests stop, and reopening does not auto-start the old run. | A real OS process crash/termination during every production sub-stage and multi-process contention remain unverified. |
| S19 | PARTIAL | Engineering record E2E covers execution record, case name, detail, note, search, export and confirmed delete. Case and aggregate records now retain an immutable execution-time project/test/DBC/wave/preflash snapshot. Engineering and Production record detail render that snapshot as read-only data rather than requiring raw JSON; runtime tests mutate the current project after execution and verify the stored name, case input and DBC revision stay unchanged. Production E2E opens the aggregate record and checks its captured project and case. The cross-app exchange E2E still confirms Production-owned records do not appear in Engineering history. | Historical definition/source evidence navigation into the frozen source and then the current definition revision remains incomplete. Existing records without snapshots display a clear unavailable-snapshot notice. |
| S20 | PARTIAL | Runtime tests exercise 100k bounded CAN history and pagination. The latest full module-lab run measured 100,000 virtual TX in 24.07 s and retained 100,000 of 100,001 sequence numbers; heap delta was 107.5 MiB, with prior values varying. Viewport tests cover 1366x768, 1920x1080 and 2560x1440. A 1366x768 module-lab screenshot was visually reviewed after moving the byte-delta result above the raw-frame table. | Heap delta is variable and not a memory bound. Windows 100/125/150% scale, running-task resize, memory reclamation, abnormal process exit/reopen and stored-setting recovery remain unverified. This virtual measurement is not a hardware timing claim. |

## Architecture evidence

- **T0 dependency boundary:** `npm run check` runs `scripts/check-boundaries.mjs`; it checks 78 source files and confirms injected contract violations and package cycles are rejected. Strict TypeScript checks passed for all workspaces.
- **T1 contracts/runtime:** current `npm run test:unit` passed 37 tests across 7 files. New checks reject malformed DBC bindings, freeze capture signal/revision and decode from virtual CAN RX, round-trip DBC-bound waveform evidence, enforce distinct per-signal tolerance values, keep prior-v1 or incomplete-tolerance references at `not-run`, and preserve an immutable project/case/DBC input snapshot in a record after the live project changes.
- **T2 isolated modules:** focused `npm run test:module` passed 2 React module tests. The new test replaces the CAN port implementation at the module boundary, creates two differently scoped instances, verifies their frame histories and A/B selection remain separate, then unmounts both while the A periodic task remains active. This does not yet meet the contract's per-feature failure/long-data matrix.
- **T3 composition:** Engineering-to-Production exchange and module-lab instance isolation pass. The DBC selection → virtual capture decode → multi-signal reference with distinct tolerances → save/export/import → TEST resource/action insertion → run/evaluate path crosses the same typed contracts and isolated virtual service. Case and production aggregate records now keep the source definition snapshot used at execution. Sample evidence references virtual CAN RX sequence numbers. Two-wave-group conflict handling and cross-process persistence composition remain open.
- **T4 end-to-end:** latest fresh `npm run verify` passed 40 tests in isolated Playwright contexts. It covers two DBC-bound signals with distinct tolerance values through waveform reference save, TEST insertion, save/reload and evaluation, plus editing the inserted capture duration to 600 ms so the fixed-tolerance comparison has enough periodic samples; negative offsets relative to a zero point; raw-versus-cropped sample count; record snapshot detail in both apps; and keyboard selection of the final virtualized LOOP body insertion target. The full run no longer emitted the previously observed Ant Design `__rc_react_root__` unhandled rejection after the shell disabled the optional button wave effect. It exercises browser products, not the WebView2 DOM or real hardware.
- **T5 visual/performance:** Playwright viewport and responsive geometry assertions remain part of the full run. This batch did not use desktop automation or claim screenshot-based review of the newly changed states. Windows DPI scaling and all interactive visual states are not measured.
- **T6 Windows hosts:** after gracefully closing the previous UI-Rebuild instances, both .NET 10 Release builds passed with 0 warnings/0 errors after the record-detail web change. Fresh processes PID 25116 (Engineering) and PID 17312 (Production) were started from the Release outputs; titles are `AutoTest · 工程调试` and `AutoTest · 生产检测`, HWNDs are nonzero, and both reported responsive. EXE, app DLL and shared host DLL SHA-256 plus runtime evidence are in `windows-runtime-record-snapshot-20261224.log`. Engineering/Production packaged assets match current Vite `dist` (5/5 and 6/6 files, no missing/hash differences). These checks establish process/window responsiveness, not a manual visual review or host-window save/reopen workflow.
- **T7 extensibility/fault detection:** a new `can.frame-delta` capability is independently registered for module-lab, uses a replaceable public CAN port, keeps two instances isolated, and releases subscriptions without stopping an existing task. E2E verifies read-only byte comparison and task survival across view changes. The controlled layout-obstruction detection/recovery check and a wider feature-by-feature fault matrix remain incomplete; this capability is not yet wired to the Engineering manual or TEST action registry.

## Verification record — run lifecycle and interrupted-state recovery

Date: 2026-12-24

- Added explicit `running`, `final`, and `unknown` lifecycle states to persisted test and production records. TEST runs create a durable running record before acceptance, update the same record with incremental step evidence, and finalize that record. Production START similarly creates one active aggregate record and completes that same ID. Failure to persist an active record blocks start; failure to persist later progress/finalization leaves an unknown/not-run result rather than a false PASS.
- Startup recovery converts persisted running records to `unknown`, records the recovery time/reason, and does not restore a connection or replay commands/tasks. Recovery write failure remains visible in memory and retries on a later startup. Active records cannot be deleted or annotated as if complete. Old records without lifecycle fields remain readable as final for compatibility.
- Normal runtime shutdown requests stop for active work, waits for completion, records interrupted state and disposes the runtime. Abrupt disposal intentionally leaves a running record for the next runtime to classify as unknown. Browser pagehide and host close route through runtime shutdown.
- Added deterministic unit and Production E2E coverage for active-record storage failure, delete protection, restart recovery, no auto-resume/reconnect, and reuse of the same aggregate record ID from START to finalization. Focused Production E2E passed 13/13 after correcting two test harness assumptions (aggregate-vs-case record count and IndexedDB origin setup); those first-run failures did not require product changes. Logs: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\e2e-production-lifecycle-20261224.log` and `...\e2e-production-lifecycle-rerun-20261224.log`.
- Fresh full verification passed: `npm run verify` exit 0, 39 unit tests, 2 module tests, three Vite app builds and 42 Playwright E2E tests. Full log: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\verify-runtime-lifecycle-20261224.log`. A fresh `npm run build` also exited 0. Existing Vite warning about minified chunks over 500 kB remains visible in the build log.
- Both .NET 10 Release WebView2 hosts rebuilt successfully with 0 warnings and 0 errors: `host-engineering-release-runtime-lifecycle-20261224.log` and `host-production-release-runtime-lifecycle-20261224.log`. The resulting Engineering and Production EXEs were started from this worktree and responded with nonzero window handles and expected titles. PID, full EXE path, process state and SHA-256 are recorded in `windows-runtime-lifecycle-20261224.log`. This does not establish a manual WebView2 content inspection or hardware behavior.
- A focused headless Playwright visual run passed its viewport/overflow scenario at 1366x768, 1920x1080 and 2560x1440, and captured Engineering, Production and TEST-editor screenshots outside the repository at `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\visual-lifecycle-20261224`. The screenshots were visually reviewed. The 1366x768 layouts had no horizontal overflow; Production's no-match initial panel explicitly indicated that a project match and operator START are required. Visual log: `...\visual-lifecycle-20261224.log`.
- No real device, ECU or hardware command was used. No real process-crash injection or hardware recovery was claimed. Windows hosts are currently open for the owner to review, but a human visual acceptance in the WebView2 windows remains outstanding.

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

- `npm run verify`: exit 0; boundary/type checks pass across 78 source files; all TypeScript workspace checks pass; 35 unit tests and 2 module tests pass; Engineering, Production and module-lab Vite builds pass; 40 Playwright tests pass.
- Each WPF host Release build: exit 0, 0 warnings, 0 errors.
- Vite build emits its existing >500 kB minified chunk warning for all three apps; this was not suppressed.
- Visual evidence: local ignored directory `test-results/visual/`.
- Full log: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\verify-per-signal-wave-final-20261224.log`.
- Focused E2E log: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\e2e-per-signal-wave-final-20261224.log`.
- Focused unit log: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\unit-per-signal-wave-final-20261224.log`.
- Engineering Release host log: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\host-AutoTest.Engineering-per-signal-wave-final-20261224.log`.
- Production Release host log: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\host-AutoTest.Production-per-signal-wave-final-20261224.log`.
- Windows runtime log: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\windows-runtime-per-signal-wave-final.log`.
- Packaged web asset parity is recorded in the same runtime verification folder. Engineering/Production packaged assets matched current Vite `dist` (5/5 and 4/4 files).
- Effective product source commit for this batch: `38ba0bcee4120568017b889e33cf934a1a5fe61b`, tree `b67f0fc41feb733d55c30aee388799f5b87a7750`. The local source commit was `c9ab967145a7e37c9b529110fbbd52c2ce18808f`; after GitHub connector write, the final remote tree was read back through both GitHub API and SSH and matched the local Git tree. The connector first preserved CRLF in three Windows working-tree files, then a follow-up commit normalized those blobs. This ledger update follows the verified source commit. The local branch was synchronized to the remote source tree.
- This branch still intentionally has no `docs/project-management/current/README.md`; the root `AGENTS.md` points to this ledger for current progress.

## Verification record — negative-time capture crop and virtualized insertion target

Date: 2026-12-24

- Changed only `tests/e2e/engineering.spec.ts` in the implementation commit. The waveform E2E now uses Playwright's deterministic page clock, sends three CAN1 frames and one CAN0 frame, configures an explicit 1000 ms zero point, exports and reads the raw archive, asserts three selected-signal samples include negative relative offsets, derives a narrow crop from the exported sample time, and verifies the UI displays one cropped point while retaining all three raw points. It still checks exact source-frame navigation, independent waveform group state and saved A/B comparison.
- The IF/SWITCH/LOOP E2E previously searched only currently rendered dropdown options. The last `LOOP body` choice is virtualized outside that window. The test now moves the open native dropdown to End and presses Enter for that terminal option. The product did not change.
- Focused test logs: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\e2e-wave-crop-negative-20261224.log` and `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\e2e-test-branch-target-keyboard-20261224.log`.
- Full fresh verification: `npm run verify` exit 0, 40/40 Playwright E2E tests passed, 36 unit tests passed, 2 module tests passed, boundary checks passed across 78 source files, all TypeScript workspace checks passed, and Engineering/Production/module-lab Vite builds passed. Full log: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\verify-wave-crop-negative-final-20261224.log`.
- Vite logged one client-side unhandled rejection during the full run: `TypeError: Cannot read properties of undefined (reading '__rc_react_root__')` at `node_modules/@rc-component/util/es/React/render.js:16:14`. The suite still passed; this runtime warning is not treated as resolved and remains a follow-up investigation item. Vite also continues to report its existing >500 kB minified chunk warning for all three apps.
- Module-lab 100k test measured 100,000 virtual TX in 25.09 s, retained 100,000 of 100,001 sequence numbers, and observed a 165.2 MiB JavaScript heap delta. This is a variable observation, not a memory bound or hardware timing claim.
- This batch changed no production source and did not change the already-built Windows host binaries. Existing Release host/process evidence remains the prior per-signal-wave-final record. Browser Playwright results do not establish visual correctness inside WebView2; no desktop automation, screenshots, DPI checks, or real hardware were used in this batch.
- Local implementation commit: `5bfddb19b4099ac0cf344b56fb07571221b94bdb`. This ledger entry is prepared after that commit and will be committed separately.

This evidence establishes a useful virtual UI candidate, not completion of all S01-S20 or formal production readiness. Hardware and real-world behavior remain outside this branch's scope.

## Verification record — immutable execution source snapshot and host refresh

Date: 2026-12-24

- Added a typed optional source snapshot to execution records. Test records freeze the exact project and case inputs at run acceptance; production aggregate records freeze the project at explicit START. Current edits do not rewrite historical source data. The read-only shared detail view shows the captured project/test structure, DBC revision and wave reference metadata, with raw event JSON kept collapsed. Old records without the field show an explicit unavailable notice.
- Engineering and Production E2E now open their respective record details and verify captured project/case content. Runtime unit coverage edits the project after the run and confirms the stored snapshot still describes the execution input.
- The full suite first exposed a timing race in the waveform capture E2E: its 200 ms target capture could straddle a 100 ms periodic frame boundary and leave one of the two reference points unmatched. The E2E now edits the inserted capture step to 600 ms through the Inspector before executing; the waveform comparator and tolerance semantics are unchanged.
- The full suite repeatedly logged `TypeError: Cannot read properties of undefined (reading '__rc_react_root__')` from `@rc-component/util/es/React/render.js:16`. Inspection showed the stack location is the `unmount(container)` continuation used by Ant Design's optional button-wave effect. The shared shell now disables this decorative effect to avoid the short-lived portal teardown race. The follow-up full run emitted no such rejection.
- `npm run verify`: PASS. Dependency boundary checks covered 83 source files; workspace typechecks passed; 37 unit tests, 2 module tests, all three Vite builds, and 40 Playwright E2E tests passed. The Vite builds still report their existing large-chunk warning. Full log: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\verify-record-snapshot-and-wave-lifecycle-20261224.log`.
- Focused E2E logs: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\e2e-wave-reference-record-duration-20261224.log`, `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\e2e-record-unhandled-focus-20261224.log`, `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\e2e-production-record-source-20261224.log`, and `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\e2e-record-source-snapshot-rerun2-20261224.log`.
- Windows Release builds: Engineering PASS with 0 warnings/0 errors (`host-engineering-release-record-snapshot-20261224.log`); Production PASS with 0 warnings/0 errors (`host-production-release-record-snapshot-20261224.log`). Both old hosts exited via normal window close. Fresh Engineering PID 25116 and Production PID 17312 run from their corresponding `hosts/windows/.../bin/Release/net10.0-windows` output folders. Titles are `AutoTest · 工程调试` and `AutoTest · 生产检测`; both have nonzero window handles and reported responsive. Their packaged web files match current Vite `dist` at 5/5 and 6/6 file/hash checks. Runtime paths and hashes: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\windows-runtime-record-snapshot-20261224.log`.
- No screenshot, desktop automation, manual visual review or physical-device work was performed. Windows host checks establish build, asset packaging and process/window responsiveness only. DPI, interactive visual judgment, persisted host profile isolation and all real hardware behavior remain unverified.

## Verification record — FLASH configuration into repeatable TEST execution

Date: 2026-12-24

- Replaced TEST's transient `flash.run` task-ID input with validated `FlashTestInput` configuration. Each run prepares and starts a fresh scoped virtual task, waits for a terminal outcome, retains the `FlashSnapshot` as step evidence, and records completion without producing an implicit function PASS. Stop requests are forwarded to the task and the step remains interrupted; deadline expiry remains unknown.
- The FLASH workbench now adds the selected firmware metadata, target and CAN channel into the current TEST insertion position. The operation is disabled until a file has been selected. It does not copy bytes into a second project resource or invoke any real flash service.
- Runtime tests verify repeated runs create distinct task IDs and deterministic verification failure produces a failed step/run. The Playwright path creates a project/case, completes a standalone virtual task, adds the configuration, executes twice and checks the separate `not-run` verdict and fresh task IDs.
- Focused logs: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\e2e-flash-test-handoff-rerun3-20261224.log`, `unit-flash-test-handoff-20261224.log`, and `check-flash-test-handoff-20261224.log`.
- Fresh `npm run verify` passed: boundary checks for 83 source files, all workspace typechecks, 41 unit tests, 2 module tests, all Vite builds and 43 Playwright E2E tests. Full log: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\verify-flash-test-handoff-20261224.log`. The three Vite apps still warn about minified chunks larger than 500 kB.
- A further deterministic test stops `flash.run` after the task is accepted. The virtual task reaches `stopped`, the enclosing test record is `interrupted`, and no PASS is produced. The focused runtime suite passed 35/35 and the fresh workspace unit run passed 42/42 after this test. Type/boundary check passed after the final test edit. Logs: `unit-flash-stop-final-20261224.log`, `unit-full-final-20261224.log`, and `check-flash-stop-rerun-20261224.log`.
- Default Windows Release build destinations were held open by existing Engineering PID 23072 and Production PID 15008, so the first build did not overwrite those running binaries. Both projects then built from current source to separate output directories outside the repository with 0 warnings and 0 errors. Engineering assets matched current `apps/engineering/dist` (5/5); Production assets matched current `apps/production/dist` (6/6). Build logs are under `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\isolated-release-20261224`.
- The newly built isolated EXEs were not opened in this batch. Existing host windows were left untouched to avoid desktop interaction and profile contention. Real hardware and firmware behavior were not exercised.

## Verification record — UDS protocol expectations remain separate from functional verdicts

Date: 2026-12-24

- Fixed the UDS-to-TEST handoff so an explicitly configured positive response expectation or expected NRC is carried into the created TEST step. An unconstrained response expectation adds no protocol assertion.
- The virtual TEST runtime now reports a matching UDS protocol expectation separately from the functional verdict. A matching positive response or NRC leaves the step/run at `not-run` until an independent functional assertion exists. A protocol mismatch fails the step. A matching protocol expectation plus a passing explicit assertion produces `pass`.
- Added runtime coverage for positive response, matching expected NRC, mismatch, and independent functional assertion. Added a formal Engineering UI Playwright path that creates a project and case, adds a UDS request, saves/reopens, reconnects, runs, confirms protocol-match-only is `not-run`, adds a functional assertion, then confirms `pass` and the per-step verdicts.
- Full verification also exposed two existing E2E synchronization races. The FLASH rerun test could inspect the prior run's completed task ID before the next run was accepted. The test now waits for the run's task ID to change. The nested IF/SWITCH editor test could create the next target from a parent label still marked as an unsaved draft. It now waits for the saved tree state before building the insertion target. Both focused tests pass after these waits; product behavior was not changed for these races.
- Fresh `npm run verify`: PASS. Dependency boundaries checked 83 source files; workspace TypeScript checks passed; 43 unit tests across 7 files passed; 2 module tests passed; Engineering, Production, and module-lab Vite builds passed; 44 Playwright E2E tests passed. The three Vite builds continue to emit the existing >500 kB chunk warning. Full log: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\verify-uds-protocol-verdict-final-20261224.log`.
- Focused evidence: runtime unit log `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\unit-uds-protocol-verdict-20261224.log`; UDS-to-TEST E2E `e2e-uds-test-handoff-20261224.log`; FLASH race rerun `e2e-flash-test-handoff-race-fix-20261224.log`; nested branch rerun `e2e-nested-branches-race-fix-20261224.log`. All are in `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\`.
- Fresh Windows Release host builds passed with 0 warnings and 0 errors: Engineering log `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\host-engineering-release-uds-verdict-20261224.log`, Production log `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\host-production-release-uds-verdict-20261224.log`. Packaged WebView2 resources matched Vite output by file/hash: Engineering 5/5, Production 6/6.
- Host EXEs were built but deliberately not launched. No Computer Use, screenshots, desktop interaction, physical hardware, real ECU, or real backend was used. WebView2 interactive visual behavior and real-device response semantics remain outside this verification.
- Effective product source commit: `83dcb20bc38445ac58fe873c0f3bc1d6b9c5cdd9`; tree `f50d126826c6471d76f5617ca9a0ba64621d8669`. The source commit was created from the verified remote base `642483bd33056ec3246424687392af09bad41ddd` and pushed via a non-force expected-SHA ref update; GitHub readback confirmed the exact SHA. This ledger record follows the source commit.
- S06 remains PARTIAL. The covered UDS→TEST path now preserves protocol-vs-function result separation across save/reopen. Comprehensive pending, cancelled, late, truncated, and unknown-response variants still need product paths and tests. No product or hardware readiness claim is implied.

## 2026-12-26 · 手动调试形成用例，生产锁定当前产品

基线为 UI-Rebuild 的 2d878f6。沿用当前产品约定。两个入口各用自己的实例和存储，仅通过显式导出与导入转移工程。借鉴 CanTo-o-l 的场景记录和隔离验证方式，未引入该项目代码。

| 场景 | 直接在软件里做什么 | 应看到的结果 | 回归入口 |
|---|---|---|---|
| S03 / S14 | 在两个通道发送同 ID，混入标准帧、扩展帧和不同方向。暂停或清空显示，再切换聚合。 | 通道、方向、帧格式和 ID 一起决定一行。按序号限定观察范围。清空显示不删底层缓存，不停周期任务。 | packages/virtual/src/session.test.ts 第一项，engineering.spec.ts「CAN 按 ID 筛选」 |
| S03 / S10 | 空工程下试发一帧，点加入测试，取消再加入。也可以离线直接加入。 | 取消保留发送输入。第一次同时创建工程与首个用例，后续加入当前用例的选定位置。单次发送步骤保留通道、ID、格式和数据，不复制后台周期任务。 | engineering.spec.ts「手动帧从空会话」 |
| S11 / S13 | 在测试中改 DATA，输入 XX，改正后保存。回收发页再加一帧。刷新再看两个步骤。 | 不合法输入不可保存或复制。修改步骤不反向改手动帧。未应用的草稿能恢复和放弃。重开不自动连接。 | packages/features/src/canFields.test.ts，engineering.spec.ts「编辑器重开后恢复」「手动帧从空会话」 |
| S12 / S14 | 编排时展开 CAN，回到收发。 | 同一会话的最近帧可见，展开最多六帧。视图卸载只退订，任务归虚拟服务持有。 | LiveFrames.tsx，tests/modules/CanWorkbench.test.tsx |
| S16 / S17 / S18 | 匹配 A，改成 B，重新匹配再开始。在准备等待时扫码、改工位、停止。 | 改号后不能沿用旧匹配。准备、烧录、检测和收尾期间锁定工位和扫码。停止记录保留 B。 | packages/virtual/src/session.test.ts 第二项，production.spec.ts「扫码后改号」 |

### 下一轮如何接收使用反馈

按实际动作记一行，写清起始状态、输入、预期反馈、取消或失败、离开再回来应保留什么。已有路径的变化更新对应行，新路径追加编号。先用虚拟时钟或隔离实例复现，随后从真实产品入口操作，补一条跨模块或跨实例的反向检查。每轮分别记录自动验证、用户体验反馈与未覆盖项。保留同一场景的旧结果以便比较。

本轮优先覆盖手动单发进入用例。周期动作起止的成组加入、长时间暂停后缓存淘汰、复杂条件分支里连续加入、所有非 CAN 动作的结构化编辑、实机与 Windows 缩放仍待验证。涉及场景继续保留 PARTIAL。仅有发送步骤不会产生功能合格结论。

## 2026-12-26 · 开发框架与迭代方式

负责人澄清，参考 CanTo-o-l 的开发、迭代和框架。产品操作约定继续依照 AutoTest 双软件合同。本轮先读 CanTo-o-l 的协作规则、设计、生命周期、迭代与验收资料，再查注册、连接、测试以及实际 ui-cycle 入口。已把接手顺序、改动归属、验证范围和操作命令写入 [迭代指南](../UI-ITERATION.md)。

| 起点与问题 | 代码变化 | 必须保持 |
|---|---|---|
| 多实例测试依靠清空同一个注册表，工程页面硬编码重复注册清单 | 应用各自持有注册表，工程与实验使用同一组核心注册定义。按应用类型限制注册和创建，视图释放幂等。 | 同一能力可在不同实例存在，实验扩展不能进入工程。切视图不终止会话任务。 |
| 工程和生产页面直接构造运行时，工程模块能取得生产控制 | 两个 composition.ts 分开装配。工程与实验共用公开端口投影，生产单独取得所需端口。依赖检查拦截产品页面绕过装配直接创建虚拟运行时和跨包相对路径。 | 不合并两个软件，不将模拟控制塞进产品。虚拟实现和类型契约可共用。 |
| 实验双实例共用浏览器草稿键，模块重新挂载可能读入另一侧数据 | 实验视图存储按会话对象隔离。相同 seed 重建的实例也独立。手动帧、面板布局、诊断预设、波形组都使用同一入口。 | 同一实例返回原模块仍可继续操作。产品重开保留原来的本地行为。 |
| 只有一整套 verify，难看出一轮反馈影响哪些路径 | scripts/ui-scenes.mjs 维护可复跑的操作组。ui:cycle 支持 list、observe、checkpoint、resume、compare。保留阶段日志、失败轨迹、截图和逐项状态。 | 正式构建、实验入口、Windows 宿主、用户体验各自留证，无评分或自动签收。 |

### 框架验证的范围

- 初次浏览器验证中，DOM 有文本但部分原生按钮和 code 字段在本环境不可见。改用实际渲染文字断言并修复字体回退，复查 1366×768 下的步骤名称与数据。原先两项服务回归分别复现同 ID 被合并和准备中可替换产品。
- 自动检查从未执行的保存点重新启动，保留父编号。第一轮 foundation 通过工程、实验双实例、生产三条浏览器路径。在下一轮强化实验路径，实例 A 编辑后切台架再回收发，同时校验实例 B 原值。用例变化时不推断两个版本等价。
- 前期八个文件 45 项 Vitest 用例在本环境延长超时后通过。默认预算下有三项界面测试超时。该次运行早于最后的装配改动。浏览器与单元结果按实际批次记录，不汇总成整套 verify 已通过。
- 新增的装配、会话隔离、视图存储和输入转换共 5 项针对性 Vitest 检查通过。真实模块替换端口与卸载清理测试在延长超时后单独通过。两个迭代工具自测检验缺失、跳过、退出码、失败变更与不可比较条件。修复生产装配返回存储类型的 TypeScript 导出问题后，该应用类型重检通过。三个 Vite 构建通过，仍有大于 500 kB 的包提示。
- 保存点 616168df → 恢复执行 6e0abbec。增强实验隔离路径后重新运行 0677805c。相应输入摘要以执行时工作树为准。日志与截图保留在本地忽略目录，不把私有现场数据或生成物放进源码。Windows 宿主、实物及负责人体验均未验收。
- 第二轮工程、生产、双实例实验三条浏览器回归均通过。实际 compare 返回两轮均 passed、comparable=false，测试摘要改变，不能直接作等价比较。本轮最终仅做针对性测试，未重跑所有 verify 用例。

## 2026-12-26　从空工程到生产首件、复检与下一件

用户要求连续从零构建到生产验收，先用虚拟底层。仍按本分支的双应用合同执行。详细体验步骤见根目录 README。

| 操作及原有缺口 | 变化与可见行为 |
|---|---|
| S03、S05、S10、S11　空工程没有能直接用的响应判定 | 新建时可同时填首个用例或先留空。发送动作可直接填写期望响应，按键矩阵可核对本次反馈。空用例阻止整程，缺判据提示且不自动放行。常用步骤使用专用输入，保留高级编辑。 |
| S07、S12、S13　单例调试无法证明完整顺序 | 检测设置指定虚拟前置烧录。工程只拿到整程试跑端口，生产额外持有工位匹配和 START。两个实例执行相同的冻结工程顺序。失败明细能回到原步骤。修改不改写本次记录。 |
| S13、S15　重开后身份冲突，同一工程修订后不能重新交接 | 持久化工程使用独立身份。同一身份的新版需确认后替换，旧版不能倒灌，替换后重新匹配。不同身份即使名称相同也不能自动覆盖。 |
| S16、S17、S18、S19　扫码与记录 | 首次导入后可直接设置标记。未知编号阻断，唯一命中后等待 START。运行完毕保留结果，复检本件重新准备并等待 START，下一件清空当前结果。整次记录和用例关联，按完整编号检索，历史记录保留当时的步骤实测和期望。 |

### 复现与检查

先在旧实现上验证了空工程被放行、重开后覆盖旧工程、响应不参与判定、前置失败未复位四个问题。修正后覆盖失败、重试、虚拟夹具和 IGN 复位、运行期间修改不影响快照。首个浏览器往返用相同工程的两次实际导出核对前后结论。1366 × 768 截图显示匹配成功和等待启动重复，合并提示后同屏可见两个用例。再次运行增加了定位到失败步骤、重开旧记录和导出原始结论的检查。

复制路径补查发现，另存副本会给采集步骤分配新编号，但循环内的波形比较仍引用原编号。新增失败用例确认旧编号仍为 capture。将工程、用例、步骤的内部复制改为先分配编号再重建引用。对选区外的采集、外部参考和未复制的流程保持原引用。该检查覆盖复制后绑定关系，未执行此分支的完整波形采集对比。

- 对照运行 e627df3d 中，从零交接和扫码改号两项通过。另两项脚本同时命中对话框里的“首个用例名称”和编辑器“用例名称”。改成精确选择后复跑，保留原有业务断言。测试选择器已变，不将两轮算作等价比较。
- 类型、迭代工具自测和模块边界检查通过。复制修复前，12 个文件的 53 项 Vitest 在本机延长超时后通过，jsdom 对伪元素样式有提示。复制修复后重新运行虚拟层，5 个文件 47 项通过。两批检查有重叠，未合并计数。
- 修复后运行 3bc77516，release 四条入口回归均通过，覆盖草稿关闭恢复和放弃、原工程交换、从空白到复检和下一件、改号后重匹配与运行中停止。运行期内源文件摘要未变化。
- 重新构建并解压两个独立 HTML，校验与产物字节相同。从 file URL 在 Chromium 1366 × 768 运行 journey.spec.ts 通过。另在 1280 × 720 离线浏览器中只打开生产检测，直接从工程行建立扫码映射。导入两份实测导出件，编号 EPB-A-0001 首次不合格，确认替换后合格，保留两次整次记录。两份文件来自同一个用户操作流程，未手工构造结果。

### 限制

演示包包含可直接打开的浏览器版和虚拟演示工程。文件位置和浏览器配置会影响本机存储可见性。固件只有名称和目标。虚拟阶段允许导出失败工程复现故障，不能用于真实生产放行。本轮未运行全部 Playwright 场景或 Windows WebView2 验收，未接入真实工位。完整 DBC 编辑、多源波形、复杂分支的交互覆盖和 Windows 实机仍需另行验证。台账中 PARTIAL 不转为用户已验收。

## 2026-12-26　执行方在云端完成双应用操作，无需本地配合

负责人无本地操作环节。继续使用相同产品组件与虚拟执行器。网页体验将显式交换文件保存在独立的同源浏览器交换区，工程端只有发出权限，生产端只有列出待接收文件的入口，实际导入仍通过原工程端口。不上传工程内容，不共享草稿、运行任务、工位设置或记录。桌面与离线交接方式保留。

| 场景 | 本次证据 |
|---|---|
| S10、S13、S15 | 初测无接收端口。新增交接与既有实例隔离模块测试通过。未发出的修改、新版待接收、无效空工程均未替换生产端已有内容。 |
| S15、S16、S17、S19 | 从空白新建通信反馈，填入不符的首字节，发出、接收并检测。改正后再发出，关闭工程调试。生产未接收前复检仍失败，确认更新后重开并重新匹配。首次通过及再次复检均合格。四条整次记录为两次失败和两次合格，首条仍保存原期望值，下一件等待 START，未下载文件。 |
| S05、S06、S07、S11、S12、S18 | 八用例虚拟示例含单键、组合键、K20、诊断响应校验与通信确认、循环和复位。工程侧整程试跑后交接，生产中止保留中断记录，复检按完整顺序完成八项。 |
| 独立浏览器操作 | 在同源预览亲自打开工程，试跑八项并点击交给生产。从提示打开独立生产页面，确认接收和设置标记，扫描 EPB-08-20261226-0001。START 前 0/8，结束 8/8 合格并有整次记录。 |

首次网页回归的交接弹窗同时有无障碍标题和内容标题，已改成用对话框角色与名称确定目标。两条网页浏览器回归复跑通过。类型、依赖边界与迭代工具自测通过。正式私有发布由平台确认成功，未登录的云浏览器到达身份验证页。操作证据取自相同构建的 HTTP 预览与 Chromium 产物回归，不代表登录后的持久化联机认证、Windows 宿主或实际硬件验证。示例期望值只反映虚拟行为。未更改用户验收状态。

## 2026-12-26 · 从空白工程到双路电流生产复检

现场角色为搭建 EPB-21 的工程师和只操作生产检测的工位人员。两个入口使用各自的运行实例。所有信号和烧录都来自虚拟环境。

### 亲手操作中发现的问题

- 第一次从空白粘贴双路电流 DBC，手动收发、选择左电流、开始采集并按 K1。界面显示已结束，实际 0 点，仍允许保存。当时按键只有掩码反馈。现在 K1、K2 触发虚拟 CAN1 标准帧 0x321，按载入的信号位定义解码，空采集和中断采集不能作为参考。
- 切回 DBC 时默认内容替换当前定义。重新进台架还会丢失选择。现在按运行实例保留输入，不跨实例传递，不因切换页面自行发命令。原来的信号检查写入两个常量 0，改为用当次用例的匹配 RX 解码，并检查修订、信号、通道和期望值。上一件的帧不能参与本件判定。
- 1366 × 768 画面上信号选择只有箭头，五个数值没有可见标题。改为整行搜索和显式单位。手动操作期间延迟导致长时间的零位挤占图形，电流段截取按首末非零值外侧的零点定位，保留原始帧。虚拟电机每 20 ms 产生采样，界面忙时补齐到期的采样。采集与比较采用同一动作时间基准。
- 原来生成采集步骤固定写入 200 ms。同步按键采集改为 600 ms，监听按保存的区间推导。可直接另建用例，核对触发键和信号，编辑步骤时可单独修改容差。工程预检查拦截失效绑定和没有前序采集的比较。
- 发现生产失败时阶段仍为绿色，单项详情把第 02 项重编号成 01。改为保留工程次序，区分执行完成和判定结果，失败位置直接链接实测和参考曲线。整次记录保留样件和当次证据，复检单独写入。
- 网页示例直接取自手动建成的工程导出文件，仅调整通信及按键的显示名称。无预设检测结果。使用网页示例只为重复检查和演示，从空白开始的测试不依赖它。

### 可复现证据

| 操作 | 观察 |
|---|---|
| 建 DBC、单发和周期收发、停周期、将 0x702 加入新工程 | 发 10 21 00 00 00 00 00 00，回 50 21 00 00 00 00 00 00。State 取第二字节，期望 33。加入 K1 和释放，并核对两次反馈 |
| 手动跨页采集、截取、两路同步采集和保存 | 左 8.60 A，右 7.74 A。同步参考各 31 点、600 ms、每路允许偏差 ±0.25 A。按键在采集结束时释放 |
| 独立网页预览重开双电机示例，试跑三项并展开右侧 | 右侧使用 K2 和 Mot_R_current，实测与参考各 7.74 A，最大偏差 0 A |
| 接收工程并设置标记，输入 EPB-21-0001，匹配后 START | 整程三项合格，演示烧录进度 100% |
| EPB-21-0002 选择左侧无电流 | 第 02 项失败，80 ms 偏差 8.60 A，右侧正常。换回正常样件复检通过，旧记录仍显示 0 A 和原曲线 |
| EPB-21-0003 选择右侧电流偏高 | 第 03 项失败，100 ms 实测 9.46 A，对比 7.74 A，最大偏差 1.72 A。下一件恢复正常样件 |
| 1920 × 1080 修改已导出示例的左电机触发键 | 从 K1 换成 K2，左侧最大偏差 8.60 A。改回 K1 整程通过，编排页分别显示动作已执行和比较合格 |

可复跑入口为 `tests/web/engineer.spec.ts`。第一个场景用 1366 × 768 从空白走完两端，所有业务参数从页面输入，导出文件供核对。第二个场景从保存的示例改键再修复。开发过程中首次点击导出因双字按钮空格未定位成功，修正为匹配显示文本后重新从空白跑通。浏览器截图用于逐屏复核，不提交运行目录。虚拟内核、功能组件、应用隔离和网页交接的 11 个测试文件共 56 项通过，包括错键、断连释放、旧帧隔离、裁剪边界和每步骤容差隔离。

本轮验证使用网页产物、同源预览和可控虚拟时钟。未接入实物、未运行 Windows 宿主。两个电机的曲线、扫码内容和应答均为虚拟约定，不作为产品的电气指标或产线放行依据。手动截取仅处理单位为 A、存在完整零点边界且不超过视图查询上限的采样。异常时保留原视图。用户验收状态未改动。

## 2026-12-26 · 持续修改双电机工程并在原工位换版

关联 S03、S10–S13、S15–S19。原三项示例 EPB-21 和工程身份不变。工程师从已完成一次检测的三项工程继续编辑，生产工位拿第一件进入待复检。

| 操作与发现 | 产品变化和核验 |
|---|---|
| 旧版复制左电机用例，偏差改为 0.12 A。独立编辑器保存左侧系数后，左右电机和新用例都报修订失效，出现内部编号 | 试跑、正式虚拟检测读取本次工程的定义和参考快照。独立保存、工程副本、旧记录互不改写。DBC 页面直接打开工程已用的定义 |
| 经常增加相似用例，逐个改名、找采集、找判据容易改错 | 在检测顺序从左电机新增“左侧重复动作”和“双键联动左侧”。复制后采集关联只指向本用例。撤销回三项，重做回五项。将联动动作改为 K1 + K2。分别填 0.12 和 0.15 A，原左右维持 0.25 A。取消过一次修改，原值保留 |
| 只改 Mot_L_current 从 0.01 到 0.012 | 预览列出涉及的三项与参考。保留原物理值时最大偏差 1.72 A，右侧通过。确认按原始码值换算后左峰值 8.6 → 10.32 A，右峰值 7.74 A。单位、位布局、被引用信号丢失等不兼容变化会被拦截。单独的信号期望值和允许偏差由人决定 |
| 反复调整标定时原参考值可能不再对应上一次系数 | 保留可还原的原始码值。验证先保留、再按另一组系数和偏移换算。复跑还暴露出交换格式拒绝保存码值的问题，已把该字段纳入工程交换校验，并经生产端导入回读 |
| 旧工位仅看时间和总数无法知道判据是否变化 | 接收前显示新增、移除、顺序、DBC 标定、波形峰值与判据等差异。取消保留原待启动状态。确认替换后清空对应扫码输入，禁用旧 START，保留原标记与历史记录 |

在线入口的 EPB-25 是独立可编辑的五项示例，来自相同的复制、换算和判据逻辑，使用单独标记以免覆盖用户已有的 EPB-21。在站点预览中直接从五项入口执行，五项均看到合格。未预置生产检测结论。

### 生产人员连续换版

| 工件 | 页面上实际核对的结果 |
|---|---|
| EPB-21-A001 | 三项通过。进入复检等待后取消一次更新，原 START 仍可用。确认三项换五项后旧编号清空，START 禁用 |
| EPB-21-A002 | 重开生产页，沿用原扫码映射。五项通过，左 10.32 A、右 7.74 A，最大偏差都为 0。打开第一件仍是三项、8.6 A |
| EPB-21-A003 | 工程重开后只把左电机原用例调至 ±0.17 A。接收时同为五项，单独显示 ±0.25 → ±0.17 A。选择左侧无电流，80 ms 处偏差 10.32 A，第二、四、五项不合格，右侧正常 |

从截图发现连续查看两条记录时，弹窗会保留展开状态和滚动位置。生产记录按记录编号独立打开，优先展示当次曲线，工程参数按用例折叠，快照标注 DBC 版本。工程无法接收的原因留在确认框内。网页回归增加曲线可见区域检查，避免隐藏文本也通过。

网页场景 `tests/web/evolve.spec.ts` 使用两个真实页面和同一浏览器的交换区。导出的 EPB-21 保留原工程标识和扫码标记，共五项、十二个独立步骤、两条各 31 点的参考曲线。核对了四对采集与判定的本用例关联、r3 绑定和右侧采样不变。`tests/modules/evolution.test.ts` 覆盖副本隔离、无效修改、连续标定、判据差异和生产交换格式。虚拟运行和在线预览不代表 Windows 宿主或实物工位验收。

### 换算精度和整程试跑中的曲线

第二轮实际查看曲线时发现，提前舍入换算样本会产生约 8.9 × 10⁻¹⁶ A 的差异，界面却显示 0 A 和发生时间。参考样本与实时解码现在使用相同的乘加计算，显示时才舍入。新增零容差检查，31 点最大偏差严格为 0。1366 × 768 下五项列表曾把展开后的曲线裁掉，现按内容分配行高并跟随展开项滚动。网页场景实际展开第二项和最后一项，检查 SVG 至少 90% 在视口内并复核截图。

两端交接、记录切换场景通过后，对精度、图表可见性分别跑了针对性回归。共享环境原有三个 CAN 界面测试超过 20 秒，在临时配置延长等待后分别通过，仓库内的用例超时未改。五项工程修订测试在更新交换格式后单独复跑通过。

## 2026-12-26 · 在同一工位发多条帧、操作按键、观察应答（S03 / S04 / S05 / S10）

回看旧版 1366 × 768 截图，编辑行、选中帧操作和运行任务分开。停止按钮在横向滚动区外，操作按键要跳到手动台架，收报文后还得抄回编辑器。

这一轮在工程调试内用共享的 CAN、台架和定义端口重排同一工作面。编辑行、周期任务和测试步骤各自有身份。运行任务持有开始时的帧副本，同 ID 可以有两个独立周期。单发加入测试仅写入发送参数。试调结果只回填原步骤草稿，工程的保存、整程复核和生产交接仍由使用者明确操作。

- 在 `tests/web/can.spec.ts` 操作两条 0x18FF5027 和一条 0x7B0。9 ms 错误输入拦住整组选中周期，改回有效值后勾选单发并启动 3 个周期。把 0x7B0 从 FF EE 改成 AA 12，核对应用前后运行值。只停第二条同 ID 帧，第一条仍在发送。
- K1、K2 与 IGN 同屏可用。按 ID 看 CAN1 的 0x321，暂停并复制收到的字节，恢复后发送列表仍保留当时的值。检查 1366、1920、2560 三种宽度下两张表无需横向滚动。首次检查编排页的右侧监控时，1366 下保存按钮露出不全，已合并两行字段并移动试调入口。
- 通过 Pressure 找到 0x702，发送 01 00 22 00 00 00 00 00，发送侧解码 0.1 bar，虚拟 RX 解码 8 bar。编排里选择 TX 或修改为不同 ID 时禁用填入。匹配 RX 才可明确填为期望。试调改为 11 开头，原用例仍只有一个步骤，期望响应未变，放弃草稿恢复原数据。切回测试编排后可从顶部停止周期。
- 本轮 `tests/web/engineer.spec.ts` 从 DBC 到双电机建项和生产接收，验证正常件、左侧无电流、复检、右侧偏差 1.72 A 和旧记录。另测 K2 误配左侧再改回 K1。没有更改生产的扫码规则、合格判据或手动周期的交接范围。
- 观察到界面负载高时，同步采集为每个已到期点又排一次定时器。补齐到期点后仍逐点检查中断。独立虚拟时钟注入 500 ms 滞后，按 20 ms 间隔检查 31 条 0x321 和 62 个双通道样本。独立运行端口另测同 ID 启停、重复启动拒绝、源数据被修改后的时间序列。

验证范围为虚拟端口、模块和网页入口。模块与运行端口等 44 项以及电机 4 项通过，共享执行机上的组件测试临时延长等待预算。逐帧实时窗最近 1000 条，历史每批 500 条，受虚拟缓存保留范围限制。未验证 Windows 宿主、硬件时序、真实设备或现场生产。

## 2026-12-26 · 多条环境报文贯穿按键、CAN 反馈、波形判定和停发（S03 / S04 / S05 / S10）

实操发现原先三条手动周期可以并发，“加入测试”只保存单发。按下 K1 后再转到波形页，600 ms 的电流变化已结束。第一次把采集放在监控下方时，1366 × 768 下 0x321 会落在折叠线下，生成后的用例只能看到半套动作。现在按 ID 时将虚拟电机反馈置顶，能从波形峰值回查原始 RX。组内五个步骤、自动停发边界和三个报文参数在这一尺寸同时可见。

“按键与波形”沿用工程中已保存、绑定采集和参考且有显式预期的同步按键判据。选择本组周期，按一次开始采集、动作和比较。首次采集固定实际发送帧和任务身份。重复试验可逐条移除。生成时复制每次采集与比较的引用关系，保留原来的预期和偏差。工程只存通道、帧格式、ID、字节和周期。自动运行先发首帧，再让周期覆盖组内步骤，退出时清理本组。与组外任务相同通道、格式和 ID 的冲突在整组启动前拦截。

- 网页入口 `tests/web/environment.spec.ts` 在 EPB-21 手动并发 65、65、100 ms。误按 K2 检查左侧出现 8.6 A 偏差。移除错误试调，重新执行 K1 和 K2，各得到 31 点。回到峰值 RX 核对 0x321，停止后生成第 4 个用例，单独运行，再重开工程。5 ms 参数禁止保存，改为 80 ms 后整程、交接、扫码 EPB-21-0001 和虚拟生产均完成。一次生产记录中三帧分别发出 21、19、17 次，左右曲线均合格，次数随网页调度变化。
- 第二个场景重复载入三帧不新增重复行。试调排除 0x7B0，停止本组后剩余一条运行，预览仅两条。再将原左电机用例的两个步骤移入周期组，复跑后从该用例载回手动发送列表。首次自动定位“完成”遇到组件字间空格，调整按钮定位后单独复跑通过。
- 同源 HTTP 预览从 EPB-25 开始。使用载入周期组的三帧，左侧显示 10.32 A、允许偏差 ±0.17 A，右侧为 7.74 A、±0.25 A。生成第 6 项，整程试跑通过。独立生产页保留 EPB-08 映射，接收工程并新增 EPB-25 标记。扫码 EPB-25-20261226-006，START 后 6/6 合格，新增整次和用例记录。
- `npm run check` 通过，虚拟运行与契约目录 62 项通过。覆盖中途停止、断开、丢失连接、同 ID 冲突、保留组外任务、误键失败、采集期间中断释放按键和周期。另跑 `tests/web/can.spec.ts` 两项通过。

限于虚拟入口。当前同步动作为 K1、K2、双键，自动释放时间 600 ms。其他手动动作须显式加入步骤。试调记录在当前工程修订和会话内暂存。虚拟按键产生的反馈不验证环境帧字节是否满足实际 ECU 的使能要求。未验证硬件调度精度、Windows 宿主或真实产线。
