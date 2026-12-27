import {useEffect,useMemo,useRef} from "react"
import * as THREE from "three"
import {toolStations,type Projection} from "./project"
import {arm,dock,transferPose,fraction,type Point} from "./kinematics"
import {useText} from "./language"
import "./interior.css"

type Stations=ReturnType<typeof toolStations>
type Station=Stations[number]
const steel=0x849ab4, blue=0x2969d8, white=0xf6faff, dark=0x31496b, teal=0x00a98c
const title:Record<string,string>={LoadPort:"Load Port",BufferSlot:"Buffer",LoadLockSlot:"Load Lock",AlignerSlot:"Aligner",
  RobotEndEffector:"EFEM · Robot",ChamberSlot:"Chamber"}
function height(s:Station,slot:number){
  if(s.kind==="LoadPort")return .94+.058*(slot-1)
  if(s.kind==="BufferSlot")return .94+.2*(slot-1)
  return 1.08+.075*(slot-1)
}
type View={identity:{session:string;run:string;scenario:string;equipment:string;commit:number};stations:Stations;selection:string;time:number;rate:number}

function mount(canvas:HTMLCanvasElement,select:(key:string)=>void){
  const renderer=new THREE.WebGLRenderer({canvas,antialias:true})
  renderer.setPixelRatio(Math.min(devicePixelRatio,2))
  const scene=new THREE.Scene()
  scene.background=new THREE.Color(0xeff4fb)
  const camera=new THREE.OrthographicCamera(-1,1,1,-1,.1,100)
  camera.position.set(0,11,9)
  camera.lookAt(0,.62,-1.05)
  scene.add(new THREE.HemisphereLight(0xffffff,0xc3d3f3,1.95))
  const sun=new THREE.DirectionalLight(0xfff7ef,2.2)
  sun.position.set(4,8,5)
  scene.add(sun)
  const box=new THREE.BoxGeometry(),disk=new THREE.CylinderGeometry(.5,.5,1,64)
  const materials=new Map<number,THREE.MeshStandardMaterial>()
  const body=new THREE.Group()
  scene.add(body)
  const targets:THREE.Mesh[]=[]
  function part(key:string,x:number,y:number,z:number,w:number,h:number,d:number,color:number,round=false){
    if(!materials.has(color))materials.set(color,new THREE.MeshStandardMaterial({color,roughness:.47,metalness:.15}))
    const mesh=new THREE.Mesh(round?disk:box,materials.get(color))
    mesh.position.set(x,y,z)
    mesh.scale.set(w,h,d)
    mesh.userData.key=key
    if(key)targets.push(mesh)
    body.add(mesh)
    return mesh
  }
  const paint=()=>renderer.render(scene,camera)
  const observer=new ResizeObserver(()=>{
    const w=canvas.clientWidth,h=canvas.clientHeight
    if(!w||!h)return
    const half=Math.max(3.45,5.34*h/w)
    camera.top=half;camera.bottom=-half;camera.left=-half*w/h;camera.right=half*w/h
    camera.updateProjectionMatrix()
    renderer.setSize(w,h,false)
    paint()
  })
  observer.observe(canvas)
  function pick(e:MouseEvent){
    const r=canvas.getBoundingClientRect(),ray=new THREE.Raycaster()
    ray.setFromCamera(new THREE.Vector2(2*(e.clientX-r.left)/r.width-1,1-2*(e.clientY-r.top)/r.height),camera)
    const hit=ray.intersectObjects(targets,false)[0]
    if(hit)select(hit.object.userData.key)
  }
  canvas.addEventListener("click",pick)
  let raf=0
  function update({stations,selection,time,rate,identity}:View){
    const meshes:{mesh:THREE.Mesh;resource:string;slot:number;id:string}[]=[]
    const forksInScene:THREE.Mesh[]=[]
    const blades:{robot:string;resource:string;forks:THREE.Mesh[]}[]=[]
    const transform=(m:THREE.Mesh)=>({
      world:m.getWorldPosition(new THREE.Vector3()).toArray(),
      rotation:m.getWorldQuaternion(new THREE.Quaternion()).toArray()
    })
    Object.defineProperty(canvas,"inspectWaferScene",{configurable:true,value:()=>({
      ...identity,blades:blades.map(({robot,resource,forks})=>{
        // Center between the two fork tines, 0.36 beyond their centers and 0.028 above.
        const a=forks.map(m=>m.localToWorld(new THREE.Vector3(arm.blade-.66,.028,0).divide(m.scale)))
        return {robot,resource,anchor:a[0].lerp(a[1],.5).toArray()}
      }),forks:forksInScene.map(transform),
      wafers:meshes.map(({mesh,resource,slot,id})=>({
        id,resource,slot,uuid:mesh.uuid,visible:mesh.visible&&body.visible&&mesh.parent===body,
        parent:mesh.parent?.uuid,...transform(mesh)
      }))
    })})
    cancelAnimationFrame(raf)
    body.clear()
    targets.length=0
    const animate:Array<(time:number)=>void>=[]
    const docks=stations.filter(s=>s.kind!=="RobotEndEffector")
    const lock=stations.find(s=>s.environment)?.environment
    const angles=new Map(docks.map((s,i)=>[s,Math.PI*(.87+1.26*i/Math.max(1,docks.length-1))]))
    if(lock){
      const ports=docks.filter(s=>s.kind==="LoadPort"),chambers=docks.filter(s=>s.kind==="ChamberSlot")
      for(const s of docks){
        const angle=s.kind==="LoadPort" ? .91-.24*(ports.length-1-ports.indexOf(s)):
          s.kind==="BufferSlot"?1.2:s.kind==="AlignerSlot"?1.52:s.kind==="LoadLockSlot"?0:
          chambers.length===1?1.65:1.43+.68*chambers.indexOf(s)/(chambers.length-1)
        angles.set(s,Math.PI*angle)
      }
    }
    // World-space docks. Solve each arm about its own pivot, sharing the same lock center.
    const origin=(s:Station)=>lock?(s.kind==="ChamberSlot"?arm.reach:-arm.reach):0
    body.scale.setScalar(lock ? .59 : 1)
    function point(s:Station,slot:number){
      const p=dock(angles.get(s)!,height(s,slot))
      return {...p,x:p.x+origin(s)}
    }
    function endpoint(p:NonNullable<Station["motion"]>["source"]){
      if(!p)return
      const s=docks.find(s=>p.kind==="CarrierSlot"?s.carrier===p.owner:s.kind===p.kind&&s.name===p.position)
      return s&&point(s,p.slot)
    }
    const wafer=(id:string,p:Point)=>part(id,p.x,p.y,p.z,1.2,.018,1.2,id===selection?0xffb729:teal,true)
    part("",0,-.11,-.95,lock?16.8:9.98,.25,7.15,steel)
    part("",0,.035,-.95,lock?16.7:9.88,.08,7.04,white)
    if(lock){
      part("",-4,.09,-.95,8,.04,6.95,0xd7eafa)
      part("",4,.09,-.95,8,.04,6.95,0xd4eee9)
      for(const side of [-1,1]){
        const open=lock.door===(side<0?"Atmospheric":"Vacuum")
        part(docks.find(s=>s.environment)!.key,side*.94,open?1.91:1.12,0,.095,.72,1.52,open?teal:dark)
      }
    }
    for(const s of docks){
      const angle=angles.get(s)!,key=s.key
      const at=(side:number,y:number,depth:number,w:number,h:number,d:number,c:number,round=false,k=key)=>{
        const center=dock(angle,y,arm.reach+depth)
        const mesh=part(k,origin(s)+center.x-side*Math.sin(angle),y,center.z+side*Math.cos(angle),w,h,d,c,round)
        mesh.rotation.y=-angle-Math.PI/2
        return mesh
      }
      const fault=s.status==="Fault"||s.status==="Paused"
      const phaseColor:Record<string,number>={Etch:0x8055da,Stabilize:0xf9ae25,Purge:0x00a3bf,
        PumpDown:0x196deb,Vent:0x14a480}
      const accent=fault?0xde5724:s.animation?(phaseColor[s.animation.label]??teal):selection===key?blue:steel
      at(0,.36,0,1.94,.55,1.85,steel)
      at(0,.68,0,1.98,.12,1.9,white)
      at(0,.47,-.94,1.52,.09,.04,accent)
      if(s.kind==="LoadPort"||s.kind==="BufferSlot"){
        const port=s.kind==="LoadPort",shelf=s.carrier??key
        if(s.carrier||!port){
          const count=port?Math.min(s.capacity,25):s.capacity
          const top=height(s,count)+.15
          for(const d of [-1,1]){
            at(d*.735,(top+.74)/2,0,.09,top-.74,1.43,steel,false,shelf)
            for(let j=1;j<=count;j++)at(d*.616,height(s,j)-.024,0,.19,.024,.72,dark,false,shelf)
          }
          at(0,(top+.74)/2,.69,1.44,top-.74,.07,dark,false,shelf)
          at(0,top,.58,1.59,.08,.25,white,false,shelf)
        }
      }else{
        at(0,.84,0,1.77,.19,1.77,dark,true)
        at(0,.97,0,1.72,.08,1.72,accent,true)
        at(0,1.02,0,1.39,.07,1.39,white,true)
        for(const side of [-1,1])at(.81*side,1.13,.43,.13,.8,.15,steel)
        at(0,1.5,.49,1.72,.13,.27,white)
        // A cutaway status gauge, never a synthetic door or pressure reading.
        const gauge=at(0,1.6,.49,1.55,.08,.18,accent)
        if(s.animation){
          const clock=s.animation
          // The illuminated process zone is a recipe-phase indicator, not plasma metrology.
          if(s.kind==="ChamberSlot"&&s.wafers.length&&!clock.paused&&!fault&&clock.label==="Etch"){
            const arc=at(0,1.21,0,1.32,.15,1.32,accent,true)
            const glowKey=-accent
            if(!materials.has(glowKey))materials.set(glowKey,new THREE.MeshStandardMaterial({
              color:accent,emissive:accent,emissiveIntensity:.7,transparent:true,opacity:.38,depthWrite:false
            }))
            arc.material=materials.get(glowKey)!
          }
          const ticks=Array.from({length:24},(_,i)=>{
            const theta=i*Math.PI/12
            return at(.78*Math.sin(theta),1.04,.78*Math.cos(theta),.075,.05,.075,white,true)
          })
          const lit=materials.get(accent)!,off=materials.get(white)!
          animate.push(now=>{
            const f=fraction(clock,now)
            gauge.scale.x=.04+1.5*f
            ticks.forEach((tick,i)=>{tick.material=i<Math.floor(24*f)?lit:off})
          })
        }
      }
      for(const w of s.wafers)meshes.push({id:w.id.value,resource:key,slot:w.location.slot,
        mesh:wafer(w.id.value,point(s,w.location.slot))})
    }
    for(const [i,r] of stations.filter(s=>s.kind==="RobotEndEffector").entries()){
      const key=r.key
      const base=part(key,0,.25,0,.98,.33,.98,dark,true)
      const post=part(key,0,.45,0,.58,.4,.58,steel,true)
      const upper=part(key,0,0,0,arm.upper,.115,.28,white)
      const joint=part(key,0,0,0,.37,.21,.37,blue,true)
      const lower=part(key,0,0,0,arm.lower,.095,.205,steel)
      const wrist=part(key,0,0,0,.265,.115,.265,dark,true)
      const forks=[-1,1].map(()=>part(key,0,0,0,1.33,.032,.078,steel))
      const wafers=r.wafers.filter(w=>w.id.value===r.motion?.wafer).map(w=>({id:w.id.value,mesh:wafer(w.id.value,{x:0,y:0,z:0})}))
      blades.push({robot:r.name,resource:key,forks})
      forksInScene.push(...forks)
      for(const w of wafers)meshes.push({...w,resource:key,slot:r.wafers.find(item=>item.id.value===w.id)!.location.slot})
      const offset=lock?(r.vacuum?arm.reach:-arm.reach):i*1.6
      const local=(p?:Point)=>p&&({...p,x:p.x-offset})
      const from=local(endpoint(r.motion?.source)),to=local(endpoint(r.motion?.destination))
      const rest=dock(-Math.PI/2,1.08,arm.retracted)
      const clock=r.animation
      const pose=(now:number)=>{
        const moving=from&&to&&clock
        // Sampled transfers never advance past the last confirmed simulation time.
        const f=clock?fraction(clock,r.motion?.sampled?time:now):0
        const {p,q,tip,shoulder,elbow,wrist:turn}=moving?transferPose(from!,to!,f):transferPose(rest,rest,.5)
        const y=tip.y
        base.position.x=offset
        post.scale.y=y-.63
        post.position.set(offset,.42+post.scale.y/2,0)
        upper.position.set(offset+p.x/2,y-.22,p.z/2)
        upper.rotation.y=-shoulder
        joint.position.set(offset+p.x,y-.18,p.z)
        lower.position.set(offset+(p.x+q.x)/2,y-.107,(p.z+q.z)/2)
        lower.rotation.y=-shoulder-elbow
        wrist.position.set(offset+q.x,y-.065,q.z)
        const yaw=shoulder+elbow+turn
        forks.forEach((mesh,index)=>{
          const side=(index-.5)*.23
          mesh.rotation.y=-yaw
          mesh.position.set(offset+q.x+.66*Math.cos(yaw)-side*Math.sin(yaw),y-.028,q.z+.66*Math.sin(yaw)+side*Math.cos(yaw))
        })
        for(const {mesh} of wafers){
          mesh.visible=!!moving
          if(moving)mesh.position.set(offset+tip.x,y,tip.z)
        }
        if(moving)canvas.dataset.transfer=String(f)
        else if(!stations.some(s=>s.motion))delete canvas.dataset.transfer
      }
      animate.push(pose)
    }
    const start=performance.now()
    const clocks=stations.flatMap(s=>s.animation&&!s.animation.paused&&!s.motion?.sampled?[s.animation.due]:[])
    function render(){
      const now=lock?time:time+(performance.now()-start)*rate/1000
      for(const move of animate)move(now)
      paint()
      if(!lock&&rate>0&&clocks.some(due=>now<due))raf=requestAnimationFrame(render)
    }
    render()
  }
  return {update,dispose(){
    cancelAnimationFrame(raf)
    observer.disconnect()
    canvas.removeEventListener("click",pick)
    box.dispose();disk.dispose()
    for(const m of materials.values())m.dispose()
    Reflect.deleteProperty(canvas,"inspectWaferScene")
    renderer.dispose()
  }}
}

