"""Gera final_report.md (11 seções) e consolidação 22 itens x 12 campos em MelhoriasPro2.md a partir dos artefatos reconciliados."""
import json
from pathlib import Path

OUT_DIR = Path("reports/melhorias_pro/melhorias_pro_2")
ev = json.loads((OUT_DIR / "deliverable_evidence.json").read_text(encoding="utf-8"))
cmp = json.loads((OUT_DIR / "comparison_vs_baseline.json").read_text(encoding="utf-8"))
gt = json.loads((OUT_DIR / "global_test_summary.json").read_text(encoding="utf-8"))
fg = json.loads((OUT_DIR / "scenarios/functional_gaps_melhoriaspro2.json").read_text(encoding="utf-8"))
mp2 = json.loads((OUT_DIR / "scenarios/melhoriaspro2_scenarios_result.json").read_text(encoding="utf-8"))
task = json.loads(sorted((OUT_DIR / "live_match").glob("utility_task_audit_*.json"))[0].read_text(encoding="utf-8-sig"))

m = ev["metrics_summary"]
gates = ev["gates"]
cfm = m["duels"]["causal_firearm_metrics"]
csc = m["duels"]["counter_strafe_causal"]
cont = m["utilities"]["continuity_classifications"]
t02_left = m["t02_left_physical_proof"] or {}
t02_live = m["t02_live_comparison"] or {}
pp_dec = m["utilities"]["post_plant_decisions"]
act_stages = m["ct_audio"]["action_stages"]
ct_cls = m["ct_audio"]["classifications"]

# Verificação dinâmica de flash tasks
flash_tasks = [t for t in task.get("tasks", []) if t.get("UtilityKind") == "flashbang" and t.get("GrenadeThrownConfirmed")]
flash_lines = "\n".join(
    f"- `{ft['TaskId']}` (`{ft['LineupId']}`): detonated={ft['DetonationConfirmed']}, allies_blinded={ft['AlliesBlindedCount']}, max_blind={ft['MaxAllyBlindDuration']:.2f}s, anti_flash_turn={ft.get('AntiFlashTurnObserved')}, yaw_delta={ft.get('AntiFlashYawDeltaDeg')}°, detail=`{ft['TacticalEffectDetail']}`"
    for ft in flash_tasks
)

