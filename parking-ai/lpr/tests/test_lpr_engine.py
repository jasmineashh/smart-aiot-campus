import sys
import unittest
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'scripts'))
from lpr_engine import reconstruct, recognition_status, padded_box

class LocalLPRTests(unittest.TestCase):
    def test_order(self):
        ds=[{'class_id':c,'x':x} for c,x in [(5,9),(1,8),(2,7),(18,1),(19,2),(20,3),(21,4)]]
        self.assertEqual(reconstruct(ds),('سبج','1234'))
        self.assertEqual(recognition_status(reconstruct(ds),ds),'Candidate')
    def test_normalization(self):
        ds=[{'class_id':c,'x':x} for c,x in [(0,9),(14,8),(16,7),(18,1),(19,2),(20,3)]]
        self.assertEqual(reconstruct(ds),('اهي','123'))
    def test_empty(self):
        self.assertEqual(reconstruct([]),('',''))
        self.assertEqual(recognition_status(('',''),[]),'NoCharacters')
    def test_short_registration(self):
        ds=[{'class_id':5,'x':4},{'class_id':1,'x':3},{'class_id':18,'x':1}]
        self.assertEqual(recognition_status(reconstruct(ds),ds),'InvalidFormat')
    def test_zero_rejected(self):
        ds=[{'class_id':c,'x':x} for c,x in [(5,9),(1,8),(17,1),(18,2),(19,3)]]
        self.assertEqual(recognition_status(reconstruct(ds),ds),'UnsupportedCharacter')
    def test_unknown_class(self):
        with self.assertRaises(ValueError): reconstruct([{'class_id':27,'x':1}])
    def test_padding_clip(self):
        self.assertEqual(padded_box([0,0,100,100],100,100),[0,0,100,100])
        self.assertEqual(padded_box([10,10,90,90],100,100),[7,7,93,93])

if __name__=='__main__': unittest.main()
