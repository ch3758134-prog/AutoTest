import { test, expect } from '@playwright/test';
import { attach } from './driver';

test('bind an actual project object to a step and persist its identity', async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:'添加步骤'}).first().click();
    await page.getByRole('button',{name:/切换 IGN/}).click();
    const step=page.getByRole('row',{name:/切换 IGN Write/});
    await step.click();
    await page.getByRole('button',{name:'绑定对象',exact:true}).click();
    await page.getByRole('button',{name:/台架 \/ IGN/}).click();
    await expect(page.getByRole('dialog',{name:'绑定测试对象'})).toHaveCount(0);
    await page.getByRole('button',{name:'保存',exact:true}).click();
    const disk=await driver.send({control:'inspect'}) as {docs:{mappings:{name:string;kind:string}[]}[]};
    expect(disk.docs.flatMap(d=>d.mappings)).toContainEqual({name:'IGN',kind:'Ignition'});
  } finally {await driver.close();}
});
