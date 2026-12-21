import { useEffect, useMemo, useState } from 'react'
import { getParkingAccess, reviewParkingAccess } from '../../services/parkingAccessService'
import type { ParkingAccessEvent, ParkingAccessSnapshot } from '../../services/parkingAccessService'
import { getAdminOverview, getAdminVehicles } from '../../services/parkingAdminService'
import type { AdminParkingZone, AdminVehicle } from '../../services/parkingAdminService'
import './AdminParkingAccessPage.css'

const labels: Record<string, string> = {
  AwaitingReview: 'Awaiting confirmation',
  EntryConfirmed: 'Entry confirmed',
  ExitConfirmed: 'Exit confirmed',
  RejectedByAdministrator: 'Rejected',
  DeniedUnregistered: 'Unregistered vehicle',
  DeniedUnapproved: 'Vehicle not approved',
  DeniedInactiveOrIneligibleOwner: 'Owner not eligible',
  DeniedInactiveZone: 'Inactive parking zone',
  DeniedPolicyChanged: 'Authorization changed',
  ReviewInvalidPlate: 'Invalid plate',
  ReviewConflictingVehicles: 'Conflicting registrations',
  ReviewInconsistentRegistration: 'Inconsistent registration',
  ReviewZonePolicy: 'Restricted zone policy',
  ReviewCatalogCapacity: 'Catalog requires review',
  ReviewPolicyUnavailable: 'Authorization unavailable',
  ReviewStaleDecision: 'Stale recognition',
  ReviewExpired: 'Review expired',
  ReviewDuplicatePending: 'Duplicate pending event',
  ReviewEntryExitConflict: 'Entry/exit conflict',
}

const label = (status: string) => labels[status] ?? status.replace(/([a-z])([A-Z])/g, '$1 $2')
const tone = (status: string) => status === 'EntryConfirmed' || status === 'ExitConfirmed'
  ? 'positive' : status === 'AwaitingReview' ? 'pending' : status.startsWith('Denied') || status.startsWith('Rejected')
    ? 'negative' : 'neutral'

function time(value: string | null): string {
  if (!value) return '—'
  const date = new Date(value)
  return Number.isNaN(date.valueOf()) ? '—' : date.toLocaleString()
}

