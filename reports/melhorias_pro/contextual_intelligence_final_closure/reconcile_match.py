"""Reconcile sealed CS2 rounds, raw counters and the existing closure checks."""
import hashlib
import json
import re
from collections import Counter
from pathlib import Path

ROOT = Path.cwd()
OUT = Path(__file__).absolute().parent.relative_to(ROOT).as_posix()
P = Path(OUT)
L = P / 'live_match'
CMD = f'python {OUT}/reconcile_match.py'


def read(p):
    return p.read_text(encoding='utf-8-sig')


def load(p):
    return json.loads(read(p))


def dump(name, data):
    (P / name).write_text(json.dumps(data, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')


def source(file, formula, command=CMD, nature='REAL', **extra):
    assert file.is_file() and file.stat().st_size > 0
    return dict(artifact_path=file.as_posix(), sha256=hashlib.sha256(file.read_bytes()).hexdigest(),
                bytes=file.stat().st_size, reproducible_command=command,
                aggregation_formula=formula, data_nature=nature, **extra)


def checked(condition, name):
    if not condition:
        raise ValueError(f'Divergência: {name}')


match_path = L / 'debug_match_20261219_111905.md'
match = read(match_path)
end = re.compile(r'\[FIM_ROUND\]` internal_round_id=(\d+) \| round_oficial=(\d+) \| Vencedor: (\w+) \| Motivo: `(\w+)`.*?Placar: CT (\d+) x (\d+) TR \| tick=(\d+)')
fields = ('internal_id', 'round', 'winner', 'reason', 'ct_score', 'tr_score', 'tick')
rounds, administrative, economy = [], [], []
current_round = None
for lineno, line in enumerate(match.splitlines(), 1):
    if h := re.match(r'^## .*?Round (\d+) \[Placar:', line):
        current_round = int(h[1])
    if m := end.search(line):
        record = {k: int(v) if v.isdigit() else v for k, v in zip(fields, m.groups())}
        record['source_line'] = lineno
        (administrative if record['reason'] == 'GameCommencing' else rounds).append(record)
    if re.match(r'^\| (CT|TR) \| `', line) and current_round is not None:
        cells = [v.strip(' `') for v in line.strip('|').split('|')]
        if len(cells) == 18 and cells[3] == 'STABILIZED':
            economy.append(dict(round=current_round, team=cells[0], initial=cells[1], final=cells[2],
                                cash_avg_before=int(cells[4].lstrip('$')), cash_avg_after=int(cells[5].lstrip('$')),
                                spend=int(cells[6].lstrip('$')), primaries=int(cells[9]), rifles=int(cells[10]),
                                utilities_value=int(cells[15].lstrip('$')), source_line=lineno))
checked(bool(rounds), 'rounds')
ct_score = tr_score = previous_tick = 0
for expected, row in enumerate(rounds, 1):
    ct_score += int(row['winner'] == 'CounterTerrorist')
    tr_score += int(row['winner'] == 'Terrorist')
    checked((row['ct_score'], row['tr_score'], row['round']) == (ct_score, tr_score, expected)
            and row['tick'] > previous_tick and ct_score + tr_score == expected, 'placar/ticks')
    previous_tick = row['tick']
checked(len({r['internal_id'] for r in rounds}) == len(rounds), 'rounds internos únicos')
economy = [r for r in economy if r['round'] <= len(rounds)]
checked(bool(economy), 'economia por round/time')


def raw(prefix):
    candidates = list(L.glob(f'{prefix}*.json'))
    checked(len(candidates) == 1, prefix)
    return candidates[0], load(candidates[0])


task_f, task = raw('utility_task_audit_')
throw_f, throw = raw('utility_throw_audit_')
ml_f, ml = raw('mlmove_audit_')
rt_f, rt = raw('runtime_events_audit_')
ct_f, ct = raw('positioning_v4_ct_full_team_summary')
tr_f, tr = raw('positioning_v4_full_route_summary')
per_f, per = raw('perception_audit_')
lc_f, lc = raw('utility_lifecycle_audit_')
check_f = L / 'task-58943.log'
match_cmd = L / 'command_58949.log'
controlled_cmd = L / 'command_58943.log'
check_log = read(check_f)
match_run_f = L / 'task-58949.log'
match_run = read(match_run_f)
run = re.search(r'EXITED_NATURAL=(\w+) ELAPSED=(\d+)s AUDIT_FILES=(\d+)', match_run)
build = re.search(r'(\d+) Aviso\(s\)\s+(\d+) Erro\(s\)', check_log)
tests = re.search(r'Com falha:\s*(\d+), Aprovado:\s*(\d+), Ignorado:\s*(\d+), Total:\s*(\d+)', check_log)
scenario_f = P / 'scenarios' / 'utility_scenarios_report_20261219_141830.json'
scenario = load(scenario_f)
checks = scenario['scenarios']
checked(len(checks) == scenario['total_scenarios'] and sum(r['Passed'] for r in checks) == scenario['passed_scenarios'], 'cenários')
s = {r['scenario_id'].split('_')[0]: r for r in scenario['detailed_records']}
x2 = s['X2']['details']
e7 = s['E7']['details']
flash = scenario['flash_safety']['records'][0]
confirmed = [r for r in task['tasks'] if r['GrenadeThrownConfirmed']]
by_side_kind = Counter(f"{r['Side']}:{r['UtilityKind']}" for r in confirmed)
by_lineup = Counter(r['LineupId'] for r in confirmed)
control_count = sum(bool(r['ControlResumed']) for r in confirmed)
physical_count = sum(bool(r['PhysicalMovementObserved']) for r in confirmed)
events = {k:v['trigger_count'] for k,v in rt['events'].items()}
checked(len(confirmed) == task['throws_confirmed'] == throw['total_confirmed_by_event_grenade_thrown'] == events['EventGrenadeThrown'] == lc['total_released'], 'arremessos')
checked(sum(r['DetonationConfirmed'] for r in confirmed) == task['detonations_confirmed'] == lc['total_detonated'] == events['EventSmokegrenadeDetonate'], 'detonações')
checked(sum(r['TacticalEffectVerified'] for r in confirmed) == task['tactical_effects_verified'], 'efeitos')
checked(control_count == task['control_resumed_count'] and physical_count == task['physical_movement_observed_count'], 'continuidade')
checked(len(task['tasks']) == task['tasks_accepted'] and all(r['RoundId'] <= len(rounds) for r in confirmed), 'tarefas aceitas e escopo')
locks = [r for r in throw['recent_rejections'] if r['reason_category'] == 'OBJECTIVE_LOCK']
lock_groups = {}
for r in locks:
    lock_groups.setdefault((r['Slot'], r['LineupId'], r['RawDetail']), []).append(r['Timestamp'])
lock_gaps = [b-a for values in lock_groups.values() for a,b in zip(sorted(values), sorted(values)[1:])]
lock_cancels = [r for r in task['tasks'] if r['CancelOrRejectCategory'] == 'OBJECTIVE_LOCK']
full_eco = [r for r in economy if r['team'] == 'TR' and r['final'] == 'FULL_ECO']
force = [r for r in economy if r['team'] == 'TR' and r['final'] == 'FORCE_BUY']
full_buy = [r for r in economy if r['team'] == 'TR' and r['final'] == 'FULL_BUY']
downgrades = [r for r in economy if (r['initial'],r['final']) == ('FULL_BUY','FORCE_BUY')]

BASELINES = {
    'BotControllerApi.dll': 'd0fe3c696654de54c4bb31341cf7e02c6414108e97295ed99e9663fc653f7849',
    'BotControllerImpl.dll': '3e5cea0532c30b416bb23626b111b22ffdbf63ed251decf7bc91c5705b83b1e2',
    'BotController.dll': 'c957e7cdec12a0e8ee20cb45c18bd1f16d2dfeebf5b5f2324a3adbfabb314756',
    'de_mirage_lineups.json': 'ed6ed3e2588f0760fb05bc0d0bd139ea4a75ca8e944fb344c92e5bba84216b7f',
    'cs2_flash_ballistics.json': '155702d6988a98e7e80c8be085025cbbfc1ea7751cb76e334451e0b58727f879',
    'mlmove_de_mirage.onnx': '6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522',
}
hash_f = L / 'file_hash_observations.json'
hashes = load(hash_f)
matched = sum(r['sha256'] == BASELINES.get(r['name']) for r in hashes if r['location'] == 'server')
dll_from_match = re.search(r'DllSha256:\*\* `([0-9a-f]{64})`', match)[1]
dlls = [r for r in hashes if r['name'] == 'CsBotManager.dll']
dll_parity = len(dlls) == 2 and all(r['sha256'] == dll_from_match for r in dlls)

requirements = []

def req(key, ok, description, reason, evidence, conditional=False):
    requirements.append(dict(requirement_id=key, rule_ref='ESCOPO', description=description,
                             status='PASS' if ok else 'CONDITIONAL' if conditional else 'FAIL',
                             notes=reason, evidence_ids=evidence))


n = len(rounds)
total = len(confirmed)
req('MATCH', n >= 8, 'Mínimo de rounds competitivos completos', f'{n} rounds oficiais; placar parcial TR {tr_score}–{ct_score} CT; interrupção pelo wrapper em {run[2]} s.', ['ROUND','RUN'])
req('REGRESSION', int(build[2]) == 0 and int(tests[1]) == 0 and int(tests[2]) == int(tests[4]) > 0,
    'Build e regressão direcionada', f'{build[2]} erros, {build[1]} avisos; {tests[2]}/{tests[4]} testes filtrados. Não é a suíte completa.', ['BUILD'])
req('PARITY', dll_parity and matched == len(BASELINES), 'Paridade do plugin e artefatos protegidos', f'{matched}/{len(BASELINES)} hashes protegidos coincidem com as referências; DLL local, implantada e registrada no match conferem.', ['HASH','ROUND'])
req('SMOKES', total > 0 and task['tactical_effects_verified'] == total, 'Uso orgânico e efeito das smokes', f'{total}/{task["tasks_planned"]} tarefas planejadas confirmadas; {task["tactical_effects_verified"]}/{total} com efeito verificado pelo coordenador. {by_side_kind["CT:smoke"]} CT e {by_side_kind["TR:smoke"]} TR.', ['TASK','THROW','EVENT','LIFECYCLE'])
req('REPLAY', throw['stuck_replay_detected_count'] == throw['physical_inconsistency_count'] == throw['active_slot_count'] == 0,
    'Replay e integridade física durante a execução', f'{throw["stuck_replay_detected_count"]} presos; {throw["physical_inconsistency_count"]} inconsistências; drift máximo {throw["max_origin_drift_units"]} u em {throw["total_started"]} tentativas iniciadas.', ['THROW'])
req('MLMOVE', ml['enabled_effectively'] and ml['valid_outputs_count'] == ml['total_onnx_inferences'] > 0 and ml['input_nan_or_inf_count'] == ml['output_nan_or_inf_count'] == 0,
    'MLMOVE operacional', f'{ml["valid_outputs_count"]}/{ml["total_onnx_inferences"]} saídas válidas; zero NaN/Inf nos contadores de entradas e saídas.', ['ML'])
req('V4', bool(ct['plans_committed'] and tr['plans_committed']), 'PositioningV4 operacional na partida', f'{ct["plans_committed"]} planos CT e {tr["plans_committed"]} TR nos resumos específicos da sessão. Navegar por spots não comprova autoridade V4.', ['V4CT','V4TR'])
req('SUITE', len(checks) == scenario['passed_scenarios'] and x2['total_scenario_elapsed_s'] < x2['sync_timeout_threshold_s'],
    'Asserções válidas nos 24 cenários', f'Runner reportou {scenario["passed_scenarios"]}/{len(checks)}; X2 compara voo de {x2["smoke_flight_seconds"]:.2f} s, mas a janela desde o commit soma {x2["total_scenario_elapsed_s"]:.2f} s para limite de {x2["sync_timeout_threshold_s"]:.2f} s. Cobertura e ação do avaliador após detonação foram observadas; entrada dentro do prazo não.', ['SCENARIO','X2SOURCE','SYNCSOURCE'])
req('ECO', bool(full_eco and force and full_buy and downgrades), 'Estados econômicos e downgrade', f'TR: FULL_ECO {len(full_eco)}/{n}, FORCE_BUY {len(force)}/{n}, FULL_BUY {len(full_buy)}/{n}; downgrade FULL_BUY → FORCE_BUY no round {downgrades[0]["round"]}. Não atribui downgrade a shortage de smokes sem log causal.', ['ROUND','EVENT'])
req('LOCKS', False, 'Ausência de loops de objetivos críticos', f'{len(locks)} rejeições pré-condição e {len(lock_cancels)} cancelamentos de tarefa (não somar); todos os locks individuais encontrados são Critical_SaveOrPivot. Menor intervalo repetido por slot/lineup/motivo: {min(lock_gaps):.2f} s. Defuse orgânico não observado; sem série individual para os filtros agregados.', ['TASK','THROW','EVENT'], conditional=True)
req('REASSIGN', False, 'Reatribuição em partida', f'{task["reassignments_succeeded"]}/{task["reassignments_triggered"]} bem-sucedidas; snapshot não identifica a causa para cada uma. Cenário X5 é controlado.', ['TASK','SCENARIO'], conditional=True)
req('MOVE', physical_count == total, 'Continuidade após utilitárias', f'Controle {control_count}/{total}; movimento observado {physical_count}/{total}. Ausência de amostra não significa pawn parado: o caminho sem continuação explícita encerra com 0 u sem medir.', ['TASK','MOVESOURCE'], conditional=True)
req('FLASH', False, 'Segurança de flash e margem física', f'Flash orgânica: NÃO OBSERVADO; sem exposição, não há taxa de cegueira. O slot do X3 coincide com o único cegado ({flash["MaxAllyBlindDuration"]:.2f} s); não há melhora física demonstrada. RayTrace sem binding no gate; fail-safe preservado.', ['TASK','SCENARIO'], conditional=True)
req('POSTPLANT', False, 'Preservação contextual do molotov TR em produção', f'E7 cobre decisões do avaliador ({e7["molotov_preserve_no_threat"]["UtilityScore"]:.2f}/{e7["molotov_defuse_deny"]["UtilityScore"]:.2f}); caller de produção encontrado é da reação CT. Não comprova uso TR com os novos sinais.', ['SCENARIO','MOLCALL'], conditional=True)
req('PERCEPTION', False, 'Não vazamento e defesa contextual CT', 'SEM TELEMETRIA causal de coordenadas ocultas, anti-fake, pressão, retake e morte com granada equipada. Contadores de percepção não provam rastreabilidade dos consumidores; loadout/IGL confirma setup, não a execução contextual.', ['PER','ROUND','EVENT','V4CT'], conditional=True)

entries = {
    'ROUND': source(match_path, 'FIM_ROUND com vencedor e placar monotônico, sem GameCommencing; estados/rounds oficiais por time'),
    'RUN': source(match_run_f, 'Tempo decorrido e indicador de término natural do wrapper', command=f'PowerShell original capturado em {match_cmd.as_posix()}'),
    'BUILD': source(check_f, 'Aprovado/Total na saída do filtro; Erro(s) do build Release', command=f'PowerShell original capturado em {controlled_cmd.as_posix()}'),
    'TASK': source(task_f, 'Tarefas confirmadas/planejadas; efeitos/confirmadas; retomadas ou movimentos/confirmadas; reatribuições concluídas/acionadas'),
    'THROW': source(throw_f, 'Arremessos confirmados/iniciados; contagem de locks; drift máximo e inconsistências'),
    'LC': source(lc_f, 'Arremessos liberados e eventos de detonação cumulativos'),
    'EVENT': source(rt_f, 'Contagem dos eventos efetivamente registrados por tipo'),
    'ML': source(ml_f, 'Saídas válidas/inferências; contadores NaN/Inf'),
    'V4CT': source(ct_f, 'plans_committed no resumo CT da sessão'),
    'V4TR': source(tr_f, 'plans_committed no resumo TR da sessão'),
    'PER': source(per_f, 'Contadores de percepção; sem rastreio causal de coordenadas por consumidor'),
    'SCENARIO': source(scenario_f, 'Passed/total do runner; separar janela desde o commit e tempo de voo', command=f'PowerShell original capturado em {controlled_cmd.as_posix()}; {CMD}', protocol='REAL_SERVER_SCRIPTED_SETUP', injected_inputs='SYNTHETIC'),
    'HASH': source(hash_f, 'Hashes iguais/referências protegidas; comparar DLL do disco e do cabeçalho da partida', command=f'Get-FileHash -LiteralPath $file -Algorithm SHA256 (para cada arquivo listado)'),
    'RUNCOMMAND': source(match_cmd, 'Registro original da configuração da partida e critério de parada'),
    'BUILDCOMMAND': source(controlled_cmd, 'Registro original do comando de build, filtro e cenário'),
}
entries['LIFECYCLE'] = entries.pop('LC')
for key, name, detail in (
    ('X2SOURCE', 'Utility/UtilityCoordinationScenarioRunner.FunctionalGaps.cs', 'X2: comparação usa tempo de voo'),
    ('SYNCSOURCE', 'Utility/TrExecuteAndCtAudioModels.cs', 'Timeout usa now - UtilityCommitStartedAt para cobertura pendente'),
    ('MOVESOURCE', 'Utility/UtilityLineupTaskCoordinator.cs', 'RestoringAndContinuing encerra em 0 u sem continuação explícita'),
    ('MOLCALL', 'UtilityAndClockCoordinator.cs', 'Único caller de produção localizado para EvaluatePlayValue é CT')):
    entries[key] = source(Path('src/CsBotManager') / name, detail, nature='INFERRED', protocol='STATIC_SOURCE_INSPECTION')
checked(all(k in entries for r in requirements for k in r['evidence_ids']), 'referências de requisitos')
verdict = ('FAIL' if any(r['status']=='FAIL' for r in requirements) else
           'CONDITIONAL' if any(r['status']=='CONDITIONAL' for r in requirements) else 'PASS')

dump('phase_requirements.json', {'requirements': requirements})
dump('deliverable_evidence.json', {'schema':'csbot.contextual_intelligence_closure.v1','review':'AGENT_REVIEWED',
    'match_capture':'SCRIPT_CAPTURED','readiness': verdict, 'rounds':rounds,'administrative_ends':administrative,
    'economy_team_rounds':economy, 'reconciled':{'confirmed_by_side_kind':by_side_kind,
    'confirmed_by_lineup':by_lineup,'locks':locks,'lock_task_cancellations':lock_cancels,'same_key_lock_gaps_seconds':lock_gaps,
    'events_by_type':events,'protected_baseline_sha256':BASELINES,'hash_observations':hashes,'x2':x2, 'e7':e7,
    'x3_thrower':flash['ThrowerSlot'],'x3_blinded_slots':flash['ActuallyBlindedAllies']},
    'evidences':[dict(evidence_id=k,**v) for k,v in entries.items()]})
lines = ['# Fechamento técnico — inteligência tática contextual', '',
         f'**Prontidão para integração à homologação: `{verdict}`.** Captura automatizada e revisão independente (`SCRIPT_CAPTURED`, `AGENT_REVIEWED`).', '',
         f'Partida sem roteiro em Mirage: **{n} rounds oficiais encerrados**. O wrapper registrou {run[3]} arquivos de auditoria, não {run[3]} rounds completos. O round seguinte ficou parcial; não há vencedor final da partida.', '',
         '## Matriz de evidências', '', '| Critério | Resultado | Evidência |', '| --- | --- | --- |']
for r in requirements:
    links = ', '.join(f'[{k}]({entries[k]["artifact_path"]})' for k in r['evidence_ids'])
    lines.append(f'| {r["description"]} | **{r["status"]}** — {r["notes"]} | {links} |')
lines.extend(['', '## Próxima intervenção, se autorizada', '',
    '- Corrigir X2 para registrar voo, duração total e prazo a partir do commit real. Exercitar a transição antes da cobertura, no limite e após o timeout; não alterar o limite para obter aprovação.',
    '- Confirmar as flags e, sobretudo, a autoridade ativa de PositioningV4 com seus próprios eventos. Amostrar movimento após devolução do controle e ligar sinais legítimos do pós-plant ao caller TR.',
    '- Registrar o motivo individual de reatribuição e locks, decisões de percepção e segurança da flash. Manter o fail-safe e os binários protegidos; só então repetir a validação direcionada no build correspondente.', '',
    f'[Pacote de evidências e hashes]({OUT}/deliverable_evidence.json) · [Script reprodutível]({OUT}/reconcile_match.py). Nenhuma alteração de implementação, deploy ou nova partida nesta auditoria.', ''])
(P / 'final_report.md').write_text('\n'.join(lines), encoding='utf-8')
print(f'rounds={n} TR={tr_score} CT={ct_score} smokes={total} V4={ct["plans_committed"]}/{tr["plans_committed"]} evidence={len(entries)}')
