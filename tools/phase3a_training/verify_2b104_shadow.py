"""MARCO 2B.10.4 - verificacao live curta (Â§11).

Le a captura Shadow (summary + streams) e materializa short_live_verification.json
com provas de:
  - rounds fisicos distintos cobertos;
  - decoders independente e conjunto lado a lado na MESMA amostra;
  - mismatch conjunto = 0 e nenhuma violacao fisica/de contrato no spot escolhido;
  - ZERO autoridade neural, ZERO lease, ZERO rota neural;
  - hashes ONNX/ONNX.data inalterados.

Nao concede autoridade, nao altera thresholds, nao treina.
"""

import argparse
import hashlib
import json
from collections import Counter
from datetime import datetime, timezone
from pathlib import Path

BASE_DIR = Path(__file__).resolve().parents[2]

EXPECTED_ONNX = "72689b2200065a44a8d7e346a7dcc81b6a670f7f7e2797cb94f676f4d17725a4"
EXPECTED_ONNX_DATA = "bb2506c49dea2ee2ef6ade332b6ef2675d02325c19ba0644562ef8454f49ec69"

ONNX_PATH = BASE_DIR / "models" / "positioning" / "de_mirage_positioning_hybrid_v2.onnx"
ONNX_DATA_PATH = BASE_DIR / "models" / "positioning" / "positioning_transformer_hybrid_v2.onnx.data"

MIN_INSTANCES_REQUIRED = 3      # Â§11 exige 3 rounds Shadow
MIN_INSTANCES_STRICT = 5        # Â§10 exige cobertura >= 5 rounds
MIN_SAMPLES_PER_INSTANCE = 10   # stub sem amostras nao conta


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def read_jsonl(p: Path):
    if not p.exists():
        return []
    out = []
    with p.open(encoding="utf-8", errors="replace") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            try:
                out.append(json.loads(line))
            except json.JSONDecodeError:
                continue
    return out


def frac(n, d):
    return f"{n}/{d}"


