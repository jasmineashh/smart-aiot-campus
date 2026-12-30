import { useState } from 'react'
import { plantIssueService, type PlantIssueReport } from '../../services/plantIssueService'
import {
  workflowService,
  type IrrigationStaff,
  type WorkTask,
  type ZoneOverview,
} from '../../services/irrigationWorkflowService'
import { Empty, Heading, Icon, Load } from './IrrigationUI'
import { days, issue, useResource, when } from './dashboardData'
import IrrigationDirectTaskForm from './IrrigationDirectTaskForm'
import PlantAiSuggestion from './PlantAiSuggestion'

type TaskList = ReturnType<typeof useResource<WorkTask[]>>
const getAiStatus = () => plantIssueService.aiEnabled()
function Photo({ report }: { report: PlantIssueReport }) {
  return (
    <a className="ir-link" href={report.photoUrl} target="_blank" rel="noreferrer">
      <Icon name="camera" size={16} /> View photograph
    </a>
  )
}

export function Camera({ zone }: { zone: ZoneOverview }) {
  const reports = useResource(plantIssueService.list)
  return (
    <div className="ir-grid">
      <section className="ir-card">
        <Heading title="Camera & AI diagnosis" icon="camera">
          <span className="ir-tag">Unavailable</span>
        </Heading>
        <div className="ir-camera">
          <Empty
            title={zone.cameraCount ? 'Streaming unavailable' : 'No active camera registered'}
            icon="camera"
          >
            On-demand streaming and snapshot analysis require a connected irrigation camera.
          </Empty>
        </div>
        <div className="ir-actions">
          {['Open camera', 'Take snapshot', 'Analyze with AI', 'Close camera'].map((t) => (
            <button className="ir-btn" disabled key={t}>
              {t}
            </button>
          ))}
        </div>
      </section>
      <section className="ir-card">
        <Heading title="Diagnosis history" icon="leaf" />
        <p className="ir-hint">
          Saved suggestions from plant reports linked to {zone.name}. Reports without a zone remain available
          through tasks or the admin archive.
        </p>
        <Load resource={reports}>
          {(rows) => {
            const saved = rows.filter((r) => r.zoneCode === zone.code && r.ai)
            return saved.length ? (
              saved.map((r) => (
                <div className="ir-entry" key={r.id}>
                  <div className="ir-line">
                    <b>{r.location}</b>
                    <Photo report={r} />
                  </div>
                  {r.ai && (
                    <>
                      <PlantAiSuggestion ai={r.ai} />
                      <small>
                        {when(r.ai.diagnosedAt)} · {r.ai.modelVersion}
                      </small>
                    </>
                  )}
                </div>
              ))
            ) : (
              <Empty title="No saved diagnoses for this zone" icon="leaf" />
            )
          }}
        </Load>
      </section>
    </div>
  )
}

function Assign({
  id,
  type,
  tasks,
  staff,
}: {
  id: string
  type: 'Plant Issue' | 'Office Care'
  tasks: TaskList
  staff: ReturnType<typeof useResource<IrrigationStaff[]>>
}) {
  const [user, setUser] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  async function assign() {
    setError('')
    setBusy(true)
    try {
      await workflowService.assignTask(type, id, user)
      tasks.refresh()
    } catch (e) {
      setError(issue(e))
      setBusy(false)
    }
  }
  return (
    <Load resource={staff}>
      {(people) => (
        <>
          {people.length ? (
            <div className="ir-actions">
              <select aria-label="Assign to staff" value={user} onChange={(e) => setUser(e.target.value)}>
                <option value="">Select staff</option>
                {people.map((p) => (
                  <option key={p.id} value={p.id}>
                    {p.fullName}
                  </option>
                ))}
              </select>
              <button className="ir-btn ir-primary" disabled={!user || busy} onClick={assign}>
                Assign task
              </button>
            </div>
          ) : (
            <p>No active staff available.</p>
          )}
          {error && (
            <p role="alert" className="ir-error">
              {error}
            </p>
          )}
        </>
      )}
    </Load>
  )
}

