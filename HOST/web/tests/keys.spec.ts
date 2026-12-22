import { test, expect } from '@playwright/test';
import { attach } from './driver';

test('key action catalog persists full masks and distinct wait steps without output',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:'模拟按键配置'}).click();
    await page.getByRole('button',{name:'创建按键动作库'}).click();
    await page.getByRole('button',{name:'新增动作'}).click();
    await page.getByLabel('动作名称').fill('组合动作');
    await page.getByRole('button',{name:'KEY 1',exact:true}).click();
    await page.getByRole('button',{name:'KEY 20',exact:true}).click();
    await page.getByLabel('保持时间 (ms)').fill('250');
    await page.getByRole('button',{name:'添加步骤'}).click();
    await page.getByLabel('仅等待').check();
    await page.getByRole('button',{name:'保存按键配置'}).click();
    await expect(page.getByRole('status')).toContainText('已保存并回读');
    const disk=await driver.send({control:'inspect-keys'}) as {Actions:{Name:string;Steps:{KeyMask:number;HoldMs:number;WaitOnly:boolean}[]}[]};
    expect(disk.Actions[0]?.Name).toBe('组合动作');
    expect(disk.Actions[0]?.Steps).toMatchObject([
      {KeyMask:0x80001,HoldMs:250,WaitOnly:false},{KeyMask:0,HoldMs:100,WaitOnly:true}
    ]);
    await driver.send({control:'reopen'});
    await page.reload();
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:'模拟按键配置'}).click();
    await expect(page.getByLabel('动作名称')).toHaveValue('组合动作');
    await expect(page.getByRole('button',{name:'KEY 20',exact:true})).toHaveAttribute('aria-pressed','true');
  } finally {await driver.close();}
});
