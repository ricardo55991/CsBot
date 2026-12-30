import json
import os
import re
from collections import defaultdict
from datetime import datetime, timezone

SRC_ROOT = os.path.join("src", "CsBotManager")
OUT_PATH = os.path.join("reports", "melhorias_pro", "melhoria_pro_v3", "tactical_arch_audit", "architecture_static_audit.json")

PATTERNS = {
    "get_players": re.compile(r"\bUtilities\.GetPlayers\s*\("),
    "find_all_entities": re.compile(r"\bUtilities\.FindAllEntities\w*\s*(?:<|\()"),
    "linq_ops": re.compile(r"\.(Where|Select|OrderBy|OrderByDescending|ThenBy|GroupBy|ToList|ToArray|ToDictionary|FirstOrDefault|Any|All|Count)\s*\("),
    "new_list_dict": re.compile(r"\bnew\s+(List|Dictionary|HashSet|ConcurrentDictionary)\s*<"),
    "lock_stmt": re.compile(r"\block\s*\("),
    "mirage_ref": re.compile(r"\b(de_mirage|Mirage|MirageSector|MIRAGE)\b"),
    "vector3_lit": re.compile(r"new\s+Vector3\s*\(\s*-?\d"),
    "vector_lit": re.compile(r"new\s+Vector\s*\(\s*-?\d"),
    "partial_type": re.compile(r"\bpartial\s+(class|struct|record|interface)\s+(\w+)"),
    "type_decl": re.compile(r"\b(public|internal|private|protected)?\s*(sealed|abstract|static|partial)?\s*(class|struct|record|interface|enum)\s+(\w+)"),
    "static_mutable_coll": re.compile(r"\bstatic\s+(?!readonly\b)(?:[\w<>,\s]+)\s+_\w+"),
    "static_readonly_coll": re.compile(r"\bstatic\s+readonly\s+(?:Dictionary|List|HashSet|ConcurrentDictionary|ConcurrentQueue|Queue)<"),
    "server_print_or_log": re.compile(r"(Console\.WriteLine|Logger\.Log|_logger\.Log|File\.WriteAll|File\.AppendAll)"),
    "nav_calls": re.compile(r"\b(TryGetWalkableSteerTargetAlongPath|FindPath|ProjectPoint\w*|ComputePath)\s*\("),
    "onnx_calls": re.compile(r"\b(\.Run\s*\(|DenseTensor|InferenceSession)\b"),
    "json_serialize": re.compile(r"\bJsonSerializer\.(Serialize|Deserialize)\b"),
    "authority_tokens": re.compile(r"\b(MovementArbitrator|BotController|MicroMoveEngine|PositioningV4|ShouldInjectDefuseInput|InjectUsercmd|AntiFlashLookOverride)\b"),
    "csbot_using_or_ref": re.compile(r"\b([A-Z][A-Za-z0-9_]*(Controller|Coordinator|Engine|Manager|Service|Brain|Arbitrator|Driver|Policy|Planner|Scorer|Materializer|Tracker|Adapter|Logger))\b"),
}


def rel_posix(p):
    return os.path.relpath(p, ".").replace("\\", "/")


