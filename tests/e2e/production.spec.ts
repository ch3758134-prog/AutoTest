import{test,expect}from"@playwright/test";
const project={schemaVersion:1,projectId:"project-e2e-epb",name:"EPB-E2E",matchMarkers:["EPB-E2E"],createdAt:1,updatedAt:1,definitions:[],waveReferences:[],cases:[{id:"case-e2e-static",name:"静态建压",order:1,steps:[{id:"step-e2e",kind:"assert",name:"压力核验",input:{actual:3,expected:3}}]}]};
test("生产测试执行期间意外断连会停止剩余用例并保留 interrupted 记录",async({page})=>{
 const interruptedProject={...project,projectId:"project-production-disconnect",name:"断连恢复工程",matchMarkers:["PRODUCTION-DROP"],cases:[{id:"case-drop-wait",name:"长时间观察",order:1,steps:[{id:"step-drop-wait",kind:"can.wait",name:"等待通讯",input:{milliseconds:5000}}]},{id:"case-drop-next",name:"必须跳过",order:2,steps:[{id:"step-drop-next",kind:"assert",name:"不应继续",input:{actual:1,expected:1}}]}]};
 await page.goto("http://127.0.0.1:4302/?scenario=connection-loss");await page.locator('input[type=file]').setInputFiles({name:"PRODUCTION-DROP.json",mimeType:"application/json",buffer:Buffer.from(JSON.stringify(interruptedProject))});
 await page.getByRole("button",{name:"工位设置"}).click();await page.getByRole("button",{name:"新增识别映射"}).click();await page.getByPlaceholder("在完整扫码内容中查找的固定标记").fill("PRODUCTION-DROP");await page.getByRole("combobox").last().click();await page.getByRole("combobox").last().press("Enter");await page.getByRole("dialog").locator(".ant-modal-footer button").last().click();
 await page.getByRole("textbox",{name:"完整扫码内容"}).fill("PRODUCTION-DROP-001");await page.getByRole("button",{name:"扫码匹配"}).click();await page.getByRole("button",{name:"START"}).click();
 await expect(page.locator(".production-main").getByText(/检测中断：运行被停止：确定性故障注入：虚拟连接意外中断/).first()).toBeVisible({timeout:12000});await expect(page.getByRole("button",{name:"START"})).toBeDisabled();const cases=page.locator(".production-main .ant-table-tbody tr");await expect(cases.nth(0)).toContainText("interrupted");await expect(cases.nth(1)).toContainText("待运行");await expect(page.locator(".record-list")).toContainText("interrupted");await expect(page.locator(".record-list")).toContainText("意外中断");
});
test("生产独立维护工位映射，完整扫码后等待显式 START 并归档共享测试结果",async({page})=>{
 await page.goto("http://127.0.0.1:4302");
 await expect(page.getByText("等待扫码",{exact:true})).toBeVisible();
 await page.locator('input[type=file]').setInputFiles({name:"EPB-E2E.json",mimeType:"application/json",buffer:Buffer.from(JSON.stringify(project))});
 await expect(page.getByText("EPB-E2E",{exact:true})).toBeVisible();
 const scan=page.getByRole("textbox",{name:"完整扫码内容"});
 await scan.fill("EPB-E2E-20261224-001");
 await page.getByRole("button",{name:"扫码匹配"}).click();
 await expect(page.getByRole("alert").locator(".ant-alert-description")).toContainText("没有匹配工程");
 await expect(page.getByRole("button",{name:"START"})).toBeDisabled();
 await page.getByRole("button",{name:"工位设置"}).click();
 await page.getByRole("button",{name:"新增识别映射"}).click();
 await page.getByPlaceholder("在完整扫码内容中查找的固定标记").fill("EPB-E2E");
 await page.getByRole("combobox").last().click();
 await page.getByRole("combobox").last().press("Enter");
 await page.getByRole("dialog").locator(".ant-modal-footer button").last().click();
 await scan.fill("EPB-E2E-20261224-001");
 await page.getByRole("button",{name:"扫码匹配"}).click();
 await expect(page.getByText("等待操作员开始本次完整流程")).toBeVisible();
 await expect(page.getByRole("button",{name:"START"})).toBeEnabled();
 await page.getByRole("button",{name:"START"}).click();
 await expect(page.getByText("全部显式判据满足",{exact:true}).first()).toBeVisible({timeout:10000});
 await expect(page.getByText("pass",{exact:true}).first()).toBeVisible();
 await expect(page.getByText(/EPB-E2E-20261224-001/).last()).toBeVisible();
 const aggregateRecord=page.locator(".record-list > div").filter({hasText:"整次检测"});
 await aggregateRecord.getByRole("button",{name:"查看记录"}).click();
 const sourceSnapshot=page.getByRole("region",{name:"执行时工程快照"});
 await expect(sourceSnapshot).toContainText("EPB-E2E");
 await expect(sourceSnapshot).toContainText("静态建压");
});

