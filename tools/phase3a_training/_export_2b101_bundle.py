import hashlib
import json
from collections import defaultdict
from pathlib import Path

BASE = Path(r"c:\Users\ricar\OneDrive\Documentos\Dev\CsBot")
DIR = BASE / "training_runs" / "positioning_v2_real_temporal" / "positioning_authority_canary_v1" / "ct_single"
OUT = DIR / "export_2b101_full_bundle.txt"
DLL = Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\CsBotManager.dll")

parts = []

def add_file(title: str, path: Path):
    parts.append("\n" + "=" * 80)
    parts.append(title)
    parts.append("=" * 80)
    parts.append(path.read_text(encoding="utf-8", errors="replace") if path.exists() else "[NOT_FOUND]")

def slice_lines(rel_path: str, start: int, end: int, title: str):
    parts.append("\n" + "=" * 80)
    parts.append(f"{title} ({rel_path}:{start}-{end})")
    parts.append("=" * 80)
    lines = (BASE / rel_path).read_text(encoding="utf-8", errors="replace").splitlines()
    for i in range(max(1, start), min(len(lines), end) + 1):
        parts.append(f"{i}: {lines[i-1]}")

# 1-9
add_file("1. positioning_one_bot_canary.jsonl (3 rounds completos)", DIR / "positioning_one_bot_canary.jsonl")
add_file("2. stability_window_diagnostic.json", DIR / "stability_window_diagnostic.json")
add_file("3. rejection_taxonomy_diagnostic.json", DIR / "rejection_taxonomy_diagnostic.json")
add_file("4. masked_margin_diagnostic.json", DIR / "masked_margin_diagnostic.json")
add_file("5. ct_spot_mask_diagnostic.json", DIR / "ct_spot_mask_diagnostic.json")
add_file("6. short_round_boundary_diagnostic.json", DIR / "short_round_boundary_diagnostic.json")
add_file("7. short_live_verification.json", DIR / "short_live_verification.json")
add_file("8. PositioningAuthorityEligibilityGate.cs COMPLETO", BASE / "src/CsBotManager/PositioningAuthorityEligibilityGate.cs")
add_file("9. PositioningOneBotCanaryController.cs COMPLETO", BASE / "src/CsBotManager/PositioningOneBotCanaryController.cs")

# 10-13
slice_lines("src/CsBotManager/PositioningTransformerService.cs", 395, 675, "10. PositioningTransformerService.cs (PredictShadowBatch, ApplyMaskedArgmax, ApplyMaskedSoftmaxMargin)")
add_file("11. PositioningTransformerContract.cs COMPLETO", BASE / "src/CsBotManager/PositioningTransformerContract.cs")
slice_lines("src/CsBotManager/CsBotManagerPlugin.cs", 2100, 2235, "12. CsBotManagerPlugin.cs (EvaluateCtSingleAuthorityForBatch e chamada ao gate)")
slice_lines("src/CsBotManager/CsBotManagerPlugin.cs", 950, 975, "12b. CsBotManagerPlugin.cs (Reset por round)")
slice_lines("src/CsBotManager/PositioningAuthorityEligibilityGate.cs", 190, 250, "13. TeamDistributionGate (EvaluateCtTeamDistribution)")
add_file("14. StabilityTaxonomy2B101Tests.cs COMPLETO", BASE / "tests/CsBotManager.Tests/StabilityTaxonomy2B101Tests.cs")

# 15-17. Análise determinística dos 69 eventos
canary_recs = [json.loads(l) for l in (DIR / "positioning_one_bot_canary.jsonl").read_text(encoding="utf-8", errors="replace").splitlines() if l.strip()]
parts.append("\n" + "=" * 80)
parts.append(f"15. Os {len(canary_recs)} eventos da verificação curta (campos disponíveis no JSONL)")
parts.append("=" * 80)
for e in canary_recs:
    parts.append(json.dumps({
        "RunId": e.get("RunId"),
        "RoundId": e.get("RoundId"),
        "Tick": e.get("Tick"),
        "BotSlot": e.get("PlayerPseudonym"),
        "WindowSampleCount": e.get("WindowSampleCount"),
        "StableSectorCount": e.get("StableSectorCount"),
        "StableSpotCount": e.get("StableSpotCount"),
        "StateConfidence": e.get("ConfidenceState"),
        "SectorConfidence": e.get("ConfidenceSector"),
        "SpotConfidence": e.get("ConfidenceSpot"),
        "Top1Probability": e.get("Top1Probability"),
        "Top2Probability": e.get("Top2Probability"),
        "Margin": e.get("Margin"),
        "NeuralSector": e.get("NeuralSector"),
        "NeuralSpot": e.get("NeuralSpot"),
        "UtilitySector": e.get("UtilitySector"),
        "UtilitySpot": e.get("UtilitySpot"),
        "FailedGates": e.get("FailedGates"),
        "PrimaryRejectionReason": e.get("Reason"),
    }))

parts.append("\n" + "=" * 80)
parts.append("16. Agregação por gate e por bot (nos 69 eventos)")
parts.append("=" * 80)
by_bot = defaultdict(lambda: defaultdict(int))
for e in canary_recs:
    b = e.get("PlayerPseudonym", "?")
    d = by_bot[b]
    d["events"] += 1
    if (e.get("ConfidenceState") or 0) >= 0.75: d["state_conf_ok"] += 1
    if (e.get("ConfidenceSector") or 0) >= 0.80: d["sector_conf_ok"] += 1
    if (e.get("ConfidenceSpot") or 0) >= 0.75: d["spot_conf_ok"] += 1
    if (e.get("Margin") or 0) >= 0.10: d["margin_ok"] += 1
    if (e.get("StableSectorCount") or 0) >= 4: d["stable_sec_ok"] += 1
    if (e.get("StableSpotCount") or 0) >= 3: d["stable_spot_ok"] += 1
    if e.get("UtilitySector") not in (None, "", "UNKNOWN"): d["utility_ok"] += 1
parts.append(json.dumps({k: dict(v) for k, v in sorted(by_bot.items())}, indent=2))

parts.append("\n" + "=" * 80)
parts.append("17. Top 10 maior SectorConfidence e Top 10 maior StateConfidence")
parts.append("=" * 80)
top_sec = sorted(canary_recs, key=lambda x: x.get("ConfidenceSector") or 0.0, reverse=True)[:10]
top_st = sorted(canary_recs, key=lambda x: x.get("ConfidenceState") or 0.0, reverse=True)[:10]
parts.append("--- Top 10 SectorConfidence ---")
for e in top_sec:
    parts.append(json.dumps(e))
parts.append("--- Top 10 StateConfidence ---")
for e in top_st:
    parts.append(json.dumps(e))

# 18. Metadados
parts.append("\n" + "=" * 80)
parts.append("18. Metadados")
parts.append("=" * 80)
dll_sha = hashlib.sha256(DLL.read_bytes()).hexdigest() if DLL.exists() else "MISSING"
parts.append(f"DLL SHA-256: {dll_sha}")
onnx_files = list((BASE / "models").rglob("*.onnx*")) if (BASE / "models").exists() else []
for of in onnx_files:
    parts.append(f"Model file {of.relative_to(BASE)}: {hashlib.sha256(of.read_bytes()).hexdigest()}")
parts.append("Frequência configurada: 4 Hz (tickrate=64 Hz)")

OUT.write_text("\n".join(parts) + "\n", encoding="utf-8")
print("WROTE", OUT, "bytes=", OUT.stat().st_size)
