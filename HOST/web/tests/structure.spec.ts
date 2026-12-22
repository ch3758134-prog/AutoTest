import { test, expect } from '@playwright/test';
import { attach } from './driver';
test('UX2 contract structural branches, cancel, copy, move and persist',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:'添加步骤'}).first().click();
    await page.getByRole('button',{name:/条件分支 IF/}).click();
    const then=page.locator('.tree-row.slot').filter({hasText:'THEN'});
    await then.getByRole('button',{name:'添加步骤'}).click();
    await page.getByRole('button',{name:/固定等待/}).click();
    const wait=then.locator('..').count(); // branch is represented by the following stable step row
    expect(await wait).toBeGreaterThan(0);
    const created=page.getByRole('row',{name:/固定等待 Wait/});
    await created.dblclick();
    await page.getByRole('spinbutton',{name:'等待时间（ms）'}).fill('300');
    await page.getByRole('button',{name:'取消'}).click();
    await created.dblclick();
    await expect(page.getByRole('spinbutton',{name:'等待时间（ms）'})).toHaveValue('500');
    await page.getByRole('spinbutton',{name:'等待时间（ms）'}).fill('300');
    await page.getByRole('button',{name:'应用属性'}).click();
    await created.click({button:'right'});
    await page.getByRole('menuitem',{name:'复制步骤'}).click();
    await expect(created).toHaveCount(2);
    await created.nth(1).click({button:'right'});
    await page.getByRole('menuitem',{name:'上移'}).click();
    await created.nth(1).click({button:'right'});
    await page.getByRole('menuitem',{name:'删除'}).click();
    await expect(created).toHaveCount(1);
    await page.getByRole('button',{name:'保存',exact:true}).click();
    const disk=await driver.send({control:'inspect'}) as {docs:{phases:{Prepare:{type:string;slots:{then?:{type:string}[]}}[]}}[]};
    const first=disk.docs.flatMap(d=>d.phases.Prepare).find(n=>n.type==='If');
    expect(first?.slots.then?.map(n=>n.type)).toEqual(['Wait']);
  } finally {await driver.close();}
});
test('UX2 contract CASE only belongs to SWITCH',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:'添加步骤'}).first().click();
    await expect(page.getByRole('button',{name:/添加 CASE 分支/})).toHaveCount(0);
    await page.getByRole('button',{name:/SWITCH 分支/}).click();
    await page.locator('.tree-row.slot').filter({hasText:'CASE'}).getByRole('button',{name:'添加步骤'}).click();
    await page.getByRole('button',{name:/添加 CASE 分支/}).click();
    await expect(page.getByRole('row',{name:/添加 CASE 分支 Case/})).toBeVisible();
  } finally {await driver.close();}
});
