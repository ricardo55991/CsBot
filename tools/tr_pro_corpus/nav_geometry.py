"""FASE H/K: Geometria NavMesh, projecao de spots/setores e matriz de executabilidade TR_SINGLE."""

from __future__ import annotations

import heapq
import json
import math
from pathlib import Path
from typing import Any

import numpy as np

from . import REPO_ROOT

MACRO_SECTOR_MAP: dict[str, str] = {
    "Bombsite A": "A",
    "Rampa A": "A",
    "Palácio A": "A",
    "Cabecinha": "A",
    "Jungle": "A",
    "Base CT / Ticket": "A",
    "Bombsite B": "B",
    "Apartamentos B": "B",
    "Mercado B": "B",
    "Meio": "MID",
    "Conector": "MID",
    "Janela do Meio": "MID",
    "Catwalk / Short": "MID",
    "Top Mid": "MID",
    "Underground": "MID",
    "Ladder Room": "MID",
    "Duto / Vents": "MID",
    "Base CT": "A",
}

AUTHORITY_ALLOWED_TR_ROLES = {"SUPPORT", "LURK"}
INELIGIBLE_TR_ROLES = {"ENTRY", "SECOND_ENTRY", "BOMB_CARRIER", "N/A", "UNKNOWN", ""}
ACTIVE_BOMB_AUTHORITY_BLOCKED = {"PLANTING", "PLANTED", "DROPPED"}

MAX_PHYSICAL_DIST_SPOT = 220.0
MAX_NAVMESH_DIST_SPOT = 280.0
MAX_SECTOR_PHYSICAL_DIST = 450.0


