import { defineConfig } from 'vitest/config';
import react from '@vitejs/plugin-react';
import { resolve, relative } from 'node:path';
import { readdirSync, readFileSync } from 'node:fs';
import { createHash } from 'node:crypto';
import { spawnSync } from 'node:child_process';
const root=import.meta.dirname;
const revision=spawnSync('git',['rev-parse','HEAD'],{cwd:root,encoding:'utf8',windowsHide:true});
const sourceRevision=revision.status===0 ? revision.stdout.trim() : 'source-archive';
function walk(dir:string):string[] {
  return readdirSync(dir,{withFileTypes:true}).sort((a,b)=>a.name.localeCompare(b.name,'en')).flatMap(e=>
    e.isDirectory()?walk(resolve(dir,e.name)):[resolve(dir,e.name)]);
}
const hash=createHash('sha256');
hash.update(sourceRevision);hash.update('\\0');
for(const file of [...walk(resolve(root,'src')), ...['desktop.html','production.html','package.json','package-lock.json','tsconfig.json','vite.config.ts'].map(n=>resolve(root,n))]) {
  hash.update(relative(root,file).replaceAll('\\','/'));hash.update('\0');hash.update(readFileSync(file));hash.update('\0');
}
const buildId=hash.digest('hex');
export default defineConfig({
  base:'./', plugins:[react(),{name:'build-identity',generateBundle(){this.emitFile({type:'asset',fileName:'build-info.json',source:JSON.stringify({buildId,sourceRevision,protocolVersion:1})});}}],
  define:{__BUILD_ID__:JSON.stringify(buildId)},
  build:{rollupOptions:{input:{desktop:resolve(root,'desktop.html'),production:resolve(root,'production.html')}}},
  test:{include:['src/**/*.test.ts']}
});