def main():
    files_info = []
    partial_groups = defaultdict(list)
    folder_summary = defaultdict(lambda: {"files": 0, "loc": 0, "non_empty": 0, "mirage_refs": 0, "linq_ops": 0})
    type_counts_by_folder = defaultdict(lambda: defaultdict(int))
    domain_contracts = []
    mirage_hotspots = []
    hot_perf_files = []
    static_state_files = []
    using_refs = {}

    for root, dirs, files in os.walk(SRC_ROOT):
        dirs[:] = [d for d in dirs if d not in ("bin", "obj")]
        for fn in sorted(files):
            if not fn.endswith(".cs"):
                continue
            full = os.path.join(root, fn)
            rel = rel_posix(full)
            rel_dir = rel_posix(os.path.dirname(full)).replace("src/CsBotManager", "").lstrip("/") or "(root)"
            with open(full, "r", encoding="utf-8", errors="replace") as f:
                txt = f.read()
            lines = txt.splitlines()
            loc = len(lines)
            non_empty = sum(1 for l in lines if l.strip() and not l.strip().startswith("//"))

            counts = {}
            for k, rx in PATTERNS.items():
                if k in ("partial_type", "type_decl", "csbot_using_or_ref"):
                    continue
                counts[k] = len(rx.findall(txt))

            partials = PATTERNS["partial_type"].findall(txt)
            for kind, name in partials:
                partial_groups[name].append({"file": rel, "kind": kind, "loc": loc})

            decls = PATTERNS["type_decl"].findall(txt)
            decl_summary = defaultdict(int)
            decl_names = []
            for d in decls:
                tkind, tname = d[2], d[3]
                decl_summary[tkind] += 1
                type_counts_by_folder[rel_dir][tkind] += 1
                if len(decl_names) < 25:
                    decl_names.append(f"{tkind}:{tname}")

            if fn == "Models.cs" or "Contracts" in fn or rel_dir.startswith("Domain") or rel_dir.startswith("TacticalCatalogs"):
                domain_contracts.append({
                    "file": rel,
                    "folder": rel_dir,
                    "loc": loc,
                    "type_counts": dict(decl_summary),
                    "sample_types": decl_names[:20],
                })

            if counts["mirage_ref"] > 0 or counts["vector3_lit"] >= 3 or counts["vector_lit"] >= 3:
                mirage_hotspots.append({
                    "file": rel,
                    "folder": rel_dir,
                    "loc": loc,
                    "mirage_refs": counts["mirage_ref"],
                    "vector3_literals": counts["vector3_lit"],
                    "vector_literals": counts["vector_lit"],
                })

            perf_score = (
                counts["get_players"] * 10
                + counts["find_all_entities"] * 15
                + counts["linq_ops"]
                + counts["new_list_dict"] * 2
                + counts["nav_calls"] * 3
                + counts["onnx_calls"] * 5
                + counts["server_print_or_log"] * 2
            )
            if perf_score >= 15:
                hot_perf_files.append({
                    "file": rel,
                    "loc": loc,
                    "perf_indicator_score": perf_score,
                    **{k: counts[k] for k in ("get_players", "find_all_entities", "linq_ops", "new_list_dict", "lock_stmt", "nav_calls", "onnx_calls", "json_serialize", "server_print_or_log")}
                })

            if counts["static_mutable_coll"] + counts["static_readonly_coll"] > 0:
                static_state_files.append({
                    "file": rel,
                    "static_mutable_fields": counts["static_mutable_coll"],
                    "static_readonly_collections": counts["static_readonly_coll"],
                })

            folder_summary[rel_dir]["files"] += 1
            folder_summary[rel_dir]["loc"] += loc
            folder_summary[rel_dir]["non_empty"] += non_empty
            folder_summary[rel_dir]["mirage_refs"] += counts["mirage_ref"]
            folder_summary[rel_dir]["linq_ops"] += counts["linq_ops"]

            # Track rough symbol coupling for top-level files
            base = os.path.splitext(fn)[0]
            refs = set(PATTERNS["csbot_using_or_ref"].findall(txt))
            # findall returns tuples of (full, suffix)
            using_refs[base] = sorted({r[0] for r in refs if r[0] != base})

            files_info.append({
                "file": rel,
                "folder": rel_dir,
                "loc": loc,
                "non_empty_loc": non_empty,
                "type_counts": dict(decl_summary),
                "counts": counts,
                "partials": [p[1] for p in partials],
            })

    # Compute rough fan-out and fan-in among known class filenames
    known_names = {os.path.splitext(os.path.basename(fi["file"]))[0] for fi in files_info}
    fan_out = {}
    fan_in = defaultdict(int)
    for src, targets in using_refs.items():
        filtered = [t for t in targets if t in known_names]
        fan_out[src] = len(filtered)
        for t in filtered:
            fan_in[t] += 1

    # Detect rough 2-cycles (A references B and B references A)
    two_cycles = []
    seen_pairs = set()
    for a, targets in using_refs.items():
        for b in targets:
            if b not in known_names or b == a:
                continue
            if a in using_refs.get(b, []):
                pair = tuple(sorted((a, b)))
                if pair not in seen_pairs:
                    seen_pairs.add(pair)
                    two_cycles.append(list(pair))

    # Top LOC files enriched with coupling
    top_loc = sorted(files_info, key=lambda x: x["loc"], reverse=True)[:25]
    for item in top_loc:
        bn = os.path.splitext(os.path.basename(item["file"]))[0]
        item["rough_fan_out"] = fan_out.get(bn, 0)
        item["rough_fan_in"] = fan_in.get(bn, 0)

    out = {
        "schema": "csbot.tactical_arch_audit.static_architecture.v1",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "data_nature": "REAL",
        "total_cs_files_excl_obj_bin": len(files_info),
        "total_loc": sum(f["loc"] for f in files_info),
        "total_non_empty_loc": sum(f["non_empty_loc"] for f in files_info),
        "totals": {
            k: sum(f["counts"][k] for f in files_info)
            for k in ("get_players", "find_all_entities", "linq_ops", "new_list_dict", "lock_stmt", "mirage_ref", "vector3_lit", "vector_lit", "nav_calls", "onnx_calls", "json_serialize", "server_print_or_log", "authority_tokens")
        },
        "folder_summary": dict(sorted(folder_summary.items(), key=lambda kv: -kv[1]["loc"])),
        "top_25_files_by_loc": top_loc,
        "partial_types_spread": {
            k: v for k, v in sorted(partial_groups.items()) if len(v) > 1
        },
        "top_perf_indicator_files": sorted(hot_perf_files, key=lambda x: -x["perf_indicator_score"])[:25],
        "mirage_and_literal_coord_hotspots": sorted(mirage_hotspots, key=lambda x: -(x["mirage_refs"] * 3 + x["vector3_literals"] + x["vector_literals"]))[:30],
        "static_state_files": sorted(static_state_files, key=lambda x: -(x["static_mutable_fields"] + x["static_readonly_collections"]))[:25],
        "domain_contracts_inventory": sorted(domain_contracts, key=lambda x: -x["loc"]),
        "type_counts_by_folder": {k: dict(v) for k, v in sorted(type_counts_by_folder.items())},
        "rough_bidirectional_file_pairs_count": len(two_cycles),
        "rough_bidirectional_file_pairs_sample": sorted(two_cycles)[:40],
        "methodology_note": "Contagens por regex sobre .cs (excluindo bin/ e obj/). Pares bidirecionais e fan-in/fan-out são heurísticas lexicais sobre nomes de arquivos/símbolos, não AST completo; servem de suporte quantitativo à revisão manual/subagente.",
    }

    os.makedirs(os.path.dirname(OUT_PATH), exist_ok=True)
    with open(OUT_PATH, "w", encoding="utf-8") as f:
        json.dump(out, f, indent=2, ensure_ascii=False)

    print(f"STATIC_AUDIT_OK|files={out['total_cs_files_excl_obj_bin']}|loc={out['total_loc']}|non_empty={out['total_non_empty_loc']}|partials={len(out['partial_types_spread'])}|2cycles={len(two_cycles)}|totals={out['totals']}")
    print("TOP5_LOC:", [(x["file"], x["loc"], x["rough_fan_out"], x["rough_fan_in"]) for x in top_loc[:5]])
    print("OUT:", OUT_PATH)


if __name__ == "__main__":
    main()
