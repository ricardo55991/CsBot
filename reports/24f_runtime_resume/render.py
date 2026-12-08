"""Render the audit from the local immutable captures. No game launch."""
import json
import xml.etree.ElementTree as ET
from pathlib import Path
from collections import Counter
from analyze import out, base, digest


def read(name):
    return json.loads((out/name).read_text(encoding="utf-8-sig"))


def fmt(value):
    if value["d"] == 0:
        return "N/A (0/0)"
    return f"{value['n']}/{value['d']} ({100*value['n']/value['d']:.1f}%)"


metric = read("metrics_24F.json")
old = read("metrics_24E.json")
cap = read("capture.json")
ev = read("evaluation.json")
deploy = {row["name"]:row for row in read("deploy.json")}
g = metric["grants"]
sample = len(set(row["round"] for row in g))
legacy_tech = ev["tech_safety_gates"]
coverage = (metric["rounds"] == list(range(1,61)) and metric["runs"] == [cap["run_id"]] and bool(cap["run_started"])
            and not cap["timed_out"] and cap["cs2_active_after"] == 0 and cap["match_completed_flag"]
            and cap["run_dll_sha256"].lower() == deploy["CsBotManager.dll"]["local"].lower()
            and legacy_tech["telemetry_round_coverage_full"] and metric["sha256"] == cap["copied_hashes"]["positioning_v3_tr_single_authority.jsonl"])
thresholds = {"destination":0.80,"dwell":0.80,"readiness":1.0,"on_time":0.70,"restoration":1.0}
failed = [name for name, minimum in thresholds.items() if metric[name]["d"] and metric[name]["value"] < minimum]
detour = metric["official_detour"]
if detour["d"] and detour["value"] > 1.20:
    failed.append("official_detour")
technical = [k for k,v in legacy_tech.items() if not v]
for k in ("authorized_role_rate","route_certified_rate","entry_certified_rate","route_parity_rate"):
    rate = ev[k]
    if len(g) and (rate["denominator"] != len(g) or rate["numerator"] != len(g)):
        technical.append(k)
if metric["unsafe_or_unverified"] or set(metric["overlap_values"]) != {"0"} or (g and set(metric["terminal_residues"]) != {"0"}):
    technical.append("unsafe_or_incomplete_authority_accounting")
incomplete = any(not metric[k]["d"] for k in thresholds) or detour["d"] != metric["destination"]["n"]
if not coverage:
    verdict = "POSITIONING_V3_TR_EXECUTION_AUDIT_INCONCLUSIVE"
elif metric["transaction_anomalies"] or technical or max(Counter(row["round"] for row in g).values(),default=0)>1:
    verdict = "POSITIONING_V3_TR_CERTIFIED_REBIND_FAILED"
elif sample < 5:
    verdict = "POSITIONING_V3_TR_CANARY_SAMPLE_INSUFFICIENT"
elif failed:
    verdict = ("POSITIONING_V3_TR_CERTIFIED_REBIND_IMPROVED_NOT_APPROVED" if metric["destination"]["value"] > old["destination"]["value"] else "POSITIONING_V3_TR_CERTIFIED_REBIND_FAILED")
elif incomplete:
    verdict = "POSITIONING_V3_TR_EXECUTION_AUDIT_INCONCLUSIVE"
else:
    verdict = "POSITIONING_V3_TR_SINGLE_CANARY_APPROVED_FOR_MULTIBOT_PREFLIGHT"
decision = dict(verdict=verdict,coverage=coverage,failed_functional=failed,failed_legacy_technical=technical,zero_support_or_missing=incomplete,distinct_grant_rounds=sample)
(out/"decision.json").write_text(json.dumps(decision,indent=2),encoding="utf-8")
doc = [f"# CsBot · Canary60 da 2B.10.24F em Mirage", "",f"**{verdict}** · AGENT_REVIEWED", "",
       f"A candidata executou {len(metric['rounds'])} rounds com {len(g)} grants em {sample} rounds distintos. O servidor registrou a execução `{cap['run_id']}`. Chegaram ao destino {fmt(metric['destination'])} dos grants. A 24E registrara {fmt(old['destination'])}. São duas partidas com oportunidades diferentes. A comparação é descritiva.", "",
       "## Instalação, armazenamento e testes", "",
       "O diretório dedicado em H: contém o servidor, os modelos, o plugin e seus logs. A biblioteca Steam em H: também contém o cliente do jogo. Em F:, o pipeline MLMove reúne demos, extração e checkpoints. O corpus Mirage reúne shards, manifests e dados de treino. O runner desta partida iniciou o executável dedicado em H:. [Inventário](storage_inventory.json)", "",
       "O launcher interativo inicia serviços auxiliares. O smoke test do servidor chama o debug de cinco rounds. A validação 24F usou a captura de 60 rounds do runner 24C, em diretório próprio e com a identidade da candidata 24F. A captura usou o ambiente TR_SINGLE do projeto, em de_mirage. [Runner](canary.py) · [Ambiente e identidade da sessão](capture.json)", "",
       "O teste temporário de escrita no diretório do plugin completou criação, leitura e remoção. A cópia efetiva substituiu a DLL e o PDB após backup da 24E. O volume e a identidade do processo estão registrados na coleta local. A falha MSB3021 deixou de se reproduzir. Atribuir seu primeiro episódio a um processo, antivírus ou shadow copy exigiria evidência histórica indisponível. [Deploy](deploy.json) · [Identidade local](host_identity.json) · [Backup](predeploy_24e)", "",
       f"- DLL 24E anterior · `{deploy['CsBotManager.dll']['previous'].lower()}`",f"- DLL 24F local, instalada e carregada · `{cap['run_dll_sha256'].lower()}`","","As identidades de modelo TR, dados externos e baseline CT constam na coleta. O perfil Mirage e seu grafo NavMesh têm o mesmo hash na origem e no servidor. [Modelos](model_identity.json) · [MapProfiles](profiles.json)", ""]
