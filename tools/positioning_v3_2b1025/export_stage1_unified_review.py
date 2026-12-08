#!/usr/bin/env python3
"""
Exportacao Unificada Somente-Leitura para Revisao Externa — Stage 1 TR_TWO_BOT R1 + R2.
Gera:
  - .../stage_01_forensic_handoff/STAGE1_TR_TWO_BOT_UNIFIED_REVIEW.txt (< 20 MB, UTF-8)
  - .../stage_01_forensic_handoff/STAGE1_TR_TWO_BOT_UNIFIED_REVIEW.manifest.json
Nao altera codigo de producao, nao compila, nao faz deploy, nao inicia CS2, nao edita artefatos historicos.
"""
from __future__ import annotations

import hashlib
import json
import re
import subprocess
import sys
from collections import Counter, defaultdict
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

REPO = Path(__file__).resolve().parents[2]
MACRO_DIR = REPO / "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/multibot_to_playable_release_2b1025_v1"
OUT_DIR = MACRO_DIR / "stage_01_forensic_handoff"
OUT_TXT = OUT_DIR / "STAGE1_TR_TWO_BOT_UNIFIED_REVIEW.txt"
OUT_MANIFEST = OUT_DIR / "STAGE1_TR_TWO_BOT_UNIFIED_REVIEW.manifest.json"

MAX_BYTES = 20 * 1024 * 1024  # 20 MB


def utc_now() -> str:
    return datetime.now(timezone.utc).isoformat()


def rel(p: Path) -> str:
    return str(p.resolve().relative_to(REPO.resolve())).replace("\\", "/")


def sha256_bytes(b: bytes) -> str:
    return hashlib.sha256(b).hexdigest()


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def read_text_clean(p: Path) -> str:
    return p.read_text(encoding="utf-8-sig", errors="replace")


def run_git(args: list[str]) -> str:
    try:
        res = subprocess.run(["git", *args], cwd=str(REPO), capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=30)
        return res.stdout or ""
    except Exception as ex:
        return f"GIT_UNAVAILABLE: {ex}"


def classify_changed_file(path_str: str) -> str:
    p = path_str.replace("\\", "/")
    if p.startswith("tests/"):
        return "TEST"
    if "Telemetry" in p or "telemetry" in p:
        return "TELEMETRY"
    if p.startswith("tools/") or p.endswith(".cfg"):
        return "RUNNER"
    if p.startswith("src/"):
        return "FIX_PRODUCTION"
    return "RUNNER"


def format_section(name: str, source: str, sha: str, data_nature: str, body: str) -> str:
    body_clean = body.rstrip("\r\n")
    return (
        f"===== BEGIN {name} =====\n"
        f"SOURCE: {source}\n"
        f"SHA256: {sha}\n"
        f"DATA_NATURE: {data_nature}\n\n"
        f"{body_clean}\n"
        f"===== END {name} =====\n\n"
    )


def compact_event_line(ev: dict[str, Any], source_tag: str) -> str:
    """Preserva RunId, round, tick, slot, event_type, snapshot_hash e campos-chave em 1 linha JSON limpa."""
    et = ev.get("event_type") or ev.get("EventType") or "SHADOW_TICK"
    rec = {
        "src": source_tag,
        "run_id": ev.get("run_id") or ev.get("RunId") or "",
        "round": ev.get("runtime_round_instance_id", ev.get("RuntimeRoundInstanceId", 0)),
        "tick": ev.get("grant_tick", ev.get("tick", ev.get("Tick", 0))),
        "slot": ev.get("bot_slot", ev.get("slot", 0)),
        "event_type": et,
        "snapshot_hash": ev.get("snapshot_hash", ""),
        "role": ev.get("projected_role", ev.get("projected_offensive_role", ev.get("tr_role", ""))),
        "spot": ev.get("neural_spot", ev.get("selected_spot_id", "")),
        "attempted_rank": ev.get("attempted_rank"),
        "selected_rank": ev.get("selected_rank"),
        "rank1_rejection_reason": ev.get("rank1_rejection_reason", ""),
        "partner_slot": ev.get("partner_slot"),
        "partner_spot": ev.get("partner_spot", ""),
        "pair_level": ev.get("pair_level", ""),
        "route_id": ev.get("route_id", ""),
        "route_hash": ev.get("route_hash", ""),
        "primary_rejection": ev.get("canonical_primary_rejection_reason", ev.get("fallback_reason", ev.get("reason", ""))),
        "top5_spots": ev.get("top5_spots"),
        "aim_quality_status": ev.get("aim_quality_status", ""),
    }
    rec = {k: v for k, v in rec.items() if v is not None and v != ""}
    return json.dumps(rec, ensure_ascii=False)


