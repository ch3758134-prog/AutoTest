import { test, expect } from '@playwright/test';
import { attach } from './driver';

test('read an isolated development record without changing its database',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    const seed=await driver.send({control:'seed-records'}) as {sha:string};
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'检测记录'}).click();
    await page.getByRole('button',{name:'选择记录库'}).click();
    await page.getByRole('button',{name:'离线开发记录'}).click();
    await expect(page.getByText(/冻结快照 SHA-256/)).toBeVisible();
    await expect(page.getByRole('cell',{name:'Development'})).toBeVisible();
    await page.getByText('查看当次冻结定义').click();
    await expect(page.locator('pre').first()).toContainText('test-fixture');
    await page.getByRole('button',{name:'只读查看'}).click();
    await expect(page.getByText(/offline-history-vector/)).toBeVisible();
    await page.getByRole('button',{name:'导出 JSON'}).click();
    await expect(page.getByRole('status')).toContainText('报告已导出');
    await page.getByRole('button',{name:'导出 JSON'}).click();
    await expect(page.getByRole('alert')).toBeVisible();
    const after=await driver.send({control:'record-hash'}) as {sha:string};
    expect(after.sha).toBe(seed.sha);
  } finally {await driver.close();}
});
