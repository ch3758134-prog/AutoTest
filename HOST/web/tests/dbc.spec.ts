import { test, expect } from '@playwright/test';
import { attach } from './driver';

test('edit a project DBC signal, save and reopen the verified revision', async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:'导入 DBC'}).click();
    await page.getByRole('button',{name:'确认'}).click();
    await page.getByRole('button',{name:/fixture · DBC/}).click();
    await expect(page.getByRole('heading',{name:'Status'})).toBeVisible();
    await page.getByRole('button',{name:'CAN 数据预览'}).click();
    await page.getByLabel('DATA (HEX)').fill('0A00000000000000');
    await page.getByRole('button',{name:'解析数据'}).click();
    await expect(page.getByLabel(/Speed/)).toHaveValue('10');
    await page.getByLabel(/Speed/).fill('42');
    await page.getByRole('button',{name:'编码信号'}).click();
    await expect(page.getByLabel('DATA (HEX)')).toHaveValue('2A00000000000000');
    await page.getByRole('row',{name:/Speed/}).getByRole('button',{name:'编辑'}).click();
    await page.getByLabel('系数').fill('2');
    await page.getByLabel('偏置').fill('1');
    await page.getByLabel('单位',{exact:true}).fill('m/s');
    await page.getByLabel('中文别名').fill('车速');
    await page.getByRole('button',{name:'应用'}).click();
    await page.getByRole('button',{name:'放弃修改'}).click();
    await page.getByRole('button',{name:'确认放弃'}).click();
    await expect(page.getByText('已保存',{exact:true})).toBeVisible();
    await page.getByRole('row',{name:/Speed/}).getByRole('button',{name:'编辑'}).click();
    await page.getByLabel('系数').fill('2');
    await page.getByLabel('偏置').fill('1');
    await page.getByLabel('单位',{exact:true}).fill('m/s');
    await page.getByLabel('中文别名').fill('车速');
    await page.getByRole('button',{name:'应用'}).click();
    await page.getByRole('button',{name:'保存 DBC'}).click();
    await expect(page.getByText('已保存',{exact:true})).toBeVisible();
    await page.getByRole('button',{name:'测试用例 01'}).click();
    await page.getByRole('button',{name:/fixture · DBC/}).click();
    await expect(page.getByRole('row',{name:/车速/})).toBeVisible();
    const disk=await driver.send({control:'inspect'}) as {dbcs:{revision:number;sha:string;
      messages:{signals:{name:string;factor:number;offset:number;alias:string}[]}[]}[]};
    expect(disk.dbcs[0]!.revision).toBeGreaterThan(1);
    expect(disk.dbcs[0]!.sha).toMatch(/^[a-f0-9]{64}$/i);
    expect(disk.dbcs[0]!.messages[0]!.signals[0]).toMatchObject({name:'Speed',factor:2,offset:1,alias:'车速'});
  } finally {await driver.close();}
});
