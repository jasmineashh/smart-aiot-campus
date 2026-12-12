"""CLI for local recognition and frozen validation benchmarking (no test access)."""
import argparse
import csv
import hashlib
import json
import platform
from pathlib import Path
from evaluate_easyocr import load_split, edit_distance, summarize
from lpr_engine import LPREngine, HASHES, PD_CONF, CD_CONF, PADDING, IOU

MANIFEST_HASH = 'd455171af1c5a746bdc8c79d2db5006db309087c410061fed2c1465eb2dc0ad1'


def evaluate(engine, root, output):
    if output.exists() or output.resolve().is_relative_to(root.resolve()):
        raise ValueError('Choose a new output directory outside the dataset')
    with (root/'split_manifest.csv').open('rb') as f:
        if hashlib.file_digest(f,'sha256').hexdigest()!=MANIFEST_HASH:
            raise ValueError('Frozen manifest mismatch')
    samples = load_split(root,'val')
    rows = []
    for i,(image,gt) in enumerate(samples,1):
        r = engine.recognize_crop(image)
        pred = r['parts']
        rows.append({'image':image.name,'ground_truth':' '.join(gt),'prediction':r['registration'],
                     'status':r['status'],'exact':int(pred==gt and r['status']=='Candidate'),
                     'valid_format':int(r['valid_format']),'empty':int(not any(pred)),
                     'gt_chars':sum(map(len,gt)),'gt_letters':len(gt[0]),'gt_digits':len(gt[1]),
                     'edits':edit_distance(''.join(gt),''.join(pred)),
                     'letter_edits':edit_distance(gt[0],pred[0]),'digit_edits':edit_distance(gt[1],pred[1]),
                     'latency_ms':r['latency_ms']})
        if i%25==0 or i==len(samples): print(f'[{i}/{len(samples)}] completed',flush=True)
    import torch, ultralytics, cv2, numpy
    report={'experiment':'CD001_local_cpu_v1','split':'val','manifest_sha256':MANIFEST_HASH,
            'model_sha256':HASHES['character_detector_v1.pt'],'threshold':CD_CONF,'nms_iou':IOU,'image_size':640,
            'device':'cpu','processor':platform.processor(),'torch_threads':torch.get_num_threads(),
            'versions':{'torch':torch.__version__,'ultralytics':ultralytics.__version__,'opencv':cv2.__version__,'numpy':numpy.__version__},
            'latency_scope':'Image decoding, inference, filtering and reconstruction; synthetic warmup excluded',
            'metrics':summarize(rows),'correct_plates':sum(r['exact'] for r in rows),'test_evaluated':False}
    output.mkdir(parents=True)
    with (output/'predictions.csv').open('x',encoding='utf-8-sig',newline='') as f:
        w=csv.DictWriter(f,fieldnames=list(rows[0]));w.writeheader();w.writerows(rows)
    (output/'summary.json').write_text(json.dumps(report,indent=2),encoding='utf-8')
    return report


def main():
    p=argparse.ArgumentParser(description=__doc__)
    sub=p.add_subparsers(dest='mode',required=True)
    for mode in ('crop','vehicle'):
        s=sub.add_parser(mode);s.add_argument('--image',type=Path,required=True)
    s=sub.add_parser('validate');s.add_argument('--dataset',type=Path,required=True);s.add_argument('--output',type=Path,required=True)
    a=p.parse_args()
    e=LPREngine();e.warmup()
    if a.mode=='validate': r=evaluate(e,a.dataset,a.output)
    elif a.mode=='crop': r=e.recognize_crop(a.image)
    else: r=e.recognize_vehicle(a.image)
    print(json.dumps(r,indent=2,ensure_ascii=True))

if __name__=='__main__': main()