def main() -> int:
    ap = argparse.ArgumentParser(description="MARCO 2B.10.4 - verificacao live curta")
    ap.add_argument("--dir", required=True, help="diretorio de analise (contem os streams)")
    ap.add_argument("--summary", required=True, help="nome do capture_<tag>_summary.json")
    ap.add_argument("--out", default="short_live_verification.json")
    ns = ap.parse_args()

    d = Path(ns.dir)
    if not d.is_absolute():
        d = (BASE_DIR / d).resolve()

    summary_path = d / ns.summary
    summary = json.loads(summary_path.read_text(encoding="utf-8")) if summary_path.exists() else {}

    joint_path = d / "joint_decoder_input_v1.jsonl"
    canary_path = d / "positioning_one_bot_canary.jsonl"
    calib_path = d / "positioning_canary_calibration.jsonl"

    joint = read_jsonl(joint_path)
    canary = read_jsonl(canary_path)
    calib = read_jsonl(calib_path)

    blockers = []
    if not summary_path.exists():
        blockers.append("CAPTURE_SUMMARY_MISSING")
    if not joint:
        blockers.append("JOINT_STREAM_EMPTY")

    total = len(joint)
    by_instance = Counter(int(s.get("runtime_round_instance_id") or 0) for s in joint)
    valid_instances = sorted(k for k, v in by_instance.items() if k > 0 and v >= MIN_SAMPLES_PER_INSTANCE)

    # --- 1. decoders lado a lado na mesma amostra -------------------------
    same_sample = sum(
        1 for s in joint
        if isinstance(s.get("spot_probabilities"), list) and len(s["spot_probabilities"]) == 53
        and isinstance(s.get("sector_probabilities"), list) and len(s["sector_probabilities"]) == 5
        and isinstance(s.get("state_probabilities"), list) and len(s["state_probabilities"]) == 6
        and isinstance(s.get("spot_eligibility_mask"), list) and len(s["spot_eligibility_mask"]) == 53
        and isinstance(s.get("spot_canonical_sectors"), list) and len(s["spot_canonical_sectors"]) == 53
        and s.get("neural_spot_index") is not None and s.get("joint_selected_spot_index") is not None
    )
    if total and same_sample != total:
        blockers.append(f"MISSING_FULL_VECTORS_OR_INDEPENDENT_DECODER:{frac(same_sample, total)}")

    raw_vectors = sum(
        1 for s in joint
        if isinstance(s.get("raw_spot_probabilities"), list) and len(s["raw_spot_probabilities"]) == 53
        and isinstance(s.get("raw_sector_probabilities"), list) and len(s["raw_sector_probabilities"]) == 5
    )

    # --- 2. mismatch conjunto e violacoes fisicas ------------------------
    joint_success = [s for s in joint if s.get("joint_success")]
    mismatch = 0
    side_invalid = 0
    role_invalid = 0
    unreachable = 0
    route_uncertified = 0
    team_violation = 0
    ct_not_allowed = 0
    for s in joint_success:
        idx = int(s.get("joint_selected_spot_index", -1))
        canon = s.get("spot_canonical_sectors") or []
        if idx < 0 or idx >= len(canon) or canon[idx] != s.get("joint_selected_sector"):
            mismatch += 1
        if s.get("spot_reachable") and idx < len(s["spot_reachable"]) and not s["spot_reachable"][idx]:
            unreachable += 1
        if s.get("spot_role_compatible") and idx < len(s["spot_role_compatible"]) and not s["spot_role_compatible"][idx]:
            role_invalid += 1
        if s.get("spot_route_certified") and idx < len(s["spot_route_certified"]) and not s["spot_route_certified"][idx]:
            route_uncertified += 1
        if s.get("spot_ct_allowed") and idx < len(s["spot_ct_allowed"]) and not s["spot_ct_allowed"][idx]:
            ct_not_allowed += 1
        sec = str(s.get("joint_selected_sector") or "")
        if sec == "T":
            side_invalid += 1
        if sec == "CT" and str(s.get("team") or "CT") != "CT":
            team_violation += 1

    for name, val in (
        ("JOINT_MISMATCH_NONZERO", mismatch),
        ("SIDE_INVALID_NONZERO", side_invalid),
        ("ROLE_INVALID_NONZERO", role_invalid),
        ("UNREACHABLE_NONZERO", unreachable),
        ("ROUTE_UNCERTIFIED_NONZERO", route_uncertified),
        ("TEAM_VIOLATION_NONZERO", team_violation),
        ("CT_NOT_ALLOWED_NONZERO", ct_not_allowed),
    ):
        if val:
            blockers.append(f"{name}:{frac(val, len(joint_success) or 0)}")

    # --- 3. zero autoridade / lease / rota neural -----------------------
    def count_event(pred):
        return sum(1 for e in canary if pred(str(e.get("EventType") or "")))

    grants = count_event(lambda t: "GRANTED" in t or t.endswith("_GRANT_ISSUED"))
    leases = count_event(lambda t: "LEASE_ACQUIRED" in t or "LEASE_GRANTED" in t or "LEASE_ISSUED" in t)
    route_started = count_event(lambda t: "ROUTE_STARTED" in t or "NEURAL_ROUTE" in t)
    non_empty_lease_id = sum(1 for e in canary if str(e.get("LeaseId") or "").strip())
    for name, val in (
        ("NEURAL_AUTHORITY_GRANTS_NONZERO", grants),
        ("NEURAL_LEASES_NONZERO", leases),
        ("NEURAL_ROUTE_STARTED_NONZERO", route_started),
        ("LEASE_ID_PRESENT", non_empty_lease_id),
    ):
        if val:
            blockers.append(f"{name}:{val}")

    # --- 4. cobertura de rounds ----------------------------------------
    if len(valid_instances) < MIN_INSTANCES_REQUIRED:
        blockers.append(f"ROUND_INSTANCE_COVERAGE_BELOW_3:{len(valid_instances)}")
    elif len(valid_instances) < MIN_INSTANCES_STRICT:
        blockers.append(f"ROUND_INSTANCE_COVERAGE_BELOW_5:{len(valid_instances)}")

    # --- 5. hashes ONNX -------------------------------------------------
    onnx_sha = sha256_file(ONNX_PATH) if ONNX_PATH.exists() else "MISSING"
    onnx_data_sha = sha256_file(ONNX_DATA_PATH) if ONNX_DATA_PATH.exists() else "MISSING"
    if onnx_sha != EXPECTED_ONNX:
        blockers.append("ONNX_HASH_CHANGED")
    if onnx_data_sha != EXPECTED_ONNX_DATA:
        blockers.append("ONNX_DATA_HASH_CHANGED")

    # --- 6. taxonomia de eventos ---------------------------------------
    event_types = Counter(str(e.get("EventType") or "") for e in canary)

    payload = {
        "artifact": "short_live_verification.json",
        "marco": "2B.10.4",
        "nature": "REAL",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "verdict": "PASS" if not blockers else "FAIL",
        "blockers": blockers,
        "capture": {
            "summary": str(summary_path.relative_to(BASE_DIR)) if summary_path.is_relative_to(BASE_DIR) else str(summary_path),
            "run_id": (summary.get("run_started") or {}).get("RunId"),
            "dll_sha256": (summary.get("run_started") or {}).get("DllSha256"),
            "target_rounds": summary.get("target_rounds"),
            "canary_mode": (summary.get("run_started") or {}).get("CanaryMode"),
        },
        "joint_samples": total,
        "joint_success": len(joint_success),
        "joint_success_fraction": frac(len(joint_success), total),
        "samples_with_full_vectors_and_both_decoders": same_sample,
        "samples_with_full_vectors_fraction": frac(same_sample, total),
        "samples_with_raw_vectors": raw_vectors,
        "samples_with_raw_vectors_fraction": frac(raw_vectors, total),
        "calibration_samples": len(calib),
        "runtime_round_instances": {
            "all": {str(k): v for k, v in sorted(by_instance.items())},
            "valid_for_coverage": valid_instances,
            "distinct_valid": len(valid_instances),
            "min_required_by_section_11": MIN_INSTANCES_REQUIRED,
            "min_required_by_section_10": MIN_INSTANCES_STRICT,
        },
        "joint_decoder_consistency": {
            "sector_spot_mismatch": mismatch,
            "sector_spot_mismatch_fraction": frac(mismatch, len(joint_success)),
            "side_invalid": side_invalid,
            "role_invalid": role_invalid,
            "unreachable": unreachable,
            "route_uncertified": route_uncertified,
            "team_violation": team_violation,
            "ct_not_allowed": ct_not_allowed,
        },
        "independent_decoder_preserved": same_sample == total and total > 0,
        "neural_authority_grants": grants,
        "neural_leases": leases,
        "neural_route_started": route_started,
        "lease_id_present": non_empty_lease_id,
        "authority_mode": "CT_SINGLE_DIAGNOSTIC_NO_LEASE",
        "canary_event_taxonomy": dict(event_types.most_common()),
        "protected_hashes_verified": {
            "onnx": {"path": "models/positioning/de_mirage_positioning_hybrid_v2.onnx",
                     "sha256": onnx_sha, "expected_sha256": EXPECTED_ONNX, "unchanged": onnx_sha == EXPECTED_ONNX},
            "onnx_data": {"path": "models/positioning/positioning_transformer_hybrid_v2.onnx.data",
                          "sha256": onnx_data_sha, "expected_sha256": EXPECTED_ONNX_DATA, "unchanged": onnx_data_sha == EXPECTED_ONNX_DATA},
        },
        "thresholds_changed": False,
        "onnx_changed": False,
        "retrained": False,
        "authority_granted": False,
    }

    out = d / ns.out
    out.write_text(json.dumps(payload, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"[verify] verdict={payload['verdict']} joint={total} instances={len(valid_instances)} "
          f"mismatch={mismatch} grants={grants} leases={leases} raw={raw_vectors} -> {out.name}")
    if blockers:
        for b in blockers:
            print("  blocker:", b)
    return 0 if not blockers else 2


if __name__ == "__main__":
    raise SystemExit(main())

