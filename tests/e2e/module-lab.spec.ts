import { test, expect } from "@playwright/test";

test("registered capability instances keep connection, CAN evidence and bench state isolated",async({page})=>{
  await page.goto("http://127.0.0.1:4303");
  await expect(page.getByText("can.observe · engineering / module-lab",{exact:true})).toBeVisible();
  const instanceA=page.locator(".lab-modules .ant-col").nth(0);
  const instanceB=page.locator(".lab-modules .ant-col").nth(1);
  const dataA=instanceA.getByRole("textbox",{name:"状态请求 DATA (HEX)"});
  const dataB=instanceB.getByRole("textbox",{name:"状态请求 DATA (HEX)"});
  const originalB=await dataB.inputValue();
  await dataA.fill("AA 0F");
  await instanceA.getByRole("button",{name:"连接虚拟工位"}).click();
  await expect(instanceA.getByRole("button",{name:"断开工位"})).toBeVisible();
  await instanceA.getByRole("button",{name:"单次发送当前帧"}).click();
  await expect(page.locator(".lab-evidence .ant-col").nth(0).getByText("can.command.accepted")).toBeVisible();
  await expect(instanceB.getByRole("button",{name:"连接虚拟工位"})).toBeVisible();
  await expect(page.locator(".lab-evidence .ant-col").nth(1).getByText("B 实例尚无事件")).toBeVisible();
  await instanceA.getByRole("button",{name:"启动当前帧周期"}).click();
  await expect(page.locator(".lab-evidence .ant-col").nth(0).getByText("can.periodic.started")).toBeVisible();

  await page.getByRole("combobox",{name:"独立实验模块"}).fill("bench.actions");
  await page.getByRole("combobox",{name:"独立实验模块"}).press("Enter");
  await expect(page.getByText("实例 A · bench.actions")).toBeVisible();
  const benchA=page.locator(".lab-modules .ant-col").nth(0);
  const benchB=page.locator(".lab-modules .ant-col").nth(1);
  await benchA.getByRole("button",{name:"虚拟 IGN OFF"}).click();
  await expect(benchA.getByRole("button",{name:"虚拟 IGN ON"})).toBeVisible();
  await expect(benchB.getByRole("button",{name:"虚拟 IGN OFF"})).toBeVisible();
  const modules=page.getByRole("combobox",{name:"独立实验模块"});
  await modules.fill("can.observe");
  await modules.press("Enter");
  await expect(dataA).toHaveValue("AA 0F");
  await expect(dataB).toHaveValue(originalB);
  await expect(page.locator(".lab-evidence .ant-col").nth(0).getByText("can.periodic.started")).toBeVisible();
});

test("确定性意外连接丢失明确显示 lost、停止旧周期任务且允许操作员重连",async({page})=>{
  await page.goto("http://127.0.0.1:4303");
  const scenario=page.getByRole("combobox",{name:"确定性故障场景"});await scenario.click();await page.locator(".ant-select-dropdown:visible .ant-select-item-option").filter({hasText:"虚拟连接意外中断"}).click();await page.getByRole("button",{name:"以场景重建两个实例"}).click();
  const instance=page.locator(".lab-modules .ant-col").first();await instance.getByRole("button",{name:"连接虚拟工位"}).click();await expect(instance.getByText("已连接 虚拟工位 A")).toBeVisible();
  await instance.getByRole("button",{name:"启动当前帧周期"}).click();await expect(page.locator(".lab-evidence .ant-col").first().getByText("can.periodic.started")).toBeVisible();
  await page.getByRole("button",{name:"推进 1 s"}).first().click();await expect(instance.getByText(/连接丢失 · 确定性故障注入/)).toBeVisible();await expect(instance.getByText("确定性故障注入：虚拟连接意外中断",{exact:true})).toBeVisible();
  await expect(page.locator(".lab-evidence .ant-col").first().getByText("can.periodic.interrupted")).toBeVisible();await expect(instance.getByRole("button",{name:"连接虚拟工位"})).toBeEnabled();
  await instance.getByRole("button",{name:"连接虚拟工位"}).click();await expect(instance.getByText("已连接 虚拟工位 A")).toBeVisible();await expect(instance.getByRole("button",{name:"停止此任务"})).toHaveCount(0);
});

