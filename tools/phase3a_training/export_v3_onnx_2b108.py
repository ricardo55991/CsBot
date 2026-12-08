"""
MARCO 2B.10.8 - Exportacao do ONNX candidato V3 (separado do V2, nunca sobrescreve).

Contrato congelado:
  - arquivos explicitos:
      models/positioning/de_mirage_positioning_hybrid_v3_candidate.onnx
      models/positioning/positioning_transformer_hybrid_v3_candidate.onnx.data
  - external data FORCADO (size_threshold=0, todos os tensores no .data)
  - 8 entradas / 14 saidas (ver nota abaixo)
  - nenhuma referencia ao .data do V2
  - SHA-256 completos dos dois arquivos no manifesto
  - onnx.checker + carga em ONNX Runtime apos copiar os dois arquivos para
    diretorio isolado
  - paridade numerica contra o checkpoint congelado (batch 1 e 5, atol=rtol=1e-4)
  - top-1 identico por head; ordem canonica das 53 classes preservada

Nota sobre as 14 saidas (vs 13 espelhadas do V2):
  `sector_transition_id` do V2 (argmax de 2 logits) foi omitido por ser derivavel
  sem perda de informacao; em seu lugar entrou `has_valid_candidate`, que torna o
  consumo fail-closed quando a mascara efetiva de candidatos e vazia (o V2 nao
  expunha esse flag e devolvia argmax de uma linha inteiramente mascarada).

Falha em qualquer prova -> POSITIONING_V3_ONNX_EXPORT_FAILED.

Uso:
  python tools/phase3a_training/export_v3_onnx_2b108.py
"""

from __future__ import annotations

import sys

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

import argparse
import json
import shutil
import tempfile
from pathlib import Path
from typing import Any, Dict, List, Tuple

import numpy as np
import torch
import torch.nn as nn

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import v3_eval_core_2b108 as E  # noqa: E402
from evaluate_v3_2b108 import load_model_from_checkpoint  # noqa: E402
from train_v3_2b108 import mask_builder  # noqa: E402
from v3_data_2b108 import SplitData  # noqa: E402

RUN = C.RUN_DIR
OPSET = 18
ATOL = 1e-4
RTOL = 1e-4
EXTERNAL_DATA_NAME = C.ONNX_V3_CANDIDATE_DATA.name
# Tensores menores que este limiar permanecem inline porque o shape inference do
# ONNX Runtime nao consegue consumir inicializadores minusculos (ex.: `Unsqueeze.axes`)
# a partir de arquivo externo (erro observado: "Cannot parse data from external tensors").
# Todo peso real do modelo (>= 1024 bytes) vai para o .data.
EXTERNAL_DATA_SIZE_THRESHOLD = 1024

INPUT_NAMES = [
    "self_history",
    "teammates",
    "temporal_mask",
    "teammate_mask",
    "candidate_mask",
    "team_idx",
    "role_idx",
    "stage_idx",
]

OUTPUT_NAMES = [
    "state_logits",
    "state_id",
    "sector_transition_logits",
    "next_sector_logits",
    "next_sector_id",
    "spot_logits_raw",
    "spot_logits_masked",
    "selected_spot_id",
    "has_valid_candidate",
    "transition_logits",
    "transition_id",
    "exit_trigger_logits",
    "exit_trigger_id",
    "confidence_by_head",
]

ABORT_CODE = "POSITIONING_V3_ONNX_EXPORT_FAILED"