test("重叠扫码映射明确阻断 START，修正映射后保留原扫码重新匹配",async({page})=>{
 await page.goto("http://127.0.0.1:4302");
 const first={...project,projectId:"project-collision-a",name:"重叠型号 A",matchMarkers:["COLLIDE"]};
 const second={...project,projectId:"project-collision-b",name:"重叠型号 B",matchMarkers:["COLLIDE"]};
 await page.locator('input[type=file]').setInputFiles({name:"COLLIDE-A.json",mimeType:"application/json",buffer:Buffer.from(JSON.stringify(first))});
 await page.locator('input[type=file]').setInputFiles({name:"COLLIDE-B.json",mimeType:"application/json",buffer:Buffer.from(JSON.stringify(second))});
 await page.getByRole("button",{name:"工位设置"}).click();
 const dialog=page.getByRole("dialog");
 await dialog.getByRole("button",{name:"新增识别映射"}).click();
 await expect(dialog.getByPlaceholder("在完整扫码内容中查找的固定标记")).toHaveCount(1);
 await dialog.getByRole("button",{name:"新增识别映射"}).click();
 const markers=dialog.getByPlaceholder("在完整扫码内容中查找的固定标记");
 await expect(markers).toHaveCount(2);
 await markers.nth(1).fill("COLLIDE");
 const secondProject=dialog.getByRole("combobox").last();
 await secondProject.click();
 await secondProject.press("ArrowDown");
 await secondProject.press("Enter");
 await dialog.locator(".ant-modal-footer button").last().click();
 const scan=page.getByRole("textbox",{name:"完整扫码内容"});
 await scan.fill("COLLIDE-UNIT-0001");
 await page.getByRole("button",{name:"扫码匹配"}).click();
 await expect(page.locator(".production-main .ant-alert-error .ant-alert-description")).toContainText("匹配到多个工程");
 await expect(page.getByRole("button",{name:"START"})).toBeDisabled();
 await expect(page.getByText("COLLIDE-UNIT-0001",{exact:true})).toBeVisible();
 await page.getByRole("button",{name:"工位设置"}).click();
 await page.getByRole("dialog").getByPlaceholder("在完整扫码内容中查找的固定标记").nth(1).fill("MODEL-B");
 await page.getByRole("dialog").locator(".ant-modal-footer button").last().click();
 await page.getByRole("button",{name:"扫码匹配"}).click();
 await expect(page.getByText("等待操作员开始本次完整流程")).toBeVisible();
 await expect(page.getByRole("button",{name:"START"})).toBeEnabled();
 await expect(page.getByText("COLLIDE-UNIT-0001",{exact:true}).last()).toBeVisible();
});

