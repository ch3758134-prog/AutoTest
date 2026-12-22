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
