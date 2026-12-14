"""Frozen EALPR final benchmark. Never changes training data or thresholds."""
import argparse
import csv
import hashlib
import json
import math
import platform
import statistics
import sys
import time
from collections import Counter, defaultdict
from pathlib import Path

import yaml
from evaluate_easyocr import CLASSES, canonical_parts, ground_truth, edit_distance, summarize
from evaluate_vehicle_lpr import iou
from lpr_engine import LPREngine, HASHES, PD_CONF, CD_CONF, IOU, PADDING
from run_lpr import MANIFEST_HASH

PARKING = Path(__file__).resolve().parents[2]
PROTOCOL = PARKING / 'lpr/configs/lpr_final_protocol_v1.json'
EXPECTED = {'vehicles': {'train': (1455,1492), 'val': (312,321), 'test': (312,322)},
            'plates': {'train': (931,6015), 'val': (187,1208), 'test': (190,1248)}}
TASKS = {'vehicles':'plate_detection', 'plates':'character_detection'}
OCR_HASHES = {'arabic.pth':'2a9afd42c374deb98aed0b53c9b77d75e1d00d4e0501f3b0276c54190c89b1a8',
              'craft_mlt_25k.pth':'4a5efbfb48b4081100544e75e1e2b57f8de3d84f213004b14b85fd4b3748db17'}


def require(condition, message):
    if not condition:
        raise ValueError(message)


def sha(path):
    with path.open('rb') as f:
        return hashlib.file_digest(f,'sha256').hexdigest()


def protocol_check():
    p=json.loads(PROTOCOL.read_text(encoding='utf-8'))
    require(p['manifest_sha256']==MANIFEST_HASH and p['model_sha256']==HASHES,'Protocol hashes mismatch')
    require(list(p['recognition']['class_order'])==CLASSES,'Protocol class map mismatch')
    require(p['inference']==dict(device='cpu',image_size=640,plate_confidence=PD_CONF,
        character_pre_nms_confidence=.10,character_final_confidence=CD_CONF,nms_iou=IOU,
        crop_padding_fraction=PADDING,plate_max_det=20,character_max_det=30,authorization_enabled=False),'Protocol inference mismatch')
    require(p['held_out']==dict(split='test',vehicle_images=312,plate_objects=322,character_crop_images=190,character_objects=1248),'Protocol counts mismatch')
    require(p['vehicle_evaluation']['matching_iou_minimum']==.5 and p['recognition']['easyocr_variant']=='existing_four_variant','Protocol evaluation mismatch')
    return sha(PROTOCOL)


def check_leakage(entries):
    for key in ('group','source','image_sha256'):
        seen={}
        for r in entries:
            v=r[key]; require(bool(v),f'Empty {key}')
            require(seen.setdefault(v,r['split'])==r['split'],f'Cross-split {key} leakage')


def vehicle_boxes(path):
    boxes=[]
    for line in path.read_text(encoding='utf-8-sig').splitlines():
        if not line.strip(): continue
        c,x,y,w,h=map(float,line.split())
        require(c==0 and 0<=x<=1 and 0<=y<=1 and 0<w<=1 and 0<h<=1,'Invalid vehicle annotation')
        boxes.append((x-w/2,y-h/2,x+w/2,y+h/2))
    return boxes


def integrity(root):
    manifest=root/'split_manifest.csv'
    require(sha(manifest)==MANIFEST_HASH,'Frozen manifest mismatch')
    with manifest.open(encoding='utf-8-sig',newline='') as f: entries=list(csv.DictReader(f))
    require(len(entries)==3387,'Manifest record count mismatch')
    require(all(r['dataset'] in TASKS and r['split'] in ('train','val','test') for r in entries),'Unexpected manifest category')
    check_leakage(entries)
    test={}
    for task,folder in TASKS.items():
        base=root/folder
        names=yaml.safe_load((base/'data.yaml').read_text(encoding='utf-8'))['names']
        if task=='plates':
            require(([names[i] for i in range(27)] if isinstance(names,dict) else names)==CLASSES,'Dataset class mapping mismatch')
        else: require(len(names)==1,'Vehicle class count mismatch')
        for split,(n,total) in EXPECTED[task].items():
            rows=sorted((r for r in entries if r['dataset']==task and r['split']==split),key=lambda r:r['image'])
            images={p.name.lower():p for p in (base/'images'/split).iterdir() if p.is_file()}
            labels={p.name:p for p in (base/'labels'/split).glob('*.txt')}
            require(len(rows)==len(images)==len(labels)==n,'Split inventory mismatch')
            require(set(images)=={r['image'].lower() for r in rows} and set(labels)=={r['label'] for r in rows},'Manifest inventory mismatch')
            samples=[]; objects=0
            for r in rows:
                image=images[r['image'].lower()]; label=labels[r['label']]
                require(image.stem.lower()==label.stem.lower(),'Image-label pairing mismatch')
                require(sha(image)==r['image_sha256'],'Image checksum mismatch')
                gt=ground_truth(label) if task=='plates' else vehicle_boxes(label)
                count=sum(map(len,gt)) if task=='plates' else len(gt)
                require(count==int(r['objects']),'Annotation count mismatch')
                objects+=count; samples.append((image,gt))
            require(objects==total,'Frozen object total mismatch')
            if split=='test': test[task]=samples
            print(f'Integrity PASSED: {task}/{split}: {n} images, {total} objects',flush=True)
    return test


