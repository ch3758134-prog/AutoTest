import { readdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, relative } from 'node:path';
import { createHash } from 'node:crypto';
const root=resolve(import.meta.dirname,'../dist');
async function walk(dir) {
  const entries=await readdir(dir,{withFileTypes:true});
  return (await Promise.all(entries.map(e=>e.isDirectory()?walk(resolve(dir,e.name)):[resolve(dir,e.name)]))).flat();
}
const info=JSON.parse(await readFile(resolve(root,'build-info.json'),'utf8'));
const files={};
for(const file of (await walk(root)).sort()) {
  const name=relative(root,file).replaceAll('\\','/');
  if(name==='manifest.json') continue;
  files[name]=createHash('sha256').update(await readFile(file)).digest('hex');
}
if(!files['desktop.html']||!files['production.html']) throw new Error('Missing entry');
await writeFile(resolve(root,'manifest.json'),JSON.stringify({...info,entries:['desktop.html','production.html'],files},null,2));
