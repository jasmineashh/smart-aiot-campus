import { useState } from 'react'
import type { ForecastZone } from '../../services/parkingForecastService'
import { planningProfiles } from '../../services/parkingPlanningProfiles'

const days=['Monday','Tuesday','Wednesday','Thursday','Friday','Saturday','Sunday']
export default function PlanningForecastPanel({zone}:{zone:ForecastZone}) {
  const [day,setDay]=useState(()=>new Intl.DateTimeFormat('en-GB',{weekday:'long',timeZone:'Africa/Cairo'}).format(new Date()))
  const [horizon,setHorizon]=useState<30|60>(30)
  const [selectedTime,setSelectedTime]=useState('12:00')
  const profile=planningProfiles.find(p=>p.capacity===zone.capacity&&p.day===day)
  const field=horizon===30?'available30':'available60'
  const point=profile?.points.find(p=>p.time===selectedTime)
  const available=point?.[field]??null
  const busy=available===null?null:zone.capacity-available
  const pct=available===null||zone.capacity<=0?null:100*available/zone.capacity
  const peak=profile?.points.reduce<number|null>((min,p)=>{
    const value=p[field]
    return value===null?min:min===null?value:Math.min(min,value)
  },null)??null
  return <section className="pf-card pf-planning" aria-label="Capacity-adjusted parking planning estimates">
    <div className="pf-plan-head">
      <div><h2>{zone.name} — Planning forecast</h2><p className="pf-muted">Model-based estimates for a typical day. Not live occupancy.</p></div>
      <span className="pf-plan-badge">Planning estimate</span>
    </div>
    <div className="pf-plan-controls">
      <label>Day<select value={day} onChange={e=>setDay(e.target.value)}>{days.map(d=><option key={d}>{d}</option>)}</select></label>
      <div className="pf-horizons" aria-label="Prediction horizon">
        <button type="button" aria-pressed={horizon===30} onClick={()=>setHorizon(30)}>30 min</button>
        <button type="button" aria-pressed={horizon===60} onClick={()=>setHorizon(60)}>60 min</button>
      </div>
      <label>Target time<select value={selectedTime} onChange={e=>setSelectedTime(e.target.value)}>
        {(profile?.points??[{time:'12:00'}]).map(p=><option key={p.time}>{p.time}</option>)}
      </select></label>
    </div>
    {!profile ? <p className="pf-empty">No reference profile generated for this configured capacity yet.</p> : <>
      <div className="pf-plan-kpis">
        <div><span>Configured capacity</span><strong>{zone.capacity}</strong><small>Campus parking spaces</small></div>
        <div className="pf-green"><span>Estimated available</span><strong>{available??'—'}</strong><small>{day}, {selectedTime}</small></div>
        <div className="pf-blue"><span>Estimated occupied</span><strong>{busy??'—'}</strong><small>{horizon}-minute model</small></div>
        <div><span>Lowest estimated availability</span><strong>{peak??'—'}</strong><small>Across charted target times</small></div>
      </div>
      <div className="pf-chart-head"><h3>Estimated available spaces by time</h3><span>{day} · Cairo time</span></div>
      <div className="pf-chart-scroll">
        <div className="pf-chart">
          <div className="pf-chart-axis"><span>{zone.capacity}</span><span>{Math.round(zone.capacity*.75)}</span><span>{Math.round(zone.capacity*.5)}</span><span>{Math.round(zone.capacity*.25)}</span><span>0</span></div>
          <div className="pf-chart-bars">
            {profile.points.map(p=>{
              const n=p[field], chosen=p.time===selectedTime
              return <button type="button" key={p.time} className={'pf-chart-col'+(chosen?' pf-chart-chosen':'')} onClick={()=>setSelectedTime(p.time)} aria-label={p.time+': '+(n===null?'not estimated':n+' estimated available spaces')} aria-pressed={chosen} title={p.time+': '+(n===null?'No estimate':n+' estimated free')}>
                <div className="pf-bar-area">
                  {n===null?<span className="pf-bar-missing">—</span>:<span className={'pf-chart-bar'+(n===0?' pf-zero':'')} style={{height:100*n/zone.capacity+'%'}}/>}
                </div>
                <span className="pf-bar-time">{p.time}</span>
              </button>
            })}
          </div>
        </div>
      </div>
      <div className="pf-breakdown"><div><strong>Estimated occupancy at {selectedTime}</strong><span>{pct===null?'Unavailable':Math.round(100-pct)+'% occupied'}</span></div>
        {pct!==null?<div className="pf-stacked" role="img" aria-label={available+' estimated available and '+busy+' estimated occupied'}><span style={{width:(100-pct)+'%'}}/><span style={{width:pct+'%'}}/></div>:<div className="pf-empty">No reference estimate at this time.</div>}
        <div className="pf-legend"><span><i className="pf-legend-blue"/> Estimated occupied</span><span><i className="pf-legend-green"/> Estimated available</span></div>
      </div>
      <details className="pf-data-table"><summary>View estimated values</summary><table><thead><tr><th>Time</th><th>30-minute estimate</th><th>60-minute estimate</th></tr></thead><tbody>{profile.points.map(p=><tr key={p.time}><td>{p.time}</td><td>{p.available30??'—'}</td><td>{p.available60??'—'}</td></tr>)}</tbody></table></details>
    </>}
    <p className="pf-plan-footnote">Historical reference model adapted to this zone's configured capacity. Local accuracy is unvalidated. Values are planning estimates, not sensor readings, actual availability or reservations.</p>
  </section>
}
