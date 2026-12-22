import { test, expect } from '@playwright/test';
import { attach } from './driver';

test('production entry displays offline facts and cannot edit an engineering project',async({context,page})=>{
  const driver=await attach(context,page,'production');
  try {
    await page.goto('https://autotest.example/production.html');
    await expect(page.getByRole('heading',{name:'离线工位审查'})).toBeVisible();
    await expect(page.getByText('等待识别并加载检测工程。')).toBeVisible();
    await expect(page.getByText('尚无执行步骤记录。')).toBeVisible();
    await page.getByRole('button',{name:'检测记录'}).click();
    await expect(page.getByRole('button',{name:'选择记录库'})).toBeVisible();
    const hello=await driver.send({message:{v:1,kind:'request',requestId:'hello-probe',
      name:'ui.hello',payload:{buildId:driver.buildId,entry:'production'}}}) as {result:{sessionId:string}};
    const denied=await driver.send({message:{v:1,kind:'request',requestId:'edit-probe',
      sessionId:hello.result.sessionId,name:'workspace.create',operationId:'forbidden',
      payload:{name:'不允许'}}}) as {ok:boolean;error:{code:string}};
    expect(denied.ok).toBe(false);
    expect(denied.error.code).toBe('NOT_ALLOWED');
  } finally {await driver.close();}
});
