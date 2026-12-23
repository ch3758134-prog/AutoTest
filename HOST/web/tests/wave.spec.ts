import { test, expect } from '@playwright/test';
import { attach } from './driver';

test('multi-channel standard uses verified common time and preserves channel identity',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await driver.send({control:'prepare-wave-group'});
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:'导入 DBC'}).click();
    await page.getByRole('button',{name:'确认'}).click();
    await expect(page.getByRole('button',{name:/fixture · DBC/})).toBeVisible();
    await driver.send({control:'seed-wave-group'});
    await page.getByRole('button',{name:'导入波形证据'}).click();
    await page.getByRole('button',{name:'确认'}).click();
    await driver.send({control:'select-second-wave'});
    await page.getByRole('button',{name:'导入波形证据'}).click();
    await page.getByRole('button',{name:'确认'}).click();
    await driver.send({control:'select-third-wave'});
    await page.getByRole('button',{name:'导入波形证据'}).click();
    await page.getByRole('button',{name:'确认'}).click();
    await page.getByRole('button',{name:/fixture.wave · 波形证据/}).click();
    await page.getByRole('checkbox',{name:'fixture2.wave'}).check();
    await page.getByLabel('标准名称').fill('双通道标准');
    await page.getByRole('checkbox',{name:'fixture3.wave'}).check();
    await page.getByRole('button',{name:'保存标准波形'}).click();
    await expect(page.getByRole('alert')).toContainText('没有共同观测区间');
    await page.getByRole('checkbox',{name:'fixture3.wave'}).uncheck();
    await page.getByRole('button',{name:'保存标准波形'}).click();
    await expect(page.getByRole('status')).toContainText('标准已保存');
    await page.getByRole('button',{name:'标准波形',exact:true}).click();
    await page.getByRole('button',{name:'双通道标准 · 2 路'}).click();
    await expect(page.getByRole('img',{name:'Speed 标准曲线'})).toBeVisible();
    await expect(page.getByRole('img',{name:'Torque 标准曲线'})).toBeVisible();
  } finally {await driver.close();}
});

test('wave A/B drag previews locally and reads the committed interval on release',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:'导入 DBC'}).click();
    await page.getByRole('button',{name:'确认'}).click();
    await expect(page.getByRole('button',{name:/fixture · DBC/})).toBeVisible();
    await driver.send({control:'seed-wave'});
    await page.getByRole('button',{name:'导入波形证据'}).click();
    await page.getByRole('button',{name:'确认'}).click();
    await page.getByRole('button',{name:/fixture.wave · 波形证据/}).click();
    const a=page.getByRole('slider',{name:'拖动 A 时间'});
    await expect(a).toBeVisible();
    const initial=await page.getByLabel('A 时间 (s)').inputValue();
    const box=await page.getByRole('group',{name:'波形区间'}).boundingBox();
    if(!box)throw new Error('Wave chart missing');
    const x=Number(await a.getAttribute('x'))+4;
    await page.mouse.move(box.x+box.width*x/800,box.y+box.height/2);
    await page.mouse.down();
    await page.mouse.move(box.x+box.width*0.35,box.y+box.height/2,{steps:8});
    await expect(page.getByLabel('A 时间 (s)')).toHaveValue(initial);
    await page.mouse.up();
    await expect(page.getByLabel('A 时间 (s)')).not.toHaveValue(initial);
    await page.getByRole('button',{name:'恢复全段'}).click();
    await expect(page.getByLabel('A 时间 (s)')).toHaveValue(initial);
    await page.getByRole('slider',{name:'拖动 B 时间'}).focus();
    await page.keyboard.press('ArrowLeft');
    await expect(page.getByLabel('B 时间 (s)')).toHaveValue(/.+/);
  } finally {await driver.close();}
});