for desc,name in [("VSTest no sandbox","targeted.trx"),("VSTest no host","host.trx")]:
    counters=ET.parse(out/name).find(".//{*}Counters").attrib
    result = (f"{counters['passed']}/{counters['executed']} aprovados" if int(counters["executed"]) else "N/A (0 testes executados)")
    doc.append(f"- {desc} · {result}. [{name}]({name})")
tests=read("test_result.json")
bl=read("regression_baseline.json")
cd=read("regression_candidate.json")
baseline={r["method"]:r["status"] for r in bl["results"]}
assert baseline.keys()=={r["method"] for r in cd["results"]}
worse=sum(baseline[r["method"]]=="passed" and r["status"]!="passed" for r in cd["results"])
doc += [f"- Invocação direta das fixtures sintéticas · {tests['passed']}/{tests['discovered']} na candidata. Nos {cd['discovered']} métodos preexistentes comparados pelo nome, houve {worse}/{cd['discovered']} novas falhas. [Testes 24F](test_result.json) · [Base](regression_baseline.json) · [Candidata](regression_candidate.json)", "",
        "O VSTest do sandbox expirou ao conectar ao testhost. A execução no host usou a mesma assembly e o mesmo filtro. O resultado se aplica aos métodos direcionados. [Log no sandbox](vstest.log) · [Log no host](host.log)", "",
        "## Gates da partida", "", "| Medida | 24E · 30 rounds | 24F · 60 rounds | Mínimo |","|---|---:|---:|---:|"]
for key, label in [("destination","Chegada / grants"),("dwell","Dwell completo / chegadas"),("readiness","Pronto / chegadas"),("on_time","ON_TIME / chegadas"),("restoration","Utilidade restaurada / fallbacks")]:
    doc.append(f"| {label} | {fmt(old[key])} | {fmt(metric[key])} | {thresholds[key]:.0%} |")
doc += ["",f"Detour oficial médio da 24F · soma {detour['n']:.6f} / {detour['d']} chegadas com medida = {detour['value']}. Limite 1,20. A definição 24F encerra a distância oficial na chegada que inicia o dwell concluído. A 24E incluía deslocamento posterior nessa medida.", "",
        f"Grants, reservas e liberações são reconciliados por transação, lease e reserva. Divergências encontradas · {len(metric['transaction_anomalies'])}. Gates técnicos legados com falha · {', '.join(technical) or 'nenhum'}. [Transações e denominadores](metrics_24F.json) · [Controle histórico](metrics_24E.json) · [Auditoria técnica](evaluation.json)", "",
        "## Rotas, rebind e causas de fallback","", "| Spot | Chegadas / grants |","|---|---:|"]
for name,value in metric["by_spot"].items():
    doc.append(f"| `{name}` | {fmt(value)} |")
doc += ["",f"Decisões de rota no stream de autoridade · {dict(metric['rebind_decisions'])}. As oportunidades são deduplicadas por execução, round, tick, bot, spot e hash original. Houve {metric['distinct_backtrack_round_slot_spot']} combinações distintas de round, bot e spot com retrocesso. Um rebind certificado ainda depende dos demais critérios de admissão. [Rejeições, sufixos e taxas por rota](metrics_24F.json)", "",
        "| Round | Spot | Desfecho | Movimento total (u) |", "|---:|---|---|---:|"]
for row in g:
    doc.append(f"| {row['round']} | {row['spot']} | {'Chegada · '+str(row['arrival_status']) if row['reached'] else row['fallback_reason']} | {row['total_physical_movement']} |")
