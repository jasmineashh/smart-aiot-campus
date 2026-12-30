import { useCallback, useState, type ReactNode } from 'react'
import { irrigationService } from '../../services/irrigationService'
import {
  workflowService,
  type IrrigationMode,
  type WorkTask,
  type ZoneOverview,
} from '../../services/irrigationWorkflowService'
import { Empty, Heading, Icon, Load, type SymbolName } from './IrrigationUI'
import { issue, useResource, when } from './dashboardData'

type TaskList = ReturnType<typeof useResource<WorkTask[]>>
type Zone = { zone: ZoneOverview }

export function ZonePicker({
  zones,
  code,
  select,
}: {
  zones: ZoneOverview[]
  code: string
  select: (code: string) => void
}) {
  return (
    <label className="ir-picker">
      <Icon name="pin" />
      <select aria-label="Irrigation zone" value={code} onChange={(e) => select(e.target.value)}>
        {zones.map((z) => (
          <option key={z.code} value={z.code}>
            {z.name}
            {z.code === 'IRRIGATION-DEMO' && ' (demo)'}
          </option>
        ))}
      </select>
    </label>
  )
}

const number = (value: number | null, unit: string) =>
  value == null ? null : value.toLocaleString('en-GB', { maximumFractionDigits: 2 }) + unit
const sourceName = (source: string | null) => {
  if (source === 'SIMULATOR') return 'Simulated'
  if (source === 'LEGACY_IMPORT') return 'Legacy import'
  return source || 'Unknown source'
}
function Sensors({ zone: z }: Zone) {
  const metrics: [SymbolName, string, string | null][] = [
    ['drop', 'Soil moisture', number(z.soilMoisturePct, '%')],
    ['temperature', 'Temperature', number(z.temperatureC, ' °C')],
    ['humidity', 'Air humidity', number(z.humidityPct, '%')],
    ['rain', 'Rain sensor', z.rainStatus],
    ['sun', 'Light sensor', z.lightStatus],
  ]
  return (
    <section>
      <div className="ir-line ir-block-title">
        <h2>Sensor readings</h2>
        <small>Last stored values</small>
      </div>
      <div className="ir-metrics">
        {metrics.map(([icon, title, value]) => {
          const light = icon === 'sun'
          const source = light ? z.lightSource : z.sensorSource
          const at = light ? z.lightAt : z.sensorRecordedAt
          return (
            <article key={icon} className="ir-card ir-metric">
              <div className="ir-metric-label">
                <span className={'ir-symbol ir-' + icon}>
                  <Icon name={icon} size={20} />
                </span>
                {title}
              </div>
              <strong>{value || '—'}</strong>
              <small>{value ? sourceName(source) : 'No reading'}</small>
              {value && (
                <small>
                  {light ? 'Received ' : ''}
                  {when(at)}
                </small>
              )}
            </article>
          )
        })}
      </div>
    </section>
  )
}

function Tank({ zone: z }: Zone) {
  const level = z.tankLevelPct
  return (
    <section className="ir-card">
      <Heading title="Water tank" icon="tank">
        <span className="ir-tag">Ultrasonic</span>
      </Heading>
      <div className="ir-tank-layout">
        <div className="ir-scale" aria-hidden="true">
          <div className="ir-cylinder">
            {level != null && <div className="ir-fill" style={{ height: level + '%' }} />}
            {level == null && <Icon name="drop" size={32} />}
          </div>
          <div className="ir-ticks">
            <span>100%</span>
            <span>75%</span>
            <span>50%</span>
            <span>25%</span>
            <span>0%</span>
          </div>
        </div>
        <div className="ir-stack">
          <strong className="ir-value">{number(level, '%') ?? '—'}</strong>
          <b>{z.tankName || 'No tank configured'}</b>
          <p>
            {level == null
              ? 'Level unavailable until a tank sensor supplies a reading.'
              : sourceName(z.tankSource) + ' · ' + when(z.tankRecordedAt)}
          </p>
          {z.tankCapacityLiters != null && (
            <small>
              {number(z.tankEstimatedLiters, ' L') ?? 'Unknown volume'} / {number(z.tankCapacityLiters, ' L')}
            </small>
          )}
        </div>
      </div>
    </section>
  )
}

