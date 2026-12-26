# UI-Rebuild execution rules

This repository began as an unborn, parentless `UI-Rebuild` branch. Do not import source, UI, project formats, commits, or architecture from any historical AutoTest branch.

The implementation contract is [docs/project-management/UI-REBUILD-20261224.md](docs/project-management/UI-REBUILD-20261224.md). It is the only current product and architecture authority. Update [docs/scenarios/SCENARIO_LEDGER.md](docs/scenarios/SCENARIO_LEDGER.md) with real progress and evidence. New product decisions enter this branch only after explicit approval and must be recorded under `docs/decisions/`.

Keep Engineering and Production as independent applications with independent instances, stores, views, and lifecycles. Share only typed contracts, reusable UI, capability modules, and the virtual service implementation described by the contract.

This stage is isolated UI research. Never connect real USB/CAN/UDS/FLASH, ECU, scanner, fixture, production database, firmware, or legacy AutoTest code. Label virtual behavior clearly and keep module-lab controls outside both product entry points.

Use the contract's npm workspace, strict TypeScript, Ant Design, ECharts, WebView2 thin-host, module-lab, dependency-boundary, deterministic virtual scenario, and verification requirements. Do not claim a capability until its path and failure cases have executable evidence. Separate browser and software evidence from Windows-host and real-world validation.

For each feedback cycle, read the product contract, latest scenario ledger entries and [UI iteration guide](docs/UI-ITERATION.md) before implementation. Trace the user's full task across affected modules. Reproduce the gap, update the correct ownership layer, verify focused paths in isolation and through the product entry points, and record what was and was not exercised. Use `npm run ui:cycle -- list` to select evidence. A checkpoint or a green browser run does not constitute user acceptance. Keep each application's composition root independent and never register lab-only capabilities in a product.
