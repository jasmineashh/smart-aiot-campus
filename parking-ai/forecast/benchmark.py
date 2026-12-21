"""Leakage-aware Birmingham parking availability benchmark. No database access."""
from __future__ import annotations
import argparse
from bisect import bisect_left, bisect_right
from collections import Counter, defaultdict
import csv
from dataclasses import dataclass
from datetime import datetime, timedelta
import hashlib
import json
import math
from pathlib import Path
import platform
import statistics
import sys

HORIZONS = (30, 60)
TOLERANCE = timedelta(minutes=7, seconds=30)
FEATURES = ("current_fraction", "lag30_fraction", "lag60_fraction", "past_hour_mean",
            "daily_fraction", "weekly_fraction", "lag30_missing", "lag60_missing",
            "daily_missing", "weekly_missing", "capacity_log", "hour_sin", "hour_cos",
            "weekday_sin", "weekday_cos")
CANDIDATES = ("persistence", "daily", "weekly", "ridge", "hist_gradient_boosting")
VERSION = 1

@dataclass(frozen=True)
class Observation:
    lot: str
    time: datetime
    capacity: int
    occupied: int

    @property
    def fraction(self):
        return self.occupied / self.capacity

@dataclass(frozen=True)
class Example:
    lot: str
    origin: datetime
    target_time: datetime
    capacity: int
    x: tuple
    y: float

