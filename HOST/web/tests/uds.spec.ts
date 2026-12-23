import { test, expect } from '@playwright/test';
import { attach } from './driver';

test('UDS sequence saves through the real store and rejects external changes',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'UDS 序列'}).click();
    await page.getByRole('button',{name:'打开 UDS 序列'}).click();
    await expect(page.getByLabel('配置名称')).toHaveValue('离线诊断');
    await page.getByLabel('配置名称').fill('修改后的序列');
    await page.getByRole('button',{name:'添加请求'}).click();
    await page.getByLabel('名称 2').fill('读取版本');
    await page.getByLabel('请求 HEX').nth(1).fill('22 F1 89');
    await page.getByRole('button',{name:'保存序列'}).click();
    await expect(page.getByRole('status')).toContainText('已保存并回读');
    const disk=await driver.send({control:'inspect-uds'}) as {Profile:{Name:string};Services:{Name:string}[]};
    expect(disk.Profile.Name).toBe('修改后的序列');
    expect(disk.Services.map(s=>s.Name)).toEqual(['读取 VIN','读取版本']);
    await driver.send({control:'change-uds'});
    await page.getByLabel('配置名称').fill('不能覆盖外部修改');
    await page.getByRole('button',{name:'保存序列'}).click();
    await expect(page.getByRole('alert')).toContainText('被外部修改');
    await page.getByRole('button',{name:'放弃修改'}).click();
    await page.getByRole('button',{name:'确认放弃'}).click();
    await page.getByRole('button',{name:'打开 UDS 序列'}).click();
    await expect(page.getByLabel('配置名称')).toHaveValue('外部修改');
  } finally {await driver.close();}
});

test('security access cannot be projected or saved through the web editor',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'UDS 序列'}).click();
    await page.getByRole('button',{name:'打开 UDS 序列'}).click();
    await page.getByLabel('请求 HEX').fill('27 01');
    await page.getByRole('button',{name:'保存序列'}).click();
    await expect(page.getByRole('alert')).toContainText('安全访问材料');
    const disk=await driver.send({control:'inspect-uds'}) as {Services:{RequestHex:string}[]};
    expect(disk.Services[0]?.RequestHex).toBe('22 F1 90');
  } finally {await driver.close();}
});

test('declared UDS fields persist through the real document store',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'UDS 序列'}).click();
    await page.getByRole('button',{name:'打开 UDS 序列'}).click();
    await page.getByText('声明响应字段').click();
    await page.getByRole('button',{name:'添加响应字段'}).click();
    await page.getByLabel('字段名').fill('版本');
    await page.getByLabel('类型',{exact:true}).selectOption('Ascii');
    await page.getByLabel('响应字节起点（含 SID）').fill('3');
    await page.getByLabel('长度',{exact:true}).fill('4');
    await page.getByRole('button',{name:'保存序列'}).click();
    await expect(page.getByRole('status')).toContainText('已保存并回读');
    const disk=await driver.send({control:'inspect-uds'}) as {Services:{ResponseFields:{Name:string;Kind:string;Offset:number;Length:number}[]}[]};
    expect(disk.Services[0]?.ResponseFields[0]).toMatchObject({Name:'版本',Kind:'Ascii',Offset:3,Length:4});
    await page.getByText('声明响应字段').click();
    await expect(page.getByLabel('字段名')).toHaveValue('版本');
  } finally {await driver.close();}
});


test('saved UDS is adopted as an independent project revision and survives reopening',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:'UDS 序列'}).click();
    await page.getByRole('button',{name:'打开 UDS 序列'}).click();
    await expect(page.getByLabel('配置名称')).toHaveValue('离线诊断');
    await page.getByLabel('独立副本名称').fill('版本诊断');
    await page.getByRole('button',{name:'选用到工程'}).click();
    await expect(page.getByRole('status')).toContainText('已选用');
    await expect(page.getByLabel('工程诊断资源')).not.toHaveValue('');
    await page.getByLabel('配置名称').fill('工程内版本');
    await page.getByRole('button',{name:'保存序列'}).click();
    await expect(page.getByRole('status')).toContainText('已保存');
    await driver.send({control:'reopen'});
    await page.reload();
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:'UDS 序列'}).click();
    await page.getByLabel('工程诊断资源').selectOption({label:'版本诊断 · r2'});
    await expect(page.getByLabel('配置名称')).toHaveValue('工程内版本');
    await page.getByRole('button',{name:'打开 UDS 序列'}).click();
    await expect(page.getByLabel('配置名称')).toHaveValue('离线诊断');
  } finally {await driver.close();}
});


test('adopted UDS preset binds to a TEST step and retains its revision',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:'UDS 序列'}).click();
    await page.getByRole('button',{name:'打开 UDS 序列'}).click();
    await page.getByLabel('独立副本名称').fill('诊断资源');
    await page.getByRole('button',{name:'选用到工程'}).click();
    await expect(page.getByRole('status')).toContainText('已选用');
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:'添加步骤'}).first().click();
    await page.getByRole('button',{name:/执行诊断请求/}).click();
    await page.getByRole('row',{name:/执行诊断请求 UdsRequest/}).click();
    await page.getByRole('button',{name:'绑定对象',exact:true}).click();
    await page.getByLabel('搜索工程对象').fill('诊断资源');
    await page.getByRole('button',{name:/UDS \/ 诊断资源/}).click();
    await page.getByRole('button',{name:'保存',exact:true}).click();
    const disk=await driver.send({control:'inspect'}) as {
      docs:{udsMappings:{OperationName:string;AssetRevision:number;AssetSha256:string}[]}[]};
    const mapping=disk.docs.flatMap(d=>d.udsMappings)[0];
    expect(mapping).toMatchObject({OperationName:'读取 VIN',AssetRevision:1});
    await driver.send({control:'reopen'});
    await page.reload();
    await page.getByRole('button',{name:'打开工程'}).click();
    await expect(page.getByRole('row',{name:/执行诊断请求 UdsRequest/})).toBeVisible();
  } finally {await driver.close();}
});
