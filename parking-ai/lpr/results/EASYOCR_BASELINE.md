# EasyOCR Baseline Evaluation

## Objective

Establish a quantitative recognition benchmark for the
specialized Egyptian license plate recognition model.

## Experimental configuration

- Dataset: EALPR frozen benchmark, version 1
- EasyOCR: 1.7.2
- PyTorch: 2.6.0+cpu
- Recognition language: Arabic
- Hardware execution: CPU
- Training smoke-test samples: 5
- Validation samples: 187
- Validation ground-truth characters: 1208
- Held-out test samples: 190
- Regression tests: 24/24 passed
- Regression test duration: 0.267 seconds

## Dataset integrity

Split manifest SHA-256:

d455171af1c5a746bdc8c79d2db5006db309087c410061fed2c1465eb2dc0ad1

Training and validation image integrity checks passed.
Frozen dataset assignments were preserved.

## Evaluated configurations

OCR-1: Original plate crop.

OCR-2: Grayscale conversion.

OCR-3: Grayscale conversion with CLAHE.

OCR-4: Existing four-variant OCR pipeline incorporating
header cropping, grayscale conversion, 3x resizing,
CLAHE and confidence-based candidate selection.

## Validation results

| Metric | OCR-1 | OCR-2 | OCR-3 | OCR-4 |
|---|---:|---:|---:|---:|
| Samples | 187 | 187 | 187 | 187 |
| Exact-match accuracy (%) | 6.42 | 6.42 | 2.14 | 31.55 |
| CER (%) | 69.95 | 70.45 | 74.92 | 32.53 |
| Letter CER (%) | 70.21 | 71.16 | 77.42 | 38.90 |
| Digit CER (%) | 80.18 | 79.15 | 84.43 | 32.75 |
| Valid format rate (%) | 16.58 | 16.58 | 11.23 | 62.03 |
| Empty predictions | 18 | 24 | 22 | 2 |
| Mean latency (ms) | 767.28 | 730.32 | 717.09 | 5643.22 |
| Median latency (ms) | 617.59 | 632.93 | 593.98 | 4652.27 |
| Correct plates | 12 | 12 | 4 | 59 |

## Baseline selection

OCR-4 achieved the highest exact-match accuracy
and lowest character error rate.

It is provisionally selected as the primary EasyOCR
recognition baseline for comparison with the specialized
character recognition model.

Compared with OCR-1, OCR-4 achieved approximately:

- 4.92 times the exact-match accuracy.
- 53.49% relative reduction in CER.
- 7.35 times the mean processing latency.

## Limitations

The experiment evaluates recognition using existing
plate crops rather than complete vehicle images.

Ground truth is derived from dataset annotations and
spatial character ordering. Annotation errors and
unusual plate layouts may affect measured results.

OCR configurations were selected using validation data.
The held-out test set remains unevaluated.

The existing four-variant implementation uses its
returned normalized plate for exact-match scoring
and its selected candidate for character-error scoring.
This distinction must be retained when interpreting
the metrics.

Latency includes image preprocessing and OCR processing,
but excludes initial model loading.

These results do not establish campus-specific
recognition accuracy or automated gate safety.

The confidence scores are not calibrated probabilities
of correct registration recognition.

## Conclusion

The conventional OCR baseline demonstrates limitations
in Egyptian license plate recognition accuracy and
processing efficiency.

These results motivate the development of specialized
plate detection and character recognition models.

Final comparative conclusions require evaluation
on the same reserved held-out test set.