"""Read-only EasyOCR benchmark on frozen EALPR train/validation crops."""
import argparse
import csv
import hashlib
import json
import statistics
import sys
import time
import unicodedata
from pathlib import Path

import yaml

# Explicit original EALPR class order.
CLASSES = list('أبجدرسصطعفقلمنھوى٠١٢٣٤٥٦٧٨٩')
MAP = str.maketrans('أإآىھ٠١٢٣٤٥٦٧٨٩۰۱۲۳۴۵۶۷۸۹', 'ااايه01234567890123456789')
EXPECTED = {'train': (931, 6015), 'val': (187, 1208)}
VARIANTS = ('original', 'gray', 'clahe', 'existing_four_variant')


def canonical_parts(text):
    text = unicodedata.normalize('NFKC', text).translate(MAP)
    letters = ''.join(c for c in text if '\u0621' <= c <= '\u063a' or '\u0641' <= c <= '\u064a')
    digits = ''.join(c for c in text if c in '0123456789')
    return letters, digits


def ground_truth(path):
    rows = []
    for line in path.read_text(encoding='utf-8-sig').splitlines():
        if not line.strip():
            continue
        c, x, y, w, h = line.split()
        c = int(c)
        x, y, w, h = map(float, (x, y, w, h))
        if not (0 <= c < 27 and c != 17 and 0 <= x <= 1 and 0 <= y <= 1 and 0 < w <= 1 and 0 < h <= 1):
            raise ValueError(f'Invalid annotation: {path}')
        rows.append((c, x))
    letters = sorted((r for r in rows if r[0] < 17), key=lambda r: -r[1])
    digits = sorted((r for r in rows if r[0] >= 17), key=lambda r: r[1])
    if len(letters) not in (2, 3) or len(digits) not in (3, 4):
        raise ValueError(f'Invalid registration length: {path}')
    return canonical_parts(''.join(CLASSES[c] for c, _ in letters + digits))


def edit_distance(a, b):
    row = list(range(len(b) + 1))
    for i, x in enumerate(a, 1):
        nxt = [i]
        for j, y in enumerate(b, 1):
            nxt.append(min(row[j] + 1, nxt[-1] + 1, row[j-1] + (x != y)))
        row = nxt
    return row[-1]


def candidate(results):
    # Preserve OCR token order within each text segment; sort segments spatially.
    letters, digits = [], []
    for box, text, confidence in results:
        text = text.replace('مصر', '').upper().replace('EGYPT', '')
        a, b = canonical_parts(text)
        x = sum(float(p[0]) for p in box) / len(box)
        if a:
            letters.append((x, a))
        if b:
            digits.append((x, b))
    return (''.join(s for _, s in sorted(letters, key=lambda t: -t[0])),
            ''.join(s for _, s in sorted(digits, key=lambda t: t[0])))


def load_split(root, split):
    if split not in EXPECTED:
        raise ValueError('Only train and val are permitted in this development evaluator')
    base = root / 'character_detection'
    names = yaml.safe_load((base / 'data.yaml').read_text(encoding='utf-8'))['names']
    actual = [names[i] for i in range(27)] if isinstance(names, dict) else names
    if actual != CLASSES:
        raise ValueError('Dataset class map mismatch')
    with (root / 'split_manifest.csv').open(encoding='utf-8-sig', newline='') as f:
        entries = [r for r in csv.DictReader(f) if r['dataset'] == 'plates' and r['split'] == split]
    images = {p.name: p for p in (base / 'images' / split).iterdir() if p.is_file()}
    labels = {p.name: p for p in (base / 'labels' / split).glob('*.txt')}
    n, chars = EXPECTED[split]
    if len(entries) != n or len(images) != n or len(labels) != n:
        raise ValueError('Frozen split size mismatch')
    if len({r['image'].lower() for r in entries}) != n or len({r['label'] for r in entries}) != n:
        raise ValueError('Duplicate manifest entries')
    samples = []
    for r in sorted(entries, key=lambda r: r['image']):
        image, label = images[r['image'].lower()], labels[r['label']]
        if image.stem.lower() != label.stem.lower():
            raise ValueError('Image-label mismatch')
        if hashlib.sha256(image.read_bytes()).hexdigest() != r['image_sha256']:
            raise ValueError(f'Image checksum mismatch: {image.name}')
        gt = ground_truth(label)
        if sum(map(len, gt)) != int(r['objects']):
            raise ValueError(f'Object count mismatch: {label.name}')
        samples.append((image, gt))
    if sum(sum(map(len, gt)) for _, gt in samples) != chars:
        raise ValueError('Frozen character total mismatch')
    return samples