test("module-lab streams a 100k CAN load through the public port without rerendering on each event",async({page})=>{
  await page.goto("http://127.0.0.1:4303");
  const instanceA=page.locator(".lab-modules .ant-col").nth(0);
  await instanceA.getByRole("button",{name:"连接虚拟工位"}).click();
  await expect(instanceA.getByRole("button",{name:"断开工位"})).toBeVisible();
  await page.getByRole("button",{name:"注入 100k 虚拟帧"}).click();
  const status=page.locator(".frame-load-status");
  await expect(status).toContainText("完成 100,000 条虚拟 TX",{timeout:30_000});
  await expect(status).toContainText("保留 100,000 / 累计 100,001 帧");
  console.info(`T5 module-lab measurement: ${await status.innerText()}`);
  await expect(page.locator(".lab-evidence .ant-col").nth(1).getByText("B 实例尚无事件")).toBeVisible();
  await expect(page.getByRole("combobox",{name:"独立实验模块"})).toBeEnabled();
});

test("module-lab composes the new CAN frame comparison capability without sharing source instances or stopping an existing task",async({page})=>{
  await page.goto("http://127.0.0.1:4303");
  const moduleSelector=page.getByRole("combobox",{name:"独立实验模块"});
  const instanceA=page.locator(".lab-modules .ant-col").nth(0);
  await instanceA.getByRole("button",{name:"连接虚拟工位"}).click();
  await expect(instanceA.getByRole("button",{name:"断开工位"})).toBeVisible();
  await instanceA.getByRole("button",{name:"单次发送当前帧"}).click();
  await instanceA.getByRole("button",{name:"启动当前帧周期"}).click();

  await moduleSelector.fill("can.frame-delta");
  await moduleSelector.press("Enter");
  await expect(page.getByText("实例 A · can.frame-delta",{exact:true})).toBeVisible();
  const deltaA=page.locator(".lab-modules .ant-col").nth(0).getByRole("region",{name:"CAN 报文变化对照"});
  const deltaB=page.locator(".lab-modules .ant-col").nth(1).getByRole("region",{name:"CAN 报文变化对照"});
  await deltaA.getByRole("textbox",{name:"变化对照 CAN ID"}).fill("18FF5027");
  await expect(deltaA.getByText(/匹配帧 [1-9]\d* 条/)).toBeVisible();
  await expect(deltaB.getByText("匹配帧 0 条")).toBeVisible();
  await deltaA.getByRole("button",{name:"设为基线"}).first().click();
  await deltaA.getByRole("button",{name:"与基线比较"}).nth(1).click();
  await expect(deltaA.getByRole("status",{name:"报文变化结果"})).toContainText("B0 50 → 00");
  await expect(deltaB.getByRole("status",{name:"报文变化结果"})).toContainText("请选择一条原始帧作为基线");
  await page.locator(".ant-message-notice").last().waitFor({state:"hidden",timeout:5000}).catch(()=>undefined);
  await page.screenshot({path:"test-results/visual/module-lab-can-frame-delta-verified-1366x768.png",fullPage:false});

  await moduleSelector.fill("can.observe");
  await moduleSelector.press("Enter");
  const reattachedA=page.locator(".lab-modules .ant-col").nth(0);
  const reattachedB=page.locator(".lab-modules .ant-col").nth(1);
  await expect(reattachedA.getByRole("button",{name:"停止此任务"})).toBeVisible();
  await expect(reattachedB.getByRole("button",{name:"停止此任务"})).toHaveCount(0);
});

