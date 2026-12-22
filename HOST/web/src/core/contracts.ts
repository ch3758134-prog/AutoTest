import { z } from 'zod';
export const asset = z.object({assetId:z.string().uuid(),name:z.string(),revision:z.number().int().positive()});
export const project = z.object({projectId:z.string().uuid(),name:z.string(),assets:z.array(asset)});
export type Project = z.infer<typeof project>;
export type Step = { id:string; type:string; name:string; properties:Record<string,string>; slots:Record<string,Step[]> };
export const step: z.ZodType<Step> = z.lazy(() => z.object({id:z.string().uuid(),type:z.string(),name:z.string(),
  properties:z.record(z.string(),z.string()),slots:z.record(z.string(),z.array(step))}));
export const document = z.object({documentId:z.string().uuid(),name:z.string(),revision:z.string(),dirty:z.boolean(),
  canUndo:z.boolean(),canRedo:z.boolean(),phases:z.object({prepare:z.array(step),test:z.array(step),cleanup:z.array(step)})});
export type TestDocument = z.infer<typeof document>;
export type Scope = {projectId:string;assetId:string;documentId?:string};
export function flatten(nodes: Step[], depth=0): {step:Step;depth:number}[] {
  return nodes.flatMap(s => [{step:s,depth}, ...Object.values(s.slots).flatMap(v => flatten(v,depth+1))]);
}
