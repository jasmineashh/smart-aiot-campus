import sys
import tempfile
import unittest
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'scripts'))
from evaluate_final_lpr import match_boxes, detection_summary, check_leakage, wilson, score_row, vehicle_boxes, protocol_check

class FinalEvaluationTests(unittest.TestCase):
    def test_protocol(self):
        self.assertEqual(len(protocol_check()),64)
    def test_one_to_one(self):
        box=(0,0,10,10)
        self.assertEqual(match_boxes([box,box],[box]),[(0,0,1.)])
    def test_no_overlap(self):
        self.assertEqual(match_boxes([(0,0,1,1)],[(2,2,3,3)]),[])
    def test_detection_counts(self):
        d=detection_summary([.8],2,3)
        self.assertEqual((d['tp'],d['fp'],d['fn']),(1,1,2))
        self.assertAlmostEqual(d['f1'],.4)
    def test_leakage(self):
        a=dict(group='g',source='s',image_sha256='h',split='train')
        check_leakage([a,dict(a)])
        for key in ('group','source','image_sha256'):
            b=dict(group='G',source='S',image_sha256='H',split='test');b[key]=a[key]
            with self.assertRaises(ValueError): check_leakage([a,b])
    def test_wilson(self):
        lo,hi=wilson(90,100);self.assertLess(lo,.9);self.assertGreater(hi,.9)
    def test_missed_plate(self):
        r=score_row(Path('dummy.jpg'),('AB','123'),('',''),'MissedPlate',False,False,10)
        self.assertEqual((r['exact'],r['edits'],r['gt_chars']),(0,5,5))
    def test_vehicle_annotation(self):
        with tempfile.TemporaryDirectory() as td:
            p=Path(td)/'label.txt';p.write_text('0 0.5 0.5 0.5 0.5\n')
            self.assertEqual(vehicle_boxes(p),[(.25,.25,.75,.75)])
            p.write_text('1 0.5 0.5 0.5 0.5\n')
            with self.assertRaises(ValueError): vehicle_boxes(p)

if __name__=='__main__': unittest.main()
