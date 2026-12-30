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
}