test("已保存映射指向未导入工程时阻断 START，导入原交换件后可恢复匹配",async({page})=>{
 await page.goto("http://127.0.0.1:4302");
 const dependencyProject={...project,projectId:"project-missing-dependency",name:"依赖恢复工程",matchMarkers:["DEPENDENCY-RECOVERY"]};
 const exchange=JSON.stringify(dependencyProject);
 await page.locator('input[type=file]').setInputFiles({name:"DEPENDENCY-RECOVERY.json",mimeType:"application/json",buffer:Buffer.from(exchange)});
 await page.getByRole("button",{name:"工位设置"}).click();await page.getByRole("button",{name:"新增识别映射"}).click();await page.getByRole("dialog").locator(".ant-modal-footer button").last().click();
 await page.evaluate(projectId=>new Promise<void>((resolve,reject)=>{
  const request=indexedDB.open("autotest-ui-rebuild:production-default-v1");
  request.onerror=()=>reject(request.error??new Error("production IndexedDB open failed"));
  request.onsuccess=()=>{const db=request.result;const transaction=db.transaction("entries","readwrite");transaction.objectStore("entries").delete(`project/${projectId}`);transaction.oncomplete=()=>{db.close();resolve()};transaction.onerror=()=>{db.close();reject(transaction.error??new Error("production project delete failed"))};};
 }),dependencyProject.projectId);
 await page.reload();const scan=page.getByRole("textbox",{name:"完整扫码内容"});await scan.fill("DEPENDENCY-RECOVERY-UNIT-001");await page.getByRole("button",{name:"扫码匹配"}).click();
 await expect(page.locator(".production-main .ant-alert-error .ant-alert-description")).toContainText("扫码映射指向不存在或未导入的工程");await expect(scan).toHaveValue("DEPENDENCY-RECOVERY-UNIT-001");await expect(page.getByRole("button",{name:"START"})).toBeDisabled();
 await page.locator('input[type=file]').setInputFiles({name:"DEPENDENCY-RECOVERY.json",mimeType:"application/json",buffer:Buffer.from(exchange)});await expect(page.getByText("依赖恢复工程",{exact:true})).toBeVisible();
 await page.getByRole("button",{name:"扫码匹配"}).click();await expect(page.getByText("等待操作员开始本次完整流程")).toBeVisible();await expect(page.getByRole("button",{name:"START"})).toBeEnabled();await expect(scan).toHaveValue("DEPENDENCY-RECOVERY-UNIT-001");
});

test("生产工位映射与已导入工程跨应用刷新保留并可再次匹配",async({page})=>{
 await page.goto("http://127.0.0.1:4302");
 const persistedProject={...project,projectId:"project-persisted-station",name:"恢复工程",matchMarkers:["PERSIST-EPB"]};
 await page.locator('input[type=file]').setInputFiles({name:"PERSIST-EPB.json",mimeType:"application/json",buffer:Buffer.from(JSON.stringify(persistedProject))});
 await page.getByRole("button",{name:"工位设置"}).click();
 await page.getByRole("button",{name:"新增识别映射"}).click();
 await page.getByPlaceholder("在完整扫码内容中查找的固定标记").fill("PERSIST-EPB");
 await page.getByRole("combobox").last().click();await page.getByRole("combobox").last().press("Enter");
 await page.getByRole("dialog").locator(".ant-modal-footer button").last().click();
 await page.reload();
 await expect(page.getByText("恢复工程",{exact:true})).toBeVisible();
 await page.getByRole("textbox",{name:"完整扫码内容"}).fill("PERSIST-EPB-20261224-002");
 await page.getByRole("button",{name:"扫码匹配"}).click();
 await expect(page.getByText("等待操作员开始本次完整流程")).toBeVisible();
 await expect(page.locator(".production-main").getByText("PERSIST-EPB-20261224-002",{exact:true}).first()).toBeVisible();
 await expect(page.getByRole("button",{name:"START"})).toBeEnabled();
});

