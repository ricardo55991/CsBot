"""
MARCO 2B.10.14 - Preflight de State Weights, Smoke Train Completo (2 epocas) e Retreino V3 em 3 Seeds.

Uso:
  python tools/phase3a_training/causal_retrain_2b1014.py --stage smoke
  python tools/phase3a_training/causal_retrain_2b1014.py --stage train
"""

from __future__ import annotations

import argparse
import math
import sys
import time
from pathlib import Path
from typing import Any, Dict, List, Optional, Tuple

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

import numpy as np
import torch
import torch.nn.functional as F

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import v3_eval_core_2b108 as E  # noqa: E402
import common_causal_2b1014 as C14  # noqa: E402
from positioning_loss_v3_2b108 import PositioningV3Loss  # noqa: E402
from train_v3_2b108 import build_model, lr_lambda_factory, mask_builder  # noqa: E402
from v3_data_2b108 import SplitData, iter_batches  # noqa: E402


def compute_and_check_state_weights(lbl_tr: np.ndarray, msk_tr: np.ndarray) -> Tuple[torch.Tensor, Dict[str, Any]]:
    """Deriva pesos exclusivamente das 4 classes ativas de train e valida os gates de massa efetiva."""
    sup_lbl = lbl_tr[msk_tr].astype(np.int64)
    cnt = np.bincount(sup_lbl, minlength=7)
    tot = float(sup_lbl.shape[0])

    # Inverse-sqrt frequency suavizado + normalizacao para media 1.0 nas classes ativas
    # Garante max_active_weight <= 8, zero-support = 0 e nenhuma classe > 50% massa efetiva
    raw_w = np.zeros(7, dtype=np.float64)
    for c in C14.ACTIVE_STATE_INDICES:
        raw_w[c] = tot / max(1.0, float(cnt[c]))
    # Se inverse-freq direto ultrapassar teto ou desequilibrar, usa raiz quadrada normalizada se necessario,
    # mas primeiro testa inverse-freq direto (normalizado para min_active=1.0 ou mean=1.0)
    mean_inv = np.mean([raw_w[c] for c in C14.ACTIVE_STATE_INDICES])
    w_vec = np.zeros(7, dtype=np.float64)
    for c in C14.ACTIVE_STATE_INDICES:
        w_vec[c] = raw_w[c] / mean_inv

    shares = cnt.astype(np.float64) / max(1.0, tot)
    eff_mass = shares * w_vec
    eff_mass_norm = eff_mass / max(1e-12, eff_mass.sum())

    max_eff_share = float(eff_mass_norm.max())
    r_tr_clr = float(max(eff_mass_norm[0], eff_mass_norm[1]) / max(1e-12, min(eff_mass_norm[0], eff_mass_norm[1])))
    r_tr_hld = float(max(eff_mass_norm[0], eff_mass_norm[3]) / max(1e-12, min(eff_mass_norm[0], eff_mass_norm[3])))
    max_active_w = float(max(w_vec[c] for c in C14.ACTIVE_STATE_INDICES))
    zero_sup_ok = all(w_vec[c] == 0.0 for c in C14.UNSUPPORTED_STATE_INDICES)

    gates = {
        "no_class_above_50pct_effective_mass": max_eff_share <= 0.50,
        "transit_clearance_ratio_le_8": r_tr_clr <= 8.0,
        "transit_hold_ratio_le_8": r_tr_hld <= 8.0,
        "zero_support_weight_eq_0": zero_sup_ok,
        "max_active_weight_le_8": max_active_w <= 8.0,
    }
    contract = {
        "marco": C14.MARCO_2B114,
        "source_split": "train",
        "active_classes": C14.ACTIVE_STATE_NAMES,
        "unsupported_classes": C14.UNSUPPORTED_STATE_NAMES,
        "train_supervised_counts": {C.STATE_NAMES[i]: int(cnt[i]) for i in range(7)},
        "weights_vector": [float(x) for x in w_vec],
        "effective_mass_share": {C.STATE_NAMES[i]: float(eff_mass_norm[i]) for i in range(7)},
        "max_effective_mass_share": max_eff_share,
        "transit_clearance_effective_mass_ratio": r_tr_clr,
        "transit_hold_effective_mass_ratio": r_tr_hld,
        "max_active_weight": max_active_w,
        "gates": gates,
        "all_gates_passed": all(gates.values()),
    }
    return torch.tensor(w_vec, dtype=torch.float32), contract


