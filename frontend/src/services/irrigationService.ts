export interface IrrigationZone {
  code: string
  name: string
}

export interface SensorReading {
  id: number
  zoneCode: string
  recordedAt: string | null
  receivedAt: string
  source: string
  temperatureC: number | null
  humidityPct: number | null
  soilMoisturePct: number | null
  soilRaw: number | null
  lightStatus: string | null
  rainStatus: string | null
}

async function apiGet<T>(path: string, signal?: AbortSignal): Promise<T> {
  const response = await fetch(path, {
    credentials: 'same-origin',
    cache: 'no-store',
    signal,
  })
  if (response.status === 401) throw new Error('Please sign in to view irrigation data.')
  if (!response.ok) throw new Error(`Irrigation API unavailable (${response.status}). Check the database branch and configuration.`)
  return response.json() as Promise<T>
}

export const irrigationService = {
  getReportingZones: (signal?: AbortSignal) =>
    apiGet<IrrigationZone[]>('/api/irrigation/reports/zones', signal),

  getZones: (signal?: AbortSignal) =>
    apiGet<IrrigationZone[]>('/api/irrigation/zones', signal),

  getReadings: (zoneCode: string, limit = 24, signal?: AbortSignal) =>
    apiGet<SensorReading[]>(
      `/api/irrigation/readings?zoneCode=${encodeURIComponent(zoneCode)}&limit=${limit}`,
      signal,
    ),

  async addDemoReading(zoneCode: string): Promise<void> {
    const tokenResponse = await fetch('/api/auth/csrf', { credentials: 'same-origin', cache: 'no-store' })
    if (!tokenResponse.ok) throw new Error('Could not initialize the secure demo request.')
    const csrf = (await tokenResponse.json()) as { requestToken: string }
    const response = await fetch('/api/irrigation/readings', {
      method: 'POST',
      credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf.requestToken },
      body: JSON.stringify({
        zoneCode,
        temperatureC: 20 + Math.round(Math.random() * 140) / 10,
        humidityPct: 40 + Math.round(Math.random() * 250) / 10,
        soilMoisturePct: 25 + Math.round(Math.random() * 480) / 10,
        soilRaw: 2500,
      }),
    })
    if (!response.ok) {
      if (response.status === 403 || response.status === 404) throw new Error('Demo inserts are restricted to admins in development.')
      throw new Error(`Cannot save demo reading (${response.status}).`)
    }
  },
}
