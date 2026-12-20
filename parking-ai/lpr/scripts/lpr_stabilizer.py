"""Conservative in-memory consensus. A stable candidate is not authorization."""
from dataclasses import dataclass
import math


@dataclass(frozen=True)
class StabilizationConfig:
    observations: int = 3
    max_gap_seconds: float = 1.0
    cooldown_seconds: float = 5.0
    min_box_iou: float = 0.30

    def __post_init__(self):
        if type(self.observations) is not int or self.observations < 2:
            raise ValueError('At least two observations required')
        if not all(math.isfinite(x) for x in (self.max_gap_seconds, self.cooldown_seconds, self.min_box_iou)):
            raise ValueError('Finite settings required')
        if self.max_gap_seconds <= 0 or self.cooldown_seconds < 0 or not 0 <= self.min_box_iou <= 1:
            raise ValueError('Invalid stabilization settings')


def box_iou(a, b):
    inter = max(0, min(a[2], b[2])-max(a[0], b[0])) * max(0, min(a[3], b[3])-max(a[1], b[1]))
    union = (a[2]-a[0])*(a[3]-a[1]) + (b[2]-b[0])*(b[3]-b[1]) - inter
    return inter/union if union > 0 else 0.0


def valid_box(box):
    return isinstance(box, (list, tuple)) and len(box) == 4 and all(isinstance(x, (int, float)) and math.isfinite(x) for x in box) and box[2] > box[0] and box[3] > box[1]


class Stabilizer:
    def __init__(self, config=None):
        self.config = config or StabilizationConfig()
        self.last_time = None
        self.recent = {}
        self.reset()

    def reset(self):
        self.registration = None
        self.box = None
        self.count = 0
        self.emitted = False

    def observe(self, result, timestamp):
        if not math.isfinite(timestamp):
            raise ValueError('Invalid timestamp')
        if self.last_time is not None and timestamp <= self.last_time:
            raise ValueError('Observation timestamps must strictly increase')
        if self.last_time is not None and timestamp-self.last_time > self.config.max_gap_seconds:
            self.reset()
        self.last_time = timestamp
        self.recent = {k:v for k,v in self.recent.items() if timestamp-v < self.config.cooldown_seconds}
        rows = result.get('registrations', [])
        if not isinstance(rows, list) or result.get('detected_plates') != len(rows):
            self.reset()
            return self._response('ReviewMalformedResult')
        if len(rows) != 1:
            self.reset()
            return self._response('NoPlate' if not rows else 'ReviewMultiplePlates')
        row = rows[0]
        reg = row.get('registration')
        box = row.get('detector_box')
        if row.get('status') != 'Candidate' or row.get('valid_format') is not True or not isinstance(reg, str) or not reg.strip() or not valid_box(box):
            self.reset()
            return self._response('ReviewInvalidCandidate')
        if reg != self.registration or self.box is None or box_iou(self.box, box) < self.config.min_box_iou:
            self.reset()
            self.registration = reg
        self.box = tuple(box)
        self.count = min(self.count+1, self.config.observations)
        if self.count < self.config.observations:
            return self._response('Collecting')
        if self.emitted or reg in self.recent:
            # Suppress this continuous episode, including after cooldown expires.
            self.emitted = True
            return self._response('DuplicateSuppressed')
        self.emitted = True
        self.recent[reg] = timestamp
        return self._response('StableCandidate', reg)

    def _response(self, status, event=None):
        return {'status': status, 'observations': self.count, 'registration_event': event,
                'authorization_enabled': False}
