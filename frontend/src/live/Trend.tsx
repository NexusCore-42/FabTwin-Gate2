import {useState} from "react"
import {fmt} from "./process"

type Series={name:string;values:(number|null|undefined)[];color?:string}
type Guide=[string,number,string?]
export function Trend({title,unit,series,lines=[],labels,colors=[],pick,selected,highlight=[]}:
 {title:string;unit:string;series:Series[];lines?:Guide[];labels:string[];colors?:string[]
  pick?:(index:number)=>void;selected?:number;highlight?:number[]}){
 const [hover,setHover]=useState<number>()
 const values=[...series.flatMap(s=>s.values),...lines.map(l=>l[1])].filter((v):v is number=>v!=null&&Number.isFinite(v))
 const n=labels.length
 const top=values.length?Math.max(...values):1,bottom=values.length?Math.min(...values):0
 const margin=Math.max((top-bottom)*.13,.12)
 const low=bottom-margin,high=top+margin
 const x=(i:number)=>64+(n===1?.5:i/Math.max(1,n-1))*660
 const y=(v:number)=>162-143*(v-low)/(high-low)
 return <div className="pc-trend">
   <header><strong>{title} · {unit}</strong>
     {series.map(s=><span key={s.name} style={{color:s.color??"#2665b3"}}>● {s.name}</span>)}
     {lines.map(([name,v,color])=><span key={name} style={{color:color??"#517088"}}>{name} {fmt(v)}</span>)}
   </header>
   <svg role="img" aria-label={title} viewBox="0 0 748 190" onMouseLeave={()=>setHover(undefined)}>
     {[0,1,2,3].map(i=>{const v=low+(high-low)*i/3
       return <g key={i}><text x="55" y={y(v)+4} textAnchor="end">{fmt(v)}</text><path d={"M61 "+y(v)+"H733"} stroke="#e3eaf2"/></g>})}
     {highlight.map(i=><rect key={i} x={x(i)-13} width={26} y="10" height="154" fill="#fca344" opacity=".21"/>)}
     {lines.map(([k,v,c])=><path key={k} d={"M61 "+y(v)+"H733"} stroke={c??"#75869d"} strokeDasharray={k.includes("S")?"9 4":k==="CL"?"2 3":"5 4"}/>)}
     {series.map(({name,values:vs,color="#2665b3"},j)=><g key={name}>
       <path fill="none" stroke={color} strokeWidth="2" d={vs.map((v,i)=>v==null?"":(vs[i-1]==null?"M":"L")+x(i)+" "+y(v)).join(" ")}/>
       {vs.map((v,i)=>v==null?null:<circle key={i} cx={x(i)} cy={y(v)} r={selected===i?5:3.7} fill={(j===0&&colors[i])||color} stroke="white"/>)}
     </g>)}
     {labels.map((label,i)=>{
       const width=Math.min(40,660/Math.max(n-1,1))
       return <g key={i}>
         {i%Math.max(1,Math.ceil(n/13))===0&&<text x={x(i)} y="181" textAnchor="middle">{label.split(" · ")[0]}</text>}
         {(selected===i||hover===i)&&<path d={"M"+x(i)+" 10V163"} stroke="#214c89" opacity=".45"/>}
         <rect data-point={i} x={x(i)-width/2} y="5" height="160" width={width} fill="transparent"
           style={{cursor:pick?"pointer":"crosshair"}} onMouseEnter={()=>setHover(i)} onClick={()=>pick?.(i)}>
           <title>{label}</title></rect>
       </g>
     })}
   </svg>
   {hover!=null&&labels[hover]&&<div className="pc-tip">{labels[hover]}<br/>{series.map(s=>s.name+" "+fmt(s.values[hover])).join(" · ")}</div>}
 </div>
}
