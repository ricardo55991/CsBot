#!/usr/bin/env python3
"""Benchmark comparativo V2: Camada 1 (Léxica C#) + Camada 2 (Antes vs Depois com Dicionário Vetorizado) + Pipeline 1->2A.
Usa os 14 TacticIds oficiais de MirageTacticalCatalog.cs e separa Suite A (Calls Naturais) de Suite B (Holdout Difícil inédito).
"""
from __future__ import annotations

import json
import math
import os
import statistics
import time
import unicodedata
import urllib.request
from datetime import datetime, timezone
from pathlib import Path

OLLAMA_URL = os.environ.get("OLLAMA_URL", "http://127.0.0.1:11434/api/generate")
DICT_PATH = Path("src/CsBotManager/TacticalCatalogs/cs2_tactical_dictionary.json")
MODELS = ["lfm3:1.7b", "qwen3:1.7b", "qwen3.5:2b"]

SYSTEM_PROMPT = (
    "Você é um classificador tático de Counter-Strike 2 em PT-BR. "
    "Analise a call do jogador, o glossário do mapa ativo e as táticas candidatas ordenadas por relevância. "
    "Escolha EXATAMENTE 1 tactic_id da lista fornecida. "
    'Responda APENAS um objeto JSON válido no formato {"tactic_id":"ID_EXATO","target_site":"A|B|MID"}.'
)

# Suite A: 20 calls naturais mistas (fáceis + gírias PT-BR) sobre os 14 TacticIds reais da Mirage
SUITE_A_NATURAL = [
    ("TR", "bora fazer um fake A e girar B no shift", "TR_FAKE_A_EXEC_B"),
    ("TR", "faz um default calmo pegando info meio sem entregar", "TR_SLOW_DEFAULT_MAP_CONTROL"),
    ("TR", "rasga o tapete rapido todo mundo B agora", "TR_EXEC_B_APARTMENTS_RUSH"),
    ("TR", "vamos entrar A com smoke cabecinha jungle e ct", "TR_EXEC_A_PALACE_RAMP_SPLIT"),
    ("TR", "domina meio e divide A pelo conector e rampa", "TR_SPLIT_A_MID_TO_CONNECTOR"),
    ("TR", "pega varanda no meio e fecha B junto com tapete", "TR_SPLIT_B_MID_TO_SHORT_CATWALK"),
    ("TR", "faz barulho na caverna e volta no shift pro B", "TR_FAKE_A_EXEC_B"),
    ("TR", "faz um fake B nos apartamentos e entra no A", "TR_FAKE_B_EXEC_A"),
    ("TR", "executa bombsite A completo com palacio e caverna", "TR_EXEC_A_PALACE_RAMP_SPLIT"),
    ("TR", "bora estourar o B sem parar no tapete", "TR_EXEC_B_APARTMENTS_RUSH"),
    ("CT", "joga padrao equilibrado dois no A um meio dois no B", "CT_STANDARD_2_1_2_BALANCED"),
    ("CT", "vamos brigar pelo controle do meio com janela e conector", "CT_MID_AGGRESSIVE_DOMINANCE"),
    ("CT", "eles estao indo so A vamos fazer stack forte no A", "CT_ECO_STACK_GAMBLE_A"),
    ("CT", "joga tres no B de pistola esperando no tapete", "CT_ECO_STACK_GAMBLE_B"),
    ("CT", "joga bem recuado sem dar a cara pra fazer retake junto", "CT_RETAKE_PASSIVE_SETUP"),
    ("CT", "formacao classica 2 1 2 segurando os dois bombs", "CT_STANDARD_2_1_2_BALANCED"),
    ("CT", "pressiona o topo do meio e nao deixa eles pegarem rato", "CT_MID_AGGRESSIVE_DOMINANCE"),
    ("CT", "marca pesado no A travando caverna e palacio", "CT_2_1_2_HEAVY_PALACE_RAMP_A"),
    ("CT", "reforca o bomb B com crossfire esperando o rush no tapete", "CT_2_1_2_HEAVY_ANCHOR_B"),
    ("CT", "recua pros pixels seguros e espera a equipe pra retomar", "CT_RETAKE_PASSIVE_SETUP"),
]

