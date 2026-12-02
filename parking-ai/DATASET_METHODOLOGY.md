# EALPR dataset preparation — Smart Parking

## Scope and provenance

The Egyptian Automatic License Plate Recognition (EALPR) dataset is the external benchmark for the two-stage parking LPR pipeline. Source paper DOI: `10.1109/ACIRS55390.2022.9845514` (bibliographic details and reuse permission must be verified before publication or training). Raw data and generated datasets remain outside the repository. Python 3.11 and Pillow 13.0.0 were used for the local audit. No campus-specific accuracy is established by this preparation.

## Structural and semantic filtering

| Stage | Vehicle images | Plate crops |
|---|---:|---:|
| Raw images | 2087 | 2069 |
| Structurally valid nonempty image-label pairs | 2086 | 1974 |
| Application-compatible recognition format | Not applied | 1376 |
| After exact duplicate filtering | 2082 | 1309 |
| After sampled visual exclusions | 2079 | 1308 |

The original 27 character IDs are preserved. Class 17 (Arabic zero) has no valid annotated examples. Recognition eligibility requires 2–3 letters and 3–4 digits; genuine shorter registrations are not necessarily annotation errors and remain in the raw dataset. The 34 eligible exact duplicate plate pairs were handled conservatively: one representative retained for the one very-close pair; both samples quarantined for 33 pairs with weaker annotation agreement. Four exact vehicle duplicate pairs were reduced to one representative each after verifying IoU >= 0.90. No raw files are deleted.

The sampled visual review used seed 42 and 24 vehicle images plus 24 plate crops. The recorded review decisions were 21 accepted and 3 questionable vehicles; 19 accepted, 2 questionable and 3 rejected plate crops. Questionable and rejected samples were excluded from initial candidates where not already excluded. Review decisions were based on annotated contact sheets, not exhaustive full-resolution verification. Unreviewed samples are not manually certified.

## Leakage-aware grouping and split planning

Source IDs link vehicle images, plate crops and related character crops. Exact duplicate relationships, 64-bit difference-hash candidate relationships at Hamming distance <= 4, and repeated annotation-derived registration sequences are grouped transitively. Letters are ordered right-to-left and digits left-to-right by horizontal bounding-box position for identity inference. This is not independent identity verification and does not reliably handle all layouts or annotation defects.

Grouping reported 2087 source IDs, 1384 connected groups (largest 16), 63 exact duplicate groups across all three inventories, 333 near-duplicate candidate pairs and 309 annotation identity groups. These categories overlap. The final preparation uses 1383 active groups. Original and updated grouping reports had matching SHA-256 hashes: `ef3812bf5806d0e30e04264e719b6b0e2766c2dbacfb86992ff52b5bfe656d4a`.

A shared assignment across both detection tasks is selected from 64 seeded greedy candidate assignments balancing sample counts and represented character frequencies. Seed 42 and target ratios 70/15/15 are fixed for this benchmark. Maximum allowed image proportion deviation is 2.5 percentage points. Every represented character class must occur in each split. Augmentation, model fitting and tuning must not use test images; validation is used for model selection, and test data is reserved for final evaluation.

## Generated benchmark (local execution verified)

| Task | Split | Images | Annotated objects |
|---|---|---:|---:|
| Plate detection | Train | 1455 | 1492 |
| Plate detection | Validation | 312 | 321 |
| Plate detection | Test | 312 | 322 |
| Character detection | Train | 931 | 6015 |
| Character detection | Validation | 187 | 1208 |
| Character detection | Test | 190 | 1248 |
| Total | All | 3387 | 10606 |

Local generation returned the same statistics as plan-only mode, and image/label file counts matched for all six splits. All 26 represented character classes occur in every recognition split. Source and exact-image manifest leakage counts were reported as zero; the consolidated group/source/hash recheck is pending at this checkpoint. These checks cannot prove absence of undetected near-duplicates or repeated vehicle identities.

## Reproduction

From the repository root in PowerShell, set `$dataRoot` to the external dataset directory, `$lpr` to `Join-Path $dataRoot 'lpr\EALPR-master\EALPR-master'`, and `$reports` to `Join-Path $dataRoot 'reports'`. Use a new output directory for any rerun; never overwrite the frozen benchmark.

Required reports: `ealpr_audit.json`, `ealpr_source_groups_v2.json`, `ealpr_duplicate_geometry.json`, `ealpr_recognition_candidates.csv`, and `ealpr_visual_review_v2/review_completed.csv`. Preserve these private/local inputs, the output `split_manifest.csv` and `preparation_report.json` for reproducibility. The preparation script records input-report SHA-256 checksums; it does not independently regenerate every earlier manual decision or hash every raw label file.

```powershell
& '.\parking-ai\.venv\Scripts\python.exe' '.\parking-ai\lpr\scripts\prepare_dataset.py' --dataset "$lpr" --reports "$reports" --output "$processed" --seed 42 --plan-only
# Once the plan passes, repeat without --plan-only, with the same unused output path.
& '.\parking-ai\.venv\Scripts\python.exe' -m unittest discover -s '.\parking-ai\lpr\tests' -v
```

The scripts and tests may be version-controlled; do not commit dataset images, private report manifests, virtual environments or trained weights. Dataset reuse and cloud-upload permission are unresolved. Do not upload or train until permission is verified. Class 17 remains unsupported; class 14 (`ھ`) requires mapping to `ه` during application normalization. Full normalization parity, end-to-end recognition metrics and campus-specific validation are future work.
