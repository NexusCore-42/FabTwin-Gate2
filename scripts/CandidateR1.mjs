import {execFileSync} from 'node:child_process'
import {createHash} from 'node:crypto'
import {readFileSync,writeFileSync,readdirSync,existsSync} from 'node:fs'
import {resolve} from 'node:path'
import {platform,arch,release} from 'node:os'
const [, ,out,repo='.',candidate='.']=process.argv
const git=(...args)=>execFileSync('git',['-C',resolve(repo),'-c','core.quotepath=false',...args],{encoding:'utf8'}).trimEnd()
const hash=b=>createHash('sha256').update(b).digest('hex')
function collect(root,dirs){
 const files={}
 function scan(path){
  for(const e of readdirSync(resolve(root,path),{withFileTypes:true})){
   const key=path?path+'/'+e.name:e.name
   if(e.isDirectory()){
    if(dirs.includes(key)||path&&!['bin','obj','node_modules','dist','.git','artifacts','TestResults','.vite','coverage'].includes(e.name))scan(key)
   }else if((path||/\.(sln|props|targets|json|config)$/i.test(key))&&!/\.(log|tsbuildinfo|tmp|user)$/.test(key)){
     files[key]=hash(readFileSync(resolve(root,key)))
   }
  }
 }
 scan('')
 const fixture='artifacts/gate3b/scenario-verification.json'
 if(existsSync(resolve(root,fixture)))files[fixture]=hash(readFileSync(resolve(root,fixture)))
 return files
}
const dirs=['src','tests','frontend','scripts','configs','scenarios']
const files=collect(candidate,dirs)
const source=collect(repo,dirs)
const differences=[...new Set([...Object.keys(files),...Object.keys(source)])].filter(k=>files[k]!==source[k])
function build(path){
 const folder=resolve(candidate,path)
 if(!existsSync(folder))throw Error('Build missing: '+path)
 const result={}
 for(const name of readdirSync(folder,{recursive:true}).sort()){
   if(/\.(dll|js|css|html|json)$/i.test(name))result[name]=hash(readFileSync(resolve(folder,name)))
 }
 if(!Object.keys(result).length)throw Error('Empty build')
 return result
}
const sourceOnly=process.argv[5]==='source'
if(process.env.FABTWIN_CANDIDATE){
 for(const key of ['frontend/package-lock.json','artifacts/gate3b/scenario-verification.json','src/FabTwin.Equipment/ClusterEvidence.cs','tests/FabTwin.Tests/Integration/ClusterRecoveryEvidenceTests.cs','scenarios/acceptance/gate3d2_cluster.yaml','frontend/scripts/cluster.mjs','scripts/Verify-Gate3d2R.ps1']){
   if(!files[key])throw Error('Required source missing: '+key)
 }
}
const manifest={candidate:process.env.FABTWIN_CANDIDATE??'3D-R.1 RC02',generatedUtc:new Date().toISOString(),head:git('rev-parse','HEAD'),branch:git('branch','--show-current'),
 status:git('status','--short','-uall','--',...dirs,'*.sln','*.props','global.json','artifacts/gate3b/scenario-verification.json').split('\n'),configuration:'Release',
 os:[platform(),arch(),release()],node:process.version,dotnet:execFileSync('dotnet',['--version'],{encoding:'utf8'}).trim(),
 files,sourceHash:hash(JSON.stringify(files)),differences,backend:sourceOnly?null:build('src/FabTwin.Server/bin/Release/net11.0'),frontend:sourceOnly?null:build('frontend/dist')}
writeFileSync(out,JSON.stringify(manifest,null,2))
console.log(manifest.sourceHash,Object.keys(files).length,differences.slice(0,30))
if(differences.length)process.exitCode=1
