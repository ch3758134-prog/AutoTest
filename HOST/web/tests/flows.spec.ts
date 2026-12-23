import { test, expect } from '@playwright/test';
import { attach } from './driver';

test('definition navigation retains the unsaved caller and returns to its step', async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:'新建公共流程'}).click();
    await page.getByRole('textbox',{name:'名称'}).fill('可返回流程');
    await page.getByRole('button',{name:'确认'}).click();
    await page.getByRole('button',{name:'添加步骤'}).first().click();
    await page.getByRole('button',{name:/固定等待/}).click();
    await page.getByRole('button',{name:'保存',exact:true}).click();
    await page.getByRole('button',{name:'测试用例 01'}).click();
    await page.getByRole('button',{name:'准备',exact:true}).click();
    await page.getByRole('button',{name:'添加步骤'}).first().click();
    await page.getByRole('button',{name:/调用公共流程/}).click();
    await page.getByRole('row',{name:/调用公共流程 CallPublicFlow/}).click();
    await page.getByRole('button',{name:'选择公共流程'}).click();
    await page.getByRole('button',{name:/可返回流程 · r/}).click();
    await expect(page.getByRole('button',{name:'保存',exact:true})).toBeEnabled();
    await page.getByRole('row',{name:/调用公共流程 CallPublicFlow/}).dblclick();
    await expect(page.getByRole('heading',{name:'可返回流程'})).toBeVisible();
    await page.getByRole('button',{name:/返回调用/}).click();
    await expect(page.getByRole('button',{name:'返回调用'})).toHaveCount(0);
    await expect(page.getByRole('row',{name:/调用公共流程 CallPublicFlow/})).toHaveAttribute('aria-selected','true');
    await expect(page.getByRole('button',{name:'保存',exact:true})).toBeEnabled();
  } finally {await driver.close();}
});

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

test('typed public flow parameters persist and bind to a test call', async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:'新建公共流程'}).click();
    await page.getByRole('textbox',{name:'名称'}).fill('计算');
    await page.getByRole('button',{name:'确认'}).click();
    await expect(page.getByRole('heading',{name:'计算'})).toBeVisible();
    await page.getByRole('button',{name:'添加步骤'}).first().click();
    await page.getByRole('button',{name:/设置变量/}).click();
    await page.getByRole('row',{name:/设置变量 SetVariable/}).dblclick();
    await page.getByLabel('变量名称').fill('result');
    await page.getByLabel('变量值').fill('$input');
    await page.getByRole('button',{name:'应用属性'}).click();
    await page.getByRole('button',{name:'保存',exact:true}).click();
    await page.getByRole('button',{name:'参数定义'}).click();
    const dialog=page.getByRole('dialog',{name:'公共流程参数定义'});
    await dialog.getByRole('button',{name:'添加参数'}).click();
    await dialog.locator('.inspector-fields').nth(0).getByLabel('名称').fill('input');
    await dialog.locator('.inspector-fields').nth(0).getByLabel('类型').selectOption('number');
    await dialog.getByRole('button',{name:'添加参数'}).click();
    await dialog.locator('.inspector-fields').nth(1).getByLabel('名称').fill('result');
    await dialog.locator('.inspector-fields').nth(1).getByLabel('类型').selectOption('number');
    await dialog.locator('.inspector-fields').nth(1).getByLabel('方向').selectOption('Output');
    await dialog.getByRole('button',{name:'保存参数定义'}).click();
    await expect(dialog).toHaveCount(0);
    await page.getByRole('button',{name:'测试用例 01'}).click();
    await page.getByRole('button',{name:'准备',exact:true}).click();
    await page.getByRole('button',{name:'添加步骤'}).first().click();
    await page.getByRole('button',{name:/调用公共流程/}).click();
    await page.getByRole('row',{name:/调用公共流程 CallPublicFlow/}).click();
    await page.getByRole('button',{name:'选择公共流程'}).click();
    await page.getByRole('button',{name:/计算 · r/}).click();
    await page.getByPlaceholder('字面值或 $变量').fill('7');
    await page.getByPlaceholder('目标变量名').fill('answer');
    await page.getByRole('button',{name:'绑定参数'}).click();
    await page.getByRole('button',{name:'保存',exact:true}).click();
    const disk=await driver.send({control:'inspect'}) as {
      flows:{name:string;parameters:{name:string;type:string;direction:number}[]}[];
      docs:{phases:Record<string,{type:string;properties:Record<string,string>}[]>}[]
    };
    expect(disk.flows.find(f=>f.name==='计算')?.parameters).toMatchObject([
      {name:'input',type:'number',direction:0},{name:'result',type:'number',direction:1}]);
    const call=disk.docs.flatMap(d=>Object.values(d.phases).flat()).find(n=>n.type==='CallPublicFlow');
    expect(JSON.parse(call!.properties.flowInputs!)).toEqual({input:'7'});
    expect(JSON.parse(call!.properties.flowOutputs!)).toEqual({result:'answer'});
  } finally {await driver.close();}
});
