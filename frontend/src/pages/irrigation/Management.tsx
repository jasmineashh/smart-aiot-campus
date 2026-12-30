import { useState, type FormEvent } from 'react'
import { workflowService, type ZoneOverview } from '../../services/irrigationWorkflowService'
import { days, issue, useResource, when } from './dashboardData'
import { Empty, Heading, Load } from './IrrigationUI'

type SettingsProps = { zone: ZoneOverview; refresh: () => void }

function Devices() {
  const devices = useResource(workflowService.devices)
  return (
    <>
      <Heading icon="settings" title="Manage devices">
        <span className="ir-tag">Read only</span>
      </Heading>
      <p className="ir-hint">
        Registration and calibration are unavailable. Registry status does not confirm a live connection.
      </p>
      <Load resource={devices}>
        {(rows) =>
          rows.length ? (
            rows.map((d) => (
              <div className="ir-row" key={d.code}>
                <div>
                  <b>{d.name}</b>
                  <small>
                    {d.type} · {d.code} · {d.zoneName || 'Unassigned'}
                  </small>
                </div>
                <div>
                  {d.active ? 'Registered' : 'Inactive'}
                  <small>{d.lastSeenAt ? 'Last seen ' + when(d.lastSeenAt) : 'No heartbeat recorded'}</small>
                </div>
              </div>
            ))
          ) : (
            <Empty title="No devices registered" />
          )
        }
      </Load>
    </>
  )
}

function Thresholds({ zone, refresh }: SettingsProps) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [saved, setSaved] = useState(false)
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const values = new FormData(event.currentTarget)
    setBusy(true)
    setError('')
    setSaved(false)
    try {
      await workflowService.thresholds(zone.code, Number(values.get('soil')), Number(values.get('tank')))
      setSaved(true)
      refresh()
    } catch (e) {
      setError(issue(e))
    } finally {
      setBusy(false)
    }
  }
  return (
    <>
      <Heading title="Automation & thresholds" icon="settings" />
      <p className="ir-hint">Stored settings for {zone.name}. Automatic execution is disabled.</p>
      <form className="ir-form" onSubmit={submit} onChange={() => setSaved(false)}>
        <label>
          Soil start threshold (%)
          <input
            type="number"
            required
            min={0}
            max={100}
            step="0.01"
            name="soil"
            defaultValue={zone.soilThresholdPct}
          />
        </label>
        <label>
          Minimum tank level (%)
          <input
            type="number"
            required
            min={0}
            max={100}
            step="0.01"
            name="tank"
            defaultValue={zone.minimumTankPct}
          />
        </label>
        <button className="ir-btn ir-primary" disabled={busy}>
          {busy ? 'Saving…' : 'Save thresholds'}
        </button>
      </form>
      {error && (
        <p role="alert" className="ir-error">
          {error}
        </p>
      )}
      {saved && (
        <p className="ir-success" role="status">
          Thresholds saved.
        </p>
      )}
      <p className="ir-hint">
        Additional stop, refill, rain and climate rules are unavailable until calibration and automation are
        implemented.
      </p>
    </>
  )
}

