"""Regression tests for the read-only EALPR audit."""
import sys
import tempfile
import unittest
from pathlib import Path
from PIL import Image

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'scripts'))
from audit_dataset import parse_box, inspect_images, inspect_labels, audit


class AuditTests(unittest.TestCase):
    def test_valid_box(self):
        self.assertEqual(parse_box('0 .5 .5 .2 .4', 1), (0, .5, .5, .2, .4))

    def test_invalid_boxes(self):
        for row in ['0 .5 .5 .2', '1 .5 .5 .2 .2', '0 nan .5 .2 .2',
                    '0 .5 .5 0 .2', '0 .95 .5 .2 .2', '0 .5 .5 -1 .2',
                    'x .5 .5 .2 .2']:
            with self.subTest(row=row), self.assertRaises(ValueError):
                parse_box(row, 1)

    def test_image_and_label_inventory(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            images = root / 'images'; images.mkdir()
            labels = root / 'labels'; labels.mkdir()
            Image.new('RGB', (20, 10)).save(images / 'a.png')
            (images / 'b.png').write_bytes((images / 'a.png').read_bytes())
            (images / 'bad.png').write_bytes(b'not an image')
            (labels / 'classes.txt').write_text('plate\n', encoding='utf-8')
            (labels / 'a.txt').write_text('0 .5 .5 .2 .2\n')
            (labels / 'bad.txt').write_text('0 .5 .5 .2 .2\n')
            (labels / 'orphan.txt').write_text('0 .5 .5 .2 .2\n')
            index, usable, report = inspect_images(images)
            self.assertEqual(report['unreadable_images'], ['bad.png'])
            self.assertEqual(report['exact_duplicate_groups'], [['a.png', 'b.png']])
            pairs, _, report = inspect_labels(labels, index, usable)
            self.assertEqual(set(pairs), {'a'})
            self.assertEqual(report['missing_labels'], ['b'])
            self.assertEqual(report['orphan_labels'], ['orphan'])
            self.assertEqual(report['valid_paired_objects'], 1)

    def test_invalid_and_empty_labels(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)
            (folder / 'classes.txt').write_text('plate\n')
            (folder / 'a.txt').write_text('0 .5 .5 .2 .2\n0 .5 .5 .2 .2\n')
            (folder / 'b.txt').write_text('')
            (folder / 'c.txt').write_text('0 .5 .5 .2 .2\n0 .99 .5 .2 .2\n')
            stems = {'a', 'b', 'c'}
            pairs, _, report = inspect_labels(folder, stems, stems)
            self.assertEqual(pairs, {})
            self.assertEqual(report['empty_labels'], ['b.txt'])
            self.assertEqual(len(report['annotation_errors']), 2)

    def test_complete_audit(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            v = root / 'EALPR Vechicles dataset'
            c = root / 'EALPR- LP characters dataset'
            p = root / 'EALPR- Plates dataset'
            for folder in [v/'Vehicles', v/'Vehicles Labeling', c/'Characters', c/'Characters Labeling', p]:
                folder.mkdir(parents=True)
            (v/'Vehicles Labeling/classes.txt').write_text('License Plate\n')
            (c/'Characters Labeling/classes.txt').write_text('س\n٠\n', encoding='utf-8')
            Image.new('RGB', (40, 30)).save(v/'Vehicles/0001.jpg')
            Image.new('RGB', (20, 10)).save(p/'0001_license_plate_1.png')
            Image.new('RGB', (5, 8)).save(c/'Characters/0001_license_plate_1-س-0.png')
            (v/'Vehicles Labeling/0001.txt').write_text('0 .5 .5 .2 .2\n')
            (c/'Characters Labeling/0001_license_plate_1.txt').write_text('0 .5 .5 .2 .2\n')
            before = {x.relative_to(root): x.read_bytes() for x in root.rglob('*') if x.is_file()}
            report = audit(root)
            self.assertEqual(report['vehicles']['valid_nonempty_pairs'], 1)
            self.assertEqual(report['plates']['class_distribution'][1]['objects'], 0)
            self.assertEqual(report['characters']['filename_class_distribution'][0]['images'], 1)
            self.assertEqual(report['source_grouping']['plate_source_groups'], 1)
            self.assertEqual(before, {x.relative_to(root): x.read_bytes() for x in root.rglob('*') if x.is_file()})

if __name__ == '__main__':
    unittest.main()
