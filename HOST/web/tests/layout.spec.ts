import { test, expect } from '@playwright/test';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { attach } from './driver';

const checks=JSON.parse(readFileSync(resolve(import.meta.dirname,'../../../docs/r1/product-design/UI_CHECKS.json'),'utf8')) as {
  layoutCases:{width:number;height:number;deviceScaleFactor:number;nav:number;editor:number;can:number}[]
};
for(const c of checks.layoutCases) {
  test('UX2 layout '+c.width+' at '+c.deviceScaleFactor,async({browser})=>{
    const context=await browser.newContext({viewport:{width:c.width,height:c.height},
      deviceScaleFactor:c.deviceScaleFactor,locale:'zh-CN',timezoneId:'Asia/Shanghai',serviceWorkers:'block'});
    const page=await context.newPage();
    const driver=await attach(context,page);
    try {
      await page.goto('https://autotest.example/desktop.html');
      await expect(page.getByText('已连接宿主')).toBeVisible();
      const width=async(selector:string)=>await page.locator(selector).count() ?
        Math.round((await page.locator(selector).boundingBox())?.width??0) : 0;
      await expect.poll(()=>width('aside.navigation')).toBe(c.nav);
      await expect.poll(()=>width('.editor')).toBe(c.editor);
      await expect.poll(()=>width('aside.monitor')).toBe(c.can);
      const overflow=await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth);
      expect(overflow).toBe(false);
    } finally {await driver.close();await context.close();}
  });
}
test('UX2 layout restores user width after narrow viewport and respects explicit hide',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await expect(page.locator('aside.monitor')).toBeVisible();
    const divider=page.getByRole('separator',{name:'调整 CAN 监视宽度'});
    const box=await divider.boundingBox();if(!box)throw new Error('Divider missing');
    await page.mouse.move(box.x+3,box.y+30);await page.mouse.down();
    await page.mouse.move(box.x-37,box.y+30,{steps:5});await page.mouse.up();
    const width=async()=>Math.round((await page.locator('aside.monitor').boundingBox())?.width??0);
    await expect.poll(width).toBe(373);
    await page.setViewportSize({width:835,height:600});
    await expect(page.locator('aside.monitor')).toHaveCount(0);
    await page.setViewportSize({width:1280,height:720});
    await expect.poll(width).toBe(373);
    await page.getByRole('button',{name:'CAN 监视'}).click();
    await page.setViewportSize({width:1920,height:1080});
    await expect(page.locator('aside.monitor')).toHaveCount(0);
    await page.getByRole('button',{name:'CAN 监视'}).click();
    await expect.poll(width).toBe(373);
  } finally {await driver.close();}
});
