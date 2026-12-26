import { test, expect } from "@playwright/test";
import { mkdir } from "node:fs/promises";
import path from "node:path";

const visualDirectory=process.env.AUTOTEST_VISUAL_DIR??path.resolve("test-results/visual");
const sizes=[[1366,768],[1920,1080],[2560,1440]] as const;

test("two applications fill supported desktop viewports without horizontal page overflow",async({page})=>{
  await mkdir(visualDirectory,{recursive:true});
  for(const [name,url] of [["engineering","http://127.0.0.1:4301"],["production","http://127.0.0.1:4302"]] as const){
    await page.goto(url,{waitUntil:"networkidle"});
    for(const [width,height] of sizes){
      await page.setViewportSize({width,height});
      await expect(page.locator("#root")).toHaveJSProperty("clientWidth",width);
      const dimensions=await page.evaluate(()=>({viewport:innerWidth,document:document.documentElement.scrollWidth,app:document.querySelector(".ant-app")?.getBoundingClientRect().height,content:document.querySelector(".app-content")?.getBoundingClientRect().height}));
      expect(dimensions.document,`${name} horizontal overflow at ${width}x${height}`).toBeLessThanOrEqual(width);
      expect(dimensions.app,`${name} shell did not fill viewport at ${width}x${height}`).toBe(height);
      expect(dimensions.content,`${name} content was not laid out at ${width}x${height}`).toBeGreaterThan(height-100);
      await page.screenshot({path:path.join(visualDirectory,`${name}-${width}x${height}.png`)});
    }
    if(name==="engineering"){
      await page.setViewportSize({width:1366,height:768});
      await page.getByRole("button",{name:"新建工程"}).click();
      const dialog=page.getByRole("dialog");
      await dialog.getByPlaceholder("工程名称").fill("视觉复核");
      await dialog.locator(".ant-modal-footer button").last().click();
      await page.getByRole("button",{name:"测试编排"}).click();
      await page.getByPlaceholder("用例名称",{exact:true}).fill("布局检查");
      await page.getByRole("button",{name:"新增用例"}).click();
      await page.getByRole("button",{name:"插入步骤"}).click();
      await expect(page.getByRole("treeitem")).toHaveCount(1);
      await page.screenshot({path:path.join(visualDirectory,"engineering-test-editor-1366x768.png")});
    }
  }
});