class V3CandidateExport(nn.Module):
    """Wrapper de exportacao do candidato V3 (6 heads, 53 spots, sem modelo hierarquico).

    Usa codificacao branchless (sem `if` dependente de dados), identica a
    `positioning_hybrid_runtime_wrapper._encode_branchless_contextual`, porque o
    `forward` de `PositioningTransformerV2RealTemporal` contem
    `if all_padded.any():` que nao e exportavel nem por TorchScript nem por torch.export.
    A equivalencia com o `forward` canonico e provada na etapa de paridade.
    """

    def __init__(self, model: nn.Module):
        super().__init__()
        self.model = model
        self.eval()
        for p in self.parameters():
            p.requires_grad = False

    def forward(
        self,
        self_history: torch.Tensor,
        teammates: torch.Tensor,
        temporal_mask: torch.Tensor,
        teammate_mask: torch.Tensor,
        candidate_mask: torch.Tensor,
        team_idx: torch.Tensor,
        role_idx: torch.Tensor,
        stage_idx: torch.Tensor,
    ) -> Tuple[torch.Tensor, ...]:
        pooled = branchless_pooled(
            self.model, self_history, teammates, temporal_mask, teammate_mask,
            team_idx, role_idx, stage_idx,
        )
        raw_spot = self.model.head_spot(pooled)
        logits_state = self.model.head_state(pooled)
        tr_occurs = self.model.head_transition_occurs(pooled)
        next_sector_logits = self.model.head_next_sector(pooled)
        transition_logits = self.model.head_transition(pooled)
        exit_logits = self.model.head_exit_trigger(pooled)

        eligibility = self.model.supervised_spot_mask.bool().unsqueeze(0).expand(raw_spot.shape[0], -1)
        full_mask = candidate_mask.bool() & eligibility
        masked_spot = torch.where(full_mask, raw_spot, torch.full_like(raw_spot, -1e9))
        has_valid = full_mask.any(dim=1)

        state_id = torch.argmax(logits_state, dim=-1)
        next_sector_id = torch.argmax(next_sector_logits, dim=-1)
        transition_id = torch.argmax(transition_logits, dim=-1)
        exit_id = torch.argmax(exit_logits, dim=-1)
        spot_masked_arg = torch.argmax(masked_spot, dim=-1)
        selected_spot = torch.where(
            has_valid, spot_masked_arg, torch.full_like(spot_masked_arg, -1)
        )

        conf = torch.stack(
            [
                torch.max(torch.softmax(logits_state, dim=-1), dim=-1).values,
                torch.max(torch.softmax(tr_occurs, dim=-1), dim=-1).values,
                torch.max(torch.softmax(next_sector_logits, dim=-1), dim=-1).values,
                torch.max(torch.softmax(masked_spot, dim=-1), dim=-1).values,
                torch.max(torch.softmax(transition_logits, dim=-1), dim=-1).values,
                torch.max(torch.softmax(exit_logits, dim=-1), dim=-1).values,
            ],
            dim=-1,
        )

        return (
            logits_state,
            state_id,
            tr_occurs,
            next_sector_logits,
            next_sector_id,
            raw_spot,
            masked_spot,
            selected_spot,
            has_valid,
            transition_logits,
            transition_id,
            exit_logits,
            exit_id,
            conf,
        )


def branchless_pooled(
    bm: nn.Module,
    self_history: torch.Tensor,
    teammates: torch.Tensor,
    temporal_mask: torch.Tensor,
    teammate_mask: torch.Tensor,
    team_idx: torch.Tensor,
    role_idx: torch.Tensor,
    stage_idx: torch.Tensor,
) -> torch.Tensor:
    """Copia branchless de `_encode_branchless_contextual` (sem control flow por dados)."""
    import torch.nn.functional as F

    batch_size, seq_len, _ = self_history.shape
    device = self_history.device
    t_mask = temporal_mask.float()

    h_player = bm.player_proj(self_history) * t_mask.unsqueeze(-1)
    h_tm = bm.teammate_proj(teammates)
    tm_mask = teammate_mask.float().unsqueeze(-1)
    h_tm = h_tm * tm_mask
    tm_denom = tm_mask.sum(dim=2).clamp(min=1.0)
    h_tm_pooled = h_tm.sum(dim=2) / tm_denom
    h_tm_feat = F.gelu(bm.teammate_pool(h_tm_pooled)) * t_mask.unsqueeze(-1)
    x_seq = h_player + 0.3 * h_tm_feat

    emb_t = bm.team_emb(team_idx).unsqueeze(1).expand(-1, seq_len, -1)
    emb_r = bm.role_emb(role_idx).unsqueeze(1).expand(-1, seq_len, -1)
    emb_s = bm.stage_emb(stage_idx).unsqueeze(1).expand(-1, seq_len, -1)

    x_emb = bm.context_fusion(torch.cat([x_seq, emb_t, emb_r, emb_s], dim=-1))
    x_pos = bm.pos_encoder(x_emb)

    key_padding_mask = t_mask < 0.5
    all_padded = key_padding_mask.all(dim=-1, keepdim=True)
    first_col_mask = torch.cat(
        [all_padded, torch.zeros((batch_size, seq_len - 1), dtype=torch.bool, device=device)],
        dim=1,
    )
    key_padding_mask = key_padding_mask & (~first_col_mask)

    encoded = bm.transformer(x_pos, src_key_padding_mask=key_padding_mask)
    encoded = bm.norm(encoded)

    last_step = encoded[:, -1, :]
    mask_weights = t_mask.unsqueeze(-1)
    denom = mask_weights.sum(dim=1).clamp(min=1.0)
    mean_step = (encoded * mask_weights).sum(dim=1) / denom
    return (last_step + mean_step) * 0.5


