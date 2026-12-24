import React from "react";
import type { CapabilityContext } from "./registry.js";
import { findCapability, registerCapability } from "./registry.js";
import { CanFrameDeltaWorkbench } from "./CanFrameDeltaWorkbench.js";

export function registerModuleLabCapabilities() {
  if (findCapability("can.frame-delta")) return;
  registerCapability({
    capabilityId: "can.frame-delta",
    views: ["module-lab"],
    create(context: CapabilityContext) {
      return {
        Component: () => <CanFrameDeltaWorkbench scope={context.scope} can={context.ports.can} />,
        dispose: () => {}
      };
    }
  });
}