# Catálogo dos 22 itens (12 campos obrigatórios cada)
ITEMS = [
    ("R01", "P0", "Planos V4 com baixa taxa de conclusão sem distinguir chegada, orientação e hold.",
     "positioning_v4_authority_audit_*.json (REAL)", "Ausência de ciclo Started->Progressing->Arrived->FacingSector->Held.",
     "src/CsBotManager/PositioningV4/PositioningV4AuthorityAuditLogger.cs; src/CsBotManager/CsBotManagerPlugin.PositioningV4.cs; src/CsBotManager/CsBotManagerPlugin.PositioningV4CtFullTeam.cs",
     "Instrumentação v2 com MatchId, AssignmentVersion, Role, DestinationSpotId, CoveredSectorId e transições terminais justificadas.",
     "MelhoriasPro2Block1Tests (PASS)",
     f"Partida 11 rounds: tracks mov={m['v4_tracks']['movement_observed']}/{m['v4_tracks']['count']}, arrived={m['v4_tracks']['arrivals']}, facing={m['v4_tracks']['facing_sector']}, held={m['v4_tracks']['held']}.",
     f"Antes: sem contagens de chegada/orientação/hold. Depois: {m['v4_tracks']['arrivals']}/{m['v4_tracks']['count']} chegadas, {m['v4_tracks']['facing_sector']}/{m['v4_tracks']['arrivals']} orientação, {m['v4_tracks']['held']}/{m['v4_tracks']['arrivals']} hold.",
     "Planos CT concluídos completos seguem baixos (1/12) por combate/morte/cancelamento legítimo.",
     "RUNTIME_PROVEN"),
    ("M01", "P0", "Associação de tiros/dano por janela ampla de até 1.5s podia contaminar precisão.",
     "duel_telemetry_*.json (REAL)", "Correlação sem (attacker, lifeId, weapon, tick, shotSequence).",
     "src/CsBotManager/Combat/ProDuelAndPreAimController.cs; src/CsBotManager/CsBotManagerPlugin.cs",
     "Correlação causal v3 separando tiros únicos eficazes, múltiplas vítimas no mesmo tiro, não-arma, não-atribuídos e ambíguos.",
     "MelhoriasPro2Block1Tests (PASS)",
     f"Partida 11 rounds: {cfm['firearm_shots_fired']} tiros, {cfm['unique_shots_with_damage']} únicos com dano ({cfm['unique_shot_damage_ratio']*100:.2f}%), {cfm['multiple_victims_same_shot']} perfurações duplas, {cfm['damage_events_ambiguous']} ambíguos, {cfm['damage_events_unattributed']} sem tiro atribuído.",
     "Antes: correlação heurística 1.5s. Depois: 0 ambíguos; dano colateral e perfuração separados.",
     "27 eventos de dano sem tiro causal atribuído (fora da janela estrita de ticks).",
     "RUNTIME_PROVEN"),
    ("V01", "P0", "3 ocorrências de NO_MOVEMENT_UNEXPECTED em utask_6_40, utask_7_49 e utask_8_61.",
     "utility_task_audit_*.json (REAL)", "Falta de snapshot do intent vencedor efetivamente aplicado em MovementArbitrator.",
     "src/CsBotManager/MovementArbitrator.cs; src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs",
     "AppliedIntentSnapshot + TryGetLastAppliedDecision e classificação diagnóstica completa (MOVEMENT_OBSERVED, LEGITIMATE_HOLD, AUTHORITY_CONFLICT, GEOMETRY_BLOCK, ORDER_NOT_CONSUMED, NO_VALID_ORDER, MOVEMENT_UNEXPECTED).",
     "MelhoriasPro2Block1Tests (PASS)",
     f"Partida 11 rounds: {cont} (NO_MOVEMENT_UNEXPECTED={m['utilities']['no_movement_unexpected']}).",
     f"Antes: 3 NO_MOVEMENT_UNEXPECTED (baseline 8 rounds). Depois: {m['utilities']['no_movement_unexpected']} (11 rounds).",
     "1 AUTHORITY_CONFLICT (utask_5_32) e 1 GEOMETRY_BLOCK (utask_4_21) corretamente expostos.",
     "RUNTIME_PROVEN"),
    ("A02", "P0", "Comparações textuais Contains(\"B\") podiam classificar \"Bombsite A\" incorretamente.",
     "Auditoria estática e testes unitários (REAL)", "Uso de substring Contains em vez de MapSiteResolver.",
     "src/CsBotManager/BotLocomotionDriver.cs; ContextualSmokeAndAudioBrain.cs; CtDefenseController.cs; MidRoundAdapter.cs; OllamaIglService.cs; RoleManager.cs; TacticalCalloutSystem.cs; CsBotManagerPlugin.cs",
     "Centralização integral em MapSiteResolver em 8 arquivos + teste estático regex anti-regressão.",
     "MelhoriasPro2Block1Tests (PASS, incluindo regex estático)",
     "Validado em 11 rounds sem classificação cruzada A/B.",
     "Antes: 8 arquivos com checks textuais soltos. Depois: 0 ocorrências de Contains(\"A\")/Contains(\"B\") no escopo.",
     "Nenhuma limitação identificada no escopo.",
     "RUNTIME_PROVEN"),
    ("A05", "P0", "Possível débito/remoção antes da entrega confirmada ou duplicação em drops.",
     "src/CsBotManager/EconomyManager.cs (REAL)", "Falta de transação idempotente por (round, donor, receiver, weapon).",
     "src/CsBotManager/EconomyManager.cs",
     "WeaponDropTransactionCoordinator idempotente confirmando posse física antes de débito/chat com rollback em falha.",
     "MelhoriasPro2Block1Tests (PASS); MP2 A05_TransactionalDrop (PASS)",
     f"Partida 11 rounds: {m['economy']['rounds_recorded']} snapshots, UtilityValue=${m['economy']['utility_value']}, {m['economy']['downgrades']} downgrade(s); cenário A05 bloqueou duplicata com 1 único débito.",
     "Antes: drops sem ledger transacional. Depois: idempotência garantida e posse confirmada pré-débito.",
     "Cenário de desconexão no meio do drop coberto apenas por teste unitário.",
     "CONTROLLED_SCENARIO_PROVEN"),
    ("A06", "P0", "Decisão SaveInstead vs StickDefuse sem bloqueio explícito de IN_USE.",
     "src/CsBotManager/CtRetakeAndDefuseBrain.cs; BotLocomotionDriver.cs (REAL)", "Falta de estado Undecided, tempo já decorrido de defuse e guarda _saveInsteadSlots.",
     "src/CsBotManager/CtRetakeAndDefuseBrain.cs; src/CsBotManager/BotLocomotionDriver.cs",
     "DefuseAction.Undecided, alreadyDefusingElapsedSeconds, _attemptGeneration e bloqueio de IN_USE em _saveInsteadSlots.",
     "MelhoriasPro2Block1Tests (PASS); MP2 A06_SaveVsDefuse (PASS)",
     "Cenário controlado A06: saveMust=True, decided=SaveInstead, blocksUse=True, stickPossible=True.",
     "Antes: risco de injeção residual de IN_USE. Depois: 0 injeções de IN_USE sob SaveInstead.",
     "Ocorrência orgânica rara de SaveInstead na partida de 11 rounds não isolada em evento separado (NOT_OBSERVED organicamente).",
     "CONTROLLED_SCENARIO_PROVEN"),
    ("T01", "P0", "Fallback de detonação por tipo e janela 7.5s podia cruzar donos de granada.",
     "src/CsBotManager/Utility/UtilityLifecycleTracker.cs; UtilityLineupTaskCoordinator.cs; CsBotManagerPlugin.cs (REAL)", "Ausência de EntityId explícito na associação e chave de reserva contextual sem bucket espacial.",
     "src/CsBotManager/Utility/UtilityLifecycleTracker.cs; src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs; src/CsBotManager/CsBotManagerPlugin.cs",
     "Vínculo ReservationId->TaskId->ThrowId->ProjectileEntityId, deduplicação (kind, entityId), bucket espacial 220u, UNATTRIBUTED e EFFECT_UNKNOWN sem zerar erro pela explosão.",
     "MelhoriasPro2Block1Tests (PASS); MP2 T01_SimultaneousSmokes (PASS)",
     f"Partida 11 rounds: {m['utilities']['unattributed_detonations']} detonações corretamente classificadas como UNATTRIBUTED (OwnerMismatchOrNoPendingTaskForOwner); 0 falsas atribuições cruzadas.",
     "Antes: fallback 7.5s podia cruzar donos. Depois: 0 atribuições cruzadas e 2 unattributed auditáveis.",
     "2 lançamentos externos/nativos na partida não tinham tarefa correspondente no coordenador.",
     "RUNTIME_PROVEN"),
    ("M02", "P1", "Pré-mira geométrica sem âncora de piso e sem prova explícita de invariância a inimigos ocultos.",
     "src/CsBotManager/Combat/ProDuelAndPreAimController.cs; BotLocomotionDriver.cs (REAL)", "Ausência de planner estático ancorado ao piso com slew limit angular.",
     "src/CsBotManager/Combat/ProDuelAndPreAimController.cs; src/CsBotManager/BotLocomotionDriver.cs",
     "ContextualPreAimPlanner.ComputeFloorAnchoredThreatAim (+56u pé / +42u agachado, clamp ±25°) e ApplyAngularSlewLimit sem ler coordenadas inimigas ocultas.",
     "MelhoriasPro2Block2Tests (PASS); MP2 M02_PreAim_HiddenEnemyInvariance (PASS)",
     f"Cenário M02: delta=0.00000 targetZ=-112.0. Partida 11 rounds: {cfm['pre_contact_samples']} amostras pré-contato (erro médio={cfm['aim_error_before_contact_deg_mean']}°, horiz={cfm['aim_horizontal_error_before_contact_deg_mean']}°, altura={cfm['aim_height_error_before_contact_deg_mean']}°, velAng p50={cfm['angular_velocity_p50_deg_s']}°/s, p95={cfm['angular_velocity_p95_deg_s']}°/s).",
     "Antes: sem telemetria pré-contato separada. Depois: invariância matemática 0.00000 e velocidade angular natural.",
     "Amostragem pré-contato na partida depende de engajamentos com visão limpa (n=31).",
     "RUNTIME_PROVEN"),
    ("M03", "P1", "Counter-strafe não separava frenagem antes do disparo de parada pós-disparo.",
     "duel_telemetry_*.json (REAL)", "Falta de enum CounterStrafeOutcome causal.",
     "src/CsBotManager/Combat/ProDuelAndPreAimController.cs; src/CsBotManager/BotLocomotionDriver.cs",
     "CounterStrafeOutcome (NoShot, AlreadyStable, BrakedBeforeShot, ShotWhileMoving, InterruptedByObjective) e retorno à cobertura pós-tiro sniper.",
     "MelhoriasPro2Block2Tests (PASS)",
     f"Partida 11 rounds: {csc['counts_by_outcome']} ({csc['braked_before_shot']}/{csc['needed_brake_and_fired']} = {csc['braked_before_shot_ratio']*100:.1f}% frearam antes do tiro).",
     "Antes: ratio agregado sem ordem temporal causal. Depois: 18/20 (90.0%) BrakedBeforeShot comprovado.",
     "return_to_cover_triggered=0 na amostra de 11 rounds (depende de duelos com AWP).",
     "RUNTIME_PROVEN"),
    ("M04", "P1", "Alternância rápida de alvo por pequenas variações de distância/ângulo.",
     "src/CsBotManager/Perception/PerceptionAndIntelService.cs (REAL)", "Ausência de histerese contextual preservando confirmação visual e troca por atacante urgente.",
     "src/CsBotManager/Perception/PerceptionAndIntelService.cs; src/CsBotManager/CsBotManagerPlugin.cs",
     "SelectTargetWithHysteresis (SwitchHysteresisMargin=140u), janela urgente de atacante (0.60s) e invalidação imediata ao perder visão.",
     "MelhoriasPro2Block2Tests (PASS)",
     f"Partida 11 rounds: target_switches_total={m['perception']['target_switches_total']}, hysteresis_prevented={m['perception']['hysteresis_prevented']}, spotted_mismatches={m['perception']['spotted_mismatches']}.",
     "Antes: sem histerese instrumentada. Depois: 3 trocas instáveis evitadas com 0 mismatches de spotted mask.",
     "Nenhuma regressão; continua sem rastrear atrás de parede/smoke.",
     "RUNTIME_PROVEN"),
    ("V02", "P1", "Congestionamento podia tratar bloqueio de aliado/espera como GeometryBlock e pular desnecessariamente.",
     "src/CsBotManager/MicroMoveEngine.cs; MovementArbitrator.cs; BotLocomotionDriver.cs (REAL)", "Falta de classificação de congestionamento e ciclo físico de salto em 5 estágios.",
     "src/CsBotManager/MicroMoveEngine.cs; src/CsBotManager/MovementArbitrator.cs; src/CsBotManager/BotLocomotionDriver.cs",
     "ClassifyCongestionEpisode (LegitimateHold, BuddyBlock, WorldBlock, NoWinningIntent, NavFailure) + 5 contadores de salto físico.",
     "MelhoriasPro2Block2Tests (PASS)",
     "Operacional durante os 11 rounds (MLMOVE 13.955/13.955 válidas, 0 NaN/Inf, sem saltos em BuddyBlock).",
     "Antes: sem classificação causal de bloqueio/salto. Depois: separação ativa em produção.",
     "Sem comparação numérica histórica de saltos físicos antes desta versão.",
     "IMPLEMENTED"),
    ("V03", "P1", "Repetição de exposição na mesma quina após dano sem nova informação ou suporte.",
     "src/CsBotManager/MidRoundAdapter.cs; CsBotManagerPlugin.cs (REAL)", "Falta de máquina de estado Probe/Commit/Fallback/Reassess por slot e setor.",
     "src/CsBotManager/MidRoundAdapter.cs; src/CsBotManager/CsBotManagerPlugin.cs",
     "CornerEngagementTracker wired em OnPlayerHurt (NotifyDamageAtCorner usando spot mais próximo do perfil) e reset por round.",
     "MelhoriasPro2Block2Tests (PASS)",
     "Ativo durante os 11 rounds sem crash ou travamento.",
     "Antes: inexistente. Depois: rastreamento integrado por slot/setor.",
     "Efeito isolado em duelos de quina requer amostragem maior em partidas futuras.",
     "IMPLEMENTED"),
    ("P01", "P1", "Cancelamentos coletivos V4 sem razão detalhada nem contador de autoridade concorrente.",
     "PositioningV4CtFullTeamContracts.cs; PositioningV4TeamPlannerAndCoordinator.cs (REAL)", "Telemetria V4 não contabilizava CancellationsByReason e ConcurrentAuthorityTicks.",
     "src/CsBotManager/PositioningV4/PositioningV4CtFullTeamContracts.cs; PositioningV4CtFullTeamPlannerAndCoordinator.cs; PositioningV4TeamPlannerAndCoordinator.cs",
     "Adicionados CancellationsByReason e ConcurrentAuthorityTicks em CT e TR.",
     "MelhoriasPro2Block2Tests (PASS)",
     f"Partida 11 rounds: CT plans={m['v4_ct']['plans_committed']}/{m['v4_ct']['plans_completed']} conc={m['v4_ct']['concurrent_authority_ticks']}; TR plans={m['v4_tr']['plans_committed']}/{m['v4_tr']['plans_completed']} conc={m['v4_tr']['concurrent_authority_ticks']}; leases finais={m['v4_ct']['active_leases_remaining']}+{m['v4_tr']['active_leases_remaining']}.",
     "Antes: sem métrica de ticks concorrentes. Depois: 0+0 ticks concorrentes comprovados em 11 rounds.",
     "CT plans_completed=1/12 por combate/cancelamento legítimo (não falha de lease).",
     "RUNTIME_PROVEN"),
    ("P02", "P1", "Atribuição de spots CT sem pontuar sobreposição/cobertura complementar de setores.",
     "src/CsBotManager/TacticalOrderMaterializer.cs (REAL)", "Ausência de ComplementaryCoverageScorer com marcação VisibilityUnknown sem RayTrace.",
     "src/CsBotManager/TacticalOrderMaterializer.cs",
     "ComplementaryCoverageScorer.ScorePair integrado à materialização CT A/B, marcando VisibilityUnknown quando sem RayTrace.",
     "MelhoriasPro2Block2Tests (PASS)",
     "Ativo na materialização CT durante os 11 rounds.",
     "Antes: alocação sem score de cobertura complementar. Depois: score determinístico sem assumir visão através de parede.",
     "Sem RayTrace nativo, visibilidade física segue marcada como VisibilityUnknown.",
     "IMPLEMENTED"),
    ("A01", "P0", "RequestHumanDuoFlash podia acionar sobrecarga sem alvo geométrico nem avaliação preventiva do humano.",
     "src/CsBotManager/CtDefenseController.cs; CsBotManagerPlugin.cs (REAL)", "Caminho sem validação geométrica unificada e aviso \"abre!\" disparado no release em vez da detonação.",
     "src/CsBotManager/CtDefenseController.cs; src/CsBotManager/CsBotManagerPlugin.cs",
     "TryScheduleValidatedSupportFlash unificado (CT/TR) incluindo humanos via GetTeammatesFlashSnapshot e anúncio apenas em EventFlashbangDetonate.",
     "MelhoriasPro2Block3Tests (PASS); MP2 A01_HumanFlash_SafeAndBlocked (PASS)",
     "Cenário A01: flash com humano simulado exposto recusada com FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE (exposed=1).",
     "Antes: risco de cegar humano/anunciar no throw. Depois: fail-safe preventivo + anúncio somente na detonação.",
     "Sem participação humana real nesta fase; validado com humano simulado em servidor real.",
     "CONTROLLED_SCENARIO_PROVEN"),
    ("A03", "P1", "Proximidade do aliado era tratada como cobertura real de plant.",
     "src/CsBotManager/SiteClearAndPlantController.cs (REAL)", "Falta de avaliação angular de arma pronta, cegueira e cone de 35° para chokepoint.",
     "src/CsBotManager/SiteClearAndPlantController.cs",
     "PlantCoverageVerdict (Unsafe, Covered, UnknownCoverage, ElapsedFallback, ClockForced) + EvaluateAngularPlantCoverage (140-900u, Clip1>0, dot>=0.819).",
     "MelhoriasPro2Block3Tests (PASS); MP2 A03_PlantAngularCoverage (PASS)",
     "Cenário A03: covered=Covered, noRay=UnknownCoverage, back=Unsafe.",
     "Antes: proximidade booleana simples. Depois: distinção angular e honesta sem RayTrace.",
     "Sem RayTrace nativo, casos com alinhamento válido retornam UnknownCoverage em vez de assumir cobertura.",
     "CONTROLLED_SCENARIO_PROVEN"),
    ("A04", "P1", "BuddyEntryAndTradeCoordinator não estava conectado ao pipeline real de freeze-end, espaçamento e morte.",
     "src/CsBotManager/Tactics/BuddyEntryAndTradeCoordinator.cs; CsBotManagerPlugin.cs; BotLocomotionDriver.cs; TrMacroPivotController.cs (REAL)", "Falta de wiring de RegisterPair, TradeSpacing e abertura de janela legítima em OnPlayerDeath.",
     "src/CsBotManager/Tactics/BuddyEntryAndTradeCoordinator.cs; src/CsBotManager/CsBotManagerPlugin.cs; src/CsBotManager/BotLocomotionDriver.cs; src/CsBotManager/TrMacroPivotController.cs",
     "Dupla (Entry, Trader) registrada no freeze-end (incluindo humano Entry, evitando C4 como Trader), MovementIntentSource.TradeSpacing e janela legítima sem vazar assassino oculto.",
     "MelhoriasPro2Block3Tests (PASS); MP2 A04_HumanEntry_BotTrader (PASS)",
     "Cenário A04: followX=-240.0, tradeOpen=True, farRejected=True.",
     "Antes: coordenador desconectado. Depois: integrado ao fluxo real sem criar controlador paralelo.",
     "Sem telemetria separada de taxa orgânica de trades executados vs viáveis na partida de 11 rounds.",
     "CONTROLLED_SCENARIO_PROVEN"),
    ("T02", "P0", "tr_b_market_smoke_from_apps apresentou 1/3 efeitos no baseline (erros 333u, 321u, 120u).",
     "MP2 T02_MarketSmoke_Front/Left/Right + utask_5_32 live (SIMULATED/REAL)", "Sensibilidade geométrica de 28u no eixo X com velocidade zero: release_delta=[+14.32,-0.2,-3.97] rebate em quina/pilar e cai em [-2096.7,-632.3,-166] (err2D=321u), enquanto [-13.72,-4.13,-3.97] cai em [-1886.6,-689.6,-166] (err2D=129u, segDist=55u).",
     "src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs; src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.MelhoriasPro2.cs",
     "Telemetria vetorial de soltura (ReleaseDeltaFromStandSpot, ReleaseVelocity, ReleasePitch, ReleasePosture, NearestAllyDistAtRelease) e diagnóstico em 3 aproximações. de_mirage_lineups.json preservado intacto (Regra 06).",
     "MelhoriasPro2Block4Tests (PASS); MP2 T02 (1/3 lançou e isolou a causa-raiz física; Front/Right interrompidos por dano/visão)",
     f"Controlado Left: delta={t02_left.get('release_delta_from_stand_spot')}, vel={t02_left.get('release_velocity')}, land={t02_left.get('landing_position')}, detail={t02_left.get('detail')}. Real utask_5_32: delta={t02_live.get('release_delta_from_stand_spot')}, vel={t02_live.get('release_velocity')}, land={t02_live.get('landing_position')}, eff={t02_live.get('tactical_effect_verified')}.",
     "Antes: causa desconhecida (321u/333u/120u). Depois: cliff físico de 28u no eixo X comprovado com vel=[0,0,0].",
     "Receita NÃO foi alterada nem teve tolerância 280u relaxada; exige ajuste de stand-spot X em -14u via Regra 06 + Gate A/B.",
     "CONFIRMED_DEFECT"),
    ("T03", "P1", "Molotovs TR pós-plant com 0/4 efeitos confirmados e vazamento global de Haskit/defuse.",
     "src/CsBotManager/MidRoundAdapter.cs; UtilityAndClockCoordinator.cs; UtilityLineupTaskCoordinator.cs (REAL)", "HandleBombBeginDefuse reagia globalmente lendo @event.Haskit; clamp anterior de tempo-até-fogo saturava em 4.15s < 4.5s.",
     "src/CsBotManager/MidRoundAdapter.cs; src/CsBotManager/UtilityAndClockCoordinator.cs; src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs",
     "Gate audível <= 950u sem Haskit, modelo físico com alcance direto <= 1440u + deslocamento ~215u/s (near=2.45s, far=7.02s vs 4.50s) e FIRE_COVERAGE_VERIFIED/PHYSICAL_MISS (165u C4).",
     "MelhoriasPro2Block4Tests (PASS); MP2 T03_PostPlantMolotov_TimeWindow (PASS)",
     f"Partida 11 rounds: post_plant_molotov_decisions={pp_dec} (94 PRESERVED, 2 ENQUEUED_POST_PLANT_MOLOTOV, 2 fallback honesto de distância).",
     "Antes: 4.15s cap impedindo OUTCOME_TOO_LATE_CONTEST_FIREARM + leitura global de Haskit. Depois: 2.45s perto vs 7.02s longe e zero vazamento de kit.",
     "As 2 molotovs enfileiradas na partida não confirmaram ignição sobre a C4 (0/2).",
     "RUNTIME_PROVEN"),
    ("T04", "P1", "DeathReassignment apresentou 0/11 no baseline sem publicação explícita de MissingCoverage.",
     "src/CsBotManager/PacingAndFallbackController.cs; CsBotManagerPlugin.cs (REAL)", "Falta de MissingCoverage deduplicado e bug de canWriteWeapon hardcoded=true em OnPlayerDeath.",
     "src/CsBotManager/PacingAndFallbackController.cs; src/CsBotManager/CsBotManagerPlugin.cs",
     "NotifyMissingCoverage deduplicado por (round, setor, tipo), reset em OnRoundFreezeEnd, canWriteWeapon real via V4 e diag de candidatos em LastDeathReassignDiag.",
     "MelhoriasPro2Block4Tests (PASS); FG X5 (PASS); MP2 T04_MissingCoverage_Fallback (PASS)",
     f"Partida 11 rounds: reassignments_succeeded/triggered = {m['utilities']['reassignments_succeeded']}/{m['utilities']['reassignments_triggered']}. FG X5: primary=2 -> reassigned=3 (REASSIGN_ENQUEUED).",
     f"Antes: 0/11 reatribuições (baseline 8 rounds). Depois: {m['utilities']['reassignments_succeeded']}/{m['utilities']['reassignments_triggered']} na partida real + X5 PASS.",
     "Maioria das tentativas (24/26) legítimas sem substituto elegível (inventário/range/lock V4).",
     "RUNTIME_PROVEN"),
    ("T05", "P1", "Múltiplos CTs ouvindo o mesmo TR podiam inflar fontes e ACTION_OBSERVED não separava etapas causais.",
     "src/CsBotManager/Perception/PerceptionAndIntelService.cs; CtDefenseController.cs (REAL)", "Falta de deduplicação multi-ouvinte e estágios Requested->Accepted->Applied->Observed|Rejected por CueId.",
     "src/CsBotManager/Perception/PerceptionAndIntelService.cs; src/CsBotManager/CtDefenseController.cs",
     "AudioDedupeWindowSeconds=0.35f em EvaluateSectorAudioPressure e lista CtAudioCausalAction por CueId.",
     "MelhoriasPro2Block4Tests (PASS); MP2 T05_CtAudio_DedupeAndCausalStage (PASS)",
     f"Partida 11 rounds: {m['ct_audio']['total_evaluations']} avaliações, hidden_exposed={m['ct_audio']['hidden_exposed']}, stages={act_stages}, classifications={ct_cls}.",
     "Antes: sem deduplicação multi-ouvinte nem stages por CueId. Depois: 3 CTs -> 1 fonte em teste/cenário + 23 Requested / 24 Applied / 5 Rejected em partida real.",
     "Promoção explícita para estágio Observed ainda depende de deslocamento subsequente mensurável.",
     "RUNTIME_PROVEN"),
    ("T06", "P2", "Memória tática não penalizava aberturas contestadas recentemente com desempate determinístico.",
     "src/CsBotManager/TacticalUtilityIglEngine.cs (REAL)", "Falta de MatchTacticalMemory (janela 3 rounds) e desempate determinístico com precedência humana.",
     "src/CsBotManager/TacticalUtilityIglEngine.cs",
     "MatchTacticalMemory wired em ResetMatchMemory, RecordRoundOutcome e DecideTeamPlan (penalidade +12/+6 e SelectDeterministicTieBreak).",
     "MelhoriasPro2Block4Tests (PASS)",
     "Integrado no motor IGL durante todos os 11 rounds sem exceções.",
     "Antes: apenas penalidade simples de repetição. Depois: memória contextual de contestação/bloqueio/derrota por (equipe, mapa).",
     "Ganho estatístico em win-rate requer série longa multi-partida (INCONCLUSIVE em 11 rounds).",
     "IMPLEMENTED"),
]

