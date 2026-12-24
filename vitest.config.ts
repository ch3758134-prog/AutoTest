import { defineConfig } from "vitest/config";
export default defineConfig({test:{environment:"jsdom",setupFiles:["./tests/setup.ts"],include:["packages/**/*.test.ts","packages/**/*.test.tsx","apps/**/*.test.ts","apps/**/*.test.tsx","tests/**/*.test.ts","tests/**/*.test.tsx"],restoreMocks:true,clearMocks:true,sequence:{concurrent:false}}});