def digest(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()

def read_data(path):
    audit = Counter()
    groups = defaultdict(set)
    with open(path, encoding="utf-8-sig", newline="") as file:
        reader = csv.DictReader(file)
        headers = {"SystemCodeNumber", "Capacity", "Occupancy", "LastUpdated"}
        if not reader.fieldnames or not headers.issubset(reader.fieldnames):
            raise ValueError("Expected UCI dataset.csv with original headers.")
        for row in reader:
            audit["raw_rows"] += 1
            try:
                lot = row["SystemCodeNumber"].strip()
                when = datetime.fromisoformat(row["LastUpdated"].strip())
                capacity = int(row["Capacity"])
                occupied = int(row["Occupancy"])
                if not lot or when.tzinfo is not None or capacity <= 0 or not 0 <= occupied <= capacity:
                    raise ValueError()
            except (ValueError, TypeError, AttributeError):
                audit["invalid_or_missing_rows"] += 1
                continue
            key = (lot, when)
            pair = (capacity, occupied)
            if pair in groups[key]:
                audit["identical_duplicates"] += 1
            groups[key].add(pair)
    data = []
    for (lot, when), pairs in groups.items():
        if len(pairs) != 1:
            audit["conflicting_timestamp_rows_excluded_distinct"] += len(pairs)
            audit["conflicting_timestamps"] += 1
            continue
        cap, occ = next(iter(pairs))
        data.append(Observation(lot, when, cap, occ))
    data.sort(key=lambda r: (r.lot, r.time))
    audit["valid_unique_rows"] = len(data)
    if not data:
        raise ValueError("No valid observations.")
    by_lot = defaultdict(list)
    for r in data:
        by_lot[r.lot].append(r)
    gaps = [(b.time-a.time).total_seconds()/60 for group in by_lot.values()
            for a,b in zip(group,group[1:]) if a.time.date() == b.time.date()]
    audit["lots"] = len(by_lot)
    audit["lots_with_capacity_changes"] = sum(len({r.capacity for r in group}) > 1 for group in by_lot.values())
    audit["same_day_gaps_over_45m"] = sum(g > 45 for g in gaps)
    return data, {**audit, "sha256": digest(path), "first": min(r.time for r in data).isoformat(),
                  "last": max(r.time for r in data).isoformat(),
                  "median_same_day_gap_minutes": statistics.median(gaps) if gaps else None,
                  "time_basis": "original naive local wall-clock; no invented UTC conversion"}

def split_dates(data):
    dates = sorted({r.time.date() for r in data})
    if len(dates) < 10:
        raise ValueError("Need at least 10 observed dates.")
    val_start = dates[int(len(dates)*0.70)]
    test_start = dates[int(len(dates)*0.85)]
    return val_start, test_start

def split_at(when, cutoffs):
    d = when.date()
    return "train" if d < cutoffs[0] else "validation" if d < cutoffs[1] else "test"

def nearest(times, rows, desired, lower, upper, capacity):
    if upper <= lower:
        return None
    index = bisect_left(times, desired, lower, upper)
    eligible = [rows[j] for j in (index-1,index) if lower <= j < upper
                and rows[j].capacity == capacity and abs(rows[j].time-desired) <= TOLERANCE]
    return min(eligible, key=lambda r: (abs(r.time-desired),r.time)) if eligible else None

def examples(data, horizon, cutoffs, allowed=("train","validation","test")):
    lots = defaultdict(list)
    for r in data:
        lots[r.lot].append(r)
    result = {k: [] for k in ("train","validation","test")}
    for lot, rows in lots.items():
        rows.sort(key=lambda r:r.time)
        times = [r.time for r in rows]
        for i, r in enumerate(rows):
            partition = split_at(r.time,cutoffs)
            if partition not in allowed:
                continue
            target = nearest(times, rows, r.time+timedelta(minutes=horizon), i+1, len(rows), r.capacity)
            if target is None or target.time.date() != r.time.date() or split_at(target.time,cutoffs) != split_at(r.time,cutoffs):
                continue
            lag_rows = [nearest(times,rows,r.time-timedelta(minutes=m),0,i,r.capacity) for m in (30,60,1440,10080)]
            past = rows[bisect_left(times,r.time-timedelta(minutes=60),0,i+1):i+1]
            mean = statistics.mean(p.fraction for p in past if p.capacity == r.capacity)
            l30,l60,daily,weekly = [p.fraction if p else r.fraction for p in lag_rows]
            hour = (r.time.hour*60+r.time.minute+r.time.second/60)/1440*2*math.pi
            weekday = r.time.weekday()/7*2*math.pi
            x = (r.fraction,l30,l60,mean,daily,weekly,*[float(p is None) for p in lag_rows],
                 math.log(r.capacity),math.sin(hour),math.cos(hour),math.sin(weekday),math.cos(weekday))
            result[partition].append(Example(lot,r.time,target.time,r.capacity,x,target.fraction))
    return result

def model_for(name):
    if name == "ridge":
        from sklearn.pipeline import make_pipeline
        from sklearn.preprocessing import StandardScaler
        from sklearn.linear_model import Ridge
        return make_pipeline(StandardScaler(),Ridge(alpha=10.0))
    if name == "hist_gradient_boosting":
        from sklearn.ensemble import HistGradientBoostingRegressor
        return HistGradientBoostingRegressor(max_iter=150,max_leaf_nodes=31,learning_rate=0.06,
                                             l2_regularization=1.0,early_stopping=False,random_state=42)
    return None

def fit(name, rows):
    model = model_for(name)
    if model is not None:
        model.fit([r.x for r in rows],[r.y for r in rows])
    return model

def predict(name, model, rows):
    if name in ("persistence","daily","weekly"):
        index = {"persistence":0,"daily":4,"weekly":5}[name]
        raw = [r.x[index] for r in rows]
    else:
        raw = model.predict([r.x for r in rows])
    return [max(0.0,min(1.0,float(v))) for v in raw]

def metrics(rows, predictions, by_lot=True):
    if not rows or len(rows) != len(predictions):
        raise ValueError("Empty or mismatched evaluation cohort.")
    err = [(r.y-p)*100 for r,p in zip(rows,predictions)]
    slot = [(r.y-p)*r.capacity for r,p in zip(rows,predictions)]
    res = {"n":len(rows),"mae_percentage_points":statistics.mean(map(abs,err)),
           "rmse_percentage_points":math.sqrt(statistics.mean(v*v for v in err)),
           "mae_available_spaces":statistics.mean(map(abs,slot)),
           "rmse_available_spaces":math.sqrt(statistics.mean(v*v for v in slot)),
           "daily_lag_coverage":statistics.mean(1-r.x[8] for r in rows),
           "weekly_lag_coverage":statistics.mean(1-r.x[9] for r in rows)}
    if by_lot:
        lots = defaultdict(list)
        for r,p in zip(rows,predictions):
            lots[r.lot].append((r,p))
        res["per_lot"] = {lot:metrics([a for a,b in pairs],[b for a,b in pairs],False) for lot,pairs in sorted(lots.items())}
    return res

def save_json(path, obj):
    with open(path,"x",encoding="utf-8") as f:
        json.dump(obj,f,indent=2,allow_nan=False)
        f.write("\n")

def config(data_path, audit, cuts):
    import sklearn
    return {"version":VERSION,"dataset_sha256":audit["sha256"],"code_sha256":digest(__file__),
            "python":platform.python_version(),"sklearn":sklearn.__version__,
            "validation_start":str(cuts[0]),"test_start":str(cuts[1]),"horizons_minutes":list(HORIZONS),
            "target_tolerance_seconds":TOLERANCE.total_seconds(),"features":list(FEATURES),
            "selection_metric":"minimum validation MAE percentage points; tie by fixed candidate order",
            "training_policy":"train-only fit; frozen estimators; no refit on test",
            "source":"UCI Parking Birmingham, DOI 10.24432/C51K5Z; external benchmark, not AAST"}

def validate(data_path, out):
    import joblib
    data,audit=read_data(data_path)
    cuts=split_dates(data)
    if out.exists():
        raise ValueError("Output directory already exists; use a new folder for a new validation run.")
    out.mkdir(parents=True)
    meta=config(data_path,audit,cuts)
    meta["audit"]=audit
    meta["selection"]={}
    for h in HORIZONS:
        parts=examples(data,h,cuts,allowed=("train","validation"))
        train,val=parts["train"],parts["validation"]
        if not train or not val:
            raise ValueError("Empty split.")
        scores,models={},{}
        for name in CANDIDATES:
            models[name]=fit(name,train)
            scores[name]=metrics(val,predict(name,models[name],val))
        winner=min(CANDIDATES,key=lambda n:scores[n]["mae_percentage_points"])
        model_path=out/f"model_{h}.joblib"
        joblib.dump({"selected":winner,"estimator":models[winner]},model_path)
        meta["selection"][str(h)]={"selected":winner,"model_sha256":digest(model_path),
            "split_counts":{k:len(parts[k]) for k in ("train","validation")},"validation_scores":scores}
        print(f"{h} min: {winner}; validation MAE={scores[winner]['mae_percentage_points']:.4f} pp; train={len(train)}, val={len(val)}",flush=True)
    save_json(out/"frozen_validation.json",meta)
    print("PASS: validation completed and models frozen. No test metrics calculated.")

def evaluate(data_path,out):
    import joblib
    if (out/"heldout_test.json").exists():
        raise ValueError("Held-out result already exists; do not repeat final evaluation.")
    with open(out/"frozen_validation.json",encoding="utf-8") as f:
        frozen=json.load(f)
    data,audit=read_data(data_path)
    cuts=split_dates(data)
    expected=config(data_path,audit,cuts)
    if any(frozen.get(k)!=v for k,v in expected.items()):
        raise ValueError("Freeze mismatch: data, code, environment or protocol changed.")
    report={"protocol":expected,"results":{}}
    for h in HORIZONS:
        choice=frozen["selection"][str(h)]
        model_path=out/f"model_{h}.joblib"
        if digest(model_path)!=choice["model_sha256"]:
            raise ValueError("Frozen model hash mismatch.")
        bundle=joblib.load(model_path) # only the locally generated trusted artifact
        if bundle["selected"]!=choice["selected"]:
            raise ValueError("Frozen selection mismatch.")
        rows=examples(data,h,cuts,allowed=("test",))["test"]
        winner=bundle["selected"]
        scores={n:metrics(rows,predict(n,None,rows)) for n in CANDIDATES[:3]}
        scores[winner]=metrics(rows,predict(winner,bundle["estimator"],rows))
        report["results"][str(h)]={"selected":winner,"test_scores":scores}
        print(f"{h} min: {winner}; held-out MAE={scores[winner]['mae_percentage_points']:.4f} pp; persistence={scores['persistence']['mae_percentage_points']:.4f} pp; n={len(rows)}",flush=True)
    save_json(out/"heldout_test.json",report)
    print("PASS: frozen held-out benchmark complete; not campus forecast accuracy.")

def main():
    p=argparse.ArgumentParser()
    p.add_argument("mode",choices=("validate","evaluate"))
    p.add_argument("--csv",required=True,type=Path)
    p.add_argument("--out",required=True,type=Path)
    args=p.parse_args()
    if args.mode=="validate":
        validate(args.csv,args.out)
    else:
        evaluate(args.csv,args.out)

if __name__=="__main__":
    main()