test('import replay evidence and promote a verified original interval', async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:'导入 DBC'}).click();
    await page.getByRole('button',{name:'确认'}).click();
    await expect(page.getByRole('button',{name:/fixture · DBC/})).toBeVisible();
    await driver.send({control:'seed-wave'});
    await page.getByRole('button',{name:'导入波形证据'}).click();
    await page.getByRole('button',{name:'确认'}).click();
    await page.getByRole('button',{name:/fixture.wave · 波形证据/}).click();
    await expect(page.getByRole('img',{name:'波形曲线'})).toBeVisible();
    await expect(page.getByText(/Speed · 0x123 · km\/h · Replay/)).toBeVisible();
    await page.getByLabel('A 时间 (s)').fill('0.2');
    await page.getByLabel('B 时间 (s)').fill('0.6');
    await page.getByRole('button',{name:'查看区间'}).click();
    await page.getByLabel('标准名称').fill('回放标准');
    await page.getByRole('button',{name:'保存标准波形'}).click();
    await expect(page.getByRole('status')).toContainText('标准已保存');
    await page.getByRole('button',{name:'标准波形',exact:true}).click();
    await page.getByRole('button',{name:'回放标准 · 1 路'}).click();
    await expect(page.getByRole('img',{name:'Speed 标准曲线'})).toBeVisible();
    await page.getByRole('button',{name:/fixture.wave · 波形证据/}).click();
    await page.getByRole('combobox',{name:'标准',exact:true}).selectOption({label:'回放标准'});
    await page.getByLabel('绝对容差').fill('0');
    await page.getByLabel('相对容差').fill('0');
    await page.getByLabel('比较最大有效采样间隔 (s)').fill('0.2');
    await page.getByRole('button',{name:'比较预览'}).click();
    await expect(page.getByRole('status')).toContainText('回放标准');
    const disk=await driver.send({control:'inspect'}) as {standards:{name:string;channels:number}[]};
    expect(disk.standards).toEqual([{name:'回放标准',channels:1}]);
    await driver.send({control:'reopen'});
  } finally {await driver.close();}
});


test('named wave views persist logical channels and require explicit source mapping',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await driver.send({control:'prepare-wave-group'});
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:'导入 DBC'}).click();
    await page.getByRole('button',{name:'确认'}).click();
    await expect(page.getByRole('button',{name:/fixture · DBC/})).toBeVisible();
    await driver.send({control:'seed-wave-group'});
    await page.getByRole('button',{name:'导入波形证据'}).click();
    await page.getByRole('button',{name:'确认'}).click();
    await driver.send({control:'select-second-wave'});
    await page.getByRole('button',{name:'导入波形证据'}).click();
    await page.getByRole('button',{name:'确认'}).click();
    await page.getByRole('button',{name:'波形命名视图'}).click();
    await page.getByRole('button',{name:'新建视图'}).click();
    await page.getByLabel('视图名称').fill('速度与扭矩');
    await page.getByLabel('已保存波形').selectOption({label:'fixture.wave'});
    await page.getByRole('button',{name:'添加信号'}).click();
    await expect(page.getByText(/Speed · DutCan/).first()).toBeVisible();
    await page.getByLabel('已保存波形').selectOption({label:'fixture2.wave'});
    await page.getByRole('button',{name:'添加信号'}).click();
    await page.getByRole('button',{name:'显示所选数据'}).click();
    await expect(page.getByRole('img',{name:'多路波形图'})).toHaveCount(2);
    await page.getByRole('button',{name:'保存视图'}).click();
    await expect(page.getByRole('button',{name:'保存视图'})).toBeDisabled();
    await page.getByRole('button',{name:'标准波形',exact:true}).click();
    await page.getByRole('button',{name:'波形命名视图'}).click();
    await expect(page.getByLabel('视图名称')).toHaveValue('速度与扭矩');
    await expect(page.getByLabel('数据来源').first()).toHaveValue('');
    await page.getByLabel('数据来源').first().selectOption({label:'fixture2.wave'});
    await expect(page.getByRole('alert')).toContainText('物理信号身份');
    await page.getByLabel('数据来源').first().selectOption({label:'fixture.wave'});
    await page.getByRole('button',{name:'显示所选数据'}).click();
    await expect(page.getByText(/缺少对应来源/)).toBeVisible();
  } finally {await driver.close();}
});


test('capture requires explicit limits and refuses an unavailable physical source',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    await driver.send({control:'prepare-wave-group'});
    await page.goto('https://autotest.example/desktop.html');
    await page.getByRole('button',{name:'打开工程'}).click();
    await page.getByRole('button',{name:'导入 DBC'}).click();
    await page.getByRole('button',{name:'确认'}).click();
    await page.getByRole('button',{name:'波形采集',exact:true}).click();
    await expect(page.getByRole('button',{name:'开始采集'})).toBeDisabled();
    await page.getByLabel('持续时间上限 ms').fill('2000');
    await page.getByLabel('每路样本上限').fill('100');
    await page.getByRole('checkbox').first().check();
    await page.getByRole('button',{name:'开始采集'}).click();
    await expect(page.getByRole('alert')).toBeVisible();
    await expect(page.getByRole('status')).toContainText('未开始');
  } finally {await driver.close();}
});
