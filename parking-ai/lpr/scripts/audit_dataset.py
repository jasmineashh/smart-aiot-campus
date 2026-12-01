"""Read-only EALPR inventory and structural validation (Python 3.11)."""
import argparse
from collections import Counter, defaultdict
import hashlib
import json
import math
from pathlib import Path
import re

from PIL import Image, __version__ as pillow_version

IMAGE_EXTENSIONS = {'.jpg', '.jpeg', '.png'}
PLATE_PATTERN = re.compile(r'^(\d+)_license_plate_\d+$')
CHARACTER_PATTERN = re.compile(r'^(\d+_license_plate_\d+)-(.+)-(\d+)$')


def read_classes(path):
    names = path.read_text(encoding='utf-8-sig').splitlines()
    names = [name.strip() for name in names]
    if not names or any(not name for name in names) or len(set(names)) != len(names):
        raise ValueError(f'Invalid class definitions: {path}')
    return names


def inventory(folder):
    files = sorted(p for p in folder.iterdir() if p.is_file())
    images = defaultdict(list)
    other = []
    for path in files:
        if path.suffix.lower() in IMAGE_EXTENSIONS:
            images[path.stem].append(path)
        else:
            other.append(path.name)
    return images, other


def inspect_images(folder):
    images, other = inventory(folder)
    hashes = defaultdict(list)
    bad = []
    sizes = []
    usable = set()
    for stem, paths in images.items():
        for path in paths:
            try:
                digest = hashlib.sha256(path.read_bytes()).hexdigest()
                hashes[digest].append(path.name)
                with Image.open(path) as image:
                    image.verify()
                with Image.open(path) as image:
                    image.load()
                    sizes.append(image.size)
                if len(paths) == 1:
                    usable.add(stem)
            except (OSError, ValueError, SyntaxError, Image.DecompressionBombError):
                bad.append(path.name)
    return images, usable, {
        'image_files': sum(map(len, images.values())),
        'other_files': other,
        'duplicate_stems': {k: [p.name for p in v] for k, v in images.items() if len(v) > 1},
        'unreadable_images': bad,
        'readable_unique_stems': len(usable),
        'exact_duplicate_groups': [v for v in hashes.values() if len(v) > 1],
        'dimensions': {
            'min_width': min((w for w, h in sizes), default=None),
            'max_width': max((w for w, h in sizes), default=None),
            'min_height': min((h for w, h in sizes), default=None),
            'max_height': max((h for w, h in sizes), default=None),
        },
    }


def parse_box(line, class_count):
    fields = line.split()
    if len(fields) != 5:
        raise ValueError('expected five fields')
    try:
        cls = int(fields[0])
        x, y, w, h = map(float, fields[1:])
    except ValueError as exc:
        raise ValueError('invalid numeric field') from exc
    if not 0 <= cls < class_count:
        raise ValueError('unknown class ID')
    if not all(math.isfinite(v) and 0 <= v <= 1 for v in (x, y, w, h)) or w == 0 or h == 0:
        raise ValueError('invalid normalized coordinate')
    # Allow only tiny rounding errors at image boundaries.
    eps = 1e-6
    if min(x-w/2, y-h/2) < -eps or max(x+w/2, y+h/2) > 1+eps:
        raise ValueError('box extends beyond image')
    return cls, x, y, w, h


def inspect_labels(folder, images, usable):
    classes = read_classes(folder / 'classes.txt')
    labels = {p.stem: p for p in sorted(folder.iterdir())
              if p.is_file() and p.suffix.lower() == '.txt' and p.name.lower() != 'classes.txt'}
    errors = []
    empty = []
    counts = Counter()
    valid_pairs = {}
    for stem, path in labels.items():
        try:
            lines = path.read_text(encoding='utf-8-sig').splitlines()
        except (OSError, UnicodeError):
            errors.append({'file': path.name, 'reason': 'cannot read label'})
            continue
        boxes = []
        failed = False
        for n, line in enumerate(lines, 1):
            if not line.strip():
                continue
            try:
                boxes.append(parse_box(line, len(classes)))
            except ValueError as exc:
                errors.append({'file': path.name, 'line': n, 'reason': str(exc)})
                failed = True
        if not boxes and not failed:
            empty.append(path.name)
        if len(set(boxes)) != len(boxes):
            errors.append({'file': path.name, 'reason': 'duplicate annotation row'})
            failed = True
        if not failed and boxes and stem in usable:
            valid_pairs[stem] = boxes
            counts.update(b[0] for b in boxes)
    return valid_pairs, classes, {
        'label_files': len(labels),
        'classes': classes,
        'missing_labels': sorted(set(images) - set(labels)),
        'orphan_labels': sorted(set(labels) - set(images)),
        'empty_labels': empty,
        'annotation_errors': errors,
        'valid_nonempty_pairs': len(valid_pairs),
        'valid_paired_objects': sum(counts.values()),
        'class_distribution': [{'id': i, 'name': name, 'objects': counts[i]} for i, name in enumerate(classes)],
    }


