# plant-ai — plant + leaf symptom diagnosis (Smart Irrigation)

Two **PyTorch** models (torchvision **ConvNeXt-Tiny**), exported to **ONNX** and run with **onnxruntime** (CPU, no GPU, no PyTorch needed):

| model | file | classes (output order) |
|---|---|---|
| Model 1 — which plant | `models/model1_plant.onnx` | `Grass, Mint, Other, Rose` |
| Model 2 — leaf symptom | `models/model2_symptom.onnx` | `Downy_Mildew, Healthy, Insect_Damage, Leaf_Spot, Mosaic, Powdery_Mildew, Rust` |

Same pattern as `parking-ai/lpr`: a **loopback-only** Python service (`127.0.0.1:8767`) protected by a service key.
The ASP.NET backend calls it; the service never touches the database.

```
image ──► Model 1 ── Other ──────────────► status "not_supported_plant"  (stop)
             │   └── confidence < 0.5 ───► status "unsure_plant"         (stop)
             └── Grass / Mint / Rose ──► Model 2 ──► top-2 symptoms
                                            ├── top-1 ≥ 0.5 → "ok"
                                            └── top-1 < 0.5 → "unsure_symptom"
```

## Files
| file | what |
|---|---|
| `predict.py` | loads both ONNX models, preprocessing, two-stage pipeline (also a CLI) |
| `plant_api.py` | HTTP service (`/v1/health`, `/v1/diagnose`) |
| `config/class_names.json` | class names in output order, thresholds, model version |
| `config/preprocessing.json` | exact preprocessing (must not change) |
| `tests/test_plant_api.py` | API + pipeline-logic tests (fake models, no weights needed) |

## Model weights (not in git)
Each ONNX file is ~111 MB (GitHub's limit is 100 MB), so `models/` is git-ignored.
Download `smartcampus_inference.zip` from the team Drive (`smartCampus-AI/`) and copy the two `.onnx` files into `plant-ai/models/`.
Another folder can be used with the environment variable `PLANT_AI_MODELS_DIR`.

## Setup (Windows, from the repository root)
```
python -m venv plant-ai\.venv
plant-ai\.venv\Scripts\python.exe -m pip install -r plant-ai\requirements.txt
```

Quick check on one image (no service):
```
plant-ai\.venv\Scripts\python.exe plant-ai\predict.py path\to\leaf.jpg
```

Tests (no model files needed):
```
plant-ai\.venv\Scripts\python.exe -m pip install pytest
plant-ai\.venv\Scripts\python.exe -m pytest -q plant-ai\tests
```

## Run the service
```
set PLANT_AI_SERVICE_KEY=<random ASCII key, 32+ characters>
plant-ai\.venv\Scripts\python.exe plant-ai\plant_api.py
```
Prints `Plant AI v1 ready on 127.0.0.1:8767; diagnosis only.`
The backend must use the same key (config `PlantAi:ServiceKey`).

## API
All requests need header `X-Plant-Service-Key: <key>`.

`GET /v1/health` → `{"version": 1, "ready": true}`

`POST /v1/diagnose` — body = raw image bytes, `Content-Type: image/jpeg | image/png | image/webp`, max 4 MB.
```json
{
  "version": 1,
  "status": "ok",
  "plant": "Mint",
  "plantConfidence": 0.95,
  "symptom": "Rust",
  "symptomConfidence": 0.66,
  "top2": [{"symptom": "Rust", "confidence": 0.66}, {"symptom": "Leaf_Spot", "confidence": 0.17}],
  "note": null,
  "modelVersion": "model1=m1_v2_convnext_tiny, model2=exp_G_convnext_herbinsect (2026-12-27)",
  "latencyMs": 180.4
}
```
For `not_supported_plant` / `unsure_plant`, `symptom` is `null` and `top2` is empty.
Errors: `{"error": "<code>"}` with 400 / 401 / 404 / 408 / 413 / 415 / 500 / 503 / 504 (same style as the LPR API).

## Results and limits (be honest in the UI)
- Results are **symptom-like** ("Rust-like symptoms"), not a lab diagnosis. Always show the top-2: Rust and Leaf_Spot are often confused.
- Model 1 (iNaturalist test, unseen photographers): 90.1 %. On 43 web images of diseased mint: 38/43 recognised as Mint.
- Full pipeline on 36 diseased-mint web images: top-1 75 %, top-2 92 %.
- No `Wilting` class (no training data). Model 2 is **not validated on grass** (`note` says so).
- Only web images so far — real campus photos are still needed.
- ONNX export checked against PyTorch: identical answers on 12 images (max probability difference < 1e-6).