def match_boxes(pred, gt, threshold=.5):
    candidates=sorted((-iou(p,g),i,j) for i,p in enumerate(pred) for j,g in enumerate(gt))
    used_p=set(); used_g=set(); matches=[]
    for neg,i,j in candidates:
        if -neg>=threshold and i not in used_p and j not in used_g:
            used_p.add(i); used_g.add(j); matches.append((i,j,-neg))
    return matches


def detection_summary(matches, predicted, actual):
    tp=len(matches); fp=predicted-tp; fn=actual-tp
    return dict(tp=tp,fp=fp,fn=fn,precision=tp/predicted if predicted else 0.,
                recall=tp/actual if actual else 0.,f1=2*tp/(predicted+actual) if predicted+actual else 0.,
                mean_matched_iou=statistics.mean(matches) if matches else None)


def wilson(k,n):
    if not n: return None
    z=1.959963984540054; p=k/n; d=1+z*z/n
    c=(p+z*z/(2*n))/d; h=z*math.sqrt(p*(1-p)/n+z*z/(4*n*n))/d
    return [max(0,c-h),min(1,c+h)]


def score_row(path,gt,pred,status,exact,valid,latency):
    return dict(image=path.name,ground_truth=' '.join(gt),prediction=' '.join(pred),status=status,
                exact=int(exact),valid_format=int(valid),empty=int(not any(pred)),gt_chars=sum(map(len,gt)),
                gt_letters=len(gt[0]),gt_digits=len(gt[1]),edits=edit_distance(''.join(gt),''.join(pred)),
                letter_edits=edit_distance(gt[0],pred[0]),digit_edits=edit_distance(gt[1],pred[1]),latency_ms=latency)


def p95(values):
    return sorted(values)[math.ceil(.95*len(values))-1]


def recognition_summary(rows):
    require(bool(rows),'Empty recognition cohort')
    k=sum(r['exact'] for r in rows); n=len(rows)
    return {**summarize(rows),'correct_plates':k,'wilson_95_exact_match':wilson(k,n),
            'p95_latency_ms':p95([r['latency_ms'] for r in rows]),'statuses':dict(Counter(r['status'] for r in rows))}


def save_csv(path,rows):
    if not rows: return
    with path.open('x',encoding='utf-8-sig',newline='') as f:
        w=csv.DictWriter(f,fieldnames=list(rows[0]));w.writeheader();w.writerows(rows)


def yolo_evaluate(samples,out):
    e=LPREngine();e.warmup(); crops=[]; linked=defaultdict(list)
    for i,(path,gt) in enumerate(samples['plates'],1):
        r=e.recognize_crop(path); pred=tuple(r['parts'])
        row=score_row(path,gt,pred,r['status'],pred==gt and r['status']=='Candidate',r['valid_format'],r['latency_ms'])
        crops.append(row);linked[path.stem.split('_license_plate_')[0]].append((path,gt,row))
        if i%25==0 or i==len(samples['plates']): print(f'YOLO crops {i}/{len(samples["plates"])}',flush=True)
    save_csv(out/'crop_predictions.csv',crops)
    raw_iou=[]; padded_iou=[]; predicted=actual=0; counts=Counter(); statuses=Counter(); vehicle_rows=[]; paired=[]; lat=[]; detection_rows=[]
    for i,(path,normalized_boxes) in enumerate(samples['vehicles'],1):
        im=e.read_image(path);h,w=im.shape[:2]
        gt_boxes=[(a*w,b*h,c*w,d*h) for a,b,c,d in normalized_boxes]
        result=e.recognize_vehicle(path);ds=result['registrations'];lat.append(result['latency_ms'])
        raw=match_boxes([d['detector_box'] for d in ds],gt_boxes)
        padded=match_boxes([d['plate_box'] for d in ds],gt_boxes)
        raw_iou.extend(x[2] for x in raw);padded_iou.extend(x[2] for x in padded)
        actual+=len(gt_boxes);predicted+=len(ds);statuses.update(d['status'] for d in ds)
        counts['matched_candidates']+=sum(ds[j]['status']=='Candidate' for j,_,_ in raw)
        detection_rows.append(dict(image=path.name,gt=len(gt_boxes),predicted=len(ds),raw_tp=len(raw),padded_tp=len(padded),latency_ms=result['latency_ms']))
        links=linked[path.stem]
        if len(gt_boxes)!=1: counts['excluded_multiple_boxes']+=1
        elif len(links)!=1: counts['excluded_no_unique_eligible_crop']+=1
        else:
            counts['eligible']+=1;crop,gt,crop_row=links[0];paired.append(crop_row)
            d=ds[raw[0][0]] if raw else None
            pred=tuple(d.get('parts',('',''))) if d else ('',''); status=d['status'] if d else 'MissedPlate'
            row=score_row(path,gt,pred,status,pred==gt and status=='Candidate',bool(d and d['valid_format']),result['latency_ms'])
            row.update(crop=crop.name,matched=int(d is not None),iou=raw[0][2] if raw else 0.);vehicle_rows.append(row)
        if i%50==0 or i==len(samples['vehicles']): print(f'YOLO vehicles {i}/{len(samples["vehicles"])}',flush=True)
    save_csv(out/'vehicle_predictions.csv',vehicle_rows);save_csv(out/'detection_counts.csv',detection_rows)
    return dict(cropped_recognition=recognition_summary(crops),detector_boxes=detection_summary(raw_iou,predicted,actual),
                padded_boxes=detection_summary(padded_iou,predicted,actual),vehicle_images=len(lat),predicted_plates=predicted,gt_plates=actual,
                vehicle_cohort=dict(counts),eligible_coverage=len(vehicle_rows)/len(lat),matched_eligible=sum(r['matched'] for r in vehicle_rows),
                vehicle_recognition=recognition_summary(vehicle_rows),paired_crop_recognition=recognition_summary(paired),
                candidate_rate=statuses['Candidate']/predicted if predicted else 0.,gt_candidate_coverage=counts['matched_candidates']/actual,
                all_vehicle_statuses=dict(statuses),vehicle_latency_ms=dict(mean=statistics.mean(lat),median=statistics.median(lat),p95=p95(lat)))


