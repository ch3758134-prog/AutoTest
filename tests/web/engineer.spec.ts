import {test,expect,type Page} from "@playwright/test";
import path from "node:path";
import {pathToFileURL} from "node:url";
const open=(p:Page,app="")=>p.goto(pathToFileURL(path.resolve("dist/web",app,"index.html")).href);
const dbc=`VERSION "AT-CURRENT"
BO_ 1794 EPB_Status: 8 ECU
 SG_ State : 8|8@1+ (1,0) [0|255] "" Host
BO_ 801 EPB_Motor: 8 ECU
 SG_ Mot_L_current : 0|16@1+ (0.01,0) [0|50] "A" Host
 SG_ Mot_R_current : 16|16@1+ (0.01,0) [0|50] "A" Host`;
const shot=(p:Page,name:string)=>p.screenshot({path:test.info().outputPath(name+".png")});
test("从 DBC 和一次操作做出可复检的双路电流工程",async({page,context})=>{
 test.setTimeout(750000);
 const click=(name:string)=>page.getByRole("button",{name,exact:true}).click();
 const box=(name:string)=>page.getByRole("textbox",{name,exact:true});
 await open(page);await click("连接虚拟工位");
 await click("DBC");await box("DBC 文件名").fill("双路电流.dbc");
 await box("DBC 原始内容").fill(dbc);await click("载入 / 重新解析");
 await expect(page.getByRole("row").filter({hasText:"EPB_Motor"})).toBeVisible();
 await click("保存定义修订");await shot(page,"dbc");
 await click("CAN / 实时观察");
 await box("状态请求 CAN ID").fill("702");await page.getByRole("switch").first().uncheck();
 await box("状态请求 DATA (HEX)").fill("10 21 00 00 00 00 00 00");
 await click("单次发送当前帧");await click("启动当前帧周期");
 await expect(page.getByText(/周期发送中/).first()).toBeVisible();
 await shot(page,"can");await click("停止全部周期");
 await click("将当前帧加入测试");await page.getByPlaceholder("输入新工程名称").fill("EPB-21");
 await page.getByPlaceholder("输入首个用例名称").fill("通信应答");
 await click("创建并加入");await box("期望响应").fill("50 21 00 00 00 00 00 00");await click("应用并保存");
 await click("DBC");await click("将当前信号检查加入测试");
 await expect(box("期望信号值")).toHaveValue("33");await click("应用并保存");
 await click("手动台架");await page.getByRole("checkbox",{name:"K1",exact:true}).check();
 await click("发送虚拟按键掩码");await shot(page,"key");await click("显式释放全部按键");
 await click("加入当前测试");await page.getByRole("checkbox",{name:"核对按键反馈"}).check();
 await click("应用并保存");await click("手动台架");
 await page.getByRole("checkbox",{name:"K1",exact:true}).uncheck();
 await click("加入当前测试");await page.getByRole("checkbox",{name:"核对按键反馈"}).check();
 await click("应用并保存");
 await page.getByRole("button",{name:/^波\s*形$/}).click();
 await shot(page,"wave");
 const select=page.getByRole("combobox",{name:"波形组 1 信号选择"});
 await select.click();await select.fill("Mot_L_current");
 await page.locator(".ant-select-dropdown:visible .ant-select-item-option").filter({hasText:"Mot_L_current"}).first().click();
 await page.keyboard.press("Escape");await click("开始本组");await click("手动台架");
 await page.getByRole("checkbox",{name:"K1",exact:true}).check();
 await click("发送虚拟按键掩码");
 await page.getByRole("button",{name:/^波\s*形$/}).click();
 await expect(page.locator(".wave-peaks")).toContainText("31 点 · 峰值 8.6 A");
 await click("手动台架");await click("显式释放全部按键");
 await page.getByRole("button",{name:/^波\s*形$/}).click();await click("停止本组");
 await expect(page.locator(".wave-peaks")).toContainText("峰值 8.6 A");
 await click("截取电流段");
 await expect(page.getByRole("checkbox",{name:"波形组 1 显示裁剪"})).toBeChecked();
 await shot(page,"manual");
 const add=async(motor:string,mask:string,peak:string)=>{
  if(mask!=="K1"){
   await page.getByRole("button",{name:/^波\s*形$/}).click();
   await click("新增波形组");
   const next=page.getByRole("combobox",{name:"波形组 2 信号选择"});
   await next.click();await next.fill("Mot_R_current");
   await page.locator(".ant-select-dropdown:visible .ant-select-item-option").filter({hasText:"Mot_R_current"}).first().click();
   await page.keyboard.press("Escape");
  }
  const group=page.locator(".wave-group-card").last();
  await group.getByRole("textbox",{name:/组名称/}).fill(motor);
  if(mask==="K2"){
   await group.getByRole("combobox",{name:/同步按键/}).click();
   await page.locator(".ant-select-dropdown:visible .ant-select-item-option").filter({hasText:"K2 · 右电机"}).first().click();
  }
  await group.getByRole("button",{name:"按键采集 600 ms"}).click();
  await expect(group.locator(".wave-peaks")).toContainText(mask+" · 600 ms");
  await expect(group.locator(".wave-peaks")).toContainText("31 点 · 峰值 "+peak+" A");
  await group.getByRole("spinbutton",{name:/current 允许差值/}).fill("0.25");
  await group.getByRole("button",{name:"保存本组 A/B 为参考"}).click();
  await expect(group.getByRole("button",{name:"另建用例并加入"})).toBeEnabled();
  await shot(page,mask);await group.getByRole("button",{name:"另建用例并加入"}).click();
  await expect(page.locator(".case-name").last()).toContainText(motor);
 };
 await add("左电机电流","K1","8.6");await add("右电机电流","K2","7.74");
 await click("检测设置");await page.getByText("每次完整检测前烧录").click();
 await click("使用演示固件");await click("保存设置");
 const file=page.waitForEvent("download");await page.locator(".toolbar").getByRole("button",{name:/导\s*出/}).click();
 await (await file).saveAs(test.info().outputPath("EPB-21.autotest-project.json"));
 await click("整程试跑");await click("开始整程试跑");
 await expect(page.locator(".program-state")).toContainText("全部显式判据满足");
 await shot(page,"program");
 await click("交给生产");await click("留在调试");
 const line=await context.newPage();await open(line,"production");
 const op=(name:string)=>line.getByRole("button",{name,exact:true}).click();
 await op("接收工程");await op("接收此版");await op("设置扫码标记");
 await line.getByRole("dialog").locator(".ant-modal-footer button").last().click();
 const scan=line.getByRole("textbox",{name:"完整扫码内容"});
 await scan.fill("EPB-21-0001");await scan.press("Enter");await shot(line,"ready");
 await op("START");await expect(line.locator(".station-result")).toContainText("全部显式判据满足");
 await shot(line,"pass");
 const part=async(name:string)=>{
  await line.getByRole("combobox",{name:"虚拟样件"}).click();
  await line.locator(".ant-select-dropdown:visible .ant-select-item-option").filter({hasText:name}).click();
 };
 const result=line.locator(".station-result");
 await op("下一件");await part("左侧无电流");
 await scan.fill("EPB-21-0002");await scan.press("Enter");await op("START");
 await expect(result).toContainText("不合格");
 await expect(result).toContainText("8.6 A");
 await expect(line.locator(".stages .stage").nth(2)).toContainText("不合格");
 await shot(line,"fail");await result.locator(".problem-link").click();
 const detail=line.getByRole("dialog");
 await expect(detail.locator(".case-evidence summary")).toContainText("02");
 await expect(detail).toContainText("实测峰值 0 A");await expect(detail).toContainText("参考峰值 8.6 A");
 await expect(detail).toContainText("允许 ±0.25 A");await shot(line,"trace");
 await line.keyboard.press("Escape");await part("正常样件");await op("复检本件");await op("START");
 await expect(result).toContainText("全部显式判据满足");
 const records=line.locator(".record-list > div").filter({hasText:"整次检测"});
 await expect(records).toHaveCount(3);
 await records.filter({hasText:"fail"}).getByRole("button",{name:"查看记录"}).click();
 await expect(detail).toContainText("左侧无电流");await expect(detail).toContainText("实测峰值 0 A");
 await shot(line,"history");await line.keyboard.press("Escape");
 await op("下一件");await expect(scan).toHaveValue("");
 await part("右侧电流偏高");await scan.fill("EPB-21-0003");await scan.press("Enter");await op("START");
 await expect(result).toContainText("右电机电流");await expect(result).toContainText("1.72 A");
 await result.locator(".problem-link").click();
 await expect(detail).toContainText("实测峰值 9.46 A");
 await expect(detail).toContainText("参考峰值 7.74 A");
 await shot(line,"right");
 await line.keyboard.press("Escape");await op("下一件");
 await expect(line.locator(".production-toolbar")).toContainText("正常样件");
});

