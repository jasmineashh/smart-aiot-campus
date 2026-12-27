# SmartCampus-AI inference: Model 1 (plant) -> Model 2 (symptom)
# Needs only: onnxruntime, numpy, Pillow   (no PyTorch, no GPU)
import io, json, os, sys
import numpy as np
import onnxruntime as ort
from PIL import Image, ImageOps

HERE = os.path.dirname(os.path.abspath(__file__))
CONFIG_DIR = os.path.join(HERE, "config")
MODELS_DIR = os.environ.get("PLANT_AI_MODELS_DIR", os.path.join(HERE, "models"))
CFG = json.load(open(os.path.join(CONFIG_DIR, "class_names.json"), encoding="utf-8"))
PRE = json.load(open(os.path.join(CONFIG_DIR, "preprocessing.json"), encoding="utf-8"))
SIZE = PRE["size"]
MEAN = np.array(PRE["mean"], dtype=np.float32).reshape(3, 1, 1)
STD = np.array(PRE["std"], dtype=np.float32).reshape(3, 1, 1)


def load_image(image):
    if isinstance(image, Image.Image):
        img = image
    elif isinstance(image, (bytes, bytearray)):
        img = Image.open(io.BytesIO(image))
    else:
        img = Image.open(image)
    return ImageOps.exif_transpose(img).convert("RGB")


def preprocess(img):
    # same as torchvision: Resize(224) -> CenterCrop(224) -> ToTensor -> Normalize
    w, h = img.size
    if w <= h:
        nw, nh = SIZE, int(SIZE * h / w)
    else:
        nw, nh = int(SIZE * w / h), SIZE
    img = img.resize((nw, nh), Image.BILINEAR)
    left, top = int(round((nw - SIZE) / 2.0)), int(round((nh - SIZE) / 2.0))
    img = img.crop((left, top, left + SIZE, top + SIZE))
    x = np.asarray(img, dtype=np.float32).transpose(2, 0, 1) / 255.0
    return ((x - MEAN) / STD)[None].astype(np.float32)   # [1, 3, 224, 224]


def softmax(z):
    z = z - z.max()
    e = np.exp(z)
    return e / e.sum()


class Predictor:
    def __init__(self, model_dir=MODELS_DIR):
        prov = ["CPUExecutionProvider"]
        self.m1 = ort.InferenceSession(os.path.join(model_dir, "model1_plant.onnx"), providers=prov)
        self.m2 = ort.InferenceSession(os.path.join(model_dir, "model2_symptom.onnx"), providers=prov)
        self.in1, self.in2 = self.m1.get_inputs()[0].name, self.m2.get_inputs()[0].name
        self.plants, self.symptoms = CFG["model1_plant"], CFG["model2_symptom"]
        self.t_plant, self.t_sym = CFG["thresholds"]["plant"], CFG["thresholds"]["symptom"]

    def predict(self, image):
        x = preprocess(load_image(image))
        p1 = softmax(self.m1.run(None, {self.in1: x})[0][0])
        i = int(p1.argmax())
        out = {"plant": self.plants[i], "plant_confidence": round(float(p1[i]), 4),
               "symptom": None, "symptom_confidence": None, "top2": [], "note": None,
               "model_version": CFG["version"]}
        if out["plant"] == "Other":
            out["status"] = "not_supported_plant"
            return out
        if p1[i] < self.t_plant:
            out["status"] = "unsure_plant"
            return out
        p2 = softmax(self.m2.run(None, {self.in2: x})[0][0])
        top = np.argsort(-p2)[:2]
        out["top2"] = [{"symptom": self.symptoms[j], "confidence": round(float(p2[j]), 4)} for j in top]
        out["symptom"], out["symptom_confidence"] = out["top2"][0]["symptom"], out["top2"][0]["confidence"]
        out["status"] = "ok" if p2[top[0]] >= self.t_sym else "unsure_symptom"
        if out["plant"] == "Grass":
            out["note"] = "symptom model not validated on grass"
        return out


if __name__ == "__main__":
    if len(sys.argv) < 2:
        print("usage: python predict.py image1.jpg [image2.jpg ...]")
        sys.exit(1)
    p = Predictor()
    for path in sys.argv[1:]:
        print(json.dumps({"image": path, **p.predict(path)}, ensure_ascii=False, indent=2))
