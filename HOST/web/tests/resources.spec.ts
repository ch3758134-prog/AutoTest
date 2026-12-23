import { test, expect } from '@playwright/test';
import { attach } from './driver';

test('create an ordered case and import a real DBC before binding its signal', async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:'导入 DBC'}).click();
    await page.getByRole('button',{name:'确认'}).click();
    await expect(page.getByText(/fixture/)).toBeVisible();
    await page.getByRole('button',{name:'新建测试用例'}).click();
    await page.getByRole('textbox',{name:'名称'}).fill('新用例');
    await page.getByRole('button',{name:'确认'}).click();
    await expect(page.getByRole('heading',{name:'新用例'})).toBeVisible();
    await page.getByRole('button',{name:'添加步骤'}).first().click();
    await page.getByRole('button',{name:/读取 CAN 信号/}).click();
    await page.getByRole('row',{name:/读取 CAN 信号 Read/}).click();
    await page.getByRole('button',{name:'绑定对象',exact:true}).click();
    await page.getByRole('textbox',{name:'搜索工程对象'}).fill('Speed');
    await page.getByRole('button',{name:/信号 .*Speed/}).click();
    await page.getByRole('button',{name:'保存',exact:true}).click();
    const disk=await driver.send({control:'inspect'}) as {docs:{name:string;mappings:{name:string;kind:string}[]}[]};
    expect(disk.docs.find(d=>d.name==='新用例')?.mappings.some(m=>m.kind==='Signal'&&m.name.includes('Speed'))).toBe(true);
  } finally {await driver.close();}
});

test('CAN observation origin and subsequent read persist with the same signal',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:'导入 DBC'}).click();
    await page.getByRole('button',{name:'确认'}).click();
    for (const [title,type] of [['开始 CAN 信号观察','CanObserveStart'],['读取 CAN 信号','Read']]) {
      if(type==='CanObserveStart') await page.getByRole('button',{name:'添加步骤'}).first().click();
      else await page.getByRole('button',{name:'插入步骤',exact:true}).click();
      await page.getByRole('button',{name:new RegExp(title!)}).click();
      await page.getByRole('row',{name:new RegExp(title!+' '+type)}).click();
      await page.getByRole('button',{name:'绑定对象',exact:true}).click();
      await page.getByLabel('搜索工程对象').fill('Speed');
      await page.getByRole('button',{name:/信号 .*Speed/}).click();
      if(type==='Read') {
        await page.getByRole('row',{name:/读取 CAN 信号 Read/}).dblclick();
        await page.getByLabel('从指定观察开始（可选）').fill('observation1');
        await page.getByRole('button',{name:'应用属性'}).click();
      }
    }
    await page.getByRole('button',{name:'保存',exact:true}).click();
    const disk=await driver.send({control:'inspect'}) as {
      docs:{phases:{Prepare:{type:string;properties:Record<string,string>}[]}}[]};
    const steps=disk.docs.flatMap(d=>d.phases.Prepare);
    const origin=steps.find(s=>s.type==='CanObserveStart'), read=steps.find(s=>s.type==='Read');
    expect(origin?.properties.target).toBe(read?.properties.target);
    expect(origin?.properties.observation).toBe('observation1');
    expect(read?.properties.observation).toBe('observation1');
  } finally {await driver.close();}
});
