export type TaskStatus = 'Assigned' | 'In Progress' | 'Completed'
export type IrrigationMode = 'AUTO' | 'MANUAL' | 'SCHEDULED'
export type WorkSource = 'Plant Issue' | 'Office Care' | 'Admin Task'

export interface CareRequest {
  id: string
  location: string
  service: 'Watering' | 'Fertilizing' | 'Plant Check'
  frequency: 'One time' | 'Weekly'
  weekday: number | null
  notes: string | null
  status: string
  createdAt: string
  requesterUserId: string
  requesterName: string
}
export interface WorkTask {
  zoneCode: string | null
  zoneName: string | null
  id: string
  sourceType: WorkSource
  sourceId: string
  title: string
  location: string
  status: TaskStatus
  createdAt: string
  completedAt: string | null
  assignedStaffId: string
  assignedStaffName: string
  requesterName: string
  photoUrl: string | null
  details?: string | null
  priority?: 'Low' | 'Normal' | 'High' | null
  dueAt?: string | null
}
export interface IrrigationStaff {
  id: string
  fullName: string
  universityId: string
}
export interface PlantReportForAdmin {
  zoneCode: string | null
  zoneName: string | null
  id: string
  location: string
  description: string | null
  status: string
  createdAt: string
  requesterUserId: string
  requesterName: string
  photoUrl: string
}
export interface ZoneOverview {
  code: string
  name: string
  mode: IrrigationMode
  soilThresholdPct: number
  minimumTankPct: number
  sensorSource: string | null
  sensorAt: string | null
  sensorRecordedAt: string | null
  rainStatus: string | null
  soilMoisturePct: number | null
  temperatureC: number | null
  humidityPct: number | null
  tankName: string | null
  tankLevelPct: number | null
  tankAt: string | null
  tankRecordedAt: string | null
  tankSource: string | null
  tankCapacityLiters: number | null
  tankEstimatedLiters: number | null
  deviceCount: number
  canSchedule: boolean
  pumpReportedState: string | null
  pumpReportedAt: string | null
  scheduleCount: number
  cameraCount: number
  lightStatus: string | null
  lightAt: string | null
  lightSource: string | null
}
export interface RegisteredDevice {
  code: string
  name: string
  type: string
  zoneName: string | null
  active: boolean
  lastSeenAt: string | null
}
export interface IrrigationAlert {
  id: string
  zoneCode: string | null
  message: string
  status: string
  severity: string
  createdAt: string
}
export interface IrrigationSchedule {
  id: string
  zoneCode: string
  label: string
  localTime: string
  days: number[]
  durationMinutes: number
  enabled: boolean
}

const prefix = '/api/irrigation/workflow'

async function request<T>(path: string, method = 'GET', data?: unknown): Promise<T> {
  const headers: Record<string, string> = { Accept: 'application/json' }
  if (method !== 'GET') {
    const csrf = await fetch('/api/auth/csrf', { credentials: 'same-origin', cache: 'no-store' })
    if (!csrf.ok) throw new Error('Your session expired. Please log in again.')
    const token = (await csrf.json() as { requestToken?: string }).requestToken
    if (!token) throw new Error('Could not get CSRF token.')
    headers['X-CSRF-TOKEN'] = token
    if (data !== undefined) headers['Content-Type'] = 'application/json'
  }
  const response = await fetch(prefix + path, {
    method, credentials: 'same-origin', cache: 'no-store', headers,
    ...(data === undefined ? {} : { body: JSON.stringify(data) }),
  })
  if (!response.ok) {
    if (response.status === 401) throw new Error('Please sign in again.')
    if (response.status === 403) throw new Error('You are not authorized for this irrigation action.')
    const detail = await response.json().catch(() => null) as { message?: string; detail?: string } | null
    throw new Error(detail?.message || detail?.detail || `Request failed (${response.status}).`)
  }
  return response.json() as Promise<T>
}

export const workflowService = {
  careRequests: () => request<CareRequest[]>('/care-requests'),
  devices: () => request<RegisteredDevice[]>('/devices'),
  alerts: () => request<IrrigationAlert[]>('/alerts'),
  staff: () => request<IrrigationStaff[]>('/staff'),
  reports: () => request<PlantReportForAdmin[]>('/reports'),
  tasks: () => request<WorkTask[]>('/tasks'),
  assignTask: (sourceType: WorkSource, sourceId: string, staffUserId: string) =>
    request<{ id: string }>('/tasks', 'POST', { sourceType, sourceId, staffUserId }),
  createDirectTask: (data: {
    zoneCode?: string
    title: string
    location: string
    instructions: string
    priority: 'Low' | 'Normal' | 'High'
    dueAt: string | null
    staffUserId: string
  }) => request<{ id: string; status: TaskStatus }>('/direct-tasks', 'POST', data),
  taskStatus: (id: string, status: TaskStatus) =>
    request<{ id: string; status: TaskStatus }>(`/tasks/${encodeURIComponent(id)}/status`, 'PATCH', { status }),
  overview: () => request<ZoneOverview[]>('/overview'),
  evaluateAuto: (code: string) => request<{ reason: string; eligibleForIrrigation: boolean; simulationOnly: boolean }>(`/auto-evaluation/${encodeURIComponent(code)}`),
  mode: (code: string, mode: IrrigationMode) =>
    request(`/mode/${encodeURIComponent(code)}`, 'PUT', { mode }),
  thresholds: (code: string, soilThresholdPct: number, minimumTankPct: number) =>
    request(`/mode/${encodeURIComponent(code)}`, 'PUT', { soilThresholdPct, minimumTankPct }),
  schedules: () => request<IrrigationSchedule[]>('/schedules'),
  createSchedule: (zoneCode: string, label: string, localTime: string, days: number[], durationMinutes: number) =>
    request('/schedules', 'POST', { zoneCode, label, localTime, days, durationMinutes }),
  disableSchedule: (id: string) => request(`/schedules/${encodeURIComponent(id)}`, 'DELETE'),
  manualPreview: (zoneCode: string, action: 'ON' | 'OFF') =>
    request<{ message: string; simulationOnly: boolean }>('/manual-preview', 'POST', { zoneCode, action }),
}
