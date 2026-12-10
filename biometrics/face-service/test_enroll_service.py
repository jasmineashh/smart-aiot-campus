import base64
import json
import threading
import unittest
import urllib.error
import urllib.request
from http.server import ThreadingHTTPServer
from types import SimpleNamespace

from enroll_service import MAX_IMAGES, check_face, make_handler


def face(x1=100, y1=100, x2=300, y2=320, score=0.9):
    return SimpleNamespace(bbox=(x1, y1, x2, y2), det_score=score)


SHAPE = (480, 640, 3)


class CheckFaceTests(unittest.TestCase):
    def test_good_face(self):
        f, reason = check_face([face()], SHAPE)
        self.assertIsNotNone(f)
        self.assertIsNone(reason)

    def test_rejections(self):
        cases = {
            "No face": [],
            "More than one": [face(), face()],
            "unclear": [face(score=0.3)],
            "too small": [face(x2=150)],
            "cut off": [face(x1=-5)],
        }
        for expected, faces in cases.items():
            f, reason = check_face(faces, SHAPE)
            self.assertIsNone(f)
            self.assertIn(expected, reason)


class FakeEmbedder:
    def embed(self, b64):
        return {"ok": True, "quality": 0.9, "vector": [0.0] * 512}


class ServiceTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.server = ThreadingHTTPServer(("127.0.0.1", 0), make_handler(FakeEmbedder(), "secret-key"))
        cls.url = f"http://127.0.0.1:{cls.server.server_address[1]}"
        threading.Thread(target=cls.server.serve_forever, daemon=True).start()

    @classmethod
    def tearDownClass(cls):
        cls.server.shutdown()

    def post(self, body, key="secret-key"):
        req = urllib.request.Request(self.url + "/embed", data=json.dumps(body).encode(),
                                     headers={"X-Device-Key": key, "Content-Type": "application/json"})
        try:
            with urllib.request.urlopen(req) as r:
                return r.status, json.loads(r.read())
        except urllib.error.HTTPError as e:
            return e.code, json.loads(e.read())

    def test_requires_device_key(self):
        status, _ = self.post({"images": ["x"]}, key="wrong")
        self.assertEqual(status, 401)

    def test_embeds(self):
        img = base64.b64encode(b"fake").decode()
        status, body = self.post({"images": [img, img]})
        self.assertEqual(status, 200)
        self.assertEqual(len(body["results"]), 2)
        self.assertEqual(len(body["results"][0]["vector"]), 512)

    def test_limits(self):
        self.assertEqual(self.post({"images": []})[0], 400)
        self.assertEqual(self.post({"images": ["x"] * (MAX_IMAGES + 1)})[0], 400)
        self.assertEqual(self.post({"wrong": 1})[0], 400)


if __name__ == "__main__":
    unittest.main()
