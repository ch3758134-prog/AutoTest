import { test, expect } from '@playwright/test';
import { attach } from '../tests/driver';

type Measurements = { selection: number[]; preview: number[]; longTasks: number[] };
declare global { interface Window { autoTestMeasurements: Measurements; } }
const p95 = (values:number[]) => [...values].sort((a,b)=>a-b)[Math.ceil(values.length*.95)-1]??null;

test('V4 offline DOM selection and waveform preview measurements',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await driver.send({control:'seed-large-test'});
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    await expect(page.locator('[data-step-id]').first()).toBeVisible();
    await page.evaluate(()=>{
      const stats:Measurements={selection:[],preview:[],longTasks:[]};
      window.autoTestMeasurements=stats;
      document.addEventListener('click',event=>{
        const row=(event.target as Element).closest('[data-step-id]');
        if(!row)return;
        const start=performance.now();
        function committed() {
          if(row?.getAttribute('aria-selected')!=='true'){requestAnimationFrame(committed);return;}
          requestAnimationFrame(()=>stats.selection.push(performance.now()-start));
        }
        requestAnimationFrame(committed);
      },true);
      document.addEventListener('pointermove',event=>{
        if(!event.buttons||!(event.target as Element).closest('[role=slider]'))return;
        const start=performance.now();
        requestAnimationFrame(()=>stats.preview.push(performance.now()-start));
      },true);
      if(PerformanceObserver.supportedEntryTypes.includes('longtask')) {
        new PerformanceObserver(list=>stats.longTasks.push(...list.getEntries().map(e=>e.duration)))
          .observe({type:'longtask',buffered:true});
      }
    });
    const rows=page.locator('[data-step-id]');
    for(let i=0;i<35;i++) {
      const before=await page.evaluate(()=>window.autoTestMeasurements.selection.length);
      const row=rows.nth(i%2);
      await row.click();
      await expect(row).toHaveAttribute('aria-selected','true');
      await page.waitForFunction(n=>window.autoTestMeasurements.selection.length>n,before);
    }
    const domRows=await rows.count();
    await page.getByRole('button',{name:'导入 DBC'}).click();
    await page.getByRole('button',{name:'确认'}).click();
    await driver.send({control:'seed-wave'});
    await page.getByRole('button',{name:'导入波形证据'}).click();
    await page.getByRole('button',{name:'确认'}).click();
    await page.getByRole('button',{name:/fixture.wave · 波形证据/}).click();
    const handle=page.getByRole('slider',{name:'拖动 A 时间'});
    await expect(handle).toBeVisible();
    const box=await page.getByRole('group',{name:'波形区间'}).boundingBox();
    if(!box)throw new Error('Wave chart missing');
    const x=Number(await handle.getAttribute('x'))+4;
    await page.mouse.move(box.x+box.width*x/800,box.y+box.height/2);
    const trafficBefore={...driver.traffic};
    await page.mouse.down();
    for(let i=1;i<=35;i++)
      await page.mouse.move(box.x+box.width*(x+i*5)/800,box.y+box.height/2);
    const trafficDuring={...driver.traffic};
    await page.mouse.up();
    await expect(page.getByLabel('A 时间 (s)')).not.toHaveValue('0.1');
    const stats=await page.evaluate(()=>window.autoTestMeasurements);
    const selection=stats.selection.slice(5),preview=stats.preview.slice(5);
    expect(selection.length).toBe(30);
    expect(preview.length).toBeGreaterThanOrEqual(30);
    expect(trafficDuring.requests).toBe(trafficBefore.requests);
    console.log('PERF '+JSON.stringify({selectionSamples:selection.length,selectionP95Ms:p95(selection),
      selectionBudgetMs:100,previewSamples:preview.length,previewP95Ms:p95(preview),previewBudgetMs:33,
      domRows,longTasks:stats.longTasks.length,maxLongTaskMs:Math.max(0,...stats.longTasks),
      dragRequests:trafficDuring.requests-trafficBefore.requests,traffic:driver.traffic}));
  } finally {await driver.close();}
});

test('V4 monitor subscribe and release cycles',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    const hello=await driver.send({message:{v:1,kind:'request',requestId:'hello',name:'ui.hello',
      payload:{buildId:driver.buildId,entry:'desktop'}}}) as {result:{sessionId:string}};
    const call=async(name:string,payload:unknown)=>await driver.send({message:{v:1,kind:'request',
      requestId:crypto.randomUUID(),sessionId:hello.result.sessionId,name,payload}}) as
      {ok:boolean;result:{streamId:string}};
    const streams=new Set<string>(),times:number[]=[];
    for(let i=0;i<35;i++) {
      const start=performance.now();
      const sub=await call('view.subscribe',{topic:'can'});
      expect(sub.ok).toBe(true);expect(streams.has(sub.result.streamId)).toBe(false);
      streams.add(sub.result.streamId);
      expect((await call('view.unsubscribe',{streamId:sub.result.streamId})).ok).toBe(true);
      times.push(performance.now()-start);
    }
    console.log('PERF '+JSON.stringify({cycles:streams.size,roundTripP95Ms:p95(times.slice(5)),
      acknowledgedReleases:streams.size,traffic:driver.traffic}));
  } finally {await driver.close();}
});
