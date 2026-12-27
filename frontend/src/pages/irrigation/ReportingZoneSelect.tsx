import { useEffect, useState } from 'react'
import { irrigationService, type IrrigationZone } from '../../services/irrigationService'

interface Props {
  value: string
  onChange: (code: string) => void
  disabled: boolean
}

export default function ReportingZoneSelect({ value, onChange, disabled }: Props) {
  const [zones, setZones] = useState<IrrigationZone[] | null>(null)

  useEffect(() => {
    const controller = new AbortController()
    irrigationService.getReportingZones(controller.signal)
      .then(setZones)
      .catch(() => {
        if (!controller.signal.aborted) setZones([])
      })
    return () => controller.abort()
  }, [])

  return (
    <label>
      Irrigation zone (optional)
      <select value={value} disabled={disabled || !zones?.length} onChange={event => onChange(event.target.value)}>
        <option value="">
          {zones === null ? 'Loading zones…' : zones.length ? 'Not sure / Other location' : 'No zones available — use campus location'}
        </option>
        {zones?.map(zone => <option key={zone.code} value={zone.code}>{zone.name}</option>)}
      </select>
    </label>
  )
}