def easyocr_evaluate(samples,out):
    import cv2
    import numpy as np
    import easyocr
    for name,digest in OCR_HASHES.items(): require(sha(PARKING/'models/easyocr'/name)==digest,'EasyOCR model checksum mismatch')
    sys.path.insert(0,str(PARKING.parent/'biometrics/face-service'))
    from read_plates import read_plate
    reader=easyocr.Reader(['ar'],gpu=False,model_storage_directory=str(PARKING/'models/easyocr'),download_enabled=False,verbose=False)
    reader.readtext(np.full((80,240,3),255,dtype=np.uint8),detail=1,paragraph=False)
    rows=[]
    for i,(path,gt) in enumerate(samples['plates'],1):
        start=time.perf_counter();plate,_,status,raw=read_plate(reader,path,threshold=.70);pred=canonical_parts(raw)
        latency=(time.perf_counter()-start)*1000
        rows.append(score_row(path,gt,pred,status,bool(plate) and canonical_parts(plate)==gt,bool(plate),latency))
        if i%10==0 or i==len(samples['plates']): print(f'EasyOCR crops {i}/{len(samples["plates"])}',flush=True)
    save_csv(out/'crop_predictions.csv',rows)
    return dict(cropped_recognition=recognition_summary(rows),variant='existing_four_variant',threshold=.70,model_sha256=OCR_HASHES)


def main():
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('--mode',choices=('check','yolo','easyocr'),required=True)
    p.add_argument('--dataset',type=Path,required=True);p.add_argument('--output',type=Path);a=p.parse_args()
    digest=protocol_check()
    if a.mode!='check':
        require(a.output is not None,'Output required')
        require(a.output.resolve().is_relative_to((PARKING/'outputs').resolve()),'Private output must be under parking-ai/outputs')
        require(not a.output.exists() and not a.output.resolve().is_relative_to(a.dataset.resolve()),'Choose a new output outside dataset')
    samples=integrity(a.dataset)
    print('Frozen protocol and dataset integrity: PASSED',flush=True)
    if a.mode=='check': return
    import torch,cv2,numpy
    from importlib.metadata import version
    a.output.mkdir(parents=True,exist_ok=False)
    # Marker retained on any failure, preventing accidental overwrite of an incomplete run.
    (a.output/'RUN_STARTED.txt').write_text('Held-out inference attempted. Preserve this directory.\n',encoding='utf-8')
    report=dict(experiment='final_held_out_v1',engine=a.mode,split='test',test_evaluated=True,authorization_enabled=False,
                protocol_sha256=digest,manifest_sha256=MANIFEST_HASH,device='cpu',processor=platform.processor(),torch_threads=torch.get_num_threads(),
                versions=dict(torch=torch.__version__,opencv=cv2.__version__,numpy=numpy.__version__,python=platform.python_version(),
                              recognition_package=version('ultralytics' if a.mode=='yolo' else 'easyocr')),
                latency_scope='Decode and recognition pipeline; synthetic warmup excluded; separate CPU sessions',
                limitations=['Source-linked identity is a proxy','Class 17 zero unsupported by trained YOLO','Manifest does not hash label bytes','Wilson intervals assume independent samples','Fixed threshold detection metrics are not mAP'])
    if a.mode=='yolo': report.update(model_sha256=HASHES,**yolo_evaluate(samples,a.output))
    else: report.update(easyocr_evaluate(samples,a.output))
    (a.output/'summary.json').write_text(json.dumps(report,indent=2,ensure_ascii=True),encoding='utf-8')
    print(json.dumps(report,indent=2,ensure_ascii=True))


if __name__=='__main__': main()
