import {execFileSync} from 'node:child_process'
import {createHash} from 'node:crypto'
import {readFileSync,writeFileSync} from 'node:fs'
import assert from 'node:assert/strict'

const [, ,path,mode]=process.argv
if(!path|| (mode && mode!=='--create')) throw Error('Expected manifest path and optional --create')
const git=(...args)=>execFileSync('git',args,{encoding:'utf8',maxBuffer:32*1024*1024})
const sha=data=>createHash('sha256').update(data).digest('hex')
const archiveEvidence='artifacts/gate3b/scenario-verification.json'
const paths=git('ls-files','--cached','--others','--exclude-standard','-z')
  .split('\0').filter(p=>p && (!p.startsWith('artifacts/') || p===archiveEvidence)).sort()
assert.ok(paths.includes(archiveEvidence),`Missing archive test input: ${archiveEvidence}`)
const files=Object.fromEntries(paths.map(p=>[p,sha(readFileSync(p))]))
const identity={head:git('rev-parse','HEAD').trim(),count:paths.length,sha256:sha(JSON.stringify(files))}
if(mode==='--create'){
  const changes=git('status','--short','-uall').trimEnd().split('\n')
  writeFileSync(path,JSON.stringify({...identity,changes,files},null,2)+'\n',{flag:'wx'})
}else{
  const {changes,...expected}=JSON.parse(readFileSync(path,'utf8'))
  assert.deepEqual({...identity,files},expected)
}
console.log(identity)
