import assert from 'node:assert/strict'
import test from 'node:test'
import { irrigationService } from '../src/services/irrigationService.ts'
import { plantIssueService } from '../src/services/plantIssueService.ts'
import { workflowService } from '../src/services/irrigationWorkflowService.ts'

function captureRequest(t) {
  const request = {}
  t.mock.method(globalThis, 'fetch', async (url, options) => {
    if (url === '/api/auth/csrf') return Response.json({ requestToken: 'test-token' })
    Object.assign(request, { url, ...options })
    return Response.json([])
  })
  return request
}

test('reporting zones use the role-limited reporting lookup', async t => {
  const request = captureRequest(t)
  await irrigationService.getReportingZones()
  assert.equal(request.url, '/api/irrigation/reports/zones')
  assert.equal(request.credentials, 'same-origin')
})

test('historical reports remain readable and community submission clients are retired', async t => {
  const request = captureRequest(t)
  await plantIssueService.list()
  assert.equal(request.url, '/api/irrigation/reports')
  assert.equal(request.credentials, 'same-origin')
  assert.equal(plantIssueService.submit, undefined)
  assert.equal(workflowService.addCareRequest, undefined)
})

test('operator mode changes leave both admin thresholds untouched', async t => {
  const request = captureRequest(t)
  await workflowService.mode('CAMPUS-PLAYING-FIELD', 'SCHEDULED')
  assert.equal(request.url, '/api/irrigation/workflow/mode/CAMPUS-PLAYING-FIELD')
  assert.equal(request.headers['X-CSRF-TOKEN'], 'test-token')
  assert.deepEqual(JSON.parse(request.body), { mode: 'SCHEDULED' })
})

test('threshold changes leave operating mode untouched', async t => {
  const request = captureRequest(t)
  await workflowService.thresholds('CAMPUS-PLAYING-FIELD', 30, 20)
  assert.deepEqual(JSON.parse(request.body), { soilThresholdPct: 30, minimumTankPct: 20 })
})

for (const zoneCode of [undefined, 'CAMPUS-PLAYING-FIELD']) {
  test(`direct task sends zone ${zoneCode ?? 'omitted'}`, async t => {
    const request = captureRequest(t)
    const input = { title: 'Inspect plants', location: 'East gate', instructions: '',
      priority: 'Normal', dueAt: null, staffUserId: 'gardener' }
    await workflowService.createDirectTask({ ...input, zoneCode })
    assert.deepEqual(JSON.parse(request.body), zoneCode ? { ...input, zoneCode } : input)
  })
}

test('assignment leaves zone inheritance to the server', async t => {
  const request = captureRequest(t)
  await workflowService.assignTask('Plant Issue', 'report', 'gardener')
  assert.deepEqual(JSON.parse(request.body), {
    sourceType: 'Plant Issue', sourceId: 'report', staffUserId: 'gardener',
  })
})