# Suite B: 20 calls HOLDOUT DIFÍCEIS (frases inéditas, indiretas, que NÃO estão nos exemplos do dicionário)
SUITE_B_HOLDOUT = [
    ("TR", "nao vamos ter pressa, abre o mapa e ve onde eles dao brecha", "TR_SLOW_DEFAULT_MAP_CONTROL"),
    ("TR", "taca utilitaria la na rampa pra chamar atencao e depois planta no outro lado", "TR_FAKE_A_EXEC_B"),
    ("TR", "simula pressao nos apartamentos enquanto a bomba vai silenciosa pra A", "TR_FAKE_B_EXEC_A"),
    ("TR", "subimos pela ligacao do meio pra cercar quem ta no bombsite A", "TR_SPLIT_A_MID_TO_CONNECTOR"),
    ("TR", "dois sobem o arco do L e tres explodem pelo tapete ao mesmo tempo", "TR_SPLIT_B_MID_TO_SHORT_CATWALK"),
    ("TR", "todo mundo correndo forte pelos apartamentos sem frear", "TR_EXEC_B_APARTMENTS_RUSH"),
    ("TR", "smoka cabecinha e jungle e entra forte na A", "TR_EXEC_A_PALACE_RAMP_SPLIT"),
    ("TR", "vamos jogar devagarinho pescando um abate antes de decidir", "TR_SLOW_DEFAULT_MAP_CONTROL"),
    ("TR", "atrai a rotacao deles pro A e vira o jogo pro B", "TR_FAKE_A_EXEC_B"),
    ("TR", "cerca o B vindo pelo meio e pela janela do apartamento", "TR_SPLIT_B_MID_TO_SHORT_CATWALK"),
    ("CT", "deixa um em cada ponta e bota tres caras pra brigar pela janela e conector", "CT_MID_AGGRESSIVE_DOMINANCE"),
    ("CT", "estamos de pistola, esconde quase todo mundo colado no bomb A", "CT_ECO_STACK_GAMBLE_A"),
    ("CT", "round eco, aposta tudo com tres jogadores colados esperando no bomb B", "CT_ECO_STACK_GAMBLE_B"),
    ("CT", "nao troca tiro sozinho, fica vivo no fundo pra retomar o site com os cinco", "CT_RETAKE_PASSIVE_SETUP"),
    ("CT", "mantem a distribuicao normal cobrindo A, meio e B sem inventar", "CT_STANDARD_2_1_2_BALANCED"),
    ("CT", "eles tao amassando a rampa, dobra a atencao no bomb A com crossfire", "CT_2_1_2_HEAVY_PALACE_RAMP_A"),
    ("CT", "prepara uma muralha no B com pilar, short e mercado contra o avanco deles", "CT_2_1_2_HEAVY_ANCHOR_B"),
    ("CT", "nao deixa eles respirarem no meio, avanca junto pra dominar o centro", "CT_MID_AGGRESSIVE_DOMINANCE"),
    ("CT", "fica seguro la atras guardando smoke e flash pro pos-plant", "CT_RETAKE_PASSIVE_SETUP"),
    ("CT", "joga certinho dividido dois na A, um no centro e dois na B", "CT_STANDARD_2_1_2_BALANCED"),
]


def normalize_text(text: str) -> str:
    decomposed = unicodedata.normalize("NFD", (text or "").strip().lower())
    cleaned = "".join(c if (c.isalnum() or c.isspace()) else " " for c in decomposed if unicodedata.category(c) != "Mn")
    return " ".join(cleaned.split())


