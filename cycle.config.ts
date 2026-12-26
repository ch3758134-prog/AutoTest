import {defineConfig} from "@playwright/test";
import path from "node:path";
import base from "./playwright.config";
const output=process.env.AUTOTEST_CYCLE_DIR;
if(!output)throw new Error("Run npm run ui:cycle instead");
const selected=process.env.AUTOTEST_APPS?.split(",")??[];
const servers=["engineering","production","module-lab"].map((app,i)=>({
 app,command:"node ../../node_modules/vite/bin/vite.js preview",
 cwd:path.resolve("apps",app),url:"http://127.0.0.1:"+(4301+i)+"/",
 reuseExistingServer:false,timeout:120000
})).filter(({app})=>selected.includes(app)).map(({app,...server})=>server);
export default defineConfig({...base,projects:undefined,webServer:servers,
 timeout:240000,expect:{timeout:30000},outputDir:path.join(output,"browser"),
 reporter:[["list"],["json",{outputFile:path.join(output,"results.json")}]],
 use:{...base.use,screenshot:"on",trace:"retain-on-failure",launchOptions:{
  ...base.use?.launchOptions,timeout:120000
 }}
});
