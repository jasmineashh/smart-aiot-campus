"""Read-only EALPR source grouping; conservative candidate links, not identity proof."""
import argparse
import json
import re
from collections import defaultdict, Counter
from pathlib import Path
from PIL import Image, ImageOps

EXT = {'.jpg', '.jpeg', '.png', '.bmp', '.webp'}

def source(name):
    m = re.fullmatch(r'(\d+)(?:_license_plate_\d+)?', Path(name).stem)
    if not m:
        raise ValueError(f'Unrecognized source filename: {name}')
    return m.group(1)

def dhash(path):
    with Image.open(path) as im:
        resized = ImageOps.grayscale(im).resize((9, 8), Image.Resampling.LANCZOS)
        pixels = list(resized.get_flattened_data() if hasattr(resized, "get_flattened_data") else resized.getdata())
    h = 0
    for y in range(8):
        for x in range(8):
            h = (h << 1) | (pixels[y*9+x] > pixels[y*9+x+1])
    return h

def identity(path):
    rows = []
    for line in path.read_text(encoding='utf-8-sig').splitlines():
        if not line.strip():
            continue
        c,x,y,w,h = line.split()
        rows.append((int(c),float(x),float(y),float(w),float(h)))
    letters = sorted((r for r in rows if 0 <= r[0] <= 16), key=lambda r:-r[1])
    digits = sorted((r for r in rows if 17 <= r[0] <= 26), key=lambda r:r[1])
    if len(letters) not in (2,3) or len(digits) not in (3,4) or len(rows)!=len(letters)+len(digits):
        return None
    return tuple(r[0] for r in letters), tuple(r[0] for r in digits)

def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('--dataset',type=Path,required=True)
    p.add_argument('--audit',type=Path,required=True)
    p.add_argument('--report',type=Path,required=True)
    p.add_argument('--distance',type=int,default=4)
    args=p.parse_args()
    if not 0 <= args.distance <= 8: p.error('distance must be 0–8')
    if args.report.exists(): raise FileExistsError(args.report)
    if args.report.resolve().is_relative_to(args.dataset.resolve()): raise ValueError('Report must be outside raw dataset')
    audit=json.loads(args.audit.read_text(encoding='utf-8-sig'))
    root=args.dataset
    folders={'vehicles':root/'EALPR Vechicles dataset'/'Vehicles','plates':root/'EALPR- Plates dataset'}
    parent={}
    def find(x):
        parent.setdefault(x,x)
        while parent[x]!=x:
            parent[x]=parent[parent[x]]; x=parent[x]
        return x
    def union(a,b):
        a,b=find(a),find(b)
        if a!=b: parent[max(a,b)]=min(a,b)
    counts=Counter(); near=[]; exact=[]; identities=[]; failures=[]
    for kind,folder in folders.items():
        hashes=[]
        for path in sorted(folder.iterdir()):
            if not path.is_file() or path.suffix.lower() not in EXT: continue
            sid=source(path.name); find(sid)
            if path.name in audit[kind]['unreadable_images']: continue
            try: hashes.append((path.name,sid,dhash(path)))
            except (OSError,ValueError) as e: failures.append({'dataset':kind,'image':path.name,'error':str(e)})
        for group in audit[kind]['exact_duplicate_groups']:
            ids=sorted({source(n) for n in group})
            for sid in ids[1:]: union(ids[0],sid)
            exact.append({'dataset':kind,'files':group})
        for i,(name,sid,h) in enumerate(hashes):
            for other,oid,oh in hashes[i+1:]:
                if sid==oid: continue
                d=(h^oh).bit_count()
                if d<=args.distance:
                    near.append({'dataset':kind,'first':name,'second':other,'distance':d})
                    union(sid,oid)
        counts[kind+'_hashed']=len(hashes)
    # Include exact duplicate character crops as conservative source relationships.
    for group in audit['characters']['exact_duplicate_groups']:
        ids=sorted({source(n.split('-',1)[0]) for n in group})
        for sid in ids[1:]: union(ids[0],sid)
        exact.append({'dataset':'characters','files':group})
    invalid={Path(n).stem for n in audit['plates']['unreadable_images']+audit['plates']['empty_labels']}
    invalid.update(Path(r['file']).stem for r in audit['plates']['annotation_errors'])
    labels=root/'EALPR- LP characters dataset'/'Characters Labeling'
    keys=defaultdict(set)
    for path in sorted(labels.glob('*.txt')):
        if path.name=='classes.txt' or path.stem in invalid: continue
        key=identity(path)
        if key is not None: keys[key].add(source(path.name))
    for ids in keys.values():
        ids=sorted(ids)
        if len(ids)>1:
            identities.append(ids)
            for sid in ids[1:]: union(ids[0],sid)
    groups=defaultdict(list)
    for sid in sorted(parent): groups[find(sid)].append(sid)
    summary={**counts,'source_ids':len(parent),'exact_duplicate_groups':len(exact),'near_duplicate_candidate_pairs':len(near),'repeated_annotation_identity_groups':len(identities),'connected_groups':len(groups),'largest_group':max(map(len,groups.values()),default=0),'unexpected_decode_failures':len(failures)}
    report={'summary':summary,'distance_threshold':args.distance,'exact_groups':exact,'near_pairs':near,'identity_groups':identities,'source_groups':list(groups.values()),'decode_failures':failures}
    args.report.parent.mkdir(parents=True,exist_ok=True)
    with args.report.open('x',encoding='utf-8') as f: json.dump(report,f,indent=2)
    print(json.dumps(summary,indent=2)); print('Report:',args.report)
    if failures: raise SystemExit('Unexpected image failures: inspect report before splitting.')

if __name__=='__main__': main()