class CausalMultitaskLoss(PositioningV3Loss):
    """Estende PositioningV3Loss aplicando CausalStateLossMask somente na head state."""

    def forward_causal(
        self,
        outputs: Dict[str, torch.Tensor],
        targets: Dict[str, torch.Tensor],
        causal_state: torch.Tensor,
        causal_mask: torch.Tensor,
        candidate_mask: Optional[torch.Tensor] = None,
    ) -> Dict[str, Any]:
        # Usa forward pai com targets originais para manter as outras 5 heads identicas ao V3
        out = super().forward(outputs, targets, candidate_mask=candidate_mask)
        # Substitui apenas loss_state pela versao mascarada sobre CausalPositioningStateV2
        logits = outputs["logits_state"]
        ce = F.cross_entropy(logits, torch.clamp(causal_state, 0, 6), weight=self.state_weights, reduction="none")
        m = causal_mask.float()
        denom = m.sum().clamp(min=1.0)
        l_state = (ce * m).sum() / denom
        total = (
            self.w_state * l_state
            + self.w_transition_occurs * out["loss_transition_occurs"]
            + self.w_next_sector * out["loss_next_sector"]
            + self.w_spot * out["loss_spot"]
            + self.w_transition * out["loss_transition"]
            + self.w_trigger * out["loss_trigger"]
        )
        out["loss_state"] = l_state
        out["total_loss"] = total
        out["valid_causal_state_samples"] = int(m.sum().item())
        return out


def build_causal_loss(state_weights: torch.Tensor) -> CausalMultitaskLoss:
    weights = C.json_load(C.RUN_DIR / "class_weights.json")
    spot_w = torch.tensor(weights["spot"]["weights_vector"], dtype=torch.float32)
    sup_mask = torch.tensor(C.load_masks()["supervised_training"]["mask"], dtype=torch.float32)
    return CausalMultitaskLoss(
        state_weights=state_weights,
        spot_class_weights=spot_w,
        supervised_spot_mask=sup_mask,
        w_state=C.HEAD_LOSS_WEIGHTS["state"],
        w_transition_occurs=C.HEAD_LOSS_WEIGHTS["transition_occurs"],
        w_next_sector=C.HEAD_LOSS_WEIGHTS["next_sector"],
        w_spot=C.HEAD_LOSS_WEIGHTS["spot"],
        w_transition=C.HEAD_LOSS_WEIGHTS["transition"],
        w_trigger=C.HEAD_LOSS_WEIGHTS["trigger"],
        state_focal_gamma=0.0,
    )


