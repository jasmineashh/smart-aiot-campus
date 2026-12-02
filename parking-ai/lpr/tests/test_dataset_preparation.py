"""Regression tests for coordinated EALPR preparation (synthetic fixtures only)."""
import sys
import tempfile
import unittest
from pathlib import Path
from PIL import Image

for folder in (Path(__file__).resolve().parents[1] / 'scripts', Path(__file__).resolve().parent):
    sys.path.insert(0, str(folder))
from prepare_dataset import group_index, select_plates, choose_splits, prepare
from group_samples import source, identity, dhash


def report():
    return {'source_groups': [['0001', '0002'], ['0003']],
            'summary': {'source_ids': 3, 'connected_groups': 2},
            'exact_groups': [{'dataset': 'characters', 'files': ['0001_license_plate_1-م-0.png', '0002_license_plate_1-م-0.png']}],
            'near_pairs': [{'first': '0001.jpg', 'second': '0002.jpg'}],
            'identity_groups': [['0001', '0002']]}


def boxes():
    return [(c, .5, .5, .1, .1) for c in (0, 1, 18, 19, 20)]


class PreparationTests(unittest.TestCase):
    def test_source_ids_preserve_leading_zeros(self):
        self.assertEqual(source('0001_license_plate_2.png'), '0001')
        self.assertEqual(source('0001.JPG'), '0001')
        with self.assertRaises(ValueError): source('unknown.png')

    def test_group_index(self):
        self.assertEqual(group_index(report()), {'0001': '0001', '0002': '0001', '0003': '0003'})

    def test_duplicate_source_rejected(self):
        r = report(); r['source_groups'][1].append('0001')
        with self.assertRaises(ValueError): group_index(r)

    def test_cross_group_link_rejected(self):
        for field, value in [('near_pairs', [{'first':'0001.jpg','second':'0003.jpg'}]),
                             ('identity_groups', [['0001','0003']]),
                             ('exact_groups', [{'dataset':'vehicles','files':['0001.jpg','0003.jpg']}])]:
            with self.subTest(field=field):
                r=report(); r[field]=value
                with self.assertRaises(ValueError): group_index(r)

    def test_conservative_plate_filtering(self):
        pairs = {s:boxes() for s in 'abcde'}
        pairs['short'] = boxes()[:3]
        geo={'groups':[{'first':'a','second':'b','status':'VeryClose'}, {'first':'c','second':'d','status':'ManualReview'}]}
        self.assertEqual(select_plates(pairs,geo,[{'File':'a.txt'},{'File':'e.txt'}]), {'a','e'})

    def test_manifest_mismatch_rejected(self):
        with self.assertRaises(ValueError): select_plates({'a':boxes()},{'groups':[]},[])

    def test_duplicate_manifest_rejected(self):
        with self.assertRaises(ValueError): select_plates({'a':boxes()},{'groups':[]},[{'File':'a.txt'}]*2)

    def test_splits_reproducible_and_shared(self):
        rows=[{'group':str(i),'dataset':kind,'boxes':boxes()} for i in range(100) for kind in ('vehicles','plates')]
        a=choose_splits(rows); self.assertEqual(a,choose_splits(rows))
        self.assertEqual(len(a),100)
        for s, target in [('train',70),('val',15),('test',15)]:
            self.assertLessEqual(abs(list(a.values()).count(s)-target),2)
            self.assertTrue(all(any(r['dataset']==kind and a[r['group']]==s for r in rows) for kind in ('vehicles','plates')))

    def test_impossible_coverage_rejected(self):
        with self.assertRaises(ValueError): choose_splits([{'group':'one','dataset':'plates','boxes':boxes()}])

    def test_identity_order(self):
        with tempfile.TemporaryDirectory() as d:
            p=Path(d)/'plate.txt'
            p.write_text('0 .6 .5 .1 .1\n1 .8 .5 .1 .1\n20 .3 .5 .1 .1\n18 .1 .5 .1 .1\n19 .2 .5 .1 .1\n')
            self.assertEqual(identity(p), ((1,0),(18,19,20)))

    def test_hash_equal_for_identical_images(self):
        with tempfile.TemporaryDirectory() as d:
            p=Path(d)/'a.png'; q=Path(d)/'b.png'
            Image.new('RGB',(20,20),'white').save(p); q.write_bytes(p.read_bytes())
            self.assertEqual(dhash(p),dhash(q))

    def test_existing_output_rejected(self):
        with tempfile.TemporaryDirectory() as d:
            p=Path(d); out=p/'output'; out.mkdir()
            with self.assertRaisesRegex(ValueError,'Output already exists'): prepare(p/'raw',p/'reports',out)

    def test_raw_output_rejected(self):
        with tempfile.TemporaryDirectory() as d:
            p=Path(d); raw=p/'raw'; raw.mkdir()
            with self.assertRaisesRegex(ValueError,'Output inside raw dataset'): prepare(raw,p/'reports',raw/'output')

if __name__=='__main__': unittest.main()
