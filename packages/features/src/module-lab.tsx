import React from "react";
import type { CapabilityContext } from "./registry.js";
import type { CapabilityRegistry } from "./registry.js";
import { CanFrameDeltaWorkbench } from "./CanFrameDeltaWorkbench.js";

export function registerModuleLabCapabilities({registerCapability}:CapabilityRegistry) {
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