def layer1_lexical_route(team: str, raw_text: str) -> str | None:
    """Espelho exato de MirageTacticalCatalog.TryRouteMapSpecificLexicalCall (Camada 1 C#, ~0.01ms)."""
    text = raw_text.strip().lower()

    def has_any(*kws: str) -> bool:
        return any(k in text for k in kws)

    if team == "TR":
        if has_any("fake a", "finge a", "barulho a", "enganar a"): return "TR_FAKE_A_EXEC_B"
        if has_any("fake b", "finge b", "barulho b", "enganar b"): return "TR_FAKE_B_EXEC_A"
        if has_any("split b", "meio pro b", "l pro b", "catwalk b"): return "TR_SPLIT_B_MID_TO_SHORT_CATWALK"
        if has_any("split a", "meio pro a", "liga pro a", "conector a"): return "TR_SPLIT_A_MID_TO_CONNECTOR"
        if has_any("rush b", "exec b", "bora b", "entra b", "tapete", "apartamento"): return "TR_EXEC_B_APARTMENTS_RUSH"
        if has_any("rush a", "exec a", "bora a", "entra a", "palacio", "palácio", "rampa a"): return "TR_EXEC_A_PALACE_RAMP_SPLIT"
        if has_any("default", "padrao", "padrão", "lento", "controle", "calma", "espera"): return "TR_SLOW_DEFAULT_MAP_CONTROL"
    else:
        if has_any("stack a", "gamble a", "todos no a", "fecha a"): return "CT_ECO_STACK_GAMBLE_A"
        if has_any("stack b", "gamble b", "todos no b", "fecha b"): return "CT_ECO_STACK_GAMBLE_B"
        if has_any("meio agressivo", "domina meio", "dominio meio", "avança meio", "avanca meio", "3 meio"): return "CT_MID_AGGRESSIVE_DOMINANCE"
        if has_any("reforça b", "reforca b", "pesado b", "anchor b", "anti rush b", "segura b"): return "CT_2_1_2_HEAVY_ANCHOR_B"
        if has_any("reforça a", "reforca a", "pesado a", "caverna", "palacio", "palácio", "segura a"): return "CT_2_1_2_HEAVY_PALACE_RAMP_A"
        if has_any("retake", "passivo", "recuado", "guarda util", "joga pelo retake"): return "CT_RETAKE_PASSIVE_SETUP"
        if has_any("2-1-2", "212", "padrao", "padrão", "equilibrado", "default"): return "CT_STANDARD_2_1_2_BALANCED"
    return None


class PyTacticalRetriever:
    """Espelho fiel do TacticalDictionaryRetriever.cs (TF-IDF word+bigram+char3-gram)."""

    def __init__(self, dict_path: Path):
        self.data = json.loads(dict_path.read_text(encoding="utf-8"))
        self.idf: dict[str, dict[str, float]] = {}
        self.vectors: dict[str, list[tuple[dict, dict[str, float]]]] = {}
        self._build_index()

    @staticmethod
    def _extract_features(norm_text: str) -> dict[str, int]:
        counts: dict[str, int] = {}
        words = norm_text.split()
        for i, w in enumerate(words):
            counts["w:" + w] = counts.get("w:" + w, 0) + 2
            if i + 1 < len(words):
                bk = f"b:{w}_{words[i + 1]}"
                counts[bk] = counts.get(bk, 0) + 3
            if len(w) >= 4:
                for c in range(len(w) - 2):
                    ck = "c:" + w[c : c + 3]
                    counts[ck] = counts.get(ck, 0) + 1
        return counts

    @staticmethod
    def _tfidf(feats: dict[str, int], idf: dict[str, float]) -> dict[str, float]:
        vec = {}
        norm_sq = 0.0
        for k, cnt in feats.items():
            if k in idf:
                v = (1.0 + math.log(cnt)) * idf[k]
                vec[k] = v
                norm_sq += v * v
        if norm_sq > 0:
            inv = 1.0 / math.sqrt(norm_sq)
            for k in vec:
                vec[k] *= inv
        return vec

    def _build_index(self) -> None:
        for map_name, mctx in self.data.get("maps", {}).items():
            for team, entries in mctx.get("tactics", {}).items():
                key = f"{map_name}:{team}".lower()
                docs = []
                df: dict[str, int] = {}
                for e in entries:
                    parts = [
                        e["tactic_id"].replace("_", " "),
                        e.get("short_description", ""),
                        e.get("anti_confusion_note", ""),
                    ]
                    parts += e.get("lexical_triggers", []) * 2
                    parts += e.get("semantic_keywords", []) * 2
                    parts += e.get("example_calls", [])
                    feats = self._extract_features(normalize_text(" ".join(parts)))
                    docs.append((e, feats))
                    for f in feats:
                        df[f] = df.get(f, 0) + 1
                n = max(1, len(docs))
                idf = {f: math.log((n + 1.0) / (c + 1.0)) + 1.0 for f, c in df.items()}
                self.idf[key] = idf
                self.vectors[key] = [(e, self._tfidf(feats, idf)) for e, feats in docs]

    def matched_glossary(self, map_name: str, norm_cmd: str) -> dict[str, str]:
        out: dict[str, str] = {}
        for k, v in self.data.get("global_context", {}).get("slang_glossary", {}).items():
            if normalize_text(k) in norm_cmd:
                out[k] = v
        for k, v in self.data.get("maps", {}).get(map_name, {}).get("area_glossary", {}).items():
            if normalize_text(k) in norm_cmd:
                out[k] = v
        return out

    def build_guided_prompt(self, map_name: str, team: str, call_text: str) -> str:
        key = f"{map_name}:{team}".lower()
        norm_cmd = normalize_text(call_text)
        glossary = self.matched_glossary(map_name, norm_cmd)
        expanded = norm_cmd + " " + " ".join(normalize_text(v) for v in glossary.values())
        qvec = self._tfidf(self._extract_features(expanded), self.idf[key])
        ranked = sorted(
            self.vectors[key],
            key=lambda item: sum(qvec.get(k, 0.0) * v for k, v in item[1].items()),
            reverse=True,
        )
        friendly = self.data["maps"][map_name].get("friendly_name", map_name)
        lines = [f"Mapa ativo: {friendly} ({map_name}) | Lado: {team}", f'Call do jogador: "{call_text}"']
        if glossary:
            lines.append("Glossário detectado: " + "; ".join(f"{k}={v}" for k, v in glossary.items()))
        lines.append("Táticas válidas (ordenadas por relevância):")
        for i, (entry, _) in enumerate(ranked, start=1):
            note = f" [{entry['anti_confusion_note']}]" if entry.get("anti_confusion_note") and i <= 3 else ""
            lines.append(f"{i}. {entry['tactic_id']} (site={entry['target_site']}): {entry['short_description']}{note}")
        lines.append('Responda APENAS JSON: {"tactic_id":"ID","target_site":"A|B|MID"}')
        return "\n".join(lines)


