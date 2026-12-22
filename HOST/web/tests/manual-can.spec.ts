import { test, expect } from '@playwright/test';
import { attach } from './driver';

test('manual CAN drafts use pinned DBC encoding and persist without transmission',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:'导入 DBC'}).click();
    await page.getByRole('button',{name:'确认'}).click();
    await expect(page.getByRole('button',{name:/fixture · DBC/})).toBeVisible();
    await page.getByRole('button',{name:'手动台架'}).click();
    await page.getByRole('button',{name:'新增 CAN 报文'}).click();
    await page.getByRole('button',{name:'查询 DBC 报文'}).click();
    await page.getByRole('button',{name:'Status · 0x123'}).click();
    await page.getByRole('button',{name:'读取信号预览'}).click();
    await expect(page.getByText('Speed · 0 km/h')).toBeVisible();
    await page.getByLabel('物理值').fill('42');
    await page.getByLabel('报文名称').click();
    await expect(page.getByLabel('DATA (HEX)')).toHaveValue('2A 00 00 00 00 00 00 00');
    await page.getByLabel('周期',{exact:true}).check();
    await page.getByLabel('周期 (ms)').fill('250');
    await page.getByRole('button',{name:'保存发送表'}).click();
    await expect(page.getByRole('status')).toContainText('已保存并回读');
    const disk=await driver.send({control:'inspect-can'}) as {Rows:{DataHex:string;PeriodText:string;Dbc:unknown}[]};
    expect(disk.Rows[0]).toMatchObject({DataHex:'2A 00 00 00 00 00 00 00',PeriodText:'250',Dbc:{MessageId:291}});
    expect(await page.getByRole('button',{name:'发送已勾选'}).isDisabled()).toBe(true);
  } finally {await driver.close();}
});