test("重开双电机示例，故意将左侧采集改为 K2 再改回，动作和判定分开显示",async({page})=>{
 await page.setViewportSize({width:1920,height:1080});
 await open(page);
 const click=(name:string)=>page.getByRole("button",{name,exact:true}).click();
 await click("双电机示例");
 await page.locator(".case-name").filter({hasText:"左电机电流"}).click();
 const steps=page.locator(".step-select");
 await expect(steps.last()).toContainText("±0.25 A");
 await steps.last().click();
 await expect(page.getByRole("spinbutton",{name:"Mot_L_current 允许偏差"})).toHaveValue("0.25");
 await expect(page.locator(".step-fields")).toContainText("采集 左电机电流");
 const choose=async(key:string)=>{
  await steps.first().click();await page.getByRole("combobox",{name:"采集动作"}).click();
  await page.locator(".ant-select-dropdown:visible .ant-select-item-option").filter({hasText:key}).first().click();
  await click("应用并保存");await expect(steps.first()).toContainText(key.slice(0,2));
  await click("整程试跑");await click("开始整程试跑");
 };
 await choose("K2 · 右电机");await expect(page.locator(".program-state")).toContainText("不合格");
 await expect(page.locator(".program-review .wave-detail.fail")).toContainText("最大偏差 8.6 A");
 await shot(page,"miswire");await click("返回编排");
 await choose("K1 · 左电机");await expect(page.locator(".program-state")).toContainText("全部显式判据满足");
 await click("返回编排");
 await expect(page.getByRole("treeitem").first()).toContainText("已执行");
 await expect(page.getByRole("treeitem").last()).toContainText("合格");
 await shot(page,"corrected");
});