test("确定性准备超时不放行 START 流程并归档未执行记录",async({page})=>{
 await page.goto("http://127.0.0.1:4302/?scenario=preparation-timeout");
 const timeoutProject={...project,projectId:"project-preparation-timeout",name:"准备超时工程",matchMarkers:["PREP-TIMEOUT"]};
 await page.locator('input[type=file]').setInputFiles({name:"PREP-TIMEOUT.json",mimeType:"application/json",buffer:Buffer.from(JSON.stringify(timeoutProject))});
 await page.getByRole("button",{name:"工位设置"}).click();
 await page.getByRole("button",{name:"新增识别映射"}).click();
 await page.getByPlaceholder("在完整扫码内容中查找的固定标记").fill("PREP-TIMEOUT");
 await page.getByRole("combobox").last().click();
 await page.getByRole("combobox").last().press("Enter");
 await page.getByRole("dialog").locator(".ant-modal-footer button").last().click();
 await page.getByRole("textbox",{name:"完整扫码内容"}).fill("PREP-TIMEOUT-20261224-001");
 await page.getByRole("button",{name:"扫码匹配"}).click();
 await page.getByRole("button",{name:"START"}).click();
 await expect(page.locator(".production-main .ant-alert-error .ant-alert-description")).toContainText("确定性准备超时",{timeout:10000});
 await expect(page.getByRole("button",{name:"START"})).toBeDisabled();
 await expect(page.locator(".record-list")).toContainText("not-run");
 await expect(page.locator(".record-list")).toContainText("未收到虚拟 ECU 确认");
});

test("确定性烧录失败显示实际虚拟进度并阻止测试放行",async({page})=>{
 await page.goto("http://127.0.0.1:4302/?scenario=flash-failure");
 const flashProject={...project,projectId:"project-flash-failure",name:"烧录失败工程",matchMarkers:["FLASH-FAIL"],preFlash:{fileName:"EPB_APP.hex",target:"ECU CAN1"}};
 await page.locator('input[type=file]').setInputFiles({name:"FLASH-FAIL.json",mimeType:"application/json",buffer:Buffer.from(JSON.stringify(flashProject))});
 await page.getByRole("button",{name:"工位设置"}).click();
 await page.getByRole("button",{name:"新增识别映射"}).click();
 await page.getByPlaceholder("在完整扫码内容中查找的固定标记").fill("FLASH-FAIL");
 await page.getByRole("combobox").last().click();
 await page.getByRole("combobox").last().press("Enter");
 await page.getByRole("dialog").locator(".ant-modal-footer button").last().click();
 await page.getByRole("textbox",{name:"完整扫码内容"}).fill("FLASH-FAIL-20261224-001");
 await page.getByRole("button",{name:"扫码匹配"}).click();
 await page.getByRole("button",{name:"START"}).click();
 await expect(page.locator(".production-main .ant-alert-error .ant-alert-description")).toContainText("确定性故障注入：虚拟校验失败",{timeout:10000});
 await expect(page.getByText("fail",{exact:true}).first()).toBeVisible();
 await expect(page.getByRole("button",{name:"START"})).toBeDisabled();
 await expect(page.locator(".record-list")).toContainText("确定性故障注入：虚拟校验失败");
});

test("成功前置烧录后按工程顺序执行全部用例并归档",async({page})=>{
 await page.goto("http://127.0.0.1:4302");
 const orderedProject={...project,projectId:"project-ordered-preflash",name:"前置烧录顺序工程",matchMarkers:["ORDERED-PREFLASH"],preFlash:{fileName:"EPB_APP.hex",target:"ECU CAN1"},cases:[
  {id:"case-second",name:"第二用例",order:2,steps:[{id:"step-second",kind:"assert",name:"第二项判据",input:{actual:2,expected:2}}]},
  {id:"case-first",name:"第一用例",order:1,steps:[{id:"step-first",kind:"assert",name:"第一项判据",input:{actual:1,expected:1}}]}
 ]};
 await page.locator('input[type=file]').setInputFiles({name:"ORDERED-PREFLASH.json",mimeType:"application/json",buffer:Buffer.from(JSON.stringify(orderedProject))});
 await page.getByRole("button",{name:"工位设置"}).click();
 await page.getByRole("button",{name:"新增识别映射"}).click();
 await page.getByPlaceholder("在完整扫码内容中查找的固定标记").fill("ORDERED-PREFLASH");
 await page.getByRole("combobox").last().click();
 await page.getByRole("combobox").last().press("Enter");
 await page.getByRole("dialog").locator(".ant-modal-footer button").last().click();
 await page.getByRole("textbox",{name:"完整扫码内容"}).fill("ORDERED-PREFLASH-20261224-001");
 await page.getByRole("button",{name:"扫码匹配"}).click();
 const rows=page.locator(".production-main .ant-table-tbody tr");
 await expect(rows).toHaveCount(2);
 await expect(rows.nth(0)).toContainText("第一用例");
 await expect(rows.nth(1)).toContainText("第二用例");
 await page.getByRole("button",{name:"START"}).click();
 await expect(page.getByText("全部显式判据满足",{exact:true}).first()).toBeVisible({timeout:10000});
 await expect(page.getByRole("progressbar")).toHaveAttribute("aria-valuenow","100");
 await expect(rows.nth(0)).toContainText("pass");
 await expect(rows.nth(1)).toContainText("pass");
 await expect(page.locator(".record-list")).toContainText("全部显式判据满足");
});

