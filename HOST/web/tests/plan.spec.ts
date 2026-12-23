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

test('engineering breakpoints persist and selected-step preflight uses the real scope',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    const row=page.getByRole('row',{name:'等待 2 Wait',exact:true});
    await row.click();await page.keyboard.press('F9');
    await expect(row.getByLabel('工程断点')).toBeVisible();
    await page.getByRole('button',{name:'所选步骤预检'}).click();
    const dialog=page.getByRole('dialog',{name:'运行预检'});
    await expect(dialog.getByText('计划结构预检通过。')).toBeVisible();
    await expect(dialog.getByRole('button',{name:'开始真实测试'})).toBeDisabled();
    await dialog.getByRole('button',{name:'关闭'}).click();
    await page.getByRole('button',{name:'保存',exact:true}).click();
    const disk=await driver.send({control:'inspect'}) as {docs:{phases:{Test:{properties:Record<string,string>}[]}}[]};
    expect(disk.docs[0]?.phases.Test[1]?.properties['editor.breakpoint']).toBe('true');
    await row.click();await page.keyboard.press('F9');
    await expect(row.getByLabel('工程断点')).toHaveCount(0);
    await page.getByRole('button',{name:'撤销'}).click();
    await expect(row.getByLabel('工程断点')).toBeVisible();
  } finally {await driver.close();}
});

test('offline TEST cannot start or stop another run',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    const hello=await driver.send({message:{v:1,kind:'request',requestId:'hello',name:'ui.hello',
      payload:{buildId:driver.buildId,entry:'desktop'}}}) as {result:{sessionId:string}};
    const send=async(name:string,payload:unknown,sessionId=hello.result.sessionId)=>
      await driver.send({message:{v:1,kind:'request',requestId:crypto.randomUUID(),sessionId,name,
        scope:{projectId:'00000000-0000-0000-0000-000000000001',
          assetId:'00000000-0000-0000-0000-000000000002',documentId:'00000000-0000-0000-0000-000000000003'},
        payload,operationId:crypto.randomUUID()}}) as {ok:boolean;error:{code:string}};
    const start=await send('test.runStart',{fingerprint:'invalid',confirmation:'invalid',dutIdentity:''});
    expect(start.ok).toBe(false);
    const stop=await send('test.runStop',{runId:'unknown'});
    expect(stop.ok).toBe(false);expect(stop.error.code).toBe('NOT_FOUND');
    const stale=await send('test.runStop',{runId:'unknown'},'old-session');
    expect(stale.ok).toBe(false);expect(stale.error.code).toBe('NOT_ALLOWED');
  } finally {await driver.close();}
});
