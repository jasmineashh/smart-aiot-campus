import { useCallback, useEffect, useState, type FormEvent } from 'react'
import type { CampusUser } from '../../services/authService'
import PlantIssueReports from './PlantIssueReports'
import PlantAiSuggestion from './PlantAiSuggestion'
import { plantIssueService, type PlantAiSuggestion as AiSuggestion } from '../../services/plantIssueService'
import IrrigationDirectTaskForm from './IrrigationDirectTaskForm'
import {
  workflowService,
  type CareRequest,
  type IrrigationMode,
  type IrrigationSchedule,
  type IrrigationStaff,
  type PlantReportForAdmin,
  type TaskStatus,
  type WorkSource,
  type WorkTask,
  type ZoneOverview,
} from '../../services/irrigationWorkflowService'
import './IrrigationRolePortal.css'

type Props = { user: CampusUser; onBack: () => void }
const days = ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun']
const dateText = (value: string | null) => value ? new Date(value).toLocaleString() : 'No reading'
const valueText = (value: number | null, unit: string) => value == null ? 'No data' : `${value.toFixed(1)} ${unit}`

function Notice({ error, message }: { error: string; message: string }) {
  return <>
    {error && <p className="irx-error" role="alert">{error}</p>}
    {message && <p className="irx-success" role="status">{message}</p>}
  </>
}

function OfficeCarePanel() {
  const [items, setItems] = useState<CareRequest[]>([])
  const [location, setLocation] = useState('')
  const [service, setService] = useState('Watering')
  const [frequency, setFrequency] = useState('One time')
  const [weekday, setWeekday] = useState('1')
  const [notes, setNotes] = useState('')
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')

  const load = useCallback(async () => {
    try { setItems(await workflowService.careRequests()); setError('') }
    catch (e) { setError(e instanceof Error ? e.message : 'Unable to load office requests.') }
  }, [])
  useEffect(() => { void load() }, [load])

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault(); setLoading(true); setError(''); setMessage('')
    try {
      await workflowService.addCareRequest({
        location: location.trim(), service, frequency,
        weekday: frequency === 'Weekly' ? Number(weekday) : null, notes: notes.trim(),
      })
      setLocation(''); setNotes(''); setMessage('Office plant care request submitted to the administrator.')
      await load()
    } catch (e) { setError(e instanceof Error ? e.message : 'Unable to submit request.') }
    finally { setLoading(false) }
  }

  return <section className="irx-section" aria-label="Office plant care">
    <div className="irx-section-heading"><div><span className="irx-overline">PROFESSOR SERVICE</span><h2>Office Plant Care</h2><p>Request watering, fertilizing or a plant inspection for your office.</p></div></div>
    <div className="irx-two">
      <form className="irx-card irx-form" onSubmit={event => void submit(event)}>
        <h3>New care request</h3>
        <label>Office / Building location<input value={location} maxLength={120} minLength={3} required onChange={e => setLocation(e.target.value)} placeholder="e.g. Engineering Building, Room 204" /></label>
        <label>Service<select value={service} onChange={e => setService(e.target.value)}><option>Watering</option><option>Fertilizing</option><option>Plant Check</option></select></label>
        <label>Frequency<select value={frequency} onChange={e => setFrequency(e.target.value)}><option>One time</option><option>Weekly</option></select></label>
        {frequency === 'Weekly' && <label>Preferred day<select value={weekday} onChange={e => setWeekday(e.target.value)}>{days.map((day, i) => <option key={day} value={i + 1}>{day}</option>)}</select></label>}
        <label>Notes (optional)<textarea value={notes} maxLength={500} rows={3} onChange={e => setNotes(e.target.value)} placeholder="Number of pots, plant condition, instructions…" /></label>
        <button type="submit" disabled={loading || location.trim().length < 3}>{loading ? 'Sending…' : 'Send care request'}</button>
      </form>
      <div className="irx-card"><div className="irx-headerline"><h3>My office requests</h3><button className="irx-secondary" type="button" onClick={() => void load()}>Refresh</button></div>
        {!items.length ? <p className="irx-muted">No office care requests yet.</p> : items.map(item => <article className="irx-list-item" key={item.id}>
          <div className="irx-headerline"><strong>{item.service} · {item.location}</strong><span className="irx-pill">{item.status}</span></div>
          <small>{item.frequency}{item.weekday ? ` · ${days[item.weekday - 1]}` : ''} · {dateText(item.createdAt)}</small>
          {item.notes && <p>{item.notes}</p>}
        </article>)}
      </div>
    </div>
    <Notice error={error} message={message}/>
  </section>
}

