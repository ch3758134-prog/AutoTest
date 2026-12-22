import { test, expect } from '@playwright/test';
import { attach } from './driver';

test('renderer replacement restores a confirmed step draft without applying it',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    const row=page.getByRole('row',{name:/等待 1 Wait/});
    await row.dblclick();
    await page.getByRole('spinbutton',{name:'等待时间（ms）'}).fill('4321');
    await expect(page.getByText('临时草稿已保留，尚未应用。')).toBeVisible();
    await driver.send({control:'replace-page'});
    await page.reload();
    await expect(page.getByRole('row',{name:/等待 1 Wait/})).toBeVisible();
    await page.getByRole('row',{name:/等待 1 Wait/}).dblclick();
    await expect(page.getByRole('spinbutton',{name:'等待时间（ms）'})).toHaveValue('4321');
    await expect(page.getByText('已恢复临时草稿，请核对输入。')).toBeVisible();
    await page.getByRole('button',{name:'取消'}).click();
    await page.getByRole('row',{name:/等待 1 Wait/}).dblclick();
    await expect(page.getByRole('spinbutton',{name:'等待时间（ms）'})).toHaveValue('3000');
  } finally {await driver.close();}
});

test('renderer replacement restores UDS presentation input without saving',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'UDS 序列'}).click();
    await page.getByRole('button',{name:'打开 UDS 序列'}).click();
    await page.getByLabel('配置名称').fill('尚未保存的名称');
    await expect(page.getByText('临时草稿已保留，尚未保存。')).toBeVisible();
    await driver.send({control:'replace-page'});
    await page.reload();
    await page.getByRole('button',{name:'UDS 序列'}).click();
    await expect(page.getByLabel('配置名称')).toHaveValue('尚未保存的名称');
    const disk=await driver.send({control:'inspect-uds'}) as {Profile:{Name:string}};
    expect(disk.Profile.Name).toBe('离线诊断');
    await page.getByRole('button',{name:'放弃修改'}).click();
    await page.getByRole('button',{name:'确认放弃'}).click();
    await expect(page.getByLabel('配置名称')).toHaveValue('离线诊断');
  } finally {await driver.close();}
});

test('renderer replacement restores a flash form against its original token',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:'烧录配置'}).click();
    await page.getByLabel('ECU 型号').fill('HYDEPB');
    await page.getByRole('button',{name:'创建烧录配置草稿'}).click();
    await page.getByLabel('APP 请求 CAN ID').fill('0x747');
    await expect(page.getByText('临时草稿已保留，尚未保存。')).toBeVisible();
    await driver.send({control:'replace-page'});
    await page.reload();
    await page.getByRole('button',{name:'烧录配置'}).click();
    await expect(page.getByLabel('APP 请求 CAN ID')).toHaveValue('0x747');
    await page.getByRole('button',{name:'放弃修改'}).click();
    await page.getByRole('button',{name:'确认放弃'}).click();
    await expect(page.getByRole('button',{name:'创建烧录配置草稿'})).toBeVisible();
    await expect(page.getByLabel('APP 请求 CAN ID')).toHaveCount(0);
  } finally {await driver.close();}
});

test('renderer replacement restores a DBC dialog without changing the resource',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:'导入 DBC'}).click();
    await page.getByRole('button',{name:'确认'}).click();
    await page.getByRole('button',{name:/fixture · DBC/}).click();
    await page.getByRole('row',{name:/Speed/}).getByRole('button',{name:'编辑'}).click();
    await page.getByLabel('中文别名').fill('待确认车速');
    await expect(page.getByText('临时草稿已保留，尚未保存。')).toBeVisible();
    await driver.send({control:'replace-page'});
    await page.reload();
    await page.getByRole('button',{name:/fixture · DBC/}).click();
    await expect(page.getByLabel('中文别名')).toHaveValue('待确认车速');
    await page.getByRole('button',{name:'取消'}).click();
    await expect(page.getByRole('dialog',{name:'编辑 DBC'})).toHaveCount(0);
    await expect(page.getByText('已保存',{exact:true})).toBeVisible();
  } finally {await driver.close();}
});