def summarize(rows):
    n = len(rows)
    total = sum(r['gt_chars'] for r in rows)
    return {'samples': n, 'exact_match_accuracy': sum(r['exact'] for r in rows)/n,
            'cer': sum(r['edits'] for r in rows)/total,
            'letter_cer': sum(r['letter_edits'] for r in rows)/sum(r['gt_letters'] for r in rows),
            'digit_cer': sum(r['digit_edits'] for r in rows)/sum(r['gt_digits'] for r in rows),
            'valid_format_rate': sum(r['valid_format'] for r in rows)/n,
            'empty_predictions': sum(r['empty'] for r in rows),
            'mean_latency_ms': statistics.mean(r['latency_ms'] for r in rows),
            'median_latency_ms': statistics.median(r['latency_ms'] for r in rows)}


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--dataset', type=Path, required=True)
    p.add_argument('--split', choices=('train','val'), required=True)
    p.add_argument('--limit', type=int)
    p.add_argument('--output', type=Path, required=True)
    a = p.parse_args()
    if a.limit is not None and (a.limit < 1 or a.split != 'train'):
        p.error('A positive limit is allowed only for train smoke tests')
    if a.output.exists() or a.output.resolve().is_relative_to(a.dataset.resolve()):
        p.error('Choose a new output directory outside the frozen dataset')
    samples = load_split(a.dataset, a.split)
    print(f'Frozen {a.split} integrity checks passed: {len(samples)} plates', flush=True)
    if a.limit:
        samples = samples[:a.limit]
    import cv2
    import numpy as np
    import easyocr
    parking = Path(__file__).resolve().parents[2]
    sys.path.insert(0, str(parking.parent / 'biometrics' / 'face-service'))
    from read_plates import read_plate
    from plate_utils import normalize_plate
    reader = easyocr.Reader(['ar'], gpu=False, model_storage_directory=str(parking / 'models' / 'easyocr'), download_enabled=False, verbose=False)
    # Synthetic warm-up; no validation/test images used for warm-up.
    reader.readtext(np.full((80, 240, 3), 255, dtype=np.uint8), detail=1, paragraph=False)
    a.output.mkdir(parents=True)
    rows = []
    clahe = cv2.createCLAHE(clipLimit=2.0, tileGridSize=(8,8))
    for i, (path, gt) in enumerate(samples, 1):
        for variant in VARIANTS:
            start = time.perf_counter()
            if variant == 'existing_four_variant':
                plate, _, status, raw = read_plate(reader, path)
                pred = canonical_parts(raw)
                # Legacy baseline scores its actual returned plate for exact match.
                exact = bool(plate) and canonical_parts(plate) == gt
                valid = bool(plate)
            else:
                im = cv2.imdecode(np.fromfile(str(path), dtype=np.uint8), cv2.IMREAD_COLOR)
                if im is None:
                    raise ValueError(f'Cannot decode {path.name}')
                if variant != 'original':
                    im = cv2.cvtColor(im, cv2.COLOR_BGR2GRAY)
                if variant == 'clahe':
                    im = clahe.apply(im)
                results = reader.readtext(im, detail=1, paragraph=False)
                pred = candidate(results)
                valid = bool(normalize_plate(' '.join(pred)))
                exact = pred == gt
                status = 'ValidFormat' if valid else 'InvalidFormat'
            latency = (time.perf_counter() - start)*1000
            le, de = (edit_distance(x,y) for x,y in zip(gt,pred))
            rows.append({'image':path.name,'variant':variant,'ground_truth':' '.join(gt),'prediction':' '.join(pred),'status':status,'exact':int(exact),'valid_format':int(valid),'empty':int(not any(pred)),'gt_chars':sum(map(len,gt)),'gt_letters':len(gt[0]),'gt_digits':len(gt[1]),'edits':edit_distance(''.join(gt), ''.join(pred)),'letter_edits':le,'digit_edits':de,'latency_ms':latency})
        print(f'[{i}/{len(samples)}] completed four variants', flush=True)
    with (a.output/'predictions.csv').open('x',encoding='utf-8-sig',newline='') as f:
        w=csv.DictWriter(f,fieldnames=list(rows[0])); w.writeheader(); w.writerows(rows)
    report={'split':a.split,'limit':a.limit,'manifest_sha256':hashlib.sha256((a.dataset/'split_manifest.csv').read_bytes()).hexdigest(),'metrics':{v:summarize([r for r in rows if r['variant']==v]) for v in VARIANTS}}
    (a.output/'summary.json').write_text(json.dumps(report,indent=2),encoding='utf-8')
    print(json.dumps(report,indent=2))


if __name__ == '__main__':
    main()