test("显式判据失败归档为 fail 且不会显示合格",async({page})=>{
 await page.goto("http://127.0.0.1:4302");
 const failingProject={...project,projectId:"project-explicit-failure",name:"显式失败工程",matchMarkers:["ASSERT-FAIL"],cases:[{id:"case-assert-failure",name:"压力不合格",order:1,steps:[{id:"step-assert-failure",kind:"assert",name:"压力判据",input:{actual:3,expected:4}}]}]};
 await page.locator('input[type=file]').setInputFiles({name:"ASSERT-FAIL.json",mimeType:"application/json",buffer:Buffer.from(JSON.stringify(failingProject))});
 await page.getByRole("button",{name:"工位设置"}).click();
 await page.getByRole("button",{name:"新增识别映射"}).click();
 await page.getByPlaceholder("在完整扫码内容中查找的固定标记").fill("ASSERT-FAIL");
 await page.getByRole("combobox").last().click();await page.getByRole("combobox").last().press("Enter");
 await page.getByRole("dialog").locator(".ant-modal-footer button").last().click();
 await page.getByRole("textbox",{name:"完整扫码内容"}).fill("ASSERT-FAIL-20261224-001");
 await page.getByRole("button",{name:"扫码匹配"}).click();
 await expect(page.getByRole("button",{name:"START"})).toBeEnabled();
 await page.getByRole("button",{name:"START"}).click();
 await expect(page.locator(".production-actions")).toContainText("fail",{timeout:10000});
 await expect(page.locator(".production-actions")).toContainText("存在失败记录");
 await expect(page.locator(".production-main .ant-table-tbody tr").first()).toContainText("fail");
 await expect(page.locator(".record-list")).toContainText("fail");
 await expect(page.locator(".production-actions")).not.toContainText("全部显式判据满足");
});

test("同一产品复检重新执行前置烧录和完整测试并保留两次独立记录",async({page})=>{
 await page.goto("http://127.0.0.1:4302");
 const retestProject={...project,projectId:"project-retest",name:"复检工程",matchMarkers:["RETEST-EPB"],preFlash:{fileName:"EPB_APP.hex",target:"ECU CAN1"}};
 await page.locator('input[type=file]').setInputFiles({name:"RETEST-EPB.json",mimeType:"application/json",buffer:Buffer.from(JSON.stringify(retestProject))});
 await page.getByRole("button",{name:"工位设置"}).click();
 await page.getByRole("button",{name:"新增识别映射"}).click();
 await page.getByPlaceholder("在完整扫码内容中查找的固定标记").fill("RETEST-EPB");
 await page.getByRole("combobox").last().click();await page.getByRole("combobox").last().press("Enter");
 await page.getByRole("dialog").locator(".ant-modal-footer button").last().click();
 const scan=page.getByRole("textbox",{name:"完整扫码内容"});
 const raw="RETEST-EPB-20261224-0007";
 await scan.fill(raw);await page.getByRole("button",{name:"扫码匹配"}).click();
 await page.getByRole("button",{name:"START"}).click();
 await expect(page.locator(".production-actions")).toContainText("全部显式判据满足",{timeout:10000});
 await expect(page.locator(".production-main").getByRole("progressbar")).toHaveAttribute("aria-valuenow","100");
 await expect(page.locator(".record-list > div")).toHaveCount(2);
 await expect(page.locator(".record-list .record-type",{hasText:"整次检测"})).toHaveCount(1);
 await expect(page.locator(".record-list .record-type",{hasText:"用例记录"})).toHaveCount(1);
 await scan.fill(raw);await page.getByRole("button",{name:"扫码匹配"}).click();
 await expect(page.getByText("等待操作员开始本次完整流程")).toBeVisible();
 await page.getByRole("button",{name:"START"}).click();
 await expect(page.locator(".production-actions")).toContainText("全部显式判据满足",{timeout:10000});
 await expect(page.locator(".production-main").getByRole("progressbar")).toHaveAttribute("aria-valuenow","100");
 await expect(page.locator(".record-list > div")).toHaveCount(4);
 await expect(page.locator(".record-list .record-type",{hasText:"整次检测"})).toHaveCount(2);
 await expect(page.locator(".record-list .record-type",{hasText:"用例记录"})).toHaveCount(2);
 await expect(page.locator(".record-list")).toContainText(raw);
});

