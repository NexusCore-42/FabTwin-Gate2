import type {Frame} from "./project"

export type Profile={mode:string;recipe:string;revision:number;target:number;nominal:number;min:number;max:number
 gain:number;lambda:number;step:number;center:number;mrBar:number;lsl:number;usl:number;pressureHigh:number;pressureLow:number;consecutive:number;spike:number}
export type Sample={time:number;index:number;temperature:number;pressure:number|null;rf:number;flow:number}
export type Detection={first:number;last:number;observed:number|null;limit:number;signal:string;code:string;action:string}
export type Run={number:number;started:number;completed:number|null;status:string;runId:string;lot:string;carrier:string;wafer:string
 input:number;source:number|null;actual:number|null;disturbance:string;samples:Sample[];detections:Detection[]
 snapshot:{body:{equipment:string;chamber:string;operation:string;product:string};processJobId:string;controlJobId:string;visitId:string;digest:string}
 result:null|{time:number;measured:number|null;spc:null|{mr:number|null;ooc:boolean;oos:boolean;rules:string[]}
 decision:{estimate:number;previous:number;next:number;limited:number;requested:number;reason:string;saturated:boolean}}}
export function processView(f:Frame){
 const state=f.state["etch/control"] as {seed:{profile:Profile;seed:number};disturbance:string;blocked:unknown}
 const runs=Object.entries(f.state).filter(([k])=>k.startsWith("etch/run/")).map(([,v])=>v as Run).sort((a,b)=>a.number-b.number)
 return {runs,state,p:state.seed.profile,key:f.comparisonKey,id:f.id}
}
export function metrics(runs:Run[],p:Profile){
 const values=runs.flatMap(r=>r.result?.measured!=null?[r.result.measured]:[])
 const n=values.length
 const average=(a:number[])=>a.reduce((s,x)=>s+x,0)/a.length
 const mean=average(values),errors=values.map(x=>Math.abs(x-p.target))
 const oos=runs.filter(r=>r.result?.spc?.oos).length
 return {
   Processed:runs.filter(r=>r.completed!=null).length,Measured:runs.filter(r=>r.result).length,
   Valid:n,Invalid:runs.filter(r=>r.result&&r.result.measured==null).length,
   Unmeasured:runs.filter(r=>r.completed!=null&&!r.result).length,
   Mean:mean,MAE:average(errors),RMSE:Math.sqrt(average(errors.map(e=>e*e))),
   "Std dev":n>1?Math.sqrt(values.reduce((s,v)=>s+(v-mean)**2,0)/(n-1)):NaN,
   Range:n?Math.max(...values)-Math.min(...values):NaN,
   OOC:runs.filter(r=>r.result?.spc?.ooc).length,OOS:oos,"Pass %":100*(n-oos)/n,
   "Max error":n?Math.max(...errors):NaN,Adjustments:runs.filter(r=>r.completed!=null&&r.input!==p.nominal).length,
   Saturation:runs.filter(r=>r.result?.decision.saturated).length}
}
export const fmt=(v:number|null|undefined)=>v==null||!Number.isFinite(v)?"—":String(+v.toFixed(3))