def call_ollama(model: str, prompt: str, system: str | None = None, num_predict: int = 48, timeout: float = 20.0) -> dict:
    body: dict = {
        "model": model,
        "prompt": prompt,
        "stream": False,
        "format": "json",
        "think": False,
        "keep_alive": -1,
        "options": {"temperature": 0.0, "num_predict": num_predict, "num_ctx": 1024},
    }
    if system:
        body["system"] = system
    req = urllib.request.Request(
        OLLAMA_URL,
        data=json.dumps(body).encode("utf-8"),
        headers={"Content-Type": "application/json"},
        method="POST",
    )
    t0 = time.perf_counter()
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        data = json.loads(resp.read().decode("utf-8"))
    data["_wall_ms"] = (time.perf_counter() - t0) * 1000.0
    return data


def eval_layer1(cases: list[tuple[str, str, str]]) -> dict:
    matched = 0
    correct = 0
    for team, call_text, expected in cases:
        got = layer1_lexical_route(team, call_text)
        if got is not None:
            matched += 1
            if got == expected:
                correct += 1
    return {
        "layer": "Camada 1 (Léxica C#)",
        "total": len(cases),
        "matched": matched,
        "correct": correct,
        "precision_when_matched": f"{correct}/{matched}" if matched else "N/A",
        "overall_exact": f"{correct}/{len(cases)}",
        "latency_p50_ms": 0.01,
    }


