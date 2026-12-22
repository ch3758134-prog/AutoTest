import { describe, it, expect } from 'vitest';
import { document, flatten } from './contracts';
describe('document projections',()=>{
  it('rejects incomplete document state',()=>expect(document.safeParse({name:'A'}).success).toBe(false));
  it('preserves nested step identity and order',()=>{
    const child={id:'b',type:'Wait',name:'wait',properties:{milliseconds:'300'},slots:{}};
    const parent={id:'a',type:'Loop',name:'loop',properties:{},slots:{body:[child]}};
    expect(flatten([parent]).map(r=>[r.step.id,r.depth])).toEqual([['a',0],['b',1]]);
  });
});
