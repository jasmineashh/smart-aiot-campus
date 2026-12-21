import PlantIssueReports from './PlantIssueReports'
import { useCallback, useEffect, useMemo, useState } from 'react'
import { irrigationService, type IrrigationZone, type SensorReading } from '../../services/irrigationService'
import './IrrigationPage.css'

interface Props {
  onBack: () => void
  canSimulate: boolean
}

const showNumber = (value: number | null | undefined, suffix = '') =>
  value == null ? '—' : `${Number(value).toFixed(1)}${suffix}`

function displayDate(value: string | null): string {
  if (!value) return 'Unknown'
  const timestamp = Date.parse(value)
  return Number.isNaN(timestamp) ? 'Unknown' : new Date(timestamp).toLocaleString()
}

export default function IrrigationPage({ onBack, canSimulate }: Props) {
  const [zones, setZones] = useState<IrrigationZone[]>([])
  const [zoneCode, setZoneCode] = useState('IRRIGATION-DEMO')
  const [readings, setReadings] = useState<SensorReading[]>([])
  const [loading, setLoading] = useState(true)
  const [refreshing, setRefreshing] = useState(false)
  const [posting, setPosting] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [showDevTools, setShowDevTools] = useState(false)

  const load = useCallback(async (signal?: AbortSignal) => {
    try {
      setRefreshing(true)
      const [zoneData, sensorData] = await Promise.all([
        irrigationService.getZones(signal),
        irrigationService.getReadings(zoneCode, 24, signal),
      ])
      if (signal?.aborted) return
      setZones(zoneData)
      setReadings(sensorData)
      setError(null)
    } catch (reason) {
      if (signal?.aborted) return
      setError(reason instanceof Error ? reason.message : 'Unable to load irrigation data.')
    } finally {
      if (!signal?.aborted) {
        setLoading(false)
        setRefreshing(false)
      }
    }
  }, [zoneCode])

  useEffect(() => {
    const controller = new AbortController()
    void load(controller.signal)
    const interval = window.setInterval(() => { void load(controller.signal) }, 30000)
    return () => { controller.abort(); window.clearInterval(interval) }
  }, [load])

  const latest = readings[0] ?? null
  const history = useMemo(() => [...readings].reverse().slice(-16), [readings])
  const isSimulated = latest?.source !== 'ESP32'
  const moisture = latest?.soilMoisturePct ?? null
  const moistureState = moisture == null ? 'No reading' : moisture < 25 ? 'Dry' : moisture > 75 ? 'Wet' : 'In range'
  const zoneName = zones.find((zone) => zone.code === zoneCode)?.name ?? zoneCode
  const maxTemperature = Math.max(35, ...history.map((reading) => reading.temperatureC ?? 0))

  async function addDemo() {
    setPosting(true)
    try {
      await irrigationService.addDemoReading(zoneCode)
      await load()
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'Could not insert sample data.')
    } finally {
      setPosting(false)
    }
  }

  return (
    <section className="irrigation-page" aria-label="Smart Irrigation dashboard">
      <header className="irrigation-heading">
        <div>
          <button className="irrigation-back" type="button" onClick={onBack}>← Campus overview</button>
          <p className="irrigation-eyebrow">SMART CAMPUS / AGRICULTURE SYSTEM</p>
          <h1>Smart Irrigation</h1>
          <p>Monitor environmental conditions and irrigation readiness from the shared campus database.</p>
        </div>
        <div className="irrigation-actions">
          <label htmlFor="irrigation-zone">Zone</label>
          <select id="irrigation-zone" value={zoneCode} onChange={(event) => setZoneCode(event.target.value)}>
            {(zones.length ? zones : [{ code: zoneCode, name: zoneCode }]).map((zone) => (
              <option key={zone.code} value={zone.code}>{zone.name}</option>
            ))}
          </select>
          <button type="button" onClick={() => void load()} disabled={refreshing}>
            {refreshing ? 'Refreshing…' : 'Refresh data'}
          </button>
        </div>
      </header>

      {error && <div className="irrigation-error" role="alert">{error}</div>}

      <div className="irrigation-statusline">
        <span className="irrigation-dot" aria-hidden="true" />
        {loading ? 'Loading…' : readings.length ? `Latest database reading · ${displayDate(latest?.receivedAt ?? null)}` : 'No readings for this zone'}
        <span className="irrigation-source">{latest ? `Source: ${latest.source}` : 'Awaiting data'}</span>
      </div>

      {latest && isSimulated && (
        <div className="irrigation-notice">Demo / imported data — not a live ESP32 sensor feed. Values are for integration testing only.</div>
      )}

      <div className="irrigation-metrics">
        <article className="irrigation-metric"><span>Soil moisture</span><strong>{showNumber(latest?.soilMoisturePct, '%')}</strong><small>{moistureState}</small><div className="irrigation-meter"><i style={{ width: `${Math.max(0, Math.min(100, moisture ?? 0))}%` }} /></div></article>
        <article className="irrigation-metric"><span>Temperature</span><strong>{showNumber(latest?.temperatureC, '°C')}</strong><small>Ambient air</small></article>
        <article className="irrigation-metric"><span>Humidity</span><strong>{showNumber(latest?.humidityPct, '%')}</strong><small>Relative humidity</small></article>
        <article className="irrigation-metric"><span>Rain / Light</span><strong className="irrigation-small-value">{latest?.rainStatus || '—'}</strong><small>{latest?.lightStatus || 'Light sensor pending'}</small></article>
      </div>

      <div className="irrigation-layout">
        <article className="irrigation-panel irrigation-chart-panel">
          <div className="irrigation-panel-header"><div><h2>Recent temperature readings</h2><p>Last {history.length} stored observations · Celsius</p></div><span className="irrigation-tag">Neon PostgreSQL</span></div>
          {history.length ? (
            <div className="irrigation-bars" role="img" aria-label="Temperature history as a bar chart">
              {history.map((reading) => <div key={reading.id} className="irrigation-bar-wrap" title={`#${reading.id}: ${showNumber(reading.temperatureC, '°C')} · ${displayDate(reading.receivedAt)}`}><div className="irrigation-bar" style={{ height: `${Math.max(4, ((reading.temperatureC ?? 0) / maxTemperature) * 100)}%` }} /></div>)}
            </div>
          ) : <div className="irrigation-empty">No measurements recorded yet.</div>}
        </article>

        <article className="irrigation-panel">
          <div className="irrigation-panel-header"><div><h2>System readiness</h2><p>{zoneName}</p></div></div>
          <div className="irrigation-device"><div><strong>Sensor ingestion</strong><span>GET and POST API implemented</span></div><span className="irrigation-state">Ready for testing</span></div>
          <div className="irrigation-device"><div><strong>Water tank / ultrasonic</strong><span>Database tables prepared</span></div><span className="irrigation-pending">Hardware pending</span></div>
          <div className="irrigation-device"><div><strong>Pump control</strong><span>No live device connected</span></div><span className="irrigation-pending">Disabled</span></div>
          <div className="irrigation-device"><div><strong>AI plant camera</strong><span>Image and prediction schema prepared</span></div><span className="irrigation-pending">Model pending</span></div>
        </article>
      </div>

      <article className="irrigation-panel irrigation-history">
        <div className="irrigation-panel-header"><div><h2>Sensor history</h2><p>Real rows returned by the ASP.NET Core API</p></div></div>
        <div className="irrigation-table-scroll"><table><thead><tr><th>ID</th><th>Received</th><th>Temp</th><th>Humidity</th><th>Soil</th><th>Source</th></tr></thead><tbody>
          {readings.map((reading) => <tr key={reading.id}><td>#{reading.id}</td><td>{displayDate(reading.receivedAt)}</td><td>{showNumber(reading.temperatureC, '°C')}</td><td>{showNumber(reading.humidityPct, '%')}</td><td>{showNumber(reading.soilMoisturePct, '%')}</td><td><span className="irrigation-tag">{reading.source}</span></td></tr>)}
          {!readings.length && <tr><td colSpan={6}>No readings found.</td></tr>}
        </tbody></table></div>
      </article>

      {canSimulate && (
        <div className="irrigation-dev">
          <button type="button" className="irrigation-dev-toggle" onClick={() => setShowDevTools(!showDevTools)}>{showDevTools ? 'Hide' : 'Show'} admin development tools</button>
          {showDevTools && <div><p>Only available in development. This writes a row marked <code>SIMULATOR</code>; it does not control any pump or sensor.</p><button type="button" onClick={() => void addDemo()} disabled={posting}>{posting ? 'Saving…' : 'Add simulated sensor reading'}</button></div>}
        </div>
      )}
      <PlantIssueReports />
    </section>
  )
}
