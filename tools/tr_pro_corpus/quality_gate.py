"""FASE E: Quality gate deterministico por demo (ACCEPTED / QUARANTINED / REJECTED)."""

from __future__ import annotations

from dataclasses import asdict, dataclass
from pathlib import Path
from typing import Any

import numpy as np
import pandas as pd

from . import MACROFASE, append_jsonl_fsync, utc_now_iso, write_json_atomic

MIRAGE_XY_ABS_LIMIT = 8192.0
MIRAGE_Z_ABS_LIMIT = 4096.0
MAX_TICK_GAP_WITHIN_LIVE_ROUND = 640  # 10s a 64 ticks/s


@dataclass
class QualityGateResult:
    """Resultado do quality gate para 1 demo Mirage."""

    demo_id: str
    demo_sha256: str
    quality_status: str  # ACCEPTED | QUARANTINED | REJECTED
    reasons: list[str]
    round_count: int
    row_count: int
    tr_row_count: int
    finite_positions_ratio: float
    c4_lifecycle_valid_ratio: float
    c4_lifecycle_valid: bool
    monotonic_ticks: bool
    unique_players: int
    recorded_at_utc: str

    def to_dict(self) -> dict[str, Any]:
        return asdict(self)


def _check_c4_lifecycle_by_round(df: pd.DataFrame) -> float:
    """Verifica se transicoes de C4State por round respeitam fisica causal basica."""
    if df.empty or "C4State" not in df.columns:
        return 0.0
    valid_rounds = 0
    total_rounds = 0
    # Ordem causal permitida: CARRIED/DROPPED <-> PLANTING -> PLANTED -> DEFUSED/EXPLODED
    for _, grp in df.groupby("RoundId", sort=False):
        total_rounds += 1
        states = grp.drop_duplicates("Tick")["C4State"].tolist()
        seen_planted = False
        seen_terminal = False
        round_ok = True
        for st in states:
            if st in ("DEFUSED", "EXPLODED"):
                if not seen_planted:
                    round_ok = False
                    break
                seen_terminal = True
            elif st == "PLANTED":
                if seen_terminal:
                    round_ok = False
                    break
                seen_planted = True
            elif st in ("CARRIED", "DROPPED", "PLANTING"):
                if seen_planted or seen_terminal:
                    round_ok = False
                    break
        if round_ok:
            valid_rounds += 1
    return float(valid_rounds / max(1, total_rounds))


