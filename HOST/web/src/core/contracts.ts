import { z } from 'zod';
export const catalogSchema = z.object({
  actions:z.array(z.object({key:z.string(),stepType:z.string(),category:z.string(),title:z.string(),
    description:z.string(),contextualOnly:z.boolean(),hiddenFromPalette:z.boolean()})),
  types:z.array(z.object({type:z.string(),slots:z.array(z.string()),parameters:z.array(z.object({
    key:z.string(),label:z.string(),kind:z.string(),defaultValue:z.string(),required:z.boolean(),
    minimum:z.number().nullable(),maximum:z.number().nullable(),choices:z.array(z.string())
  }))}))
});
export type Catalog = z.infer<typeof catalogSchema>;
export const canState = z.object({streamId:z.string().uuid(),seq:z.string().regex(/^\d+$/),
  connected:z.boolean(),fault:z.string().nullable(),offset:z.number().int().nonnegative(),
  total:z.number().int().nonnegative(),pageSize:z.number().int().positive(),
  query:z.string(),mode:z.enum(['aggregate','frames']),evicted:z.string().regex(/^\d+$/),rows:z.array(z.object({
    role:z.string(),extended:z.boolean(),id:z.string(),data:z.string(),time:z.string(),
    count:z.string(),quality:z.string(),lost:z.string(),sequence:z.string(),observedPeriodMs:z.number().nullable(),evidence:z.string()
  }))});
export type CanState = z.infer<typeof canState>;
export const asset = z.object({assetId:z.string().uuid(),name:z.string(),revision:z.number().int().positive()});
export const project = z.object({projectId:z.string().uuid(),name:z.string(),assets:z.array(asset),
  resources:z.array(asset.extend({kind:z.string()}))});
export type Project = z.infer<typeof project>;
export type Step = { id:string; type:string; name:string; properties:Record<string,string>; slots:Record<string,Step[]> };
export const step: z.ZodType<Step> = z.lazy(() => z.object({id:z.string().uuid(),type:z.string(),name:z.string(),
  properties:z.record(z.string(),z.string()),slots:z.record(z.string(),z.array(step))}));
export const flowParameter = z.object({name:z.string(),type:z.enum(['string','number','integer','boolean']),
  direction:z.enum(['Input','Output']),required:z.boolean(),defaultValue:z.string().nullable()});
export type FlowParameter = z.infer<typeof flowParameter>;
export const flowDescription = z.object({name:z.string(),revision:z.number().int(),parameters:z.array(flowParameter)});
export const document = z.object({documentId:z.string().uuid(),name:z.string(),kind:z.enum(['test','flow']),revision:z.string(),dirty:z.boolean(),
  canUndo:z.boolean(),canRedo:z.boolean(),indexed:z.boolean().default(false),parameters:z.array(flowParameter),phases:z.object({prepare:z.array(step),test:z.array(step),cleanup:z.array(step)})});
export type TestDocument = z.infer<typeof document>;
export const documentRows=z.object({revision:z.string(),rows:z.array(z.object({id:z.string().uuid(),
  properties:z.record(z.string(),z.string())})).max(200)});
export type DocumentRows=z.infer<typeof documentRows>;
export const testPlan = z.object({revision:z.string(),dirty:z.boolean(),fingerprint:z.string().nullable(),
  diagnostics:z.array(z.string()),diagnosticCount:z.number().int().nonnegative(),
  requiresPhysicalWrite:z.boolean(),canExecute:z.boolean(),reason:z.string()});
export type TestPlan = z.infer<typeof testPlan>;
export const realRun = z.object({
  runId:z.string(),state:z.enum(['starting','running','stopping','completed','cancelled','failed']),
  verdict:z.string().nullable(),error:z.string().nullable(),evidence:z.string().nullable(),
  recordFailure:z.string().nullable(),truncated:z.boolean(),
  steps:z.array(z.object({stepId:z.string(),type:z.string(),status:z.string(),expected:z.string(),
    actual:z.string(),detail:z.string(),executionPath:z.string(),at:z.string()}))
});
export type RealRun=z.infer<typeof realRun>;
export type Scope = {projectId:string;assetId:string;documentId?:string};
export function flatten(nodes: Step[], depth=0): {step:Step;depth:number}[] {
  return nodes.flatMap(s => [{step:s,depth}, ...Object.values(s.slots).flatMap(v => flatten(v,depth+1))]);
}

export const mappingPage = z.object({total:z.number().int().nonnegative(),items:z.array(z.object({
  choiceId:z.string().uuid(),label:z.string(),kind:z.string()
}))});
export type MappingPage = z.infer<typeof mappingPage>;
