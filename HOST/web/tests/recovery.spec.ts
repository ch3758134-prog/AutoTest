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
