"""Face embedding service for enrolling faces from the website.

The admin dashboard sends photos to the backend; the backend forwards them
here; this service finds the face in each photo and returns its 512-number
ArcFace embedding (the same model as live_recognition.py). The backend then
saves the embeddings. Photos are processed in memory and never stored.

Only the backend should call this service: it listens on 127.0.0.1 and
requires the same device key as the cameras (X-Device-Key header).

Usage (keep it running next to the backend):
  python enroll_service.py               # http://127.0.0.1:5300
  python enroll_service.py --port 5300

Device key: DEVICE_KEY or Security__DeviceApiKey environment variable,
otherwise it asks for it once at start-up.
"""

import argparse
import base64
import binascii
import hmac
import json
import os
import threading
from getpass import getpass
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

MAX_IMAGES = 5
MAX_IMAGE_BYTES = 4 * 1024 * 1024     # per photo, after base64 decoding
MAX_BODY_BYTES = 30 * 1024 * 1024
MIN_DET_SCORE = 0.60                  # how sure the detector is that it's a face
MIN_FACE_PX = 80                      # face box must be at least this wide


def check_face(faces, image_shape):
    """Pick the face to enroll, or explain why the photo can't be used.

    Returns (face, None) on success or (None, reason).
    """
    if not faces:
        return None, "No face found. Face the camera with good light."
    if len(faces) > 1:
        return None, "More than one face in the photo. Only the person being enrolled should be visible."
    face = faces[0]
    x1, y1, x2, y2 = face.bbox
    if float(face.det_score) < MIN_DET_SCORE:
        return None, "Face is unclear. Use better light and look straight at the camera."
    if (x2 - x1) < MIN_FACE_PX:
        return None, "Face is too small. Move closer to the camera."
    h, w = image_shape[:2]
    if x1 < 0 or y1 < 0 or x2 > w or y2 > h:
        return None, "Face is cut off at the edge. Centre your face in the frame."
    return face, None


def decode_image(b64):
    import cv2
    import numpy as np

    if "," in b64[:80]:                       # strip "data:image/jpeg;base64,"
        b64 = b64.split(",", 1)[1]
    try:
        raw = base64.b64decode(b64, validate=True)
    except (binascii.Error, ValueError):
        return None, "Photo is not valid image data."
    if len(raw) > MAX_IMAGE_BYTES:
        return None, "Photo is too large (max 4 MB)."
    img = cv2.imdecode(np.frombuffer(raw, np.uint8), cv2.IMREAD_COLOR)
    if img is None:
        return None, "Photo could not be read. Use JPG or PNG."
    return img, None


class Embedder:
    def __init__(self):
        from insightface.app import FaceAnalysis
        self.app = FaceAnalysis(name="buffalo_l", providers=["CPUExecutionProvider"])
        self.app.prepare(ctx_id=-1, det_size=(640, 640))
        self.lock = threading.Lock()          # the model is not thread-safe

    def embed(self, b64):
        img, reason = decode_image(b64)
        if reason:
            return {"ok": False, "reason": reason}
        with self.lock:
            faces = self.app.get(img)
        face, reason = check_face(faces, img.shape)
        if reason:
            return {"ok": False, "reason": reason}
        return {"ok": True,
                "quality": round(float(face.det_score), 3),
                "vector": [round(float(x), 6) for x in face.normed_embedding]}


def make_handler(embedder, device_key):
    class Handler(BaseHTTPRequestHandler):
        def log_message(self, fmt, *args):     # never log request bodies
            print(f"[enroll] {self.address_string()} {fmt % args}")

        def reply(self, status, body):
            data = json.dumps(body).encode()
            self.send_response(status)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)

        def do_GET(self):
            if self.path == "/health":
                return self.reply(200, {"status": "ok", "model": "buffalo_l"})
            self.reply(404, {"message": "Not found."})

        def do_POST(self):
            if self.path != "/embed":
                return self.reply(404, {"message": "Not found."})
            sent = self.headers.get("X-Device-Key", "")
            if not hmac.compare_digest(sent.encode(), device_key.encode()):
                return self.reply(401, {"message": "Invalid device key."})
            length = int(self.headers.get("Content-Length") or 0)
            if length <= 0 or length > MAX_BODY_BYTES:
                return self.reply(413, {"message": "Request is empty or too large."})
            try:
                body = json.loads(self.rfile.read(length))
                images = body["images"]
                assert isinstance(images, list) and all(isinstance(i, str) for i in images)
            except Exception:
                return self.reply(400, {"message": "Send JSON: {\"images\": [base64, ...]}."})
            if not 1 <= len(images) <= MAX_IMAGES:
                return self.reply(400, {"message": f"Send between 1 and {MAX_IMAGES} photos."})
            self.reply(200, {"results": [embedder.embed(i) for i in images]})

    return Handler


def main():
    ap = argparse.ArgumentParser(description=__doc__,
                                 formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--port", type=int, default=5300)
    args = ap.parse_args()

    key = (os.getenv("DEVICE_KEY") or os.getenv("Security__DeviceApiKey")
           or getpass("Enter development device API key: "))
    if not key:
        raise SystemExit("A device key is required.")

    print("Loading face model (first time can take a minute)...")
    embedder = Embedder()
    server = ThreadingHTTPServer(("127.0.0.1", args.port), make_handler(embedder, key))
    print(f"Enrollment service ready on http://127.0.0.1:{args.port}  (Ctrl+C to stop)")
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        print("\nStopped.")


if __name__ == "__main__":
    main()
