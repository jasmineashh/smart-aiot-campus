export interface ParkingAccessEvent {
  id: string
  deviceId: string
  zoneId: string
  direction: 'Entry' | 'Exit'
  vehicleId: string | null
  status: string
  createdAt: string
  reviewedAt: string | null
  reviewerId: string | null
  pendingRegistration?: string | null
  gateActuationEnabled: boolean
}

export interface ZoneVisitCount {
  zoneId: string
  activeVisits: number
}

export interface ParkingAccessSnapshot {
  events: ParkingAccessEvent[]
  activeVisitCount: number
  zoneVisits?: ZoneVisitCount[] | null
  persistent: boolean
  gateActuationEnabled: boolean
}

async function ensureOk(response: Response): Promise<void> {
  if (response.ok) return
  const messages: Record<number, string> = {
    400: 'The request or security token was invalid. Refresh and try again.',
    401: 'Your administrator session has expired.',
    403: 'Administrator permissions are required.',
    404: 'Parking access is not enabled, or this event no longer exists.',
    409: 'This event changed or expired. Refresh before reviewing.',
    503: 'Parking database or authorization service unavailable.',
    504: 'The request timed out.',
  }
  throw new Error(messages[response.status] ?? 'Unable to contact parking access.')
}

export async function getParkingAccess(signal?: AbortSignal): Promise<ParkingAccessSnapshot> {
  const response = await fetch('/api/parking/admin/access/v1/events', {
    credentials: 'same-origin', cache: 'no-store', signal,
    headers: { Accept: 'application/json' },
  })
  await ensureOk(response)
  const data = await response.json() as ParkingAccessSnapshot
  if (data.persistent !== true || data.gateActuationEnabled !== false ||
      !Array.isArray(data.events) || !Number.isSafeInteger(data.activeVisitCount) ||
      data.activeVisitCount < 0) {
    throw new Error('The server returned an invalid parking access snapshot.')
  }
  return data
}

export async function reviewParkingAccess(id: string, decision: 'confirm' | 'reject'): Promise<ParkingAccessEvent> {
  const csrf = await fetch('/api/auth/csrf', { credentials: 'same-origin', cache: 'no-store' })
  await ensureOk(csrf)
  const token = (await csrf.json() as { requestToken?: string }).requestToken
  if (!token) throw new Error('Could not obtain a secure request token.')
  const response = await fetch(`/api/parking/admin/access/v1/events/${encodeURIComponent(id)}/review`, {
    method: 'POST', credentials: 'same-origin', cache: 'no-store',
    headers: { 'Content-Type': 'application/json', Accept: 'application/json', 'X-CSRF-TOKEN': token },
    body: JSON.stringify({ decision }),
  })
  await ensureOk(response)
  const data = await response.json() as ParkingAccessEvent
  if (data.id !== id || data.gateActuationEnabled !== false)
    throw new Error('The server returned an invalid review result.')
  return data
}