const modes: [IrrigationMode, string][] = [
  ['MANUAL', 'Manual'],
  ['AUTO', 'Automatic'],
  ['SCHEDULED', 'Scheduled'],
]
function Pump({ zone, refresh }: Zone & { refresh: () => void }) {
  const [pending, setPending] = useState<IrrigationMode | null>(null)
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState('')
  const [error, setError] = useState('')
  const mode = pending ?? zone.mode
  async function save() {
    setBusy(true)
    setError('')
    setMessage('')
    try {
      await workflowService.mode(zone.code, mode)
      setMessage('Mode saved. Physical control remains disabled.')
      setPending(null)
      refresh()
    } catch (e) {
      setError(issue(e))
    } finally {
      setBusy(false)
    }
  }
  return (
    <section className="ir-card">
      <Heading title="Pump control" icon="pump">
        <span className="ir-tag ir-amber">Execution disabled</span>
      </Heading>
      <div className="ir-line ir-state">
        <span>Physical state</span>
        <b>Unknown</b>
      </div>
      {zone.pumpReportedAt && (
        <small>
          Last report · {zone.pumpReportedState} · {when(zone.pumpReportedAt)}
        </small>
      )}
      <div className="ir-line">
        <b>Operating mode</b>
        <button className="ir-link" disabled={busy || mode === zone.mode} onClick={save}>
          {busy ? 'Saving…' : 'Save mode'}
        </button>
      </div>
      <div className="ir-segments" role="group" aria-label="Operating mode">
        {modes.map(([id, label]) => (
          <button
            key={id}
            aria-pressed={mode === id}
            disabled={busy}
            onClick={() => {
              setPending(id)
              setMessage('')
            }}
          >
            {label}
          </button>
        ))}
      </div>
      <p className="ir-hint">
        {mode === 'SCHEDULED' ? zone.scheduleCount + ' enabled schedules. ' : ''}Settings only. Pump commands
        are unavailable.
      </p>
      <div className="ir-actions">
        <button className="ir-btn" disabled>
          Start pump
        </button>
        <button className="ir-btn" disabled>
          Stop pump
        </button>
      </div>
      {error && (
        <p className="ir-error" role="alert">
          {error}
        </p>
      )}
      {message && <p role="status">{message}</p>}
    </section>
  )
}

export function Overview({
  zone,
  picker,
  checked,
  refresh,
  tasks,
  go,
}: Zone & {
  picker: ReactNode
  checked: string
  refresh: () => void
  tasks: TaskList
  go: (tab: 'tasks' | 'camera') => void
}) {
  const demo = zone.code === 'IRRIGATION-DEMO'
  return (
    <div className="ir-grid">
      <div className="ir-landscape">
        <div className="ir-line">
          <span className="ir-kicker">Selected zone</span>
          {demo && <span className="ir-tag ir-amber">Demo only</span>}
        </div>
        {picker}
        <div className="ir-context">
          <span>
            {zone.deviceCount} registered active {zone.deviceCount === 1 ? 'device' : 'devices'}
          </span>
          <span>Checked {checked} Cairo</span>
        </div>
      </div>
      <Sensors zone={zone} />
      <div className="ir-pair">
        <Tank zone={zone} />
        <Pump zone={zone} refresh={refresh} />
      </div>
      <div className="ir-pair">
        <section className="ir-card">
          <Heading icon="tasks" title="Active tasks">
            <button className="ir-link" onClick={() => go('tasks')}>
              All tasks <Icon name="arrow" size={14} />
            </button>
          </Heading>
          <Load resource={tasks}>
            {(rows) => {
              const relevant = rows.filter((t) => t.zoneCode === zone.code && t.status !== 'Completed')
              return relevant.length ? (
                relevant.slice(0, 3).map((t) => (
                  <div className="ir-row" key={t.id}>
                    <b>{t.title}</b>
                    <small>{t.status}</small>
                  </div>
                ))
              ) : (
                <p className="ir-hint">No active tasks for this zone.</p>
              )
            }}
          </Load>
        </section>
        <section className="ir-card">
          <Heading icon="camera" title="Camera & AI">
            <button className="ir-link" onClick={() => go('camera')}>
              View section <Icon name="arrow" size={14} />
            </button>
          </Heading>
          <p className="ir-hint">
            {zone.cameraCount ? 'Streaming is unavailable.' : 'No active camera registered for this zone.'}
          </p>
        </section>
      </div>
    </div>
  )
}

