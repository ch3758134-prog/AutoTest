import {build} from "vite";
import {mkdir,writeFile} from "node:fs/promises";
import path from "node:path";

const web=process.argv.includes("--web");
const dir=path.resolve("dist",web?"web":"portable");
await mkdir(dir,{recursive:true});
for(const [app,name] of [["engineering","工程调试"],["production","生产检测"]]){
 const result=await build({
  root:path.resolve("apps",app),
  define:{"import.meta.env.VITE_WEB_EXCHANGE":JSON.stringify(web?"1":"0")},
  build:{write:false,modulePreload:false,cssCodeSplit:false,assetsInlineLimit:()=>true,
   rolldownOptions:{output:{codeSplitting:false}}}
 });
 const outputs=[result].flat().flatMap(x=>x.output);
 const scripts=outputs.filter(x=>x.type==="chunk");
 const css=outputs.filter(x=>x.fileName.endsWith(".css"));
 const page=outputs.find(x=>x.fileName==="index.html");
 if(scripts.length!==1||css.length!==1||!page||outputs.length!==3||scripts[0].imports.length||scripts[0].dynamicImports.length)
  throw Error("Cannot produce a self-contained "+app+" from "+outputs.map(o=>o.fileName).join(", "));
 const html=String(page.source)
  .replace(/<script [^>]*src="[^"]+"[^>]*><\/script>/,()=>'<script type="module">'+scripts[0].code.replace(/<\/script/gi,"<\\/script")+"</script>")
  .replace(/<link [^>]*href="[^"]+\.css"[^>]*>/,()=>"<style>"+String(css[0].source).replace(/<\/style/gi,"<\\/style")+"</style>");
 if(!html.includes('<script type="module">')||!html.includes("<style>"))throw Error("Unexpected HTML for "+app);
 const target=web?path.join(dir,app==="engineering"?"":"production","index.html"):path.join(dir,name+".html");
 await mkdir(path.dirname(target),{recursive:true});
 await writeFile(target,html);
 console.log(target);
}