export default function ToolInterior({model,id,selection,select,rate,session,run,scenario,commit}:{
  session:string;run:string;scenario:string;commit:number;model:Projection;id:string;selection:string;select:(key:string)=>void;rate:number
}){
  const t=useText(),canvas=useRef<HTMLCanvasElement>(null)
  const stations=useMemo(()=>toolStations(model,id),[model,id])
  const latest=useRef(select),scene=useRef<ReturnType<typeof mount>|null>(null)
  latest.current=select
  const available=stations.length>0
  useEffect(()=>{
    if(!canvas.current)return
    const mounted=mount(canvas.current,key=>latest.current(key))
    scene.current=mounted
    return ()=>{mounted.dispose();scene.current=null}
  },[available])
  const signature=JSON.stringify(stations)
  const time=model.replay.time
  const active=stations.find(s=>s.animation)
  const move=active?.motion
  const tool=model.equipment.find(e=>e.definition.id.value===id)
  const lock=tool?.environment
  const verify=tool?.robots.some(r=>r.transfer?.custodyUnverified)
  const route=(p:NonNullable<Station["motion"]>["source"])=>p?(p.position||p.owner)+" · "+p.slot:"—"
  useEffect(()=>scene.current?.update({stations:JSON.parse(signature),selection,time,rate,identity:{session,run,scenario,commit,equipment:id}}),[signature,selection,time,rate,session,run,scenario,commit,id])
  if(!available)return <div className="ls-empty">{t("No tool evidence")}</div>
  return <div className="tool-interior" data-tool={id}>
    <div className="tool-stage"><canvas ref={canvas} aria-label={id}/>
      {lock?<div className="cluster-state" data-permit={lock.permit?.operation} data-unverified={!!verify} data-pressure={lock.pressure} data-door={lock.door}>
        <b>LL · {t(lock.pressure)}</b>
        <span>{t(lock.door==="Neither"?"Doors closed":lock.door==="Vacuum"?"Vacuum door open":"Atmospheric door open")}</span>
        {verify?<strong>{t("Verify wafer custody before acknowledgment")}</strong>:
          lock.permit?<span title={lock.permit.reservationId}>{t("Transfer permit")} · {lock.permit.robot.value} → {lock.permit.wafer.value}</span>:
          (lock.pressure==="Pumping"||lock.pressure==="Venting")&&<strong>{t("Pressure interlock")}</strong>}
        <small>#{commit}</small>
      </div>:<span>{t("Schematic layout")} · {t("Serial arm · no vacuum, door or collision model")} · {t("Committed locations")} #{model.replay.sequence}</span>}
      {active?.animation&&<div className="tool-operation">
        <strong>{active.name} · {t(active.animation.label)}</strong>
        {move?<span>{move.wafer}　{route(move.source)} → {route(move.destination)}</span>:
          <span>{active.wafers.map(w=>w.id.value).join(", ")}</span>}
        <b>{Math.round(fraction(active.animation,time)*100)}%</b>
      </div>}</div>
    <div className="tool-stations">{stations.map(s=>{
      const module=s.kind==="AlignerSlot"||s.kind==="BufferSlot"||s.kind==="LoadLockSlot"
      const clock=s.animation
      return <section key={s.key} data-station={s.key}>
        <button aria-pressed={selection===s.key} onClick={()=>select(s.key)}>
          {t(s.vacuum?"VTM · Robot":title[s.kind])} · {s.name}</button>
        <small data-condition={s.status}>{t(s.status)} · {t("Wafers")} {s.wafers.length}{module?"/"+s.capacity:""}</small>
        {clock&&<small data-phase={clock.label}>{t(clock.label)} · {clock.paused?clock.remaining:Math.max(0,clock.due-time)} µs</small>}
        {s.carrier&&<button onClick={()=>select(s.carrier!)}>{s.carrier}</button>}
        {s.wafers.map(w=><button data-wafer={w.id.value} key={w.id.value} aria-pressed={selection===w.id.value}
          onClick={()=>select(w.id.value)}>#{w.location.slot} · {w.id.value}</button>)}
      </section>
    })}</div>
  </div>
}