function TaskBoard({ admin }: { admin: boolean }) {
  const [tasks, setTasks] = useState<WorkTask[]>([])
  const [reports, setReports] = useState<PlantReportForAdmin[]>([])
  const [care, setCare] = useState<CareRequest[]>([])
  const [staff, setStaff] = useState<IrrigationStaff[]>([])
  const [selectedSource, setSelectedSource] = useState('')
  const [selectedStaff, setSelectedStaff] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')
  // Optional plant-ai suggestions per plant issue report (reviewers only; empty when AI is off).
  const [aiByReport, setAiByReport] = useState<Record<string, AiSuggestion>>({})
  const [aiEnabled, setAiEnabled] = useState(false)

  const load = useCallback(async () => {
    try {
      const tasksResult = await workflowService.tasks()
      setTasks(tasksResult)
      void plantIssueService.list().then((rows) => {
        const byReport: Record<string, AiSuggestion> = {}
        for (const row of rows) if (row.ai) byReport[row.id] = row.ai
        setAiByReport(byReport)
      }).catch(() => { /* AI suggestions are optional; the task board works without them. */ })
      if (admin) {
        const [reportsResult, careResult, staffResult] = await Promise.all([
          workflowService.reports(), workflowService.careRequests(), workflowService.staff(),
        ])
        setReports(reportsResult); setCare(careResult); setStaff(staffResult)
        setSelectedStaff(prev => prev || staffResult[0]?.id || '')
      }
      setError('')
    } catch (e) { setError(e instanceof Error ? e.message : 'Could not load work orders.') }
  }, [admin])
  useEffect(() => { void load() }, [load])
  useEffect(() => {
    if (!admin) return
    void plantIssueService.aiEnabled().then(setAiEnabled).catch(() => setAiEnabled(false))
  }, [admin])

  function aiHint(reportId: string): string | null {
    const ai = aiByReport[reportId]
    if (!ai) return null
    if (ai.status === 'not_supported_plant') return 'AI: not a supported plant'
    if (ai.status === 'unsure_plant') return 'AI: unsure plant'
    return `AI: ${ai.plant} – ${(ai.symptom ?? 'unsure').replaceAll('_', ' ')}`
  }

  async function runAi(reportId: string) {
    setBusy(true); setError(''); setMessage('')
    try { await plantIssueService.diagnose(reportId); setMessage('AI suggestion updated.'); await load() }
    catch (e) { setError(e instanceof Error ? e.message : 'Unable to run the AI check.') }
    finally { setBusy(false) }
  }

  const alreadyAssigned = new Set(tasks.map(t => `${t.sourceType}|${t.sourceId}`))
  const candidates = admin ? [
    ...reports.filter(r => r.status !== 'Resolved' && !alreadyAssigned.has(`Plant Issue|${r.id}`)).map(r => ({
      id: `Plant Issue|${r.id}`,
      label: ['Plant issue', r.zoneName, r.location, r.requesterName, aiHint(r.id)].filter(Boolean).join(' · '),
    })),
    ...care.filter(c => c.status !== 'Completed' && c.status !== 'Rejected' && !alreadyAssigned.has(`Office Care|${c.id}`)).map(c => ({ id: `Office Care|${c.id}`, label: `${c.service} · ${c.location} · ${c.requesterName}` })),
  ] : []

  async function assign(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!selectedSource || !selectedStaff) { setError('Select a request and staff member.'); return }
    const [sourceType, sourceId] = selectedSource.split('|') as [WorkSource, string]
    setBusy(true); setError(''); setMessage('')
    try {
      await workflowService.assignTask(sourceType, sourceId, selectedStaff)
      setSelectedSource(''); setMessage('Task assigned successfully.'); await load()
    } catch (e) { setError(e instanceof Error ? e.message : 'Could not assign task.') }
    finally { setBusy(false) }
  }

  async function progress(task: WorkTask, status: TaskStatus) {
    setBusy(true); setError(''); setMessage('')
    try { await workflowService.taskStatus(task.id, status); setMessage(`Task moved to ${status === "Completed" ? "Resolved" : status}.`); await load() }
    catch (e) { setError(e instanceof Error ? e.message : 'Unable to update task.') }
    finally { setBusy(false) }
  }

  return <section className="irx-section" aria-label={admin ? 'Irrigation team assignment' : 'My irrigation tasks'}>
    <div className="irx-section-heading"><span className="irx-overline">{admin ? 'ADMINISTRATION' : 'GARDENER WORKSPACE'}</span><h2>{admin ? 'Care Requests & Task Assignment' : 'Incoming Reports & Tasks'}</h2><p>{admin ? 'Review campus reports, identify the requester, and assign care work.' : 'Plant issues and office care requests assigned to you. Start work and resolve them after finishing.'}</p></div>
    {admin && <div className="irx-card">
      <h3>Assign a task</h3>
      <form className="irx-assign" onSubmit={event => void assign(event)}>
        <label>Unassigned report or office request<select required value={selectedSource} onChange={e => setSelectedSource(e.target.value)}><option value="">Select a request</option>{candidates.map(c => <option key={c.id} value={c.id}>{c.label}</option>)}</select></label>
        <label>Assign to gardener<select value={selectedStaff} required onChange={e => setSelectedStaff(e.target.value)}><option value="">Select staff</option>{staff.map(s => <option key={s.id} value={s.id}>{s.fullName} ({s.universityId})</option>)}</select></label>
        <button type="submit" disabled={busy || !candidates.length || !selectedStaff}>Assign task</button>
      </form>
      {!candidates.length && <p className="irx-muted">No unassigned requests at the moment.</p>}
      {selectedSource.startsWith('Plant Issue|') && (() => {
        const reportId = selectedSource.split('|')[1]
        return <>
          {aiByReport[reportId] && <PlantAiSuggestion ai={aiByReport[reportId]} />}
          {aiEnabled && <button className="irx-secondary" type="button" disabled={busy} onClick={() => void runAi(reportId)}>
            {aiByReport[reportId] ? 'Re-run AI check' : 'Run AI check'}
          </button>}
        </>
      })()}
    </div>}
    {admin && <IrrigationDirectTaskForm staff={staff} onCreated={load} />}
    <div className="irx-card"><div className="irx-headerline"><h3>{admin ? 'All team tasks' : 'My tasks'}</h3><button className="irx-secondary" type="button" onClick={() => void load()}>Refresh</button></div>
      {!tasks.length ? <p className="irx-muted">No assigned tasks yet.</p> : <div className="irx-task-grid">{tasks.map(task => <article className="irx-task" key={task.id}>
        <div className="irx-headerline"><span className="irx-overline">{task.sourceType}</span><span className="irx-pill">{task.status === "Assigned" ? "Pending" : task.status === "Completed" ? "Resolved" : task.status}</span></div>
        <h4>{task.title}</h4>
        {task.zoneName && <p><strong>Zone:</strong> {task.zoneName}</p>}
        <p><strong>Location:</strong> {task.location}</p><p><strong>Requested by:</strong> {task.requesterName}</p>
        {task.priority && <p className="irx-task-meta"><strong>Priority:</strong> {task.priority}</p>}
        {task.details && <p className="irx-task-meta"><strong>Instructions:</strong> {task.details}</p>}
        {task.dueAt && <p className="irx-task-meta"><strong>Due:</strong> {dateText(task.dueAt)}</p>}
        {admin && <p><strong>Assigned to:</strong> {task.assignedStaffName}</p>}
        {task.photoUrl && <a className="irx-photo-link" href={task.photoUrl} target="_blank" rel="noreferrer">View reported plant photo</a>}
        {task.sourceType === 'Plant Issue' && aiByReport[task.sourceId] && <PlantAiSuggestion ai={aiByReport[task.sourceId]} />}
        {admin && aiEnabled && task.sourceType === 'Plant Issue' && <button type="button" disabled={busy} onClick={() => void runAi(task.sourceId)}>
          {aiByReport[task.sourceId] ? 'Re-run AI check' : 'Run AI check'}
        </button>}
        <small>{dateText(task.createdAt)}</small>
        {task.status !== 'Completed' && <button type="button" disabled={busy} onClick={() => void progress(task, task.status === 'Assigned' ? 'In Progress' : 'Completed')}>
          {task.status === 'Assigned' ? 'Start task' : 'Mark resolved'}
        </button>}
      </article>)}</div>}
    </div>
    <Notice error={error} message={message}/>
  </section>
}

