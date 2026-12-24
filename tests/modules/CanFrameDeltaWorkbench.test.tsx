import { act, fireEvent, render, screen, within } from "@testing-library/react";
import { App } from "antd";
import { createElement } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { CanFrame, CanPort, Scope } from "@autotest/contracts";
import { createVirtualRuntime, ManualClock, createVirtualStore } from "@autotest/virtual";
import { clearRegistryForTests, findCapability, registerModuleLabCapabilities, type CapabilityContext } from "@autotest/features";

function contextFor(runtime: ReturnType<typeof createVirtualRuntime>, can: CanPort): CapabilityContext {
  return {
    scope: runtime.scope,
    ports: {
      connection: runtime.connection,
      can,
      definitions: runtime.definitions,
      bench: runtime.bench,
      diagnostics: runtime.diagnostics,
      flash: runtime.flash,
      captures: runtime.captures,
      waves: runtime.waves,
      projects: runtime.projects,
      tests: runtime.tests,
      records: runtime.records,
      events: runtime.events,
      production: runtime.production
    }
  };
}

describe("CAN frame delta capability", () => {
  beforeEach(() => clearRegistryForTests());
  afterEach(() => clearRegistryForTests());

  it("registers only in module-lab, uses replaceable scoped CAN ports, isolates two instances and detaches without stopping service work", async () => {
    const runtimeA = createVirtualRuntime({ app: "module-lab", namespace: "can-delta/a", scenarioId: "normal", seed: 31, clock: new ManualClock(1), storage: createVirtualStore("can-delta/a") });
    const runtimeB = createVirtualRuntime({ app: "module-lab", namespace: "can-delta/b", scenarioId: "normal", seed: 32, clock: new ManualClock(1), storage: createVirtualStore("can-delta/b") });
    try {
      const channels = await runtimeA.connection.enumerate(runtimeA.scope);
      expect(channels.ok).toBe(true);
      if (!channels.ok) return;
      await runtimeA.connection.connect(runtimeA.scope, channels.value[0]!.id);
      await runtimeA.can.sendOnce(runtimeA.scope, { channel: "CAN1", canId: 0x730, extended: false, data: [0x00, 0x01] });
      await runtimeA.can.sendOnce(runtimeA.scope, { channel: "CAN1", canId: 0x730, extended: false, data: [0x00, 0x09] });
      await runtimeA.can.startPeriodic(runtimeA.scope, { channel: "CAN0", canId: 0x730, extended: false, data: [0x01] }, 100);

      registerModuleLabCapabilities();
      const definition = findCapability("can.frame-delta");
      expect(definition?.views).toEqual(["module-lab"]);
      expect(findCapability("can.frame-delta")?.views).not.toContain("engineering");
      expect(findCapability("can.frame-delta")?.views).not.toContain("production");
      if (!definition) throw new Error("can.frame-delta capability was not registered");

      const queryA = vi.fn(runtimeA.can.queryFrames);
      const unsubscribeA = vi.fn();
      const subscribeA = vi.fn((scope: Scope, listener: (frame: CanFrame) => void) => {
        const release = runtimeA.can.subscribe(scope, listener);
        return () => { unsubscribeA(); release(); };
      });
      const queryB = vi.fn(runtimeB.can.queryFrames);
      const unsubscribeB = vi.fn();
      const subscribeB = vi.fn((scope: Scope, listener: (frame: CanFrame) => void) => {
        const release = runtimeB.can.subscribe(scope, listener);
        return () => { unsubscribeB(); release(); };
      });
      const replacedA: CanPort = { ...runtimeA.can, queryFrames: queryA, subscribe: subscribeA };
      const replacedB: CanPort = { ...runtimeB.can, queryFrames: queryB, subscribe: subscribeB };
      const moduleA = definition.create(contextFor(runtimeA, replacedA));
      const moduleB = definition.create(contextFor(runtimeB, replacedB));
      const view = render(createElement(App, null, createElement("div", null,
        createElement(moduleA.Component),
        createElement(moduleB.Component)
      )));
      const regions = screen.getAllByRole("region", { name: "CAN 报文变化对照" });
      const regionA = within(regions[0]!);
      const regionB = within(regions[1]!);

      expect(queryA).toHaveBeenCalledWith(runtimeA.scope, expect.any(Number), 1000);
      expect(queryB).toHaveBeenCalledWith(runtimeB.scope, expect.any(Number), 1000);
      expect(subscribeA).toHaveBeenCalledWith(runtimeA.scope, expect.any(Function));
      expect(subscribeB).toHaveBeenCalledWith(runtimeB.scope, expect.any(Function));
      expect(regionA.getByText("匹配帧 4 条")).toBeTruthy();
      expect(regionB.getByText("匹配帧 0 条")).toBeTruthy();

      const baselineButtons = regionA.getAllByRole("button", { name: "设为基线" });
      const compareButtons = regionA.getAllByRole("button", { name: "与基线比较" });
      await act(async () => { fireEvent.click(baselineButtons[2]!); });
      await act(async () => { fireEvent.click(compareButtons[0]!); });
      expect(regionA.getByRole("status", { name: "报文变化结果" }).textContent).toContain("B1 01 → 09");
      expect(regionB.getByRole("status", { name: "报文变化结果" }).textContent).toContain("请选择一条原始帧作为基线");

      view.unmount();
      expect(unsubscribeA).toHaveBeenCalledTimes(1);
      expect(unsubscribeB).toHaveBeenCalledTimes(1);
      expect(runtimeA.can.periodicTasks(runtimeA.scope)).toHaveLength(1);
      expect(runtimeB.can.periodicTasks(runtimeB.scope)).toHaveLength(0);
      await runtimeA.can.stopAll(runtimeA.scope);
    } finally {
      runtimeA.dispose();
      runtimeB.dispose();
    }
  }, 20_000);
});