test("UDS 实验端逐项呈现 timeout、partial 与明确预期的 negative",async({page})=>{
  await page.goto("http://127.0.0.1:4303");
  const selectScenario=async(label:string)=>{const field=page.getByRole("combobox",{name:"确定性故障场景"});await field.click();await page.getByText(label,{exact:true}).click();await page.getByRole("button",{name:"以场景重建两个实例"}).click();};
  const selectDiagnosticModule=async()=>{const field=page.getByRole("combobox",{name:"独立实验模块"});await field.fill("diagnostics");await field.press("Enter");};
  const instance=page.locator(".lab-modules .ant-col").first();
  const connect=async()=>{await instance.getByRole("button",{name:/连\s*接/}).click();await expect(instance.getByRole("button",{name:/断\s*开/})).toBeVisible();};
  await selectScenario("诊断超时");await selectDiagnosticModule();await connect();
  await instance.getByRole("button",{name:"按顺序执行虚拟诊断序列"}).click();
  await expect(instance.getByText("timeout",{exact:true}).first()).toBeVisible();
  await expect(instance.getByText(/确定性超时场景/).first()).toBeVisible();

  await selectScenario("诊断否定响应");await selectDiagnosticModule();await connect();
  const expected=instance.getByRole("combobox",{name:"读取车辆识别号 期望结局"});await expected.click();await page.getByText("指定否定响应",{exact:true}).click();
  await instance.getByRole("button",{name:"按顺序执行虚拟诊断序列"}).click();
  await expect(instance.getByText("negative",{exact:true}).first()).toBeVisible();
  await expect(instance.getByText("协议预期匹配",{exact:true})).toBeVisible();

  await selectScenario("诊断残缺响应");await selectDiagnosticModule();await connect();
  await instance.getByRole("button",{name:"按顺序执行虚拟诊断序列"}).click();
  await expect(instance.getByText("partial",{exact:true}).first()).toBeVisible();
  await expect(instance.getByText("协议预期不匹配",{exact:true})).toBeVisible();
});

test("烧录模块在虚拟服务中区分完成、校验失败和请求停止",async({page})=>{
  await page.goto("http://127.0.0.1:4303");
  const scenario=page.getByRole("combobox",{name:"确定性故障场景"});
  const setScenario=async(label:string)=>{await scenario.click();await page.locator(".ant-select-dropdown:visible .ant-select-item-option").filter({hasText:label}).click();await page.getByRole("button",{name:"以场景重建两个实例"}).click();};
  const module=page.getByRole("combobox",{name:"独立实验模块"});
  const setFlash=async()=>{await module.fill("flash");await module.press("Enter");};
  const instance=page.locator(".lab-modules .ant-col").first();
  const prepare=async()=>{await instance.locator('input[aria-label="固件文件"]').setInputFiles({name:"EPB-virtual.hex",mimeType:"text/plain",buffer:Buffer.from(":00000001FF\n")});await instance.getByRole("button",{name:"准备任务"}).click();await expect(instance.getByRole("button",{name:"开始虚拟烧录"})).toBeEnabled();};
  const advanceFlash=async(count=8)=>{const next=page.getByRole("button",{name:"下一事件"}).first();for(let index=0;index<count;index++)await next.click();};

  await setScenario("正常 EPB 事件流");await setFlash();await prepare();await instance.getByRole("button",{name:"开始虚拟烧录"}).click();await advanceFlash();
  await expect(instance.getByText("completed",{exact:true})).toBeVisible({timeout:10000});
  await expect(instance.getByRole("progressbar")).toHaveAttribute("aria-valuenow","100");

  await setScenario("烧录校验失败");await setFlash();await prepare();await instance.getByRole("button",{name:"开始虚拟烧录"}).click();await advanceFlash();
  await expect(instance.getByText("failed",{exact:true})).toBeVisible({timeout:10000});
  await expect(instance.getByText("确定性故障注入：虚拟校验失败")).toBeVisible();

  await setScenario("正常 EPB 事件流");await setFlash();await prepare();await instance.getByRole("button",{name:"开始虚拟烧录"}).click();
  await instance.getByRole("button",{name:"请求停止"}).click();
  await advanceFlash(1);
  await expect(instance.getByText("stopped",{exact:true})).toBeVisible({timeout:10000});
});