test("生产运行中操作员停止归档为 interrupted 且不显示 PASS",async({page})=>{
 await page.goto("http://127.0.0.1:4302");
 const longProject={...project,projectId:"project-stop-run",name:"停止运行工程",matchMarkers:["STOP-RUN"],cases:[{...project.cases[0]!,id:"case-stop-run",name:"长步骤用例",steps:[{id:"step-stop-wait",kind:"can.wait",name:"等待期间可停止",input:{milliseconds:5000}}]}]};
 await page.locator('input[type=file]').setInputFiles({name:"STOP-RUN.json",mimeType:"application/json",buffer:Buffer.from(JSON.stringify(longProject))});
 await page.getByRole("button",{name:"工位设置"}).click();
 await page.getByRole("button",{name:"新增识别映射"}).click();
 await page.getByPlaceholder("在完整扫码内容中查找的固定标记").fill("STOP-RUN");
 await page.getByRole("combobox").last().click();
 await page.getByRole("combobox").last().press("Enter");
 await page.getByRole("dialog").locator(".ant-modal-footer button").last().click();
 await page.getByRole("textbox",{name:"完整扫码内容"}).fill("STOP-RUN-20261224-001");
 await page.getByRole("button",{name:"扫码匹配"}).click();
 await page.getByRole("button",{name:"START"}).click();
 await expect(page.getByText("正在检测 长步骤用例",{exact:true})).toBeVisible({timeout:10000});
 await expect(page.locator(".record-list")).toContainText("运行中");
 await page.getByRole("button",{name:/停\s*止/}).click();
 await expect(page.getByText("interrupted",{exact:true}).first()).toBeVisible({timeout:10000});
 await expect(page.locator(".record-list")).toContainText("已停止：操作员停止");
 await expect(page.locator(".record-list")).not.toContainText("pass");
 await expect(page.locator(".record-list > div").filter({hasText:"整次检测"})).toHaveCount(1);
});

test("打开工作台时将遗留运行恢复为结论未知且不自动开始任何操作",async({page})=>{
 const stale={id:"record-stale-production",runId:"run-stale-production",app:"production",projectId:"project-stale-production",productId:"SKU-STALE-001",startedAt:Date.now()-60_000,lifecycleState:"running",verdict:"not-run",reason:"上次进程运行中",evidence:[],sourceSnapshot:{projectId:"project-stale-production",projectName:"恢复核对工程",projectUpdatedAt:1,capturedAt:Date.now()-60_000,cases:[],definitions:[],waveReferences:[]}};
 await page.goto("http://127.0.0.1:4302");
 await page.evaluate(async record=>{const request=indexedDB.open("autotest-ui-rebuild:production-default-v1",1);const db=await new Promise<IDBDatabase>((resolve,reject)=>{request.onupgradeneeded=()=>{if(!request.result.objectStoreNames.contains("entries"))request.result.createObjectStore("entries")};request.onsuccess=()=>resolve(request.result);request.onerror=()=>reject(request.error)});await new Promise<void>((resolve,reject)=>{const transaction=db.transaction("entries","readwrite");transaction.objectStore("entries").put(record,`record/${record.id}`);transaction.oncomplete=()=>resolve();transaction.onerror=()=>reject(transaction.error)});db.close()},stale);
 await page.reload();const row=page.locator(".record-list > div").filter({hasText:"SKU-STALE-001"});await expect(row).toContainText("结论未知");await expect(row).toContainText("没有恢复连接、命令或任务");await expect(row).not.toContainText("pass");await expect(page.getByRole("button",{name:"START"})).toBeDisabled();await expect(page.getByText("尚未扫码",{exact:true})).toBeVisible();
 await row.getByRole("button",{name:"查看记录"}).click();await expect(page.getByRole("dialog")).toContainText("结论未知");await expect(page.getByRole("region",{name:"执行时工程快照"})).toContainText("恢复核对工程");
});

