import csv
from datetime import datetime,timedelta
from pathlib import Path
import sys
import tempfile
import unittest
sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
import benchmark as b

class Tests(unittest.TestCase):
    def rows(self):
        start=datetime(2016,10,4,8)
        return [b.Observation(lot,start+timedelta(days=d,minutes=m),100,10+d+m//30)
                for lot in ("a","b") for d in range(20) for m in range(0,181,30)]
    def test_splits(self):
        rows=self.rows()
        cuts=b.split_dates(rows)
        p=b.examples(rows,30,cuts)
        self.assertTrue(all(p.values()))
        for key,rs in p.items():
            for r in rs:
                self.assertEqual(b.split_at(r.origin,cuts),key)
                self.assertEqual(b.split_at(r.target_time,cuts),key)
                self.assertEqual(r.origin.date(),r.target_time.date())
                self.assertGreater(r.target_time,r.origin)
    def test_past_only(self):
        rows=self.rows()
        cuts=b.split_dates(rows)
        example=b.examples(rows,30,cuts)["train"][3]
        truncated=[r for r in rows if r.time<=example.target_time]
        e=next(r for r in b.examples(truncated,30,cuts)["train"] if r.lot==example.lot and r.origin==example.origin)
        self.assertEqual(e.x,example.x)
    def test_no_target_gap(self):
        r=b.Observation("a",datetime(2016,10,4,8),100,10)
        rows=[r,b.Observation("a",r.time+timedelta(minutes=50),100,20)]
        self.assertFalse(b.examples(rows,30,b.split_dates(self.rows()))["train"])
    def test_capacity_change(self):
        r=b.Observation("a",datetime(2016,10,4,8),100,10)
        rows=[r,b.Observation("a",r.time+timedelta(minutes=30),101,20)]
        self.assertFalse(b.examples(rows,30,b.split_dates(self.rows()))["train"])
    def test_seasonal_missing_fallback(self):
        e=b.examples(self.rows(),30,b.split_dates(self.rows()))["train"][0]
        self.assertEqual(e.x[0],e.x[4])
        self.assertEqual(e.x[0],e.x[5])
        self.assertEqual(e.x[8:10],(1.0,1.0))
    def test_metrics(self):
        e=b.Example("a",datetime(2016,1,1),datetime(2016,1,1,0,30),100,(0,)*15,0.5)
        score=b.metrics([e],[0.4])
        self.assertAlmostEqual(score["mae_percentage_points"],10)
        self.assertAlmostEqual(score["mae_available_spaces"],10)
    def test_bounds(self):
        e=b.Example("a",datetime(2016,1,1),datetime(2016,1,1,0,30),100,(2,)*15,0.5)
        self.assertEqual(b.predict("persistence",None,[e]),[1])
    def test_audit(self):
        with tempfile.TemporaryDirectory() as t:
            path=Path(t)/"d.csv"
            path.write_text("SystemCodeNumber,Capacity,Occupancy,LastUpdated\na,100,10,2016-10-04 08:00:00\na,100,10,2016-10-04 08:00:00\na,100,20,2016-10-04 08:30:00\na,100,21,2016-10-04 08:30:00\na,100,101,2016-10-04 09:00:00\n")
            data,a=b.read_data(path)
            self.assertEqual(len(data),1)
            self.assertEqual(a["identical_duplicates"],1)
            self.assertEqual(a["conflicting_timestamps"],1)
            self.assertEqual(a["invalid_or_missing_rows"],1)
    def test_exact_horizons(self):
        p=b.examples(self.rows(),60,b.split_dates(self.rows()))
        self.assertTrue(all((r.target_time-r.origin)==timedelta(minutes=60) for r in p["train"]))

if __name__=="__main__":
    unittest.main()
