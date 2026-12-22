import { test, expect } from '@playwright/test';
import { attach } from './driver';

test('import replay evidence and promote a verified original interval', async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:'导入 DBC'}).click();
    await page.getByRole('button',{name:'确认'}).click();
    await expect(page.getByRole('button',{name:/fixture · DBC/})).toBeVisible();
    await driver.send({control:'seed-wave'});
    await page.getByRole('button',{name:'导入波形证据'}).click();
    await page.getByRole('button',{name:'确认'}).click();
    await page.getByRole('button',{name:/fixture.wave · 波形证据/}).click();
    await expect(page.getByRole('img',{name:'波形曲线'})).toBeVisible();
    await expect(page.getByText(/Speed · 0x123 · km\/h · Replay/)).toBeVisible();
    await page.getByLabel('A 时间 (s)').fill('0.2');
    await page.getByLabel('B 时间 (s)').fill('0.6');
    await page.getByRole('button',{name:'查看区间'}).click();
    await page.getByLabel('标准名称').fill('回放标准');
    await page.getByRole('button',{name:'保存标准波形'}).click();
    await expect(page.getByRole('status')).toContainText('标准已保存');
    await page.getByRole('button',{name:'标准波形',exact:true}).click();
    await page.getByRole('button',{name:'回放标准 · 1 路'}).click();
    await expect(page.getByRole('img',{name:'Speed 标准曲线'})).toBeVisible();
    await page.getByRole('button',{name:/fixture.wave · 波形证据/}).click();
    await page.getByRole('combobox',{name:'标准',exact:true}).selectOption({label:'回放标准'});
    await page.getByRole('button',{name:'比较预览'}).click();
    await expect(page.getByRole('status')).toContainText('回放标准');
    const disk=await driver.send({control:'inspect'}) as {standards:{name:string;channels:number}[]};
    expect(disk.standards).toEqual([{name:'回放标准',channels:1}]);
    await driver.send({control:'reopen'});
  } finally {await driver.close();}
});
