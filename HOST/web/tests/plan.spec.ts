import { test, expect } from '@playwright/test';
import { attach } from './driver';

test('TEST preflight uses the real compiler and never grants offline execution',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:'运行预检'}).click();
    const dialog=page.getByRole('dialog',{name:'运行预检'});
    await expect(dialog.getByText('计划结构预检通过。')).toBeVisible();
    await expect(dialog.getByText(/计划 SHA-256/)).toBeVisible();
    await expect(dialog.getByRole('button',{name:'开始真实测试'})).toBeDisabled();
    await dialog.getByRole('button',{name:'关闭'}).click();
    await page.getByRole('button',{name:'添加步骤'}).first().click();
    await page.getByRole('button',{name:/读取 CAN 信号/}).click();
    await page.getByRole('button',{name:'运行预检'}).click();
    await expect(dialog.getByText(/预检发现 \d+ 项问题/)).toBeVisible();
    await expect(dialog.getByRole('button',{name:'开始真实测试'})).toBeDisabled();
  } finally {await driver.close();}
});
