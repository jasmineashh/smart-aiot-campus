# Capacity-adjusted planning profiles (Step 297 update)

The live source remains actual administrator-verified observations in Neon. Current campus capacity catalog: Main Gate 200, Building G 150, Residential 100, Administration 50. No sensor coverage or campus historical source yet. Do not infer 500 empty spaces from unknown statuses.

This update adds a separate, always-available-after-generation planning view, labeled clearly as model-based historical reference estimates, local accuracy unvalidated. The dashboard does not name the reference city; full scientific attribution is retained here and in the existing reports. The Birmingham reference dataset is city-operated car park data, not another university. Transferability to AAST is unknown.

## Method

Use original UCI Parking Birmingham dataset (Stolfi, D., DOI 10.24432/C51K5Z), same frozen dataset hash and original training dates before 2016-11-26. Validation/held-out records are not used for the profile. For each campus capacity, choose five closest stable-capacity reference lots by absolute log ratio. Build median observed normalized occupancy per lot, weekday and half-hour (at most one nearest observation per date in each half-hour bin, within 7.5 minutes; >=2 distinct dates). Then median across reference lots with observations (>=2 lots needed). Missing values stay null. Capacity matching is only a reference-selection heuristic, not proof of similar campus behavior. All model inputs are expected historical typical-day fractions, not measured campus data. 30/60-minute lag and trailing mean computed from typical-day earlier bins; prior-day or same-weekday typical profiles used as seasonal expectations, with missing daily values falling back to typical current fraction. These are hypothetical scenario features, never written as observations. Frozen histogram gradient boosting estimators applied without refitting, output bounded and rounded to actual configured usable spaces. Generated profiles per day and capacity for both horizons target 10:00 to 16:30, actual admin zone matched by capacity. UI labels live verified data separately; no local accuracy claim, no physical availability guarantee. Two zones with equal capacity use same profile, and nearest historical lots can overlap. No individual space inference or operating-hour claims. Regenerate with actual new capacity values if catalog changes. Aggregate profile values are public reference-derived estimates only, not private data. The user can commit generated TS as reproducible display data; no raw dataset/model weights in Git.

## Build

Use existing parking-ai/.venv (original sklearn version). From repository root:
    python -m unittest discover -s parking-ai\forecast\tests -v
    set "OMP_NUM_THREADS=2"
    python parking-ai\forecast\build_planning_profiles.py --csv "%USERPROFILE%\Downloads\dataset.csv" --models parking-ai\forecast\outputs\birmingham_v1 --capacities 200 150 100 50
    cd frontend
    npm.cmd run build
    cd ..

Expected 21 forecast tests (9 benchmark + 9 API + 3 planning). Generator verifies frozen model bytes, dataset hash, code hash, and cutoff. No retraining or held-out evaluation. Existing API/backend unchanged. Build on Windows and check chart with actual generated profiles. In page choose day, horizon and chart time. If no profile exists for actual capacity, do not substitute fake. Verified observation form remains available under collapsible section. No Neon data changes.

Commit jointly with Step297 if not yet committed; if already committed, separate commit for the capacity adaptation. Ensure generated TS contains actual profiles, not empty placeholder.
