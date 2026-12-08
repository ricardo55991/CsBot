"""
MARCO 2B.10.9 - Passo 9: Prepara a retomada limpa do Marco 2B.10.8 (3 seeds do zero).

Executa SOMENTE se `confirmation_training/confirmation_result.json` tiver `confirmed = true`.
Preserva integralmente a tentativa fracassada em `retrain_offline_v1/failed_attempt_2b108/`
sem apagar nem sobrescrever nenhum arquivo antigo.
Mantem pesos e configuracao da cabeca de spot 100% inalterados.
"""

from __future__ import annotations

import shutil
import sys
from pathlib import Path

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import v3_state_balance_common_2b109 as S  # noqa: E402


def main() -> int:
    conf_path = S.SB_DIR / "confirmation_training" / "confirmation_result.json"
    if not conf_path.exists():
        raise SystemExit("ABORT: confirmation_result.json ausente")
    conf = C.json_load(conf_path)
    if conf.get("confirmed") is not True:
        raise SystemExit(f"ABORT: confirmacao nao aprovada ({conf.get('verdict')})")

    sel = C.json_load(S.SB_DIR / "selected_state_loss.json")
    cfg = sel["config"]

    archive_dir = S.RETRAIN_DIR / "failed_attempt_2b108"
    archive_dir.mkdir(parents=True, exist_ok=True)

    # 1. Arquiva seed_42028 anterior sem sobrescrever nem apagar
    old_seed = S.RETRAIN_DIR / "seed_42028"
    archived_seed = archive_dir / "seed_42028"
    if old_seed.exists():
        if archived_seed.exists():
            raise SystemExit("ABORT: failed_attempt_2b108/seed_42028 ja existe")
        shutil.move(str(old_seed), str(archived_seed))

    # 2. Backup imutavel de class_weights.json antes de atualizar state
    cw_path = S.RETRAIN_DIR / "class_weights.json"
    cw_backup = archive_dir / "class_weights_s0.json"
    if not cw_backup.exists():
        shutil.copy2(cw_path, cw_backup)

    cw = C.json_load(cw_path)
    spot_before = dict(cw["spot"])
    cw["state"]["previous_scheme_s0"] = cw["state"]["scheme"]
    cw["state"]["scheme"] = cfg["strategy"]
    cw["state"]["variant_2b109"] = sel["variant"]
    cw["state"]["focal_gamma"] = float(cfg["focal_gamma"])
    cw["state"]["weights"] = cfg["weights"]
    cw["state"]["weights_vector"] = cfg["weights_vector"]
    cw["state"]["effective_mass"] = cfg["effective_mass"]
    cw["state"]["effective_mass_share"] = cfg["effective_mass_share"]
    cw["state"]["selected_state_loss_ref"] = {
        "path": C.rel(S.SB_DIR / "selected_state_loss.json"),
        "sha256": C.sha256_file(S.SB_DIR / "selected_state_loss.json"),
    }
    assert cw["spot"] == spot_before, "pesos de spot nunca podem mudar"
    cw_sha = C.json_dump(cw_path, cw)

    # 3. Reseta macrophase_state de retrain_offline_v1 para retomada limpa (0 acesso a test)
    st = C.State(S.RETRAIN_DIR / "macrophase_state.json")
    st.set(
        phase="TRAIN",
        status="READY_FOR_RESUMED_3_SEEDS",
        stop_reason=None,
        verdict=None,
        next_step_authorized=True,
        test_access_count=0,
        checkpoint_selected_before_test=False,
        state_loss_2b109=sel["variant"],
        failed_attempt_archived_at=C.rel(archived_seed),
    )
    st_sha = st.save()

    C.Ledger(S.RETRAIN_DIR / "pipeline_decisions.jsonl").append(
        phase="TRAIN",
        step="prepare_resume_2b109",
        gates={"confirmation_passed": True, "spot_weights_unchanged": True, "test_access_count_zero": True},
        decision="PROCEED",
        outputs={"class_weights": cw_sha, "macrophase_state": st_sha, "variant": sel["variant"]},
        next_action="train_3_seeds_from_scratch",
    )
    S.sb_ledger().append(
        phase="RESUME",
        step="prepare_resume_2b108",
        gates={"confirmation_passed": True, "old_attempt_preserved": True},
        decision="PROCEED",
        outputs={"archived_seed": C.rel(archived_seed), "class_weights": cw_sha},
        next_action="train_3_seeds_2b108",
    )
    print(f"[resume_prep] OK variant={sel['variant']} archived={C.rel(archived_seed)} cw_sha={cw_sha[:16]}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
