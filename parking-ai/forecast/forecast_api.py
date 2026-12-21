"""Serve trusted frozen benchmark models for administrator-verified campus occupancy."""
from __future__ import annotations

import argparse
from dataclasses import dataclass
from datetime import datetime, timedelta, timezone
import hashlib
import hmac
from http.server import BaseHTTPRequestHandler, HTTPServer
import json
import math
import os
from pathlib import Path
import statistics
from zoneinfo import ZoneInfo

PORT = 8766
MAX_BYTES = 512 * 1024
MAX_OBSERVATIONS = 2500
TOLERANCE = timedelta(seconds=450)
FEATURES = ("current_fraction","lag30_fraction","lag60_fraction","past_hour_mean",
            "daily_fraction","weekly_fraction","lag30_missing","lag60_missing",
            "daily_missing","weekly_missing","capacity_log","hour_sin","hour_cos",
            "weekday_sin","weekday_cos")

class InvalidInput(ValueError):
    pass

@dataclass(frozen=True)
class Observation:
    instant: datetime
    capacity: int
    occupied: int

    @property
    def fraction(self):
        return self.occupied/self.capacity

def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()

def load_models(directory):
    # Verify the local model bytes against the committed freeze before unpickling.
    import joblib
    import sklearn
    base=Path(__file__).resolve().parent
    frozen=json.loads((base/"results"/"frozen_validation_v1.json").read_text(encoding="utf-8"))
    final=json.loads((base/"results"/"heldout_test_v1.json").read_text(encoding="utf-8"))
    if frozen["sklearn"]!=sklearn.__version__ or frozen["features"]!=list(FEATURES):
        raise ValueError("Frozen model environment or feature contract mismatch.")
    if digest(base/"benchmark.py")!=frozen["code_sha256"]:
        raise ValueError("Frozen benchmark code hash mismatch. Preserve the original file bytes.")
    if any(final["protocol"].get(k)!=frozen[k] for k in ("dataset_sha256","code_sha256","sklearn","features")):
        raise ValueError("Held-out report does not match freeze.")
    models={}
    for horizon in (30,60):
        choice=frozen["selection"][str(horizon)]
        path=directory/f"model_{horizon}.joblib"
        if choice["selected"]!="hist_gradient_boosting" or final["results"][str(horizon)]["selected"]!=choice["selected"] or digest(path)!=choice["model_sha256"]:
            raise ValueError("Frozen model hash or selection mismatch.")
        obj=joblib.load(path) # Only local artifact matching committed hash.
        if obj["selected"]!=choice["selected"] or obj["estimator"].n_features_in_!=len(FEATURES):
            raise ValueError("Frozen model feature contract mismatch.")
        models[horizon]=obj["estimator"]
    return models

def parse_request(payload):
    if not isinstance(payload,dict) or type(payload.get("version")) is not int or payload["version"]!=1:
        raise InvalidInput("invalid_version")
    cap=payload.get("capacity")
    if type(cap) is not int or not 1<=cap<=100000:
        raise InvalidInput("invalid_capacity")
    rows=payload.get("observations")
    if not isinstance(rows,list) or not 1<=len(rows)<=MAX_OBSERVATIONS:
        raise InvalidInput("invalid_observations")
    observations=[]
    for row in rows:
        try:
            if not isinstance(row,dict): raise ValueError()
            stamp=row["observedAt"]
            when=datetime.fromisoformat(stamp)
            if when.tzinfo is None or when.utcoffset()!=timedelta(0): raise ValueError()
            c,o=row["capacity"],row["occupied"]
            if type(c) is not int or type(o) is not int or not 1<=c<=100000 or not 0<=o<=c:
                raise ValueError()
        except (KeyError,TypeError,ValueError,OverflowError):
            raise InvalidInput("invalid_observation") from None
        observations.append(Observation(when,c,o))
    if any(a.instant>=b.instant for a,b in zip(observations,observations[1:])):
        raise InvalidInput("observations_not_ordered")
    if observations[-1].capacity!=cap: raise InvalidInput("capacity_changed")
    return cap,observations

def feature_vector(rows,tz):
    """Uses only historical observations; seasonal lag alignment is local wall clock."""
    latest=rows[-1]
    current=latest.fraction
    origin=latest.instant
    local=origin.astimezone(tz).replace(tzinfo=None)
    previous=[r for r in rows[:-1] if r.capacity==latest.capacity]
    def nearby(want,seasonal):
        def gap(row):
            value=row.instant.astimezone(tz).replace(tzinfo=None) if seasonal else row.instant
            return abs(value-want)
        relevant=[r for r in previous if gap(r)<=TOLERANCE]
        return min(relevant,key=lambda r:(gap(r),r.instant)) if relevant else None
    lags=[nearby(origin-timedelta(minutes=m),False) for m in (30,60)]
    lags += [nearby(local-timedelta(days=d),True) for d in (1,7)]
    mean=statistics.mean(r.fraction for r in [*previous,latest] if origin-r.instant<=timedelta(hours=1))
    l30,l60,daily,weekly=[r.fraction if r else current for r in lags]
    angle=(local.hour*60+local.minute+local.second/60)/1440*2*math.pi
    weekday=local.weekday()/7*2*math.pi
    vector=(current,l30,l60,mean,daily,weekly,*[float(r is None) for r in lags],
            math.log(latest.capacity),math.sin(angle),math.cos(angle),math.sin(weekday),math.cos(weekday))
    return vector, lags, local

