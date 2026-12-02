"""Build coordinated EALPR YOLO datasets from audited local inputs (Python 3.11)."""
import argparse
import csv
import hashlib
import json
import random
import shutil
import tempfile
from collections import Counter, defaultdict
from pathlib import Path
from audit_dataset import inspect_images, inspect_labels
from group_samples import source

SPLITS = ('train', 'val', 'test')
RATIOS = (.7, .15, .15)


def read_json(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))


def read_csv(path):
    with path.open(encoding='utf-8-sig', newline='') as f:
        return list(csv.DictReader(f))


def require(condition, message):
    if not condition:
        raise ValueError(message)


def group_index(report):
    index = {}
    for members in report['source_groups']:
        require(bool(members), 'Empty source group')
        for sid in members:
            require(sid not in index, f'Duplicate source assignment: {sid}')
            index[sid] = min(members)
    require(len(index) == report['summary']['source_ids'], 'Source count mismatch')
    require(len(set(index.values())) == report['summary']['connected_groups'], 'Group count mismatch')
    def check(ids):
        require(len({index[sid] for sid in ids}) == 1, 'Relationship crosses groups')
    for g in report['exact_groups']:
        check([source(n.split('-', 1)[0] if g['dataset']=='characters' else n) for n in g['files']])
    for g in report['near_pairs']:
        check([source(g['first']), source(g['second'])])
    for g in report['identity_groups']:
        check(g)
    return index


def select_plates(pairs, geometry, manifest):
    eligible = {s for s,b in pairs.items() if sum(x[0]<17 for x in b) in (2,3) and sum(x[0]>=17 for x in b) in (3,4)}
    initial = set(eligible)
    for g in geometry['groups']:
        a,b = g['first'],g['second']
        if a in initial and b in initial:
            if g['status'] in ('VeryClose','IdenticalGeometry'):
                eligible.discard(b)
            else:
                eligible.difference_update((a,b))
    expected = {Path(r['File']).stem for r in manifest}
    require(len(expected)==len(manifest), 'Duplicate manifest rows')
    require(eligible==expected, 'Recognition manifest differs from reconstructed filtering')
    return eligible


def choose_splits(rows, seed=42, attempts=64):
    # Features: vehicle count, plate count, and each represented character count.
    vectors = defaultdict(Counter)
    for r in rows:
        v = vectors[r['group']]
        v[r['dataset']] += 1
        if r['dataset']=='plates':
            v.update(f'c{b[0]}' for b in r['boxes'])
    totals = Counter()
    for v in vectors.values(): totals.update(v)
    keys = sorted(totals)
    targets = [{k:totals[k]*ratio for k in keys} for ratio in RATIOS]
    weights = {k:(10 if k in ('vehicles','plates') else 1)/max(totals[k],1)**2 for k in keys}
    rng = random.Random(seed)
    best = None
    for _ in range(attempts):
        order = sorted(vectors)
        rng.shuffle(order)
        order.sort(key=lambda g: -(vectors[g]['vehicles']+vectors[g]['plates']))
        counts = [Counter() for _ in SPLITS]; assignment = {}
        for g in order:
            v = vectors[g]
            def cost(i):
                return sum(weights[k]*(2*(counts[i][k]-targets[i][k])*n+n*n) for k,n in v.items())
            i=min(range(3),key=cost)
            counts[i].update(v); assignment[g]=SPLITS[i]
        if any(not c[k] for c in counts for k in keys): continue
        score=sum(weights[k]*(counts[i][k]-targets[i][k])**2 for i in range(3) for k in keys)
        if best is None or score<best[0]: best=(score,assignment)
    require(best is not None, 'Could not find split covering all represented classes')
    return best[1]


