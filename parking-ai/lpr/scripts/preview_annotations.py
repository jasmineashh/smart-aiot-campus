"""Generate local, reproducible EALPR annotation review sheets (read-only source)."""
import argparse
import csv
from pathlib import Path
import random

from PIL import Image, ImageDraw, ImageFont
from audit_dataset import inspect_images, inspect_labels


def generate(root, output, count=24, seed=42):
    root, output = root.resolve(), output.resolve()
    if output == root or root in output.parents:
        raise ValueError('Output must be outside the raw dataset')
    if output.exists():
        raise FileExistsError(f'Use a new output directory: {output}')
    output.mkdir(parents=True)
    vehicle = root / 'EALPR Vechicles dataset'
    chars = root / 'EALPR- LP characters dataset'
    tasks = [('vehicles', vehicle / 'Vehicles', vehicle / 'Vehicles Labeling'),
             ('plates', root / 'EALPR- Plates dataset', chars / 'Characters Labeling')]
    manifest = []
    font = ImageFont.load_default(size=15)
    for kind, image_dir, label_dir in tasks:
        images, usable, _ = inspect_images(image_dir)
        pairs, classes, _ = inspect_labels(label_dir, images, usable)
        stems = random.Random(seed).sample(sorted(pairs), min(count, len(pairs)))
        for start in range(0, len(stems), 6):
            page = Image.new('RGB', (1200, 1050), '#e8edf2')
            draw = ImageDraw.Draw(page)
            draw.text((15, 10), f'{kind.upper()} | seed {seed} | page {start//6+1} | labels = original class IDs', fill='black', font=font)
            for i, stem in enumerate(stems[start:start+6]):
                path = images[stem][0]
                with Image.open(path) as raw:
                    image = raw.convert('RGB')
                # Enlarge small crops for review without changing the source.
                scale = min(560 / image.width, 290 / image.height)
                size = (max(1, round(image.width * scale)),
                        max(1, round(image.height * scale)))
                image = image.resize(size, Image.Resampling.LANCZOS)
                w,h = image.size
                overlay = ImageDraw.Draw(image)
                for cls,x,y,bw,bh in pairs[stem]:
                    x1,y1,x2,y2 = (x-bw/2)*w,(y-bh/2)*h,(x+bw/2)*w,(y+bh/2)*h
                    overlay.rectangle((x1,y1,x2,y2), outline='#00ff60', width=2)
                    # Numeric labels avoid font-dependent Arabic shaping.
                    tx,ty = max(0,int(x1)),max(0,int(y1)-17)
                    overlay.rectangle((tx,ty,tx+25,ty+16), fill='black')
                    overlay.text((tx+2,ty), str(cls), fill='white', font=font)
                left,top = 15+(i%2)*595, 40+(i//2)*335
                page.paste(image,(left+(560-w)//2,top+25+(290-h)//2))
                draw.text((left,top), f'{path.name} | {len(pairs[stem])} boxes', fill='black', font=font)
                manifest.append([kind,path.name,len(pairs[stem]),'', ''])
            page.save(output / f'{kind}_{start//6+1:02d}.png')
        print(f'{kind}: {len(stems)} sampled from {len(pairs)} structurally valid pairs')
    with (output/'review.csv').open('w',encoding='utf-8-sig',newline='') as f:
        writer=csv.writer(f)
        writer.writerow(['dataset','image','boxes','status','notes'])
        writer.writerows(manifest)
    print(f'Local review sheets and manifest: {output}')


if __name__ == '__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dataset',type=Path,required=True)
    parser.add_argument('--output',type=Path,required=True)
    parser.add_argument('--count',type=int,default=24)
    parser.add_argument('--seed',type=int,default=42)
    args=parser.parse_args()
    if args.count < 1:
        parser.error('--count must be positive')
    generate(args.dataset,args.output,args.count,args.seed)