def infer(payload,models,tz,now=None):
    cap,rows=parse_request(payload)
    latest=rows[-1]
    now=now or datetime.now(timezone.utc)
    if latest.instant>now: raise InvalidInput("future_observation")
    result={"version":1,"status":"InsufficientHistory","asOf":latest.instant.isoformat(),
            "capacity":cap,"estimates":[],"dailyLagAvailable":False,"weeklyLagAvailable":False}
    if now-latest.instant>timedelta(minutes=10):
        result["status"]="Stale"
        return result
    vector,lags,local=feature_vector(rows,tz)
    result["dailyLagAvailable"]=lags[2] is not None
    result["weeklyLagAvailable"]=lags[3] is not None
    # Benchmark data predominantly daytime; keep all forecast targets within that window.
    if not (8<=local.hour and (local.hour*60+local.minute+60)<=16*60+30):
        result["status"]="OutsideBenchmarkHours"
        return result
    # Deliberately require recent observations matching both lags. Missing seasonal lags
    # use persistence and are exposed to the operator. Never infer from an empty zone.
    if lags[0] is None or lags[1] is None:
        return result
    estimates=[]
    for horizon in (30,60):
        raw=float(models[horizon].predict([vector])[0])
        if not math.isfinite(raw): raise ValueError("nonfinite_prediction")
        occupied=max(0.0,min(1.0,raw))
        estimates.append({"horizonMinutes":horizon,"targetAt":(latest.instant+timedelta(minutes=horizon)).isoformat(),
                          "availableSpaces":max(0,min(cap,int(round(cap*(1-occupied)))))})
    result["status"]="Available"
    result["estimates"]=estimates
    return result

class Handler(BaseHTTPRequestHandler):
    protocol_version="HTTP/1.0"
    def setup(self):
        super().setup()
        self.connection.settimeout(4)

    def log_message(self,*args):
        pass

    def send_json(self,code,data):
        raw=json.dumps(data,allow_nan=False,separators=(",",":")).encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type","application/json")
        self.send_header("Cache-Control","no-store")
        self.send_header("Content-Length",str(len(raw)))
        self.end_headers()
        self.wfile.write(raw)

    def authorized(self):
        provided=self.headers.get_all("X-Forecast-Service-Key") or []
        try:
            return len(provided)==1 and hmac.compare_digest(provided[0].encode("ascii"),self.server.key)
        except UnicodeEncodeError:
            return False

    def do_GET(self):
        if not self.authorized():
            self.send_json(401,{"error":"unauthorized"})
        elif self.path!="/v1/health":
            self.send_json(404,{"error":"not_found"})
        else:
            self.send_json(200,{"version":1,"ready":True,"source":"frozen_birmingham_model"})
    def do_POST(self):
        if not self.authorized():
            self.send_json(401,{"error":"unauthorized"});return
        if self.path!="/v1/forecast":
            self.send_json(404,{"error":"not_found"});return
        length=self.headers.get_all("Content-Length") or []
        if self.headers.get("Transfer-Encoding") or len(length)!=1 or not length[0].isascii() or not length[0].isdigit():
            self.send_json(400,{"error":"invalid_length"});return
        if len(length[0])>7 or not 0<int(length[0])<=MAX_BYTES:
            self.send_json(413,{"error":"body_too_large"});return
        if self.headers.get_content_type()!="application/json":
            self.send_json(415,{"error":"invalid_content_type"});return
        try:
            raw=self.rfile.read(int(length[0]))
            if len(raw)!=int(length[0]): raise InvalidInput("incomplete_body")
            payload=json.loads(raw)
            result=infer(payload,self.server.models,self.server.tz)
        except (InvalidInput,json.JSONDecodeError,UnicodeError,TimeoutError,RecursionError):
            self.send_json(400,{"error":"invalid_input"});return
        except Exception:
            self.send_json(503,{"error":"forecast_unavailable"});return
        self.send_json(200,result)

def main():
    arg=argparse.ArgumentParser()
    arg.add_argument("--models",required=True,type=Path)
    args=arg.parse_args()
    key=os.environ.get("ParkingForecast__ServiceKey","")
    if not 32<=len(key)<=128 or any(not 33<=ord(c)<=126 for c in key):
        raise SystemExit("Set ParkingForecast__ServiceKey to a random ASCII key (32-128 characters).")
    try:
        models=load_models(args.models)
        tz=ZoneInfo("Africa/Cairo")
    except Exception as e:
        raise SystemExit("STOP: model/timezone initialization failed ("+type(e).__name__+"). See STEP297_FORECAST.md.") from None
    # Single-request bounded service (no unbounded thread creation); local only.
    server=HTTPServer(("127.0.0.1",PORT),Handler)
    server.key=key.encode("ascii")
    server.models=models
    server.tz=tz
    print("Parking forecast v1 ready on 127.0.0.1:8766; frozen Birmingham models.",flush=True)
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        server.server_close()

if __name__=="__main__":
    main()
