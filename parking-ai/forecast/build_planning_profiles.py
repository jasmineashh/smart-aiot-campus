"""Capacity-adjusted reference scenarios, NOT recorded occupancy or local forecasts."""
from __future__ import annotations
import argparse
from collections import defaultdict
from datetime import date
import json
import math
from pathlib import Path
from statistics import median
from benchmark import read_data, split_dates, digest
from forecast_api import load_models

DAYS=("Monday","Tuesday","Wednesday","Thursday","Friday","Saturday","Sunday")
CAPACITIES=(50,100,150,200)
MINUTE_TARGETS=range(10*60,16*60+31,30)
HORIZONS=(30,60)

def reference_tables(data, validation_start):
    """Train dates only, nearest half-hour within the benchmark tolerance."""
    lots=defaultdict(set)
    bins=defaultdict(dict)
    for r in data:
        if r.time.date()>=validation_start:
            continue
        minute=r.time.hour*60+r.time.minute+r.time.second/60
        slot=int(math.floor((minute+15)/30))*30
        if not 8*60<=slot<=16*60+30 or abs(minute-slot)>7.5:
            continue
        lots[r.lot].add(r.capacity)
        key=(r.lot,r.time.weekday(),slot)
        day=r.time.date()
        # Multiple observations in a bin on one day count once: closest timestamp wins.
        prior=bins[key].get(day)
        if prior is None or abs(minute-slot)<prior[0]:
            bins[key][day]=(abs(minute-slot),r.fraction)
    capacities={lot:next(iter(values)) for lot,values in lots.items() if len(values)==1}
    profiles={key:median(x[1] for x in rows.values()) for key,rows in bins.items()
              if len(rows)>=2 and key[0] in capacities}
    return capacities,profiles

def matched_lots(cap, lots):
    return sorted(lots,key=lambda lot:(abs(math.log(lots[lot]/cap)),lot))[:5]

def create_profiles(data,validation_start,models,capacities=CAPACITIES):
    lot_caps,tables=reference_tables(data,validation_start)
    if len(lot_caps)<2: raise ValueError("Not enough eligible reference lots.")
    output=[]
    for cap in sorted(set(capacities)):
        selected=matched_lots(cap,lot_caps)
        def fraction(weekday,minute):
            values=[tables[(lot,weekday,minute)] for lot in selected if (lot,weekday,minute) in tables]
            return median(values) if len(values)>=2 else None
        def estimate(weekday,origin,horizon):
            current=fraction(weekday,origin)
            lag30=fraction(weekday,origin-30)
            lag60=fraction(weekday,origin-60)
            if current is None or lag30 is None or lag60 is None:
                return None
            daily=fraction((weekday-1)%7,origin)
            weekly=fraction(weekday,origin)
            hour=origin/1440*2*math.pi
            day=weekday/7*2*math.pi
            x=[current,lag30,lag60,(current+lag30+lag60)/3,
               current if daily is None else daily,current if weekly is None else weekly,
               0.0,0.0,float(daily is None),float(weekly is None),math.log(cap),
               math.sin(hour),math.cos(hour),math.sin(day),math.cos(day)]
            prediction=float(models[horizon].predict([x])[0])
            if not math.isfinite(prediction):raise ValueError("Nonfinite prediction")
            return max(0,min(cap,round(cap*(1-max(0,min(1,prediction))))))
        for weekday,day in enumerate(DAYS):
            points=[]
            for target in MINUTE_TARGETS:
                point={"time":f"{target//60:02d}:{target%60:02d}",
                       "available30":estimate(weekday,target-30,30),
                       "available60":estimate(weekday,target-60,60)}
                points.append(point)
            output.append({"capacity":cap,"day":day,"points":points})
    return output

def render_ts(profiles):
    return """// Generated from the frozen reference model. Planning estimates, not observations.
export interface PlanningPoint { time: string; available30: number | null; available60: number | null }
export interface PlanningProfile { capacity: number; day: string; points: PlanningPoint[] }
export const planningProfiles: PlanningProfile[] = """+json.dumps(profiles,indent=2,allow_nan=False)+"\n"

def main():
    p=argparse.ArgumentParser()
    p.add_argument("--csv",required=True,type=Path)
    p.add_argument("--models",required=True,type=Path)
    p.add_argument("--capacities",type=int,nargs="+",default=CAPACITIES)
    args=p.parse_args()
    if any(c<=0 or c>100000 for c in args.capacities):raise ValueError("Invalid capacity.")
    folder=Path(__file__).resolve().parent
    frozen=json.loads((folder/"results"/"frozen_validation_v1.json").read_text(encoding="utf-8"))
    if digest(args.csv)!=frozen["dataset_sha256"]:
        raise ValueError("Source dataset hash differs from original freeze.")
    data,audit=read_data(args.csv)
    cutoffs=split_dates(data)
    if str(cutoffs[0])!=frozen["validation_start"] or str(cutoffs[1])!=frozen["test_start"]:
        raise ValueError("Frozen split mismatch.")
    models=load_models(args.models)
    profiles=create_profiles(data,cutoffs[0],models,args.capacities)
    available=sum(p[k] is not None for profile in profiles for p in profile["points"] for k in ("available30","available60"))
    if not available:raise ValueError("No usable reference profiles; no output written.")
    root=folder.parent.parent
    output=root/"frontend"/"src"/"services"/"parkingPlanningProfiles.ts"
    if not output.parent.is_dir():raise ValueError("Expected frontend project missing.")
    temp=output.with_suffix(".tmp")
    temp.write_text(render_ts(profiles),encoding="utf-8")
    temp.replace(output)
    print("PASS: generated capacity-adjusted planning profiles using original training dates and frozen models.")
    print("Capacities:",sorted(set(args.capacities)),"Weekdays:",len(DAYS),"Available estimates:",available)
    print("No Neon observations written. These are planning estimates, not campus measurements.")

if __name__=="__main__":main()
