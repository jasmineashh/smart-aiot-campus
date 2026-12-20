"""Local-only live LPR demo. No database, network, recording or gate control."""
import argparse
import json
import math
import time
from collections import Counter
from pathlib import Path
from lpr_stabilizer import Stabilizer, StabilizationConfig


def main():
    p = argparse.ArgumentParser(description=__doc__)
    src = p.add_mutually_exclusive_group()
    src.add_argument('--camera', type=int, default=0)
    src.add_argument('--video', type=Path, help='Local authorized video only')
    src.add_argument('--demo-image', type=Path, help='Repeat one authorized image; not independent frames')
    p.add_argument('--fps', type=float, default=5)
    p.add_argument('--observations', type=int, default=3)
    p.add_argument('--max-gap', type=float, default=1.0)
    p.add_argument('--cooldown', type=float, default=5.0)
    p.add_argument('--min-box-iou', type=float, default=.30)
    p.add_argument('--seconds', type=float, default=0, help='0 means until Q or end of video')
    p.add_argument('--show-registration', action='store_true', help='Opt-in console disclosure; use synthetic or authorized plates only')
    p.add_argument('--headless', action='store_true')
    a = p.parse_args()
    if not math.isfinite(a.fps) or not 0 < a.fps <= 15 or not math.isfinite(a.seconds) or a.seconds < 0 or a.camera < 0:
        p.error('Invalid camera, fps or duration')
    if a.headless and not a.video and not a.seconds:
        p.error('Headless camera/demo requires --seconds')
    if a.demo_image and not a.seconds:
        p.error('Demo requires a finite --seconds duration')
    for path in (a.video, a.demo_image):
        if path and not path.is_file():
            p.error('Expected an existing local file')
    cfg = StabilizationConfig(a.observations, a.max_gap, a.cooldown, a.min_box_iou)
    from lpr_engine import LPREngine
    engine = LPREngine()
    engine.warmup()
    cv2 = engine.cv2
    stab = Stabilizer(cfg)
    cap = None
    counts = Counter()
    total_ms = 0.0
    start = time.monotonic()
    source = 'RepeatedImageDemo' if a.demo_image else 'LocalVideo' if a.video else 'Camera'
    try:
        if a.demo_image:
            demo = engine.read_image(a.demo_image)
        else:
            cap = cv2.VideoCapture(str(a.video) if a.video else a.camera)
            if not cap.isOpened():
                raise RuntimeError('Cannot open capture source')
            if not a.video:
                cap.set(cv2.CAP_PROP_FRAME_WIDTH, 1280)
                cap.set(cv2.CAP_PROP_FRAME_HEIGHT, 720)
        start = time.monotonic()
        next_due = start
        # For video, consume sequential frames at native playback rate (no looping).
        video_fps = cap.get(cv2.CAP_PROP_FPS) if a.video else 0
        if a.video and (not math.isfinite(video_fps) or video_fps <= 0):
            raise RuntimeError('Video has invalid FPS metadata')
        video_index = 0
        print(f'Source: {source}; authorization disabled; Q to exit', flush=True)
        while not a.seconds or time.monotonic()-start < a.seconds:
            if a.video:
                due = start+video_index/video_fps
                time.sleep(max(0, due-time.monotonic()))
            if a.demo_image:
                frame = demo.copy()
            else:
                ok, frame = cap.read()
                if not ok:
                    stab.reset()
                    if a.video:
                        print('Video ended or frame unavailable', flush=True)
                        break
                    raise RuntimeError('Camera frame unavailable; consensus cleared')
            now = time.monotonic()
            if a.video:
                video_index += 1
            if now >= next_due:
                next_due = now+1/a.fps
                result = engine.recognize_vehicle(frame)
                # Slow inference cannot produce a stale candidate.
                if time.monotonic()-now > cfg.max_gap_seconds:
                    stab.reset()
                    decision = {'status':'ReviewStaleFrame','observations':0,'registration_event':None}
                else:
                    decision = stab.observe(result, now)
                counts[decision['status']] += 1
                total_ms += result['latency_ms']
                if decision['registration_event']:
                    msg = {'event':'StableCandidate','authorization_enabled':False,'source':source}
                    if a.show_registration:
                        msg['registration'] = decision['registration_event']
                    print(json.dumps(msg, ensure_ascii=True), flush=True)
                if not a.headless:
                    for row in result['registrations']:
                        x1,y1,x2,y2 = map(int,row['detector_box'])
                        cv2.rectangle(frame,(x1,y1),(x2,y2),(0,200,255),2)
                    text = f"{decision['status']} | {decision['observations']}/{cfg.observations} | {result['latency_ms']:.0f} ms"
                    cv2.putText(frame,text,(10,30),cv2.FONT_HERSHEY_SIMPLEX,.65,(0,255,255),2)
                    cv2.putText(frame,'REVIEW ONLY - NO AUTHORIZATION',(10,60),cv2.FONT_HERSHEY_SIMPLEX,.6,(0,255,255),2)
                    cv2.imshow('Smart Parking - Local LPR',frame)
            if not a.headless and (cv2.waitKey(1)&0xff) in (ord('q'),27):
                break
            if a.demo_image:
                time.sleep(max(0,next_due-time.monotonic()))
    except KeyboardInterrupt:
        print('Stopped by operator')
    finally:
        if cap is not None:
            cap.release()
        if not a.headless:
            cv2.destroyAllWindows()
        n = sum(counts.values())
        print(json.dumps({'source':source,'observations_processed':n,'statuses':dict(counts),
                          'mean_inference_ms':total_ms/n if n else None,
                          'authorization_enabled':False},indent=2),flush=True)


if __name__ == '__main__':
    main()
