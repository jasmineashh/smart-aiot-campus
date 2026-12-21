"""Authorized live camera -> ASP.NET -> frozen LPR -> PostgreSQL access events.

No image file writes, no plate logging, no gate actuation. Device keys are environment-only.
"""
import argparse
import json
import os
import re
import time
import urllib.error
import urllib.request
import uuid

BASE = "http://127.0.0.1:5200/api/parking/access/v1/devices"
MAX_BYTES = 4 * 1024 * 1024


class CameraApiError(Exception):
    def __init__(self, status, code):
        super().__init__(f"HTTP {status}: {code}")
        self.status, self.code = status, code


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


class CampusAccessClient:
    def __init__(self, device, key):
        if not re.fullmatch(r"[A-Za-z0-9-]{1,40}", device):
            raise ValueError("Invalid device identifier")
        if not 32 <= len(key) <= 256 or any(not "!" <= c <= "~" for c in key):
            raise ValueError("Device key missing or invalid")
        self.device = device
        self.key = key
        self.opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect())
        self.session = None
        self.sequence = 0

    def _post(self, suffix, image=None):
        headers = {"X-Parking-Device-Key": self.key, "Accept": "application/json"}
        if image is not None:
            headers["Content-Type"] = "image/jpeg"
        req = urllib.request.Request(f"{BASE}/{self.device}/{suffix}", data=image if image is not None else b"",
                                     headers=headers, method="POST")
        try:
            with self.opener.open(req, timeout=10) as response:
                raw = response.read(65537)
                if len(raw) > 65536 or response.headers.get_content_type() != "application/json":
                    raise CameraApiError(502, "invalid_response")
                result = json.loads(raw)
                if not isinstance(result, dict):
                    raise CameraApiError(502, "invalid_response")
                return result
        except urllib.error.HTTPError as exc:
            try:
                body = json.loads(exc.read(4096))
                code = body.get("error", "request_failed")
                if not isinstance(code,str) or not re.fullmatch(r"[a-z_]{1,80}",code):
                    code = "request_failed"
            except Exception:
                code = "request_failed"
            raise CameraApiError(exc.code, code) from None
        except (urllib.error.URLError, TimeoutError, OSError):
            raise CameraApiError(503, "backend_unavailable") from None
        except (ValueError, TypeError):
            raise CameraApiError(502, "invalid_response") from None

    def open_session(self):
        data = self._post("sessions")
        try:
            self.session = str(uuid.UUID(data["sessionId"]))
            if type(data["nextSequence"]) is not int or data["nextSequence"] != 1:
                raise ValueError()
            if data["expiresAfterSeconds"] != 60:
                raise ValueError()
        except (ValueError, TypeError, KeyError, AttributeError):
            self.session = None
            raise CameraApiError(502, "invalid_session_response") from None
        self.sequence = 0

    def submit(self, jpeg):
        if not self.session or not jpeg or len(jpeg) > MAX_BYTES or self.sequence >= 300:
            raise ValueError("Invalid session or frame")
        self.sequence += 1
        result = self._post(f"sessions/{self.session}/frames/{self.sequence}", jpeg)
        if result.get("gateActuationEnabled") is not False or not isinstance(result.get("status"), str) or \
                type(result.get("observations")) is not int or not 0 <= result["observations"] <= 3:
            raise CameraApiError(502, "invalid_recognition_response")
        event_id = result.get("eventId")
        if event_id is not None:
            try:
                uuid.UUID(event_id)
            except (ValueError, TypeError, AttributeError):
                raise CameraApiError(502, "invalid_event_id") from None
        return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--device", required=True, choices=("entry", "exit"))
    parser.add_argument("--camera", type=int, default=0)
    parser.add_argument("--fps", type=float, default=3.0)
    args = parser.parse_args()
    if args.camera < 0 or not 1 <= args.fps <= 5:
        parser.error("Camera index must be nonnegative; fps must be 1–5")
    key = os.environ.get(f"ParkingAccess__Devices__{args.device}__Key", "")
    try:
        client = CampusAccessClient(args.device, key)
    except ValueError:
        parser.error("Run the Step 294 launcher in this CMD before starting capture.")
    import cv2
    capture = cv2.VideoCapture(args.camera)
    title = f"Campus Parking - {args.device.upper()}"
    if not capture.isOpened():
        capture.release()
        raise SystemExit("Camera unavailable; choose the correct camera index.")
    capture.set(cv2.CAP_PROP_FRAME_WIDTH, 1280)
    capture.set(cv2.CAP_PROP_FRAME_HEIGHT, 720)
    status = "Connecting..."
    observations = 0
    event_wait = False
    due = time.monotonic()
    session_started = 0.0
    previous_session = False
    print("Camera capture enabled. Q: quit. N: next vehicle after a completed event.", flush=True)
    print("No plates or images are logged; no gate operation.", flush=True)
    try:
        while True:
            ok, frame = capture.read()
            if not ok or frame is None:
                raise RuntimeError("Camera disconnected; capture session invalidated on timeout.")
            now = time.monotonic()
            if not event_wait and now >= due:
                if not previous_session or now - session_started >= 61:
                    client.open_session()
                    previous_session = True
                    session_started = time.monotonic()
                due = now + 1 / args.fps
                if client.sequence >= 300:
                    status, observations = "Session renewing", 0
                    due = session_started + 61
                    continue
                height, width = frame.shape[:2]
                scale = min(1.0, 1920 / max(width, height))
                send_frame = cv2.resize(frame, (max(1, int(width*scale)), max(1, int(height*scale)))) if scale < 1 else frame
                encoded, jpg = cv2.imencode(".jpg", send_frame, [cv2.IMWRITE_JPEG_QUALITY, 85])
                if not encoded or jpg.nbytes > MAX_BYTES:
                    raise RuntimeError("Camera frame exceeds upload limit.")
                try:
                    result = client.submit(jpg.tobytes())
                except CameraApiError as exc:
                    if exc.code == "replayed_frame":
                        status, observations = "Duplicate frame rejected", 0
                    elif exc.code == "invalid_or_expired_session" and time.monotonic()-session_started >= 58:
                        status, observations = "Session renewing", 0
                        due = session_started + 61
                    else:
                        raise
                else:
                    status, observations = result["status"], result["observations"]
                    if result.get("eventId") is not None or observations == 3:
                        # Never produce repeated events from one continuously visible vehicle.
                        event_wait = True
                        print(f"Access decision: {status}. Check administrator dashboard.", flush=True)
                # A fresh frame is read on the next iteration; no reused static images.
            cv2.rectangle(frame,(0,0),(frame.shape[1],92),(15,30,45),-1)
            cv2.putText(frame,f"{status} | observations {observations}/3",(12,30),cv2.FONT_HERSHEY_SIMPLEX,.65,(255,255,255),2)
            cv2.putText(frame,"N: next vehicle after removal" if event_wait else "Q: stop capture | review in dashboard",
                        (12,65),cv2.FONT_HERSHEY_SIMPLEX,.55,(140,230,255),2)
            cv2.imshow(title,frame)
            k=cv2.waitKey(1)&0xff
            if k in (ord("q"),27): break
            if k==ord("n") and event_wait:
                event_wait=False
                previous_session=False
                status,observations="Next vehicle",0
                due=time.monotonic()
    except (CameraApiError, RuntimeError, ValueError) as exc:
        print(f"Capture stopped: {exc}",flush=True)
        print("No automatic access action was performed. Wait for the session to expire before reconnecting.",flush=True)
        return 1
    except KeyboardInterrupt:
        pass
    finally:
        capture.release()
        cv2.destroyAllWindows()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
