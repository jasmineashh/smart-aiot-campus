import { useState } from 'react'
import type { CampusUser } from '../../services/authService'
import { workflowService } from '../../services/irrigationWorkflowService'
import { useResource, when } from './dashboardData'
import { Empty, Icon, Load } from './IrrigationUI'
import { Overview, Alerts, History, ZonePicker } from './Monitoring'
import { Archive, Camera, Tasks } from './Work'
import Management from './Management'
import './IrrigationRolePortal.css'

type Props = { user: CampusUser; onBack: () => void }
type Page = 'overview' | 'camera' | 'tasks' | 'bell' | 'history' | 'settings' | 'archive'

export default function IrrigationRolePortal({ user, onBack }: Props) {
  const admin = user.roles.includes('Admin')
  if (!admin && !user.roles.includes('Staff')) return null
  return <Dashboard admin={admin} onBack={onBack} />
}

function Dashboard({ admin, onBack }: { admin: boolean; onBack: () => void }) {
  const [page, navigate] = useState<Page>('overview')
  const [zoneCode, select] = useState('')
  const overview = useResource(workflowService.overview, 30000)
  const tasks = useResource(workflowService.tasks)
  const pages: [Page, string][] = [
    ['overview', 'Overview'],
    ['camera', 'Camera & AI'],
    ['tasks', admin ? 'Team tasks' : 'My tasks'],
    ['bell', 'Alerts'],
    ['history', admin ? 'Activity history' : 'History'],
  ]
  if (admin) pages.push(['settings', 'Manage'], ['archive', 'Archive'])
  const active = tasks.data?.filter((t) => t.status !== 'Completed').length

  return (
    <section className="ir" aria-label="Smart Irrigation">
      <header className="ir-main-head">
        <div>
          <button className="ir-back" onClick={onBack}>
            <Icon name="back" size={15} /> Back to overview
          </button>
          <h1>Smart Irrigation</h1>
        </div>
        <div className="ir-actions">
          <span className="ir-badge">{admin ? 'Administrator' : 'Staff'}</span>
          <button
            className="ir-btn"
            disabled={overview.refreshing}
            onClick={() => {
              overview.refresh()
              tasks.refresh()
            }}
          >
            <Icon name="refresh" size={16} /> {overview.refreshing ? 'Refreshing…' : 'Refresh overview'}
          </button>
        </div>
      </header>
      <nav className="ir-nav" aria-label="Irrigation sections">
        {pages.map(([id, title]) => (
          <button key={id} aria-current={id === page ? 'page' : undefined} onClick={() => navigate(id)}>
            <Icon name={id} />
            {title}
            {id === 'tasks' && active !== undefined && <span>{active}</span>}
          </button>
        ))}
      </nav>
      {page === 'tasks' && <Tasks admin={admin} tasks={tasks} />}
      {page === 'archive' && admin && <Archive tasks={tasks} />}
      {page === 'bell' && <Alerts />}
      {['overview', 'camera', 'history', 'settings'].includes(page) && (
        <Load resource={overview}>
          {(zones) => {
            const zone =
              zones.find((z) => z.code === zoneCode) ??
              zones.find((z) => z.code !== 'IRRIGATION-DEMO') ??
              zones[0]
            if (!zone)
              return (
                <Empty icon="pin" title="No active irrigation zones">
                  Zone setup is unavailable in this release.
                </Empty>
              )
            const picker = <ZonePicker zones={zones} code={zone.code} select={select} />
            return (
              <>
                {page !== 'overview' && <div className="ir-toolbar">{picker}</div>}
                {page === 'overview' && (
                  <Overview
                    key={zone.code}
                    zone={zone}
                    picker={picker}
                    refresh={overview.refresh}
                    checked={when(overview.at ?? null)}
                    go={navigate}
                    tasks={tasks}
                  />
                )}
                {page === 'camera' && <Camera zone={zone} />}
                {page === 'history' && <History key={zone.code} zone={zone} tasks={tasks} admin={admin} />}
                {page === 'settings' && admin && (
                  <Management zone={zone} zones={zones} refresh={overview.refresh} select={select} />
                )}
              </>
            )
          }}
        </Load>
      )}
    </section>
  )
}
