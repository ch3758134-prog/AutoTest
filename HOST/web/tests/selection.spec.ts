import { test, expect } from '@playwright/test';
import { attach } from './driver';

test('sibling selection, atomic copy, move, delete and undo persist through C#',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    const row=(n:number)=>page.getByRole('row',{name:`等待 ${n} Wait`,exact:true});
    await row(2).click();
    await row(4).click({modifiers:['Shift']});
    for(const n of [2,3,4]) await expect(row(n)).toHaveAttribute('aria-selected','true');
    await row(3).click({button:'right'});
    await page.getByRole('menuitem',{name:'复制步骤'}).click();
    await expect(row(2)).toHaveCount(2);
    await page.getByRole('button',{name:'撤销'}).click();
    await expect(row(2)).toHaveCount(1);
    await row(2).click();
    await row(4).click({modifiers:['Control']});
    await row(4).click({button:'right'});
    await page.getByRole('menuitem',{name:'下移'}).click();
    await expect(row(4)).toHaveAttribute('aria-selected','true');
    await row(4).click({button:'right'});
    await page.getByRole('menuitem',{name:'删除'}).click();
    await expect(row(2)).toHaveCount(0);
    await expect(row(4)).toHaveCount(0);
    await page.getByRole('button',{name:'撤销'}).click();
    await expect(row(2)).toHaveCount(1);
    await page.getByRole('button',{name:'保存',exact:true}).click();
    const disk=await driver.send({control:'inspect'}) as {docs:{waits:{milliseconds:string}[]}[]};
    expect(disk.docs[0]?.waits.map(w=>w.milliseconds)).toEqual(['3000','3002','3001','3004','3003','3005','3006','3007','3008']);
  } finally {await driver.close();}
});

test('editor session copies steps across cases without system clipboard',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    const first=page.getByRole('row',{name:'等待 2 Wait',exact:true});
    await first.click();
    await page.getByRole('row',{name:'等待 3 Wait',exact:true}).click({modifiers:['Shift']});
    await page.keyboard.press('Control+c');
    await expect(page.getByRole('button',{name:'粘贴步骤',exact:true})).toBeEnabled();
    await page.getByRole('button',{name:'静态驻车',exact:true}).click();
    await page.getByRole('button',{name:'粘贴步骤',exact:true}).click();
    await expect(page.getByRole('row',{name:'等待 2 Wait',exact:true})).toBeVisible();
    await page.getByRole('button',{name:'保存',exact:true}).click();
    const disk=await driver.send({control:'inspect'}) as {docs:{name:string;waits:{id:string;milliseconds:string}[]}[]};
    const source=disk.docs.find(d=>d.name==='准备')!,target=disk.docs.find(d=>d.name==='静态驻车')!;
    expect(target.waits.map(w=>w.milliseconds)).toEqual(['3001','3002']);
    expect(target.waits.every(w=>!source.waits.some(s=>s.id===w.id))).toBe(true);
    await page.getByRole('button',{name:'撤销'}).click();
    await expect(page.getByRole('row',{name:'等待 2 Wait',exact:true})).toHaveCount(0);
  } finally {await driver.close();}
});

test('dragging a selected block shows the target and moves it in one undo entry',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    const row=(n:number)=>page.getByRole('row',{name:`等待 ${n} Wait`,exact:true});
    await row(2).click();
    await row(3).click({modifiers:['Shift']});
    const box=await row(6).boundingBox();
    expect(box).not.toBeNull();
    await row(2).dragTo(row(6),{targetPosition:{x:30,y:box!.height-3}});
    await expect.poll(()=>page.getByRole('row',{name:/等待 \d Wait/}).allTextContents())
      .toEqual(expect.arrayContaining([expect.stringContaining('等待 2')]));
    const order=async()=>await page.getByRole('row',{name:/等待 \d Wait/}).evaluateAll(
      rows=>rows.map(r=>r.getAttribute('aria-label')));
    await expect.poll(order).toEqual([1,4,5,6,2,3,7,8,9].map(n=>`等待 ${n} Wait`));
    await page.getByRole('button',{name:'撤销'}).click();
    await expect.poll(order).toEqual([1,2,3,4,5,6,7,8,9].map(n=>`等待 ${n} Wait`));
  } finally {await driver.close();}
});
