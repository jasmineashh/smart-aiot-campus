import { useEffect, useState, type FormEvent } from 'react'
import { getForecastZones, getZoneForecast, recordObservation, type ForecastZone, type ForecastResult } from '../../services/parkingForecastService'
import PlanningForecastPanel from './PlanningForecastPanel'
import './AdminParkingForecastPage.css'

const messages: Record<string, string> = {
  NoObservations: 'No verified occupancy observations yet.',
  NoUsableCapacity: 'No usable spaces are configured for this zone.',
  CapacityChanged: 'The configured capacity changed. Record a new physical count.',
  Stale: 'The most recent verified count is more than ten minutes old.',
  InsufficientHistory: 'Record recent physical counts around 30 and 60 minutes before a fresh count.',
  OutsideBenchmarkHours: 'Forecasts are restricted to origins and targets within 08:00–16:30 Cairo time.',
  ObservationChanged: 'A newer observation arrived. Refresh to recalculate.',
  ServiceUnavailable: 'The frozen forecasting service is unavailable. No prediction is being displayed.',
}
function time(value: string) {
  return new Date(value).toLocaleString('en-EG', {timeZone:'Africa/Cairo', dateStyle:'medium', timeStyle:'short'})
}

export default function AdminParkingForecastPage() {
  const [zones,setZones] = useState<ForecastZone[]>([])
  const [selected,setSelected] = useState('')
  const [result,setResult] = useState<ForecastResult | null>(null)
  const [revision,setRevision] = useState(0)
  const [value,setValue] = useState('')
  const [verified,setVerified] = useState(false)
  const [busy,setBusy] = useState(false)
  const [loading,setLoading] = useState(true)
  const [error,setError] = useState('')
  const [notice,setNotice] = useState('')
  const [clock,setClock] = useState(Date.now())
  useEffect(() => {
    const id=window.setInterval(() => setClock(Date.now()),10000)
    return () => window.clearInterval(id)
  },[])
  useEffect(() => {
    const controller = new AbortController()
    void getForecastZones(controller.signal).then(data => {
      if(controller.signal.aborted) return
      setZones(data)
      if(data.length===0)setLoading(false)
      setSelected(previous => data.some(z=>z.id===previous) ? previous : data[0]?.id ?? '')
    }).catch(e => {if(!controller.signal.aborted) {setError(String(e.message));setLoading(false)}})
    return () => controller.abort()
  },[revision])
  useEffect(() => {
    if(!selected) return
    const controller=new AbortController()
    setResult(null);setLoading(true);setError('')
    void getZoneForecast(selected,controller.signal).then(data => {if(!controller.signal.aborted){setClock(Date.now());setResult(data)}})
      .catch(e=>{if(!controller.signal.aborted)setError(String(e.message))})
      .finally(()=>{if(!controller.signal.aborted)setLoading(false)})
    return ()=>controller.abort()
  },[selected,revision])
  const zone = result?.zone ?? zones.find(z=>z.id===selected)
  const occupied = Number(value)
  const valid = !!zone && zone.capacity>0 && value.trim()!=='' && Number.isInteger(occupied) && occupied>=0 && occupied<=zone.capacity && verified
  const fresh = !!result?.prediction && clock>=Date.parse(result.prediction.asOf) && clock-Date.parse(result.prediction.asOf)<=600000
  const estimates = result?.status==='Available' && fresh ? result.prediction?.estimates : undefined
  const displayStatus = result?.status==='Available' && !fresh ? 'Stale' : result?.status
  function choose(id:string) {
    if(id===selected)return
    setSelected(id);setValue('');setVerified(false);setNotice('');setResult(null)
  }
  function refresh() {setError('');setResult(null);setLoading(true);setRevision(n=>n+1)}
  async function submit(event:FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if(!zone||!valid||busy)return
    setBusy(true);setError('');setNotice('')
    try {
      const saved=await recordObservation(zone,occupied,verified)
      setValue('');setVerified(false)
      setNotice('Verified count recorded at '+time(saved.observedAt)+'.')
      refresh()
    } catch(e) {setError(e instanceof Error?e.message:'Observation was not confirmed.')}
    finally {setBusy(false)}
  }
  return <div className="pf-page">
    <header className="pf-header"><div><h1>Parking Availability Forecast</h1><p>Campus parking forecasts, capacity planning and verified occupancy.</p></div>
      <button onClick={refresh} disabled={busy||loading}>Refresh</button></header>
    {error && <div className="pf-alert" role="alert">{error}</div>}
    {notice && <div className="pf-success" role="status">{notice}</div>}
    <section className="pf-zones" aria-label="Select parking zone">
      {zones.map(z=><button type="button" key={z.id} onClick={()=>choose(z.id)} disabled={busy} aria-pressed={selected===z.id} className={selected===z.id?'pf-selected':''}>
        <strong>{z.name}</strong><span>{z.capacity} configured usable spaces</span>
        <small>{z.latest ? z.observationCount+' verified observations' : 'No verified measurements'}</small>
      </button>)}
    </section>
    {loading && <p role="status">Loading parking forecast…</p>}
    {zone && <PlanningForecastPanel key={zone.id} zone={zone}/>}
    {zone && <div className="pf-grid">
      <section className="pf-card"><h2>Verified live occupancy</h2>
        <p className="pf-muted">Latest verified physical count</p>
        {zone.latest ? <><div className="pf-big">{zone.latest.occupied} / {zone.latest.capacity}</div>
          <p>{zone.latest.capacity-zone.latest.occupied} available at observation time</p><small>{time(zone.latest.observedAt)} (Cairo)</small></>:
          <><div className="pf-big">—</div><p>Availability unknown</p></>}
        <h3>Observation-based forecast</h3>
        {estimates ? <><div className="pf-estimates">
          {[...estimates].sort((a,b)=>a.horizonMinutes-b.horizonMinutes).map(e=><div key={e.horizonMinutes}><span>{e.horizonMinutes} minutes</span><strong>{e.availableSpaces}</strong><small>estimated free spaces · {time(e.targetAt)}</small></div>)}
        </div><p className="pf-muted">As of {time(result!.prediction!.asOf)}. Historical lag coverage: yesterday {result!.prediction!.dailyLagAvailable?'available':'missing'}, last week {result!.prediction!.weeklyLagAvailable?'available':'missing'}.</p></>:
        <p className="pf-empty">{displayStatus ? messages[displayStatus] ?? 'Forecast unavailable.' : 'Waiting for verified forecast status.'}</p>}
      </section>
      <section className="pf-card"><details className="pf-record"><summary>Record verified occupancy</summary>
        <p>Only submit a real physical count of occupied usable marked spaces for this entire zone. This creates a timestamped historical observation, not individual space measurements.</p>
        <form onSubmit={e=>void submit(e)}>
          <label htmlFor="pf-occupied">Occupied spaces (0–{zone.capacity})</label>
          <input id="pf-occupied" type="number" min={0} max={zone.capacity} step={1} required value={value} onChange={e=>setValue(e.target.value)} disabled={busy}/>
          <label className="pf-check"><input type="checkbox" checked={verified} onChange={e=>setVerified(e.target.checked)} disabled={busy}/>I physically verified the occupied count and usable capacity for this zone just now.</label>
          <button type="submit" disabled={!valid||busy||loading}>{busy?'Saving…':'Record verified observation'}</button>
          <small>At least five minutes between observations. A count is not generated automatically.</small>
        </form>
      </details></section>
    </div>}
    <section className="pf-card pf-evidence"><h2>Model evaluation</h2><p>External historical hold-out benchmark. Mean absolute error (pp); lower is better. Not measured campus accuracy.</p>
      <div className="pf-eval-grid">
        {[{label:'30 minutes',model:1.6056,base:3.6469},{label:'60 minutes',model:2.8308,base:6.9814}].map(m=><div className="pf-eval-card" key={m.label}>
          <strong>{m.label}</strong><span>Forecast model · {m.model.toFixed(4)} pp</span><div className="pf-eval-track"><i style={{width:(m.model/7*100)+'%'}}/></div>
          <span>Persistence baseline · {m.base.toFixed(4)} pp</span><div className="pf-eval-track pf-eval-baseline"><i style={{width:(m.base/7*100)+'%'}}/></div>
          <small>{((1-m.model/m.base)*100).toFixed(1)}% lower error</small></div>)}
      </div>
    </section>
  </div>
}
