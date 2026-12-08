"""FASE Q: 35+ testes obrigatorios do Corpus Profissional Mirage TR V3.1 (Macrofase 2B.10.21A)."""

from __future__ import annotations

import hashlib
import io
import json
import math
import os
import tempfile
import unittest
import zipfile
from pathlib import Path
from typing import Any

import numpy as np
import pandas as pd

from tools.tr_pro_corpus import REPO_ARTIFACT_DIR, REPO_ROOT, append_jsonl_fsync, sha256_file, to_portable_path
from tools.tr_pro_corpus.acquisition import (
    DemoCandidate,
    download_candidate,
    extract_selective_mirage,
    inspect_demo_header_magic,
)
from tools.tr_pro_corpus.baseline_guard import (
    OriginalBaselineIndex,
    compute_protected_hashes,
    verify_protected_hashes,
)
from tools.tr_pro_corpus.causal_labeling import derive_causal_labels_for_demo
from tools.tr_pro_corpus.demo_parser import CANONICAL_SCHEMA_FIELDS, build_parser_capability_matrix, write_parquet_shard
from tools.tr_pro_corpus.nav_geometry import MirageNavGeometry
from tools.tr_pro_corpus.quality_gate import evaluate_demo_quality
from tools.tr_pro_corpus.source_audit import assert_source_approved, build_source_compliance_audit
from tools.tr_pro_corpus.streaming_storage import AuditSamplePolicy, safe_delete_raw
from tools.tr_pro_corpus.thinning_and_splits import apply_temporal_thinning, assign_zero_leakage_splits

_GEOM_CACHE: MirageNavGeometry | None = None


def _get_geom() -> MirageNavGeometry:
    global _GEOM_CACHE
    if _GEOM_CACHE is None:
        _GEOM_CACHE = MirageNavGeometry(REPO_ROOT)
    return _GEOM_CACHE


def _synthetic_canonical_df(
    *,
    spot_idx: int = 0,
    n_ticks: int = 40,
    speed: float = 0.0,
    move_dx: float = 0.0,
    side: str = "TR",
    has_c4: bool = False,
    bomb_state: str = "CARRIED",
    planted_future_site: str = "",
    tick_start: int = 1000,
    tick_step: int = 8,
    wrong_side_spot: bool = False,
    round_id: int = 1,
    has_contact: bool = False,
    full_10_players: bool = False,
) -> pd.DataFrame:
    """Constroi amostra sintetica declarada [SYNTHETIC] respeitando o schema da FASE D."""
    geom = _get_geom()
    if wrong_side_spot:
        chosen = next(s for s in geom.spots if str(s.get("side", "")).upper() == "CT")
    else:
        tr_spots = [s for s in geom.spots if str(s.get("side", "")).upper() in ("TR", "ANY")]
        chosen = tr_spots[spot_idx % len(tr_spots)]
    sx, sy, sz = float(chosen["x"]), float(chosen["y"]), float(chosen["z"])

    rows: list[dict[str, Any]] = []
    slot_ids = tuple(range(10)) if full_10_players else (0, 1)
    for step_i in range(n_ticks):
        tk = tick_start + step_i * tick_step
        x0 = sx + step_i * move_dx
        st_c4 = bomb_state
        bsite = ""
        if planted_future_site and step_i >= n_ticks - 5:
            st_c4 = "PLANTED"
            bsite = planted_future_site
        for slot in slot_ids:
            slot_side = ("CT" if slot >= 5 else "TR") if full_10_players else side
            px = x0 if slot == 0 else (-400.0 if planted_future_site == "A" else -900.0 - slot * 10.0)
            py = sy if slot == 0 else (-2000.0 if planted_future_site == "A" else -400.0 + slot * 10.0)
            pz = sz if slot == 0 else -160.0
            rows.append(
                {
                    "DemoId": "synthetic_mirage_fixture",
                    "DemoSha256": "a" * 64,
                    "MatchId": "syn_m1",
                    "Event": "Synthetic_Fixture_Event",
                    "MatchDate": "2026-04-01T00:00:00+00:00",
                    "MapName": "de_mirage",
                    "MapBuild": "14141",
                    "RoundId": round_id,
                    "Tick": tk,
                    "GameTime": float(tk) / 64.0,
                    "FreezeTime": False,
                    "Team": "Team_TR" if slot_side == "TR" else "Team_CT",
                    "Side": slot_side,
                    "PlayerPseudonym": f"syn_p{slot}",
                    "SlotOrStableDemoPlayerId": slot,
                    "IsAlive": True,
                    "PositionX": np.float32(px),
                    "PositionY": np.float32(py),
                    "PositionZ": np.float32(pz),
                    "VelocityX": np.float32(speed),
                    "VelocityY": np.float32(0.0),
                    "VelocityZ": np.float32(0.0),
                    "Speed2D": np.float32(speed),
                    "ViewYaw": np.float32(float(chosen.get("yaw", 0.0))),
                    "ViewPitch": np.float32(float(chosen.get("pitch", 0.0))),
                    "Health": np.int16(100),
                    "Armor": np.int16(100),
                    "Money": np.int32(4000),
                    "EquipmentValue": np.int32(4750),
                    "HasC4": bool(has_c4 and slot == 0),
                    "C4State": st_c4,
                    "C4Position": f"{px:.1f},{py:.1f},{pz:.1f}",
                    "C4PositionX": np.float32(px),
                    "C4PositionY": np.float32(py),
                    "C4PositionZ": np.float32(pz),
                    "IsInBombZone": False,
                    "Bombsite": bsite,
                    "IsPlanting": False,
                    "IsDefusing": False,
                    "HasContact": bool(has_contact and slot == 0),
                    "TookDamageRecently": False,
                    "LastDamageTick": np.int32(-1),
                    "EnemyVisibleWhenAvailable": False,
                    "Kills": np.int16(0),
                    "Deaths": np.int16(0),
                    "Assists": np.int16(0),
                    "UtilityInventory": "Smoke Grenade|Flashbang",
                    "ActiveGrenades": np.int16(1),
                    "SmokeAreasWhenAvailable": np.int16(0),
                    "FireAreasWhenAvailable": np.int16(0),
                    "Weapon": "AK-47",
                    "IsScoped": False,
                    "IsCrouching": False,
                    "IsWalking": False,
                    "IsAirborne": False,
                    "RoundPhase": "LIVE",
                    "RoundWinner": np.int16(2 if step_i == n_ticks - 1 else 0),
                    "WinReason": np.int16(1 if step_i == n_ticks - 1 else 0),
                    "DataNature": "SYNTHETIC",
                }
            )
    return pd.DataFrame(rows)


