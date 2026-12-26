import { defineConfig } from "@playwright/test";
import { existsSync } from "node:fs";

const systemChrome = process.platform === "win32"
  ? "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe"
  : undefined;
const chromiumExecutable = process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE
  ?? (systemChrome && existsSync(systemChrome) ? systemChrome : undefined);

export default defineConfig({
 testDir:"./tests/e2e",workers:1,timeout:60_000,expect:{timeout:10_000},reporter:[["list"],["json",{outputFile:"test-results/e2e.json"}]],
 use:{headless:true,viewport:{width:1366,height:768},screenshot:"off",video:"off",trace:"off",launchOptions:chromiumExecutable?{executablePath:chromiumExecutable}:{}},
 projects:[{name:"journey",testMatch:/journey\.spec\.ts/},{name:"engineering",testMatch:/engineering\.spec\.ts/},{name:"production",testMatch:/production\.spec\.ts/},{name:"module-lab",testMatch:/module-lab\.spec\.ts/},{name:"visual",testMatch:/visual\.spec\.ts/}],
 webServer:[
  {command:"npm run dev --workspace @autotest/engineering",url:"http://127.0.0.1:4301/",reuseExistingServer:false,timeout:30_000},
  {command:"npm run dev --workspace @autotest/production",url:"http://127.0.0.1:4302/",reuseExistingServer:false,timeout:30_000},
  {command:"npm run dev --workspace @autotest/module-lab",url:"http://127.0.0.1:4303/",reuseExistingServer:false,timeout:30_000}
 ]
});