export function Archive({ tasks }: { tasks: TaskList }) {
  const [office, setOffice] = useState(false)
  const staff = useResource(workflowService.staff)
  const care = useResource(workflowService.careRequests)
  const reports = useResource(plantIssueService.list)
  const ai = useResource(getAiStatus)
  const [busy, setBusy] = useState('')
  const [error, setError] = useState('')
  async function diagnose(id: string) {
    setBusy(id)
    setError('')
    try {
      await plantIssueService.diagnose(id)
      reports.refresh()
    } catch (e) {
      setError(issue(e))
    } finally {
      setBusy('')
    }
  }
  function assignment(id: string, type: 'Plant Issue' | 'Office Care') {
    return (
      <Load resource={tasks}>
        {(rows) => {
          const task = rows.find((t) => t.sourceType === type && t.sourceId === id)
          return task ? (
            <small>
              {task.status} · {task.assignedStaffName}
            </small>
          ) : (
            <Assign type={type} id={id} tasks={tasks} staff={staff} />
          )
        }}
      </Load>
    )
  }
  return (
    <section className="ir-card">
      <Heading title="Historical reports archive" icon="archive">
        <button
          className="ir-link"
          onClick={() => {
            reports.refresh()
            care.refresh()
            tasks.refresh()
          }}
        >
          Refresh archive
        </button>
      </Heading>
      <div className="ir-segments">
        <button aria-pressed={!office} onClick={() => setOffice(false)}>
          Plant reports
        </button>
        <button aria-pressed={office} onClick={() => setOffice(true)}>
          Office care
        </button>
      </div>
      {error && (
        <p className="ir-error" role="alert">
          {error}
        </p>
      )}
      {!office && (ai.error || ai.data === false) && (
        <p className="ir-hint">New AI checks are unavailable. Saved results are shown below.</p>
      )}
      {office ? (
        <Load resource={care}>
          {(rows) =>
            rows.length ? (
              rows.map((c) => (
                <article key={c.id} className="ir-entry">
                  <div className="ir-line">
                    <h3>
                      {c.service} · {c.location}
                    </h3>
                    <span className="ir-tag">{c.status}</span>
                  </div>
                  <small>
                    {c.requesterName} · {when(c.createdAt)} · {c.frequency} {c.weekday && days[c.weekday - 1]}
                  </small>
                  {c.notes && <p>{c.notes}</p>}
                  {!['Completed', 'Resolved', 'Rejected'].includes(c.status) &&
                    assignment(c.id, 'Office Care')}
                </article>
              ))
            ) : (
              <Empty title="No historical office care requests" icon="archive" />
            )
          }
        </Load>
      ) : (
        <Load resource={reports}>
          {(rows) =>
            rows.length ? (
              rows.map((r) => (
                <article key={r.id} className="ir-entry">
                  <div className="ir-line">
                    <h3>{r.location}</h3>
                    <span className="ir-tag">{r.status}</span>
                  </div>
                  <small>
                    {r.requesterName && r.requesterName + ' · '}
                    {r.zoneName || 'No linked zone'} · {when(r.createdAt)}
                  </small>
                  {r.description && <p>{r.description}</p>}
                  <Photo report={r} />
                  {r.ai && (
                    <>
                      <PlantAiSuggestion ai={r.ai} />
                      <small>
                        {when(r.ai.diagnosedAt)} · {r.ai.modelVersion}
                      </small>
                    </>
                  )}
                  {ai.data && !r.ai && (
                    <button className="ir-link" disabled={!!busy} onClick={() => diagnose(r.id)}>
                      {busy === r.id ? 'Analyzing…' : 'Run AI check'}
                    </button>
                  )}
                  {r.status !== 'Resolved' && assignment(r.id, 'Plant Issue')}
                </article>
              ))
            ) : (
              <Empty title="No historical plant reports" icon="archive" />
            )
          }
        </Load>
      )}
    </section>
  )
}

function Create({ onCreated }: { onCreated: () => Promise<void> }) {
  const staff = useResource(workflowService.staff)
  return (
    <Load resource={staff}>
      {(people) =>
        people.length ? (
          <IrrigationDirectTaskForm staff={people} onCreated={onCreated} />
        ) : (
          <Empty title="No active staff available" />
        )
      }
    </Load>
  )
}

