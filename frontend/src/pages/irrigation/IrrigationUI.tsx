import type { ReactNode } from 'react'

const icons = {
  overview: 'M3 3h7v7H3z M14 3h7v7h-7z M3 14h7v7H3z M14 14h7v7h-7z',
  camera: 'M3 7h4l2-3h6l2 3h4q1 0 1 2v9q0 2-2 2H4q-2 0-2-2V9q0-2 1-2 M16 13a4 4 0 1 1-8 0 4 4 0 1 1 8 0',
  tasks: 'M9 5H5v16h14V5h-4 M9 3h6v4H9z M8 13l3 3 5-6',
  bell: 'M18 10a6 6 0 0 0-12 0c0 6-3 6-3 8h18c0-2-3-2-3-8 M10 21q2 2 4 0 M12 2v2',
  history: 'M3 4v6h6 M3 10a9 9 0 1 1 1 7 M12 7v6l4 2',
  settings:
    'M3 7h4m4 0h10M3 17h10m4 0h4 M11 7a2 2 0 1 1-4 0 2 2 0 0 1 4 0 M17 17a2 2 0 1 1-4 0 2 2 0 0 1 4 0',
  archive: 'M3 4h18v4H3z M5 8v12h14V8 M10 12h4',
  refresh: 'M20 4v6h-6M4 20v-6h6 M4 9a8.5 8.5 0 0 1 16 1 M20 15a8.5 8.5 0 0 1-16-1',
  back: 'M20 12H4l6-6M4 12l6 6',
  pin: 'M19 10q0 5-7 12-7-7-7-12a7 7 0 0 1 14 0 M14.5 10a2.5 2.5 0 1 1-5 0 2.5 2.5 0 0 1 5 0',
  drop: 'M12 2C10 6 5 10 5 15a7 7 0 0 0 14 0C19 10 14 6 12 2 M9 15q0 3 3 3',
  temperature: 'M9 14V5a3 3 0 0 1 6 0v9a5 5 0 1 1-6 0 M12 8v10 M18 6h3 M18 10h2',
  humidity: 'M12 2C9 7 4 11 4 15a8 8 0 0 0 16 0c0-4-5-8-8-13 M9 17l6-6 M9 11h.1M15 17h.1',
  sun: 'M17 12a5 5 0 1 1-10 0 5 5 0 0 1 10 0 M12 2v2m0 16v2 M2 12h2m16 0h2 M5 5l1.5 1.5m11 11L19 19 M19 5l-1.5 1.5m-11 11L5 19',
  rain: 'M5 14a4 4 0 0 1 1-8 6 6 0 0 1 11.5 1A4 4 0 0 1 19 15 M9 13l-2 5 M13 15l-2 6 M17 14l-2 5',
  tank: 'M4 6a8 3 0 1 0 16 0 8 3 0 1 0-16 0 M4 6v12a8 3 0 0 0 16 0V6 M4 12q8 5 16 0',
  pump: 'M12 2v10 M6 5a9 9 0 1 0 12 0',
  info: 'M22 12a10 10 0 1 1-20 0 10 10 0 1 1 20 0 M12 11v5m0-9v.2',
  plus: 'M12 4v16M4 12h16',
  arrow: 'M4 12h16l-6-6m6 6-6 6',
  calendar: 'M4 5h16v16H4z M4 10h16 M8 3v4m8-4v4 M8 14h1m3 0h1m3 0h1M8 17h1m3 0h1',
  leaf: 'M4 21 16 9M6 19C0 3 17 7 21 3c-1 10-2 20-15 16',
}
export type SymbolName = keyof typeof icons
export function Icon({ name, size = 18 }: { name: SymbolName; size?: number }) {
  return (
    <svg
      width={size}
      height={size}
      aria-hidden="true"
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth="1.8"
      strokeLinecap="round"
      strokeLinejoin="round"
    >
      <path d={icons[name]} />
    </svg>
  )
}

export function Empty({
  title,
  children,
  icon = 'info',
}: {
  title: string
  children?: ReactNode
  icon?: SymbolName
}) {
  return (
    <div className="ir-empty">
      <Icon name={icon} size={28} />
      <strong>{title}</strong>
      {children && <p>{children}</p>}
    </div>
  )
}

export function Load<T>({
  resource,
  children,
}: {
  resource: { data?: T; error?: string; refresh: () => void }
  children: (value: T) => ReactNode
}) {
  if (resource.error)
    return (
      <div className="ir-error" role="alert">
        {resource.error}{' '}
        <button className="ir-link" onClick={resource.refresh}>
          Retry
        </button>
      </div>
    )
  if (resource.data === undefined)
    return (
      <p className="ir-loading" role="status">
        Loading…
      </p>
    )
  return children(resource.data)
}

export function Heading({
  icon,
  title,
  children,
}: {
  icon: SymbolName
  title: string
  children?: ReactNode
}) {
  return (
    <div className="ir-line">
      <h2>
        <Icon name={icon} size={20} />
        {title}
      </h2>
      {children}
    </div>
  )
}
