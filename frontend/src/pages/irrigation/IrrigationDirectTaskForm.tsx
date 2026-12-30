import './IrrigationDirectTask.css'
import ReportingZoneSelect from './ReportingZoneSelect'
import { useState, type FormEvent } from 'react'
import { workflowService, type IrrigationStaff } from '../../services/irrigationWorkflowService'

interface Props {
  staff: IrrigationStaff[]
  onCreated: () => Promise<void>
}

export default function IrrigationDirectTaskForm({ staff, onCreated }: Props) {
  const [title, setTitle] = useState('')
  const [location, setLocation] = useState('')
  const [zoneCode, setZoneCode] = useState('')
  const [instructions, setInstructions] = useState('')
  const [priority, setPriority] = useState<'Low' | 'Normal' | 'High'>('Normal')
  const [dueLocal, setDueLocal] = useState('')
  const [staffId, setStaffId] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setError('')
    setMessage('')
    if (!staffId) {
      setError('Select a staff member.')
      return
    }
    if (title.trim().length < 3 || location.trim().length < 3) {
      setError('Enter a task title and location (at least 3 characters each).')
      return
    }
    const date = dueLocal ? new Date(dueLocal) : null
    if (date && (Number.isNaN(date.getTime()) || date < new Date())) {
      setError('Please choose a future due date.')
      return
    }
    setBusy(true)
    try {
      await workflowService.createDirectTask({
        title: title.trim(),
        location: location.trim(),
        zoneCode: zoneCode || undefined,
        instructions: instructions.trim(),
        priority,
        dueAt: date?.toISOString() ?? null,
        staffUserId: staffId,
      })
      setTitle('')
      setLocation('')
      setZoneCode('')
      setInstructions('')
      setPriority('Normal')
      setDueLocal('')
      setMessage('Task created and assigned.')
      await onCreated()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not create task.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <section className="irx-card irx-direct-task" aria-label="Create staff task">
      <div className="irx-direct-task-head">
        <div>
          <span className="irx-overline">ADMINISTRATOR · DIRECT ASSIGNMENT</span>
          <h3>Create a task</h3>
          <p>Choose a staff member and add instructions for this one-time task.</p>
        </div>
        <span className="irx-task-chip">Staff assignment</span>
      </div>
      <form className="irx-direct-grid" onSubmit={(event) => void submit(event)}>
        <label>
          Task title *
          <input
            value={title}
            maxLength={160}
            required
            minLength={3}
            onChange={(e) => setTitle(e.target.value)}
            placeholder="e.g. Inspect irrigation line"
          />
        </label>
        <ReportingZoneSelect value={zoneCode} onChange={setZoneCode} disabled={busy} />
        <label>
          Campus location *
          <input
            value={location}
            maxLength={120}
            required
            minLength={3}
            onChange={(e) => setLocation(e.target.value)}
            placeholder="e.g. Garden A"
          />
        </label>
        <label>
          Assign to staff *
          <select value={staffId} required onChange={(e) => setStaffId(e.target.value)}>
            <option value="">Select staff</option>
            {staff.map((s) => (
              <option key={s.id} value={s.id}>
                {s.fullName} ({s.universityId})
              </option>
            ))}
          </select>
        </label>
        <label>
          Priority
          <select value={priority} onChange={(e) => setPriority(e.target.value as 'Low' | 'Normal' | 'High')}>
            <option>Low</option>
            <option>Normal</option>
            <option>High</option>
          </select>
        </label>
        <label>
          Due date (optional, your local time)
          <input type="datetime-local" value={dueLocal} onChange={(e) => setDueLocal(e.target.value)} />
        </label>
        <label className="irx-direct-wide">
          Instructions (optional)
          <textarea
            value={instructions}
            maxLength={700}
            rows={3}
            onChange={(e) => setInstructions(e.target.value)}
            placeholder="Describe the work to be done"
          />
        </label>
        <div className="irx-direct-actions">
          <span>The staff member will see this assignment in My tasks.</span>
          <button
            type="submit"
            disabled={busy || !staffId || title.trim().length < 3 || location.trim().length < 3}
          >
            {busy ? 'Creating…' : 'Create & assign task'}
          </button>
        </div>
      </form>
      {error && (
        <p role="alert" className="irx-error">
          {error}
        </p>
      )}
      {message && (
        <p role="status" className="irx-success">
          {message}
        </p>
      )}
    </section>
  )
}
