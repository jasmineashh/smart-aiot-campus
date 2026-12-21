export interface Observation {
  observedAt: string
  capacity: number
  occupied: number
}
export interface ForecastZone {
  id: string
  code: string
  name: string
  capacity: number
  latest: Observation | null
  observationCount: number
}
export interface ForecastEstimate {
  horizonMinutes: number
  targetAt: string
  availableSpaces: number
}
export interface ForecastResult {
  zone: ForecastZone
  status: string
  prediction: {
    version: number
    status: string
    asOf: string
    capacity: number
    estimates: ForecastEstimate[]
    dailyLagAvailable: boolean
    weeklyLagAvailable: boolean
  } | null
}
async function check(response: Response) {
  if (response.ok) return
  const messages: Record<number, string> = {
    400: 'Invalid request or security token. Refresh and try again.',
    401: 'Sign in again to continue.',
    403: 'Administrator permissions are required.',
    404: 'Forecasting is disabled or the zone is no longer active.',
    409: 'Capacity changed or another observation was recently recorded. Refresh and wait at least five minutes between counts.',
    503: 'The forecast database is unavailable. No observation was confirmed.',
  }
  throw new Error(messages[response.status] ?? 'Forecast request failed.')
}
const root = '/api/parking/admin/forecast/v1'
export async function getForecastZones(signal?: AbortSignal): Promise<ForecastZone[]> {
  const response = await fetch(root + '/zones', { credentials: 'same-origin', cache: 'no-store', signal })
  await check(response)
  const zones: ForecastZone[] = await response.json()
  if (!Array.isArray(zones) || zones.some(z => !Number.isSafeInteger(z.capacity) || z.capacity < 0)) throw new Error('Invalid zone response.')
  return zones
}
export async function getZoneForecast(id: string, signal?: AbortSignal): Promise<ForecastResult> {
  const response = await fetch(root + '/zones/' + encodeURIComponent(id), { credentials: 'same-origin', cache: 'no-store', signal })
  await check(response)
  const result: ForecastResult = await response.json()
  if (result.zone.id !== id) throw new Error('Invalid zone response.')
  if (result.status === 'Available') {
    const p = result.prediction
    if (!p || p.version !== 1 || p.status !== 'Available' || p.capacity !== result.zone.capacity ||
      p.estimates.length !== 2 || new Set(p.estimates.map(e => e.horizonMinutes)).size !== 2 ||
      p.estimates.some(e => ![30, 60].includes(e.horizonMinutes) || !Number.isInteger(e.availableSpaces) || e.availableSpaces < 0 || e.availableSpaces > p.capacity)) throw new Error('Invalid forecast response.')
  }
  return result
}
export async function recordObservation(zone: ForecastZone, occupied: number, verified: boolean): Promise<Observation> {
  const csrf = await fetch('/api/auth/csrf', { credentials: 'same-origin', cache: 'no-store' })
  await check(csrf)
  const { requestToken } = await csrf.json() as {requestToken?: string}
  if (!requestToken) throw new Error('Missing secure request token.')
  const response = await fetch(root + '/zones/' + encodeURIComponent(zone.id) + '/observations', {
    method: 'POST', credentials: 'same-origin', cache: 'no-store',
    headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': requestToken },
    body: JSON.stringify({ capacity: zone.capacity, occupied, verified }),
  })
  await check(response)
  return await response.json()
}
