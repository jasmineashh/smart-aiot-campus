import { irrigationService } from '../../services/irrigationService'
import { useResource } from './dashboardData'

interface Props {
  value: string
  onChange: (code: string) => void
  disabled: boolean
}

export default function ReportingZoneSelect({ value, onChange, disabled }: Props) {
  const { data: zones, error, refresh } = useResource(irrigationService.getReportingZones)

  return (
    <div>
      <label>
        Irrigation zone (optional)
        <select
          value={value}
          disabled={disabled || !zones?.length}
          onChange={(event) => onChange(event.target.value)}
        >
          <option value="">
            {error
              ? 'Zone lookup unavailable'
              : !zones
                ? 'Loading zones…'
                : zones.length
                  ? 'No linked zone'
                  : 'No zones available'}
          </option>
          {zones?.map((zone) => (
            <option key={zone.code} value={zone.code}>
              {zone.name}
            </option>
          ))}
        </select>
      </label>
      {error && (
        <p role="alert">
          Unable to load zones.{' '}
          <button type="button" className="ir-link" onClick={refresh}>
            Retry
          </button>
        </p>
      )}
    </div>
  )
}
