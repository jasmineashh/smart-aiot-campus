"""Private synthetic real-model smoke test; no camera, dataset or plate output."""
import io
import json
import os
import urllib.request
from PIL import Image


def main():
    key = os.environ["LPR_SERVICE_KEY"]
    headers = {"X-Lpr-Service-Key": key}
    base = "http://127.0.0.1:8765/v1/"
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
    with opener.open(urllib.request.Request(base + "health", headers=headers), timeout=5) as response:
        health = json.load(response)
    assert health == {"version": 1, "ready": True, "authorizationEnabled": False}
    image = io.BytesIO()
    Image.new("RGB", (640, 480), "white").save(image, "PNG")
    with opener.open(urllib.request.Request(base + "recognize", data=image.getvalue(),
                    headers={**headers, "Content-Type": "image/png"}, method="POST"), timeout=5) as response:
        data = json.load(response)
    assert data["version"] == 1 and data["authorizationEnabled"] is False
    assert data["detectedPlates"] == len(data["registrations"])
    print("REAL MODEL API SMOKE: PASSED")
    print("Detected plates:", data["detectedPlates"])
    print("Latency ms:", round(data["latencyMs"], 2))
    print("Authorization enabled: false")


if __name__ == "__main__":
    main()