class MirageNavGeometry:
    """Indice espacial NavMesh + grafo Dijkstra + catalogo dos 53 spots de de_mirage."""

    def __init__(self, repo_root: Path | None = None) -> None:
        r_root = (repo_root or REPO_ROOT).resolve()
        mp_path = r_root / "src" / "CsBotManager" / "MapProfiles" / "de_mirage.json"
        ng_path = r_root / "src" / "CsBotManager" / "MapProfiles" / "de_mirage_nav_graph.json"

        self.map_profile = json.loads(mp_path.read_text(encoding="utf-8"))
        self.nav_graph = json.loads(ng_path.read_text(encoding="utf-8"))
        self.spots: list[dict[str, Any]] = self.map_profile["spots"]
        self.plant_zones: dict[str, Any] = self.map_profile.get("plant_zones", {})

        self.spot_ids: list[str] = [s["id"] for s in self.spots]
        self.spot_coords = np.array([[s["x"], s["y"], s["z"]] for s in self.spots], dtype=np.float64)
        self.spot_sides: list[str] = [str(s.get("side", "ANY")).upper() for s in self.spots]
        self.spot_sectors: list[str] = [str(s.get("sector", "")) for s in self.spots]
        self.spot_macro_sectors: list[str] = [MACRO_SECTOR_MAP.get(sec, "MID") for sec in self.spot_sectors]
        self.spot_allowed_roles: list[set[str]] = [
            {str(r).upper() for r in (s.get("allowed_roles") or [])} for s in self.spots
        ]
        self.spot_bombsite: list[str] = [str(s.get("associated_bombsite", "")).upper() for s in self.spots]

        areas = self.nav_graph["areas"]
        self.area_ids = np.array([int(a["area_id"]) for a in areas], dtype=np.int32)
        self.area_id_to_idx = {int(aid): i for i, aid in enumerate(self.area_ids)}
        self.area_centroids = np.array([a["centroid"] for a in areas], dtype=np.float64)
        self.area_flags = np.array([int(a.get("flags", 0)) for a in areas], dtype=np.int32)
        self.connections: list[list[int]] = [list(map(int, a.get("connections", []))) for a in areas]

        # Bounding boxes dos cantos para contenção exata XY com Z proximo
        mins = []
        maxs = []
        for a in areas:
            c = np.array(a["corners"], dtype=np.float64)
            mins.append(c.min(axis=0))
            maxs.append(c.max(axis=0))
        self.area_min = np.array(mins, dtype=np.float64)
        self.area_max = np.array(maxs, dtype=np.float64)

        # Grade espacial 256u por bounding box para lookup O(1) exato de areas candidatas
        self._cell_size = 256.0
        self._spatial_grid: dict[tuple[int, int], np.ndarray] = {}
        tmp_grid: dict[tuple[int, int], list[int]] = {}
        for idx in range(len(self.area_ids)):
            gx0 = int(math.floor((self.area_min[idx, 0] - 8.0) / self._cell_size))
            gx1 = int(math.floor((self.area_max[idx, 0] + 8.0) / self._cell_size))
            gy0 = int(math.floor((self.area_min[idx, 1] - 8.0) / self._cell_size))
            gy1 = int(math.floor((self.area_max[idx, 1] + 8.0) / self._cell_size))
            for gx in range(gx0, gx1 + 1):
                for gy in range(gy0, gy1 + 1):
                    tmp_grid.setdefault((gx, gy), []).append(idx)
        for key, idxs_list in tmp_grid.items():
            self._spatial_grid[key] = np.asarray(idxs_list, dtype=np.int32)

        # Componente conectada principal do NavMesh para checar rota/entry segment disponivel
        self.area_area_idx_reachable: set[int] = self._largest_connected_component()
        self.spot_area_idx: list[int] = [
            self.find_nav_area_idx(float(c[0]), float(c[1]), float(c[2])) for c in self.spot_coords
        ]
        self.spot_area_id: list[int] = [int(self.area_ids[i]) for i in self.spot_area_idx]

        # Precomputa distancia no grafo NavMesh ate cutoff 600u para cada um dos 53 spots (<0.2s uma vez)
        self.spot_nav_dists: list[dict[int, float]] = [
            self._dijkstra_from_idx(idx, max_dist=600.0) for idx in self.spot_area_idx
        ]

    def _largest_connected_component(self) -> set[int]:
        visited: set[int] = set()
        best: set[int] = set()
        for start in range(len(self.area_ids)):
            if start in visited:
                continue
            comp = {start}
            stack = [start]
            while stack:
                cur = stack.pop()
                for nb_id in self.connections[cur]:
                    nb_idx = self.area_id_to_idx.get(nb_id)
                    if nb_idx is not None and nb_idx not in comp:
                        comp.add(nb_idx)
                        stack.append(nb_idx)
            visited |= comp
            if len(comp) > len(best):
                best = comp
        return best

    def _dijkstra_from_idx(self, start_idx: int, max_dist: float = 600.0) -> dict[int, float]:
        dist: dict[int, float] = {start_idx: 0.0}
        pq: list[tuple[float, int]] = [(0.0, start_idx)]
        while pq:
            d, u = heapq.heappop(pq)
            if d > dist.get(u, 1e18):
                continue
            cu = self.area_centroids[u]
            for nb_id in self.connections[u]:
                v = self.area_id_to_idx.get(nb_id)
                if v is None:
                    continue
                cv = self.area_centroids[v]
                w = float(math.sqrt((cu[0] - cv[0]) ** 2 + (cu[1] - cv[1]) ** 2 + (cu[2] - cv[2]) ** 2))
                nd = d + w
                if nd <= max_dist and nd < dist.get(v, 1e18):
                    dist[v] = nd
                    heapq.heappush(pq, (nd, v))
        return dist

    def find_nav_area_idx(self, x: float, y: float, z: float) -> int:
        """Retorna o indice da area NavMesh contendo (x,y) mais proxima em Z, ou centroide mais proximo."""
        inside = (
            (x >= self.area_min[:, 0] - 8.0)
            & (x <= self.area_max[:, 0] + 8.0)
            & (y >= self.area_min[:, 1] - 8.0)
            & (y <= self.area_max[:, 1] + 8.0)
            & (np.abs(self.area_centroids[:, 2] - z) <= 130.0)
        )
        idxs = np.where(inside)[0]
        if len(idxs) > 0:
            dz = np.abs(self.area_centroids[idxs, 2] - z)
            dx = self.area_centroids[idxs, 0] - x
            dy = self.area_centroids[idxs, 1] - y
            scores = dz * 2.0 + np.hypot(dx, dy)
            return int(idxs[int(np.argmin(scores))])
        d3 = (
            (self.area_centroids[:, 0] - x) ** 2
            + (self.area_centroids[:, 1] - y) ** 2
            + ((self.area_centroids[:, 2] - z) * 2.0) ** 2
        )
        return int(np.argmin(d3))

    def infer_sector(self, x: float, y: float, z: float) -> tuple[str, str]:
        """Infere (sector_detalhado, macro_sector A/MID/B) usando spot proximo e zonas."""
        # Verificar regioes macro explicitas primeiro para cobertura completa
        d_xy = np.hypot(self.spot_coords[:, 0] - x, self.spot_coords[:, 1] - y)
        d_3d = np.sqrt(d_xy ** 2 + ((self.spot_coords[:, 2] - z) * 1.5) ** 2)
        best_i = int(np.argmin(d_3d))
        if d_3d[best_i] <= MAX_SECTOR_PHYSICAL_DIST:
            sec = self.spot_sectors[best_i]
            return sec, MACRO_SECTOR_MAP.get(sec, "MID")
        # Fallback geometrico deterministico de Mirage (B: X < -1150 & Y > -750; A: X > -1150 & Y < -1200)
        if x < -1150.0 and y > -750.0:
            return "Bombsite B", "B"
        if x > -1150.0 and y < -1200.0:
            return "Bombsite A", "A"
        return "Meio", "MID"

    def find_nav_areas_batch(self, xs: np.ndarray, ys: np.ndarray, zs: np.ndarray, chunk_size: int = 1024) -> np.ndarray:
        """Versao acelerada por spatial hash grid O(1) equivalente ao find_nav_area_idx."""
        n = len(xs)
        out = np.empty(n, dtype=np.int32)
        cs = self._cell_size
        gxs = np.floor(xs / cs).astype(np.int32)
        gys = np.floor(ys / cs).astype(np.int32)
        ax_min = self.area_min[:, 0] - 8.0
        ax_max = self.area_max[:, 0] + 8.0
        ay_min = self.area_min[:, 1] - 8.0
        ay_max = self.area_max[:, 1] + 8.0
        cx = self.area_centroids[:, 0]
        cy = self.area_centroids[:, 1]
        cz = self.area_centroids[:, 2]

        miss_indices: list[int] = []
        for i in range(n):
            cands = self._spatial_grid.get((int(gxs[i]), int(gys[i])))
            if cands is None:
                miss_indices.append(i)
                continue
            xi, yi, zi = float(xs[i]), float(ys[i]), float(zs[i])
            best_idx = -1
            best_score = 1e18
            for a_idx in cands:
                if (
                    ax_min[a_idx] <= xi <= ax_max[a_idx]
                    and ay_min[a_idx] <= yi <= ay_max[a_idx]
                    and abs(cz[a_idx] - zi) <= 130.0
                ):
                    sc = abs(cz[a_idx] - zi) * 2.0 + math.hypot(cx[a_idx] - xi, cy[a_idx] - yi)
                    if sc < best_score:
                        best_score = sc
                        best_idx = int(a_idx)
            if best_idx >= 0:
                out[i] = best_idx
            else:
                miss_indices.append(i)

        if miss_indices:
            m_arr = np.asarray(miss_indices, dtype=np.int64)
            mx = xs[m_arr, None]
            my = ys[m_arr, None]
            mz = zs[m_arr, None]
            d3 = (cx[None, :] - mx) ** 2 + (cy[None, :] - my) ** 2 + ((cz[None, :] - mz) * 2.0) ** 2
            out[m_arr] = np.argmin(d3, axis=1).astype(np.int32)
        return out

    def _evaluate_tr_spot_with_dists(
        self,
        *,
        area_idx: int,
        dists_3d: np.ndarray,
        side: str,
        state: str,
        role: str,
        bomb_state: str,
        has_c4: bool,
        is_planting: bool,
        is_defusing: bool,
        has_contact: bool,
        took_damage_recently: bool,
        sector_name: str,
        macro_sector: str,
    ) -> dict[str, Any]:
        area_id = int(self.area_ids[area_idx])
        route_available = area_idx in self.area_area_idx_reachable

        if str(side).upper() != "TR":
            return {
                "nav_area_id": area_id,
                "nearest_spot_id": "N/A",
                "spot_index": -1,
                "spot_label": "N/A",
                "physical_distance": float("inf"),
                "navmesh_distance": float("inf"),
                "executability_class": "WRONG_SIDE",
                "route_available": route_available,
                "entry_available": False,
                "training_label_eligible": False,
                "shadow_eligible": False,
                "authority_eligible": False,
                "spot_confidence": 0.0,
            }

        nearest_any_idx = int(np.argmin(dists_3d))
        nearest_any_id = self.spot_ids[nearest_any_idx]
        min_phys = float(dists_3d[nearest_any_idx])

        # Fast-path matematicamente equivalente quando nenhum spot esta dentro do raio fisico maximo
        if min_phys > MAX_PHYSICAL_DIST_SPOT:
            return {
                "nav_area_id": area_id,
                "nearest_spot_id": nearest_any_id,
                "spot_index": -1,
                "spot_label": "N/A",
                "physical_distance": round(min_phys, 3) if math.isfinite(min_phys) else -1.0,
                "navmesh_distance": -1.0,
                "executability_class": "LABEL_AMBIGUOUS",
                "route_available": route_available,
                "entry_available": False,
                "training_label_eligible": False,
                "shadow_eligible": False,
                "authority_eligible": False,
                "spot_confidence": 0.0,
            }

        best_idx = -1
        best_score = 1e18
        best_phys = min_phys
        best_nav = float("inf")
        best_reject_reason = "LABEL_AMBIGUOUS"

        for idx in np.where(dists_3d <= MAX_PHYSICAL_DIST_SPOT)[0]:
            idx_i = int(idx)
            p_dist = float(dists_3d[idx_i])
            sp_side = self.spot_sides[idx_i]
            if sp_side not in ("TR", "ANY"):
                if p_dist <= best_phys or best_reject_reason == "LABEL_AMBIGUOUS":
                    best_reject_reason = "WRONG_SIDE"
                continue
            sp_macro = self.spot_macro_sectors[idx_i]
            if sp_macro != macro_sector and self.spot_sectors[idx_i] != sector_name:
                best_reject_reason = "WRONG_SECTOR"
                continue
            n_dist = self.spot_nav_dists[idx_i].get(area_idx, float("inf"))
            if not math.isfinite(n_dist) or n_dist > MAX_NAVMESH_DIST_SPOT:
                best_reject_reason = "TACTICALLY_VALID_ROUTE_UNAVAILABLE"
                continue
            score = p_dist + 0.5 * n_dist
            if score < best_score:
                best_score = score
                best_idx = idx_i
                best_phys = p_dist
                best_nav = n_dist

        if state not in ("STAGING", "HOLD") or best_idx < 0:
            if best_idx >= 0 and state in ("TRANSIT", "CLEARANCE"):
                exec_cls = "TACTICALLY_VALID_SHADOW_ONLY" if state == "CLEARANCE" else "LABEL_AMBIGUOUS"
            else:
                exec_cls = best_reject_reason if best_reject_reason != "LABEL_AMBIGUOUS" else "LABEL_AMBIGUOUS"
            return {
                "nav_area_id": area_id,
                "nearest_spot_id": nearest_any_id,
                "spot_index": -1,
                "spot_label": "N/A",
                "physical_distance": round(best_phys, 3) if math.isfinite(best_phys) else -1.0,
                "navmesh_distance": round(best_nav, 3) if math.isfinite(best_nav) else -1.0,
                "executability_class": exec_cls,
                "route_available": route_available,
                "entry_available": route_available and best_idx >= 0,
                "training_label_eligible": False,
                "shadow_eligible": False,
                "authority_eligible": False,
                "spot_confidence": 0.0,
            }

        spot_id = self.spot_ids[best_idx]
        entry_available = route_available and (area_idx in self.spot_nav_dists[best_idx])
        spot_conf = float(max(0.1, min(1.0, 1.0 - (0.5 * best_phys / MAX_PHYSICAL_DIST_SPOT + 0.5 * best_nav / MAX_NAVMESH_DIST_SPOT))))

        allowed_roles = self.spot_allowed_roles[best_idx]
        role_u = str(role).upper()
        role_ok_for_spot = (not allowed_roles) or (role_u in allowed_roles) or (role_u in AUTHORITY_ALLOWED_TR_ROLES)

        if has_c4 or is_planting or is_defusing or bomb_state in ACTIVE_BOMB_AUTHORITY_BLOCKED or has_contact or took_damage_recently:
            exec_cls = "AUTHORITY_INELIGIBLE_OBJECTIVE"
            auth_ok = False
            shadow_ok = True
        elif role_u not in AUTHORITY_ALLOWED_TR_ROLES or not role_ok_for_spot:
            exec_cls = "AUTHORITY_INELIGIBLE_ROLE"
            auth_ok = False
            shadow_ok = True
        elif not route_available or not entry_available:
            exec_cls = "TACTICALLY_VALID_ROUTE_UNAVAILABLE"
            auth_ok = False
            shadow_ok = False
        else:
            exec_cls = "TACTICALLY_VALID_EXECUTABLE"
            auth_ok = True
            shadow_ok = True

        return {
            "nav_area_id": area_id,
            "nearest_spot_id": spot_id,
            "spot_index": best_idx,
            "spot_label": spot_id,
            "physical_distance": round(best_phys, 3),
            "navmesh_distance": round(best_nav, 3),
            "executability_class": exec_cls,
            "route_available": route_available,
            "entry_available": entry_available,
            "training_label_eligible": True,
            "shadow_eligible": shadow_ok,
            "authority_eligible": auth_ok,
            "spot_confidence": round(spot_conf, 4),
        }

    def project_tr_spot(
        self,
        *,
        x: float,
        y: float,
        z: float,
        side: str,
        state: str,
        role: str,
        bomb_state: str,
        has_c4: bool,
        is_planting: bool,
        is_defusing: bool,
        has_contact: bool,
        took_damage_recently: bool,
        sector_name: str,
        macro_sector: str,
    ) -> dict[str, Any]:
        """FASE H + K: Projeta para spot TR usando NavMesh + semantica e classifica executabilidade."""
        area_idx = self.find_nav_area_idx(x, y, z)
        dists_3d = np.sqrt(
            (self.spot_coords[:, 0] - x) ** 2
            + (self.spot_coords[:, 1] - y) ** 2
            + ((self.spot_coords[:, 2] - z) * 1.5) ** 2
        )
        return self._evaluate_tr_spot_with_dists(
            area_idx=area_idx,
            dists_3d=dists_3d,
            side=side,
            state=state,
            role=role,
            bomb_state=bomb_state,
            has_c4=has_c4,
            is_planting=is_planting,
            is_defusing=is_defusing,
            has_contact=has_contact,
            took_damage_recently=took_damage_recently,
            sector_name=sector_name,
            macro_sector=macro_sector,
        )