function OperationsPanel() {
  const [zones, setZones] = useState<ZoneOverview[]>([])
  const [schedules, setSchedules] = useState<IrrigationSchedule[]>([])
  const [selectedZone, setSelectedZone] = useState('')
  const [mode, setMode] = useState<IrrigationMode>('AUTO')
  const [soil, setSoil] = useState(30)
  const [tank, setTank] = useState(20)
  const [time, setTime] = useState('07:00')
  const [duration, setDuration] = useState(10)
  const [label, setLabel] = useState('Morning watering')
  const [selectedDays, setSelectedDays] = useState<number[]>([1,2,3,4,5,6,7])
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')

  const load = useCallback(async () => {
    try {
      const [overview, planned] = await Promise.all([workflowService.overview(), workflowService.schedules()])
      setZones(overview); setSchedules(planned)
      setSelectedZone(prev => prev || overview[0]?.code || '')
      setError('')
    } catch (e) { setError(e instanceof Error ? e.message : 'Could not load irrigation operations.') }
  }, [])
  useEffect(() => { void load(); const interval = window.setInterval(() => { void load() }, 30000); return () => window.clearInterval(interval) }, [load])
  const chosen = zones.find(z => z.code === selectedZone) ?? null
  useEffect(() => {
    if (chosen) { setMode(chosen.mode); setSoil(chosen.soilThresholdPct); setTank(chosen.minimumTankPct) }
  }, [chosen?.code, chosen?.mode, chosen?.soilThresholdPct, chosen?.minimumTankPct])

  async function saveMode(event: FormEvent<HTMLFormElement>) {
    event.preventDefault(); if (!selectedZone) return
    setBusy(true); setError(''); setMessage('')
    try { await workflowService.mode(selectedZone, mode, soil, tank); setMessage('Control settings saved in Neon (no pump activated).'); await load() }
    catch (e) { setError(e instanceof Error ? e.message : 'Unable to save configuration.') }
    finally { setBusy(false) }
  }
  async function addSchedule(event: FormEvent<HTMLFormElement>) {
    event.preventDefault(); if (!selectedZone) return
    setBusy(true); setError(''); setMessage('')
    try { await workflowService.createSchedule(selectedZone, label, time, selectedDays, duration); setMessage('Schedule saved (device execution not enabled).'); await load() }
    catch (e) { setError(e instanceof Error ? e.message : 'Unable to save schedule.') }
    finally { setBusy(false) }
  }
  async function disableSchedule(id: string) {
    setBusy(true); setError(''); setMessage('')
    try { await workflowService.disableSchedule(id); setMessage('Schedule disabled.'); await load() }
    catch (e) { setError(e instanceof Error ? e.message : 'Unable to disable schedule.') }
    finally { setBusy(false) }
  }
  async function evaluateAuto() {
    if (!selectedZone) return
    setBusy(true); setError(''); setMessage('')
    try { const result = await workflowService.evaluateAuto(selectedZone); setMessage(result.reason) }
    catch (e) { setError(e instanceof Error ? e.message : 'Unable to evaluate automatic mode.') }
    finally { setBusy(false) }
  }
  async function preview(action: 'ON' | 'OFF') {
    setBusy(true); setError(''); setMessage('')
    try { const response = await workflowService.manualPreview(selectedZone, action); setMessage(response.message) }
    catch (e) { setError(e instanceof Error ? e.message : 'Preview failed.') }
    finally { setBusy(false) }
  }

  return <section className="irx-section" aria-label="Irrigation operations">
    <div className="irx-section-heading"><span className="irx-overline">OPERATIONS / LIVE DATABASE</span><h2>Irrigation Control Center</h2><p>Stored sensor data, tank telemetry and configurable modes. No physical commands are sent.</p></div>
    <div className="irx-headerline"><label className="irx-zone-select">Irrigation zone<select value={selectedZone} onChange={e => setSelectedZone(e.target.value)}>{zones.map(z => <option key={z.code} value={z.code}>{z.name}</option>)}</select></label><button type="button" className="irx-secondary" onClick={() => void load()}>Refresh readings</button></div>
    {chosen ? <>
      <div className="irx-metrics">
        <div className="irx-metric"><span>Soil moisture</span><strong>{valueText(chosen.soilMoisturePct, '%')}</strong><small>Source: {chosen.sensorSource || 'Not connected'}</small></div>
        <div className="irx-metric"><span>Temperature</span><strong>{valueText(chosen.temperatureC, '°C')}</strong><small>{dateText(chosen.sensorAt)}</small></div>
        <div className="irx-metric"><span>Air humidity</span><strong>{valueText(chosen.humidityPct, '%')}</strong><small>Last sensor reading</small></div>
        <div className="irx-metric"><span>Light sensor</span><strong>{chosen.lightStatus || 'No data'}</strong><small>{chosen.lightAt ? `${dateText(chosen.lightAt)} · ${chosen.lightSource || 'Unknown source'} (historical)` : 'No light reading available'}</small></div>
        <div className="irx-metric"><span>Water tank (Ultrasonic)</span><strong>{valueText(chosen.tankLevelPct, '%')}</strong><small>{chosen.tankName || 'Tank not configured'}</small></div>
        <div className="irx-metric"><span>Stored pump state (unverified)</span><strong>{chosen.pumpReportedState || 'UNKNOWN'}</strong><small>Hardware acknowledgement only</small></div>
        <div className="irx-metric"><span>Camera devices</span><strong>{chosen.cameraCount}</strong><small>Separate camera/AI integration</small></div>
      </div>
      <p className="irx-safety">{chosen.sensorSource !== 'ESP32' ? 'Demo/imported sensor readings — not live ESP32 data. ' : ''}{chosen.tankLevelPct == null ? 'No ultrasonic tank reading is currently available. ' : ''}Settings and schedules below are stored, but automatic execution and physical pump control require a separate verified device integration.</p>
      <div className="irx-two">
        <form className="irx-card irx-form" onSubmit={event => void saveMode(event)}><h3>Irrigation operating mode</h3>
          <label>Mode<select value={mode} onChange={e => setMode(e.target.value as IrrigationMode)}><option value="AUTO">Automatic (sensor rule)</option><option value="MANUAL">Manual</option><option value="SCHEDULED">Scheduled</option></select></label>
          <label>Auto watering if soil below (%)<input type="number" min={0} max={100} value={soil} onChange={e => setSoil(Number(e.target.value))} /></label>
          <label>Minimum tank level for safety (%)<input type="number" min={0} max={100} value={tank} onChange={e => setTank(Number(e.target.value))} /></label>
          <button disabled={busy} type="submit">Save zone configuration</button>
          <button type="button" className="irx-secondary" disabled={busy} onClick={() => void evaluateAuto()}>Evaluate Auto Rule (safe preview)</button>
          <div className="irx-manual"><strong>Manual test (simulation only)</strong><p>Preview the operator action. Does not send anything to an ESP32 or pump.</p>
            <div><button type="button" className="irx-secondary" disabled={busy} onClick={() => void preview('ON')}>Preview Pump ON</button><button type="button" className="irx-secondary" disabled={busy} onClick={() => void preview('OFF')}>Preview Pump OFF</button></div>
          </div>
        </form>
        <div className="irx-card irx-form"><h3>Scheduled watering</h3><form onSubmit={event => void addSchedule(event)}>
          <label>Schedule label<input value={label} maxLength={150} required onChange={e => setLabel(e.target.value)}/></label>
          <div className="irx-two-input"><label>Time (Cairo)<input type="time" value={time} required onChange={e => setTime(e.target.value)}/></label><label>Duration in minutes<input type="number" min={1} max={120} value={duration} onChange={e => setDuration(Number(e.target.value))}/></label></div>
          <span className="irx-field-label">Repeat on</span><div className="irx-days">{days.map((day,i) => <label key={day}><input type="checkbox" checked={selectedDays.includes(i+1)} onChange={e => setSelectedDays(prev => e.target.checked ? [...prev,i+1] : prev.filter(n=>n!==i+1))}/>{day}</label>)}</div>
          <button type="submit" disabled={busy || !selectedDays.length}>Save schedule</button></form>
          <div className="irx-schedules"><h4>Saved schedules</h4>{schedules.filter(s => s.zoneCode === selectedZone && s.enabled).length === 0 && <p className="irx-muted">No schedules yet.</p>}
            {schedules.filter(s => s.zoneCode === selectedZone && s.enabled).map(s => <div key={s.id} className="irx-headerline irx-schedule-item"><span><strong>{s.label}</strong><small>{s.localTime} · {s.durationMinutes} min · {s.days.map(d => days[d-1]).join(', ')}</small></span><button type="button" className="irx-secondary" disabled={busy} onClick={() => void disableSchedule(s.id)}>Disable</button></div>)}
          </div>
        </div>
      </div>
      <Notice error={error} message={message}/>
    </> : <div className="irx-card"><p>No active irrigation zones were found.</p><Notice error={error} message={message}/></div>}
  </section>
}