def prepare(dataset, reports, output, seed=42, plan_only=False):
    dataset, reports, output = map(Path,(dataset,reports,output))
    require(not output.exists(), f'Output already exists: {output}')
    require(not output.resolve().is_relative_to(dataset.resolve()), 'Output inside raw dataset')
    require(not dataset.resolve().is_relative_to(output.resolve()), 'Output contains raw dataset')
    paths = {k:reports/v for k,v in {
        'audit':'ealpr_audit.json','groups':'ealpr_source_groups_v2.json',
        'geometry':'ealpr_duplicate_geometry.json','candidates':'ealpr_recognition_candidates.csv',
        'review':'ealpr_visual_review_v2/review_completed.csv'}.items()}
    audit, grouping, geometry = (read_json(paths[k]) for k in ('audit','groups','geometry'))
    manifest, review = (read_csv(paths[k]) for k in ('candidates','review'))
    index = group_index(grouping)
    folders = {'vehicles':(dataset/'EALPR Vechicles dataset'/'Vehicles',dataset/'EALPR Vechicles dataset'/'Vehicles Labeling'),
               'plates':(dataset/'EALPR- Plates dataset',dataset/'EALPR- LP characters dataset'/'Characters Labeling')}
    rows=[]; class_names={}; stages={}
    require(len(review)==48 and len({(r['dataset'],r['image']) for r in review})==48,'Review must contain 48 unique rows')
    require(all(r['dataset'] in folders and r['status'] in ('Accepted','Questionable','Rejected') for r in review),'Invalid review status')
    for kind,(images_dir,labels_dir) in folders.items():
        images,usable,im_report=inspect_images(images_dir)
        pairs,names,label_report=inspect_labels(labels_dir,images,usable)
        for k in ('image_files','unreadable_images','exact_duplicate_groups','duplicate_stems'):
            # Compare duplicate groups without filesystem-dependent ordering.
            actual, expected = im_report[k],audit[kind][k]
            if k=='exact_duplicate_groups':
                actual,expected = {frozenset(x) for x in actual},{frozenset(x) for x in expected}
            require(actual==expected,f'{kind}: stale audit field {k}')
        for k in ('classes','valid_nonempty_pairs','valid_paired_objects','class_distribution'):
            require(label_report[k]==audit[kind][k],f'{kind}: stale audit field {k}')
        class_names[kind]=names
        eligible=set(pairs)
        if kind=='vehicles':
            for g in im_report['exact_duplicate_groups']:
                require(len(g)==2,'Unexpected vehicle duplicate group')
                stems=sorted(Path(n).stem for n in g)
                require(all(s in pairs and len(pairs[s])==1 for s in stems),'Unexpected duplicate labels')
                # Verify the agreed 0.90 IoU threshold from the actual labels.
                a,b=[pairs[s][0] for s in stems]
                def corners(t):
                    _,x,y,w,h=t; return x-w/2,y-h/2,x+w/2,y+h/2
                u,v=map(corners,(a,b))
                inter=max(0,min(u[2],v[2])-max(u[0],v[0]))*max(0,min(u[3],v[3])-max(u[1],v[1]))
                require(a[0]==b[0] and inter/(a[3]*a[4]+b[3]*b[4]-inter)>=.9,'Vehicle duplicate requires review')
                eligible.discard(stems[1])
        else:
            eligible=select_plates(pairs,geometry,manifest)
        before=len(eligible)
        for r in review:
            if r['dataset']!=kind: continue
            stem=Path(r['image']).stem
            require(stem in pairs and images[stem][0].name==r['image'] and len(pairs[stem])==int(r['boxes']), 'Review does not match raw sample')
            if r['status']!='Accepted': eligible.discard(stem)
        stages[kind]={'structural':len(pairs),'before_visual':before,'after_visual':len(eligible)}
        for stem in sorted(eligible):
            sid=source(stem)
            rows.append({'dataset':kind,'image':images[stem][0],'label':labels_dir/(stem+'.txt'),'source':sid,'group':index[sid],'boxes':pairs[stem]})
        for g in im_report['exact_duplicate_groups']:
            require(sum(Path(n).stem in eligible for n in g)<=1,'Exact duplicate survived filtering')
    require(stages['vehicles']['after_visual']==2079 and stages['plates']['after_visual']==1308,'Unexpected final candidate counts')
    assignment=choose_splits(rows,seed)
    summary={k:{s:{'images':0,'objects':0,'classes':Counter()} for s in SPLITS} for k in folders}
    for r in rows:
        r['split']=assignment[r['group']]
        c=summary[r['dataset']][r['split']]
        c['images']+=1; c['objects']+=len(r['boxes']); c['classes'].update(str(b[0]) for b in r['boxes'])
    for kind in folders:
        for s,ratio in zip(SPLITS,RATIOS):
            c=summary[kind][s]
            require(abs(c['images']/stages[kind]['after_visual']-ratio)<=.025,'Split size deviates by more than 2.5 percentage points')
            expected={'0'} if kind=='vehicles' else {str(i) for i in range(27) if i!=17}
            require(set(c['classes'])==expected,'Missing or unexpected represented class')
    result={'seed':seed,'ratios':dict(zip(SPLITS,RATIOS)),'stages':stages,'splits':summary,'input_sha256':{k:hashlib.sha256(v.read_bytes()).hexdigest() for k,v in paths.items()},'active_groups':len(assignment),'unrepresented_character_class_ids':[17],'grouping_limitations':'Inferred registration and perceptual hash links are not verified identities; residual leakage possible.'}
    print(json.dumps(result,indent=2))
    if plan_only: return result
    output.parent.mkdir(parents=True,exist_ok=True)
    staging=Path(tempfile.mkdtemp(prefix='.ealpr-',dir=output.parent))
    try:
        for kind,sub in [('vehicles','plate_detection'),('plates','character_detection')]:
            dest=staging/sub
            for s in SPLITS:
                for folder in ('images','labels'): (dest/folder/s).mkdir(parents=True)
            # JSON strings are valid YAML scalars; retain original class IDs.
            yaml='path: '+json.dumps((output/sub).resolve().as_posix(),ensure_ascii=False)+'\ntrain: images/train\nval: images/val\ntest: images/test\nnames:\n'
            yaml+=''.join(f'  {i}: {json.dumps(n,ensure_ascii=False)}\n' for i,n in enumerate(class_names[kind]))
            (dest/'data.yaml').write_text(yaml,encoding='utf-8')
            for r in rows:
                if r['dataset']!=kind: continue
                shutil.copyfile(r['image'],dest/'images'/r['split']/r['image'].name.lower())
                label='\n'.join(' '.join(map(str,b)) for b in r['boxes'])+'\n'
                (dest/'labels'/r['split']/r['label'].name).write_text(label,encoding='utf-8')
            for s in SPLITS:
                im={p.stem for p in (dest/'images'/s).iterdir()}; la={p.stem for p in (dest/'labels'/s).iterdir()}
                require(im==la and len(im)==summary[kind][s]['images'],'Output image-label mismatch')
        with (staging/'split_manifest.csv').open('w',encoding='utf-8',newline='') as f:
            fields=['dataset','image','label','source','group','split','objects','image_sha256']
            w=csv.DictWriter(f,fieldnames=fields); w.writeheader()
            for r in rows:
                w.writerow({**{k:r[k] for k in ('dataset','source','group','split')},'image':r['image'].name,'label':r['label'].name,'objects':len(r['boxes']),'image_sha256':hashlib.sha256(r['image'].read_bytes()).hexdigest()})
        (staging/'preparation_report.json').write_text(json.dumps(result,indent=2),encoding='utf-8')
        require(not output.exists(),'Output appeared during preparation')
        staging.rename(output)
    finally:
        if staging.exists(): shutil.rmtree(staging)
    print('Prepared dataset:',output)
    return result


def main():
    p=argparse.ArgumentParser(description=__doc__)
    for name in ('dataset','reports','output'): p.add_argument('--'+name,type=Path,required=True)
    p.add_argument('--seed',type=int,default=42)
    p.add_argument('--plan-only',action='store_true')
    a=p.parse_args(); prepare(a.dataset,a.reports,a.output,a.seed,a.plan_only)

if __name__=='__main__': main()
