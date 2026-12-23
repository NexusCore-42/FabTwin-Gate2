import test from 'node:test'
import assert from 'node:assert/strict'
import {project} from '../src/live/project.ts'
test('independent internal resources even with identical local names',()=>{
 const tool=value=>({definition:{id:{value},modules:[{kind:'LoadLockSlot',id:'ll',capacity:1},{kind:'BufferSlot',id:'buf',capacity:2}]},chambers:[],robots:[],loadPorts:[],health:'Up'})
 const m=project({state:{'equipment/a':tool('a'),'equipment/b':tool('b')},events:[]})
 for(const id of ['a','b'])for(const name of ['ll','buf'])
  assert.equal(m.objects.find(o=>o.id===id+'/'+name)?.parentId,id)
})