class GpuSplitCache:
    """Mantem cache de frames compartilhado e metadados do split diretamente na VRAM da GPU."""

    def __init__(
        self,
        frames_gpu: torch.Tensor,
        data: SplitData,
        causal_lbl: np.ndarray,
        causal_msk: np.ndarray,
        mb: Any,
        device: torch.device,
    ) -> None:
        self.frames_gpu = frames_gpu
        self.device = device
        self.n = int(data.n)
        self.offsets = torch.from_numpy(data.offsets.astype(np.int64)).to(device)
        self.nframes = torch.from_numpy(data.nframes.astype(np.int64)).to(device)
        self.label_frame = torch.from_numpy(data.label_frame.astype(np.int64)).to(device)
        self.round_start = torch.from_numpy(data.round_start.astype(np.int64)).to(device)
        self.slot = torch.from_numpy(data.slot.astype(np.int64)).to(device)
        self.teammate_slots = torch.from_numpy(data.teammate_slots.astype(np.int64)).to(device)

        L = data.L
        self.team_idx = torch.from_numpy(L["team"].astype(np.int64)).to(device)
        self.role_idx = torch.from_numpy(L["role_idx"].astype(np.int64)).to(device)
        self.stage_idx = torch.from_numpy(L["stage_idx"].astype(np.int64)).to(device)
        self.positioning_state = torch.from_numpy(L["state"].astype(np.int64)).to(device)
        self.sector_transition_occurs = torch.from_numpy(L["transition_occurs"].astype(np.int64)).to(device)
        self.next_sector = torch.from_numpy(L["next_sector"].astype(np.int64)).to(device)
        self.next_sector_loss_mask = torch.from_numpy(L["next_sector_mask"].astype(np.float32)).to(device)
        self.candidate_spot_idx = torch.from_numpy(L["spot"].astype(np.int64)).to(device)
        self.spot_loss_mask = torch.from_numpy(L["spot_mask"].astype(np.float32)).to(device)
        self.transition = torch.from_numpy(L["transition"].astype(np.int64)).to(device)
        self.exit_trigger = torch.from_numpy(L["exit_trigger"].astype(np.int64)).to(device)
        self.causal_state = torch.from_numpy(causal_lbl.astype(np.int64)).to(device)
        self.causal_mask = torch.from_numpy(causal_msk.astype(np.float32)).to(device)

        self.seq_arange = torch.arange(C.SEQ_LEN, dtype=torch.int64, device=device).unsqueeze(0)
        self.cand_table = torch.stack(
            [torch.from_numpy(mb.build(np.array([t], dtype=np.int64))[0]) for t in range(3)], dim=0
        ).to(device)

    def batch(self, idx_g: torch.Tensor):
        off = self.offsets[idx_g].unsqueeze(1)
        nf = self.nframes[idx_g].unsqueeze(1)
        rel = self.label_frame[idx_g].unsqueeze(1) - (C.SEQ_LEN - 1) + self.seq_arange
        valid = (rel >= self.round_start[idx_g].unsqueeze(1)).float()
        abs_idx = torch.clamp(off + rel, off, off + nf - 1)

        hist = self.frames_gpu[abs_idx, self.slot[idx_g].unsqueeze(1)] * valid.unsqueeze(-1)
        tm = self.frames_gpu[abs_idx.unsqueeze(2), self.teammate_slots[idx_g].unsqueeze(1)] * valid.unsqueeze(-1).unsqueeze(-1)
        tmmask = valid.unsqueeze(-1).expand(-1, -1, C.TEAMMATE_COUNT)
        team = self.team_idx[idx_g]
        cand = self.cand_table[torch.clamp(team, 0, 2)]

        inp = {
            "self_history": hist,
            "teammates": tm,
            "temporal_mask": valid,
            "teammate_mask": tmmask,
            "team_idx": team,
            "role_idx": self.role_idx[idx_g],
            "stage_idx": self.stage_idx[idx_g],
        }
        tgt = {
            "positioning_state": self.positioning_state[idx_g],
            "sector_transition_occurs": self.sector_transition_occurs[idx_g],
            "next_sector": self.next_sector[idx_g],
            "next_sector_loss_mask": self.next_sector_loss_mask[idx_g],
            "candidate_spot_idx": self.candidate_spot_idx[idx_g],
            "spot_loss_mask": self.spot_loss_mask[idx_g],
            "transition": self.transition[idx_g],
            "exit_trigger": self.exit_trigger[idx_g],
        }
        return inp, tgt, cand, self.causal_state[idx_g], self.causal_mask[idx_g]

    def verify_cpu_parity(self, data: SplitData, causal_lbl: np.ndarray, causal_msk: np.ndarray, mb: Any) -> None:
        idx_np = np.arange(min(64, self.n), dtype=np.int64)
        inp_c = data.inputs(idx_np)
        tgt_c = data.targets(idx_np)
        cand_c = mb.build(data.L["team"][idx_np].astype(np.int64))
        inp_g, tgt_g, cand_g, clbl_g, cmsk_g = self.batch(torch.from_numpy(idx_np).to(self.device))
        assert float((inp_c["self_history"] - inp_g["self_history"].cpu()).abs().max().item()) == 0.0
        assert float((inp_c["teammates"] - inp_g["teammates"].cpu()).abs().max().item()) == 0.0
        assert float((inp_c["temporal_mask"] - inp_g["temporal_mask"].cpu()).abs().max().item()) == 0.0
        assert bool(np.array_equal(cand_c, cand_g.cpu().numpy()))
        assert bool(np.array_equal(tgt_c["candidate_spot_idx"].numpy(), tgt_g["candidate_spot_idx"].cpu().numpy()))
        assert bool(np.array_equal(causal_lbl[idx_np].astype(np.int64), clbl_g.cpu().numpy()))
        assert float(np.max(np.abs(causal_msk[idx_np].astype(np.float32) - cmsk_g.cpu().numpy()))) == 0.0


