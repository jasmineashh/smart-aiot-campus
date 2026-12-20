import http.client
import io
import json
import sys
import threading
import unittest
from pathlib import Path
from PIL import Image

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))
from lpr_api import RecognitionServer, MAX_BYTES

KEY = "test-only-" + "x" * 32


def png(size=(40, 30)):
    out = io.BytesIO()
    Image.new("RGB", size, "white").save(out, "PNG")
    return out.getvalue()


class FakeEngine:
    def recognize_vehicle(self, image):
        assert image.shape == (30, 40, 3)
        return {"detected_plates": 1, "latency_ms": 12.5, "registrations": [
            {"status": "Candidate", "registration": "اب 123", "valid_format": True,
             "detector_box": [0, 0, 20, 10], "plate_confidence": .95,
             "min_character_confidence": .8}]}


class ApiTests(unittest.TestCase):
    def setUp(self):
        self.server = RecognitionServer(("127.0.0.1", 0), FakeEngine(), KEY)
        self.thread = threading.Thread(target=self.server.serve_forever, kwargs={"poll_interval": .01}, daemon=True)
        self.thread.start()

    def tearDown(self):
        self.server.shutdown()
        self.server.server_close()
        self.thread.join()

    def call(self, method="POST", path="/v1/recognize", body=None, key=KEY, mime="image/png", headers=None):
        conn = http.client.HTTPConnection("127.0.0.1", self.server.server_port, timeout=5)
        request_headers = {"Content-Type": mime, **(headers or {})}
        if key is not None:
            request_headers["X-Lpr-Service-Key"] = key
        try:
            conn.request(method, path, body=body, headers=request_headers)
            r = conn.getresponse()
            return r.status, json.loads(r.read())
        finally:
            conn.close()

    def test_health(self):
        code, data = self.call("GET", "/v1/health")
        self.assertEqual(code, 200)
        self.assertTrue(data["ready"])

    def test_success(self):
        code, data = self.call(body=png())
        self.assertEqual(code, 200)
        self.assertEqual(data["detectedPlates"], 1)
        self.assertEqual(data["registrations"][0]["registration"], "اب 123")
        self.assertIs(data["authorizationEnabled"], False)

    def test_unauthenticated(self):
        self.assertEqual(self.call(body=png(), key=None)[0], 401)
        self.assertEqual(self.call("GET", "/v1/health", key="wrong")[0], 401)

    def test_invalid_image(self):
        self.assertEqual(self.call(body=b"not an image")[0], 400)

    def test_mime_mismatch(self):
        self.assertEqual(self.call(body=png(), mime="image/jpeg")[0], 400)

    def test_content_type(self):
        self.assertEqual(self.call(body=png(), mime="text/plain")[0], 415)

    def test_size_limit(self):
        self.assertEqual(self.call(body=b"", headers={"Content-Length": str(MAX_BYTES+1)})[0], 413)

    def test_dimension_limit(self):
        self.assertEqual(self.call(body=png((4097, 1)))[0], 413)

    def test_busy(self):
        with self.server.inference:
            self.assertEqual(self.call(body=png())[0], 503)

    def test_failure(self):
        self.server.engine.recognize_vehicle = lambda x: (_ for _ in ()).throw(RuntimeError("private"))
        self.assertEqual(self.call(body=png()), (500, {"error": "recognition_failed"}))

    def test_late_result(self):
        from unittest.mock import patch
        import lpr_api
        with patch.object(lpr_api, "MAX_INFERENCE_SECONDS", -1):
            self.assertEqual(self.call(body=png())[0], 504)

    def test_no_arbitrary_path(self):
        self.assertEqual(self.call(path="/v1/recognize?path=file", body=png())[0], 404)


if __name__ == "__main__":
    unittest.main()
