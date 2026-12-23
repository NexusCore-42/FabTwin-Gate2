import test from 'node:test'
import assert from 'node:assert/strict'
import {toolStations} from '../src/live/project.ts'
import {arm,dock,solveArm,transferPose,fraction} from '../src/live/kinematics.ts'

test('SCARA forward closure, joint lengths and retracted sweep across the yaw wrap',()=>{
  const a=dock(3.1,1.24),b=dock(-2,1.08)
  for(let i=0;i<=100;i++){
    const {p,q,tip}=transferPose(a,b,i/100)
    assert.ok(Math.abs(Math.hypot(p.x,p.z)-arm.upper)<1e-9)
    assert.ok(Math.abs(Math.hypot(q.x-p.x,q.z-p.z)-arm.lower)<1e-9)
    assert.ok(Math.abs(Math.hypot(tip.x-q.x,tip.z-q.z)-arm.blade)<1e-9)
    if(i>=32&&i<=68)assert.ok(Math.abs(Math.hypot(tip.x,tip.z)-arm.retracted)<1e-9)
    if(i===0||i===100){
      const target=i===0?a:b
      assert.ok(Math.hypot(tip.x-target.x,tip.z-target.z,tip.y-target.y)<1e-9)
    }
  }
  assert.throws(()=>solveArm(dock(0,1,10)),RangeError)
})
test('fault freezes transfer pose and remaining time survives the due time change',()=>{
  const clock={duration:20,due:54,paused:true,remaining:12}
  assert.equal(fraction(clock,99),.4)
  assert.equal(fraction({...clock,paused:false,due:111},99),.4)
  assert.equal(fraction({...clock,paused:false,due:111},120),1)
})

const entry=value=>({definition:{id:{value}}})
const wafer=(value,kind,owner,position,slot=1)=>({id:{value},location:{kind,owner,position,slot}})
const model={
  equipment:[{...entry('a'),loadPorts:[entry('lp')],robots:[{...entry('r'),transfer:{isPaused:true}}],
    chambers:[{...entry('ch'),fault:'Clear',processing:'Running',work:{wafers:[{value:'reserved'}]}}]}],
  carriers:[wafer('box','LoadPort','lp')],
  wafers:[wafer('on-arm','RobotEndEffector','a','r'),wafer('other','ChamberSlot','b','ch'),
    wafer('in-tool','ChamberSlot','a','ch'),wafer('back','CarrierSlot','box',null,7),wafer('front','CarrierSlot','box',null,5)]
}
test('tool custody follows ledger by module and slot even during interrupted transfer',()=>{
  const before=structuredClone(model)
  const rows=toolStations(model,'a')
  assert.deepEqual(rows.map(s=>s.wafers.map(w=>w.id.value)),[['front','back'],['on-arm'],['in-tool']])
  assert.equal(rows[1].status,'Paused')
  assert.deepEqual(model,before)
})
test('absent carrier and missing tool do not create physical evidence',()=>{
  assert.deepEqual(toolStations({...model,carriers:[]},'a')[0].wafers,[])
  assert.deepEqual(toolStations(model,'b'),[])
})
test('a reservation alone cannot attach a wafer to a robot or a load lock',()=>{
  const m=structuredClone(model)
  m.equipment[0].definition.modules=[{id:'lock',kind:'LoadLockSlot',capacity:1}]
  m.equipment[0].robots[0].transfer={wafer:{value:'reserved'},destination:{kind:'LoadLockSlot',position:'lock'}}
  const stations=toolStations(m,'a')
  assert.equal(stations.find(s=>s.kind==='RobotEndEffector').motion,undefined)
  assert.deepEqual(stations.find(s=>s.kind==='LoadLockSlot').wafers,[])
})