def audit(root):
    vehicle_root = root / 'EALPR Vechicles dataset'
    character_root = root / 'EALPR- LP characters dataset'
    v_images, v_usable, v_report = inspect_images(vehicle_root / 'Vehicles')
    p_images, p_usable, p_report = inspect_images(root / 'EALPR- Plates dataset')
    c_images, c_usable, c_report = inspect_images(character_root / 'Characters')
    v_pairs, v_classes, v_labels = inspect_labels(vehicle_root / 'Vehicles Labeling', v_images, v_usable)
    p_pairs, p_classes, p_labels = inspect_labels(character_root / 'Characters Labeling', p_images, p_usable)
    source_groups = defaultdict(list)
    unrecognized_plate_names = []
    for stem in sorted(p_images):
        match = PLATE_PATTERN.fullmatch(stem)
        if match:
            source_groups[match.group(1)].append(stem)
        else:
            unrecognized_plate_names.append(stem)
    char_counts = Counter()
    unrecognized_char_names = []
    unknown_char_classes = []
    missing_parent_plates = []
    for stem in sorted(c_images):
        match = CHARACTER_PATTERN.fullmatch(stem)
        if not match:
            unrecognized_char_names.append(stem)
            continue
        parent, char, _ = match.groups()
        if char not in p_classes:
            unknown_char_classes.append(stem)
        elif stem in c_usable:
            char_counts[char] += 1
        if parent not in p_images:
            missing_parent_plates.append(stem)
    return {
        'pillow_version': pillow_version,
        'vehicles': {**v_report, **v_labels},
        'plates': {**p_report, **p_labels},
        'characters': {**c_report,
            'filename_class_distribution': [{'id': i, 'name': name, 'images': char_counts[name]} for i, name in enumerate(p_classes)],
            'unrecognized_filenames': unrecognized_char_names,
            'unknown_filename_classes': unknown_char_classes,
            'missing_parent_plates': missing_parent_plates},
        'source_grouping': {
            'plate_source_groups': len(source_groups),
            'multiple_plate_source_groups': sum(len(v) > 1 for v in source_groups.values()),
            'source_groups_without_vehicle_image': sorted(set(source_groups)-set(v_images)),
            'vehicle_images_without_plate_crop': sorted(set(v_images)-set(source_groups)),
            'unrecognized_plate_filenames': unrecognized_plate_names,
        },
    }


def print_summary(report):
    for key in ('vehicles', 'plates', 'characters'):
        section = report[key]
        print(f'\n[{key.upper()}]')
        for field in ('image_files', 'readable_unique_stems', 'label_files', 'valid_nonempty_pairs', 'valid_paired_objects'):
            if field in section:
                print(f'{field}: {section[field]}')
        for field in ('unreadable_images', 'duplicate_stems', 'exact_duplicate_groups', 'missing_labels', 'orphan_labels', 'empty_labels', 'annotation_errors', 'unrecognized_filenames', 'unknown_filename_classes', 'missing_parent_plates'):
            if field in section:
                print(f'{field}: {len(section[field])}')
        print('dimensions:', section['dimensions'])
        for item in section.get('class_distribution', section.get('filename_class_distribution', [])):
            print(f"  {item['id']:2} {item['name']}: {item.get('objects', item.get('images'))}")
    print('\n[SOURCE GROUPING]')
    for key, value in report['source_grouping'].items():
        print(f'{key}: {len(value) if isinstance(value, list) else value}')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dataset', type=Path, required=True)
    parser.add_argument('--report', type=Path, required=True)
    args = parser.parse_args()
    root = args.dataset.resolve(strict=True)
    output = args.report.resolve()
    if output.is_relative_to(root):
        parser.error('Report must be outside the raw dataset.')
    report = audit(root)
    output.parent.mkdir(parents=True, exist_ok=True)
    with output.open('x', encoding='utf-8') as stream:
        json.dump(report, stream, ensure_ascii=False, indent=2)
        stream.write('\n')
    print_summary(report)
    print(f'\nAudit report saved: {output}')
    print('Audit completed. No raw dataset files changed.')


if __name__ == '__main__':
    main()
