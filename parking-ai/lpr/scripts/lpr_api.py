"""Loopback-only, authenticated single-frame recognition. No gate or DB access."""
import hmac
import io
import json
import math
import os
import threading
import time
import warnings
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

MAX_BYTES = 4 * 1024 * 1024
MAX_PIXELS = 4_000_000
MAX_SIDE = 4096
MAX_INFERENCE_SECONDS = 3
TYPES = {"image/jpeg": "JPEG", "image/png": "PNG"}
STATUSES = {"Candidate", "InvalidFormat", "UnsupportedCharacter", "NoCharacters", "InvalidCrop"}


class ApiError(Exception):
    def __init__(self, status, code):
        self.status, self.code = status, code


def decode_image(data, mime):
    from PIL import Image
    import numpy as np
    try:
        with warnings.catch_warnings():
            warnings.simplefilter("error", Image.DecompressionBombWarning)
            with Image.open(io.BytesIO(data)) as image:
                if image.format != TYPES[mime] or getattr(image, "n_frames", 1) != 1:
                    raise ApiError(400, "invalid_image")
                w, h = image.size
                if not (0 < w <= MAX_SIDE and 0 < h <= MAX_SIDE and w*h <= MAX_PIXELS):
                    raise ApiError(413, "image_dimensions_exceeded")
                image.verify()
            with Image.open(io.BytesIO(data)) as image:
                return np.asarray(image.convert("RGB"))[:, :, ::-1].copy()
    except ApiError:
        raise
    except (Image.DecompressionBombError, Image.DecompressionBombWarning):
        raise ApiError(413, "image_dimensions_exceeded") from None
    except Exception:
        raise ApiError(400, "invalid_image") from None


def public_result(result):
    rows = []
    for row in result["registrations"]:
        status = row["status"]
        if status not in STATUSES:
            raise ValueError("unknown inference status")
        rows.append({
            "status": status,
            "registration": row["registration"] if status == "Candidate" else None,
            "validFormat": bool(row["valid_format"]),
            "detectorBox": row["detector_box"],
            "plateConfidence": row["plate_confidence"],
            "minCharacterConfidence": row.get("min_character_confidence", 0.0),
        })
    if len(rows) != result["detected_plates"] or len(rows) > 20:
        raise ValueError("invalid detection count")
    return {"version": 1, "detectedPlates": len(rows), "registrations": rows,
            "latencyMs": result["latency_ms"], "authorizationEnabled": False}


class RecognitionServer(ThreadingHTTPServer):
    daemon_threads = True
    request_queue_size = 4

    def __init__(self, address, engine, key):
        if address[0] != "127.0.0.1" or not 32 <= len(key) <= 256 or any(not "!" <= c <= "~" for c in key):
            raise ValueError("Loopback and an ASCII key of at least 32 characters required")
        self.engine = engine
        self.key = key
        self.slots = threading.BoundedSemaphore(4)
        self.inference = threading.Lock()
        super().__init__(address, Handler)

    def process_request(self, request, client_address):
        if not self.slots.acquire(blocking=False):
            self.shutdown_request(request)
            return
        try:
            super().process_request(request, client_address)
        except BaseException:
            self.slots.release()
            raise

    def process_request_thread(self, request, client_address):
        try:
            super().process_request_thread(request, client_address)
        finally:
            self.slots.release()

    def handle_error(self, request, client_address):
        pass  # Never log headers, image content, registration or exception payload.


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.0"

    def setup(self):
        self.request.settimeout(3)
        super().setup()

    def log_message(self, *args):
        pass

    def reply(self, status, data):
        payload = json.dumps(data, allow_nan=False, ensure_ascii=True).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Cache-Control", "no-store")
        self.send_header("Content-Length", str(len(payload)))
        self.send_header("Connection", "close")
        self.end_headers()
        self.wfile.write(payload)
        self.close_connection = True

    def authenticated(self):
        values = self.headers.get_all("X-Lpr-Service-Key", [])
        return len(values) == 1 and hmac.compare_digest(
            values[0].encode("utf-8"), self.server.key.encode("ascii"))

    def do_GET(self):
        if not self.authenticated():
            self.reply(401, {"error": "unauthorized"})
        elif self.path != "/v1/health":
            self.reply(404, {"error": "not_found"})
        else:
            self.reply(200, {"version": 1, "ready": True, "authorizationEnabled": False})

    def do_POST(self):
        locked = False
        try:
            if not self.authenticated():
                raise ApiError(401, "unauthorized")
            if self.path != "/v1/recognize":
                raise ApiError(404, "not_found")
            if self.headers.get("Transfer-Encoding"):
                raise ApiError(400, "unsupported_transfer_encoding")
            if self.headers.get("Content-Encoding", "identity") != "identity":
                raise ApiError(415, "unsupported_encoding")
            mime = self.headers.get("Content-Type", "").lower()
            if mime not in TYPES:
                raise ApiError(415, "unsupported_media_type")
            lengths = self.headers.get_all("Content-Length", [])
            if len(lengths) != 1 or not lengths[0].isascii() or not lengths[0].isdigit() or len(lengths[0]) > 10:
                raise ApiError(400, "invalid_content_length")
            length = int(lengths[0])
            if length > MAX_BYTES:
                raise ApiError(413, "image_too_large")
            if length == 0:
                raise ApiError(400, "invalid_image")
            locked = self.server.inference.acquire(blocking=False)
            if not locked:
                raise ApiError(503, "recognizer_busy")
            start = time.monotonic()
            chunks = bytearray()
            while len(chunks) < length:
                remaining = 3 - (time.monotonic() - start)
                if remaining <= 0:
                    raise ApiError(408, "request_timeout")
                self.connection.settimeout(remaining)
                chunk = self.rfile.read1(min(65536, length - len(chunks)))
                if not chunk:
                    raise ApiError(400, "incomplete_image")
                chunks.extend(chunk)
            data = bytes(chunks)
            self.connection.settimeout(3)
            image = decode_image(data, mime)
            result = public_result(self.server.engine.recognize_vehicle(image))
            if time.monotonic()-start > MAX_INFERENCE_SECONDS:
                raise ApiError(504, "recognition_timeout")
            if not math.isfinite(result["latencyMs"]):
                raise ValueError("invalid latency")
            self.reply(200, result)
        except ApiError as exc:
            self.reply(exc.status, {"error": exc.code})
        except TimeoutError:
            self.reply(408, {"error": "request_timeout"})
        except (BrokenPipeError, ConnectionResetError):
            pass
        except Exception:
            self.reply(500, {"error": "recognition_failed"})
        finally:
            if locked:
                self.server.inference.release()


def main():
    key = os.environ.get("LPR_SERVICE_KEY", "")
    if not 32 <= len(key) <= 256 or any(not "!" <= c <= "~" for c in key):
        raise SystemExit("Set LPR_SERVICE_KEY to a random ASCII key (at least 32 characters).")
    from lpr_engine import LPREngine
    engine = LPREngine()
    engine.warmup()
    with RecognitionServer(("127.0.0.1", 8765), engine, key) as server:
        print("LPR v1 ready on 127.0.0.1:8765; recognition only.", flush=True)
        try:
            server.serve_forever()
        except KeyboardInterrupt:
            pass


if __name__ == "__main__":
    main()