def evaluate_demo_quality(
    df: pd.DataFrame,
    meta: dict[str, Any],
    *,
    seen_hashes: set[str] | None = None,
    min_rounds_required: int = 10,
    allow_documented_forfeit_min_rounds: int = 6,
) -> QualityGateResult:
    """Executa todas as verificacoes da FASE E sem mutar o dataset."""
    reasons: list[str] = []
    quarantine_reasons: list[str] = []
    demo_id = str(meta.get("demo_id", ""))
    demo_sha = str(meta.get("demo_sha256", ""))

    # 1. Mapa e header/client
    if str(meta.get("map_name", "")).lower() != "de_mirage":
        reasons.append("INVALID_MAP_NOT_MIRAGE")
    if meta.get("client_name") and not meta.get("is_gotv", True):
        reasons.append("NON_GOTV_OR_POV_ONLY")

    # 2. Duplicidade de hash
    if seen_hashes is not None and demo_sha and demo_sha.lower() in seen_hashes:
        reasons.append("DUPLICATE_DEMO_HASH")

    if df.empty:
        reasons.append("EMPTY_DATAFRAME")
        return QualityGateResult(
            demo_id=demo_id,
            demo_sha256=demo_sha,
            quality_status="REJECTED",
            reasons=reasons,
            round_count=0,
            row_count=0,
            tr_row_count=0,
            finite_positions_ratio=0.0,
            c4_lifecycle_valid_ratio=0.0,
            c4_lifecycle_valid=False,
            monotonic_ticks=False,
            unique_players=0,
            recorded_at_utc=utc_now_iso(),
        )

    # 3. Rounds jogaveis e dois times validos
    rounds = sorted(df["RoundId"].unique().tolist())
    round_count = len(rounds)
    if round_count < allow_documented_forfeit_min_rounds:
        reasons.append(f"INSUFFICIENT_ROUNDS_{round_count}")
    elif round_count < min_rounds_required:
        # Aceita se houver termino consistente (forfeit/mercy) apenas se >=6, caso contrario rejeita/quarentena
        has_winner = bool((df["RoundWinner"] > 0).any())
        if not has_winner:
            reasons.append(f"SHORT_DEMO_WITHOUT_OUTCOME_{round_count}")

    sides_present = set(df["Side"].unique().tolist())
    if not ({"CT", "TR"} <= sides_present):
        reasons.append("MISSING_CT_OR_TR_TEAM")

    unique_players = int(meta.get("unique_players", df["SlotOrStableDemoPlayerId"].nunique()))
    if unique_players < 8:
        reasons.append(f"INSUFFICIENT_PLAYERS_{unique_players}")

    # 4. Ticks monotonicos por jogador e RoundIds consistentes
    monotonic_ok = True
    for _, grp in df.groupby("SlotOrStableDemoPlayerId", sort=False):
        tks = grp["Tick"].to_numpy()
        rds = grp["RoundId"].to_numpy()
        if np.any(np.diff(tks) <= 0) or np.any(np.diff(rds) < 0):
            monotonic_ok = False
            break
    if not monotonic_ok:
        reasons.append("NON_MONOTONIC_TICKS_OR_ROUNDS")

    # 5. Posicoes finitas e sem coordinate explosion (para vivos ou todas posicoes)
    alive_df = df[df["IsAlive"]]
    pos_df = alive_df if not alive_df.empty else df
    px = pos_df["PositionX"].to_numpy(dtype=np.float64)
    py = pos_df["PositionY"].to_numpy(dtype=np.float64)
    pz = pos_df["PositionZ"].to_numpy(dtype=np.float64)
    finite_mask = np.isfinite(px) & np.isfinite(py) & np.isfinite(pz)
    finite_ratio = float(np.mean(finite_mask)) if len(finite_mask) > 0 else 0.0
    if finite_ratio < 1.0:
        reasons.append("NON_FINITE_POSITIONS")

    if finite_mask.any():
        if (
            np.max(np.abs(px[finite_mask])) > MIRAGE_XY_ABS_LIMIT
            or np.max(np.abs(py[finite_mask])) > MIRAGE_XY_ABS_LIMIT
            or np.max(np.abs(pz[finite_mask])) > MIRAGE_Z_ABS_LIMIT
        ):
            reasons.append("COORDINATE_EXPLOSION")

    # 6. Gaps severos em ticks vivos (excluindo intervalos entre rounds)
    severe_gap = False
    for _, rgrp in df.groupby("RoundId", sort=False):
        rt = np.sort(rgrp["Tick"].unique())
        if len(rt) > 1 and np.max(np.diff(rt)) > MAX_TICK_GAP_WITHIN_LIVE_ROUND:
            severe_gap = True
            break
    if severe_gap:
        quarantine_reasons.append("SEVERE_TICK_GAP_WITHIN_ROUND")

    # 7. C4 lifecycle causal
    c4_ratio = _check_c4_lifecycle_by_round(df)
    c4_valid = c4_ratio >= 0.95
    if not c4_valid:
        quarantine_reasons.append(f"C4_LIFECYCLE_RATIO_{c4_ratio:.3f}")

    # 8. Consistencia de mortes durante jogo LIVE (FreezeTime == False). Spawns/resets em FreezeTime == True
    # (knife-to-live, halftime swap, reconexao/pausa tatica em freeze) sao normais no CS2.
    death_anomaly = False
    for (_, _), grp in df.groupby(["RoundId", "SlotOrStableDemoPlayerId"], sort=False):
        live_mask = ~grp["FreezeTime"].to_numpy(dtype=bool) if "FreezeTime" in grp.columns else np.ones(len(grp), dtype=bool)
        alive_seq = grp["IsAlive"].to_numpy(dtype=bool)[live_mask]
        if len(alive_seq) > 2:
            seen_true = False
            seen_dead_after_true = False
            for a in alive_seq:
                if a:
                    if seen_dead_after_true:
                        death_anomaly = True
                        break
                    seen_true = True
                elif seen_true:
                    seen_dead_after_true = True
        if death_anomaly:
            break
    if death_anomaly:
        quarantine_reasons.append("RESPAWN_WITHIN_ROUND_ANOMALY")

    all_reasons = reasons + quarantine_reasons
    if reasons:
        status = "REJECTED"
    elif quarantine_reasons:
        status = "QUARANTINED"
    else:
        status = "ACCEPTED"

    tr_count = int((df["Side"] == "TR").sum())
    return QualityGateResult(
        demo_id=demo_id,
        demo_sha256=demo_sha,
        quality_status=status,
        reasons=all_reasons,
        round_count=round_count,
        row_count=int(len(df)),
        tr_row_count=tr_count,
        finite_positions_ratio=round(finite_ratio, 6),
        c4_lifecycle_valid_ratio=round(c4_ratio, 6),
        c4_lifecycle_valid=c4_valid,
        monotonic_ticks=monotonic_ok,
        unique_players=unique_players,
        recorded_at_utc=utc_now_iso(),
    )


def record_quality_result(corpus_root: Path, res: QualityGateResult) -> None:
    """Grava resultado no manifesto append-only demo_quality_report.jsonl."""
    append_jsonl_fsync(corpus_root / "manifests" / "demo_quality_report.jsonl", res.to_dict())


def summarize_rejected_demos(corpus_root: Path) -> dict[str, Any]:
    """Sumariza o ultimo estado de cada demo em demo_quality_report.jsonl em rejected_demo_summary.json."""
    report_p = corpus_root / "manifests" / "demo_quality_report.jsonl"
    latest_by_sha: dict[str, dict[str, Any]] = {}
    if report_p.exists():
        import json

        for line in report_p.read_text(encoding="utf-8").splitlines():
            if not line.strip():
                continue
            row = json.loads(line)
            key = str(row.get("demo_sha256") or row.get("demo_id"))
            latest_by_sha[key] = row

    counts = {"ACCEPTED": 0, "QUARANTINED": 0, "REJECTED": 0}
    by_reason: dict[str, int] = {}
    for row in latest_by_sha.values():
        st = row.get("quality_status", "REJECTED")
        counts[st] = counts.get(st, 0) + 1
        if st != "ACCEPTED":
            for r in row.get("reasons", []):
                by_reason[r] = by_reason.get(r, 0) + 1
    summary = {
        "marco": MACROFASE,
        "generated_at_utc": utc_now_iso(),
        "counts": counts,
        "reasons_breakdown": by_reason,
    }
    write_json_atomic(corpus_root / "reports" / "rejected_demo_summary.json", summary)
    return summary
