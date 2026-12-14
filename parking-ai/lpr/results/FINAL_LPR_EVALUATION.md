# Final held-out Egyptian LPR evaluation — Step 290

## Protocol
The frozen v1 protocol was selected using training and validation only. Both engines evaluated the same 190 held-out crops (1,248 annotated characters); the YOLO vehicle pipeline evaluated 312 held-out vehicle images (322 annotated plates). No post-test threshold selection was performed. All six dataset partitions passed integrity checks; 39 automated tests passed before inference. Automatic authorization remained disabled.

Protocol SHA-256: `020f2d747425a6b15f3bf4b985fe97ad4ba9b7a5b31de305768b9dc27846950e`.
Manifest SHA-256: `d455171af1c5a746bdc8c79d2db5006db309087c410061fed2c1465eb2dc0ad1`.

## Held-out crop comparison
| Metric | EasyOCR four-variant | Specialized YOLO11n |
|---|---:|---:|
| Correct / total | 55/190 | 172/190 |
| Exact match | 28.95% | 90.53% |
| Wilson 95% interval | 22.97–35.76% | 85.52–93.92% |
| CER | 32.69% | 1.92% |
| Letter CER | 40.23% | 1.69% |
| Digit CER | 33.80% | 2.09% |
| Valid format | 62.63% | 98.95% |
| Empty predictions | 1 | 0 |
| Mean latency (ms) | 3813.599 | 47.939 |
| Median latency (ms) | 3337.698 | 45.309 |
| P95 latency (ms) | 6886.421 | 68.145 |

The exact-match improvement was 61.58 percentage points; CER reduction was 94.12%; mean latency speedup was 79.55x. Both runs used CPU, four PyTorch threads, Python 3.11.9, torch 2.6.0+cpu, OpenCV 4.12.0 and NumPy 2.2.6. Ultralytics 8.3.228 and EasyOCR 1.7.2 ran in separate environments/sessions. Synthetic warmup was excluded. EasyOCR exact match scores the returned normalized plate, while CER uses its raw selected candidate; YOLO exact match requires Candidate status.

## Full vehicle results
314 true positives, 1 false positive, 8 false negatives; 315 predictions, 322 ground-truth plates. At fixed IoU 0.5: precision 99.68%, recall 97.52%, F1 98.59%. Mean matched detector IoU 91.37%; padded-box IoU 82.04%, with identical detection counts. These are fixed-threshold metrics, not mAP.

181/312 vehicles eligible (58.01%); 121 excluded for lack of a unique linked eligible crop and 10 for multiple annotated boxes. All 181 eligible vehicles matched a detection. 169/181 correct (93.37%; Wilson 95% interval 88.77–96.17%), CER 1.60%. On the same linked crops, 166/181 correct (91.71%), CER 1.76%. The observed paired accuracy difference is 1.66 percentage points; statistical significance is not established without discordant-pair counts. All-vehicle mean/median/P95 latency: 119.604/115.944/149.953 ms. 204/315 predictions were candidates (64.76%); 204/322 ground-truth plates had matched candidates (63.35%). Candidate status is not evidence of correct recognition or authorization.

## Limitations
Source linkage is a proxy, not independently verified registration identity. Class 17 (zero) lacks trained support. The manifest hashes images, not label bytes. Wilson intervals assume independence. Test accuracy is benchmark-specific and not proof of operational campus performance. No tuning or retraining on this test set; preserve these results and document any future protocol deviations. Keep private per-image predictions outside Git. This report is derived from the developer's supplied terminal summaries; original aggregate JSON files are the primary evidence.
