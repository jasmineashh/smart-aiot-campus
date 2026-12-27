import http.client
import io
import json
import sys
import threading
import unittest
from pathlib import Path

import numpy as np
from PIL import Image

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import predict
from plant_api import DiagnosisServer, MAX_BYTES

KEY = "test-only-" + "x" * 32


def encode(fmt="JPEG", size=(64, 48)):
    out = io.BytesIO()
    Image.new("RGB", size, (60, 140, 60)).save(out, fmt)
    return out.getvalue()


class FakePredictor:
    def __init__(self):
        self.sizes = []

    def predict(self, image):
        self.sizes.append(image.size)
        return {"plant": "Mint", "plant_confidence": 0.95, "symptom": "Rust", "symptom_confidence": 0.66,
                "top2": [{"symptom": "Rust", "confidence": 0.66}, {"symptom": "Leaf_Spot", "confidence": 0.17}],
                "note": None, "model_version": "test", "status": "ok"}


class ApiTests(unittest.TestCase):
    def setUp(self):
        self.predictor = FakePredictor()
        self.server = DiagnosisServer(("127.0.0.1", 0), self.predictor, KEY)
        self.thread = threading.Thread(target=self.server.serve_forever, kwargs={"poll_interval": .01}, daemon=True)
        self.thread.start()

    def tearDown(self):
        self.server.shutdown()
        self.server.server_close()
        self.thread.join()

    def call(self, method, path, body=None, headers=None):
        conn = http.client.HTTPConnection("127.0.0.1", self.server.server_address[1], timeout=5)
        conn.request(method, path, body=body, headers=headers or {})
        r = conn.getresponse()
        data = json.loads(r.read())
        conn.close()
        return r.status, data

    def post(self, body, mime="image/jpeg", key=KEY, path="/v1/diagnose"):
        headers = {"Content-Type": mime}
        if key is not None:
            headers["X-Plant-Service-Key"] = key
        return self.call("POST", path, body, headers)

    def test_health_needs_key(self):
        self.assertEqual(self.call("GET", "/v1/health")[0], 401)
        self.assertEqual(self.call("GET", "/v1/health", headers={"X-Plant-Service-Key": KEY}),
                         (200, {"version": 1, "ready": True}))

    def test_diagnose_jpeg_png_webp(self):
        for fmt, mime in [("JPEG", "image/jpeg"), ("PNG", "image/png"), ("WEBP", "image/webp")]:
            status, data = self.post(encode(fmt), mime)
            self.assertEqual(status, 200, fmt)
            self.assertEqual(data["plant"], "Mint")
            self.assertEqual(data["symptom"], "Rust")
            self.assertEqual(data["status"], "ok")
            self.assertEqual(len(data["top2"]), 2)
            self.assertIn("latencyMs", data)
        self.assertEqual(self.predictor.sizes, [(64, 48)] * 3)

    def test_rejects(self):
        self.assertEqual(self.post(encode(), key=None)[0], 401)
        self.assertEqual(self.post(encode(), key="wrong-" + "y" * 40)[0], 401)
        self.assertEqual(self.post(encode(), path="/v1/other")[0], 404)
        self.assertEqual(self.post(encode(), mime="image/gif")[0], 415)
        self.assertEqual(self.post(b"not an image")[1], {"error": "invalid_image"})
        self.assertEqual(self.post(encode("PNG"), mime="image/jpeg")[1], {"error": "invalid_image"})
        too_big = {"Content-Type": "image/jpeg", "X-Plant-Service-Key": KEY, "Content-Length": str(MAX_BYTES + 1)}
        self.assertEqual(self.call("POST", "/v1/diagnose", b"", too_big)[0], 413)
        self.assertEqual(self.post(encode("PNG", (8193, 1)), mime="image/png")[0], 413)
        self.assertEqual(self.predictor.sizes, [])

    def test_busy(self):
        with self.server.inference:
            self.assertEqual(self.post(encode()), (503, {"error": "diagnoser_busy"}))

    def test_bad_key_config_refused(self):
        with self.assertRaises(ValueError):
            DiagnosisServer(("127.0.0.1", 0), self.predictor, "short")
        with self.assertRaises(ValueError):
            DiagnosisServer(("0.0.0.0", 0), self.predictor, KEY)


class FakeSession:
    def __init__(self, logits):
        self.logits = np.array([logits], dtype=np.float32)

    def run(self, _, feed):
        (x,) = feed.values()
        assert x.shape == (1, 3, 224, 224) and x.dtype == np.float32
        return [self.logits]


def make_predictor(plant_logits, symptom_logits):
    p = predict.Predictor.__new__(predict.Predictor)
    p.m1, p.m2 = FakeSession(plant_logits), FakeSession(symptom_logits)
    p.in1 = p.in2 = "input"
    p.plants, p.symptoms = predict.CFG["model1_plant"], predict.CFG["model2_symptom"]
    p.t_plant, p.t_sym = predict.CFG["thresholds"]["plant"], predict.CFG["thresholds"]["symptom"]
    return p


class PipelineLogicTests(unittest.TestCase):
    # plant order: Grass, Mint, Other, Rose | symptom order: Downy, Healthy, Insect, Leaf_Spot, Mosaic, PM, Rust
    img = Image.new("RGB", (300, 200), (80, 120, 60))

    def test_mint_rust_ok(self):
        out = make_predictor([0, 5, 0, 0], [0, 0, 0, 2, 0, 0, 4]).predict(self.img)
        self.assertEqual((out["plant"], out["status"], out["symptom"]), ("Mint", "ok", "Rust"))
        self.assertEqual(out["top2"][1]["symptom"], "Leaf_Spot")

    def test_other_stops_before_model2(self):
        out = make_predictor([0, 0, 5, 0], [9, 0, 0, 0, 0, 0, 0]).predict(self.img)
        self.assertEqual((out["status"], out["symptom"], out["top2"]), ("not_supported_plant", None, []))

    def test_unsure_plant(self):
        out = make_predictor([1, 1.2, 1, 1], [0] * 7).predict(self.img)
        self.assertEqual(out["status"], "unsure_plant")

    def test_unsure_symptom_and_grass_note(self):
        out = make_predictor([5, 0, 0, 0], [1, 1.1, 1, 1, 1, 1, 1]).predict(self.img)
        self.assertEqual(out["status"], "unsure_symptom")
        self.assertIsNotNone(out["note"])

    def test_preprocess_shape(self):
        for size in [(640, 480), (480, 640), (224, 224), (225, 1000)]:
            x = predict.preprocess(Image.new("RGB", size))
            self.assertEqual(x.shape, (1, 3, 224, 224))


if __name__ == "__main__":
    unittest.main()
