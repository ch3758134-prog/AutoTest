import {act,fireEvent,render,screen} from "@testing-library/react";
import {App} from "antd";
import {createElement} from "react";
import {describe,expect,it} from "vitest";
import {createVirtualRuntime,ManualClock,createVirtualStore} from "@autotest/virtual";
import {CanWorkbench} from "@autotest/features";

describe("CAN capability module",()=>{
  it("uses its scoped ports for connection/send/periodic stop while retaining task after view unmount",async()=>{
    const a=createVirtualRuntime({app:"module-lab",namespace:"can-module-test/a",scenarioId:"normal",seed:7,clock:new ManualClock(1),storage:createVirtualStore("can-module-test/a")});
    const b=createVirtualRuntime({app:"module-lab",namespace:"can-module-test/b",scenarioId:"normal",seed:8,clock:new ManualClock(1),storage:createVirtualStore("can-module-test/b")});
    const view=render(createElement(App,null,createElement(CanWorkbench,{scope:a.scope,can:a.can,connection:a.connection,events:a.events})));
    await act(async()=>{fireEvent.click(screen.getByRole("button",{name:"连接虚拟工位"}));await Promise.resolve();await Promise.resolve();});
    expect(a.connection.get(a.scope).state).toBe("connected");
    await act(async()=>{fireEvent.click(screen.getByRole("button",{name:"单次发送当前帧"}));await Promise.resolve();});
    expect(a.can.queryFrames(a.scope,0,50).some(x=>x.direction==="tx")).toBe(true);
    expect(b.can.queryFrames(b.scope,0,50)).toHaveLength(0);
    await act(async()=>{fireEvent.click(screen.getByRole("button",{name:"启动当前帧周期"}));await Promise.resolve();});
    expect(a.can.periodicTasks(a.scope)).toHaveLength(1);
    view.unmount();
    expect(a.can.periodicTasks(a.scope)).toHaveLength(1);
    await a.can.stopAll(a.scope);
    a.dispose();b.dispose();
  },20_000);
});
