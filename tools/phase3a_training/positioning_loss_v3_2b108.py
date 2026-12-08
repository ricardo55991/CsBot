"""
MARCO 2B.10.8 - Loss multitarefa V3.

Diferenca unica em relacao a PositioningTransformerV2Loss:
  - head de spot com class weights (inverse_sqrt_frequency train-only, peso 0 para
    classes com support 0).

Contrato de classe com suporte zero (ver zero_support_gradient_contract.json):
  - a classe nunca e alvo supervisionado;
  - target weight = 0;
  - indice permanece entre os 53;
  - logit permanece no denominador do softmax;
  - classe fora da AuthoritativeCanaryMask.

Todas as demais mascaras sao identicas as do V2.
"""

from __future__ import annotations

from typing import Any, Dict, Optional

import torch
import torch.nn as nn


class PositioningV3Loss(nn.Module):
    def __init__(
        self,
        state_weights: Optional[torch.Tensor] = None,
        spot_class_weights: Optional[torch.Tensor] = None,
        supervised_spot_mask: Optional[torch.Tensor] = None,
        w_state: float = 1.0,
        w_transition_occurs: float = 0.5,
        w_next_sector: float = 0.8,
        w_spot: float = 1.5,
        w_transition: float = 0.6,
        w_trigger: float = 0.5,
        state_focal_gamma: float = 0.0,
    ):
        super().__init__()
        self.w_state = w_state
        self.w_transition_occurs = w_transition_occurs
        self.w_next_sector = w_next_sector
        self.w_spot = w_spot
        self.w_transition = w_transition
        self.w_trigger = w_trigger
        self.state_focal_gamma = float(state_focal_gamma)

        self.loss_state_fn = nn.CrossEntropyLoss(weight=state_weights)
        if state_weights is not None:
            self.register_buffer("state_weights", state_weights.clone().detach().float())
        else:
            self.register_buffer("state_weights", torch.ones(7, dtype=torch.float32))
        self.loss_trans_occurs_fn = nn.CrossEntropyLoss()
        self.loss_next_sector_fn = nn.CrossEntropyLoss(reduction="none")
        # unica adicao do V3: pesos por classe na head de spot
        self.loss_spot_fn = nn.CrossEntropyLoss(weight=spot_class_weights, reduction="none")
        self.loss_trans_fn = nn.CrossEntropyLoss()
        self.loss_trig_fn = nn.CrossEntropyLoss()

        if supervised_spot_mask is not None:
            self.register_buffer("supervised_spot_mask", supervised_spot_mask.clone().detach().float())
        else:
            self.register_buffer("supervised_spot_mask", torch.ones(53, dtype=torch.float32))

        if spot_class_weights is not None:
            self.register_buffer("spot_class_weights", spot_class_weights.clone().detach().float())
        else:
            self.register_buffer("spot_class_weights", torch.ones(53, dtype=torch.float32))

    def forward(
        self,
        outputs: Dict[str, torch.Tensor],
        targets: Dict[str, torch.Tensor],
        candidate_mask: Optional[torch.Tensor] = None,
    ) -> Dict[str, Any]:
        device = outputs["logits_state"].device
        batch_size = outputs["logits_state"].shape[0]

        # 1. State (todas as linhas)
        if self.state_focal_gamma > 0.0:
            import torch.nn.functional as F

            y_st = targets["positioning_state"]
            lp = F.log_softmax(outputs["logits_state"], dim=-1)
            ce = F.nll_loss(lp, y_st, reduction="none")
            pt = torch.exp(lp).gather(1, y_st.unsqueeze(1)).squeeze(1).clamp(min=1e-8, max=1.0)
            l_state = (self.state_weights[y_st] * ((1.0 - pt) ** self.state_focal_gamma) * ce).mean()
        else:
            l_state = self.loss_state_fn(outputs["logits_state"], targets["positioning_state"])

        # 2. Transition occurs (todas as linhas)
        l_trans_occurs = self.loss_trans_occurs_fn(
            outputs["logits_transition_occurs"], targets["sector_transition_occurs"]
        )

        # 3. Next sector (somente quando ha transicao e mask ativa)
        unreduced_ns = self.loss_next_sector_fn(outputs["logits_next_sector"], targets["next_sector"])
        ns_mask = (targets["sector_transition_occurs"] == 1) & (targets["next_sector_loss_mask"] > 0.5)
        ns_valid = int(torch.sum(ns_mask).item())
        if ns_valid > 0:
            l_next_sector = torch.sum(unreduced_ns * ns_mask.float()) / float(ns_valid)
        else:
            l_next_sector = torch.zeros((), device=device, requires_grad=True)

        # 4. Spot (mask propria; nao TRANSIT; alvo supervisionado; alvo na candidate_mask)
        spot_targets = targets["candidate_spot_idx"]
        unreduced_spot = self.loss_spot_fn(outputs["raw_logits_spot"], spot_targets)
        target_supervised = self.supervised_spot_mask[spot_targets] > 0.5
        spot_active = (
            (targets["spot_loss_mask"].float() > 0.5)
            & (targets["positioning_state"] != 0)
            & target_supervised
        )
        if candidate_mask is not None:
            batch_idx = torch.arange(batch_size, device=device)
            spot_active = spot_active & candidate_mask[batch_idx, spot_targets].bool()
        spot_valid = int(torch.sum(spot_active).item())
        if spot_valid > 0:
            weights_eff = self.spot_class_weights[spot_targets] * spot_active.float()
            l_spot = torch.sum(unreduced_spot * spot_active.float()) / float(spot_valid)
            effective_weight_sum = float(torch.sum(weights_eff).item())
        else:
            l_spot = torch.zeros((), device=device, requires_grad=True)
            effective_weight_sum = 0.0

        # 5. Transition (todas as linhas, INFERRED_DETERMINISTIC_RULE)
        l_trans = self.loss_trans_fn(outputs["logits_transition"], targets["transition"])

        # 6. Exit trigger (todas as linhas, INFERRED_DETERMINISTIC_RULE)
        l_trig = self.loss_trig_fn(outputs["logits_trigger"], targets["exit_trigger"])

        l_total = (
            self.w_state * l_state
            + self.w_transition_occurs * l_trans_occurs
            + self.w_next_sector * l_next_sector
            + self.w_spot * l_spot
            + self.w_transition * l_trans
            + self.w_trigger * l_trig
        )

        return {
            "loss_total": l_total,
            "loss_state": l_state,
            "loss_transition_occurs": l_trans_occurs,
            "loss_next_sector": l_next_sector,
            "loss_spot": l_spot,
            "loss_transition": l_trans,
            "loss_trigger": l_trig,
            "valid_next_sector_samples": ns_valid,
            "valid_spot_samples": spot_valid,
            "spot_effective_weight_sum": effective_weight_sum,
        }