export default function AdminParkingAccessPage() {
  const [snapshot, setSnapshot] = useState<ParkingAccessSnapshot | null>(null)
  const [zones, setZones] = useState<AdminParkingZone[]>([])
  const [vehicles, setVehicles] = useState<AdminVehicle[]>([])
  const [error, setError] = useState('')
  const [metadataError, setMetadataError] = useState('')
  const [lastSync, setLastSync] = useState('')
  const [message, setMessage] = useState('')
  const [reload, setReload] = useState(0)
  const [filter, setFilter] = useState('all')
  const [query, setQuery] = useState('')
  const [selection, setSelection] = useState<{ event: ParkingAccessEvent; decision: 'confirm' | 'reject' } | null>(null)
  const [busy, setBusy] = useState(false)

  useEffect(() => {
    const controller = new AbortController()
    let timer: ReturnType<typeof setTimeout> | undefined
    let active = true
    async function poll() {
      try {
        const result = await getParkingAccess(controller.signal)
        if (!active) return
        setSnapshot(result)
        setLastSync(new Date().toLocaleTimeString())
        setError('')
      } catch (err) {
        if (active) setError(err instanceof Error ? err.message : 'Unable to load access events.')
      } finally {
        if (active) timer = setTimeout(() => void poll(), 2000)
      }
    }
    void poll()
    return () => { active = false; controller.abort(); if (timer) clearTimeout(timer) }
  }, [reload])

  useEffect(() => {
    const controller = new AbortController()
    let active = true
    Promise.all([getAdminOverview(controller.signal), getAdminVehicles(controller.signal)])
      .then(([overview, allVehicles]) => {
        if (!active) return
        setZones(overview.zones)
        setVehicles(allVehicles)
        setMetadataError('')
      })
      .catch(() => { if (active) setMetadataError('Zone and registered vehicle details unavailable.') })
    return () => { active = false; controller.abort() }
  }, [reload])

  const zoneMap = useMemo(() => new Map(zones.map(z => [z.id, z])), [zones])
  const vehicleMap = useMemo(() => new Map(vehicles.map(v => [v.id, v])), [vehicles])
  const events = snapshot?.events ?? []
  const pending = events.filter(e => e.status === 'AwaitingReview').length
  const confirmed = events.filter(e => e.status === 'EntryConfirmed' || e.status === 'ExitConfirmed').length
  const visible = events.filter(event => {
    if (filter === 'pending' && event.status !== 'AwaitingReview') return false
    if (filter === 'confirmed' && event.status !== 'EntryConfirmed' && event.status !== 'ExitConfirmed') return false
    if (filter === 'other' && ['AwaitingReview', 'EntryConfirmed', 'ExitConfirmed'].includes(event.status)) return false
    const v = event.vehicleId ? vehicleMap.get(event.vehicleId) : undefined
    const z = zoneMap.get(event.zoneId)
    return [event.deviceId, event.direction, label(event.status), v?.plateNumber, z?.name, event.pendingRegistration]
      .filter(Boolean).join(' ').toLowerCase().includes(query.trim().toLowerCase())
  })

  async function submitReview() {
    if (!selection || busy || error) return
    setBusy(true)
    setMessage('')
    try {
      const result = await reviewParkingAccess(selection.event.id, selection.decision)
      setMessage(label(result.status))
      setSelection(null)
    } catch (err) {
      setMessage(err instanceof Error ? err.message : 'Unable to review the event.')
      setSelection(null)
    } finally {
      setBusy(false)
      setReload(value => value + 1)
    }
  }

  const live = !!snapshot && !error
  return (
    <section className="pac-page">
      <header className="pac-heading">
        <div><h1>Parking Access</h1><p>License plate recognition, access decisions and confirmed vehicle crossings.</p></div>
        <div className="pac-heading-actions">
          <span className={`pac-connection ${live ? 'online' : ''}`}>{live ? 'Neon connected' : error ? 'Connection unavailable' : 'Connecting'}</span>
          <button type="button" className="pac-secondary" onClick={() => setReload(v => v + 1)}>Refresh</button>
        </div>
      </header>
      {error && <div className="pac-alert" role="alert">{error}{snapshot ? ' Displayed records may be outdated. Review is disabled.' : ''}</div>}
      {metadataError && <div className="pac-note" role="status">{metadataError}</div>}
      {message && <div className="pac-note" role="status">{message}</div>}
      <div className="pac-stats">
        <article><span>Active confirmed visits</span><strong>{snapshot && !error ? snapshot.activeVisitCount : '—'}</strong><small>Database-backed vehicle crossings</small></article>
        <article><span>Awaiting confirmation</span><strong>{snapshot && !error ? pending : '—'}</strong><small>Review within the validity window</small></article>
        <article><span>Confirmed events</span><strong>{snapshot && !error ? confirmed : '—'}</strong><small>Within latest 500 records</small></article>
      </div>
      {snapshot && snapshot.zoneVisits && (
        <section className="pac-panel pac-zones">
          <h2>Active visits by zone</h2>
          {snapshot.zoneVisits.length ? <div className="pac-zone-grid">{snapshot.zoneVisits.map(zone => (
            <div key={zone.zoneId}><span>{zoneMap.get(zone.zoneId)?.name ?? zone.zoneId}</span><strong>{error ? '—' : zone.activeVisits}</strong></div>
          ))}</div> : <p>No confirmed active visits.</p>}
          <small>Visits are not sensor-measured parking space occupancy.</small>
        </section>
      )}
      <section className="pac-panel">
        <div className="pac-table-header">
          <div><h2>Access event history</h2><p>{lastSync ? `Last refreshed ${lastSync}` : 'Waiting for database records'}</p></div>
          <div className="pac-filters">
            <input aria-label="Search access events" placeholder="Search plate, zone or status" value={query} onChange={e => setQuery(e.target.value)} />
            <select aria-label="Filter event status" value={filter} onChange={e => setFilter(e.target.value)}>
              <option value="all">All statuses</option><option value="pending">Awaiting confirmation</option>
              <option value="confirmed">Confirmed</option><option value="other">Denied / review</option>
            </select>
          </div>
        </div>
        {snapshot ? visible.length ? <div className="pac-table-scroll"><table>
          <thead><tr><th>Time</th><th>Vehicle / detected plate</th><th>Zone / device</th><th>Direction</th><th>Decision</th><th>Action</th></tr></thead>
          <tbody>{visible.map(event => {
            const v = event.vehicleId ? vehicleMap.get(event.vehicleId) : undefined
            return <tr key={event.id}>
              <td>{time(event.createdAt)}</td>
              <td><strong dir="auto">{event.pendingRegistration ?? v?.plateNumber ?? 'Not linked'}</strong><small>{event.pendingRegistration ? 'Recognized candidate' : v ? 'Current registered plate' : 'No linked registration'}</small></td>
              <td><strong>{zoneMap.get(event.zoneId)?.name ?? event.zoneId}</strong><small>{event.deviceId}</small></td>
              <td>{event.direction}</td>
              <td><span className={`pac-status ${tone(event.status)}`}>{label(event.status)}</span>{event.reviewedAt && <small>{time(event.reviewedAt)}</small>}</td>
              <td>{event.status === 'AwaitingReview' ? <div className="pac-row-actions">
                <button type="button" className="pac-primary" disabled={!live || busy || !!selection || !event.pendingRegistration} onClick={() => setSelection({event, decision:'confirm'})}>Confirm</button>
                <button type="button" className="pac-secondary" disabled={!live || busy || !!selection} onClick={() => setSelection({event,decision:'reject'})}>Reject</button>
              </div> : '—'}</td>
            </tr>
          })}</tbody>
        </table></div> : <div className="pac-empty">{events.length ? 'No matching access events.' : 'No access events recorded yet. Start the authorized camera capture to receive recognition decisions.'}</div>
        : <div className="pac-empty">{error ? 'Database records unavailable.' : 'Loading access events…'}</div>}
      </section>
      {selection && <div className="pac-review-backdrop" onClick={() => { if (!busy) setSelection(null) }}>
        <section className="pac-review" role="dialog" aria-modal="true" aria-labelledby="pac-review-title" onClick={e => e.stopPropagation()}>
          <h2 id="pac-review-title">{selection.decision === 'confirm' ? `Confirm witnessed ${selection.event.direction.toLowerCase()}` : 'Reject access event'}</h2>
          <p dir="auto">Plate: <strong>{selection.event.pendingRegistration ?? 'Not available'}</strong></p>
          <p>{selection.decision === 'confirm' ? 'Confirm only if you personally verified the vehicle and its actual crossing. The system will recheck authorization before saving this visit. This will not operate a physical gate.' : 'Reject this recognition decision. No visit will be created or closed.'}</p>
          {error && <p role="alert">{error}</p>}
          <div className="pac-row-actions"><button type="button" className="pac-secondary" disabled={busy} onClick={() => setSelection(null)}>Cancel</button>
            <button type="button" className="pac-primary" disabled={busy || !live || !events.some(e => e.id === selection.event.id && e.status === 'AwaitingReview')} onClick={() => void submitReview()}>{busy ? 'Saving…' : selection.decision === 'confirm' ? 'Confirm crossing' : 'Reject event'}</button></div>
        </section>
      </div>}
    </section>
  )
}