export function Tasks({ admin, tasks }: { admin: boolean; tasks: TaskList }) {
  const [done, setDone] = useState(false)
  const [create, setCreate] = useState(false)
  const [busy, setBusy] = useState('')
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')
  const reports = useResource(plantIssueService.list)
  async function progress(t: WorkTask) {
    const next = t.status === 'Assigned' ? 'In Progress' : 'Completed'
    setError('')
    setBusy(t.id)
    setMessage('')
    try {
      await workflowService.taskStatus(t.id, next)
      setMessage(next === 'Completed' ? 'Task moved to Completed.' : 'Task started.')
      tasks.refresh()
    } catch (e) {
      setError(issue(e))
    } finally {
      setBusy('')
    }
  }
  return (
    <div className="ir-grid">
      <div className="ir-line">
        <h2>{admin ? 'Team tasks' : 'My tasks'}</h2>
        <div className="ir-actions">
          <button
            className="ir-btn"
            onClick={() => {
              tasks.refresh()
              reports.refresh()
            }}
          >
            Refresh tasks
          </button>
          {admin && (
            <button className="ir-btn ir-primary" onClick={() => setCreate(!create)}>
              {!create && <Icon name="plus" />}
              {create ? 'Cancel' : 'Create & assign task'}
            </button>
          )}
        </div>
      </div>
      {admin && create && (
        <Create
          onCreated={async () => {
            setCreate(false)
            setDone(false)
            setMessage('Task created and assigned.')
            tasks.refresh()
          }}
        />
      )}
      <section className="ir-card">
        <Load resource={tasks}>
          {(rows) => {
            const active = rows.filter((t) => t.status !== 'Completed')
            const completed = rows
              .filter((t) => t.status === 'Completed')
              .sort((a, b) => (b.completedAt ?? '').localeCompare(a.completedAt ?? ''))
            const list = done ? completed : active
            return (
              <>
                <div className="ir-line">
                  <div className="ir-segments">
                    <button aria-pressed={!done} onClick={() => setDone(false)}>
                      Active ({active.length})
                    </button>
                    <button aria-pressed={done} onClick={() => setDone(true)}>
                      Completed ({completed.length})
                    </button>
                  </div>
                  <small>All zones · Cairo time</small>
                </div>
                {admin && (
                  <p className="ir-hint">
                    Assign outstanding plant reports and office requests from Archive. Weekly tasks are listed
                    under Manage.
                  </p>
                )}
                {message && (
                  <p className="ir-success" role="status">
                    {message}
                  </p>
                )}
                {error && (
                  <p className="ir-error" role="alert">
                    {error}
                  </p>
                )}
                {reports.error && (
                  <p className="ir-error" role="alert">
                    Saved AI suggestions are unavailable.{' '}
                    <button className="ir-link" onClick={reports.refresh}>
                      Retry
                    </button>
                  </p>
                )}
                {!list.length && (
                  <Empty icon="tasks" title={done ? 'No completed tasks' : 'No active tasks'} />
                )}
                <div className="ir-pair">
                  {list.map((t) => {
                    const report =
                      t.sourceType === 'Plant Issue'
                        ? reports.data?.find((r) => r.id === t.sourceId)
                        : undefined
                    return (
                      <article className="ir-task ir-stack" key={t.id}>
                        <div className="ir-line">
                          <small>
                            {t.sourceType}
                            {t.priority && ' · ' + t.priority + ' priority'}
                          </small>
                          <span className="ir-tag">{t.status}</span>
                        </div>
                        <h3>{t.title}</h3>
                        <p>{[t.zoneName, t.location].filter(Boolean).join(' · ')}</p>
                        <small>
                          Requested by {t.requesterName}
                          {admin && ' · Assigned to ' + t.assignedStaffName}
                        </small>
                        {t.details && <p>{t.details}</p>}
                        {report?.description && <p>{report.description}</p>}
                        {t.photoUrl && (
                          <a className="ir-link" target="_blank" rel="noreferrer" href={t.photoUrl}>
                            View photograph
                          </a>
                        )}
                        {report?.ai && <PlantAiSuggestion ai={report.ai} />}
                        <div className="ir-line ir-foot">
                          <small>
                            {done
                              ? 'Completed ' + when(t.completedAt)
                              : t.dueAt
                                ? 'Due ' + when(t.dueAt)
                                : 'Created ' + when(t.createdAt)}
                          </small>
                          {!done && (
                            <button
                              className="ir-btn ir-primary"
                              disabled={!!busy}
                              onClick={() => progress(t)}
                            >
                              {busy === t.id
                                ? 'Saving…'
                                : t.status === 'Assigned'
                                  ? 'Start task'
                                  : 'Complete task'}
                            </button>
                          )}
                        </div>
                      </article>
                    )
                  })}
                </div>
              </>
            )
          }}
        </Load>
      </section>
    </div>
  )
}