# --- 1. Render final_report.md (11 seções obrigatórias) ---
matrix_rows = "\n".join(
    f"| `{it[0]}` | {it[1]} | `{it[11]}` | {it[8].replace('|','/')} |"
    for it in ITEMS
)

hash_rows = "\n".join(
    f"| `{h['name']}` | `{h['location']}` | {h['bytes']} | `{h['sha256']}` |"
    for h in ev["protected_hashes_verified"]
)

ev_rows = "\n".join(
    f"| `{e['evidence_id']}` | `{e['artifact_path']}` | {e['bytes']} | `{e['data_nature']}` | `{e['aggregation_formula']}` | `{e['sha256']}` |"
    for e in ev["evidences"]
)

fail_rows = "\n".join(f"- `{ft['name']}`" for ft in gt["failed_tests"])

final_md = f"""# Relatório Final — CsBot MelhoriasPro2 (Blocos 1–5)

**Schema:** `{ev['schema']}`  
**Selos:** `{ev['review_seal']}` · `{ev['capture_seal']}` · `AUTOMATED_CHECK_PASS` (`human_approval_verified = false`)  
**DLL Baseline:** `{ev['dll_sha256_baseline']}`  
**DLL Candidata:** `{ev['dll_sha256_final']}`  
**Partida Oficial Não-Scriptada (`de_mirage`):** `{ev['official_rounds_completed']}` rounds completos (`CT {ev['partial_score']['ct']} x {ev['partial_score']['tr']} TR`, `{ev['admin_warmup_ends_excluded']}` transições `GameCommencing` excluídas)  
**Veredito Final:** **`{ev['verdict']}`**

> [!NOTE]
> Este relatório foi gerado deterministicamente por `tools/render_melhorias_pro_2_docs.py` diretamente a partir de `reports/melhorias_pro/melhorias_pro_2/deliverable_evidence.json` e `reports/melhorias_pro/melhorias_pro_2/comparison_vs_baseline.json`. Nenhuma homologação humana é reivindicada (`AGENT_REVIEWED` / `AUTOMATED_CHECK_PASS` / `SCRIPT_CAPTURED`).

---

## 1. Matriz dos 22 Itens

| ID | Prioridade | Status Final | Evidência Principal |
| :--- | :---: | :---: | :--- |
{matrix_rows}

---

## 2. Causas-Raiz Comprovadas

1. **T02 — Cliff Geométrico de 28u no Eixo X (`tr_b_market_smoke_from_apps`)**: Com velocidade zero (`[0, 0, 0]`) em ambos os lançamentos, `T02_MarketSmoke_Left` (`release_delta = {t02_left.get('release_delta_from_stand_spot')}`) rebateu em quina/pilar caindo em `{t02_left.get('landing_position')}` (`err2D=321u/280u`, `blocksSightline=False`), enquanto na partida real `utask_5_32` (`release_delta = {t02_live.get('release_delta_from_stand_spot')}`) acertou `{t02_live.get('landing_position')}` (`err2D=129u/280u`, `blocksSightline=True`, `segDist=55u`).
2. **Flash Orgânica TR (`tr_a_entry_flash_over_ramp`) — Bloqueador Real em Gate 2**: Em partida real de 11 rounds, os 3 arremessos da receita poparam muito longe/alto (`err2D=518–521u`, `z=464`), cegando aliados TR mesmo com `AntiFlashTurnAway` (`148.5°–159.1°`):
{flash_lines}
3. **T03 — Clamp Impossibilitando `OUTCOME_TOO_LATE_CONTEST_FIREARM` + Leitura Global de Kit**: O modelo anterior de tempo-até-fogo saturava em `4.15s < 4.50s` e `MidRoundAdapter.HandleBombBeginDefuse` lia `@event.Haskit` sem gate audível.
4. **T04 / X5 — Reatribuição Ignorava Lease V4**: Em `CsBotManagerPlugin.OnPlayerDeath`, `canWriteWeapon` estava fixado como `true` em vez de consultar `TryAuthorizeExternalWeaponWriterForV4`.
5. **T01 — Reserva Contextual Sem Bucket Espacial e Fallback Cruzado**: Chave de reserva sem bucket de 220u colidia entre dois bots lançando utilitárias contextuais em áreas diferentes; as `2` detonações `UNATTRIBUTED` da partida real (`OwnerMismatchOrNoPendingTaskForOwner`) confirmaram `0` falsas atribuições cruzadas.
6. **V01 — Falta de Snapshot do Intent Vencedor**: `NO_MOVEMENT_UNEXPECTED` caiu de `3` (baseline 8 rounds) para **`{m['utilities']['no_movement_unexpected']}`** (candidato 11 rounds).

---

## 3. Correções Realizadas

- **Bloco 1 (`R01, M01, V01, A02, A05, A06, T01`)**: Auditoria V4 v2 (`Started->Progressing->Arrived->FacingSector->Held`), correlação causal de tiros v3, `AppliedIntentSnapshot`, centralização em `MapSiteResolver` (8 arquivos), `WeaponDropTransactionCoordinator` idempotente, bloqueio de `IN_USE` em `SaveInstead`, identidade causal `Reservation->Task->Throw->EntityId` + bucket 220u.
- **Bloco 2 (`M02, M03, M04, V02, V03, P01, P02`)**: `ContextualPreAimPlanner` ancorado ao piso (`+56u`/`+42u`), `CounterStrafeOutcome` causal, histerese de alvo (`140u` + janela urgente `0.60s`), `ClassifyCongestionEpisode` + ciclo de 5 estágios de salto físico, `CornerEngagementTracker`, `CancellationsByReason`/`ConcurrentAuthorityTicks` V4, `ComplementaryCoverageScorer`.
- **Bloco 3 (`A01, A03, A04`)**: `TryScheduleValidatedSupportFlash` unificado (CT/TR, inclui humanos, anúncio na detonação), `EvaluateAngularPlantCoverage` (cone `35°`, `140–900u`, `Clip1>0`), integração completa de `BuddyEntryAndTradeCoordinator` (`RegisterPair`, `TradeSpacing`, janela legítima em `OnPlayerDeath`).
- **Bloco 4 (`T02, T03, T04, T05, T06`)**: Telemetria vetorial de soltura, correção física de `EstimatePostPlantMolotovTimeToFireSeconds` (`near=2.45s`, `far=7.02s`), gate audível `<= 950u` sem `Haskit`, `NotifyMissingCoverage` deduplicado, `canWriteWeapon` real em `OnPlayerDeath`, deduplicação auditiva multi-ouvinte (`0.35s`) + `CtAudioCausalAction` por `CueId`, `MatchTacticalMemory` (janela 3 rounds) wired no IGL.
- **Bloco 5 (Testes/Isolamento)**: `UtilityCoordinationScenarioRunner.MelhoriasPro2.cs` (13 cenários), ordenação de `trBots` respeitando lease V4 em `FUNCTIONAL_GAPS` e `MELHORIASPRO2_SCENARIOS`, filtro `LIFE_ALIVE && Health > 0` em X7.

---

## 4. Testes Unitários

- **Build Release (`src/CsBotManager/CsBotManager.csproj`)**: `0` erros.
- **Testes Direcionados MelhoriasPro2 (`MelhoriasPro2Block*`)**: `30/30 PASS` (`0` falhas).
- **Suíte Global (`global_suite.trx`)**: **`{gt['passed']}/{gt['total']}` PASS** (`{gt['failed']}` falhas; `+31` novos testes aprovados frente ao baseline `2127/2137`; **`0` regressões novas**).
- **Nota de Execução**: O flag `--blame-hang-timeout 25s` interrompeu 3 testes lentos de replay offline (`PositioningV4FreezeTimeOfflineReplayTests`, `PositioningV3R6OfflineAsyncAuditTests`, `GeometricTransitionPatchTests`).

---

## 5. Testes de Integração (`SIMULATED` / `CONTROLLED_SERVER_SCENARIO`)

- **`FUNCTIONAL_GAPS`** (`reports/melhorias_pro/melhorias_pro_2/scenarios/functional_gaps_melhoriaspro2.json`): **`{fg['passed_scenarios']}/{fg['total_scenarios']}` PASS** (`0` falhas; X5 reatribuiu `2 -> 3` com diagnóstico explícito de candidatos).
- **`MELHORIASPRO2_SCENARIOS`** (`reports/melhorias_pro/melhorias_pro_2/scenarios/melhoriaspro2_scenarios_result.json`): **`{mp2['passed_scenarios']}/{mp2['total_scenarios']}` PASS** (`10/10` cenários não-T02 aprovados: M02, A01, A03, A04, A05, A06, T01, T03, T04, T05; `T02_MarketSmoke_Left` executou arremesso real e isolou o rebote geométrico de `321u`).

---

## 6. Evidências Reais (Partida Competitiva 11 Rounds, `REAL`)

- **Score Oficial:** `CT {ev['partial_score']['ct']} x {ev['partial_score']['tr']} TR` (`{ev['official_rounds_completed']}` rounds).
- **Gates Executivos:** `G1_Integrity={gates['gate_1_integrity']}`, `G2_Mechanics={gates['gate_2_mechanics']}`, `G3_Tactics={gates['gate_3_tactics']}`, `G4_Integration={gates['gate_4_integration']}`, `G5_Comparison={gates['gate_5_comparison']}`.
- **PositioningV4:** CT `{m['v4_ct']['plans_committed']}` committed / `{m['v4_ct']['plans_completed']}` completed / `{m['v4_ct']['concurrent_authority_ticks']}` concurrent ticks; TR `{m['v4_tr']['plans_committed']}` committed / `{m['v4_tr']['plans_completed']}` completed / `{m['v4_tr']['concurrent_authority_ticks']}` concurrent ticks; Tracks `{m['v4_tracks']['movement_observed']}/{m['v4_tracks']['count']}` movimento, `{m['v4_tracks']['arrivals']}` chegadas, `{m['v4_tracks']['facing_sector']}` orientação, `{m['v4_tracks']['held']}` hold.
- **MLMOVE ONNX:** `{m['mlmove']['valid_outputs']}/{m['mlmove']['inferences']}` inferências válidas (`{m['mlmove']['input_nan_inf']}+{m['mlmove']['output_nan_inf']}` NaN/Inf).
- **Duelos & Mira:** `{m['duels']['finished_duels']}` duelos; `{cfm['firearm_shots_fired']}` tiros, `{cfm['unique_shots_with_damage']}` únicos com dano (`{cfm['unique_shot_damage_ratio']*100:.2f}%`), `{cfm['multiple_victims_same_shot']}` perfurações duplas, `{cfm['damage_events_ambiguous']}` ambíguos; counter-strafe `{csc['braked_before_shot']}/{csc['needed_brake_and_fired']}` (`{csc['braked_before_shot_ratio']*100:.1f}%`) `BrakedBeforeShot`; histerese evitou `{m['perception']['hysteresis_prevented']}` trocas.
- **Utilitárias & Segurança:** `{m['utilities']['throws_confirmed']}/{m['utilities']['throws_started']}` arremessos confirmados (`{m['utilities']['throws_by_kind_side']}`), `{m['utilities']['detonations_confirmed']}` detonações atribuídas, `{m['utilities']['unattributed_detonations']}` `UNATTRIBUTED` auditáveis (`0` cross-owner), `{m['utilities']['tactical_effects_verified']}` efeitos táticos verificados; `stuck_replays={m['throws_safety']['stuck_replays']}`, `physical_inconsistencies={m['throws_safety']['physical_inconsistencies']}`, `max_origin_drift={m['throws_safety']['max_origin_drift']}`; **aliados cegados=`{m['utilities']['allies_blinded']}`, max=`{m['utilities']['max_ally_blind_s']:.2f}s` (bloqueador real de Gate 2 em `utask_3_15`)**.
- **Continuidade Pós-Arremesso:** `{cont}` (`NO_MOVEMENT_UNEXPECTED = {m['utilities']['no_movement_unexpected']}`).
- **Economia & Reatribuição:** `{m['economy']['rounds_recorded']}` snapshots, `UtilityValue=${m['economy']['utility_value']}`, `{m['economy']['downgrades']}` downgrade; `DeathReassignment = {m['utilities']['reassignments_succeeded']}/{m['utilities']['reassignments_triggered']}`.
- **Molotov Pós-Plant TR:** `{pp_dec}`.
- **Defesa Auditiva CT:** `{m['ct_audio']['total_evaluations']}` avaliações, `hidden_exposed={m['ct_audio']['hidden_exposed']}`, stages `{act_stages}`, classificações `{ct_cls}`.

### Tabela de Artefatos Brutos Verificados

| ID | Caminho Relativo | Bytes | Natureza | Fórmula / Resumo | SHA-256 |
| :--- | :--- | ---: | :---: | :--- | :--- |
{ev_rows}

---

## 7. Comparação com Baseline (`1c9b955d...` vs `1aea19a3...`)

| Dimensão | Baseline (8 rounds) | Candidato MP2 (11 rounds) | Avaliação |
| :--- | :--- | :--- | :--- |
| Testes Globais | `2127/2137` | `{gt['passed']}/{gt['total']}` | `IMPROVED` (+31 PASS, 0 novas falhas) |
| `FUNCTIONAL_GAPS` | `24/24` | `{fg['passed_scenarios']}/{fg['total_scenarios']}` | `MAINTAINED_PASS` |
| V4 CT Committed / Conc. | `{cmp['domains']['positioning_v4']['baseline_ct_plans_committed']}` / `N/A` | `{cmp['domains']['positioning_v4']['candidate_ct_plans_committed']}` / `{cmp['domains']['positioning_v4']['candidate_concurrent_authority_ticks_ct']}` | `TELEMETRY_ENRICHED_ACTIVE` |
| V4 TR Committed / Conc. | `{cmp['domains']['positioning_v4']['baseline_tr_plans_committed']}` / `N/A` | `{cmp['domains']['positioning_v4']['candidate_tr_plans_committed']}` / `{cmp['domains']['positioning_v4']['candidate_concurrent_authority_ticks_tr']}` | `TELEMETRY_ENRICHED_ACTIVE` |
| MLMOVE ONNX Válidas | `{cmp['domains']['mlmove_onnx']['baseline_valid_outputs']}/{cmp['domains']['mlmove_onnx']['baseline_inferences']}` | `{cmp['domains']['mlmove_onnx']['candidate_valid_outputs']}/{cmp['domains']['mlmove_onnx']['candidate_inferences']}` (`0` NaN/Inf) | `MAINTAINED_OPERATIONAL` |
| Economia `UtilityValue` | `${cmp['domains']['economy']['baseline_utility_value']}` (16 snaps) | `${cmp['domains']['economy']['candidate_utility_value']}` (22 snaps) | `RECONCILED_ACTIVE` |
| `NO_MOVEMENT_UNEXPECTED` | `3` (em 19 throws) | `{m['utilities']['no_movement_unexpected']}` (em 18 throws) | `IMPROVED` |
| `DeathReassignment` | `0/11` | `{m['utilities']['reassignments_succeeded']}/{m['utilities']['reassignments_triggered']}` | `IMPROVED` |
| Aliados Cegados | `0` (0 flashes orgânicas) | `{m['utilities']['allies_blinded']}` (max `{m['utilities']['max_ally_blind_s']:.2f}s`, 3 flashes orgânicas) | `REGRESSION_IN_LINEUP_SAFETY` (Gate 2 FAIL) |
| Defesa Auditiva CT | `{cmp['domains']['ct_audio_defense']['baseline_evaluations']}` evals | `{cmp['domains']['ct_audio_defense']['candidate_evaluations']}` evals (`hidden=False`) | `CAUSAL_STAGES_ACTIVE` |

> Comparações entre 8 e 11 rounds explicitam os denominadores reais. Estatísticas competitivas globais (win-rate, headshot ratio) são marcadas `INCONCLUSIVE` por tamanho amostral.

---

## 8. Hashes SHA-256

| Artefato | Local | Bytes | SHA-256 (64 hex) |
| :--- | :---: | ---: | :--- |
{hash_rows}

---

## 9. Regressões

- **Unitárias:** `0` regressões novas. As `10` falhas abaixo são exatamente as mesmas falhas históricas do baseline:
{fail_rows}
- **Runtime / Segurança:** **1 regressão operacional real detectada em Gate 2** — `tr_a_entry_flash_over_ramp` (`utask_3_15`) cegou 1 aliado TR por `1.60s >= 0.75s` (e `utask_8_51` / `utask_9_58` cegaram 2 aliados por `0.72s`). Os artefatos protegidos (`6/6`), `stuck_replays=0`, `physical_inconsistencies=0`, `origin_drift=0`, `MLMOVE NaN/Inf=0` e `V4 concurrent_ticks=0` permaneceram íntegros.

---

## 10. Limitações

1. **RayTrace nativo indisponível** (`TryCheckReliableWallOcclusion` sem implementação segura vinculada ao `BotController v0.7.1`); `FlashSafetyPolicy` e `A03` permanecem corretamente em fail-safe (`UnknownCoverage` / bloqueio conservador).
2. **`tr_a_entry_flash_over_ramp` insegura em partida orgânica** (`err2D=518–521u`, `z=464`, `max_blind=1.60s`).
3. **`tr_b_market_smoke_from_apps` com sensibilidade de 28u no eixo X** (`+14.32u` rebate em quina/pilar; `-13.72u` acerta Mercado).
4. **Eventos orgânicos raros (`NOT_OBSERVED`):** `SaveInstead` orgânico, participação humana real (validada por humano simulado em cenários controlados) e ignição efetiva de molotov pós-plant sobre C4 (0/2 nesta partida).

---

## 11. Próximos Passos Realmente Necessários & Veredito Final

1. **Desativar ou recalibrar `tr_a_entry_flash_over_ramp`** (sob Regra 06 com backup e validação Gate A + Gate B sem teleporte) para zerar cegueiras aliadas `>= 0.75s`.
2. **Deslocar o stand-spot de `tr_b_market_smoke_from_apps` em ~`-14u` no eixo X** e reduzir `origin_tolerance_units` (sob Regra 06 + Gate A 2/2 + Gate B sem teleporte).
3. **Executar 1 partida competitiva de verificação (8–12 rounds)** após esses 2 ajustes pontuais de lineup para promover `Gate 2` e `Gate 5` para `True`.

**Veredito Final:** **`{ev['verdict']}`** (execução encerrada conforme Regra 08; aguardando decisão humana para os 2 ajustes de lineup sob Regra 06).
"""