export function Alerts() {
  const alerts = useResource(workflowService.alerts)
  const [resolved, setResolved] = useState(false)
  return (
    <section className="ir-card">
      <Heading title="System alerts" icon="bell">
        <button className="ir-link" onClick={alerts.refresh}>
          Refresh alerts
        </button>
      </Heading>
      <p className="ir-hint">All zones · Stored alerts only. Automatic detection is unavailable.</p>
      <div className="ir-segments">
        <button aria-pressed={!resolved} onClick={() => setResolved(false)}>
          Active
        </button>
        <button aria-pressed={resolved} onClick={() => setResolved(true)}>
          Resolved
        </button>
      </div>
      <Load resource={alerts}>
        {(rows) => {
          const list = rows.filter((a) => (a.status === 'RESOLVED') === resolved)
          return list.length ? (
            list.map((a) => (
              <div key={a.id} className="ir-row">
                <div>
                  <b>{a.message}</b>
                  <small>
                    {a.zoneCode || 'System'} · {when(a.createdAt)}
                  </small>
                </div>
                <span className="ir-tag">
                  {a.severity} · {a.status}
                </span>
              </div>
            ))
          ) : (
            <Empty icon="bell" title="No matching alerts on record" />
          )
        }}
      </Load>
    </section>
  )
}

export function History({ zone, tasks, admin }: Zone & { tasks: TaskList; admin: boolean }) {
  const readings = useResource(useCallback(() => irrigationService.getReadings(zone.code), [zone.code]))
  return (
    <div className="ir-grid">
      <section className="ir-card">
        <Heading title="Sensor history" icon="history">
          <button className="ir-link" onClick={readings.refresh}>
            Refresh readings
          </button>
        </Heading>
        <Load resource={readings}>
          {(rows) =>
            rows.length ? (
              <div className="ir-scroll">
                <table>
                  <thead>
                    <tr>
                      {[
                        'Measured · Cairo',
                        'Received · Cairo',
                        'Source',
                        'Soil',
                        'Temp',
                        'Humidity',
                        'Rain',
                        'Light',
                      ].map((t) => (
                        <th key={t}>{t}</th>
                      ))}
                    </tr>
                  </thead>
                  <tbody>
                    {rows.map((r) => (
                      <tr key={r.id}>
                        <td>{when(r.recordedAt)}</td>
                        <td>{when(r.receivedAt)}</td>
                        <td>{sourceName(r.source)}</td>
                        <td>{number(r.soilMoisturePct, '%') ?? '—'}</td>
                        <td>{number(r.temperatureC, ' °C') ?? '—'}</td>
                        <td>{number(r.humidityPct, '%') ?? '—'}</td>
                        <td>{r.rainStatus ?? '—'}</td>
                        <td>{r.lightStatus ?? '—'}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            ) : (
              <Empty icon="history" title="No stored readings for this zone" />
            )
          }
        </Load>
      </section>
      <section className="ir-card">
        <Heading title={admin ? 'Task activity' : 'My task activity'} icon="tasks" />
        <p className="ir-hint">
          All zones · Assignment and completion events only. A full system audit log is unavailable.
        </p>
        <Load resource={tasks}>
          {(rows) =>
            rows.length ? (
              rows
                .flatMap((t) => [
                  { task: t, action: 'Assigned', at: t.createdAt },
                  ...(t.completedAt ? [{ task: t, action: 'Completed', at: t.completedAt }] : []),
                ])
                .sort((a, b) => Date.parse(b.at) - Date.parse(a.at))
                .map(({ task, action, at }) => (
                  <div className="ir-row" key={task.id + action}>
                    <div>
                      <b>{task.title}</b>
                      <small>
                        {task.zoneName || task.location} · {task.assignedStaffName}
                      </small>
                    </div>
                    <div>
                      {action}
                      <small>{when(at)}</small>
                    </div>
                  </div>
                ))
            ) : (
              <Empty title="No task activity" />
            )
          }
        </Load>
      </section>
    </div>
  )
}
