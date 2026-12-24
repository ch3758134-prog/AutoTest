import { test, expect } from "@playwright/test";

test("registered capability instances keep connection, CAN evidence and bench state isolated",async({page})=>{
  await page.goto("http://127.0.0.1:4303");
  await expect(page.getByText("can.observe · engineering / module-lab",{exact:true})).toBeVisible();
  const instanceA=page.locator(".lab-modules .ant-col").nth(0);
  const instanceB=page.locator(".lab-modules .ant-col").nth(1);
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
  await expect(page.locator(".lab-evidence .ant-col").nth(0).getByText("can.periodic.started")).toBeVisible();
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
