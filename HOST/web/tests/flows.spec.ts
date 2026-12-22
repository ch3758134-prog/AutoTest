import { test, expect } from '@playwright/test';
import { attach } from './driver';

test('edit a public flow and pin its saved revision in a test', async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:'新建公共流程'}).click();
    await page.getByRole('textbox',{name:'名称'}).fill('公共等待');
    await page.getByRole('button',{name:'确认'}).click();
    await expect(page.getByRole('heading',{name:'公共等待'})).toBeVisible();
    await expect(page.locator('.tree-row.phase')).toHaveCount(1);
    await page.getByRole('button',{name:'添加步骤'}).click();
    await page.getByRole('button',{name:/固定等待/}).click();
    await page.getByRole('button',{name:'保存',exact:true}).click();
    await page.getByRole('button',{name:'准备',exact:true}).click();
    await page.getByRole('button',{name:'添加步骤'}).first().click();
    await page.getByRole('button',{name:/调用公共流程/}).click();
    await page.getByRole('row',{name:/调用公共流程 CallPublicFlow/}).click();
    await page.getByRole('button',{name:'选择公共流程'}).click();
    await page.getByRole('button',{name:/公共等待 · r/}).click();
    await page.getByRole('button',{name:'保存',exact:true}).click();
    const disk=await driver.send({control:'inspect'}) as {flows:{name:string;revision:number;body:{type:string}[]}[]};
    expect(disk.flows.find(f=>f.name==='公共等待')?.body.map(x=>x.type)).toEqual(['Wait']);
  } finally {await driver.close();}
});
