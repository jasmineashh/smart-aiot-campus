import sys
from pathlib import Path
from datetime import datetime,timedelta,timezone
import unittest
from http.client import HTTPConnection
from http.server import HTTPServer
from threading import Thread
sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
import forecast_api as api
import benchmark as b

class FakeModel:
    def __init__(self,value):self.value=value
    def predict(self,x):return [self.value]

class Tests(unittest.TestCase):
    def setUp(self):
        self.origin=datetime(2026,12,21,10,tzinfo=timezone.utc)
        self.rows=[api.Observation(self.origin-timedelta(minutes=m),100,40) for m in (60,30,0)]
        self.models={30:FakeModel(0.35),60:FakeModel(1.3)}
    def payload(self,rows=None):
        return {"version":1,"capacity":100,"observations":[{"observedAt":r.instant.isoformat(),
                "capacity":r.capacity,"occupied":r.occupied} for r in (rows if rows is not None else self.rows)]}
    def test_prediction_and_bounds(self):
        r=api.infer(self.payload(),self.models,timezone.utc,self.origin)
        self.assertEqual(r["status"],"Available")
        self.assertEqual([x["availableSpaces"] for x in r["estimates"]],[65,0])
    def test_stale(self):
        self.assertEqual(api.infer(self.payload(),self.models,timezone.utc,self.origin+timedelta(minutes=11))["status"],"Stale")
    def test_insufficient(self):
        r=api.infer(self.payload(self.rows[-1:]),self.models,timezone.utc,self.origin)
        self.assertEqual(r["status"],"InsufficientHistory")
        self.assertEqual(r["estimates"],[])
    def test_future(self):
        with self.assertRaises(api.InvalidInput):
            api.infer(self.payload(),self.models,timezone.utc,self.origin-timedelta(seconds=1))
    def test_order(self):
        with self.assertRaises(api.InvalidInput):api.parse_request(self.payload(list(reversed(self.rows))))
    def test_capacity(self):
        p=self.payload();p["observations"][-1]["occupied"]=101
        with self.assertRaises(api.InvalidInput):api.parse_request(p)
    def test_outside_hours(self):
        rows=[api.Observation(r.instant+timedelta(hours=7),r.capacity,r.occupied) for r in self.rows]
        r=api.infer(self.payload(rows),self.models,timezone.utc,rows[-1].instant)
        self.assertEqual(r["status"],"OutsideBenchmarkHours")
    def test_feature_parity(self):
        rows=[b.Observation("a",r.instant.replace(tzinfo=None),r.capacity,r.occupied) for r in self.rows]
        rows.append(b.Observation("a",rows[-1].time+timedelta(minutes=30),100,50))
        start=self.origin.date()+timedelta(days=1)
        training=b.examples(rows,30,(start,start+timedelta(days=1)))["train"][-1]
        vector,_,_=api.feature_vector(self.rows,timezone.utc)
        self.assertEqual(vector,training.x)
    def test_health_auth(self):
        server=HTTPServer(("127.0.0.1",0),api.Handler);server.key=b"x"*32
        worker=Thread(target=server.serve_forever,daemon=True);worker.start()
        try:
            c=HTTPConnection("127.0.0.1",server.server_port,timeout=2)
            c.request("GET","/v1/health");self.assertEqual(c.getresponse().status,401);c.close()
            c=HTTPConnection("127.0.0.1",server.server_port,timeout=2)
            c.request("GET","/v1/health",headers={"X-Forecast-Service-Key":"x"*32})
            response=c.getresponse();self.assertEqual(response.status,200);response.read();c.close()
        finally:server.shutdown();server.server_close();worker.join()
if __name__=="__main__":unittest.main()
