import { useCallback, useEffect, useState, type FormEvent } from 'react'
import { getCurrentUser } from '../../services/authService'
import { plantIssueService, type PlantIssueReport, type PlantIssueStatus } from '../../services/plantIssueService'
import './PlantIssueReports.css'
import PlantAiSuggestion from './PlantAiSuggestion'
import ReportingZoneSelect from './ReportingZoneSelect'

const MAX_FILE_BYTES = 3 * 1024 * 1024
const ALLOWED_TYPES = ['image/jpeg', 'image/png', 'image/webp']

function formatDate(value: string): string {
  const date = new Date(value)
  return Number.isNaN(date.getTime()) ? 'Unknown' : date.toLocaleString()
}

export default function PlantIssueReports() {
  const [reports, setReports] = useState<PlantIssueReport[]>([])
  const [canReview, setCanReview] = useState(false)
  const [canUpdate, setCanUpdate] = useState(false)
  const [location, setLocation] = useState('')
  const [zoneCode, setZoneCode] = useState('')
  const [description, setDescription] = useState('')
  const [photo, setPhoto] = useState<File | null>(null)
  const [preview, setPreview] = useState<string | null>(null)
  const [loading, setLoading] = useState(true)
  const [submitting, setSubmitting] = useState(false)
  const [updatingId, setUpdatingId] = useState<string | null>(null)
  const [aiEnabled, setAiEnabled] = useState(false)
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')

  const refreshReports = useCallback(async (signal?: AbortSignal) => {
    try {
      const rows = await plantIssueService.list(signal)
      if (!signal?.aborted) {
        setReports(rows)
        setError('')
      }
    } catch (reason) {
      if (!signal?.aborted) setError(reason instanceof Error ? reason.message : 'Unable to load reports.')
    } finally {
      if (!signal?.aborted) setLoading(false)
    }
  }, [])

  useEffect(() => {
    const controller = new AbortController()
    void refreshReports(controller.signal)
    void getCurrentUser().then((user) => {
      if (!controller.signal.aborted) {
        setCanReview(Boolean(user?.roles.some((role) => role === 'Staff' || role === 'Admin')))
        setCanUpdate(Boolean(user?.roles.includes('Admin')))
        if (user?.roles.includes('Admin')) {
          void plantIssueService.aiEnabled(controller.signal)
            .then((enabled) => { if (!controller.signal.aborted) setAiEnabled(enabled) })
            .catch(() => { /* AI check button simply stays hidden. */ })
        }
      }
    }).catch(() => { /* Existing authentication flow handles session errors. */ })
    return () => controller.abort()
  }, [refreshReports])

  useEffect(() => {
    if (!photo) {
      setPreview(null)
      return
    }
    const url = URL.createObjectURL(photo)
    setPreview(url)
    return () => URL.revokeObjectURL(url)
  }, [photo])

  function selectPhoto(file: File | null) {
    setMessage('')
    if (!file) {
      setPhoto(null)
      return
    }
    if (!ALLOWED_TYPES.includes(file.type) || file.size === 0 || file.size > MAX_FILE_BYTES) {
      setError('Please select a JPG, PNG or WebP photo under 3 MB.')
      setPhoto(null)
      return
    }
    setError('')
    setPhoto(file)
  }

  async function submitReport(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!photo) {
      setError('Please add a plant photo.')
      return
    }
    setSubmitting(true)
    setError('')
    setMessage('')
    try {
      await plantIssueService.submit(location.trim(), description.trim(), photo, zoneCode)
      setZoneCode('')
      setLocation('')
      setDescription('')
      setPhoto(null)
      setMessage('Your report was submitted. You can track its status below.')
      await refreshReports()
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'Could not submit report.')
    } finally {
      setSubmitting(false)
    }
  }

  async function changeStatus(report: PlantIssueReport, nextStatus: PlantIssueStatus) {
    setUpdatingId(report.id)
    setMessage('')
    setError('')
    try {
      await plantIssueService.updateStatus(report.id, nextStatus)
      setMessage('Report status updated.')
      await refreshReports()
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'Unable to update status.')
    } finally {
      setUpdatingId(null)
    }
  }

  async function runAiCheck(report: PlantIssueReport) {
    setUpdatingId(report.id)
    setMessage('')
    setError('')
    try {
      await plantIssueService.diagnose(report.id)
      setMessage('AI suggestion updated.')
      await refreshReports()
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'Unable to run the AI check.')
    } finally {
      setUpdatingId(null)
    }
  }

  return (
    <section className="plant-issue" aria-labelledby="plant-issue-title">
      <header className="plant-issue-heading">
        <div>
          <p className="plant-issue-eyebrow">CAMPUS COMMUNITY / PLANT CARE</p>
          <h2 id="plant-issue-title">Report a Plant Issue</h2>
          <p>See a damaged, dry or unhealthy plant on campus? Share a photo with the irrigation team.</p>
        </div>
        <span className="plant-issue-label">Community reporting</span>
      </header>

      <div className="plant-issue-grid">
        <form className="plant-issue-panel" onSubmit={(event) => void submitReport(event)}>
          <div className="plant-issue-panel-heading"><h3>New report</h3><span>01 / Submit</span></div>

          <label htmlFor="plant-issue-photo">Plant photo <span aria-hidden="true">*</span></label>
          <label className="plant-issue-dropzone" htmlFor="plant-issue-photo">
            {preview ? (
              <img src={preview} alt="Selected plant preview" className="plant-issue-preview" />
            ) : (
              <>
                <span className="plant-issue-photo-symbol" aria-hidden="true">+</span>
                <strong>Choose a plant photo</strong>
                <small>JPG, PNG or WebP • up to 3 MB</small>
              </>
            )}
          </label>
          <input
            id="plant-issue-photo"
            className="plant-issue-file-input"
            type="file"
            accept="image/jpeg,image/png,image/webp"
            onChange={(event) => selectPhoto(event.target.files?.[0] ?? null)}
            disabled={submitting}
            aria-describedby="plant-issue-photo-hint"
          />
          <small id="plant-issue-photo-hint" className="plant-issue-hint">
            {photo ? `Selected: ${photo.name}` : 'Please avoid photographing people or personal information.'}
          </small>

          <ReportingZoneSelect value={zoneCode} onChange={setZoneCode} disabled={submitting} />
          <label htmlFor="plant-issue-location">Campus location <span aria-hidden="true">*</span></label>
          <input
            id="plant-issue-location"
            type="text"
            placeholder="e.g. Main entrance garden, Building A"
            value={location}
            onChange={(event) => setLocation(event.target.value)}
            minLength={3}
            maxLength={120}
            required
            disabled={submitting}
          />

          <label htmlFor="plant-issue-description">What did you notice? <small>(optional)</small></label>
          <textarea
            id="plant-issue-description"
            placeholder="e.g. Yellow leaves, broken sprinkler or very dry soil"
            rows={3}
            value={description}
            onChange={(event) => setDescription(event.target.value)}
            maxLength={500}
            disabled={submitting}
          />
          <div className="plant-issue-form-footer">
            <span>Sent directly to the campus care team.</span>
            <button type="submit" disabled={!photo || !location.trim() || submitting}>
              {submitting ? 'Submitting…' : 'Submit report'}
            </button>
          </div>
        </form>

        <div className="plant-issue-panel plant-issue-report-list">
          <div className="plant-issue-panel-heading">
            <div><h3>{canReview ? 'Campus reports' : 'My reports'}</h3><p>Follow the status of reported issues.</p></div>
            <button type="button" className="plant-issue-refresh" onClick={() => void refreshReports()} disabled={loading}>Refresh</button>
          </div>
          {loading ? <p className="plant-issue-empty">Loading reports…</p> : reports.length === 0 ? (
            <div className="plant-issue-empty">
              <strong>No reports yet</strong>
              <p>{canReview ? 'The reporting queue is empty.' : 'Submit the first plant issue using the form.'}</p>
            </div>
          ) : (
            <div className="plant-issue-items">
              {reports.map((report) => (
                <article className="plant-issue-item" key={report.id}>
                  <img className="plant-issue-item-photo" src={report.photoUrl} alt={`Reported plant at ${report.location}`} loading="lazy" />
                  <div className="plant-issue-item-text">
                    <div className="plant-issue-item-top">
                      <strong>{report.location}</strong>
                      <span className={`plant-issue-status plant-issue-status-${report.status.toLowerCase().replaceAll(' ', '-')}`}>
                        {report.status}
                      </span>
                    </div>
                    {report.zoneName && <p>Zone: {report.zoneName}</p>}
                    {report.description && <p>{report.description}</p>}
                    {canReview && report.ai && <PlantAiSuggestion ai={report.ai} />}
                    <small>{formatDate(report.createdAt)}{canReview && report.isMine ? ' · Your report' : ''}</small>
                    {canUpdate && (
                      <div className="plant-issue-review-actions">
                        {(['Pending', 'In Progress', 'Resolved'] as PlantIssueStatus[])
                          .filter((status) => status !== report.status)
                          .map((status) => (
                            <button
                              type="button"
                              key={status}
                              disabled={updatingId === report.id}
                              onClick={() => void changeStatus(report, status)}
                            >
                              {updatingId === report.id ? 'Saving…' : `Mark ${status}`}
                            </button>
                          ))}
                        {aiEnabled && (
                          <button
                            type="button"
                            disabled={updatingId === report.id}
                            onClick={() => void runAiCheck(report)}
                          >
                            {updatingId === report.id ? 'Checking…' : report.ai ? 'Re-run AI check' : 'Run AI check'}
                          </button>
                        )}
                      </div>
                    )}
                  </div>
                </article>
              ))}
            </div>
          )}
        </div>
      </div>

      {error && <p className="plant-issue-alert" role="alert">{error}</p>}
      {message && <p className="plant-issue-success" role="status">{message}</p>}
    </section>
  )
}
