import {execFileSync} from 'node:child_process'
import {readFileSync,mkdirSync,writeFileSync} from 'node:fs'
import assert from 'node:assert/strict'
import {performance} from 'node:perf_hooks'
const out=process.argv[2]
mkdirSync(out,{recursive:true})
const trials=[]
const load=p=>JSON.parse(readFileSync(p,'utf8'))
let expected
for(let n=0;n<3;n++) for(const scenario of ['gate3d_internal_transfer','gate3dr_compact']){
 const dir=out+'/'+scenario+n
 const start=performance.now()
 execFileSync('dotnet',['src/FabTwin.Server/bin/Release/net10.0/FabTwin.Cli.dll','gate3b-run',
   'scenarios/acceptance/'+scenario+'.yaml',dir+'.jsonl','--report-dir',dir],{stdio:['ignore','ignore','inherit']})
 const wall=performance.now()-start
 const a=load(dir+'/production-summary.json'),p=load(dir+'/performance-baseline.json')
 assert.equal(a.invariantsPassed,true)
 assert.equal(a.status,'completed')
 const facts=readFileSync(dir+'.jsonl','utf8').trim().split('\n').flatMap(line=>JSON.parse(line).payload.record?.facts??[])
 const typeCounts={}
 for(const f of facts)typeCounts[f.type]=(typeCounts[f.type]??0)+1
 const semantic={lots:a.lots,custody:a.custody,metrics:a.metrics.production,visits:a.visits,orders:a.orders,
   trace:facts.filter(f=>f.type!=='RobotTransferProgress').map(f=>[f.type,f.subject,f.occurredAt])}
 expected??=semantic
 assert.deepEqual(semantic,expected)
 const prior=trials.find(t=>t.scenario===scenario)
 if(prior)assert.equal(prior.hash,a.stateHash)
 trials.push({scenario,n,wall,hash:a.stateHash,commits:a.commitSequence,facts:facts.length,typeCounts,
   bytes:p.journalBytes,sim:p.simulationWallMilliseconds,audit:p.replayAndAuditWallMilliseconds,measurements:p.measurements})
 writeFileSync(out+'/measure.json',JSON.stringify(trials,null,2))
 console.log(scenario,n,a.commitSequence,p.journalBytes,p.simulationWallMilliseconds)
}
assert.ok(trials[1].commits<trials[0].commits)
