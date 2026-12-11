# Egyptian License Plate Recognition — Experimental Record

## Experiment ENV-001: EasyOCR CPU Environment

Date: 2026-12-11

### Objective

Establish a reproducible CPU-based Arabic OCR environment
for benchmarking Egyptian license plate recognition.

### Hardware and software

- Operating system: Windows
- Local memory: 15.8 GB
- Graphics: Intel Iris Xe
- Python: 3.11.9
- EasyOCR: 1.7.2
- PyTorch: 2.6.0+cpu
- Torchvision: 0.21.0+cpu
- NumPy: 2.2.6
- OpenCV: 4.12.0
- Pillow: 13.0.0
- CUDA available: False
- Recognition language: Arabic

### Pretrained models

| Model | Size in bytes |
|---|---:|
| craft_mlt_25k.pth | 83152330 |
| arabic.pth | 215400714 |
| Total | 298553044 |

Model files are stored locally under models/easyocr/
and excluded from Git.

### Verified results

| Metric | Result |
|---|---|
| Package imports | Passed |
| Dependency conflicts | None reported |
| Automated regression tests | 18/18 passed |
| Regression test duration | 0.622 seconds |
| Offline model initialization | Passed |
| Measured initialization time | 4.642 seconds |

The initialization time represents a single measured
local execution, not average inference latency.

### Frozen recognition benchmark

| Split | Plate crops | Characters |
|---|---:|---:|
| Training | 931 | 6015 |
| Validation | 187 | 1208 |
| Testing | 190 | 1248 |
| Total | 1308 | 8471 |

The test split remains reserved for final evaluation.

### Experimental status

The dataset owner has granted permission to use EALPR,
as confirmed by the project developer. Permission scope
for redistribution and third-party cloud uploads must
be documented separately.

The pretrained OCR environment has been successfully
initialized. Recognition accuracy and inference latency
have not yet been evaluated.

No dataset modifications, backend changes, database
changes or specialized model training were performed
during this experiment.