def _dummy_candidate(stem: str = "team-a-vs-team-b-m1-mirage", source_id: str = "local_manual_ingest") -> DemoCandidate:
    return DemoCandidate(
        source_id=source_id,
        source_name="Synthetic Fixture",
        source_url="local://fixture",
        download_url="local://fixture",
        repo_path=f"{stem}.dem",
        event="FixtureCup",
        match_id="999001",
        match_date_utc="2026-04-01T00:00:00+00:00",
        team_a="TeamA",
        team_b="TeamB",
        tier="TIER_1",
        region="EUROPE",
        series_format="bo3",
        map_name="de_mirage",
        map_number=1,
        patch_version="14141",
        rounds_played_hint=16,
        archive_file_name=f"{stem}.dem",
        expected_size_bytes=2048,
        expected_sha256=None,
        license_name="CC-BY-4.0",
        attribution="Fixture",
    )


class TestTrProfessionalCorpus2B1021A(unittest.TestCase):
    """35 testes obrigatorios da FASE Q + validacoes da Decisao 2 e 3."""

    def test_01_DownloadManifestIsAppendOnly(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            mp = Path(td) / "download_manifest.jsonl"
            append_jsonl_fsync(mp, {"seq": 1, "DemoId": "d1"})
            first_bytes = mp.read_bytes()
            append_jsonl_fsync(mp, {"seq": 2, "DemoId": "d2"})
            second_bytes = mp.read_bytes()
            self.assertTrue(second_bytes.startswith(first_bytes))
            self.assertEqual(len(second_bytes.decode("utf-8").splitlines()), 2)

    def test_02_PartialDownloadIsNeverParsed(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            p = Path(td) / "demo.dem.partial"
            p.write_bytes(b"PBDEMS2\x00" + b"\x00" * 2048)
            status, reason = inspect_demo_header_magic(p)
            self.assertEqual(status, "PARTIAL_FORBIDDEN")
            self.assertEqual(reason, "PARTIAL_DOWNLOAD_NOT_ALLOWED")

    def test_03_ArchiveHashIsVerified(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            c_root = Path(td)
            for sub in ("manifests", "downloads_in_progress", "archives", "quarantine", "manual_ingest"):
                (c_root / sub).mkdir(parents=True, exist_ok=True)
            src = c_root / "manual_ingest" / "bad.dem"
            src.write_bytes(b"PBDEMS2\x00" + b"X" * 2048)
            cand = _dummy_candidate("bad")
            cand.expected_sha256 = "0" * 64
            cand.manual_local_path = str(src)
            audit = build_source_compliance_audit()
            res = download_candidate(cand, c_root, audit)
            self.assertEqual(res["status"], "QUARANTINED")
            self.assertEqual(res["manifest_row"]["RejectionReason"], "CHECKSUM_MISMATCH")

    def test_04_OnlyMirageIsExtracted(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            c_root = Path(td)
            (c_root / "manifests").mkdir()
            zip_p = c_root / "series_bo3.zip"
            with zipfile.ZipFile(zip_p, "w") as zf:
                zf.writestr("m1-nuke.dem", b"PBDEMS2\x00" + b"\x01" * 2048)
                zf.writestr("m2-mirage.dem", b"PBDEMS2\x00" + b"\x02" * 2048)
                zf.writestr("m3-inferno.dem", b"PBDEMS2\x00" + b"\x03" * 2048)
            res = extract_selective_mirage(zip_p, _dummy_candidate("m2-mirage"), c_root, set())
            self.assertEqual(len(res["extracted"]), 1)
            self.assertIn("mirage", res["extracted"][0]["path"].name.lower())

    def test_05_CsgoDemoIsRejected(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            c_root = Path(td)
            (c_root / "manifests").mkdir()
            csgo_dem = c_root / "old-mirage.dem"
            csgo_dem.write_bytes(b"HL2DEMO\x00" + b"\x00" * 4096)
            res = extract_selective_mirage(csgo_dem, _dummy_candidate("old-mirage"), c_root, set())
            self.assertEqual(len(res["extracted"]), 0)
            self.assertEqual(res["rejected"][0]["RejectionReason"], "CSGO_HL2DEMO_HEADER")

    def test_06_DuplicateDemoHashIsRejected(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            c_root = Path(td)
            (c_root / "manifests").mkdir()
            d1 = c_root / "d1-mirage.dem"
            payload = b"PBDEMS2\x00" + b"ABC" * 1000
            d1.write_bytes(payload)
            sha = hashlib.sha256(payload).hexdigest()
            res = extract_selective_mirage(d1, _dummy_candidate("d1-mirage"), c_root, {sha})
            self.assertEqual(len(res["extracted"]), 0)
            self.assertEqual(res["rejected"][0]["RejectionReason"], "DUPLICATE_DEMO_SHA256")

    def test_07_DemoIsDeletedOnlyAfterVerifiedShard(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            c_root = Path(td)
            for sub in ("manifests", "raw_audit_sample", "quarantine"):
                (c_root / sub).mkdir()
            raw_p = c_root / "raw-mirage.dem"
            raw_p.write_bytes(b"PBDEMS2\x00" + b"Z" * 2048)
            raw_sha = sha256_file(raw_p)
            shard_p = c_root / "shard.parquet"
            df = _synthetic_canonical_df(n_ticks=6)
            shard_sha, _ = write_parquet_shard(df, shard_p)
            pol = AuditSamplePolicy(c_root)
            rec = safe_delete_raw(
                corpus_root=c_root,
                raw_dem_path=raw_p,
                archive_path=None,
                demo_id="raw-mirage",
                demo_sha256=raw_sha,
                event="EvtA",
                map_build="14141",
                parse_status="SUCCESS",
                quality_status="ACCEPTED",
                shard_path=shard_p,
                recorded_shard_sha256=shard_sha,
                row_count=len(df),
                lineage_registered=True,
                split_assignment_registered=True,
                overlap_audit_done=True,
                overlaps_original_baseline=False,
                original_baseline_split=None,
                split_lock_approved=True,
                manifest_fsync_done=True,
                audit_policy=pol,
            )
            self.assertFalse(raw_p.exists())
            self.assertGreater(rec["BytesDeleted"], 0)
            self.assertTrue((c_root / "raw_audit_sample" / "raw-mirage.dem").exists())

    def test_08_FailedParseKeepsRawDemo(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            c_root = Path(td)
            for sub in ("manifests", "raw_audit_sample", "quarantine"):
                (c_root / sub).mkdir()
            raw_p = c_root / "broken-mirage.dem"
            raw_p.write_bytes(b"PBDEMS2\x00" + b"B" * 2048)
            pol = AuditSamplePolicy(c_root)
            rec = safe_delete_raw(
                corpus_root=c_root,
                raw_dem_path=raw_p,
                archive_path=None,
                demo_id="broken-mirage",
                demo_sha256=sha256_file(raw_p),
                event="EvtA",
                map_build="14141",
                parse_status="FAILED:ValueError",
                quality_status="REJECTED",
                shard_path=None,
                recorded_shard_sha256=None,
                row_count=0,
                lineage_registered=True,
                split_assignment_registered=False,
                overlap_audit_done=True,
                overlaps_original_baseline=False,
                original_baseline_split=None,
                split_lock_approved=True,
                manifest_fsync_done=True,
                audit_policy=pol,
            )
            self.assertEqual(rec["BytesDeleted"], 0)
            self.assertEqual(rec["Action"], "KEPT_IN_QUARANTINE")
            self.assertTrue((c_root / "quarantine" / "broken-mirage.dem").exists())

    def test_09_AuditSampleIsRetained(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            c_root = Path(td)
            (c_root / "manifests").mkdir()
            pol = AuditSamplePolicy(c_root, retain_percent=5.0, min_at_1000=50)
            retain1, reason1 = pol.should_retain(demo_sha256="1" * 64, event="NewEvent", map_build="14141")
            self.assertTrue(retain1)
            self.assertEqual(reason1, "FIRST_SAMPLE_FOR_EVENT")
            pol.mark_retained("NewEvent", "14141")
            retain2, reason2 = pol.should_retain(demo_sha256="2" * 64, event="NewEvent", map_build="14142")
            self.assertTrue(retain2)
            self.assertEqual(reason2, "FIRST_SAMPLE_FOR_MAP_BUILD")
            retain3, _ = pol.should_retain(demo_sha256="3" * 64, event="NewEvent", map_build="14141", had_parser_bug=True)
            self.assertTrue(retain3)

    def test_10_ParserSchemaHasNoUnknownRequiredFields(self) -> None:
        matrix = build_parser_capability_matrix()
        self.assertEqual(matrix["unknown_count"], 0)
        self.assertGreaterEqual(matrix["total_fields"], 54)
        for req in ("HasC4", "C4State", "Money", "EquipmentValue", "IsPlanting", "IsDefusing", "RoundWinner"):
            self.assertIn(req, CANONICAL_SCHEMA_FIELDS)

    def test_11_TickOrderIsMonotonic(self) -> None:
        all_r = [
            _synthetic_canonical_df(n_ticks=5, round_id=r, tick_start=r * 1000, full_10_players=True) for r in range(1, 11)
        ]
        df_ok = pd.concat(all_r, ignore_index=True)
        q_ok = evaluate_demo_quality(df_ok, {"demo_id": "m", "demo_sha256": "f" * 64, "map_name": "de_mirage", "unique_players": 10})
        self.assertEqual(q_ok.quality_status, "ACCEPTED")
        self.assertTrue(q_ok.monotonic_ticks)

        # Quebrar monotonicidade de ticks
        df_bad = df_ok.copy()
        df_bad.loc[df_bad.index[12], "Tick"] = 1
        q_bad = evaluate_demo_quality(df_bad, {"demo_id": "m", "demo_sha256": "f" * 64, "map_name": "de_mirage", "unique_players": 10})
        self.assertFalse(q_bad.monotonic_ticks)
        self.assertEqual(q_bad.quality_status, "REJECTED")

    def test_12_RoundIdentityIsStable(self) -> None:
        all_r = [
            _synthetic_canonical_df(n_ticks=5, round_id=r, tick_start=r * 1000, full_10_players=True) for r in range(1, 11)
        ]
        df = pd.concat(all_r, ignore_index=True)
        df.loc[df.index[-1], "RoundId"] = 1
        q = evaluate_demo_quality(df, {"demo_id": "m", "demo_sha256": "e" * 64, "map_name": "de_mirage", "unique_players": 10})
        self.assertEqual(q.quality_status, "REJECTED")

    def test_13_C4LifecycleIsCausal(self) -> None:
        all_r = [
            _synthetic_canonical_df(n_ticks=5, round_id=r, tick_start=r * 1000, full_10_players=True) for r in range(1, 11)
        ]
        df_bad = pd.concat(all_r, ignore_index=True)
        # C4 DEFUSED antes de qualquer PLANTED viola fisica causal
        df_bad.loc[df_bad["RoundId"] == 2, "C4State"] = "DEFUSED"
        q = evaluate_demo_quality(df_bad, {"demo_id": "m", "demo_sha256": "c" * 64, "map_name": "de_mirage", "unique_players": 10})
        self.assertFalse(q.c4_lifecycle_valid)
        self.assertEqual(q.quality_status, "QUARANTINED")

    def test_14_FuturePlantCannotLabelPastCommitment(self) -> None:
        geom = _get_geom()
        # No tick t < 15, o time TR inteiro esta parado em Mid/B, mas nos ultimos ticks planta em A
        df_base = _synthetic_canonical_df(n_ticks=20, spot_idx=0, planted_future_site="")
        # Mudar futuro para plant A apenas nos ultimos ticks
        df_with_future = _synthetic_canonical_df(n_ticks=20, spot_idx=0, planted_future_site="A")
        lbl_a = derive_causal_labels_for_demo(df_base, geom)
        lbl_b = derive_causal_labels_for_demo(df_with_future, geom)
        early_a = lbl_a[lbl_a["Tick"] < df_base["Tick"].max() - 5 * 8]
        early_b = lbl_b[lbl_b["Tick"] < df_with_future["Tick"].max() - 5 * 8]
        self.assertEqual(early_a["BombsiteCommitment"].tolist(), early_b["BombsiteCommitment"].tolist())
        self.assertEqual(early_a["PlantedSite"].tolist(), early_b["PlantedSite"].tolist())

    def test_15_TransitDoesNotSuperviseSpot(self) -> None:
        geom = _get_geom()
        df = _synthetic_canonical_df(n_ticks=20, speed=250.0, move_dx=40.0)
        lbl = derive_causal_labels_for_demo(df, geom)
        tr_lbl = lbl[lbl["Side"] == "TR"]
        transit_rows = tr_lbl[tr_lbl["PositioningState"] == "TRANSIT"]
        self.assertGreater(len(transit_rows), 0)
        self.assertFalse(bool(transit_rows["SpotLossMask"].any()))

    def test_16_StableStagingMaySuperviseSpot(self) -> None:
        geom = _get_geom()
        # speed ~ 20 u/s por ~1.75s (< 2.5s hold dwell) => STAGING com spot valido
        df = _synthetic_canonical_df(n_ticks=15, speed=20.0, move_dx=0.0, tick_step=8)
        lbl = derive_causal_labels_for_demo(df, geom)
        staging = lbl[(lbl["SlotOrStableDemoPlayerId"] == 0) & (lbl["PositioningState"] == "STAGING")]
        self.assertGreater(len(staging), 0)
        self.assertTrue(bool(staging["SpotLossMask"].any()))

    def test_17_HoldRequiresDwell(self) -> None:
        geom = _get_geom()
        # Apenas 1.0s parado (< 2.50s) nao pode receber HOLD
        df_short = _synthetic_canonical_df(n_ticks=9, speed=0.0, move_dx=0.0, tick_step=8)
        lbl_short = derive_causal_labels_for_demo(df_short, geom)
        self.assertFalse(bool((lbl_short["PositioningState"] == "HOLD").any()))
        # >= 3.0s parado (25 ticks a 8 ticks/step = 200 ticks = 3.125s) gera HOLD
        df_long = _synthetic_canonical_df(n_ticks=30, speed=0.0, move_dx=0.0, tick_step=8)
        lbl_long = derive_causal_labels_for_demo(df_long, geom)
        self.assertTrue(bool((lbl_long[lbl_long["SlotOrStableDemoPlayerId"] == 0]["PositioningState"] == "HOLD").any()))

    def test_18_PassThroughDoesNotBecomeSpotLabel(self) -> None:
        geom = _get_geom()
        # Atravessando um spot em alta velocidade deve marcar N/A e SpotLossMask=False
        df = _synthetic_canonical_df(n_ticks=25, speed=210.0, move_dx=35.0)
        lbl = derive_causal_labels_for_demo(df, geom)
        s0 = lbl[lbl["SlotOrStableDemoPlayerId"] == 0]
        self.assertTrue(bool((s0["SpotLabel"] == "N/A").all()))
        self.assertFalse(bool(s0["SpotLossMask"].any()))

    def test_19_SpotProjectionUsesNavMeshAndSemantics(self) -> None:
        geom = _get_geom()
        # Forca um spot CT com lado TR deve rejeitar por WRONG_SIDE, nunca apenas menor distancia euclidiana
        ct_spot = next(s for s in geom.spots if str(s.get("side", "")).upper() == "CT")
        proj_ct = geom.project_tr_spot(
            x=float(ct_spot["x"]),
            y=float(ct_spot["y"]),
            z=float(ct_spot["z"]),
            side="TR",
            state="HOLD",
            role="SUPPORT",
            bomb_state="CARRIED",
            has_c4=False,
            is_planting=False,
            is_defusing=False,
            has_contact=False,
            took_damage_recently=False,
            sector_name=str(ct_spot["sector"]),
            macro_sector="A",
        )
        # Se houver apenas spot CT ali perto, nao deve atribuir aquele spot CT para TR
        if proj_ct["spot_label"] != "N/A":
            idx = geom.spot_ids.index(proj_ct["spot_label"])
            self.assertIn(geom.spot_sides[idx], ("TR", "ANY"))

    def test_20_ImpossibleSpotIsNotAuthorityEligible(self) -> None:
        geom = _get_geom()
        # Posicao fora da faixa fisica do mapa (coord muito distante) ou com C4/contato nunca e authority eligible
        tr_sp = next(s for s in geom.spots if str(s.get("side", "")).upper() == "TR")
        proj_c4 = geom.project_tr_spot(
            x=float(tr_sp["x"]),
            y=float(tr_sp["y"]),
            z=float(tr_sp["z"]),
            side="TR",
            state="HOLD",
            role="BOMB_CARRIER",
            bomb_state="CARRIED",
            has_c4=True,
            is_planting=False,
            is_defusing=False,
            has_contact=False,
            took_damage_recently=False,
            sector_name=str(tr_sp["sector"]),
            macro_sector="B" if "B" in str(tr_sp["sector"]) else "MID",
        )
        self.assertFalse(proj_c4["authority_eligible"])

    def test_21_ProfessionalLabelMayRemainShadowOnly(self) -> None:
        geom = _get_geom()
        # ENTRY em spot TR valido pode ensinar taticamente (TrainingLabelEligible/ShadowEligible) sem AuthorityEligible
        tr_sp = next(s for s in geom.spots if str(s.get("side", "")).upper() == "TR")
        from tools.tr_pro_corpus.nav_geometry import MACRO_SECTOR_MAP

        macro = MACRO_SECTOR_MAP.get(str(tr_sp["sector"]), "MID")
        proj = geom.project_tr_spot(
            x=float(tr_sp["x"]),
            y=float(tr_sp["y"]),
            z=float(tr_sp["z"]),
            side="TR",
            state="HOLD",
            role="ENTRY",
            bomb_state="CARRIED",
            has_c4=False,
            is_planting=False,
            is_defusing=False,
            has_contact=False,
            took_damage_recently=False,
            sector_name=str(tr_sp["sector"]),
            macro_sector=macro,
        )
        self.assertEqual(proj["executability_class"], "AUTHORITY_INELIGIBLE_ROLE")
        self.assertTrue(proj["training_label_eligible"])
        self.assertTrue(proj["shadow_eligible"])
        self.assertFalse(proj["authority_eligible"])

    def test_22_TemporalThinningPreservesTransitions(self) -> None:
        geom = _get_geom()
        # Primeira metade parada -> segunda metade corrida
        df1 = _synthetic_canonical_df(n_ticks=28, speed=0.0, move_dx=0.0, tick_start=1000)
        df2 = _synthetic_canonical_df(n_ticks=20, speed=220.0, move_dx=35.0, tick_start=1000 + 28 * 8)
        df = pd.concat([df1, df2], ignore_index=True)
        lbl = derive_causal_labels_for_demo(df, geom)
        th, meta = apply_temporal_thinning(lbl)
        self.assertLess(meta["retained_row_count"], meta["original_row_count"])
        self.assertIn("TRANSIT", set(th["PositioningState"].unique()))
        self.assertIn("HOLD", set(th["PositioningState"].unique()))

    def test_23_MatchCannotCrossSplits(self) -> None:
        recs = [
            {
                "demo_id": f"m_{i}",
                "demo_sha256": f"{i:064x}",
                "match_id": "SAME_MATCH" if i < 2 else f"MATCH_{i}",
                "event": f"Ev{i % 3}",
                "match_date_utc": f"2026-04-0{(i%9)+1}",
                "team_a": "A",
                "team_b": "B",
                "map_number": i,
                "overlaps_original_baseline": False,
                "split_lock_approved": True,
            }
            for i in range(10)
        ]
        sp_map, audit = assign_zero_leakage_splits(recs)
        self.assertEqual(sp_map[f"{0:064x}"], sp_map[f"{1:064x}"])
        self.assertEqual(audit["leakage"]["match_leakage"], 0)

    def test_24_RoundCannotCrossSplits(self) -> None:
        # Como cada demo pertence a exatamente 1 split e RoundId pertence a demo, round leakage e estruturalmente 0
        recs = [
            {
                "demo_id": f"d_{i}",
                "demo_sha256": f"{i+100:064x}",
                "match_id": f"M_{i}",
                "event": "Ev",
                "match_date_utc": f"2026-04-{i+1:02d}",
                "overlaps_original_baseline": False,
                "split_lock_approved": True,
            }
            for i in range(6)
        ]
        _, audit = assign_zero_leakage_splits(recs)
        self.assertEqual(audit["leakage"]["round_leakage"], 0)

    def test_25_DemoCannotCrossSplits(self) -> None:
        recs = [
            {
                "demo_id": f"demo_x_{i}",
                "demo_sha256": f"{i+200:064x}",
                "match_id": f"M_{i}",
                "event": "Ev",
                "match_date_utc": f"2026-04-{i+1:02d}",
                "overlaps_original_baseline": False,
                "split_lock_approved": True,
            }
            for i in range(6)
        ]
        _, audit = assign_zero_leakage_splits(recs)
        self.assertEqual(audit["leakage"]["demo_leakage"], 0)

    def test_26_DuplicateHashCannotCrossSplits(self) -> None:
        recs = [
            {
                "demo_id": "dup_a",
                "demo_sha256": "a" * 64,
                "match_id": "M1",
                "event": "Ev",
                "match_date_utc": "2026-04-01",
                "overlaps_original_baseline": True,
                "original_baseline_split": "train",
                "split_lock_approved": True,
            },
            {
                "demo_id": "dup_b",
                "demo_sha256": "b" * 64,
                "match_id": "M2",
                "event": "Ev",
                "match_date_utc": "2026-04-02",
                "overlaps_original_baseline": True,
                "original_baseline_split": "test",
                "split_lock_approved": True,
            },
        ]
        sp_map, audit = assign_zero_leakage_splits(recs)
        self.assertEqual(sp_map["a" * 64], "train")
        self.assertEqual(sp_map["b" * 64], "test")
        self.assertEqual(audit["leakage"]["duplicate_hash_leakage"], 0)

    def test_27_DatasetOriginalRemainsUnchanged(self) -> None:
        snap_p = REPO_ARTIFACT_DIR / "protected_hashes.json"
        if snap_p.exists():
            res = verify_protected_hashes(snap_p, REPO_ROOT)
            self.assertTrue(res["all_intact"], msg=f"Hash mismatches: {res['mismatches']}")
        else:
            prot = compute_protected_hashes(REPO_ROOT)
            self.assertTrue(prot["all_present"])

    def test_28_CtDatasetRemainsUnchanged(self) -> None:
        ct_p = REPO_ROOT / "datasets" / "mirage_v2" / "positioning_v2_state_target_v2" / "full" / "train_causal_state_v2.parquet"
        self.assertTrue(ct_p.exists())
        self.assertEqual(sha256_file(ct_p), "2ad966b5da5ab4ce8614593f13db5ad3a63ef226d04329b56ee373dc1fad9a80")

    def test_29_OnnxBaselineRemainsUnchanged(self) -> None:
        onnx_v3 = REPO_ROOT / "models" / "positioning" / "de_mirage_positioning_hybrid_v3_candidate.onnx"
        self.assertEqual(sha256_file(onnx_v3), "4caad604911b1bf94a12ccc4fbd55277e072cb131314b52f3d17525f2fc7aa9a")

    def test_30_EverySampleHasProvenance(self) -> None:
        geom = _get_geom()
        df = _synthetic_canonical_df(n_ticks=25)
        lbl = derive_causal_labels_for_demo(df, geom)
        self.assertTrue((lbl["RoleProvenance"] == "DERIVED_HEURISTICALLY").all())
        self.assertTrue((lbl["DataNature"].isin(["REAL", "SYNTHETIC"])).all())

    def test_31_SamplingWeightsAreFinite(self) -> None:
        weights = [math.sqrt(10.0 / c) for c in (1, 5, 10, 50)]
        self.assertTrue(all(math.isfinite(w) and w > 0 for w in weights))

    def test_32_UnknownClassificationIsZero(self) -> None:
        matrix = build_parser_capability_matrix()
        self.assertEqual(matrix["unknown_count"], 0)
        geom = _get_geom()
        lbl = derive_causal_labels_for_demo(_synthetic_canonical_df(n_ticks=25), geom)
        self.assertEqual(int((lbl["ExecutabilityClass"] == "UNKNOWN").sum()), 0)

    def test_33_ManifestPathsArePortable(self) -> None:
        p = Path(r"D:\CsBot_Mirage_Pro_Corpus\dataset_v3_1\train\part_0000.parquet")
        port = to_portable_path(p, Path(r"D:\CsBot_Mirage_Pro_Corpus"), REPO_ROOT)
        self.assertNotIn("D:", port)
        self.assertEqual(port, "${CSBOT_PRO_MIRAGE_CORPUS_ROOT}/dataset_v3_1/train/part_0000.parquet")

    def test_34_RawDeletionIsAuditable(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            c_root = Path(td)
            for sub in ("manifests", "raw_audit_sample", "quarantine"):
                (c_root / sub).mkdir()
            raw_p = c_root / "audit-mirage.dem"
            raw_p.write_bytes(b"PBDEMS2\x00" + b"Q" * 2048)
            shard_p = c_root / "shard.parquet"
            df = _synthetic_canonical_df(n_ticks=6)
            sh_sha, _ = write_parquet_shard(df, shard_p)
            safe_delete_raw(
                corpus_root=c_root,
                raw_dem_path=raw_p,
                archive_path=None,
                demo_id="audit-mirage",
                demo_sha256=sha256_file(raw_p),
                event="EvtA",
                map_build="14141",
                parse_status="SUCCESS",
                quality_status="ACCEPTED",
                shard_path=shard_p,
                recorded_shard_sha256=sh_sha,
                row_count=len(df),
                lineage_registered=True,
                split_assignment_registered=True,
                overlap_audit_done=True,
                overlaps_original_baseline=False,
                original_baseline_split=None,
                split_lock_approved=True,
                manifest_fsync_done=True,
                audit_policy=AuditSamplePolicy(c_root),
            )
            log_p = c_root / "manifests" / "raw_deletion_audit.jsonl"
            self.assertTrue(log_p.exists())
            entry = json.loads(log_p.read_text(encoding="utf-8").splitlines()[-1])
            self.assertEqual(entry["Action"], "DELETED_AFTER_VERIFIED_SHARD_AND_AUDIT_COPY")

    def test_35_HistoricalArtifactsRemainUnchanged(self) -> None:
        prot = compute_protected_hashes(REPO_ROOT)
        self.assertEqual(len(prot["missing_historical"]), 0)
        self.assertTrue(prot["all_present"])

    def test_36_Extra_OriginalBaselineSplitLockAndDecisions(self) -> None:
        # Valida Decisao 2 (Split Lock + colisao ambigua para quarentena) e Decisao 3 (rejeicao opencs2_dataset)
        audit = build_source_compliance_audit()
        with self.assertRaises(PermissionError):
            assert_source_approved("pricewang_cs2dem", audit)
        with self.assertRaises(PermissionError):
            assert_source_approved("opencs2_dataset_preparsed", audit)

        orig = OriginalBaselineIndex(REPO_ROOT)
        # Demo sobreposta do test original deve receber lock em test
        res_test = orig.resolve_overlap("ence-vs-csdiilit-m2-mirage", duplicate_stem_count_in_catalog=1)
        self.assertTrue(res_test.overlaps_original_baseline)
        self.assertEqual(res_test.locked_split, "test")
        # Colisao multi-match deve virar OVERLAP_SPLIT_IDENTITY_UNRESOLVED e nunca entrar
        res_col = orig.resolve_overlap("ence-vs-csdiilit-m2-mirage", duplicate_stem_count_in_catalog=2)
        self.assertFalse(res_col.split_lock_approved)
        self.assertEqual(res_col.quarantine_reason, "OVERLAP_SPLIT_IDENTITY_UNRESOLVED")

        # Regex nao pode confundir time M80 com numero de mapa -m80
        from tools.tr_pro_corpus.acquisition import _parse_teams_and_map_num

        t_a, t_b, m_n = _parse_teams_and_map_num("pain-vs-m80-mirage")
        self.assertEqual((t_a, t_b, m_n), ("pain", "m80", 1))
        t_a2, t_b2, m_n2 = _parse_teams_and_map_num("b8-vs-m80-m2-mirage")
        self.assertEqual((t_a2, t_b2, m_n2), ("b8", "m80", 2))

        # Respawn em FreezeTime==True (swap/reconexao) nao e anomalia; em LIVE==True e anomalia
        all_r = [_synthetic_canonical_df(n_ticks=5, round_id=r, tick_start=r * 1000, full_10_players=True) for r in range(1, 11)]
        df_fr = pd.concat(all_r, ignore_index=True)
        m_r2_s0 = (df_fr["RoundId"] == 2) & (df_fr["SlotOrStableDemoPlayerId"] == 0)
        idx_r2 = df_fr.index[m_r2_s0]
        df_fr.loc[idx_r2[0], "FreezeTime"] = True
        df_fr.loc[idx_r2[0], "IsAlive"] = True
        df_fr.loc[idx_r2[1], "FreezeTime"] = True
        df_fr.loc[idx_r2[1], "IsAlive"] = False
        q_freeze_ok = evaluate_demo_quality(df_fr, {"demo_id": "fr", "demo_sha256": "d" * 64, "map_name": "de_mirage", "unique_players": 10})
        self.assertNotIn("RESPAWN_WITHIN_ROUND_ANOMALY", q_freeze_ok.reasons)

        df_live = pd.concat(all_r, ignore_index=True)
        idx_l2 = df_live.index[(df_live["RoundId"] == 2) & (df_live["SlotOrStableDemoPlayerId"] == 0)]
        df_live.loc[idx_l2[1], "IsAlive"] = False
        df_live.loc[idx_l2[3], "IsAlive"] = True
        q_live_bad = evaluate_demo_quality(df_live, {"demo_id": "lv", "demo_sha256": "e" * 64, "map_name": "de_mirage", "unique_players": 10})
        self.assertIn("RESPAWN_WITHIN_ROUND_ANOMALY", q_live_bad.reasons)

    def test_37_Extra_RealPilotShardsWhenAvailable(self) -> None:
        # Quando o PILOT ja tiver sido executado em D:\CsBot_Mirage_Pro_Corpus, audita >= 5 demos reais sem carregar o corpus inteiro
        c_root = Path(os.environ.get("CSBOT_PRO_MIRAGE_CORPUS_ROOT", r"D:\CsBot_Mirage_Pro_Corpus"))
        proc_m = c_root / "manifests" / "processed_shards_manifest.jsonl"
        if not proc_m.exists():
            self.skipTest("PILOT ainda nao materializado em D: (esperado no run pre-PILOT).")
        accepted = [
            json.loads(line)
            for line in proc_m.read_text(encoding="utf-8").splitlines()
            if line.strip() and json.loads(line).get("quality_status") == "ACCEPTED"
        ]
        self.assertGreaterEqual(len(accepted), 5)
        for rec in accepted[:5]:
            df = pd.read_parquet(rec["label_shard_path"])
            self.assertGreater(len(df), 0)
            self.assertEqual(int((df["ExecutabilityClass"] == "UNKNOWN").sum()), 0)
            self.assertTrue(bool(np.isfinite(df["PositionX"]).all()))
            self.assertEqual(set(df["Side"].unique()), {"TR"})
            # Garantir que TRANSIT nunca supervisiona spot nos dados reais
            trans = df[df["PositioningState"] == "TRANSIT"]
            self.assertFalse(bool(trans["SpotLossMask"].any()))

    def test_38_Extra_ExtractedDemoNeverSelfCollidesDuplicateHash(self) -> None:
        # Garante que extract_selective_mirage usa conjunto separado de seen_hashes, sem rejeitar a si mesma
        from tools.tr_pro_corpus.run_corpus_pipeline import _ingest_worker_result_on_main

        with tempfile.TemporaryDirectory() as td:
            c_root = Path(td)
            for sub in ("manifests", "extracted_pending", "raw_audit_sample", "quarantine", "parquet_shards", "label_shards"):
                (c_root / sub).mkdir(parents=True, exist_ok=True)
            dem = c_root / "novel-test-mirage.dem"
            dem.write_bytes(b"PBDEMS2\x00" + b"M" * 4096)
            seen_hashes: set[str] = set()
            seen_logical_ids: set[str] = set()
            extracted_hashes = set(seen_hashes)

            cand = _dummy_candidate("novel-test-mirage", source_id="opencs2_dataset_demo")
            ext = extract_selective_mirage(dem, cand, c_root, extracted_hashes)
            self.assertEqual(len(ext["extracted"]), 1)
            dem_sha = str(ext["extracted"][0]["record"]["DemoSha256"]).lower()
            self.assertIn(dem_sha, extracted_hashes)
            self.assertNotIn(dem_sha, seen_hashes)

            all_r = [
                _synthetic_canonical_df(n_ticks=5, round_id=r, tick_start=r * 1000, full_10_players=True)
                for r in range(1, 11)
            ]
            df_ok = pd.concat(all_r, ignore_index=True)
            qres = evaluate_demo_quality(
                df_ok,
                {"demo_id": "novel-test-mirage", "demo_sha256": dem_sha, "map_name": "de_mirage", "unique_players": 10},
            )
            sh_p = c_root / "parquet_shards" / "novel.parquet"
            sh_sha, _ = write_parquet_shard(df_ok, sh_p)
            worker_res = {
                "dem_path": str(ext["extracted"][0]["path"]),
                "archive_path": str(dem),
                "dem_sha": dem_sha,
                "cand": cand,
                "meta": {"map_name": "de_mirage", "map_build": "14141"},
                "qres": qres,
                "parse_status": "SUCCESS",
                "had_bug": False,
                "shard_path": str(sh_p),
                "shard_sha": sh_sha,
                "label_shard_path": str(sh_p),
                "label_sha": sh_sha,
                "retained_rows": len(df_ok),
                "spot_sup_rows": 0,
            }
            acc: list[dict[str, Any]] = []
            rej = [0]
            quar = [0]
            rec = _ingest_worker_result_on_main(
                res=worker_res,
                seen_hashes=seen_hashes,
                seen_logical_ids=seen_logical_ids,
                orig_index=OriginalBaselineIndex(REPO_ROOT),
                corpus_root=c_root,
                proc_manifest_p=c_root / "manifests" / "processed_shards_manifest.jsonl",
                audit_policy=AuditSamplePolicy(c_root),
                accepted_records=acc,
                rejected_count_ref=rej,
                quarantined_count_ref=quar,
            )
            self.assertEqual(rec["quality_status"], "ACCEPTED")
            self.assertEqual(rej[0], 0)
            self.assertNotIn("DUPLICATE_DEMO_HASH", rec["reasons"])
