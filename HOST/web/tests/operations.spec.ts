import { test, expect } from '@playwright/test';
import { attach } from './driver';

test('operation lookup retains the original result and checks its scope',async({context,page})=>{
  const driver=await attach(context,page);
  try {
    const hello=await driver.send({message:{v:1,kind:'request',requestId:'hello',name:'ui.hello',
      payload:{buildId:driver.buildId,entry:'desktop'}}}) as {result:{sessionId:string}};
    const call=async(name:string,payload?:unknown,scope?:unknown,operationId?:string)=>{
      return await driver.send({message:{v:1,kind:'request',requestId:crypto.randomUUID(),
        sessionId:hello.result.sessionId,name,payload,scope,operationId}}) as
        {ok:boolean;result:{projectId?:string;status?:string;result?:unknown};error?:{code:string}};
    };
    const project=await call('workspace.choose');
    const scope={projectId:project.result.projectId};
    const created=await call('workspace.createTest',{name:'幂等验证'},scope,'create-1');
    expect(created.ok).toBe(true);
    const found=await call('operation.get',{operationId:'create-1'},scope);
    expect(found.result.status).toBe('completed');
    expect(found.result.result).toEqual(created.result);
    const wrong=await call('operation.get',{operationId:'create-1'},{projectId:'wrong'});
    expect(wrong.error?.code).toBe('NOT_ALLOWED');
    expect((await call('operation.get',{operationId:'missing'},scope)).result.status).toBe('unknown');
    const replay=await call('workspace.createTest',{name:'幂等验证'},scope,'create-1');
    expect(replay.result).toEqual(created.result);
    const conflict=await call('workspace.createTest',{name:'另一用例'},scope,'create-1');
    expect(conflict.error?.code).toBe('STALE_REVISION');
  } finally {await driver.close();}
});