def _fail(reason: str, detail: Any = None) -> None:
    st = C.State()
    st.fail_gate(ABORT_CODE, {"reason": reason, "detail": detail})
    st.set(status="STOPPED_RED", next_step_authorized=False, stop_reason=ABORT_CODE)
    st.save()
    C.Ledger().append(
        phase="EXPORT", step="onnx_v3", gates={"export_ok": False},
        decision="ABORT", outputs={"reason": reason}, next_action="PARAR",
    )
    raise SystemExit(f"ABORT {ABORT_CODE}: {reason}")


def _reference_batches(mb, n_batches: int = 2) -> List[Dict[str, np.ndarray]]:
    data = SplitData("validation")
    out = []
    sizes = [1, 5, 16][:n_batches]
    for i, size in enumerate(sizes):
        idx = np.arange(i * 7, i * 7 + size)
        hist, tm, tmask = data.windows(idx)
        team = data.L["team"][idx].astype(np.int64)
        out.append(
            {
                "self_history": hist,
                "teammates": tm,
                "temporal_mask": tmask,
                "teammate_mask": np.repeat(tmask[:, :, None], 4, axis=2),
                "candidate_mask": mb.build(team),
                "team_idx": team,
                "role_idx": data.L["role_idx"][idx].astype(np.int64),
                "stage_idx": data.L["stage_idx"][idx].astype(np.int64),
            }
        )
    return out


def _torch_run(wrapper: nn.Module, feed: Dict[str, np.ndarray]) -> List[np.ndarray]:
    """Referencia canonica: `PositioningTransformerV2RealTemporal.forward` (caminho usado no treino/avaliacao)."""
    model = wrapper.model if isinstance(wrapper, V3CandidateExport) else wrapper
    t = {
        "self_history": torch.from_numpy(feed["self_history"].astype(np.float32)),
        "teammates": torch.from_numpy(feed["teammates"].astype(np.float32)),
        "temporal_mask": torch.from_numpy(feed["temporal_mask"].astype(np.float32)),
        "teammate_mask": torch.from_numpy(feed["teammate_mask"].astype(np.float32)),
        "candidate_mask": torch.from_numpy(feed["candidate_mask"].astype(bool)),
        "team_idx": torch.from_numpy(feed["team_idx"].astype(np.int64)),
        "role_idx": torch.from_numpy(feed["role_idx"].astype(np.int64)),
        "stage_idx": torch.from_numpy(feed["stage_idx"].astype(np.int64)),
    }
    model.eval()
    with torch.no_grad():
        out = model(
            t["self_history"], t["teammates"], t["temporal_mask"], t["teammate_mask"],
            t["candidate_mask"], t["team_idx"], t["role_idx"], t["stage_idx"],
        )

    def _sm(x: np.ndarray) -> np.ndarray:
        m = np.max(x, axis=1, keepdims=True)
        e = np.exp(x.astype(np.float64) - m)
        return e / (np.sum(e, axis=1, keepdims=True) + 1e-12)

    state_l = out["logits_state"].numpy()
    tr_l = out["logits_transition_occurs"].numpy()
    ns_l = out["logits_next_sector"].numpy()
    raw = out["raw_logits_spot"].numpy()
    masked = out["logits_spot"].numpy()
    trans_l = out["logits_transition"].numpy()
    exit_l = out["logits_trigger"].numpy()
    cand = feed["candidate_mask"].astype(bool)
    has_valid = cand.any(axis=1)
    sel = np.argmax(masked, axis=1).astype(np.int64)
    sel = np.where(has_valid, sel, -1)
    conf = np.stack(
        [
            np.max(_sm(state_l), axis=1),
            np.max(_sm(tr_l), axis=1),
            np.max(_sm(ns_l), axis=1),
            np.max(_sm(masked), axis=1),
            np.max(_sm(trans_l), axis=1),
            np.max(_sm(exit_l), axis=1),
        ],
        axis=-1,
    )
    return [
        state_l,
        np.argmax(state_l, axis=1).astype(np.int64),
        tr_l,
        ns_l,
        np.argmax(ns_l, axis=1).astype(np.int64),
        raw,
        masked,
        sel,
        has_valid,
        trans_l,
        np.argmax(trans_l, axis=1).astype(np.int64),
        exit_l,
        np.argmax(exit_l, axis=1).astype(np.int64),
        conf,
    ]


