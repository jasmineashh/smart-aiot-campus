import type { PlantAiSuggestion as Suggestion } from '../../services/plantIssueService'
import './PlantAiSuggestion.css'

// AI suggestion for a plant issue report (plant-ai service). Reviewers only; it never changes the status.
const SYMPTOM_LABELS: Record<string, string> = {
  Downy_Mildew: 'Downy mildew',
  Healthy: 'Healthy',
  Insect_Damage: 'Insect damage',
  Leaf_Spot: 'Leaf spot',
  Mosaic: 'Mosaic',
  Powdery_Mildew: 'Powdery mildew',
  Rust: 'Rust',
}

function pct(value: number | null | undefined): string {
  return typeof value === 'number' && Number.isFinite(value) ? `${Math.round(value * 100)}%` : '—'
}

function label(symptom: string | null | undefined): string {
  return symptom ? (SYMPTOM_LABELS[symptom] ?? symptom) : 'Unknown'
}

export default function PlantAiSuggestion({ ai }: { ai: Suggestion }) {
  const [first, second] = ai.top2
  let headline: string
  let detail: string | null = null
  let tone: 'ok' | 'warn' | 'muted' = 'ok'

  if (ai.status === 'not_supported_plant') {
    headline = 'Not one of the supported plants (rose, mint, grass).'
    tone = 'muted'
  } else if (ai.status === 'unsure_plant') {
    headline = `Unsure which plant this is (maybe ${ai.plant}, ${pct(ai.plantConfidence)}).`
    tone = 'muted'
  } else if (ai.status === 'unsure_symptom') {
    headline = `${ai.plant} · unsure about the symptom`
    detail = `Possibly ${label(first?.symptom)} (${pct(first?.confidence)}) or ${label(second?.symptom)} (${pct(second?.confidence)}).`
    tone = 'warn'
  } else if (ai.symptom === 'Healthy') {
    headline = `${ai.plant} · looks healthy (${pct(ai.symptomConfidence)})`
    detail = second ? `Next possibility: ${label(second.symptom)} (${pct(second.confidence)}).` : null
  } else {
    headline = `${ai.plant} · ${label(ai.symptom)}-like symptoms (${pct(ai.symptomConfidence)})`
    detail = second ? `Also possible: ${label(second.symptom)} (${pct(second.confidence)}).` : null
    tone = 'warn'
  }

  return (
    <div className={`plant-ai plant-ai-${tone}`} aria-label="AI suggestion">
      <span className="plant-ai-badge">AI suggestion</span>
      <strong>{headline}</strong>
      {detail && <p>{detail}</p>}
      {ai.note && <p className="plant-ai-note">{ai.note}</p>}
      <small>Not a diagnosis — please confirm on site.</small>
    </div>
  )
}
