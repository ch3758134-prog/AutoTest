import { test, expect } from '@playwright/test';
import { attach } from './driver';

test('large TEST response is verified and editable without losing rows',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    const seed=await driver.send({control:'seed-large-test'}) as {count:number};
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    const first=page.getByRole('row',{name:/^测+0 Wait$/});
    await expect(first).toBeVisible();
    await first.dblclick();
    await expect(page.getByRole('spinbutton',{name:'等待时间（ms）'})).toHaveValue('3000');
    await page.getByRole('spinbutton',{name:'等待时间（ms）'}).fill('2250');
    await page.getByRole('button',{name:'应用属性'}).click();
    await page.getByRole('button',{name:'插入步骤'}).click();
    await page.getByRole('button',{name:/固定等待/}).click();
    await page.getByRole('button',{name:'保存',exact:true}).click();
    const disk=await driver.send({control:'inspect'}) as {docs:{waits:unknown[]}[]};
    expect(disk.docs[0]?.waits).toHaveLength(seed.count+1);
    expect(disk.docs[0]?.waits).toEqual(expect.arrayContaining([expect.objectContaining({milliseconds:'2250'})]));
  } finally {await driver.close();}
});