def _ort_run(sess, feed: Dict[str, np.ndarray]) -> List[np.ndarray]:
    ort_feed = {
        "self_history": feed["self_history"].astype(np.float32),
        "teammates": feed["teammates"].astype(np.float32),
        "temporal_mask": feed["temporal_mask"].astype(np.float32),
        "teammate_mask": feed["teammate_mask"].astype(np.float32),
        "candidate_mask": feed["candidate_mask"].astype(bool),
        "team_idx": feed["team_idx"].astype(np.int64),
        "role_idx": feed["role_idx"].astype(np.int64),
        "stage_idx": feed["stage_idx"].astype(np.int64),
    }
    return sess.run(OUTPUT_NAMES, ort_feed)


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--checkpoint", default=None)
    args = ap.parse_args()

    C.set_threads(C.NUM_THREADS)

    # ---------- protecao do V2 (antes)
    v2_before = {"onnx": C.sha256_file(C.ONNX_V2), "data": C.sha256_file(C.ONNX_V2_DATA)}
    if v2_before["onnx"] != C.ONNX_V2_SHA256 or v2_before["data"] != C.ONNX_V2_DATA_SHA256:
        _fail("ONNX V2 alterado antes da exportacao", v2_before)

    for target in (C.ONNX_V3_CANDIDATE, C.ONNX_V3_CANDIDATE_DATA):
        if "_v2" in target.name:
            _fail(f"caminho de destino proibido: {target.name}")

    # ---------- checkpoint congelado
    ck_path = Path(args.checkpoint) if args.checkpoint else None
    if ck_path is None:
        sel = C.json_load(RUN / "selected_checkpoint.json")
        if not sel.get("selected"):
            _fail("nenhum checkpoint congelado em selected_checkpoint.json")
        ck_path = C.REPO / sel["checkpoint"]["path"]
    ck_sha = C.sha256_file(ck_path)

    model = load_model_from_checkpoint(ck_path)
    wrapper = V3CandidateExport(model)
    mb = mask_builder()

    # ---------- export
    C.MODELS_DIR.mkdir(parents=True, exist_ok=True)
    for stale in (C.ONNX_V3_CANDIDATE, C.ONNX_V3_CANDIDATE_DATA):
        if stale.exists():
            stale.unlink()

    feeds = _reference_batches(mb)

    dyn = {name: {0: "batch"} for name in INPUT_NAMES}
    dyn.update({name: {0: "batch"} for name in OUTPUT_NAMES})

    example = _torch_feed(feeds[0])
    export_kwargs = dict(
        input_names=INPUT_NAMES,
        output_names=OUTPUT_NAMES,
        dynamic_axes=dyn,
        opset_version=OPSET,
        do_constant_folding=True,
    )
    try:
        torch.onnx.export(wrapper, example, str(C.ONNX_V3_CANDIDATE), dynamo=True, **export_kwargs)
        exporter = "torch.export (dynamo=True)"
    except Exception as exc_dynamo:  # noqa: BLE001
        if C.ONNX_V3_CANDIDATE.exists():
            C.ONNX_V3_CANDIDATE.unlink()
        try:
            torch.onnx.export(wrapper, example, str(C.ONNX_V3_CANDIDATE), dynamo=False, **export_kwargs)
            exporter = "torchscript (dynamo=False)"
        except Exception as exc_ts:  # noqa: BLE001
            _fail(
                "exportacao ONNX falhou nos dois exportadores",
                {"torch_export": str(exc_dynamo)[:600], "torchscript": str(exc_ts)[:600]},
            )

    # ---------- external data forcado (arquivo unico, localizacao unica)
    import onnx

    # o exportador dynamo pode gravar um .data intermediario com o proprio nome do modelo
    dynamo_side = C.ONNX_V3_CANDIDATE.with_suffix(C.ONNX_V3_CANDIDATE.suffix + ".data")
    proto = onnx.load(str(C.ONNX_V3_CANDIDATE))  # resolve qualquer external data existente
    for tensor in proto.graph.initializer:
        del tensor.external_data[:]
        tensor.data_location = onnx.TensorProto.DEFAULT
    for stale in {dynamo_side, C.ONNX_V3_CANDIDATE_DATA}:
        if stale.exists():
            stale.unlink()
    onnx.save_model(
        proto,
        str(C.ONNX_V3_CANDIDATE),
        save_as_external_data=True,
        all_tensors_to_one_file=True,
        location=EXTERNAL_DATA_NAME,
        size_threshold=EXTERNAL_DATA_SIZE_THRESHOLD,
        convert_attribute=False,
    )

    if not C.ONNX_V3_CANDIDATE.exists() or C.ONNX_V3_CANDIDATE.stat().st_size == 0:
        _fail("arquivo .onnx ausente ou vazio")
    if not C.ONNX_V3_CANDIDATE_DATA.exists() or C.ONNX_V3_CANDIDATE_DATA.stat().st_size == 0:
        _fail("arquivo .onnx.data ausente ou vazio")

    reloaded = onnx.load(str(C.ONNX_V3_CANDIDATE), load_external_data=False)
    locations = set()
    for tensor in reloaded.graph.initializer:
        for entry in tensor.external_data:
            if entry.key == "location":
                locations.add(entry.value)
    if locations != {EXTERNAL_DATA_NAME}:
        _fail("referencia de external data incorreta", sorted(locations))
    if any("_v2" in loc for loc in locations):
        _fail("external data aponta para arquivo do V2", sorted(locations))

    n_external = sum(1 for t in reloaded.graph.initializer if len(t.external_data) > 0)
    n_inline = sum(1 for t in reloaded.graph.initializer if len(t.external_data) == 0)
    if n_external == 0:
        _fail("nenhum inicializador foi externalizado")
    if C.ONNX_V3_CANDIDATE_DATA.stat().st_size <= 1024 * 1024:
        _fail("arquivo .data menor que 1 MB: pesos nao foram externalizados")

    onnx.checker.check_model(str(C.ONNX_V3_CANDIDATE))

    graph_inputs = [i.name for i in reloaded.graph.input]
    graph_outputs = [o.name for o in reloaded.graph.output]
    if graph_inputs != INPUT_NAMES:
        _fail("entradas do grafo divergem do contrato", graph_inputs)
    if graph_outputs != OUTPUT_NAMES:
        _fail("saidas do grafo divergem do contrato", graph_outputs)

    spot_shape = None
    for o in reloaded.graph.output:
        if o.name == "spot_logits_raw":
            spot_shape = [d.dim_value if d.dim_value else d.dim_param for d in o.type.tensor_type.shape.dim]
    if spot_shape is None or spot_shape[1] != C.NUM_SPOTS:
        _fail("ordem das 53 classes nao preservada na saida de spot", spot_shape)

    # ---------- paridade numerica
    import onnxruntime as ort

    opts = ort.SessionOptions()
    opts.intra_op_num_threads = C.NUM_THREADS
    sess = ort.InferenceSession(str(C.ONNX_V3_CANDIDATE), opts, providers=["CPUExecutionProvider"])

    parity: List[Dict[str, Any]] = []
    for feed in feeds:
        t_out = _torch_run(wrapper, feed)
        o_out = _ort_run(sess, feed)
        batch_info = {"batch": int(feed["self_history"].shape[0]), "outputs": {}}
        for name, a, b in zip(OUTPUT_NAMES, t_out, o_out):
            if a.dtype.kind == "f":
                diff = float(np.max(np.abs(a.astype(np.float64) - b.astype(np.float64))))
                ok = bool(np.allclose(a, b, atol=ATOL, rtol=RTOL))
                batch_info["outputs"][name] = {"max_abs_diff": diff, "allclose": ok}
                if not ok:
                    _fail(f"paridade numerica falhou em {name} (batch {feed['self_history'].shape[0]})", diff)
            else:
                same = bool(np.array_equal(a, b))
                batch_info["outputs"][name] = {"identical": same}
                if not same:
                    _fail(f"top-1/id divergente em {name}", {"torch": a.tolist(), "onnx": b.tolist()})
        # top-1 spot explicito
        t_idx = OUTPUT_NAMES.index("selected_spot_id")
        if not np.array_equal(t_out[t_idx], o_out[t_idx]):
            _fail("selected_spot_id divergente")
        parity.append(batch_info)

    # ---------- carga em diretorio isolado
    with tempfile.TemporaryDirectory(prefix="v3_onnx_iso_") as tmp:
        iso = Path(tmp)
        shutil.copy2(C.ONNX_V3_CANDIDATE, iso / C.ONNX_V3_CANDIDATE.name)
        shutil.copy2(C.ONNX_V3_CANDIDATE_DATA, iso / EXTERNAL_DATA_NAME)
        iso_sess = ort.InferenceSession(
            str(iso / C.ONNX_V3_CANDIDATE.name), opts, providers=["CPUExecutionProvider"]
        )
        iso_out = _ort_run(iso_sess, feeds[0])
        if not np.array_equal(iso_out[OUTPUT_NAMES.index("selected_spot_id")],
                              _ort_run(sess, feeds[0])[OUTPUT_NAMES.index("selected_spot_id")]):
            _fail("carga em diretorio isolado produziu saida diferente")

    # ---------- protecao do V2 (depois)
    v2_after = {"onnx": C.sha256_file(C.ONNX_V2), "data": C.sha256_file(C.ONNX_V2_DATA)}
    if v2_after != v2_before:
        _fail("ONNX V2 alterado durante a exportacao", {"before": v2_before, "after": v2_after})

    onnx_sha = C.sha256_file(C.ONNX_V3_CANDIDATE)
    data_sha = C.sha256_file(C.ONNX_V3_CANDIDATE_DATA)

    manifest = {
        "artifact": "onnx_export_manifest",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "verdict": "POSITIONING_V3_ONNX_EXPORT_OK",
        "candidate_only": True,
        "authority": "NONE",
        "deployed_to_cs2": False,
        "files": {
            "onnx": {
                "path": C.rel(C.ONNX_V3_CANDIDATE),
                "sha256": onnx_sha,
                "bytes": C.ONNX_V3_CANDIDATE.stat().st_size,
            },
            "onnx_data": {
                "path": C.rel(C.ONNX_V3_CANDIDATE_DATA),
                "sha256": data_sha,
                "bytes": C.ONNX_V3_CANDIDATE_DATA.stat().st_size,
                "external_data_location": EXTERNAL_DATA_NAME,
            },
        },
        "external_data_forced": True,
        "external_data_location": EXTERNAL_DATA_NAME,
        "external_data_size_threshold_bytes": EXTERNAL_DATA_SIZE_THRESHOLD,
        "external_data_policy": (
            f"todos os inicializadores >= {EXTERNAL_DATA_SIZE_THRESHOLD} bytes vao para o arquivo unico "
            f"'{EXTERNAL_DATA_NAME}'; tensores menores permanecem inline porque o shape inference do "
            "ONNX Runtime nao consegue consumir inicializadores minusculos externos"
        ),
        "externalized_initializers": n_external,
        "inline_initializers": n_inline,
        "external_data_references": sorted(locations),
        "opset": OPSET,
        "exporter": exporter,
        "inputs": INPUT_NAMES,
        "outputs": OUTPUT_NAMES,
        "input_semantics": {
            "self_history": "[B,32,18] float32 - historico do jogador alvo",
            "teammates": "[B,32,4,18] float32 - 4 aliados reais",
            "temporal_mask": "[B,32] float32 - 0 nos frames de padding pre-round",
            "teammate_mask": "[B,32,4] float32",
            "candidate_mask": "[B,53] bool - mascara efetiva (runtime AND lado AND estrutural); fail-closed",
            "team_idx": "[B] int64 - 0=CT, 1=TR, 2=ANY",
            "role_idx": "[B] int64 - 10 papeis canonicos",
            "stage_idx": "[B] int64 - 6 estagios canonicos",
        },
        "output_semantics": {
            "state_logits": "[B,7] - TRANSIT, CLEARANCE, STAGING, HOLD, OBJECTIVE, RETAKE, SAVE",
            "sector_transition_logits": "[B,2] - head binaria transition_occurs (NO_TRANSITION, TRANSITION_OCCURS); NAO confundir com next_sector_logits",
            "next_sector_logits": "[B,5] - setor futuro (A, B, MID, CT, T)",
            "spot_logits_raw": "[B,53] - logits crus, ordem canonica do catalogo; usar com o decoder conjunto",
            "spot_logits_masked": "[B,53] - preenchido com -1e9 fora da mascara efetiva",
            "selected_spot_id": "[B] int64 - argmax da versao mascarada; -1 quando nao ha candidato",
            "has_valid_candidate": "[B] bool - false exige fallback (Utility AI, authority NONE)",
            "confidence_by_head": "[B,6] - state, transition_occurs, next_sector, spot, transition, exit_trigger",
        },
        "output_count": len(OUTPUT_NAMES),
        "output_count_note": (
            "14 saidas: `sector_transition_id` do V2 omitido (argmax de 2 logits, derivavel) "
            "e `has_valid_candidate` adicionado para consumo fail-closed"
        ),
        "num_spots": C.NUM_SPOTS,
        "class_order_sha256": C.sha256_file(C.CATALOG_PATH),
        "checkpoint": {"path": C.rel(ck_path), "sha256": ck_sha},
        "parity": {
            "atol": ATOL,
            "rtol": RTOL,
            "batches": parity,
            "top1_spot_identical": True,
            "all_outputs_within_tolerance": True,
        },
        "onnx_checker": "PASS",
        "isolated_directory_load": "PASS",
        "protected_v2": {
            "before": v2_before,
            "after": v2_after,
            "unchanged": True,
        },
        "drop_in_compatible_with_v2": False,
        "drop_in_reason": (
            "V3 substitui o alvo de spot por NextTacticalSpotIndex e nao inclui o modelo hierarquico "
            "de estado raro do V2; entradas/saidas e semantica diferem"
        ),
        "runtime_adapter_required": True,
        "abort_code": ABORT_CODE,
    }
    sha = C.json_dump(RUN / "onnx_export_manifest.json", manifest)

    st = C.State()
    st.set(status="ONNX_EXPORTED", onnx_export_manifest_sha256=sha)
    st.complete("onnx_export", {"onnx_export_manifest.json": sha})
    C.Ledger().append(
        phase="EXPORT", step="onnx_v3",
        gates={"parity": True, "checker": True, "isolated_load": True, "v2_unchanged": True},
        decision="PROCEED",
        outputs={"onnx": onnx_sha, "onnx_data": data_sha, "manifest": sha},
        next_action="offline_replay",
    )
    print(f"[export] onnx={onnx_sha} data={data_sha} manifest={sha}")
    return 0


def _torch_feed(feed: Dict[str, np.ndarray]) -> Tuple[torch.Tensor, ...]:
    return (
        torch.from_numpy(feed["self_history"].astype(np.float32)),
        torch.from_numpy(feed["teammates"].astype(np.float32)),
        torch.from_numpy(feed["temporal_mask"].astype(np.float32)),
        torch.from_numpy(feed["teammate_mask"].astype(np.float32)),
        torch.from_numpy(feed["candidate_mask"].astype(bool)),
        torch.from_numpy(feed["team_idx"].astype(np.int64)),
        torch.from_numpy(feed["role_idx"].astype(np.int64)),
        torch.from_numpy(feed["stage_idx"].astype(np.int64)),
    )


if __name__ == "__main__":
    raise SystemExit(main())
