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

for (const zoneCode of [undefined, 'CAMPUS-PLAYING-FIELD']) {
  test(`plant report preserves the photo and location with zone ${zoneCode ?? 'omitted'}`, async t => {
    const request = captureRequest(t)
    const photo = new File(['test image'], 'plant.jpg', { type: 'image/jpeg' })
    await plantIssueService.submit('East gate', 'Dry soil', photo, zoneCode)
    assert.equal(request.body.get('zoneCode'), zoneCode ?? null)
    assert.equal(request.body.get('location'), 'East gate')
    assert.equal(request.body.get('photo').name, photo.name)
    assert.equal(request.headers['X-CSRF-TOKEN'], 'test-token')
  })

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
