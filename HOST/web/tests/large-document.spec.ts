import { test, expect } from '@playwright/test';
import { attach } from './driver';

test('large TEST response is verified and editable without losing rows',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    const seed=await driver.send({control:'seed-large-test'}) as {count:number};
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    await expect(page.getByRole('row',{name:/^测+0 Wait$/})).toBeVisible();
    await page.getByRole('button',{name:'插入步骤'}).click();
    await page.getByRole('button',{name:/固定等待/}).click();
    await page.getByRole('button',{name:'保存',exact:true}).click();
    const disk=await driver.send({control:'inspect'}) as {docs:{waits:unknown[]}[]};
    expect(disk.docs[0]?.waits).toHaveLength(seed.count+1);
  } finally {await driver.close();}
});