doc += ["","## Limites da decisão","",
        f"Os gates funcionais abaixo do limite foram {', '.join(failed) or 'nenhum'}. A comparação entre versões usa a chegada bruta como indicador principal. Fallbacks por mudança do objetivo continuam no denominador. As estatísticas por rota refletem a seleção de oportunidades desta execução. [Decisão](decision.json)", "",
        "O veredito utiliza os limites da 24F e a medida official_detour. O avaliador herdado também aplica regras históricas de abort e timeout e aceita alguns denominadores vazios. Por isso seu status agregado isolado é insuficiente para decidir a 24F.", "",
        "As capturas do servidor e do host são REAL e SCRIPT_CAPTURED. A atribuição causal é INFERRED. A aprovação humana e a entrada em outra fase dependem de decisão do operador.", "",
        "## Reprodução", "", "Com a captura selada, execute na raiz do repositório:", "", "```powershell", "python reports/24f_runtime_resume/analyze.py", "python reports/24f_runtime_resume/render.py", "```","","[Índice de evidências e SHA-256](deliverable_evidence.json)"]
notes = ["## Onde a execução perdeu oportunidades", ""]
forensics = read("forensics.json")
failures = forensics["recovery_grants"]
if failures:
    for failure in failures:
        counts = failure["goals_by_tick"]
        notes.append(f"- R{failure['round']} · alvos no fim do tick e contagem de observações · {dict(counts)}.")
    notes += ["", "R5, R35 e R39 repetiram o bloqueio na NavArea 743, durante a transição STEP_DOWN para `t_spawn_ramp_exit`. Em cada caso o alvo de recuperação apareceu por um tick e o alvo principal voltou. O código classifica `STATIC_OBSTACLE` por velocidade baixa ou stall lateral após excluir outras condições. A classificação localiza o sintoma, e a telemetria disponível deixa a colisão física específica indeterminada. O caso R39 chegou a marcar recuperação bem-sucedida em uma etapa antes de esgotar o processo. A duração de um tick isoladamente é insuficiente para atribuir desincronização. [Cruzamento por tick](forensics.json)", ""]
for row in g:
    event = row.get("last_executor_event") or {}
    if row["fallback_reason"] in {"NEURAL_LOCAL_RECOVERY_EXHAUSTED","NO_USEFUL_RECOVERY_NODE","ROUTE_TIMEOUT"}:
        notes.append(f"- R{row['round']} · {row['fallback_reason']} em {row['spot']}. O executor registrou {event.get('event_type','N/A')}, waypoint {event.get('waypoint_index','N/A')}, NavArea {event.get('nav_area','N/A')} e causa {event.get('block_cause','N/A')}. A autoridade terminou com {row['remaining_nav_distance']} u restantes. A classificação do controlador identifica o sintoma observado.")
    if row["reached"] and row["route"].endswith("same_area"):
        notes.append(f"- R{row['round']} · chegada em rota de mesma área, com distância inicial de {row['initial_nav_distance']} u. O bot acumulou {row['traveled_at_arrival']} u antes da chegada e {row['movement_during_dwell']} u durante o dwell. Esse caso explica por que uma chegada pode ter detour muito abaixo de 1 e por que a média depende da composição das rotas.")
notes += ["","[Autoridade por transação](metrics_24F.json) · [Telemetria do executor](raw/opening_canary_telemetry.jsonl) · [Movimento por tick](raw/canary_authority_ticks.jsonl)", ""]
notes += [f"Entre os sufixos avaliados nas oportunidades de retrocesso, os motivos registrados foram {forensics['rejected_suffix_reasons']}. A unidade de contagem aqui é o sufixo avaliado por decisão. Em B Apps, a única chegada veio da rota original de mesma área. Com zero rebinds certificados, a execução observou rejeição segura e deixa a chegada após rebind sem amostra.", "",
          f"Safety na captura · {ev['ct_neural_grants']} grants CT, {ev['carrier_accepted']} grants a carrier, {ev['overlap']} sobreposições e {ev['residue']} eventos terminais com resíduo. Houve {metric['events']['TR_SPOT_RESERVATION_CREATED']} reservas e {metric['events']['TR_AUTHORITY_RELEASED']} liberações. O marcador de conclusão e os 60 rounds sustentam o encerramento da partida. [Auditoria técnica](evaluation.json)", ""]
notes += ["O caso reproduzível para isolar a causa é a saída do spawn TR para A Ramp. O teste diagnóstico deve reconstruir o caminho até o waypoint 0 a partir da NavArea 743 e confrontar o subgoal do motor com a transição STEP_DOWN. Uma captura local com trace da geometria e posição projetada permite distinguir colisão de alvo inacessível ou de progresso mal medido. O resultado atual identifica o trecho e a sequência de falha, com causa física ainda indeterminada. A calibração dessa rota requer evidência desse teste.", ""]
doc.insert(doc.index("python reports/24f_runtime_resume/render.py"), "python reports/24f_runtime_resume/forensics.py")
doc[doc.index("## Limites da decisão"):doc.index("## Limites da decisão")] = notes
(out/"final_report.md").write_text("\n".join(doc)+"\n",encoding="utf-8")
