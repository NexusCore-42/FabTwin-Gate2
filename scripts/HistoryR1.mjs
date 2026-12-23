import assert from 'node:assert/strict'
import {get} from 'node:http'
import {mkdir,writeFile} from 'node:fs/promises'
import {performance} from 'node:perf_hooks'
const [, ,port,out,id,mode='small']=process.argv
await mkdir(out,{recursive:true})
const base='http://127.0.0.1:'+Number(port)+'/api/sessions/'+id
const read=path=>new Promise((resolve,reject)=>{
  get(base+path,res=>{
    let data=''
    res.setEncoding('utf8')
    res.on('data',s=>data+=s)
    res.on('end',()=>{try{
      if(res.statusCode!==200)throw Error(path+' '+res.statusCode+' '+data.slice(0,160))
      resolve(JSON.parse(data))
    }catch(e){reject(e)}})
  }).on('error',reject)
})
const before=await read('')
assert.equal(before.id,id)
const n=before.commitSequence
const targets=new Set([1,10,100,127,128,129,1000,5000,10000,15000,25000,n].filter(x=>x<=n))
for(const event of Object.values(before.faultCommits??{}))for(const i of [-1,0,1])if(event+i>0&&event+i<=n)targets.add(event+i)
let seed=928
for(let i=0;i<32;i++){seed=(Math.imul(seed,1664525)+1013904223)>>>0;targets.add(1+seed%n)}
const start=performance.now()
const reference=await read('/history-reference?commits='+Array.from(targets).join(','))
const sequential=performance.now()-start
await writeFile(out+'/reference.json',JSON.stringify({id,n,sequential,reference},null,2))
const query=async commit=>{
 const start=performance.now(),f=await read('/history/'+commit),ms=performance.now()-start
 assert.equal(f.id,id)
 assert.equal(f.commitSequence,commit)
 assert.equal(f.historyProof,reference[commit],'evidence mismatch at '+commit)
 assert.ok(f.auditPassed)
 assert.ok(f.replayed>=0&&f.replayed<128)
 return {commit,ms,stateHash:f.stateHash,replayed:f.replayed,journalEnd:f.journalEnd,indexBytes:f.indexBytes}
}
const cold=await query(n),samples=[]
for(const commit of targets){
 samples.push(await query(commit))
 await writeFile(out+'/samples.json',JSON.stringify(samples))
}
const after=await read('')
for(const key of ['id','revision','commitSequence','state','metrics','pendingCount'])assert.deepEqual(before[key],after[key])
const times=samples.map(x=>x.ms).sort((a,b)=>a-b)
const p=q=>times[Math.ceil(q*times.length)-1]
const deep=samples.find(x=>x.commit===15000)?.ms
const result={id,n,sequential,cold,queries:samples.length,p50:p(.5),p95:p(.95),max:p(1),deep,
 performanceTargetMet:mode==='six'?p(.5)<=1000&&p(.95)<=3000&&p(1)<=5000&&deep<=3000:p(.95)<=500,
 equivalent:true,isolated:true}
await writeFile(out+'/result.json',JSON.stringify(result,null,2))
console.log(result)
assert.ok(result.performanceTargetMet,"history performance target missed")
