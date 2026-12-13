import { useEffect, useRef, useState } from "react"
import { clockTime } from "./replay"

export function useReplayClock(horizon: number) {
  const anchor = useRef({ time: horizon, wall: 0, speed: 1, running: false })
  const [view, setView] = useState({ time: horizon, running: false, speed: 1 })
  function sample(now: number) {
    const a = anchor.current
    return a.running ? clockTime(a.time, now - a.wall, a.speed, horizon) : a.time
  }
  function update(time: number, running: boolean, speed: number) {
    anchor.current = { time, wall: performance.now(), running, speed }
    setView({ time: Math.floor(time), running, speed })
  }
  useEffect(() => {
    if (!view.running) return
    let handle: number
    function tick(now: number) {
      if (!anchor.current.running) return
      const time = sample(now)
      if (time >= horizon) { update(horizon, false, anchor.current.speed); return }
      setView(prev => prev.time === Math.floor(time) ? prev : { ...prev, time: Math.floor(time) })
      handle = requestAnimationFrame(tick)
    }
    handle = requestAnimationFrame(tick)
    return () => cancelAnimationFrame(handle)
  }, [view.running, horizon])
  return { ...view,
    toggle() {
      const a = anchor.current, time = sample(performance.now())
      update(!a.running && time >= horizon ? 0 : time, !a.running, a.speed)
    },
    seek(time: number) { update(Math.max(0, Math.min(horizon, Math.round(time))), false, anchor.current.speed) },
    rate(speed: number) { update(sample(performance.now()), anchor.current.running, speed) },
  }
}