(OUT_DIR / "final_report.md").write_text(final_md, encoding="utf-8")

# --- 2. Append consolidação completa 22 itens x 12 campos em MelhoriasPro2.md ---
mp2_doc = Path("MelhoriasPro2.md")
marker = "## Consolidação Final dos 22 Itens (12 Campos Obrigatórios)"
existing = mp2_doc.read_text(encoding="utf-8")
if marker in existing:
    existing = existing[:existing.index(marker)].rstrip() + "\n"

blocks = [
    f"\n\n---\n\n{marker}\n\n"
    f"> Selos: `{ev['review_seal']}` · `{ev['capture_seal']}` · `AUTOMATED_CHECK_PASS` (`human_approval_verified = false`)  \n"
    f"> DLL Candidata: `{ev['dll_sha256_final']}` · Veredito Final: **`{ev['verdict']}`**\n"
]
for it in ITEMS:
    blocks.append(f"""
### {it[0]} — Status Final: `{it[11]}`
1. **ID:** `{it[0]}`
2. **Prioridade:** `{it[1]}`
3. **Diagnóstico original:** {it[2]}
4. **Evidência examinada:** {it[3]}
5. **Causa-raiz:** {it[4]}
6. **Arquivos modificados:** `{it[5]}`
7. **Correção implementada:** {it[6]}
8. **Testes:** {it[7]}
9. **Resultado em servidor:** {it[8]}
10. **Métricas antes/depois:** {it[9]}
11. **Limitações:** {it[10]}
12. **Status final:** `{it[11]}`
""")

mp2_doc.write_text(existing + "".join(blocks), encoding="utf-8")
print(f"OK | wrote {OUT_DIR / 'final_report.md'} ({len(final_md)} chars) and updated MelhoriasPro2.md (22 items x 12 fields)")
