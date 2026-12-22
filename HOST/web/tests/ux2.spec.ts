import { test, expect } from '@playwright/test';
import { attach } from './driver';
test('UX2 saves a real wait, supports undo and reloads from disk',async ({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    await expect(page.getByRole('heading',{name:'隔离工程'})).toBeVisible();
    await page.getByRole('button',{name:/等待 1/}).click();
    await page.getByRole('spinbutton',{name:'等待时间（ms）'}).fill('2250');
    await page.getByRole('button',{name:'应用属性'}).click();
    await expect(page.getByRole('button',{name:'保存',exact:true})).toBeEnabled();
    await page.getByRole('button',{name:'撤销'}).click();
    await expect(page.getByRole('button',{name:'重做'})).toBeEnabled();
    await page.getByRole('button',{name:'重做'}).click();
    await page.getByRole('button',{name:'保存',exact:true}).click();
    await expect(page.getByRole('button',{name:'保存',exact:true})).toBeDisabled();
    const disk=await driver.send({control:'inspect'}) as {docs:{waits:{milliseconds:string}[]}[]};
    expect(disk.docs.flatMap(d=>d.waits).some(w=>w.milliseconds==='2250')).toBe(true);
    await driver.send({control:'reopen'});
    await page.reload();
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:/等待 1/}).click();
    await expect(page.getByRole('spinbutton',{name:'等待时间（ms）'})).toHaveValue('2250');
  } finally {await driver.close();}
});
test('UX2 offline navigation rejects external resources',async ({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await expect(page.getByRole('button',{name:'打开工程'})).toBeEnabled();
    const blocked=await page.evaluate(async()=>{try{await fetch('https://example.org/');return false;}catch{return true;}});
    expect(blocked).toBe(true);
  } finally {await driver.close();}
});
