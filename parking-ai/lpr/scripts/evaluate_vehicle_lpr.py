"""Validation-only source-linked single-plate recognition benchmark."""
import argparse
import csv
import hashlib
import json
import statistics
from collections import Counter, defaultdict
from pathlib import Path
from evaluate_easyocr import load_split, edit_distance
from lpr_engine import LPREngine, PD_CONF, CD_CONF, PADDING, HASHES
from run_lpr import MANIFEST_HASH


def iou(a, b):
    inter = max(0, min(a[2], b[2])-max(a[0], b[0])) * max(0, min(a[3], b[3])-max(a[1], b[1]))
    area = lambda q: max(0,q[2]-q[0])*max(0,q[3]-q[1])
    union = area(a)+area(b)-inter
    return inter/union if union else 0.0


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--dataset',type=Path,required=True)
    p.add_argument('--output',type=Path,required=True)
    a=p.parse_args(); root=a.dataset; out=a.output
    if out.exists() or out.resolve().is_relative_to(root.resolve()):
        raise ValueError('Choose a new output directory outside the dataset')
    manifest=root/'split_manifest.csv'
    if hashlib.sha256(manifest.read_bytes()).hexdigest()!=MANIFEST_HASH:
        raise ValueError('Frozen manifest mismatch')
    with manifest.open(encoding='utf-8-sig',newline='') as f:
        entries=list(csv.DictReader(f))
    vehicles=[r for r in entries if r['dataset']=='vehicles' and r['split']=='val']
    assert len(vehicles)==312 and sum(int(r['objects']) for r in vehicles)==321
    crops=defaultdict(list)
    for path,gt in load_split(root,'val'):
        crops[path.stem.split('_license_plate_')[0]].append((path,gt))
    base=root/'plate_detection'; engine=LPREngine(); engine.warmup()
    counts=Counter(); statuses=Counter(); rows=[]; latencies=[]
    for k,r in enumerate(vehicles,1):
        image=base/'images'/'val'/r['image'].lower()
        label=base/'labels'/'val'/r['label']
        if hashlib.sha256(image.read_bytes()).hexdigest()!=r['image_sha256']:
            raise ValueError(f'Image hash mismatch: {image.name}')
        im=engine.read_image(image); h,w=im.shape[:2]
        gt_boxes=[]
        for line in label.read_text(encoding='utf-8-sig').splitlines():
            if not line.strip(): continue
            c,x,y,bw,bh=map(float,line.split())
            if c!=0 or not(0<=x<=1 and 0<=y<=1 and 0<bw<=1 and 0<bh<=1):
                raise ValueError(f'Invalid label: {label.name}')
            gt_boxes.append([(x-bw/2)*w,(y-bh/2)*h,(x+bw/2)*w,(y+bh/2)*h])
        assert len(gt_boxes)==int(r['objects'])
        result=engine.recognize_vehicle(image); latencies.append(result['latency_ms'])
        statuses.update(d['status'] for d in result['registrations'])
        linked=crops[image.stem]
        if len(gt_boxes)!=1: counts['excluded_multiple_boxes']+=1
        elif len(linked)!=1: counts['excluded_no_unique_eligible_crop']+=1
        else:
            crop,gt=linked[0]; counts['eligible']+=1
            # Associate predictions by spatial overlap only, never by text.
            matches=[(iou(gt_boxes[0],d['detector_box']),d) for d in result['registrations']]
            score,d=max(matches,key=lambda t:t[0],default=(0,None))
            matched=score>=.5 and d is not None
            pred=tuple(d.get('parts',('',''))) if matched else ('','')
            status=d['status'] if matched else 'MissedPlate'
            exact=pred==gt and status=='Candidate'
            rows.append({'image':image.name,'crop':crop.name,'ground_truth':' '.join(gt),'prediction':' '.join(pred),'status':status,'matched':int(matched),'iou':score,'exact':int(exact),'edits':edit_distance(''.join(gt),''.join(pred)),'gt_chars':sum(map(len,gt))})
        if k%50==0 or k==len(vehicles): print(f'[{k}/{len(vehicles)}] completed',flush=True)
    n=len(rows); assert n>0
    report={'experiment':'source_linked_vehicle_validation_v1','split':'val','vehicle_images':len(vehicles),'cohort':dict(counts),'eligible_images':n,'matched_plates':sum(r['matched'] for r in rows),'correct_registrations':sum(r['exact'] for r in rows),'exact_match_accuracy':sum(r['exact'] for r in rows)/n,'cer':sum(r['edits'] for r in rows)/sum(r['gt_chars'] for r in rows),'all_vehicle_prediction_statuses':dict(statuses),'mean_vehicle_latency_ms':statistics.mean(latencies),'median_vehicle_latency_ms':statistics.median(latencies),'model_hashes':HASHES,'manifest_sha256':MANIFEST_HASH,'plate_confidence':PD_CONF,'character_confidence':CD_CONF,'crop_padding':PADDING,'match_iou':.5,'association':'Unique eligible crop with matching source stem and one annotated vehicle plate; proxy association, not independently verified','test_evaluated':False,'authorization_enabled':False}
    out.mkdir(parents=True)
    with (out/'predictions.csv').open('x',encoding='utf-8-sig',newline='') as f:
        writer=csv.DictWriter(f,fieldnames=list(rows[0]));writer.writeheader();writer.writerows(rows)
    (out/'summary.json').write_text(json.dumps(report,indent=2),encoding='utf-8')
    print(json.dumps(report,indent=2))

if __name__=='__main__': main()
