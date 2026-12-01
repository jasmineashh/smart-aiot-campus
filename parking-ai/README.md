# Smart Parking Artificial Intelligence

## 1. Overview

This module implements the artificial intelligence components of the Secure AIoT Smart Campus and City Ecosystem graduation project.

The Smart Parking AI module consists of two primary components:

- Egyptian Automatic License Plate Recognition (LPR).
- Parking occupancy and availability prediction.

The module is maintained independently of the biometric recognition service to avoid dependency conflicts and preserve subsystem isolation.

## 2. Development Environment

- Python: 3.11.9
- Dataset audit dependency: Pillow 13.0.0
- Local development: Windows
- Local memory: 15.8 GB
- Local graphics: Intel Iris Xe Graphics
- Planned GPU training environment: cloud-based GPU platform

An independent Python virtual environment is maintained under `parking-ai/.venv`.

## 3. Dataset Sources

### 3.1 Egyptian Automatic License Plate Recognition (EALPR)

Repository:
https://github.com/ahmedramadan96/EALPR

The dataset provides full vehicle images, cropped license plate images, individual character images, and YOLO-format bounding box annotations.

Reference:

A. R. Youssef, F. R. Sayed, and A. A. Ali, "A New Benchmark Dataset for Egyptian License Plate Detection and Recognition," 2022 7th Asia-Pacific Conference on Intelligent Robot Systems (ACIRS), pp. 106–111, 2022.

DOI: 10.1109/ACIRS55390.2022.9845514

Dataset reuse and redistribution permissions require confirmation before cloud upload, training and redistribution.

### 3.2 Parking Birmingham

Source: UCI Machine Learning Repository

https://archive.ics.uci.edu/dataset/482/parking+birmingham

The downloaded dataset contains 35,717 real parking occupancy observations, including parking location identifiers, capacity, occupancy and measurement timestamps.

It will serve as an external benchmark for parking availability forecasting. Campus-specific observations will be required for local validation and adaptation.

## 4. EALPR Dataset Audit Results

The following results were obtained by executing the dataset audit against the downloaded raw dataset.

| Metric | Result |
|---|---:|
| Vehicle images | 2,087 |
| Structurally valid vehicle image-label pairs | 2,086 |
| Valid license plate bounding boxes | 2,142 |
| Cropped license plate images | 2,069 |
| Structurally valid plate image-label pairs | 1,974 |
| Valid character bounding boxes | 10,769 |
| Individual character images | 10,505 |
| Readable character images | 10,504 |
| Defined character classes | 27 |
| Represented character classes | 26 |
| Missing character annotation files | 86 |
| Empty character annotation files | 5 |
| Invalid annotation rows | 5 |
| Annotation files containing invalid rows | 4 |
| Unreadable images across datasets | 3 |
| Exact duplicate vehicle groups | 4 |
| Exact duplicate plate groups | 55 |
| Exact duplicate character groups | 4 |
| Plate source image groups | 2,027 |
| Source groups containing multiple plate crops | 38 |

These values describe the initial structural audit and do not represent final cleaned training dataset counts.

## 5. Identified Dataset Limitations

The audit identified missing annotations, empty annotation files, invalid bounding boxes, unreadable images, duplicate images and imbalanced character distributions.

Class 17, representing the Arabic digit zero (٠), has no valid training samples.

Manual inspection of sample `1981_license_plate_1` revealed an apparent erroneous zero annotation with a bounding box height of zero. Its corresponding character image contains zero bytes.

All original class definitions will be preserved. Unsupported classes and malformed samples will be documented and handled during dataset preparation.

Exact duplicate images and related source image groups must be considered together during dataset splitting to prevent information leakage.

Visual inspection, near-duplicate detection, annotation consistency checks and repeated plate identity verification remain necessary before final training dataset preparation.

## 6. Planned LPR Architecture

1. Vehicle image acquisition.
2. License plate detection using a dedicated object detection model.
3. License plate cropping.
4. Character detection and recognition.
5. Character ordering and plate normalization.
6. Confidence-based recognition validation.
7. Secure backend authorization integration.

The existing EasyOCR implementation will serve as a recognition baseline.

A dedicated YOLO-based character recognition model will be evaluated against this baseline using a common held-out evaluation dataset.

Final model selection will depend on measured recognition accuracy, detection performance and inference latency.

## 7. Dataset Audit Implementation

Script:

`lpr/scripts/audit_dataset.py`

The audit performs read-only inspection of raw EALPR files and produces a JSON quality report.

Validation includes image readability, image dimensions, annotation syntax, bounding box geometry, class IDs, missing annotations, duplicate image contents and source image relationships.

Original dataset files are not modified.

## 8. Automated Testing

Test file:

`lpr/tests/test_audit_dataset.py`

The initial automated audit test suite contains five tests covering:

- Valid bounding boxes.
- Invalid bounding boxes.
- Image and annotation inventory.
- Invalid and empty annotations.
- Complete dataset audit behavior.

Initial local verification: 5 of 5 tests passed.

## 9. Repository and Data Management

Raw datasets are stored outside the source repository.

Virtual environments, raw datasets, generated training outputs and trained model weights must not be committed to Git.

Source code, dependency specifications, reproducible configuration files, automated tests and aggregated evaluation results are version-controlled.

## 10. Implementation Status

Completed:

- Independent parking AI project structure.
- Isolated Python environment.
- Dataset acquisition and initial inspection.
- EALPR class mapping verification.
- Automated structural dataset audit.
- Initial dataset quality analysis.
- Automated audit regression testing.

Pending:

- Dataset reuse permission confirmation.
- Visual annotation inspection.
- Duplicate resolution.
- Dataset cleaning and preparation.
- Leakage-aware dataset splitting.
- LPR baseline evaluation.
- Model training and evaluation.
- Cross-language plate normalization verification.
- Live camera inference.
- Secure gate authorization integration.
- Parking availability forecasting.
- Administrator prediction dashboard.