def eval_model_on_suite(model: str, retriever: PyTacticalRetriever, cases: list[tuple[str, str, str]], guided: bool) -> dict:
    call_ollama(model, 'JSON: {"ok":true}', system=SYSTEM_PROMPT if guided else None, num_predict=8, timeout=45.0)
    latencies = []
    valid_json = 0
    exact = 0
    tps_list = []
    pipeline_exact = 0
    pipeline_latencies = []

    for team, call_text, expected in cases:
        ids = [e["tactic_id"] for e in retriever.data["maps"]["de_mirage"]["tactics"][team]]
        if guided:
            prompt = retriever.build_guided_prompt("de_mirage", team, call_text)
            sys_prompt = SYSTEM_PROMPT
        else:
            prompt = (
                f'Classifique a call de CS2 do jogador ({team}) no mapa de_mirage: "{call_text}". '
                f'Responda APENAS JSON: {{"tactic_id":"ID","target_site":"A|B|MID"}} escolhendo 1 ID de: [{", ".join(ids)}].'
            )
            sys_prompt = None

        res = call_ollama(model, prompt, system=sys_prompt, num_predict=48)
        ms = res["_wall_ms"]
        latencies.append(ms)
        if res.get("eval_duration", 0) > 0:
            tps_list.append(res.get("eval_count", 0) / (res["eval_duration"] / 1e9))
        got = ""
        try:
            parsed = json.loads((res.get("response") or "").strip())
            valid_json += 1
            got = str(parsed.get("tactic_id", "")).strip()
        except Exception:
            pass
        if got == expected:
            exact += 1

        # Pipeline combinado: Camada 1 primeiro -> se não casar, usa resposta da Camada 2
        l1 = layer1_lexical_route(team, call_text)
        if l1 is not None:
            if l1 == expected:
                pipeline_exact += 1
            pipeline_latencies.append(0.01)
        else:
            if got == expected:
                pipeline_exact += 1
            pipeline_latencies.append(ms)

    lat_s = sorted(latencies)
    return {
        "model": model,
        "mode": "GUIDED_DICT_VECTOR" if guided else "ZERO_SHOT_RAW",
        "total": len(cases),
        "valid_json": f"{valid_json}/{len(cases)}",
        "exact": f"{exact}/{len(cases)}",
        "exact_count": exact,
        "latency_p50_ms": round(statistics.median(lat_s), 1),
        "latency_p95_ms": round(lat_s[min(len(lat_s) - 1, int(len(lat_s) * 0.95))], 1),
        "avg_tps": round(statistics.mean(tps_list), 1) if tps_list else 0.0,
        "pipeline_l1_plus_model_exact": f"{pipeline_exact}/{len(cases)}",
        "pipeline_avg_latency_ms": round(statistics.mean(pipeline_latencies), 1),
    }


def run_suite(name: str, cases: list[tuple[str, str, str]], retriever: PyTacticalRetriever) -> dict:
    print(f"\n================ {name} ({len(cases)} calls) ================")
    l1 = eval_layer1(cases)
    print(f"Camada 1 (Léxica C#)       | match={l1['matched']}/{l1['total']} | prec={l1['precision_when_matched']} | exact={l1['overall_exact']} | P50=0.01ms")
    results = []
    # Baseline zero-shot do lfm3:1.7b + modo guiado para os 3 modelos
    for model, guided in [("lfm3:1.7b", False), ("lfm3:1.7b", True), ("qwen3:1.7b", True), ("qwen3.5:2b", True)]:
        r = eval_model_on_suite(model, retriever, cases, guided=guided)
        results.append(r)
        tag = f"{model} ({'GUIADO' if guided else 'ANTES '})"
        print(
            f"{tag:26s} | exact={r['exact']:5s} | json={r['valid_json']:5s} "
            f"| P50={r['latency_p50_ms']:6.1f}ms | {r['avg_tps']:5.1f} tok/s "
            f"| Pipe(L1+L2)={r['pipeline_l1_plus_model_exact']} ({r['pipeline_avg_latency_ms']}ms avg)"
        )
    return {"layer1": l1, "models": results}


def main() -> None:
    retriever = PyTacticalRetriever(DICT_PATH)
    report = {
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "data_classification": "REAL",
        "dictionary_path": str(DICT_PATH),
        "suite_a_natural": run_suite("SUITE A - CALLS NATURAIS PT-BR", SUITE_A_NATURAL, retriever),
        "suite_b_holdout": run_suite("SUITE B - HOLDOUT DIFÍCIL INÉDITO", SUITE_B_HOLDOUT, retriever),
    }
    out_path = Path("training_runs/ollama_benchmarks/benchmark_v2_results.json")
    out_path.parent.mkdir(parents=True, exist_ok=True)
    out_path.write_text(json.dumps(report, indent=2, ensure_ascii=False), encoding="utf-8")
    print(f"\nSaved: {out_path}")


if __name__ == "__main__":
    main()
