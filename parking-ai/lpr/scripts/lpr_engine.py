"""Local two-stage Egyptian LPR inference. Candidates are never authorizations."""
import hashlib
import math
import time
from pathlib import Path
from evaluate_easyocr import CLASSES, canonical_parts

PARKING = Path(__file__).resolve().parents[2]
HASHES = {
    'plate_detector_v1.pt': '7a3c1d8cfb66a5bc386ca538edb1758096719f220d723d9bb8cd77be0800529f',
    'character_detector_v1.pt': 'efd39c8ff5c8e7fdc893af50fd581b654b8c54b09788804b97aeeb8d763c5d3a',
}
PD_CONF, CD_CONF, IOU, PADDING = .803, .60, .50, .03


def reconstruct(detections):
    for d in detections:
        if not 0 <= d['class_id'] < len(CLASSES):
            raise ValueError('Unknown character class')
    letters = sorted((d for d in detections if d['class_id'] < 17), key=lambda d: -d['x'])
    digits = sorted((d for d in detections if d['class_id'] >= 17), key=lambda d: d['x'])
    return canonical_parts(''.join(CLASSES[d['class_id']] for d in letters + digits))


def recognition_status(parts, detections):
    if not detections:
        return 'NoCharacters'
    if any(d['class_id'] == 17 for d in detections):
        return 'UnsupportedCharacter'
    if len(parts[0]) not in (2, 3) or len(parts[1]) not in (3, 4):
        return 'InvalidFormat'
    return 'Candidate'


def padded_box(box, width, height, padding=PADDING):
    x1, y1, x2, y2 = box
    px, py = (x2-x1)*padding, (y2-y1)*padding
    return [max(0, min(width, math.floor(x1-px))),
            max(0, min(height, math.floor(y1-py))),
            max(0, min(width, math.ceil(x2+px))),
            max(0, min(height, math.ceil(y2+py)))]


class LPREngine:
    def __init__(self, models=None):
        import cv2
        import numpy as np
        from ultralytics import YOLO, settings
        self.cv2, self.np = cv2, np
        models = Path(models) if models else PARKING / 'models' / 'yolo'
        for name, expected in HASHES.items():
            with (models/name).open('rb') as f:
                if hashlib.file_digest(f, 'sha256').hexdigest() != expected:
                    raise ValueError(f'Model checksum mismatch: {name}')
        settings.update({'sync': False})
        self.plate = YOLO(str(models/'plate_detector_v1.pt'))
        self.char = YOLO(str(models/'character_detector_v1.pt'))
        if len(self.plate.names) != 1 or [self.char.names[i] for i in range(27)] != CLASSES:
            raise ValueError('Model class mapping mismatch')

    def read_image(self, source):
        if isinstance(source, self.np.ndarray):
            image = source
        else:
            image = self.cv2.imdecode(self.np.fromfile(str(source), dtype=self.np.uint8), self.cv2.IMREAD_COLOR)
        if image is None or not image.size or image.ndim != 3 or image.shape[2] != 3 or image.dtype != self.np.uint8:
            raise ValueError('Expected a nonempty BGR uint8 image')
        return image

    def warmup(self):
        blank = self.np.full((128,384,3),255,dtype=self.np.uint8)
        self.recognize_crop(blank)
        self.recognize_vehicle(blank)

    def recognize_crop(self, source, confidence=CD_CONF):
        start = time.perf_counter()
        image = self.read_image(source)
        # Match Colab threshold sweep: low-confidence NMS, then threshold filtering.
        result = self.char.predict(image, imgsz=640, conf=.10, iou=IOU, device='cpu', verbose=False, max_det=30)[0]
        ds = []
        for b in result.boxes:
            score = float(b.conf.item())
            if score < confidence:
                continue
            coords = b.xyxy[0].cpu().tolist()
            ds.append({'class_id': int(b.cls.item()), 'confidence': score, 'x': (coords[0]+coords[2])/2, 'box': coords})
        parts = reconstruct(ds)
        status = recognition_status(parts, ds)
        return {'parts': parts, 'registration': ' '.join(parts).strip(), 'status': status,
                'valid_format': len(parts[0]) in (2,3) and len(parts[1]) in (3,4),
                'min_character_confidence': min((d['confidence'] for d in ds), default=0.0),
                'detections': ds, 'latency_ms': (time.perf_counter()-start)*1000,
                'authorization_enabled': False}

    def recognize_vehicle(self, source):
        start = time.perf_counter()
        image = self.read_image(source)
        h,w = image.shape[:2]
        result = self.plate.predict(image, imgsz=640, conf=PD_CONF, iou=IOU, device='cpu', verbose=False, max_det=20)[0]
        rows = []
        for b in result.boxes:
            raw = b.xyxy[0].cpu().tolist()
            x1,y1,x2,y2 = crop = padded_box(raw,w,h)
            if x2<=x1 or y2<=y1:
                r = {'registration':'','status':'InvalidCrop','valid_format':False,'detections':[]}
            else:
                r = self.recognize_crop(image[y1:y2,x1:x2].copy())
            r.update({'detector_box':raw,'plate_box':crop,'plate_confidence':float(b.conf.item()),'authorization_enabled':False})
            rows.append(r)
        return {'detected_plates':len(rows),'registrations':rows,'latency_ms':(time.perf_counter()-start)*1000,'device':'cpu','authorization_enabled':False}
