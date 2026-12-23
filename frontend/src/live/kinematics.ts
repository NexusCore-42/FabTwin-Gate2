// Simulation geometry in scaled coordinates, 1.2 scene units = 300 mm.
// Planar Z-axis SCARA with a vertical lift, two revolute links and a rotating wrist.
export const arm={upper:1.56,lower:1.5,blade:1.02,reach:3.52,retracted:1.84}
export type Point={x:number;y:number;z:number}
export type Timing={duration:number;remaining:number;due:number;paused:boolean}

export function fraction(clock:Timing,time:number){
  const remaining=clock.paused?clock.remaining:clock.due-time
  return Math.min(1,Math.max(0,1-remaining/clock.duration))
}
function smooth(x:number){
  const t=Math.max(0,Math.min(1,x))
  return t*t*t*(10+t*(-15+6*t))
}
export function dock(angle:number,y:number,radius=arm.reach):Point{
  return {x:radius*Math.cos(angle),y,z:radius*Math.sin(angle)}
}
export function solveArm(target:Point){
  const {upper:a,lower:b,blade}=arm
  const r=Math.hypot(target.x,target.z)-blade
  if(r<Math.abs(a-b)||r>a+b)throw new RangeError("SCARA wrist outside work envelope")
  const yaw=Math.atan2(target.z,target.x)
  const elbow=Math.acos(Math.min(1,Math.max(-1,(r*r-a*a-b*b)/(2*a*b))))
  const shoulder=yaw-Math.atan2(b*Math.sin(elbow),a+b*Math.cos(elbow))
  const wrist=yaw-shoulder-elbow
  const p=dock(shoulder,target.y,a)
  const q=dock(shoulder+elbow,target.y,b)
  q.x+=p.x;q.z+=p.z
  const tip=dock(shoulder+elbow+wrist,target.y,blade)
  tip.x+=q.x;tip.z+=q.z
  return {shoulder,elbow,wrist,p,q,tip}
}
// Pick lift, retract inside the station ring, turn and change Z, extend, place.
// The wafer stays on the end effector until Material commits the drop.
export function transferPose(start:Point,end:Point,f:number){
  const u=Math.max(0,Math.min(1,f))
  const yaw=Math.atan2(start.z,start.x)
  const delta=Math.atan2(end.z,end.x)-yaw
  const turn=smooth((u-.32)/.36)
  const radius=arm.reach-(arm.reach-arm.retracted)*(smooth((u-.08)/.24)-smooth((u-.68)/.24))
  const height=start.y+(end.y-start.y)*turn+.045*(smooth(u/.08)-smooth((u-.92)/.08))
  return solveArm(dock(yaw+Math.atan2(Math.sin(delta),Math.cos(delta))*turn,height,radius))
}