function Schedules({ zone, refresh }: SettingsProps) {
  const schedules = useResource(workflowService.schedules)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')
  async function save(action: () => Promise<unknown>, result: string) {
    setBusy(true)
    setError('')
    setMessage('')
    try {
      await action()
      setMessage(result)
      schedules.refresh()
      refresh()
    } catch (e) {
      setError(issue(e))
    } finally {
      setBusy(false)
    }
  }
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = event.currentTarget
    const values = new FormData(form)
    const weekdays = values.getAll('days').map(Number)
    if (!weekdays.length) {
      setError('Select at least one day.')
      return
    }
    void save(async () => {
      await workflowService.createSchedule(
        zone.code,
        String(values.get('label')).trim(),
        String(values.get('time')),
        weekdays,
        Number(values.get('duration')),
      )
      form.reset()
    }, 'Schedule saved. Physical execution is disabled.')
  }
  return (
    <>
      <Heading title="Irrigation schedules" icon="calendar" />
      <p className="ir-hint">{zone.name} · Cairo time · Configuration only. No watering commands will run.</p>
      <form onSubmit={submit} className="ir-form">
        <label className="ir-wide">
          Schedule name
          <input required name="label" maxLength={150} placeholder="Morning watering" />
        </label>
        <label>
          Start time
          <input name="time" required type="time" />
        </label>
        <label>
          Duration (minutes)
          <input required name="duration" type="number" min={1} max={120} />
        </label>
        <fieldset className="ir-wide">
          <legend>Repeat on</legend>
          <div className="ir-actions">
            {days.map((d, i) => (
              <label key={d}>
                <input type="checkbox" name="days" value={i + 1} />
                {d}
              </label>
            ))}
          </div>
        </fieldset>
        <button className="ir-btn ir-primary" disabled={busy || !zone.canSchedule}>
          Save schedule
        </button>
      </form>
      {!zone.canSchedule && (
        <p className="ir-hint">
          Schedule creation requires an active irrigation pump or valve for this zone.
        </p>
      )}
      {error && (
        <p className="ir-error" role="alert">
          {error}
        </p>
      )}
      {message && (
        <p className="ir-success" role="status">
          {message}
        </p>
      )}
      <Load resource={schedules}>
        {(rows) => {
          const list = rows.filter((s) => s.zoneCode === zone.code)
          return list.length ? (
            list.map((s) => (
              <div className="ir-row" key={s.id}>
                <div>
                  <b>{s.label}</b>
                  <small>
                    {s.localTime} · {s.durationMinutes} min · {s.days.map((n) => days[n - 1]).join(', ')}
                  </small>
                </div>
                {s.enabled ? (
                  <button
                    disabled={busy}
                    className="ir-btn"
                    onClick={() => save(() => workflowService.disableSchedule(s.id), 'Schedule disabled.')}
                  >
                    Disable
                  </button>
                ) : (
                  <span className="ir-tag">Disabled</span>
                )}
              </div>
            ))
          ) : (
            <Empty title="No saved schedules for this zone" icon="calendar" />
          )
        }}
      </Load>
    </>
  )
}

const tabs = ['Zones', 'Devices', 'Automation & thresholds', 'Irrigation schedules', 'Weekly tasks'] as const
export default function Management({
  zone,
  zones,
  refresh,
  select,
}: SettingsProps & { zones: ZoneOverview[]; select: (code: string) => void }) {
  const [page, setPage] = useState<(typeof tabs)[number]>('Zones')
  return (
    <div className="ir-grid">
      <div className="ir-actions">
        {tabs.map((t) => (
          <button
            key={t}
            className={'ir-btn' + (page === t ? ' ir-primary' : '')}
            aria-pressed={page === t}
            onClick={() => setPage(t)}
          >
            {t}
          </button>
        ))}
      </div>
      <section className="ir-card">
        {page === 'Zones' && (
          <>
            <Heading title="Manage zones" icon="pin">
              <span className="ir-tag">Read only</span>
            </Heading>
            <p className="ir-hint">
              Active zones only. Creating, editing and deactivating zones are unavailable.
            </p>
            {zones.map((z) => (
              <div className="ir-row" key={z.code}>
                <div>
                  <b>{z.name}</b>
                  <small>
                    {z.code} · {z.deviceCount} active devices
                  </small>
                </div>
                {zone.code === z.code ? (
                  <span className="ir-tag">Selected</span>
                ) : (
                  <button className="ir-link" onClick={() => select(z.code)}>
                    Select zone
                  </button>
                )}
              </div>
            ))}
          </>
        )}
        {page === 'Devices' && <Devices />}
        {page === 'Automation & thresholds' && <Thresholds key={zone.code} zone={zone} refresh={refresh} />}
        {page === 'Irrigation schedules' && <Schedules key={zone.code} zone={zone} refresh={refresh} />}
        {page === 'Weekly tasks' && (
          <Empty icon="calendar" title="Weekly tasks unavailable">
            Recurring assignments are not enabled. Use Team tasks to create a one-time assignment.
          </Empty>
        )}
      </section>
    </div>
  )
}
