import {defineConfig} from "@playwright/test";
import defaults from "./playwright.config";
export default defineConfig({
 testDir:"./tests/web",workers:1,expect:{timeout:40000},timeout:480000,
 reporter:[["list"],["json",{outputFile:"test-results/web.json"}]],
 outputDir:"test-results/web",
 use:{...defaults.use,viewport:{width:1366,height:768},actionTimeout:55000,launchOptions:{...defaults.use?.launchOptions,timeout:90000},screenshot:"on"}
});
