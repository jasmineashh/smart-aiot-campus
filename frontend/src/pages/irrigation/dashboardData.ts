import { useCallback, useEffect, useState } from 'react'

export const days = ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun']
export const when = (date: string | null) =>
  date
    ? new Date(date).toLocaleString('en-GB', {
        dateStyle: 'medium',
        timeStyle: 'short',
        timeZone: 'Africa/Cairo',
      })
    : 'No timestamp'

export const issue = (e: unknown) => (e instanceof Error ? e.message : 'Unable to complete this request.')

// Ignore late responses after a tab change, manual refresh or unmount.
export function useResource<T>(load: () => Promise<T>, interval?: number) {
  const [version, setVersion] = useState(0)
  const [state, setState] = useState<{ data?: T; error?: string; at?: string; refreshing?: boolean }>({})
  const refresh = useCallback(() => {
    setState((previous) => ({ ...previous, error: undefined, refreshing: true }))
    setVersion((n) => n + 1)
  }, [])
  useEffect(() => {
    let active = true
    let timer: number
    async function run() {
      try {
        const data = await load()
        if (active) setState({ data, at: new Date().toISOString() })
      } catch (e) {
        if (active) setState({ error: issue(e) })
      } finally {
        if (active && interval) timer = window.setTimeout(run, interval)
      }
    }
    void run()
    return () => {
      active = false
      window.clearTimeout(timer)
    }
  }, [load, interval, version])
  return { ...state, refresh }
}
