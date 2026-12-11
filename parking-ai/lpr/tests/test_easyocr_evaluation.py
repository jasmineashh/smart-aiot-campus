import sys
import tempfile
import unittest
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parents[1]/'scripts'))
from evaluate_easyocr import CLASSES, canonical_parts, ground_truth, edit_distance, candidate, summarize

class EvaluationTests(unittest.TestCase):
    def test_class_map(self):
        self.assertEqual(len(CLASSES),27)
        self.assertEqual(CLASSES[14],'ھ')
        self.assertEqual(CLASSES[17],'٠')
    def test_normalization(self):
        self.assertEqual(canonical_parts('أھى ١۲٣'),('اهي','123'))
    def test_order(self):
        with tempfile.TemporaryDirectory() as d:
            p=Path(d)/'plate.txt'
            p.write_text('1 .6 .5 .1 .1\n0 .8 .5 .1 .1\n20 .3 .5 .1 .1\n18 .1 .5 .1 .1\n19 .2 .5 .1 .1\n')
            self.assertEqual(ground_truth(p),('اب','123'))
    def test_distance(self):
        self.assertEqual(edit_distance('123','13'),1)
        self.assertEqual(edit_distance('123',''),3)
        self.assertEqual(edit_distance('123','1245'),2)
    def test_candidate(self):
        box=lambda x:[[x,0],[x+1,0],[x+1,1],[x,1]]
        self.assertEqual(candidate([(box(60),'ب',.8),(box(80),'أ',.9),(box(10),'١٢٣',.7)]),('اب','123'))
    def test_summary(self):
        r={'gt_chars':5,'gt_letters':2,'gt_digits':3,'exact':0,'edits':5,'letter_edits':2,'digit_edits':3,'valid_format':0,'empty':1,'latency_ms':10}
        self.assertEqual(summarize([r])['cer'],1)

if __name__=='__main__': unittest.main()
