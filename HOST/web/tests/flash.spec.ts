import { test, expect } from '@playwright/test';
import { attach } from './driver';

test('save native flash draft and import firmware without execution',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:'烧录配置'}).click();
    await page.getByLabel('ECU 型号').fill('HYDEPB');
    await page.getByRole('button',{name:'创建烧录配置草稿'}).click();
    await page.getByLabel('APP 请求 CAN ID').fill('0x747');
    await page.getByLabel('APP 响应 CAN ID').fill('0x74F');
    await page.getByLabel('Boot 请求 CAN ID').fill('0x18DA50F1');
    await page.getByLabel('Boot 响应 CAN ID').fill('0x18DAF150');
    await page.getByLabel('擦除起始地址').fill('0x10008000');
    await page.getByLabel('擦除结束地址（含）').fill('0x1006FFFF');
    await page.getByRole('button',{name:'保存烧录配置'}).click();
    await expect(page.getByRole('status')).toContainText('已保存');
    await page.getByRole('button',{name:'选择并导入固件'}).click();
    await expect(page.getByText(/固件：fixture.hex/)).toBeVisible();
    const disk=await driver.send({control:'inspect'}) as {flash:{model:string;revision:number;firmwareSha:string}};
    expect(disk.flash.model).toBe('HYDEPB');
    expect(disk.flash.revision).toBe(2);
    expect(disk.flash.firmwareSha).toMatch(/^[a-f0-9]{64}$/i);
    await page.getByLabel('ECU 型号').fill('OTHER');
    await page.getByRole('button',{name:'放弃修改'}).click();
    await page.getByRole('button',{name:'确认放弃'}).click();
    await expect(page.getByLabel('ECU 型号')).toHaveValue('HYDEPB');
  } finally {await driver.close();}
});