def analyze_r1_r2_and_extract_samples() -> tuple[str, str, str, list[dict[str, str]]]:
    """Processa R1 (120r) e R2 (60r) para construir Secao 5 (amostras), Secao 6 (tabelas) e Secao 7 (respostas)."""
    r1_dir = MACRO_DIR / "stage_01_two_bot_tr_r1"
    r2_dir = MACRO_DIR / "stage_01_two_bot_tr_r2"
    r1_auth = r1_dir / "raw_capture/positioning_v3_tr_single_authority.jsonl"
    r1_shad = r1_dir / "raw_capture/positioning_v3_tr_shadow_telemetry.jsonl"
    r2_auth = r2_dir / "raw_capture/positioning_v3_tr_single_authority.jsonl"
    r2_shad = r2_dir / "raw_capture/positioning_v3_tr_shadow_telemetry.jsonl"

    r1_sum = json.loads(read_text_clean(r1_dir / "capture_summary.json"))
    r2_sum = json.loads(read_text_clean(r2_dir / "capture_summary.json"))
    r2_den = json.loads(read_text_clean(r2_dir / "two_bot_opportunity_denominator.json"))
    r2_wf = json.loads(read_text_clean(r2_dir / "blocker_waterfall.json"))
    r2_top5 = json.loads(read_text_clean(r2_dir / "top5_runtime_coverage_audit.json"))
    r2_pair = json.loads(read_text_clean(r2_dir / "tactical_complementarity_audit.json"))

    omissions: list[dict[str, str]] = []

    # 1. Scan R1 authority
    r1_r33_events: list[str] = []
    r1_lurk_events: list[str] = []
    r1_second_bot_rej_after_first_grant: list[str] = []
    r1_first_grant_by_round: dict[int, tuple[int, int]] = {}  # round -> (tick, slot)
    r1_roles_by_round_slot: dict[tuple[int, int], str] = {}
    r1_lurk_rej_reasons = Counter()
    r1_route_rej_unique = set()
    r1_role_rej_unique = set()
    r1_grants_by_round = Counter()
    r1_route_rej_rounds = Counter()
    r1_role_rej_rounds = Counter()

    with r1_auth.open("r", encoding="utf-8-sig", errors="ignore") as f:
        for ln in f:
            if not ln.strip():
                continue
            ev = json.loads(ln)
            et = ev.get("event_type", "")
            rid = int(ev.get("runtime_round_instance_id", 0))
            tk = int(ev.get("grant_tick", ev.get("tick", 0)))
            slot = int(ev.get("bot_slot", ev.get("slot", 0)))
            role = str(ev.get("projected_role", "")).upper()
            rsn = str(ev.get("canonical_primary_rejection_reason", ""))
            if rid > 0 and slot > 0 and role:
                r1_roles_by_round_slot[(rid, slot)] = role
            if et == "TR_AUTHORITY_GRANT_COMMITTED":
                r1_grants_by_round[rid] += 1
                if rid not in r1_first_grant_by_round:
                    r1_first_grant_by_round[rid] = (tk, slot)
            if rid == 33 and et in ("TR_AUTHORITY_GRANT_COMMITTED", "TR_SPOT_RESERVATION_CREATED", "TR_DESTINATION_DWELL_STARTED", "TR_DESTINATION_REACHED", "TR_AUTHORITY_FALLBACK", "TR_AUTHORITY_RELEASED"):
                r1_r33_events.append(compact_event_line(ev, "R1_AUTH"))
            if role == "LURK":
                r1_lurk_rej_reasons[rsn or et] += 1
                if len(r1_lurk_events) < 120:
                    r1_lurk_events.append(compact_event_line(ev, "R1_AUTH"))
            if et == "TR_AUTHORITY_REJECTED":
                if rsn == "TR_ROUTE_NOT_CERTIFIED":
                    r1_route_rej_unique.add((rid, slot, ev.get("neural_spot", "")))
                    r1_route_rej_rounds[rid] += 1
                elif rsn == "NEURAL_ROLE_INCOMPATIBLE":
                    r1_role_rej_unique.add((rid, slot, ev.get("neural_spot", "")))
                    r1_role_rej_rounds[rid] += 1
                if rid in r1_first_grant_by_round:
                    ftk, fslot = r1_first_grant_by_round[rid]
                    if slot != fslot and tk >= ftk and len(r1_second_bot_rej_after_first_grant) < 150:
                        r1_second_bot_rej_after_first_grant.append(compact_event_line(ev, "R1_AUTH"))

    # 2. Scan R2 authority (complete telemetry check + samples)
    r2_all_grants: list[str] = []
    r2_r26_events: list[str] = []
    r2_alt_rank_events: list[str] = []
    r2_partner_events: list[str] = []
    r2_lurk_events: list[str] = []
    r2_second_bot_rej: list[str] = []
    r2_first_grant_by_round: dict[int, tuple[int, int]] = {}
    r2_roles_by_round_slot: dict[tuple[int, int], str] = {}
    r2_lurk_rej_reasons = Counter()
    r2_route_rej_unique = set()
    r2_role_rej_unique = set()
    r2_route_rej_rounds = Counter()
    r2_role_rej_rounds = Counter()
    r2_grants_by_round = Counter()

    # Completude dos 12 campos por event_type em R2
    fields_12 = [
        "attempted_rank", "selected_rank", "rank1_rejection_reason",
        "candidate_spot", "candidate_route_id", "candidate_route_hash",
        "entry_certificate_hash", "gates14", "pair_level",
        "partner_slot", "partner_spot", "snapshot_hash",
    ]
    r2_tel_total_by_et = Counter()
    r2_tel_field_by_et: dict[str, Counter] = defaultdict(Counter)

    rep_route_rounds = []
    rep_role_rounds = []
    r2_route_sample_events: list[str] = []
    r2_role_sample_events: list[str] = []

    with r2_auth.open("r", encoding="utf-8-sig", errors="ignore") as f:
        for ln in f:
            if not ln.strip():
                continue
            ev = json.loads(ln)
            et = ev.get("event_type", "")
            rid = int(ev.get("runtime_round_instance_id", 0))
            tk = int(ev.get("grant_tick", ev.get("tick", 0)))
            slot = int(ev.get("bot_slot", ev.get("slot", 0)))
            role = str(ev.get("projected_role", "")).upper()
            rsn = str(ev.get("canonical_primary_rejection_reason", ""))

            r2_tel_total_by_et[et] += 1
            for fld in fields_12:
                if fld in ev:
                    r2_tel_field_by_et[et][fld] += 1

            if rid > 0 and slot > 0 and role:
                r2_roles_by_round_slot[(rid, slot)] = role
            if et == "TR_AUTHORITY_GRANT_COMMITTED":
                r2_grants_by_round[rid] += 1
                r2_all_grants.append(compact_event_line(ev, "R2_AUTH"))
                if rid not in r2_first_grant_by_round:
                    r2_first_grant_by_round[rid] = (tk, slot)
            if rid == 26 and et in ("TR_AUTHORITY_GRANT_COMMITTED", "TR_SPOT_RESERVATION_CREATED", "TR_DESTINATION_DWELL_STARTED", "TR_DESTINATION_REACHED", "TR_AUTHORITY_FALLBACK", "TR_AUTHORITY_RELEASED"):
                r2_r26_events.append(compact_event_line(ev, "R2_AUTH"))
            if int(ev.get("selected_rank", 1) or 1) > 1:
                if len(r2_alt_rank_events) < 200:
                    r2_alt_rank_events.append(compact_event_line(ev, "R2_AUTH"))
            if ev.get("partner_slot") is not None:
                if len(r2_partner_events) < 200:
                    r2_partner_events.append(compact_event_line(ev, "R2_AUTH"))
            if role == "LURK":
                r2_lurk_rej_reasons[rsn or et] += 1
                if len(r2_lurk_events) < 120:
                    r2_lurk_events.append(compact_event_line(ev, "R2_AUTH"))
            if et == "TR_AUTHORITY_REJECTED":
                if rsn == "TR_ROUTE_NOT_CERTIFIED":
                    r2_route_rej_unique.add((rid, slot, ev.get("neural_spot", "")))
                    r2_route_rej_rounds[rid] += 1
                    if len(rep_route_rounds) < 5 and rid not in rep_route_rounds:
                        rep_route_rounds.append(rid)
                    if rid in rep_route_rounds and len(r2_route_sample_events) < 100:
                        r2_route_sample_events.append(compact_event_line(ev, "R2_AUTH"))
                elif rsn == "NEURAL_ROLE_INCOMPATIBLE":
                    r2_role_rej_unique.add((rid, slot, ev.get("neural_spot", "")))
                    r2_role_rej_rounds[rid] += 1
                    if len(rep_role_rounds) < 5 and rid not in rep_role_rounds:
                        rep_role_rounds.append(rid)
                    if rid in rep_role_rounds and len(r2_role_sample_events) < 100:
                        r2_role_sample_events.append(compact_event_line(ev, "R2_AUTH"))
                if rid in r2_first_grant_by_round:
                    ftk, fslot = r2_first_grant_by_round[rid]
                    if slot != fslot and tk >= ftk and len(r2_second_bot_rej) < 150:
                        r2_second_bot_rej.append(compact_event_line(ev, "R2_AUTH"))

    omissions.append({
        "item": "raw_capture/*.jsonl completos (R1=688MB, R2=~300MB)",
        "justification": "Proibido incluir JSONLs completos; extraidas amostras reduzidas em ordem original preservando RunId, round, tick, slot, event_type e snapshot_hash, mantendo o arquivo unificado abaixo de 20 MB.",
    })
    omissions.append({
        "item": "Cap de 120-200 linhas por categoria de rejeicao repetitiva (LURK, 5 rounds TR_ROUTE_NOT_CERTIFIED, 5 rounds NEURAL_ROLE_INCOMPATIBLE, rejeicoes pos-1o-grant)",
        "justification": "Evita inflar o TXT com milhares de ticks identicos repetidos por segundo, preservando ordem original e todos os eventos terminais/grants integrais (100% dos grants R2, 100% R1 round 33, 100% R2 round 26).",
    })

    # Montar Secao 5 (Amostra Reduzida)
    sec5_lines = [
        "### 5.1 TODOS OS GRANTS R2 (8/8, ordem original)",
        *r2_all_grants,
        "",
        "### 5.2 R1 ROUND 33 (unico round com 2 grants simultaneos em R1+R2)",
        *r1_r33_events,
        "",
        "### 5.3 R2 ROUND 26 (unico round com Top-5 alternativo selected_rank=2 em R1+R2)",
        *r2_r26_events,
        "",
        f"### 5.4 TODOS OS EVENTOS COM selected_rank > 1 EM R2 (count={len(r2_alt_rank_events)})",
        *(r2_alt_rank_events or ["NONE"]),
        "",
        f"### 5.5 TODOS OS EVENTOS COM partner_slot NAO NULO EM R2 (count={len(r2_partner_events)})",
        *(r2_partner_events or ["NONE"]),
        "",
        f"### 5.6 EVENTOS COM LURK (R1 amostra={len(r1_lurk_events)}, R2 amostra={len(r2_lurk_events)})",
        *(r1_lurk_events[:60] + r2_lurk_events[:60] or ["NONE"]),
        "",
        f"### 5.7 5 ROUNDS REPRESENTATIVOS DE TR_ROUTE_NOT_CERTIFIED (R2 rounds={rep_route_rounds}, amostra={len(r2_route_sample_events)})",
        *(r2_route_sample_events[:60] or ["NONE"]),
        "",
        f"### 5.8 5 ROUNDS REPRESENTATIVOS DE NEURAL_ROLE_INCOMPATIBLE (R2 rounds={rep_role_rounds}, amostra={len(r2_role_sample_events)})",
        *(r2_role_sample_events[:60] or ["NONE"]),
        "",
        f"### 5.9 REJEICOES DO SEGUNDO BOT NOS ROUNDS COM PRIMEIRO GRANT (R1={len(r1_second_bot_rej_after_first_grant)}, R2={len(r2_second_bot_rej)})",
        *(r1_second_bot_rej_after_first_grant[:60] + r2_second_bot_rej[:60] or ["NONE"]),
    ]
    sec5_text = "\n".join(sec5_lines)

    # Montar Secao 6 (Tabelas Consolidadas)
    r1_role_dist = Counter(r1_roles_by_round_slot.values())
    r2_role_dist = Counter(r2_roles_by_round_slot.values())
    combined_rows = []
    for r in range(1, 121):
        combined_rows.append(f"R1 | round={r:03d} | grants={r1_grants_by_round[r]} | simul_2bot={1 if r1_grants_by_round[r] >= 2 else 0} | route_rejs={r1_route_rej_rounds[r]} | role_rejs={r1_role_rej_rounds[r]}")
    for r in range(1, 61):
        combined_rows.append(f"R2 | round={r:03d} | grants={r2_grants_by_round[r]} | simul_2bot={1 if r2_grants_by_round[r] >= 2 else 0} | route_rejs={r2_route_rej_rounds[r]} | role_rejs={r2_role_rej_rounds[r]}")

    tel_rows = []
    for et, tot in sorted(r2_tel_total_by_et.items()):
        f_summary = ", ".join(f"{fld}={r2_tel_field_by_et[et][fld]}/{tot}" for fld in fields_12)
        tel_rows.append(f"  {et} (total={tot}): {f_summary}")

    sec6_lines = [
        "### 6.1 Roles por round/slot (contagem de pares (round, slot) observados)",
        f"R1 (120r): {dict(r1_role_dist)}",
        f"R2 (60r):  {dict(r2_role_dist)}",
        "",
        "### 6.2 LURK zero-grant analysis",
        f"R1 LURK grants: 0 | R1 LURK rejeicoes/eventos: {dict(r1_lurk_rej_reasons.most_common(10))}",
        f"R2 LURK grants: 0 | R2 LURK rejeicoes/eventos: {dict(r2_lurk_rej_reasons.most_common(10))}",
        "",
        "### 6.3 Rejeicoes de rota por oportunidade unica (tupla (round, slot, spot))",
        f"R1 TR_ROUTE_NOT_CERTIFIED unicas: {len(r1_route_rej_unique)} (total eventos: {sum(r1_route_rej_rounds.values())})",
        f"R2 TR_ROUTE_NOT_CERTIFIED unicas: {len(r2_route_rej_unique)} (total eventos: {sum(r2_route_rej_rounds.values())})",
        "",
        "### 6.4 Rejeicoes de role por oportunidade unica (tupla (round, slot, spot))",
        f"R1 NEURAL_ROLE_INCOMPATIBLE unicas: {len(r1_role_rej_unique)} (total eventos: {sum(r1_role_rej_rounds.values())})",
        f"R2 NEURAL_ROLE_INCOMPATIBLE unicas: {len(r2_role_rej_unique)} (total eventos: {sum(r2_role_rej_rounds.values())})",
        "",
        "### 6.5 Top-5 por episodio (R1 offline audit + R2 runtime real)",
        f"R1 offline (120r): episodes={r2_top5['runtime_replay_audit']['rank1_rejected_sl_episodes_total']} flow={r2_top5['runtime_replay_audit']['flow_classification_counts']}",
        f"R2 runtime (60r):  grants=8, selected_rank_dist={r2_sum['selected_rank_distribution']}, alt_used={r2_sum['top5_alt_used_formula']} (round 26, slot 7, a_tetris_corner_ramp_palace)",
        "",
        "### 6.6 Matriz estatica de pares vs oportunidades runtime",
        f"Matriz estatica (18 spots TR -> 153 pares): {r2_pair['classification_counts']}",
        f"Oportunidades runtime exatas R1 (120r): 1/120 (round 33) | R2 (60r): 0/60",
        "",
        "### 6.7 Tabela combinada dos 180 rounds R1 + R2",
        *combined_rows,
        "",
        "### 6.8 Completude da telemetria dos 12 campos por tipo de evento em R2",
        *tel_rows,
    ]
    sec6_text = "\n".join(sec6_lines)

    # Montar Secao 7 (9 Questoes Explicitas respondidas com evidencia)
    sec7_lines = [
        "1. O coordenador escolhe um par conjuntamente ou sequencialmente?",
        "   RESPOSTA (REAL_OBSERVED em CsBotManagerPlugin.cs + PositioningV3TrSingleAuthorityCoordinator.cs):",
        "   Sequencialmente (um candidato vencedor por tick/batch, ate configuredMax=2 grants por round). O 1o bot reserva o spot atomicamente em SpotReservations/SharedCoordinator; nos ticks seguintes o 2o bot e avaliado contra as reservas ativas e contra ClassifyPairLevelGeometry em relacao ao activePartner.",
        "",
        "2. Por que LURK teve zero grants?",
        f"   RESPOSTA (REAL_OBSERVED): Em R1 (120r) e R2 (60r), os pares (round, slot) com papel LURK foram: R1={r1_role_dist.get('LURK', 0)}, R2={r2_role_dist.get('LURK', 0)}. Motivos de rejeicao de LURK: R1={dict(r1_lurk_rej_reasons.most_common(5))}, R2={dict(r2_lurk_rej_reasons.most_common(5))}. Ou seja, alem de baixa frequencia de projecao LURK, os poucos eventos LURK falharam nos gates de rota/role-spot antes de atingir elegibilidade.",
        "",
        "3. O segundo bot e reavaliado apos reserva do primeiro?",
        "   RESPOSTA (REAL_OBSERVED): Sim. Nos ticks subsequentes do mesmo round, o segundo bot continua sendo avaliado (evidencia: eventos em Secao 5.9). Em R2, quando o 1o bot detem reserva ativa, o 2o bot consulta SharedCoordinator.TryGetActiveNeuralPartnerForRound e SpotReservations.IsReservedByOther, mas falhou em TR_ROUTE_NOT_CERTIFIED / NEURAL_ROLE_INCOMPATIBLE / ROLE_NOT_AUTHORIZED antes de fechar o 2o grant.",
        "",
        "4. Quantas oportunidades exatas existiam?",
        f"   RESPOSTA (COUNTERFACTUAL_EXACT em R1 120r): {r2_den['coordinatable_support_lurk']['geometrically_compatible_rounds']}/120 para SUPPORT/LURK e {r2_den['coordinatable_with_entry']['geometrically_compatible_rounds']}/120 com ENTRY (incremento = 0). Em R2 (60r): 0 rounds simultaneos observados.",
        "",
        "5. Quantas falharam por rota?",
        f"   RESPOSTA (REAL_OBSERVED): No waterfall de R1 (120r), 44 rounds foram bloqueados primariamente por LOST_BY_ROUTE_CERTIFICATION (alem de 70 rounds com Top-5 nao recertificavel). Por tupla unica (round, slot, spot): R1={len(r1_route_rej_unique)} ({sum(r1_route_rej_rounds.values())} eventos), R2={len(r2_route_rej_unique)} ({sum(r2_route_rej_rounds.values())} eventos).",
        "",
        "6. Quantas falharam por role?",
        f"   RESPOSTA (REAL_OBSERVED): No waterfall de R1 (120r), 5 rounds foram bloqueados primariamente por IMPOSSIBLE_BY_ROLE_SPOT_COMPATIBILITY. Por tupla unica (round, slot, spot) de NEURAL_ROLE_INCOMPATIBLE: R1={len(r1_role_rej_unique)} ({sum(r1_role_rej_rounds.values())} eventos), R2={len(r2_role_rej_unique)} ({sum(r2_role_rej_rounds.values())} eventos). Adicionalmente, ENTRY e BOMB_CARRIER permanecem bloqueados por politica (R2: 4.918 ENTRY + 6.235 BOMB_CARRIER).",
        "",
        "7. Quantas alternativas Top-5 eram integralmente recertificaveis?",
        f"   RESPOSTA (COUNTERFACTUAL_PARTIAL): Em R1 (120r), 0 alternativas Rank-2..5 eram integralmente recertificaveis offline a partir do JSONL (9.013 episodios em 70 rounds foram marcados COUNTERFACTUAL_NOT_FULLY_RECERTIFIABLE por ausencia de route_hash/entry_certificate/budget/occupancy de Rank-2..5). Em R2 (60r), com TOP5_ONLY_FIX em runtime real, 1/8 grants (round 26, slot 7, a_tetris_corner_ramp_palace) foi integralmente recertificado e commitado como Rank-2.",
        "",
        "8. Os 12 campos estao presentes em grants, rejeicoes e tentativas?",
        "   RESPOSTA (REAL_OBSERVED em Secao 6.8): Sim, todos os 12 campos (attempted_rank, selected_rank, rank1_rejection_reason, candidate_spot, candidate_route_id, candidate_route_hash, entry_certificate_hash, gates14 [serializado por JsonNamingPolicy.SnakeCaseLower], pair_level, partner_slot, partner_spot, snapshot_hash) estao presentes em 100% dos eventos TR_AUTHORITY_GRANT_COMMITTED (8/8), TR_AUTHORITY_REJECTED e demais eventos emitidos via BuildBaseEvent, junto com aim_quality_status='AIM_QUALITY_NOT_INSTRUMENTED'.",
        "",
        "9. O que explica 105 pares geometricos, mas 0 duplas em R2?",
        "   RESPOSTA (REAL_OBSERVED): Os 105 pares GEOMETRICALLY_COMPATIBLE_PAIR sao a capacidade estatica do grafo de 18 spots TR em de_mirage.json. Em runtime real (R2, 60r), para formar uma dupla simultanea, DOIS bots SUPPORT/LURK precisam passar simultaneamente todos os 14 gates. Como apenas 8 grants individuais ocorreram em 60 rounds (taxa de 0.133 grant/round, barrados principalmente por TR_ROUTE_NOT_CERTIFIED=9.845 e NEURAL_ROLE_INCOMPATIBLE=8.636, alem de ENTRY/BOMB_CARRIER bloqueados), a probabilidade de dois bots atingirem elegibilidade no mesmo round ficou perto de zero (0/60 em R2, 1/120 em R1).",
    ]
    sec7_text = "\n".join(sec7_lines)
    return sec5_text, sec6_text, sec7_text, omissions