@torch.no_grad()
def _collect_gpu(model: torch.nn.Module, gpu_split: GpuSplitCache, data: SplitData, batch_size: int = 512) -> Dict[str, np.ndarray]:
    model.eval()
    chunks: Dict[str, List[np.ndarray]] = {}
    for s in range(0, data.n, batch_size):
        idx_g = torch.arange(s, min(data.n, s + batch_size), dtype=torch.int64, device=gpu_split.device)
        inp, _, cand, _, _ = gpu_split.batch(idx_g)
        out = model(
            inp["self_history"],
            inp["teammates"],
            inp["temporal_mask"],
            inp["teammate_mask"],
            cand,
            inp["team_idx"],
            inp["role_idx"],
            inp["stage_idx"],
        )
        chunks.setdefault("state_logits", []).append(out["logits_state"].cpu().numpy())
        chunks.setdefault("sector_logits", []).append(out["logits_next_sector"].cpu().numpy())
        chunks.setdefault("spot_logits", []).append(out["raw_logits_spot"].cpu().numpy())
        chunks.setdefault("tr_occurs_logits", []).append(out["logits_transition_occurs"].cpu().numpy())
        chunks.setdefault("transition_logits", []).append(out["logits_transition"].cpu().numpy())
        chunks.setdefault("trigger_logits", []).append(out["logits_trigger"].cpu().numpy())
        chunks.setdefault("cand", []).append(cand.cpu().numpy())
        chunks.setdefault("team", []).append(inp["team_idx"].cpu().numpy())
    for k in ["state", "transition_occurs", "next_sector", "next_sector_mask", "spot", "spot_mask", "transition", "exit_trigger", "role_idx", "stage_idx"]:
        chunks[k] = [data.L[k][: data.n]]
    return {k: np.concatenate(v, axis=0) for k, v in chunks.items()}


def evaluate_full_split(
    model: torch.nn.Module,
    data: SplitData,
    causal_lbl: np.ndarray,
    causal_msk: np.ndarray,
    mb: Any,
    cat: Dict[str, Any],
    req_idx: List[int],
    can_idx: List[int],
    batch_size: int = 256,
    gpu_cache: Optional[GpuSplitCache] = None,
) -> Dict[str, Any]:
    if gpu_cache is not None:
        preds = _collect_gpu(model, gpu_cache, data, batch_size=max(batch_size, 512))
    else:
        preds = E.collect(model, data, mb, batch_size=batch_size)
    ev = E.evaluate_predictions(preds, cat, req_idx, can_idx, with_calibration=True)
    # Substitui state metrics pela avaliacao causal (raw vs masked_decoded) sobre causal_msk
    sup = causal_msk.astype(bool)
    causal_state = C14.eval_state_logits_raw_and_masked(causal_lbl[sup].astype(np.int64), preds["state_logits"][sup])

    terms = dict(ev["composite"]["terms"])
    terms["state_macro_f1"] = causal_state["macro_f1"]
    comp_val, missing = E.compute_composite(terms)
    ev["causal_state"] = causal_state
    ev["composite"]["terms"] = terms
    ev["composite"]["value"] = comp_val
    ev["composite"]["missing_terms"] = missing
    return ev


def structural_rates(ev: Dict[str, Any]) -> Tuple[float, float]:
    st = ev["structural"]
    side_inv = float(st["masked_decoded_side_invalid_rate"]["value"]["fraction"])
    sec_mis = float(st["decoded_joint_sector_spot_mismatch"]["value"]["fraction"])
    return side_inv, sec_mis


def _move_optimizer_to_device(opt: torch.optim.Optimizer, device: torch.device) -> None:
    for st_v in opt.state.values():
        for k, v in list(st_v.items()):
            if torch.is_tensor(v):
                st_v[k] = v.to(device)


def _cpu_state_dict(sd: Dict[str, Any]) -> Dict[str, Any]:
    out = {}
    for k, v in sd.items():
        if torch.is_tensor(v):
            out[k] = v.detach().cpu()
        elif isinstance(v, dict):
            out[k] = _cpu_state_dict(v)
        else:
            out[k] = v
    return out


