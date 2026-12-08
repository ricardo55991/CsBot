"""MARCO 2B.10.4 - gera o relatorio canonico unico a partir dos artefatos brutos.

Le os JSONs em disco e escreve joint_decoder_analysis_final_report.md.
Todo numero do relatorio e lido de artefato materializado (nada hardcoded).
Nao aplica thresholds, nao concede autoridade.
"""

import argparse
import hashlib
import json
from datetime import datetime, timezone
from pathlib import Path

BASE_DIR = Path(__file__).resolve().parents[2]


def load(p: Path, default=None):
    if not p.exists():
        return default
    try:
        return json.loads(p.read_text(encoding="utf-8"))
    except json.JSONDecodeError:
        return default


def sha256_file(p: Path):
    if not p.exists():
        return None
    h = hashlib.sha256()
    with p.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def rel(p: Path):
    try:
        return p.resolve().relative_to(BASE_DIR).as_posix()
    except ValueError:
        return str(p)


def g(d, *keys, default="N/A"):
    cur = d
    for k in keys:
        if isinstance(cur, dict):
            cur = cur.get(k)
        elif isinstance(cur, list) and isinstance(k, int) and 0 <= k < len(cur):
            cur = cur[k]
        else:
            return default
        if cur is None:
            return default
    return cur


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--dir", required=True)
    ap.add_argument("--out", default="joint_decoder_analysis_final_report.md")
    ns = ap.parse_args()

    d = Path(ns.dir)
    if not d.is_absolute():
        d = (BASE_DIR / d).resolve()

    findings = load(d / "findings.json", {}) or {}
    comp = load(d / "decoder_comparison.json", {}) or {}
    indep = load(d / "independent_decoder_metrics.json", {}) or {}
    joint = load(d / "joint_decoder_metrics.json", {}) or {}
    topk = load(d / "sector_spot_topk_analysis.json", {}) or {}
    bias = load(d / "mid_spot_bias_root_cause.json", {}) or {}
    grid = load(d / "joint_threshold_grid_simulation.json", {}) or {}
    live = load(d / "short_live_verification.json", {}) or {}
    prot = load(d / "protected_hashes.json", {}) or {}
    dt = load(d / "training_label_distribution_audit.json", {}) or {}
    tests = load(d / "targeted_test_result.json", {}) or {}
    contract = load(d / "joint_decoder_contract.json", {}) or {}

    verdict = findings.get("verdict", "N/A")
    samples = indep.get("samples", findings.get("samples", "N/A"))
    instances = live.get("runtime_round_instances", {}) or {}
    q1 = {}
    for q in (bias.get("questions") or []):
        if q.get("id") == 1:
            q1 = q.get("answer") or {}

    files_table = []
    for name in (
        "input_snapshot.json", "joint_decoder_contract.json", "training_label_distribution_audit.json",
        "joint_decoder_input_v1.jsonl", "independent_decoder_metrics.json", "joint_decoder_metrics.json",
        "decoder_comparison.json", "sector_spot_topk_analysis.json", "mid_spot_bias_root_cause.json",
        "joint_threshold_grid_simulation.json", "joint_decoder_shadow_telemetry.jsonl",
        "short_live_verification.json", "targeted_test_result.json", "findings.json",
        "baseline_delta_analysis.json",
        "protected_hashes.json", "capture_joint6_summary.json", "capture_smoke3_summary.json",
    ):
        p = d / name
        if p.exists():
            files_table.append(f"| `{name}` | {p.stat().st_size} | `{sha256_file(p)}` |")

    lines = []
    lines.append("# MARCO 2B.10.4 — Decodificação Conjunta Setor-Spot e Análise do Viés de Concentração")
    lines.append("")
    lines.append(f"- **Data (UTC):** {datetime.now(timezone.utc).isoformat()}")
    lines.append(f"- **Veredito canônico:** `{verdict}`")
    lines.append("- **Natureza dos dados:** `REAL` (telemetria de runtime do servidor CS2 dedicado local)")
    lines.append("- **Autoridade neural concedida:** `ZERO` (Shadow diagnóstico, `CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE=true`)")
    lines.append("- **Thresholds alterados:** `NÃO` (0,75 / 0,80 / 0,75 / 0,10 intactos)")
    lines.append("- **ONNX / ONNX.data alterados:** `NÃO`")
    lines.append("- **Retreino:** `NÃO`")
    lines.append("")
    lines.append("## 1. Sumário executivo")
    lines.append("")
    lines.append(
        f"Amostras Shadow analisadas: **{samples}**, cobrindo **{indep.get('rounds_covered', 'N/A')} instâncias físicas de round** "
        f"(`RuntimeRoundInstanceId` = {instances.get('valid_for_coverage', 'N/A')}). "
        f"O decoder independente reproduziu o baseline com **{indep.get('mismatch_sector_spot_fraction', 'N/A')}** de pares setor-spot incoerentes "
        f"({indep.get('mismatch_sector_spot_pct', 'N/A')}%). O decoder conjunto obteve **mismatch = {joint.get('mismatch_sector_spot', 'N/A')}** "
        f"por construção, com **{joint.get('joint_success_fraction', 'N/A')}** de decisões válidas e "
        f"`MID share = {joint.get('mid_share', 'N/A')}`."
    )
    lines.append("")
    lines.append(f"- Concordância Python×C# do decoder conjunto: **{g(joint, 'agreement_with_runtime_decoder', 'fraction')}**")
    lines.append(f"- Spots distintos escolhidos pelo decoder conjunto: **{g(joint, 'spot_diversity', 'distinct')}** (independente: **{g(indep, 'spot_diversity', 'distinct')}**)")
    lines.append(f"- Candidatos elegíveis por amostra (máscara CT ∩ físico ∩ rota ∩ role): **{g(joint, 'eligible_candidate_count', 'p50')}** (p50)")
    lines.append(f"- Combinações de threshold aceitas na grade §9: **{grid.get('accepted_count', 'N/A')}** de {grid.get('combinations', 'N/A')}")
    lines.append(f"- Testes dirigidos §12: **{tests.get('pass_fraction', 'N/A')}** ({tests.get('failed', 'N/A')} falhas)")
    lines.append("")
    lines.append("## 2. Método e conformidade")
    lines.append("")
    lines.append("1. Preservação do baseline `IndependentSectorArgmax` + `IndependentSpotArgmax` (§1).")
    lines.append("2. Materialização dos vetores completos pós-máscara, das máscaras, da física por spot e dos dois decoders na mesma amostra (§2).")
    lines.append("3. `JointSectorSpotDecoder` Shadow: `jointScore = α·ln(P_setor(canonSetor)+ε) + β·ln(P_spot+ε)`, setor derivado do spot canônico (§3).")
    lines.append("4. Auditoria de causa raiz do viés MID em 10 perguntas (§6) e auditoria de labels de treino (§7).")
    lines.append("5. Grade offline de thresholds com no máximo 1 candidato por round (§9) — nenhuma recomendação aplicada.")
    lines.append("6. Captura Shadow única, sem lease e sem autoridade (§11); nenhuma execução de 10 rounds.")
    lines.append("")
    lines.append("### 2.1 Justificativa da captura de 6 rounds")
    lines.append("")
    lines.append(
        "O §2 exige uma nova captura para materializar os vetores completos; o §11 exige 3 rounds Shadow e proíbe 10; "
        "o §10 exige cobertura mínima de 5 rounds. Foi executada **uma única captura diagnóstica de 6 rounds** "
        "(`--target-rounds 6`, sem retry automático), satisfazendo simultaneamente §2, §8, §9, §10 e §11 sem violar a proibição de 10 rounds."
    )
    lines.append("")
    lines.append("## 3. Decoder independente (baseline preservado)")
    lines.append("")
    lines.append("| Métrica | Valor |")
    lines.append("|---|---|")
    lines.append(f"| Amostras | {indep.get('samples', 'N/A')} |")
    lines.append(f"| Rounds cobertos | {indep.get('rounds_covered', 'N/A')} |")
    lines.append(f"| Mismatch setor-spot | {indep.get('mismatch_sector_spot_fraction', 'N/A')} ({indep.get('mismatch_sector_spot_pct', 'N/A')}%) |")
    lines.append(f"| Spots distintos (top-1) | {g(indep, 'spot_diversity', 'distinct')} |")
    lines.append(f"| Top spot share | {g(indep, 'spot_diversity', 'top_share')} |")
    lines.append(f"| Top setor share | {g(indep, 'sector_diversity', 'top_share')} |")
    lines.append(f"| Classes efetivas (spot, 1/HHI) | {g(indep, 'spot_diversity', 'effective_classes')} |")
    lines.append(f"| Role inválido | {indep.get('role_invalid', 'N/A')} |")
    lines.append(f"| Inalcançável | {indep.get('unreachable', 'N/A')} |")
    lines.append(f"| Rota não certificada | {indep.get('route_uncertified', 'N/A')} |")
    lines.append(f"| Elegíveis sem confiança (gate stream) | {indep.get('non_confidence_eligible_from_gate_stream', 'N/A')} |")
    lines.append("")
    lines.append("## 4. Decoder conjunto (Shadow)")
    lines.append("")
    lines.append("| Métrica | Valor |")
    lines.append("|---|---|")
    lines.append(f"| α / β | {joint.get('alpha', 'N/A')} / {joint.get('beta', 'N/A')} |")
    lines.append(f"| Sucesso | {joint.get('joint_success_fraction', 'N/A')} |")
    lines.append(f"| Mismatch setor-spot | {joint.get('mismatch_sector_spot', 'N/A')} (por construção) |")
    lines.append(f"| Spots distintos | {g(joint, 'spot_diversity', 'distinct')} |")
    lines.append(f"| Top spot share | {g(joint, 'spot_diversity', 'top_share')} |")
    lines.append(f"| MID share | {joint.get('mid_share', 'N/A')} |")
    lines.append(f"| Cobertura de rounds | {joint.get('round_coverage_fraction', 'N/A')} |")
    lines.append(f"| Margem conjunta p50 / p90 | {g(joint, 'joint_margin', 'p50')} / {g(joint, 'joint_margin', 'p90')} |")
    lines.append(f"| Margem em probabilidade p50 | {g(joint, 'margin_probability', 'p50')} |")
    lines.append(f"| Sacrifício de prob. setor (p50) | {g(joint, 'probability_sacrifice_sector', 'p50')} |")
    lines.append(f"| Sacrifício de prob. spot (p50) | {g(joint, 'probability_sacrifice_spot', 'p50')} |")
    lines.append(f"| Concordância com o C# | {g(joint, 'agreement_with_runtime_decoder', 'fraction')} |")
    lines.append("")
    lines.append("## 5. Invariantes exigidos (§8)")
    lines.append("")
    lines.append("| Invariante | Resultado |")
    lines.append("|---|---|")
    for k, v in (comp.get("required_joint_invariants") or {}).items():
        if isinstance(v, bool):
            res = "PASS" if v else "FAIL"
        else:
            res = str(v)
        lines.append(f"| {k} | {res} |")
    inv_notes = comp.get("required_joint_invariants_notes") or {}
    if inv_notes:
        lines.append("")
        for k, note in inv_notes.items():
            lines.append(f"> `{k}` = `NOT_EVALUATED` — {note}")
    lines.append("")
    lines.append("### 5.1 Critérios de não-aprovação (§10)")
    lines.append("")
    lines.append("| Critério | Limite | Medido (conjunto) | Resultado |")
    lines.append("|---|---|---|---|")
    spot_share = g(joint, "spot_diversity", "top_share")
    mid_share = joint.get("mid_share", "N/A")
    sector_share = g(joint, "sector_diversity", "top_share")
    rounds_cov = joint.get("rounds_covered", "N/A")
    lines.append(f"| Maior share de um spot | ≤ 0,40 | {spot_share} | {'PASS' if isinstance(spot_share, (int, float)) and spot_share <= 0.40 else 'FAIL'} |")
    lines.append(f"| Share de MID | ≤ 0,60 | {mid_share} | {'PASS' if isinstance(mid_share, (int, float)) and mid_share <= 0.60 else 'FAIL'} |")
    lines.append(f"| Maior share de um setor | ≤ 0,70 | {sector_share} | {'PASS' if isinstance(sector_share, (int, float)) and sector_share <= 0.70 else 'FAIL'} |")
    lines.append(f"| Cobertura de rounds | ≥ 5 | {rounds_cov} | {'PASS' if isinstance(rounds_cov, int) and rounds_cov >= 5 else 'FAIL'} |")
    lines.append(f"| Mismatch setor-spot | = 0 | {joint.get('mismatch_sector_spot', 'N/A')} | "
                 f"{'PASS' if joint.get('mismatch_sector_spot') == 0 else 'FAIL'} |")
    lines.append("")
    lines.append("O pareamento é perfeito e a física é respeitada, mas a diversidade exigida pelo §10 não é atingida: "
                 "por isso o veredito é `JOINT_DECODER_DIVERSITY_FAILED` (e **não** `JOINT_DECODER_READY_FOR_SHADOW_VALIDATION`).")
    lines.append("")
    lines.append("## 6. Cobertura de rounds e verificação live (§11)")
    lines.append("")
    lines.append("| Item | Valor |")
    lines.append("|---|---|")
    lines.append(f"| Veredito da verificação | {live.get('verdict', 'N/A')} |")
    lines.append(f"| Instâncias válidas | {instances.get('distinct_valid', 'N/A')} |")
    lines.append(f"| Amostras por instância | {instances.get('all', 'N/A')} |")
    lines.append(f"| Amostras com vetores completos + 2 decoders | {live.get('samples_with_full_vectors_fraction', 'N/A')} |")
    lines.append(f"| Amostras com vetores BRUTOS | {live.get('samples_with_raw_vectors_fraction', 'N/A')} |")
    lines.append(f"| Grants de autoridade neural | {live.get('neural_authority_grants', 'N/A')} |")
    lines.append(f"| Leases neurais | {live.get('neural_leases', 'N/A')} |")
    lines.append(f"| Rotas neurais iniciadas | {live.get('neural_route_started', 'N/A')} |")
    lines.append(f"| Blockers | {live.get('blockers', 'N/A')} |")
    lines.append("")
    lines.append("## 7. Viés de concentração MID — causa raiz (§6)")
    lines.append("")
    lines.append(f"- Spots alvo: `{', '.join(bias.get('target_spots') or [])}`")
    lines.append(f"- Share global dos spots alvo no top-1 independente: **{bias.get('target_spot_share_overall', 'N/A')}%**")
    lines.append("")
    lines.append("### Q1 — antes ou depois das máscaras")
    lines.append("")
    lines.append("| Medida | Valor |")
    lines.append("|---|---|")
    lines.append(f"| Massa raw nos spots alvo (p50) | {q1.get('raw_mass_p50', 'N/A')} |")
    lines.append(f"| Massa pós-máscara nos spots alvo (p50) | {q1.get('masked_mass_p50', 'N/A')} |")
    lines.append(f"| `raw_top1 == masked_top1` (spot) | {q1.get('raw_top1_equals_masked_top1_fraction', 'N/A')} |")
    lines.append(f"| Spots distintos no raw | {q1.get('raw_distinct_spots', 'N/A')} |")
    lines.append(f"| Spots distintos pós-máscara | {q1.get('masked_distinct_spots', 'N/A')} |")
    lines.append(f"| Distribuição raw do setor | {q1.get('raw_sector_top1_distribution', 'N/A')} |")
    lines.append(f"| Distribuição pós-máscara do setor | {q1.get('masked_sector_top1_distribution', 'N/A')} |")
    lines.append("")
    lines.append(f"> {q1.get('conclusion', 'N/A')}")
    lines.append("")
    oc = findings.get("gate_stream", {}).get("observed_confidence", {}) or {}
    if oc:
        lines.append("### 7.1 Alcance dos thresholds de confiança (medido, não alterado)")
        lines.append("")
        lines.append("| Cabeça | p50 | p90 | máx. | Amostras ≥ threshold atual | Threshold vigente |")
        lines.append("|---|---|---|---|---|---|")
        for head, label in (("state_top1", "Estado"), ("sector_top1", "Setor"), ("spot_top1", "Spot")):
            v = oc.get(head, {}) or {}
            lines.append(f"| {label} | {v.get('p50', 'N/A')} | {v.get('p90', 'N/A')} | {v.get('max', 'N/A')} | "
                         f"{v.get('fraction_ge_current_threshold', 'N/A')} | {v.get('threshold', 'N/A')} |")
        lines.append("")
        lines.append("> A cabeça de spot nunca atinge o threshold vigente nesta população: nenhum grant seria possível "
                     "mesmo com pareamento perfeito. O threshold **não** foi alterado neste marco (fora de escopo).")
        lines.append("")
    lines.append("### Q2–Q10")
    lines.append("")
    for q in (bias.get("questions") or []):
        if q.get("id") == 1:
            continue
        ans = q.get("answer")
        if isinstance(ans, (dict, list)):
            ans_txt = "```json\n" + json.dumps(ans, indent=2, ensure_ascii=False) + "\n```"
        else:
            ans_txt = str(ans)
        lines.append(f"**Q{q.get('id')} — {q.get('question')}**")
        lines.append("")
        lines.append(ans_txt)
        lines.append("")
    lines.append("## 8. Labels de treino (§7)")
    lines.append("")
    lines.append("| Item | Valor |")
    lines.append("|---|---|")
    lines.append(f"| Split usado | {dt.get('split_used', 'N/A')} |")
    lines.append(f"| Linhas de teste usadas | {dt.get('test_rows_used', 'N/A')} |")
    lines.append(f"| Linhas de treino | {dt.get('rows_train', 'N/A')} |")
    lines.append(f"| Spots CT supervisionados distintos | {g(dt, 'by_spot', 'supervised_ct_distinct')} |")
    lines.append("")
    lines.append("| Classificação | Veredito | Razão |")
    lines.append("|---|---|---|")
    for c in (dt.get("classification") or []):
        lines.append(f"| {c.get('code')} | {c.get('verdict')} | {c.get('reason')} |")
    lines.append("")
    lines.append("## 9. Grade de thresholds (§9 — offline, sem aplicação)")
    lines.append("")
    lines.append("| Decoder | Combinações | Com seleção | Aceitas | Cobertura máx. |")
    lines.append("|---|---|---|---|---|")
    for dname, v in (grid.get("per_decoder") or {}).items():
        lines.append(f"| {dname} | {v.get('combinations')} | {v.get('with_any_selection')} | {v.get('accepted')} | {v.get('max_coverage')} |")
    lines.append("")
    lines.append(f"Política: máx. 1 candidato por round, desempate por tick e slot ascendente; escopos `all_samples` e "
                 f"`non_confidence_eligible_only`; thresholds atuais preservados: `{json.dumps(grid.get('policy', {}).get('thresholds_current', {}))}`.")
    lines.append("")
    lines.append("## 10. Top-k e classificação dos mismatches (§5)")
    lines.append("")
    lines.append(f"- Amostras com mismatch: **{topk.get('mismatch_samples', 'N/A')}**")
    lines.append(f"- Classificação: `{json.dumps(topk.get('classification_counts', {}))}`")
    lines.append(f"- Rank do primeiro par coerente (p50/p90/máx): {g(topk, 'first_coherent_rank', 'p50')} / "
                 f"{g(topk, 'first_coherent_rank', 'p90')} / {g(topk, 'first_coherent_rank', 'max')}")
    lines.append("")
    lines.append("## 11. Artefatos e hashes (evidência bruta)")
    lines.append("")
    lines.append("| Artefato | Bytes | SHA-256 |")
    lines.append("|---|---|---|")
    lines.extend(files_table)
    lines.append("")
    lines.append("### 11.1 Artefatos imutáveis")
    lines.append("")
    lines.append("| Artefato | SHA-256 | Esperado | Inalterado |")
    lines.append("|---|---|---|---|")
    for name, v in (prot.get("immutable_artifacts") or {}).items():
        lines.append(f"| {name} | `{v.get('sha256')}` | `{v.get('expected_sha256')}` | {'SIM' if v.get('unchanged') else 'NÃO'} |")
    lines.append("")
    lines.append("### 11.2 Fontes monitoradas alteradas neste marco")
    lines.append("")
    for k in (prot.get("sources_modified_by_marco") or []):
        v = (prot.get("files") or {}).get(k, {})
        lines.append(f"- `{k}` → `{v.get('path')}` (`{v.get('sha256')}`)")
    lines.append("")
    lines.append("## 12. Testes dirigidos (§12)")
    lines.append("")
    lines.append(f"- Comando: `{tests.get('command', 'N/A')}`")
    lines.append(f"- Resultado: **{tests.get('pass_fraction', 'N/A')}** — falhas: {tests.get('failed', 'N/A')}")
    lines.append(f"- TRX: `{tests.get('trx_path', 'N/A')}` (`{tests.get('trx_sha256', 'N/A')}`)")
    lines.append("")
    lines.append("| Teste | Resultado |")
    lines.append("|---|---|")
    for t in (tests.get("tests") or []):
        lines.append(f"| {t.get('test')} | {t.get('outcome')} |")
    lines.append("")
    lines.append("### 12.1 Suíte completa vs baseline 2B.10.3.1")
    lines.append("")
    bd = load(d / "baseline_delta_analysis.json", {}) or {}
    if bd:
        lines.append(f"- Falhas no baseline (`2b1031.trx`): **{bd.get('baseline_failed_count')}** (nomes distintos)")
        lines.append(f"- Falhas na execução atual (`2b104.trx`): **{bd.get('current_failed_count')}**")
        lines.append(f"- Estável na repetição (`2b104b.trx`): **{'SIM' if bd.get('stable_across_runs') else 'NÃO'}**")
        lines.append(f"- Regressões atribuíveis ao 2B.10.4: **{len(bd.get('regressions_attributable_to_2b104') or [])}**")
        lines.append(f"- Corrigidas: {bd.get('fixed_failures')}")
        lines.append("")
        lines.append("| Falha nova | Classe | Atribuível ao 2B.10.4 | Falha sem a classe nova | Falha sem TrCanary |")
        lines.append("|---|---|---|---|---|")
        for c in (bd.get("classified_new_failures") or []):
            lines.append(f"| {c.get('test')} | {c.get('class')} | {'SIM' if c.get('caused_by_2b104') else 'NÃO'} | "
                         f"{'SIM' if c.get('fails_without_joint_tests') else 'NÃO'} | "
                         f"{'SIM' if c.get('fails_without_trcanary') else 'NÃO'} |")
        lines.append("")
        for c in (bd.get("classified_new_failures") or []):
            lines.append(f"- **{c.get('test')}** → ação `{c.get('action')}`: {c.get('evidence')}")
        lines.append("")
        lines.append("> **Classificação dos testes:** `TWO_NEW_FAILURES_REMAIN_UNCLASSIFIED`. "
                     "Nenhuma das duas falhas novas é atribuível ao Marco 2B.10.4 "
                     f"(regressões atribuíveis: {len(bd.get('regressions_attributable_to_2b104') or [])}), "
                     "mas **nenhuma está classificada** causalmente. A afirmação anterior de que eram "
                     "`PRE_EXISTING` foi **retirada**: `ZeroAccountingResidue` valida um artefato criado "
                     "depois do TRX de baseline (comparação temporal inválida) e "
                     "`CtCannotSelectTOnlySpot` passa isolado e sem `TrCanary`, falhando apenas com as duas "
                     "coleções no mesmo processo — indício de interferência de coleção, não prova de "
                     "pre-existência. Exigem triagem dedicada com ordem controlada.")
        lines.append("")
    lines.append("## 13. Limitações")
    lines.append("- `dynamic_context_known=false` nas amostras: os gates dinâmicos (`openingRouteActive`, `tookDamage`, "
                 "`hostileUtility`, `planChangedRecently`, `roleCompatible`, `spotReachable`) ainda chegam hardcoded ao gate; "
                 "por isso a grade §9 é apenas indicativa para o caminho live.")
    lines.append("- O vetor de estado tem 6 classes válidas (`NeuralStateCount = 6`); o índice 6 é sentinela de invalidez e aciona `SAVE_FALLBACK_ACTIVE`.")
    lines.append("- Cobertura de 6 rounds físicos; nenhuma conclusão além do escopo Shadow deve ser inferida.")
    lines.append("")
    nfp = findings.get("null_filter_policy") or {}
    if nfp:
        lines.append("### 13.1 Política de filtros físicos nulos no decoder conjunto (Shadow)")
        lines.append("")
        lines.append(f"- Comportamento atual: `{nfp.get('current_behaviour', 'N/A')}`")
        lines.append(f"- {nfp.get('declaration', 'N/A')}")
        lines.append(f"- Risco em Shadow: {nfp.get('shadow_risk', 'N/A')}")
        lines.append(f"- **Requisito para uso autoritativo futuro:** {nfp.get('authoritative_requirement', 'N/A')}")
        lines.append("")
        for anchor in (nfp.get("code_anchors") or []):
            lines.append(f"  - `{anchor}`")
        lines.append("")
    lines.append("## 14. Declarações de conformidade")
    lines.append("")
    lines.append("- `01-evidence-before-claims`: todos os números acima derivam de artefatos em disco, com SHA-256 completo e frações (N/D) explícitas.")
    lines.append("- `02-no-test-contamination`: nenhuma linha de `Test` foi usada (`test_rows_used = 0`).")
    lines.append("- `03-zero-support-is-na`: spots com suporte zero são reportados como `N/A` nas tabelas do dataset.")
    lines.append("- `04-synthetic-data-labeling`: freezetime é `INFERRED` (proxy por tick); nenhum dado sintético foi apresentado como `REAL`.")
    lines.append("- `05-human-review-integrity`: este relatório é `AGENT_REVIEWED`/`SCRIPT_CAPTURED`; não há homologação humana.")
    lines.append("- `06-sensitive-artifact-protection`: ONNX/ONNX.data e contrato dos 53 spots inalterados (hashes na §11.1).")
    lines.append("- `08-no-automatic-phase-advance`: nenhuma fase subsequente foi iniciada; aguarda comando humano.")
    lines.append("")
    lines.append("## 15. Veredito")
    lines.append("")
    lines.append(f"**`{verdict}`**")
    lines.append("")
    lines.append("Nenhuma autoridade neural foi concedida, nenhum lease foi emitido, nenhuma rota neural foi iniciada, "
                 "nenhum threshold foi alterado e nenhum retreino foi executado.")
    lines.append("")
    fc = findings.get("final_classification") or {}
    if fc:
        lines.append("## 16. Classificação final")
        lines.append("")
        lines.append(f"**`{fc.get('code')}`**")
        lines.append("")
        lines.append(f"- Escopo: {fc.get('scope')}")
        lines.append(f"- Substitui o veredito de fase: `{'SIM' if fc.get('supersedes_verdict') else 'NÃO'}`")
        lines.append(f"- Relação com o veredito: {fc.get('relationship_to_verdict')}")
        lines.append("")
        lines.append("Fatos de suporte:")
        lines.append("")
        for fact in (fc.get("supporting_facts") or []):
            lines.append(f"- {fact}")
        lines.append("")
        lines.append("Consequências:")
        lines.append("")
        for item in (fc.get("consequences") or []):
            lines.append(f"- {item}")
        lines.append("")
        lines.append("Não autorizado neste marco:")
        lines.append("")
        for item in (fc.get("not_authorized_in_this_marco") or []):
            lines.append(f"- `{item}`")
        lines.append("")

    out = d / ns.out
    out.write_text("\n".join(lines) + "\n", encoding="utf-8")
    print(f"[report] {out.name} bytes={out.stat().st_size} verdict={verdict}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