test("关闭生产页面后重开不会自动恢复活动流程或连接",async({page,context})=>{
 const exitProject={...project,projectId:"project-exit-handoff",name:"关闭恢复工程",matchMarkers:["EXIT-HANDOFF"]};await page.goto("http://127.0.0.1:4302/?scenario=preparation-hold");await page.locator('input[type=file]').setInputFiles({name:"EXIT-HANDOFF.json",mimeType:"application/json",buffer:Buffer.from(JSON.stringify(exitProject))});
 await page.getByRole("button",{name:"工位设置"}).click();await page.getByRole("button",{name:"新增识别映射"}).click();await page.getByPlaceholder("在完整扫码内容中查找的固定标记").fill("EXIT-HANDOFF");await page.getByRole("combobox").last().click();await page.getByRole("combobox").last().press("Enter");await page.getByRole("dialog").locator(".ant-modal-footer button").last().click();
 await page.getByRole("textbox",{name:"完整扫码内容"}).fill("EXIT-HANDOFF-001");await page.getByRole("button",{name:"扫码匹配"}).click();await page.getByRole("button",{name:"START"}).click();await expect(page.locator(".record-list")).toContainText("运行中");await expect(page.getByText("确定性场景：准备阶段保持运行",{exact:false})).toBeVisible();
 await page.close();const reopened=await context.newPage();await reopened.goto("http://127.0.0.1:4302");await expect(reopened.getByText("尚未扫码",{exact:true})).toBeVisible();await expect(reopened.getByRole("button",{name:"START"})).toBeDisabled();const row=reopened.locator(".record-list > div").filter({hasText:"EXIT-HANDOFF-001"});await expect(row).toContainText(/interrupted|结论未知/);await expect(row).not.toContainText("pass");await expect(reopened.locator(".record-list > div")).toHaveCount(1);
});

test("扫码后改号必须重新匹配，运行期间保护当前产品和工位",async({page})=>{
 await page.goto("http://127.0.0.1:4302/?scenario=preparation-hold");
 const click=(name:string)=>page.getByRole("button",{name,exact:true}).click();
 await page.locator('input[type=file]').setInputFiles({name:"epb.json",mimeType:"application/json",buffer:Buffer.from(JSON.stringify(project))});
 await expect(page.locator(".project-list")).toContainText(project.name);
 await click("工位设置");
 await click("新增识别映射");
 await page.getByRole("dialog").locator(".ant-modal-footer button").last().click();
 const input=page.getByRole("textbox",{name:"完整扫码内容"});
 await input.fill("EPB-E2E-1");
 await click("扫码匹配");
 const start=page.getByRole("button",{name:"START"});
 await expect(start).toBeEnabled();
 await input.fill("EPB-E2E-2");
 await expect(start).toBeDisabled();
 await click("扫码匹配");
 await start.click();
 await expect(input).toBeDisabled();
 await expect(page.getByRole("button",{name:"工位设置"})).toBeDisabled();
 await expect(page.getByRole("button",{name:"扫码匹配"})).toBeDisabled();
 await page.getByRole("button",{name:/停\s*止/}).click();
 await expect(input).toBeEnabled();
 await expect(page.locator(".record-list")).toContainText("EPB-E2E-2");
 await expect(page.locator(".record-list")).not.toContainText("EPB-E2E-1");
});
