export type PlantIssueStatus = 'Pending' | 'In Progress' | 'Resolved'

// Optional AI suggestion from the plant-ai service (reviewers only; null when not analysed yet).
export interface PlantAiSuggestion {
  status: 'ok' | 'unsure_symptom' | 'unsure_plant' | 'not_supported_plant'
  plant: 'Grass' | 'Mint' | 'Other' | 'Rose'
  plantConfidence: number
  symptom: string | null
  symptomConfidence: number | null
  top2: { symptom: string; confidence: number }[]
  note: string | null
  modelVersion: string
  diagnosedAt: string
}

export interface PlantIssueReport {
  id: string
  location: string
  zoneCode: string | null
  zoneName: string | null
  description: string | null
  status: PlantIssueStatus
  createdAt: string
  updatedAt: string
  isMine: boolean
  photoUrl: string
  ai?: PlantAiSuggestion | null
}

async function getCsrfToken(): Promise<string> {
  const response = await fetch('/api/auth/csrf', {
    credentials: 'same-origin',
    cache: 'no-store',
    headers: { Accept: 'application/json' },
  })
  if (!response.ok) throw new Error('Unable to secure request. Please log in again.')
  const body = (await response.json()) as { requestToken?: string }
  if (!body.requestToken) throw new Error('Missing request token. Refresh and retry.')
  return body.requestToken
}

async function expectOk(response: Response): Promise<void> {
  if (response.ok) return
  if (response.status === 401) throw new Error('Your session expired. Please sign in again.')
  if (response.status === 403) throw new Error('You do not have permission to perform this action.')
  const payload = await response.json().catch(() => null) as { message?: string; detail?: string } | null
  throw new Error(payload?.message || payload?.detail || `Request failed (${response.status}).`)
}

export const plantIssueService = {
  async list(signal?: AbortSignal): Promise<PlantIssueReport[]> {
    const response = await fetch('/api/irrigation/reports', {
      credentials: 'same-origin', cache: 'no-store', signal,
      headers: { Accept: 'application/json' },
    })
    await expectOk(response)
    return response.json() as Promise<PlantIssueReport[]>
  },

  async submit(location: string, description: string, photo: File, zoneCode?: string): Promise<void> {
    const token = await getCsrfToken()
    const body = new FormData()
    body.append('location', location)
    if (zoneCode) body.append('zoneCode', zoneCode)
    body.append('description', description)
    body.append('photo', photo)
    const response = await fetch('/api/irrigation/reports', {
      method: 'POST',
      credentials: 'same-origin',
      headers: { 'X-CSRF-TOKEN': token },
      body,
    })
    await expectOk(response)
  },

  async updateStatus(id: string, status: PlantIssueStatus): Promise<void> {
    const token = await getCsrfToken()
    const response = await fetch(`/api/irrigation/reports/${encodeURIComponent(id)}/status`, {
      method: 'PATCH',
      credentials: 'same-origin',
      headers: { 'X-CSRF-TOKEN': token, 'Content-Type': 'application/json' },
      body: JSON.stringify({ status }),
    })
    await expectOk(response)
  },

  // Admin: is the plant-ai service enabled on the server?
  async aiEnabled(signal?: AbortSignal): Promise<boolean> {
    const response = await fetch('/api/irrigation/reports/ai-status', {
      credentials: 'same-origin', cache: 'no-store', signal,
      headers: { Accept: 'application/json' },
    })
    if (!response.ok) return false
    const body = await response.json().catch(() => null) as { enabled?: boolean } | null
    return body?.enabled === true
  },

  // Admin: run (or re-run) the AI suggestion for one report.
  async diagnose(id: string): Promise<void> {
    const token = await getCsrfToken()
    const response = await fetch(`/api/irrigation/reports/${encodeURIComponent(id)}/diagnose`, {
      method: 'POST',
      credentials: 'same-origin',
      headers: { 'X-CSRF-TOKEN': token },
    })
    await expectOk(response)
  },
}
