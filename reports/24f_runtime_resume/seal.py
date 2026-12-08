"""Inventory sealed artifacts and recheck capture hashes against the collector."""
import json
from pathlib import Path
from analyze import out, digest

root = Path.cwd().resolve()
capture = json.loads((out/"capture.json").read_text(encoding="utf-8"))
files = []
for path in sorted(out.rglob("*")):
    if not path.is_file() or not path.stat().st_size or "__pycache__" in path.parts:
        continue
    if path.name in {"deliverable_evidence.json","skeptic.json"} or "gate" in path.parts:
        continue
    h = digest(path)
    if path.parent == out/"raw" and path.name in capture["copied_hashes"]:
        assert h.lower() == capture["copied_hashes"][path.name].lower(), path.name
    rel = path.relative_to(root).as_posix()
    files.append({"artifact_path":rel,"sha256":h,"bytes":path.stat().st_size,"reproducible_command":f'Get-FileHash -Algorithm SHA256 -LiteralPath "{rel}"',"data_nature":"INFERRED" if path.name.startswith(("final_report","decision","metrics_")) else "REAL","aggregation_formula":"SHA-256 sobre todos os bytes do arquivo"})
for evidence in files:
    name = Path(evidence["artifact_path"]).name
    if name == "metrics_24F.json":
        metrics = json.loads((out/name).read_text(encoding="utf-8"))
        formulas = [f"{key}={metrics[key]['n']}/{metrics[key]['d']}" for key in ("destination","dwell","readiness","on_time","restoration","official_detour")]
        evidence.update(reproducible_command="python reports/24f_runtime_resume/analyze.py", aggregation_formula=", ".join(formulas))
    elif name == "forensics.json":
        evidence.update(reproducible_command="python reports/24f_runtime_resume/forensics.py", aggregation_formula="Contagem por sufixo e contagem de alvos por tick, por transação")
    elif name == "capture.json" or "raw/" in evidence["artifact_path"] and not name.startswith("archived_run_manifest"):
        evidence.update(reproducible_command="python -m reports.24f_runtime_resume.canary", aggregation_formula="60 rounds completos / 60 solicitados; streams capturados em uma execução")
(out/"deliverable_evidence.json").write_text(json.dumps({"review_label":"SCRIPT_CAPTURED","evidences":files},indent=2),encoding="utf-8")