def train_one_epoch(
    model: torch.nn.Module,
    loss_fn: CausalMultitaskLoss,
    opt: torch.optim.Optimizer,
    sched: torch.optim.lr_scheduler.LambdaLR,
    data_tr: SplitData,
    lbl_tr: np.ndarray,
    msk_tr: np.ndarray,
    mb: Any,
    seed: int,
    epoch: int,
    batch_size: int = 64,
    clip_norm: float = 1.0,
    gpu_cache: Optional[GpuSplitCache] = None,
) -> Dict[str, Any]:
    model.train()
    n_batches = 0
    nonfinite = 0
    loss_sums = {k: 0.0 for k in ("total", "state", "transition_occurs", "next_sector", "spot", "transition", "trigger")}
    sup_rows = {k: 0 for k in ("state", "transition_occurs", "next_sector", "spot", "transition", "trigger")}
    total_rows = 0
    t_ep0 = time.perf_counter()

    if gpu_cache is not None:
        rng = np.random.default_rng(seed * 100_003 + epoch)
        perm_gpu = torch.from_numpy(rng.permutation(data_tr.n).astype(np.int64)).to(gpu_cache.device)
        batch_iter = ((perm_gpu[s : s + batch_size], True) for s in range(0, data_tr.n, batch_size))
    else:
        batch_iter = ((idx, False) for idx in iter_batches(data_tr.n, batch_size, seed, epoch))

    for batch_idx, on_gpu in batch_iter:
        if on_gpu:
            inp, tgt, cand, c_lbl, c_msk = gpu_cache.batch(batch_idx)
            b = int(batch_idx.shape[0])
        else:
            inp = data_tr.inputs(batch_idx)
            tgt = data_tr.targets(batch_idx)
            team = data_tr.L["team"][batch_idx].astype(np.int64)
            cand = torch.from_numpy(mb.build(team))
            c_lbl = torch.from_numpy(lbl_tr[batch_idx].astype(np.int64))
            c_msk = torch.from_numpy(msk_tr[batch_idx].astype(np.float32))
            b = int(batch_idx.shape[0])

        opt.zero_grad()
        out = model(
            inp["self_history"],
            inp["teammates"],
            inp["temporal_mask"],
            inp["teammate_mask"],
            cand,
            inp["team_idx"],
            inp["role_idx"],
            inp["stage_idx"],
        )
        losses = loss_fn.forward_causal(out, tgt, c_lbl, c_msk, candidate_mask=cand)
        tot_l = losses["total_loss"]
        if not torch.isfinite(tot_l):
            nonfinite += 1
            continue
        tot_l.backward()
        torch.nn.utils.clip_grad_norm_(model.parameters(), clip_norm)
        opt.step()
        sched.step()

        total_rows += b
        n_batches += 1
        loss_sums["total"] += float(tot_l.detach().item())
        loss_sums["state"] += float(losses["loss_state"].detach().item())
        loss_sums["transition_occurs"] += float(losses["loss_transition_occurs"].detach().item())
        loss_sums["next_sector"] += float(losses["loss_next_sector"].detach().item())
        loss_sums["spot"] += float(losses["loss_spot"].detach().item())
        loss_sums["transition"] += float(losses["loss_transition"].detach().item())
        loss_sums["trigger"] += float(losses["loss_trigger"].detach().item())

        sup_rows["state"] += int(losses["valid_causal_state_samples"])
        sup_rows["spot"] += int(losses["valid_spot_samples"])
        sup_rows["next_sector"] += int(losses["valid_next_sector_samples"])
        sup_rows["transition_occurs"] += b
        sup_rows["transition"] += b
        sup_rows["trigger"] += b
        if n_batches % 2500 == 0:
            print(
                f"  [seed={seed} ep={epoch}] batch={n_batches} loss={loss_sums['total']/n_batches:.4f} elapsed={time.perf_counter()-t_ep0:.1f}s",
                flush=True,
            )

    return {
        "epoch": epoch,
        "batches": n_batches,
        "total_rows": total_rows,
        "nonfinite_batches": nonfinite,
        "supervised_rows_by_head": sup_rows,
        "mean_loss_by_head": {k: v / max(1, n_batches) for k, v in loss_sums.items()},
    }


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--stage", choices=["smoke", "train"], required=True)
    args = ap.parse_args()

    torch.set_num_threads(C.NUM_THREADS)
    C14.RUN_14_DIR.mkdir(parents=True, exist_ok=True)

    z = np.load(C14.FULL_DS_DIR / "causal_state_targets_full.npz", allow_pickle=False)
    lbl_tr, msk_tr = z["lbl_tr"], z["msk_tr"]
    lbl_va, msk_va = z["lbl_va"], z["msk_va"]

    state_w, w_contract = compute_and_check_state_weights(lbl_tr, msk_tr)
    C.json_dump(C14.RUN_14_DIR / "causal_state_weight_contract.json", w_contract)
    assert w_contract["all_gates_passed"], f"STATE_WEIGHT_PREFLIGHT_FAILED: {w_contract['gates']}"

    cfg = dict(C.TRAINING_CONFIG)
    cfg.update({"seeds": C.SEEDS, "max_epochs": 10, "patience": 6, "batch_size": 64, "lr": 3e-4, "weight_decay": 0.01, "grad_clip": 1.0, "warmup_ratio": 0.05, "eta_min": 1e-5})
    C.json_dump(C14.RUN_14_DIR / "training_configuration.json", cfg)

    data_tr = SplitData("train")
    data_va = SplitData("validation")
    mb = mask_builder()
    ctx = E.load_eval_context()
    cat = ctx["cat"]
    req_idx = ctx["required_idx"]
    can_idx = ctx["canary_idx"]

    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
    gpu_tr: Optional[GpuSplitCache] = None
    gpu_va: Optional[GpuSplitCache] = None
    if device.type == "cuda":
        t_vram = time.perf_counter()
        frames_gpu = torch.from_numpy(np.array(data_tr.frames, dtype=np.float32, copy=True)).to(device)
        gpu_tr = GpuSplitCache(frames_gpu, data_tr, lbl_tr, msk_tr, mb, device)
        gpu_va = GpuSplitCache(frames_gpu, data_va, lbl_va, msk_va, mb, device)
        gpu_tr.verify_cpu_parity(data_tr, lbl_tr, msk_tr, mb)
        gpu_va.verify_cpu_parity(data_va, lbl_va, msk_va, mb)
        print(
            f"[device] {torch.cuda.get_device_name(0)} | VRAM_alloc={torch.cuda.memory_allocated()/(1024**2):.1f} MB "
            f"in {time.perf_counter()-t_vram:.1f}s (parity=0.0)",
            flush=True,
        )
    else:
        print("[device] CPU fallback", flush=True)

    ledger = C.Ledger(C14.RUN_14_DIR / "pipeline_decisions.jsonl")

    if args.stage == "smoke":
        t0 = time.time()
        model = build_model(42028).to(device)
        loss_fn = build_causal_loss(state_w).to(device)
        opt = torch.optim.AdamW(model.parameters(), lr=3e-4, weight_decay=0.01)
        steps_ep = math.ceil(data_tr.n / 64)
        sched = torch.optim.lr_scheduler.LambdaLR(opt, lr_lambda_factory(steps_ep * 2, 0.05))
        ep_logs = []
        for ep in (1, 2):
            tr_log = train_one_epoch(model, loss_fn, opt, sched, data_tr, lbl_tr, msk_tr, mb, 42028, ep, batch_size=64, gpu_cache=gpu_tr)
            va_ev = evaluate_full_split(model, data_va, lbl_va, msk_va, mb, cat, req_idx, can_idx, gpu_cache=gpu_va)
            ep_logs.append({"train": tr_log, "val": va_ev})
            cs_ep = va_ev["causal_state"]
            print(
                f"[smoke ep={ep}] state_f1={cs_ep['macro_f1']:.4f} cls={cs_ep['predicted_classes_count']} "
                f"transit={cs_ep['transit_share']:.4f} comp={va_ev['composite']['value']:.4f}",
                flush=True,
            )

        last_va = ep_logs[-1]["val"]
        cs = last_va["causal_state"]
        pc = cs["per_class"]
        sec_f1 = last_va["heads"]["next_sector"]["macro_f1"]["value"] or 0.0
        spot_mrr = last_va["spot_rank_decoded"]["mrr"] or 0.0
        spot_top1 = last_va["spot_rank_decoded"]["top1"] or 0.0
        side_inv, sec_mis = structural_rates(last_va)

        gates = {
            "state_macro_f1_gt_02106": cs["macro_f1"] > 0.2106,
            "predicted_states_ge_3": cs["predicted_classes_count"] >= 3,
            "transit_share_lt_90pct": cs["transit_share"] < 0.90,
            "hold_recall_gt_0": (pc["HOLD"]["recall"] or 0.0) > 0.0,
            "clearance_recall_gt_0": (pc["CLEARANCE"]["recall"] or 0.0) > 0.0,
            "staging_recall_gt_0": (pc["STAGING"]["recall"] or 0.0) > 0.0,
            "masked_unsupported_rate_eq_0": cs["masked_decoded_unsupported_state_prediction_rate"] == 0.0,
            "zero_nan_inf": all(e["train"]["nonfinite_batches"] == 0 for e in ep_logs),
            "masked_side_invalid_eq_0": side_inv == 0.0,
            "sector_spot_mismatch_eq_0": sec_mis == 0.0,
            "sector_macro_f1_ge_01430": sec_f1 >= 0.1430,
        }
        smoke_ok = all(gates.values())
        smoke_doc = {
            "marco": C14.MARCO_2B114,
            "seed": 42028,
            "epochs": 2,
            "test_materialization_count": 1,
            "test_model_evaluation_count": 0,
            "gates": gates,
            "smoke_passed": smoke_ok,
            "epoch2_summary": {
                "state_macro_f1": cs["macro_f1"],
                "predicted_classes": cs["predicted_classes_count"],
                "transit_share": cs["transit_share"],
                "sector_macro_f1": sec_f1,
                "spot_mrr": spot_mrr,
                "spot_top1": spot_top1,
                "composite": last_va["composite"]["value"],
            },
            "epochs_history": ep_logs,
            "elapsed_seconds": round(time.time() - t0, 2),
        }
        C.json_dump(C14.RUN_14_DIR / "smoke_training_metrics.json", smoke_doc)
        ledger.append(
            phase=C14.MARCO_2B114,
            step="FULL_SMOKE_TRAIN",
            decision="PASS" if smoke_ok else "POSITIONING_CAUSAL_STATE_FULL_SMOKE_FAILED",
            gates=gates,
            outputs=smoke_doc["epoch2_summary"],
        )
        if not smoke_ok:
            st = C.State(C14.RUN_14_DIR / "macrophase_state.json")
            st.set(phase=C14.MARCO_2B114, status="POSITIONING_CAUSAL_STATE_FULL_SMOKE_FAILED", next_step_authorized=False)
            st.save()
            print(f"[full_smoke] FAIL gates={gates}")
            return 4
        print(
            f"[full_smoke] PASS state_f1={cs['macro_f1']:.4f} cls={cs['predicted_classes_count']} "
            f"transit={cs['transit_share']:.4f} sector_f1={sec_f1:.4f} spot_mrr={spot_mrr:.4f}"
        )
        return 0

    # stage == "train": 3 seeds do zero
    smoke_prev = C.json_load(C14.RUN_14_DIR / "smoke_training_metrics.json")
    assert smoke_prev["smoke_passed"], "ABORT_SMOKE_NOT_PASSED"

    steps_ep = math.ceil(data_tr.n / 64)
    total_steps = steps_ep * 10
    val_comp = {}
    best_global: Optional[Dict[str, Any]] = None

    for seed in C.SEEDS:
        sdir = C14.RUN_14_DIR / f"seed_{seed}"
        sdir.mkdir(parents=True, exist_ok=True)
        model = build_model(seed).to(device)
        loss_fn = build_causal_loss(state_w).to(device)
        opt = torch.optim.AdamW(model.parameters(), lr=3e-4, weight_decay=0.01)
        sched = torch.optim.lr_scheduler.LambdaLR(opt, lr_lambda_factory(total_steps, 0.05))

        best_score = -1.0
        best_ep_info = None
        no_imp = 0
        history = []
        start_ep = 1

        # Suporte a retomada segura por epoca concluida
        hist_p = sdir / "history.json"
        if hist_p.exists():
            history = C.json_load(hist_p)
            last_ep = len(history)
            last_ckpt = sdir / f"epoch_{last_ep:02d}.pt"
            if last_ep > 0 and last_ckpt.exists():
                ck_prev = torch.load(last_ckpt, map_location="cpu", weights_only=False)
                if "optimizer_state_dict" in ck_prev and "scheduler_state_dict" in ck_prev:
                    model.load_state_dict(ck_prev["model_state_dict"])
                    model.to(device)
                    opt.load_state_dict(ck_prev["optimizer_state_dict"])
                    _move_optimizer_to_device(opt, device)
                    sched.load_state_dict(ck_prev["scheduler_state_dict"])
                    start_ep = last_ep + 1
                    best_p = sdir / "best_checkpoint.pt"
                    if best_p.exists():
                        bck = torch.load(best_p, map_location="cpu", weights_only=False)
                        best_score = float(bck["composite"])
                        best_ep_info = {"seed": seed, "epoch": int(bck["epoch"]), "composite": best_score, "checkpoint": C.rel(best_p), "sha256": C.sha256_file(best_p), "val": bck["val_eval"]}
                        no_imp = max(0, last_ep - int(bck["epoch"]))
                    print(f"[seed={seed}] resuming from epoch {start_ep} (no_imp={no_imp})", flush=True)

        for ep in range(start_ep, 11):
            t_ep_wall = time.perf_counter()
            tr_log = train_one_epoch(model, loss_fn, opt, sched, data_tr, lbl_tr, msk_tr, mb, seed, ep, batch_size=64, gpu_cache=gpu_tr)
            va_ev = evaluate_full_split(model, data_va, lbl_va, msk_va, mb, cat, req_idx, can_idx, gpu_cache=gpu_va)

            cs = va_ev["causal_state"]
            pc = cs["per_class"]
            comp = float(va_ev["composite"]["value"] or 0.0)
            side_inv, sec_mis = structural_rates(va_ev)
            ep_gates = (
                cs["macro_f1"] > 0.2106
                and cs["predicted_classes_count"] >= 3
                and cs["transit_share"] < 0.90
                and all((pc[c]["recall"] or 0.0) > 0.0 for c in C14.ACTIVE_STATE_NAMES)
                and cs["masked_decoded_unsupported_state_prediction_rate"] == 0.0
                and side_inv == 0.0
                and sec_mis == 0.0
                and tr_log["nonfinite_batches"] == 0
            )
            print(
                f"[seed={seed} ep={ep}] state_f1={cs['macro_f1']:.4f} comp={comp:.4f} gates={ep_gates} wall={time.perf_counter()-t_ep_wall:.1f}s",
                flush=True,
            )
            history.append({"train": tr_log, "val": va_ev, "gates_ok": ep_gates})
            C.json_dump(hist_p, history)
            ckpt_p = sdir / f"epoch_{ep:02d}.pt"
            cpu_model_sd = _cpu_state_dict(model.state_dict())
            torch.save(
                {
                    "epoch": ep,
                    "seed": seed,
                    "model_state_dict": cpu_model_sd,
                    "optimizer_state_dict": _cpu_state_dict(opt.state_dict()),
                    "scheduler_state_dict": sched.state_dict(),
                    "composite": comp,
                    "gates_ok": ep_gates,
                },
                ckpt_p,
            )

            if ep_gates and comp > best_score:
                best_score = comp
                no_imp = 0
                best_p = sdir / "best_checkpoint.pt"
                torch.save({"epoch": ep, "seed": seed, "model_state_dict": cpu_model_sd, "composite": comp, "val_eval": va_ev}, best_p)
                best_ep_info = {"seed": seed, "epoch": ep, "composite": comp, "checkpoint": C.rel(best_p), "sha256": C.sha256_file(best_p), "val": va_ev}
            else:
                no_imp += 1
                if no_imp >= 6:
                    break

        C.json_dump(sdir / "history.json", history)
        val_comp[str(seed)] = best_ep_info
        if best_ep_info is not None and (best_global is None or best_ep_info["composite"] > best_global["composite"]):
            best_global = best_ep_info

    C.json_dump(C14.RUN_14_DIR / "validation_comparison.json", {"marco": C14.MARCO_2B114, "test_model_evaluation_count": 0, "by_seed": val_comp})

    if best_global is None:
        ledger.append(phase=C14.MARCO_2B114, step="TRAIN_3_SEEDS", decision="POSITIONING_V3_NO_VALID_CHECKPOINT")
        st = C.State(C14.RUN_14_DIR / "macrophase_state.json")
        st.set(phase=C14.MARCO_2B114, status="POSITIONING_V3_NO_VALID_CHECKPOINT", next_step_authorized=False)
        st.save()
        return 5

    sel_doc = {
        "marco": C14.MARCO_2B114,
        "seed": best_global["seed"],
        "epoch": best_global["epoch"],
        "composite": best_global["composite"],
        "checkpoint": best_global["checkpoint"],
        "checkpoint_sha256": best_global["sha256"],
        "checkpoint_selected_before_test": True,
        "test_model_evaluation_count": 0,
        "selection_split": "validation",
        "val_summary": {
            "state_macro_f1": best_global["val"]["causal_state"]["macro_f1"],
            "spot_macro_f1": best_global["val"]["heads"]["spot_decoded"]["macro_f1"]["value"],
            "spot_mrr": best_global["val"]["spot_rank_decoded"]["mrr"],
            "spot_top1": best_global["val"]["spot_rank_decoded"]["top1"],
            "sector_macro_f1": best_global["val"]["heads"]["next_sector"]["macro_f1"]["value"],
            "ece": best_global["val"]["heads"]["spot_decoded"]["calibration"]["ece"],
        },
    }
    C.json_dump(C14.RUN_14_DIR / "selected_checkpoint.json", sel_doc)
    ledger.append(
        phase=C14.MARCO_2B114,
        step="SELECT_CHECKPOINT_VALIDATION_ONLY",
        decision="PASS",
        outputs={"seed": sel_doc["seed"], "epoch": sel_doc["epoch"], "composite": sel_doc["composite"]},
    )
    print(f"[train_3seeds] BEST seed={sel_doc['seed']} ep={sel_doc['epoch']} comp={sel_doc['composite']:.4f}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