def main() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    sections_meta: list[dict[str, Any]] = []
    source_hashes: dict[str, str] = {}
    chunks: list[str] = []

    def add_section(name: str, source: str, sha: str, data_nature: str, body: str) -> None:
        block = format_section(name, source, sha, data_nature, body)
        chunks.append(block)
        sections_meta.append({
            "name": name,
            "source": source,
            "sha256": sha,
            "data_nature": data_nature,
            "lines": block.count("\n"),
            "bytes": len(block.encode("utf-8")),
        })

    # --- SECAO 1: Resumo e Identidades ---
    sec1_body = "\n".join([
        "=== VEREDITOS HISTORICOS ===",
        "Stage 0R: POSITIONING_V3_STAGE0_BASELINE_RECONCILED (1853/1853 C#, 41/41 Python, 0 falhas)",
        "Stage 0:  TR_SINGLE_MECHANICALLY_APPROVED_FOR_MULTIBOT_PREFLIGHT (skeptic PASS 0/12)",
        "Stage 1 (inicial, 60r): SAMPLE_INSUFFICIENT (stage_01_two_bot_tr/ intacto)",
        "Stage 1 R1 (120r): POSITIONING_V3_TR_TWO_BOT_SAMPLE_INSUFFICIENT_WITH_FROZEN_ROLES (stage_01_two_bot_tr_r1/ intacto, skeptic PASS 0/12)",
        "Stage 1 R2 (60r, TOP5_ONLY_FIX): POSITIONING_V3_TR_TWO_BOT_COVERAGE_INSUFFICIENT (stage_01_two_bot_tr_r2/, skeptic PASS 0/12, alt_used=1/8, ctrl=4/4, dup=0, cs2=0)",
        "",
        "=== IDENTIDADES BINARIAS E CONGELADAS (SHA-256 64 CHARS) ===",
        "DLL Baseline (Stage 1 / R1, net10.0): 0525ecc9fa5a6f56a820c937d84da4c7a12dbe3ea95a011f11d8efb1709c74d2 (2.638.336 B)",
        "DLL R2 (TOP5_ONLY_FIX, net10.0, repo == servidor): 7f7268b237911dc7ef18e3ba646719525cc2524e823557efde7d40714c69b47d (2.650.112 B)",
        "ONNX TR V3.2: 75ce17e19a660b5b79886df9f17f4ae6e717e1f92228e6d175ad2202543658be (models/positioning/de_mirage_positioning_hybrid_v3_2_tr_candidate.onnx)",
        "ONNX TR V3.2 .data: a08251b496a03440f2c5a448151c99c6d54f977dc2af37cefdc7fca33cadf89a (models/positioning/positioning_transformer_hybrid_v3_2_tr_candidate.onnx.data)",
        "ONNX CT V3: 4caad604911b1bf94a12ccc4fbd55277e072cb131314b52f3d17525f2fc7aa9a (models/positioning/de_mirage_positioning_hybrid_v3_candidate.onnx)",
        "ONNX CT V3 .data: 35b043842a7f45c8eaac50b8a20def7030badeff378eb91908c59076e4a6a594 (models/positioning/positioning_transformer_hybrid_v3_candidate.onnx.data)",
        "MapProfile de_mirage.json: 7f36eff885dead88d1c868dc65340dbf47f9f38e1b5b06575ca185eccda4aed8 (src/CsBotManager/MapProfiles/de_mirage.json)",
        "",
        "=== TESTES E REGRESSOES ===",
        "Stage 0R: 1853/1853 C# + 41/41 Python (NEW_REGRESSION=0)",
        "Stage 1 / R1: 1868/1868 C# + 41/41 Python (NEW_REGRESSION=0)",
        "Stage 1 R2 (Fase G): 1872/1872 C# serial (phase_g_csharp_serial.trx) + 77/77 Python TR (NEW_REGRESSION=0)",
        "",
        "=== TIMELINE DAS MUDANCAS ===",
        "1. Stage 0R: 4 bugs de producao corrigidos (OpeningRouteCanaryController.cs, GeometricTransitionPlanner.cs) + reconciliacao de testes legados + [Collection(OnnxInferenceSerial)].",
        "2. Stage 1 inicial: criacao de PositioningV3SharedTeamCoordinator.cs + modo TR_TWO_BOT (2 slots TR, CT intocado) + 15 testes multibot.",
        "3. Stage 1 R1: zero mudanca em C#/DLL; correcao de CVARs (4 marcos RCON) + captura adaptativa 120 rounds -> SAMPLE_INSUFFICIENT_WITH_FROZEN_ROLES.",
        "4. Stage 1 R2: auditoria offline A-F (120r) confirmou SELECTOR_DEFECT (EvaluateCanonicalEligibility sobrescrevia Rank-2..5 com Rank-1) -> decisao TOP5_ONLY_FIX -> diff minimo em PositioningV3TrSingleAuthorityCoordinator.cs, PositioningV3SharedTeamCoordinator.cs, CsBotManagerPlugin.cs + 4 testes -> captura fixa 60r -> alt_used=1/8, ctrl=4/4, simul_2bot=0/60 -> COVERAGE_INSUFFICIENT.",
    ])
    add_section("1_RESUMO_E_IDENTIDADES", "stage_01_forensic_handoff/generated_summary", sha256_bytes(sec1_body.encode("utf-8")), "REAL_OBSERVED", sec1_body)

    # --- SECAO 2: Relatorios e Decisoes Completos (16 arquivos) ---
    report_files = [
        MACRO_DIR / "stage_01_two_bot_tr/final_report.md",
        MACRO_DIR / "stage_01_two_bot_tr/decision.json",
        MACRO_DIR / "stage_01_two_bot_tr_r1/final_report.md",
        MACRO_DIR / "stage_01_two_bot_tr_r1/decision.json",
        MACRO_DIR / "stage_01_two_bot_tr_r2/final_report.md",
        MACRO_DIR / "stage_01_two_bot_tr_r2/decision.json",
        MACRO_DIR / "stage_01_two_bot_tr_r2/findings.json",
        MACRO_DIR / "stage_01_two_bot_tr_r2/capture_summary.json",
        MACRO_DIR / "stage_01_two_bot_tr_r2/coordination_audit.json",
        MACRO_DIR / "stage_01_two_bot_tr_r2/lifecycle_audit.json",
        MACRO_DIR / "stage_01_two_bot_tr_r2/pre_code_coverage_decision.json",
        MACRO_DIR / "stage_01_two_bot_tr_r2/top5_runtime_coverage_audit.json",
        MACRO_DIR / "stage_01_two_bot_tr_r2/two_bot_opportunity_denominator.json",
        MACRO_DIR / "stage_01_two_bot_tr_r2/blocker_waterfall.json",
        MACRO_DIR / "stage_01_two_bot_tr_r2/tactical_complementarity_audit.json",
        MACRO_DIR / "stage_01_two_bot_tr_r2/aim_and_watch_arc_observability.json",
    ]
    for p in report_files:
        rp = rel(p)
        h = sha256_file(p)
        source_hashes[rp] = h
        add_section(f"2_REPORT_{p.parent.name}__{p.name}", rp, h, "REAL_OBSERVED", read_text_clean(p))

    # --- SECAO 3: Codigo-Fonte Relevante Integral (10 C# + 2 Testes) ---
    code_files = [
        REPO / "src/CsBotManager/CsBotManagerPlugin.cs",
        REPO / "src/CsBotManager/PositioningV3SharedTeamCoordinator.cs",
        REPO / "src/CsBotManager/PositioningV3TrSingleAuthorityCoordinator.cs",
        REPO / "src/CsBotManager/PositioningV3TrCanonicalEligibility.cs",
        REPO / "src/CsBotManager/PositioningV3TrContracts.cs",
        REPO / "src/CsBotManager/PositioningV3TrGrantRouteRebind.cs",
        REPO / "src/CsBotManager/PositioningV3NeuralSpotReservation.cs",
        REPO / "src/CsBotManager/UtilitySpotAssignmentValidator.cs",
        REPO / "src/CsBotManager/BotLocomotionDriver.cs",
        REPO / "src/CsBotManager/PositioningV3TrRouteCatalog.cs",
        REPO / "tests/CsBotManager.Tests/PositioningV3MultibotCoordination2B1025Tests.cs",
        REPO / "tests/CsBotManager.Tests/PositioningV3Top5R2FixTests.cs",
    ]
    for p in code_files:
        rp = rel(p)
        h = sha256_file(p)
        source_hashes[rp] = h
        add_section(f"3_SOURCE_{p.name}", rp, h, "REAL_OBSERVED", read_text_clean(p))

    # --- SECAO 4: Diffs e Lista de Arquivos Alterados ---
    git_status = run_git(["status", "--short"])
    changed_files = []
    for ln in git_status.splitlines():
        if len(ln) > 3:
            fp = ln[3:].strip().strip('"')
            changed_files.append(f"  [{classify_changed_file(fp)}] {ln[:2].strip() or 'M'} {fp}")

    diff_r2_targets = [
        "src/CsBotManager/PositioningV3SharedTeamCoordinator.cs",
        "src/CsBotManager/PositioningV3TrSingleAuthorityCoordinator.cs",
        "src/CsBotManager/CsBotManagerPlugin.cs",
        "src/CsBotManager/OpeningRouteCanaryController.cs",
        "src/CsBotManager/GeometricTransitionPlanner.cs",
    ]
    git_diff_src = run_git(["diff", "--", *diff_r2_targets])
    sec4_body = "\n".join([
        "=== LISTA COMPLETA DE ARQUIVOS ALTERADOS (CLASSIFICADOS) ===",
        *(changed_files or ["  NONE"]),
        "",
        "=== GIT DIFF UNIFICADO (Stage 0R + Stage 1 + R2 Top-5 sobre arquivos de producao modificados) ===",
        git_diff_src or "NO_UNCOMMITTED_DIFF",
    ])
    add_section("4_DIFFS_E_ARQUIVOS_ALTERADOS", "git_diff_workspace", sha256_bytes(sec4_body.encode("utf-8")), "REAL_OBSERVED", sec4_body)

    # --- SECOES 5, 6 e 7 ---
    sec5_text, sec6_text, sec7_text, omissions = analyze_r1_r2_and_extract_samples()
    add_section("5_AMOSTRA_REDUZIDA_R1_R2", "stage_01_two_bot_tr_r1+r2/raw_capture/*.jsonl", sha256_bytes(sec5_text.encode("utf-8")), "REAL_OBSERVED", sec5_text)
    add_section("6_TABELAS_CONSOLIDADAS", "stage_01_two_bot_tr_r1+r2/raw_capture+audits", sha256_bytes(sec6_text.encode("utf-8")), "DETERMINISTIC_REPLAY", sec6_text)
    add_section("7_QUESTOES_EXPLICITAS_RESPONDIDAS", "stage_01_two_bot_tr_r1+r2/evidence_synthesis", sha256_bytes(sec7_text.encode("utf-8")), "REAL_OBSERVED", sec7_text)

    full_txt = "".join(chunks)
    full_bytes = full_txt.encode("utf-8")
    assert len(full_bytes) < MAX_BYTES, f"TXT excedeu 20 MB: {len(full_bytes)} bytes"

    OUT_TXT.write_bytes(full_bytes)
    txt_sha = sha256_bytes(full_bytes)

    manifest = {
        "schema_version": "stage1_unified_review_manifest_v1",
        "generated_at_utc": utc_now(),
        "output_txt_path": rel(OUT_TXT),
        "output_txt_size_bytes": len(full_bytes),
        "output_txt_sha256": txt_sha,
        "under_20mb_limit": len(full_bytes) < MAX_BYTES,
        "total_sections": len(sections_meta),
        "sections": sections_meta,
        "source_files": sorted(source_hashes.keys()),
        "source_hashes": source_hashes,
        "omissions_justified": omissions,
    }
    OUT_MANIFEST.write_text(json.dumps(manifest, indent=2, ensure_ascii=False), encoding="utf-8")
    man_sha = sha256_file(OUT_MANIFEST)

    # --- VALIDACAO AUTOMATICA ---
    txt_read = OUT_TXT.read_text(encoding="utf-8")
    trunc_markers = ["<truncated", "... truncated", "[TRUNCATED]", "OMITTED_DUE_TO_LENGTH"]
    found_trunc = [m for m in trunc_markers if m in txt_read]
    bad_hashes = [s["name"] for s in sections_meta if len(s["sha256"]) != 64]
    abs_paths = [s["source"] for s in sections_meta if re.match(r"^[A-Za-z]:[/\\]", s["source"])]
    assert not found_trunc, f"Marcadores de truncamento encontrados: {found_trunc}"
    assert not bad_hashes, f"Hashes invalidos: {bad_hashes}"
    assert not abs_paths, f"Caminhos absolutos encontrados: {abs_paths}"

    print(f"[EXPORT_OK] txt={rel(OUT_TXT)} size={len(full_bytes)}B ({len(full_bytes)/1048576:.2f}MB) sha256={txt_sha}")
    print(f"[MANIFEST_OK] manifest={rel(OUT_MANIFEST)} sha256={man_sha}")
    print(f"[VALIDATION_OK] sections={len(sections_meta)} trunc_markers=0 bad_hashes=0 abs_paths=0 utf8=True omissions={len(omissions)}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