export default function IrrigationRolePortal({ user, onBack }: Props) {
  const isAdmin = user.roles.includes('Admin')
  const isStaff = user.roles.includes('Staff')
  const isProfessor = user.roles.includes('Professor')
  const isResident = user.roles.includes('Resident')
  const isOperator = isAdmin || isStaff

  const title = isAdmin
    ? 'Irrigation Management'
    : isStaff
      ? 'Irrigation Staff Dashboard'
      : 'Campus Plant Care'

  const eyebrow = isOperator
    ? 'SMART CAMPUS / IRRIGATION OPERATIONS'
    : 'SMART CAMPUS / PLANT CARE'

  const description = isAdmin
    ? 'Review plant care requests, assign staff tasks and manage irrigation settings.'
    : isStaff
      ? 'Manage your assigned tasks, monitor sensors and configure irrigation schedules.'
      : isProfessor
        ? 'Report a plant issue or request watering and care for your office plants.'
        : 'Report a plant issue on campus and track the status of your requests.'

  const roleLabel = isAdmin
    ? 'Administrator'
    : isStaff
      ? 'Irrigation staff'
      : isProfessor
        ? 'Professor'
        : isResident
          ? 'Resident'
          : 'Campus community'

  const notice = isAdmin
    ? 'Manage requests and work assignments. Pump controls remain simulation-only until hardware is connected.'
    : isStaff
      ? 'Only tasks assigned to you appear here. Sensor data may be simulated until live devices are connected.'
      : isProfessor
        ? 'Your plant reports and office care requests are reviewed by the campus irrigation team.'
        : 'Submit a plant photo and campus location. The irrigation team will review your report.'

  return (
    <div className="irx-portal">
      <header className="irx-page-header">
        <button className="irx-back" type="button" onClick={onBack}>
          ← Back to Overview
        </button>
        <div className="irx-page-title-row">
          <div className="irx-page-title-copy">
            <span className="irx-page-eyebrow">{eyebrow}</span>
            <h1>{title}</h1>
            <p>{description}</p>
          </div>
          <span className="irx-role-badge">{roleLabel}</span>
        </div>
        <div className="irx-page-notice" role="note">
          <span className="irx-note-dot" aria-hidden="true" />
          <span>{notice}</span>
        </div>
      </header>

      {isOperator ? (
        <>
          <TaskBoard admin={isAdmin} />
          <OperationsPanel />
        </>
      ) : (
        <>
          <PlantIssueReports />
          {isProfessor && <OfficeCarePanel />}
        </>
      )}
      <footer className="irx-page-footer">
        Smart Campus · Smart Irrigation
      </footer>
    </div>
  )
}
