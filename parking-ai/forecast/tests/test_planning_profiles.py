import sys
from pathlib import Path
import unittest
from datetime import datetime,timedelta
sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
import benchmark as b
import build_planning_profiles as p

class Fake:
    def predict(self,x): return [0.5]

class Tests(unittest.TestCase):
    def fixture(self):
        start=datetime(2016,10,3,8)
        return [b.Observation(lot,start+timedelta(days=d,minutes=m),cap,cap//2)
                for lot,cap in [("A",50),("B",100),("C",200)] for d in range(21) for m in range(0,511,30)]
    def test_excludes_future(self):
        rows=self.fixture()
        cutoff=datetime(2016,10,24).date()
        later=b.Observation("Z",datetime(2016,11,1,9),20,20)
        self.assertEqual(p.reference_tables(rows,cutoff),p.reference_tables(rows+[later],cutoff))
    def test_capacity_bounds(self):
        profiles=p.create_profiles(self.fixture(),datetime(2016,10,24).date(),{30:Fake(),60:Fake()},[50,100,150,200])
        self.assertEqual(len(profiles),28)
        for profile in profiles:
            self.assertEqual(len(profile["points"]),14)
            for point in profile["points"]:
                self.assertEqual(point["available30"],profile["capacity"]//2)
                self.assertEqual(point["available60"],profile["capacity"]//2)
    def test_missing_remains_unknown(self):
        profiles=p.create_profiles(self.fixture()[:80]+self.fixture()[357:437],datetime(2016,10,24).date(),{30:Fake(),60:Fake()},[50])
        self.assertTrue(any(point["available30"] is None for prof in profiles for point in prof["points"]))
if __name__=="__main__":unittest.main()
