# CsBot — Master Issues Tracker (Persistente entre Ondas)

- **Última atualização:** `2026-12-30` (Validação Orgânica Final Pré-Homologação MR12 `match_20261230_125757`: **`FINAL_PREHOMOLOGATION_PARTIAL`**, CT `5 × 13` TR (`18` R), DLL `e95426d0eb8c057933a0128c003b3f5bca37b3cbdbe783369f2463d3dfcb3b2b`, **`X7` `53/53` (`100%`, `0` `NOT_DEPLOYED`, `0` `NO_FIREARM`, `rd_max=70t`)**, **`723->722`/`722->724` `0` exhausted**, `1139->1219` `5/5`, `C4` **`5/5` defused**, `TR-04` `18/18`, `CT-01` `16/16`, `OBS-01` `137.556/137.556`, `3` outros portais exhausted (`611->693`/`524->611`/`718->719`), `PERF-10` `CLIENT_CAPTURE_UNAVAILABLE` + spike `+63t` freeze, `20/20` protegidos; aguardando autorização)
- **Rótulo de revisão:** `AGENT_REVIEWED` (nenhuma chancela humana `APPROVED_BY_USER`)
- **Fonte canônica de origem:** `CsBot_Auditoria_Tatica_Arquitetural.md` (`ce2ed92058057722f188e4d9e26217567ebcb413d8ac87af7d3c7b19a12253d6`)
- **Onda 1 encerrada:** `CsBot_Onda1_Correcao_Autoridade_Integridade.md` (`WAVE1_AUTOMATED_PASS`, DLL `a32bd05685a244f22aaf9c9b56da3d36b9c8af7b5ce95de73b30b547f971fa72`)
- **Onda 2 encerrada:** `CsBot_Onda2_Performance_Equivalencia.md` (`WAVE2_AUTOMATED_PASS`, DLL `8fd1dce88e9b24e31583d5ee1021d1000f210dd056552d625a4e09b1e428339f`)
- **Onda 3 encerrada:** `CsBot_Onda3_Performance_Autoridade.md` (`WAVE3_AUTOMATED_PASS`, DLL `6ebf672303f4dcf3734aac6ca569c903197aeca0bd8c90dbd61c57e3a2d034ea`)
- **Onda 4 encerrada:** `CsBot_Onda4_Inteligencia_Tatica.md` (`WAVE4_PARTIAL`, DLL `43207c489963e9ec4d9af11a28899aed988c3c641126169d40177a34a10a4b19`)
- **Onda 4.1 encerrada:** `CsBot_Onda4_1_Fechamento_Residual.md` (`WAVE4_1_PARTIAL`, DLL `25b3f1f97665eec26a7df9ada3040599e05ee54a8ac7d4af1aa08a95ea9a865a`)
- **Onda 4.2 encerrada:** `CsBot_Onda4_2_Fechamento_Funcional.md` (`WAVE4_2_PARTIAL`, DLL `0bbc55e945e738bbd3db31687cce840f99014507fb84e5976fd6efdc1495e7d2`)
- **Regra de manutenção:** nunca sobrescrever histórico concluído nem remover pendências silenciosamente.

---

## 1. Painel dos 19 Pontos Mestres

| # | Tema Mestre | Achados associados | Onda alvo | Status | Observação atual |
|---|---|---|---|---|---|
| 01 | CT — cumprimento das táticas e IGL/V4 | `TAC-06`, `AUTH-01` | Onda 1 / Onda 4 | `AUTOMATED_VALIDATED` | `AUTH-01` e `TAC-06` validados: `15` commits (`STANDARD=14`, `PASSIVE=1`), `5` diferidos ao IGL (R01/R09/R13/R14/R15) e `2` rotações ativas (R07/R19) |
| 02 | CT — chegada e permanência nas posições | `TAC-01`, `TAC-02`, `AUTH-06` | Onda 1 / Onda 4 | `AUTOMATED_VALIDATED` | `B_ANCHOR 15/15` (`149.7u→69.6u`), `WINDOW 11/14 (78.6%, p50 16.34s→12.516s)`, `MID_CONTROL 1/1 (n=1, 12.875s)`, `A_ANCHOR 15/15`, `CONNECTOR 14/14`, `FLEX 13/15` |
| 03 | CT — abandono, reforço e rotações justificadas | `TAC-01`, `TAC-06` | Onda 4 | `AUTOMATED_VALIDATED` | `2` rotações V4 CT executadas por pressão exclusiva confirmada (R07 e R19, `4` tracks `AUTHORIZED_REPOSITION`, `member_losses=6` não inflado) |
| 04 | CT — utilitárias defensivas e contenção | `TAC-03` | Onda 4 | `PARTIALLY_VALIDATED` | `85` tasks CT (`84` smoke, `1` HE), `30` lançadas, `26` det, `25` eff (`96.2%`), `0` aliados cegados, `60` registros áudio; `W4F1`/`W4F3` `PASS`, `W4F2` parou em alcance balístico; `0` flash contextual orgânica no MR12 |
| 05 | TR — smokes iniciais protegidas | `TAC-03` | Onda 4 | `PARTIALLY_VALIDATED` | `18` lançamentos TR, `16` det, `15` eff (`93.8%` vs `58.8%` W3); smokes TR ainda concentradas em `tr_a_ct_smoke_from_ramp_staging` (`28/28`) |
| 06 | TR — flashes coordenadas de abertura | `TAC-03` | Onda 4 | `PARTIALLY_VALIDATED` | `0` aliados cegados (`max_ally_blind=0.00s`); `7/7` decisões `FlashSafetyPolicy` bloqueadas corretamente; ainda `0` flashes ofensivas orgânicas aprovadas |
| 07 | TR — utilitárias contextuais dentro dos sites | `TAC-03` | Onda 4 | `PARTIALLY_VALIDATED` | `TrExecuteHE` corrigido (`0.372→0.4624 >= 0.3975`), disparou organicamente (`1` HE TR + `1` HE CT) e `3` `TrPostPlantMolotovDeny`; `TrExecuteMolotov` validado apenas em `W4F4` |
| 08 | TR — diversidade de utilitárias e execução | `TAC-03` | Onda 4 | `PARTIALLY_VALIDATED` | Primeira partida orgânica com os 3 tipos (`28` smoke, `3` molotov, `1` HE), mas ainda sem `tr_b_market_smoke_from_apps`, `TrExecuteMolotov` ou flash orgânica |
| 09 | Movimento — fluidez, stalls e recuperação | `MOV-01`, `TAC-04` | Onda 4 | `AUTOMATED_VALIDATED` | `tr_unrecovered_stuck=0` no MR12 Onda 4 (vs `2` na Onda 3), `ct_egress_hold_ticks 10.897→5.194 (-52.3%)`, `0` replays presos, `0` inconsistências físicas; rotação de `positioning_v4_tick_trace.jsonl` (1 linha truncada prévia `#8703`) em backlog |
| 10 | Movimento — tempo real de chegada | `MOV-01` | Onda 4 | `AUTOMATED_VALIDATED` | Telemetria Seção 13 schema `v3` ativa: `spawn_exit_time_s`, `elapsed_arrival_s`, `distance_traveled_2d`, `arrival_status` (`86 ARRIVED`, `24 NOT_REACHED`, `1 COMBAT_INTERRUPTION`, `4 AUTHORIZED_REPOSITION`), `zero_dt_arrivals=0` |
| 11 | Autoridade — `AUTH-01`/`AUTH-06` e conflitos | `AUTH-01..06` | Onda 1 / Onda 3 | `PARTIAL` | `AUTH-01`, `AUTH-02`, `AUTH-03`, `AUTH-05`, `AUTH-06` = `FIXED_AND_VALIDATED` (regressão Onda 4 verde: `weap_sup=0`, `own_double=0`, `ct_dual=0`); `AUTH-04` (`unsafe` offsets) pendente para Onda 5 |
| 12 | Mapa — `MAP-01` e coordenadas | `MAP-01..07` | Onda 1 / Onda 5 | `PARTIAL` | `MAP-01` = `FIXED_AND_VALIDATED`; `MAP-02..07` (acoplamento Mirage) pendentes |
| 13 | Estado — `TAC-05` e consistência entre rounds | `TAC-05` | Onda 1 / Onda 3 | `FIXED_AND_VALIDATED` | `19/19` (Onda 1), `23/23` (Onda 2), `24/24` (Onda 3) e **`20/20` (Onda 4, `dup=[]`, 2 rounds `[CHEESE]` orgânicos em R09/R15)** |
| 14 | Performance — otimizações sem mudança lógica | `PERF-01..09`, `LAT-01` | Onda 2 / Onda 3 | `AUTOMATED_VALIDATED` | **`PERF-01..07` validados** (`PERF-08 = NO_CHANGE_JUSTIFIED`); Onda 4 MR12: `63.85 Hz`, `OnTick P99=8.0091ms`, `Arb P99=1.7397ms`, `GC0/1k=50.97`, `spikes plugin >20ms=0/128`; `PERF-09` em backlog |
| 15 | Arquitetura — regras globais versus mapas | `MAP-02..07` | Onda 5 | `PENDING` | `18` call sites `MirageSectorClassifier` sem `ISectorClassifier` |
| 16 | Arquitetura — classes GOD | `ARQ-01..04` | Onda 5 | `PENDING` | `CsBotManagerPlugin` (`11.521` LOC), `BotLocomotionDriver` (`4.561` LOC), etc. |
| 17 | Arquitetura — Models/DTOs/contratos | `MOD-01..03` | Onda 5 | `PENDING` | `Models.cs` monolítico (`1.161` LOC), 4 tipos de vetor 3D |
| 18 | TR — recuperação V4, objetivos e plants | `TAC-04`, `MOV-01` | Onda 4 | `AUTOMATED_VALIDATED` | `TargetSaved` caiu `7/24 (29.2%)→2/20 (10.0%)`; `9/20 (45.0%)` plants confirmados (`TargetBombed=5`, `BombDefused=4`); `tr_unrecovered_stuck=0` (residuais pontuais em R04/R18) |
| 19 | Telemetria — chegada, holds e rotações | `TAC-05`, `PERF-01` | Onda 2 / Onda 4 | `AUTOMATED_VALIDATED` | `PERF-01` (`bad=0` na Onda 3), `AUTH_SUMMARY` (`21` snapshots na Onda 4), `he_contextual_audit` (`12` evals), `flash_safety_policy` (`7` evals) e schema `v3` Seção 13 (`zero_dt=0`); higiene de append entre sessões em JSONL anotada |

---

## 2. Registro Técnico Completo dos Achados da Auditoria

| ID | Descrição | Evidências | Prioridade | Onda | Dependências | Status | Correção | Testes | Validação física | Riscos residuais | Próximo passo |
|---|---|---|---|---|---|---|---|---|---|---|---|
| `AUTH-01` | `IsV4ControlledSlot` e `TryAuthorizeExternalWeaponWriterForV4` omitiam CT V4; `OnBombPlanted` não cancelava CT V4 | `CsBotManagerPlugin.cs:L1120-1129,L3420-3445`; `BotLocomotionDriver.cs` | P0 | Onda 1 | — | **`FIXED_AND_VALIDATED`** | Gate arma `trOk && ctOk`, `IsAnyV4ControlledSlot`, proteção `MicroMoveEngine`/`MobilityController`/`CtDefenseController`, cancel `BOMB_PLANTED` | `Wave1AuthorityAndIntegrityTests.Auth01_*` (`PASS`) | MR12 Onda 1: `dual_owner=0`, `concurrent=0`, `CT:BOMB_PLANTED=3` | Nenhum bloqueante | Manter regressão |
| `AUTH-02` | Múltiplos writers diretos sobre `bot.LookAtSpot`/`SafeTime`/`IsStopping` fora do `MovementArbitrator` | `CsBotManagerPlugin.cs:L1244`; `BotLocomotionDriver.cs:L2760,3890,3953`; `MovementAuthorityIsolation.cs:L1018` | P1 | Onda 3 | `AUTH-01` | **`FIXED_AND_VALIDATED`** | `LookAtSpotTimestamp` corrigido; `ImmediateThreatLookOnly` (`LocalMicroMove`) + merge em `CounterStrafe`; removidas escritas diretas em `AlertTeammateTrade`/`AlertNearbyTeammates`; guardas em `BadPitchWatchdog`, `OnContextualFlashWarning` e sanitização em CT V4 | `Wave3PerformanceAndAuthorityTests.Auth02_*` (`PASS`) | MR12 Onda 3: `0` conflitos de look, `Vision_Spotted` preservado (ver `utask_19_97` em `TAC-03`) | `CtRetakeFlash` contextual sem `WarningSentAt` (`TAC-03`) | Endereçar `CtRetakeFlash` na Onda 4 |
| `AUTH-03` | Múltiplos writers de arma/ataque sem gate unificado (`48.964→58.460` supressões TR) | `CombatAdapter.cs:L137`; `EconomyManager.cs:L2700`; `BotLocomotionDriver.cs:L4148`; `UtilityLineupTaskCoordinator.cs:L2113` | P1 | Onda 3 | `AUTH-01` | **`FIXED_AND_VALIDATED`** | `BotWeaponAuthorityGate` (separa query pura `CanExternalWriterModify` de `TryAuthorizeWrite`), `MaxSuppressedHistory=512`, `TryAuthorizeWeaponWrite` nos 3 writers reais, `ApplyTacticalBrake` sem bypass de emergência, `Server.NextFrame` revalidado, `ForceEquipKnifeForCanary` único | `Wave3PerformanceAndAuthorityTests.Auth03_*`, `Wave1AuthorityAndIntegrityTests` (`PASS`) | Bench: `3.900→0` supressões; MR12: `weap_ro_queries=112.675`, `weap_auth=3.745`, **`weap_sup=0`**, `tr_sup=0` | `ApplyTacticalBrake` conta em `weap_ro_queries` | Manter regressão |
| `AUTH-04` | Offsets `unsafe` em `CCSBot` + `pawn.Teleport` direto fora de `Usercmd` | `MovementAuthorityIsolation.cs:L626-669,911-917,1004` | P1 | Onda 5 | `AUTH-01..03` | `PENDING` | — | — | — | Risco `0xC0000005` se `server.dll` mudar | `INativeBotMemoryBridge` na Onda 5 |
| `AUTH-05` | Precedência V4 TR/CT vs legado depende da ordem implícita em `OnTick` | `CsBotManagerPlugin.cs:L1753-1822` | P2 | Onda 3 | `AUTH-01` | **`FIXED_AND_VALIDATED`** | `SlotOwnershipLeaseView` (projeção/auditoria sem gerenciador paralelo), `externalOwnerCheck` cruzado TR/CT, `ReleaseAllTransientSlotOwners` (`OnMapStart`/`OnRoundStart`/`OnRoundEnd`/`Unload` + `FinalizeActiveSession`), `OnBombPlanted` TR V4, `OnPlayerDeath` imediato (sem duplo restore), morte/bomba antes de skip de utilitária | `Wave3PerformanceAndAuthorityTests.Auth05_*` (`PASS`) | MR12 Onda 3: `own_eval=168`, `own_double=0`, `own_rel=52`, `own_death_rel=2`, `active_leases=0`, `ct_dual=0`, `ct_conc=0` | Nenhum bloqueante | Manter regressão |
| `AUTH-06` | CT V4 usava overload legado de 3 args `FindImmediateThreat` ignorando `PerceptionAndIntelService` | `CsBotManagerPlugin.PositioningV4CtFullTeam.cs:L259` | P2 | Onda 1 | — | **`FIXED_AND_VALIDATED`** | Migrado p/ overload de 8 args filtrando `AudioInvestigation` | `Wave1AuthorityAndIntegrityTests.Auth06_*` (`PASS`) | MR12 Onda 1: `WINDOW 41.7%→60.0%`, `MID 54.6%→66.7%`, `ENEMY_VISIBLE 16→13` | `CombatAdapter:350` ainda chama `GetPlayers` (Onda 2) | Fechado; otimizado em `PERF-03/04` |
| `AUTH-07` | Cadeia C4 Defuse preserva invariante físico (`IsStopping=false`, `IN_USE`) | `BotLocomotionDriver.cs:L735-777`; `CtRetakeAndDefuseBrain.cs:L960` | P3 | — | — | `NO_DEFECT` | Ajuste menor opcional (`-use; slot1`) | `BombBAndPostPlantFixesTests` | MR12: `2/2` defuses | Nenhum | Monitorar |
| `MAP-01` | `TrMacroPivotController.BombACenter` em `(-1160,-2150,-168)` (`761.64u` fora de Site A real) | `TrMacroPivotController.cs:L97-111`; `de_mirage.json` | P1 | Onda 1 | — | **`FIXED_AND_VALIDATED`** | `ResolveBombsiteCenter` via `MapProfileManager.GetPlantZone` | `Wave1AuthorityAndIntegrityTests.Map01_*`, `GeographyAndPivotTests` (`PASS`) | MR12 Onda 1: `5` pivots reais (`distA=127u` dentro de A) | Texto cosmético `"Exploit 5v4"` em `2v4` | Manter regressão |
| `MAP-02` | `18` call sites em `9` arquivos chamam `MirageSectorClassifier` diretamente | `BotLocomotionDriver`, `CsBotManagerPlugin`, `TrMacroPivotController`, etc. | P2 | Onda 5 | — | `PENDING` | — | — | — | Acoplamento multi-mapa | Introduzir `ISectorClassifier` |
| `MAP-03` | `NavMeshGraph.cs` hardcoda `"de_mirage_nav_graph.json"` e paths Windows absolutos | `NavMeshGraph.cs:L465-495` | P2 | Onda 5 | — | `PENDING` | — | — | — | Acoplamento de mapa/SO | `NavGraphFileLocator` |
| `MAP-04` | `BuiltInCtSpawnSafeSpot` duplicado entre `MapProfileManager` e `BotLocomotionDriver` | `MapProfileManager.cs:L157`; `BotLocomotionDriver.cs:L812` | P3 | Onda 5 | — | `PENDING` | — | — | — | Duplicação menor | Consolidar no `MapProfileManager` |
| `MAP-05` | `TryResolveMirageTacticalUtilityTarget` e fallback `"de_mirage"` em utilitárias | `UtilityLineupTaskCoordinator.cs:L993,1721,2039` | P2 | Onda 5 | — | `PENDING` | — | — | — | Acoplamento Mirage | Resolver por `IMapTacticalCatalog` |
| `MAP-06` | Fallbacks implícitos `"de_mirage"` e `new MirageTacticalCatalog()` direto | `TacticalUtilityIglEngine.cs:L113`; `MapPlayableBounds.cs` | P2 | Onda 5 | — | `PENDING` | — | — | — | Bloqueia novo mapa | Fábrica `IMapTacticalCatalog` |
| `MAP-07` | Coordenadas/polígonos literais `CtVec3` hardcoded em V4 CT | `PositioningV4CtEdgeTraversalProfile.cs`; `PortalChainProfile.cs` | P2 | Onda 5 | — | `PENDING` | — | — | — | Dados geométricos em C# | Externalizar para JSON |
| `TAC-01` | `12/12` falhas CT baseline no spot `mid_connector_top_hold_underpass` | `tactical_audit_summary.json` (`WINDOW 41.7%`, `MID 54.6%`); `wave4_match_audit.json` | P1 | Onda 4 | `AUTH-06` | **`FIXED_AND_VALIDATED`** | Removido `|| cmd.HoldStop` em `executorArrived`, `isFinalApproachTarget <= 120u` (cruzeiro `220u/s`), `FinalSpotArrivalRadius2D=72u`, âncora `<=95u`, retomada `NavigateToSpot` após preempção sem bomba | `Wave4TacticalIntelligenceTests` (`148/148` alvo) | MR12 Onda 4: `WINDOW 11/14 (78.6%, p50 16.34s→12.516s)`, `MID_CONTROL 1/1 (12.875s)`, `egress_hold_ticks 10.897→5.194` | Amostra pequena `MID_CONTROL (n=1)` | Monitorar em novas amostras `PASSIVE_DEFAULT` |
| `TAC-02` | `B_ANCHOR` (`ct_b_site_market_crossfire_1868`) para sistematicamente em `142.9–149.7u` | `tactical_audit_summary.json`; MR12 Onda 1/3 (`p50=149.7u`); `wave4_match_audit.json` | P2 | Onda 4 | — | **`FIXED_AND_VALIDATED`** | Aproximação final (`FinalSpotArrivalRadius2D=72u`, sem corte prematuro por `HoldStop`, cruzeiro `220u/s` fora de `120u`) | `Wave4TacticalIntelligenceTests` (`148/148` alvo) | MR12 Onda 4: `B_ANCHOR 15/15 (100%)`, **`p50_min_dist_2d 149.7u→69.6u` (`-80.1u`)**, `p50_elapsed=8.484s`, `zero_dt=0` | Nenhum bloqueante | Manter regressão |
| `TAC-03` | Portfólio TR colapsado em smoke (`25/25` smokes; `0` flash/molotov/HE; `2` contextuais `PHYSICAL_MISS`); `utask_19_97` auto-cegueira `3.79s` | `tactical_audit_summary.json`; `wave4_flash_suite_report.json`; `wave4_match_audit.json` | P1 | Onda 4 | — | **`FIXED_PARTIALLY_VALIDATED`** | Guard `FLASH_THROWER_EXPOSED_OPEN_LOS` (Gate 1/2 + `CtRetakeFlash`), `WarningSentAt` preservado, HE ray check após `EvaluateContextualHe` (`-14°` fallback + `lookZ`), `TrExecuteHE` `0.60/0.62→0.68/0.68` (`0.4624>=0.3975`), `ApplyExecuteOrders` com cooldown `1.5s` por `weaponDef` | `Wave4TacticalIntelligenceTests`; `FG 24/24`; `WAVE4_FLASH_SUITE 3/4` (`W4F1/W4F3/W4F4 PASS`, `W4F2` parou em alcance balístico) | MR12 Onda 4: TR `32` tasks (`28` smoke, `3` molotov, `1` HE), `16` det, `15` eff (`93.8%`); CT `85` tasks (`84` smoke, `1` HE), `25` eff (`96.2%`); `he_contextual_audit` `12` evals (`2` aprov.); `flash_safety_policy` `7/7` bloq., **`0` aliados cegados** | `flash_contextual_count=0` orgânico; `W4F2` alcance balístico; TR smokes `28/28` em A Ramp; `TrExecuteMolotov` controlado-apenas | Calibrar alcance/geometria de pop-flash em cobertura e ativar smoke TR B validada |
| `TAC-04` | `8/23` `TargetSaved` baseline + `2–3` `V4_RECOVERY_BUDGET_EXHAUSTED` em TR V4 | `tactical_audit_summary.json`; MR12 Onda 3 (`7/24 TargetSaved`); `wave4_match_audit.json` | P1 | Onda 4 | `MAP-01` | **`FIXED_AND_VALIDATED`** | `ResolveEffectiveC4TargetSite` (`rem<=25s`, `distOther<=450u && distPlanned>max(900u, rem*165u)`) e `objectiveIsHolding` restrito a 5 ramos reais de hold | `Wave4TacticalIntelligenceTests`; `FG 24/24` | MR12 Onda 4: `TargetSaved 7/24 (29.2%)→2/20 (10.0%)`, `9/20 (45.0%)` plants (`5` `TargetBombed`, `4` `BombDefused`) | R04 (C4 Top Mid `speed=0`, `unstuck=0`) e R18 (`ActivePlantHold` no fim do tempo) em `Split B` | Monitorar tempo de execução em `Split B` |
| `TAC-05` | `IsCheesePlay` pulava `DecideRoundPlans` e reutilizava `decision_id`/planos de R17/R19 em R18/R20 | `CsBotManagerPlugin.cs:L2175-2265`; `debug_match_20261226_140731.md` | P2 | Onda 1 / Onda 3 | — | **`FIXED_AND_VALIDATED`** | Sempre chama `DecideRoundPlans` + `ApplyCheesePlayOverlayToTeamPlan` preservando `SelectedTactic` | `Wave1AuthorityAndIntegrityTests.Tac05_*` (`PASS`) | MR12 Onda 3: `24/24` IDs únicos CT/TR (`[CHEESE]` R8); MR12 Onda 4: `20/20` únicos (`dup=[]`, `[CHEESE]` R09/R15) | Nenhum bloqueante | Manter regressão |
| `TAC-06` | V4 CT commita só `STANDARD`/`PASSIVE` (`rotation_events=0`) vs IGL `HEAVY`/`ECO_STACK` | `positioning_v4_ct_full_team_summary.json`; `wave4_match_audit.json` | P2 | Onda 4 | — | **`FIXED_AND_VALIDATED`** | `EvaluateIglCtPlanCompatibilityForV4` (difere Eco Stack/1-3-1/Cheese ao IGL), `TryGetExclusivePressureSite` (janela `5s`), `ReleaseSlotsForAuthorizedRotation` (apenas slots vivos, mínimo 1 vivo por lado, sem inflar `MemberLosses`) | `Wave4TacticalIntelligenceTests` (inclui guarda pós-morte) | MR12 Onda 4: `15` commits (`STANDARD=14`, `PASSIVE=1`), **`5` diferidos ao IGL** (R01/R09/R13/R14/R15), **`2` rotações ativas** (R07/R19), `member_losses=6` | Texto cosmético `:CT_STANDARD_212` em log diferido de R01/R13/R14 (usa `playId` fallback; decisão real usou `tacticName`) | Alinhar string de log ao `tacticName` |
| `MOV-01` | `48.964–60.044` escritas de arma suprimidas TR + `10.456` `egress_hold_ticks` CT + `3.554` `GeometryBlock` + `arrival_s=0.00s` | `positioning_v4_full_route_summary.json`; `ct_full_team_summary.json`; `wave4_match_audit.json` | P1 | Onda 3/4 | `AUTH-03` | **`FIXED_AND_VALIDATED`** | `AUTH-03` (`weap_sup=0`), redirecionamento de aresta adjacente em `PositioningV4CertifiedPortalTraversalController` (`effSrcArea == srcArea`), `NEXT_CORRIDOR_LOOKAHEAD`, schema `v3` Seção 13 em `PositioningV4AuthorityAuditLogger` | `Wave4TacticalIntelligenceTests`; `FG 24/24` | MR12 Onda 4: **`tr_unrecovered_stuck=0`** (vs `2` W3), `egress_hold_ticks 10.897→5.194 (-52.3%)`, `zero_dt_arrivals=0`, `stuck_replay=0`, `physical_inconsistency=0` | `positioning_v4_tick_trace.jsonl` em append preserva `3` `RECOVERY_EXHAUSTED` e `1` linha truncada (`#8703`) de sessões anteriores | Rotação por `match_id` do JSONL |
| `PERF-01` | `7.494` `File.AppendAllText` síncronos em `PositioningV4TelemetryLogger` TR (spikes `~108 ms`) | `PositioningV4TeamPlannerAndCoordinator.cs:L219-288` | P1 | Onda 2 | — | **`OPTIMIZED_AND_VALIDATED`** | `BlockingCollection(4096)` + `DrainTraceLoop` + `StreamWriter` `UTF8Encoding(false)` (sem BOM) + `FlushTraceQueue(TaskCompletionSource)` + `IDisposable` | `Wave2PerformanceEquivalenceTests.Perf01_*` (inclui anti-BOM) (`PASS`) | Bench: `V4_TR mean -32.41% / p95 -46.03%`; MR12: `V4_TR mean -37.28% / p95 -40.55% / p99 -45.49%`; `7.768` linhas UTF-8, `bad=0`, `ovf=0`, `err=0` | Append acumula trace entre sessões se não rotacionado | Manter regressão; avaliar rotação opcional na Onda 4 |
| `PERF-02` | `MovementArbitrator` `Clear()` + closures + LINQ a 64 Hz + `NavMeshGraph` A* sem cache de aresta (spikes 8 ticks) | `MovementArbitrator.cs`; `NavMeshGraph.cs` | P1 | Onda 3 | — | **`OPTIMIZED_AND_VALIDATED`** | `CachedDirectedEdge` (`6.381` arestas) em `NavMeshGraph`, `ProjectPoint` p/ origem móvel, buffers reusados + `StableInsertionSort` + tupla em `MovementArbitrator` | `Wave3PerformanceAndAuthorityTests.Perf02_*` (todas arestas de Mirage) (`PASS`) | Bench: `Arb P99 9.09→1.79ms (-80.26%)`, `Max 66.34→5.58ms (-91.59%)`, `GC0 -37.53%`; MR12: `Arb P99 6.52→1.86ms (-71.5%)`, `OnTick P99 12.88→7.76ms`, **`GC0/1k 124.37→52.22 (-58.0%)`**, **`spikes plugin >20ms = 0/128`** | Nenhum bloqueante | Manter regressão |
| `PERF-03` | `Utilities.GetPlayers()` e `ProjectPoint` nos loops V4 TR/CT | `CsBotManagerPlugin.PositioningV4.cs:L165,207`; `...CtFullTeam.cs:L263,275` | P1 | Onda 2 | — | **`OPTIMIZED_AND_VALIDATED`** | `_v4AliveTrTickBuffer` + `preFetchedPlayers` em V4 TR e V4 CT (`FindImmediateThreat`). **`ProjectPointCached` em bots móveis = `NO_CHANGE_JUSTIFIED`** (saturação `_staticProjectionCache` 8192 sem eviction) | `122/122` unitários + `FG 24/24` (`PASS`) | MR12: `V4_CT mean -18.75% / p95 -4.39%`; `dual_owner=0`, `concurrent=0` | `ProjectPointCached` mantido só para estáticos | Manter regressão |
| `PERF-04` | Chamadas redundantes `Utilities.GetPlayers()` / `FindAllEntities*<CPlantedC4>` por tick | `CombatAdapter.cs`, `BotLocomotionDriver.cs`, `MicroMoveEngine.cs`, `CsBotManagerPlugin.cs` | P1 | Onda 2 | — | **`OPTIMIZED_AND_VALIDATED`** | `preFetchedPlayers` opcional, `_aliveBotsTickBuffer`/`_freeAliveBotsTickBuffer`, cache `CPlantedC4` escopado em `try/finally` filtrando `IsValid && AbsOrigin != null`; eventos/timers preservados fresh | `122/122` unitários + `FG 24/24` (`PASS`) | MR12: `NavAndObjectives p99 -57.41%`, `MicroMove p50 -21.35%`, `CombatAdapter p95 -21.93%`, `GC0/1k -10.53%` | Branch `_utilityScenarioRunner.IsActive` não passa snapshot (só cenários) | Manter regressão |
| `PERF-05` | LINQ sob `lock (_profileLock)` em `MapProfileManager` a 64 Hz | `MapProfileManager.cs:L205-365` | P2 | Onda 2 | — | **`OPTIMIZED_AND_VALIDATED`** | `ProfileIndexSnapshot` imutável (`Array.AsReadOnly`, `LegacySpotAliases`), rebuild atômico em `LoadProfile`/`SetSpotsForTesting` e init default via `BuildSnapshot` (corrigido defeito detectado em regressão) | `Wave2PerformanceEquivalenceTests.Perf05_*`, `PlantZoneAndUtilityApproachTests` (`PASS`) | MR12: `7` plants, `5` defuses, `0` exceções | Nenhum bloqueante | Manter regressão |
| `PERF-06` | LINQ e sort duplicado sob `lock (_gate)` em `PerceptionAndIntelService` | `PerceptionAndIntelService.cs:L129,314,426,434,583` | P2 | Onda 2 | — | **`OPTIMIZED_AND_VALIDATED`** | Scan linear `<`, insertion sort único estável, iteração zero-alloc sob `lock (_gate)` em `IsSegmentOccludedByAnySmoke` | `Wave2PerformanceEquivalenceTests.Perf06_*` + testes `Perception` (`PASS`) | MR12: `hidden_enemy_coords_exposed=false`, `WINDOW 75.0%` | Edge case pré-existente `urgentAttackerSlot == 0` fora de escopo | Manter regressão |
| `PERF-07` | Serialização JSON dentro de `lock (_syncRoot)` em `LiveRadarTelemetryService` | `LiveRadarTelemetryService.cs:L122-180` | P2 | Onda 2 | — | **`OPTIMIZED_AND_VALIDATED`** | `GetLatestStateBytes()` lock-free via `Volatile.Read`; escritores serializados com `Volatile.Write` | `Wave2PerformanceEquivalenceTests.Perf07_*` (`PASS`) | MR12: `Radar mean 0.3082ms` estável, `max 24.59→23.49ms` | Nenhum bloqueante | Manter regressão |
| `PERF-08` | `File.Exists` síncrono no `OnTick` com guard `_flag*Exists && TickCount % 64 == 0` | `CsBotManagerPlugin.cs:L1668-1737` | P2 | Onda 2 | — | **`NO_CHANGE_JUSTIFIED`** | Sem alteração (zero I/O em partida normal; 3 runners re-checam internamente; remover em `auto_spottest.flag` abriria corrida de disparo duplo pós-`File.Delete`) | Revisão estática Neon Alto | Zero impacto em MR12 sem flags | Nenhum | Manter como está |
| `PERF-09` | `new JsonSerializerOptions` repetidos e alocações pontuais em A* `NavMeshGraph` | `MicroMoveEngine.cs`, `NavMeshGraph.cs` | P3 | Backlog | — | `PENDING` | — | — | — | Baixo impacto | Tratar oportunisticamente |
| `LAT-01` | Desativar CSTV (`tv_enable=0`) não reduziu cauda MR12 (`P95 24.85ms`, `>20ms 13.76%` vs `3.04%` `tv=1`) | `cstv_comparison.json`; `tactical_audit_summary.json` | P1 | Onda 2/3 | `PERF-01..04` | `NO_DEFECT` (CSTV) | Mantido `tv_enable 1` original | — | MR12 Onda 1 (`P99 23.72ms`) | Gargalo real está no plugin | Medir após Ondas 2 e 3 |
| `ARQ-01` | `CsBotManagerPlugin` GOD class (`11.423` LOC + `759` partials, `fan_out=47`) | `CsBotManagerPlugin.cs` | P1 | Onda 5 | Ondas 1–4 | `PENDING` | — | — | — | Alto custo de manutenção | Extração incremental |
| `ARQ-02` | `BotLocomotionDriver`, `UtilityLineupTaskCoordinator`, `OpeningRouteCanaryController`, `EconomyManager`, `ProDuelAndPreAimController` | `2.375–4.467` LOC | P2 | Onda 5 | Ondas 1–4 | `PENDING` | — | — | — | Baixa testabilidade isolada | Decomposição por domínio |
| `ARQ-03` | `MovementAuthorityIsolation` (`unsafe` + `static`), `MicroMoveEngine`, `MovementArbitrator` | `1.740–2.335` LOC | P2 | Onda 5 | Ondas 1–4 | `PENDING` | — | — | — | Estado global mutável | Encapsular estado por instância |
| `ARQ-04` | `SiteClearAndPlantController` (`364` LOC) bem dimensionada | `SiteClearAndPlantController.cs` | P3 | — | — | `NO_DEFECT` | — | — | — | Nenhum | Manter como está |
| `MOD-01` | `Models.cs` monolítico (`1.161` LOC, `34` tipos misturados) | `src/CsBotManager/Models.cs` | P2 | Onda 5 | — | `PENDING` | — | — | — | Descoberta difícil | Separar em `Domain/<Subdomínio>/` |
| `MOD-02` | 4 tipos de coordenadas 3D e DTOs embutidos em serviços | `Models.cs`, `WorldAimTypes.cs`, `CtVec3` | P2 | Onda 5 | — | `PENDING` | — | — | — | Fragmentação de contratos | Padronizar contratos por domínio |
| `MOD-03` | Sobreposição conceitual entre contratos V3 e V4 | `PositioningV3*Contracts.cs`, `PositioningV4*Contracts.cs` | P3 | Onda 5 | — | `PENDING` | — | — | — | Duplicação menor | Reorganizar `Contracts/` |

---

## 3. Matriz de Maturidade por Dimensão (Onda 4)

| Dimensão | Itens |
|---|---|
| **`IMPLEMENTED`** | `AUTH-01`, `AUTH-02`, `AUTH-03`, `AUTH-05`, `AUTH-06`, `MAP-01`, `TAC-01`, `TAC-02`, `TAC-03`, `TAC-04`, `TAC-05`, `TAC-06`, `MOV-01`, `PERF-01`, `PERF-02`, `PERF-03`, `PERF-04`, `PERF-05`, `PERF-06`, `PERF-07` |
| **`AUTOMATED_VALIDATED`** | `AUTH-01`, `AUTH-02`, `AUTH-03`, `AUTH-05`, `AUTH-06`, `MAP-01`, `TAC-01` (`MID_CONTROL n=1`), `TAC-02`, `TAC-04` (residuais R04/R18), `TAC-05` (`[CHEESE]` R08 Onda 3 e R09/R15 Onda 4), `TAC-06`, `MOV-01`, `PERF-01`, `PERF-02`, `PERF-03`, `PERF-04`, `PERF-05`, `PERF-06`, `PERF-07` |
| **`PARTIALLY_VALIDATED`** | `TAC-03` (`W4F2` parou em alcance balístico, `flash_contextual_count=0` orgânico, smokes TR `28/28` em A Ramp, `TrExecuteMolotov` apenas em `W4F4`), Pontos mestres `04`, `05`, `06`, `07`, `08`, `11`, `12` |
| **`HUMAN_HOMOLOGATED`** | `NENHUM` (`APPROVED_BY_USER` **não** emitido em nenhuma onda) |
| **`RESIDUAL_OPEN`** | `TAC-03` (pop-flash contextual em cobertura, diversidade smoke TR B / flash / molotov orgânicos), `AUTH-04`, `MAP-02..07`, `ARQ-01..03`, `MOD-01..03`, `PERF-09`, higiene cosmética (`:CT_STANDARD_212` em log diferido e rotação do `positioning_v4_tick_trace.jsonl` com linha `#8703` prévia) |
| **`NO_CHANGE_JUSTIFIED`** | `PERF-08`, `ProjectPointCached` (em bots móveis dentro de `PERF-03`), `LAT-01` (CSTV) |
| **`NO_DEFECT`** | `AUTH-07`, `ARQ-04` |

---

## 4. Atualização da Onda 4.1 (Fechamento Cirúrgico Residual — Sem Remover Histórico)

- **Relatório canônico:** `CsBot_Onda4_1_Fechamento_Residual.md`
- **Evidência bruta:** `reports/melhorias_pro/melhoria_pro_v3/wave4_1_residual_closure/wave4_1_match_audit.json` (`e19cb4c3567e94e85fd36d736f4a43acf4e74ee303760f6c869ab69c972aa763`)
- **DLL validada:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` (`25b3f1f97665eec26a7df9ada3040599e05ee54a8ac7d4af1aa08a95ea9a865a`)
- **Integridade protegida/anterior:** `15/15` intactos conforme `reports/melhorias_pro/melhoria_pro_v3/wave4_1_residual_closure/baseline_manifest.json`
- **Suites automatizadas:** `173/173` testes unitários (`PASS`, `707 ms`), `FUNCTIONAL_GAPS` `24/24` (`PASS`), `WAVE4_1_RESIDUAL_SUITE` `7/7` (`PASS`), `WAVE4_FLASH_SUITE` `3/4` (`W4F1`, `W4F3`, `W4F4` `PASS`; `W4F2` `0.00s` blind, `alliesBlinded=0`, `pfn=False`, `antiFlashTurn=False` com `49.8° < 60.0°`)
- **Amostra orgânica real:** `22` rounds selados em `debug_match_20261227_081911.md` (Match 1 encerrado naturalmente em `CT 0 x 13 TR`, `13` rounds, `weap_sup=0`; Match 2 contínuo `9` rounds `CT 4 x 5 TR`; `0` exceções; `111.345` ticks, `63.83 Hz`, `MLMOVE 27.829/27.829` inferências válidas, `0` NaN/Inf)

| Item Onda 4.1 | Tema / ID | Classificação | `IMPLEMENTED` | `AUTOMATED_VALIDATED` | `CONTROLLED_VALIDATED` | `ORGANIC_VALIDATED` | `PARTIALLY_VALIDATED` | `RESIDUAL_OPEN` | `HUMAN_HOMOLOGATED` |
|---|---|---|---|---|---|---|---|---|---|
| 1 | `TAC-03` — Flash contextual (`W4F1/W4F2/W4F3`) + `AntiFlashTurnAway` suave | `FIXED_PARTIALLY_VALIDATED` | Sim | Sim (`173/173`) | Parcial (`W4F1/W4F3 PASS`; `W4F2 0.00s blind`, `49.8° < 60°`) | Não (`0` flash contextual orgânica; `0` aliados cegados) | Sim | `anti_flash_yaw_delta_deg=49.8° < 60°` em `W4F2`; `0` flashes contextuais orgânicas | `NENHUM` |
| 2 | `TAC-03` — Smoke TR B (`tr_b_market_smoke_from_apps`) | `FIXED_AND_VALIDATED` | Sim | Sim | Sim (`W41_SmokeTrB PASS`, `err2D=21.2u`, `eff=True`) | Sim (`8` selecionadas, `4/4` lançadas/det/eff vs `0/28` Onda 4) | Não | Nome nominal `_from_apps` aponta para NavArea `1868` (sul do Mercado) | `NENHUM` |
| 3 | `TAC-03` — Molotov ofensiva (`TrExecuteMolotov` + `TrExecuteHE`) | `FIXED_AND_VALIDATED` | Sim | Sim | Sim (`W41_TrMolotov PASS`, A+B `threw=True,det=True`) | Sim (`6` `TrExecuteMolotov`: `5` det; `7` `TrExecuteHE`: `7` det/`4` eff) | Não | Nenhum bloqueante | `NENHUM` |
| 4 | `TAC-01` — `MID_CONTROL` | `FIXED_PARTIALLY_VALIDATED` | Sim | Sim | Sim (`W41_MidControl PASS`, `5/5`, `71.3u`, `rotOk=True`, `losses=0->0`, `trace=474`) | Parcial (`n=2` orgânicos, ambos `COMBAT_INTERRUPTION`) | Sim | Nenhuma chegada orgânica completa sem contato de combate na amostra | `NENHUM` |
| 5 | `TAC-04` — Split B (`R04` + `R18`) e anti-orfandade C4 | `FIXED_PARTIALLY_VALIDATED` | Sim | Sim | Sim (`W41_SplitB_R04 PASS 101.1u`, `W41_SplitB_R18 PASS inZone+arming`) | Parcial (`R04 Split B` plantou; `TargetSaved=1/22`; `2` `V4_RECOVERY_BUDGET_EXHAUSTED` em R03/R12) | Sim | `tr_unrecovered_stuck=2` (R03/R12) e `R17 TargetSaved` | `NENHUM` |
| 6 | `MOV-01` — Rotação JSONL por sessão | `FIXED_AND_VALIDATED` | Sim | Sim | Sim (`W41_JsonlRotation PASS`, `bad=0`) | Sim (`4/4` JSONLs `match_20261227_111838`, `15.322` linhas totais, `bad=0`, sem BOM, `50/55` legados intactos) | Não | `5` logs legados de nome fixo pré-Onda 4.1 permanecem append-only | `NENHUM` |
| 7 | `TAC-06` — Identificação real de `PlayId` em log diferido IGL | `FIXED_AND_VALIDATED` | Sim | Sim | Sim (stdout ao vivo) | Sim (`19` commits, `4` diferidos reais, `5` rotações, `0` `:CT_STANDARD_212` espúrios) | Não | Nenhum | `NENHUM` |
| 8 | Utilitárias defensivas CT (7 estados + áudio `GrenadeDetonation`) | `FIXED_PARTIALLY_VALIDATED` | Sim | Sim | Sim (`W41_CtDefensiveUtility PASS`, `[SYNTHETIC_CUE_INJECTION]`) | Parcial (`81` tasks CT, `31` eff; `smoke=TACTICAL_EFFECT_VERIFIED`, `molotov/he=SELECTED`, `flash=BLOCKED_BY_SAFETY`; `0` `GrenadeDetonation` no `ct_audio_defense_audit`) | Sim | `0` eventos orgânicos `GrenadeDetonation` gravados no audit de áudio CT (`101` `WeaponFire`, `2` `Footstep`) | `NENHUM` |

- **Regressão Ondas 1–4 (Onda 4.1):** `weap_sup=0` no Match 1 (`rounds 1..13`, `50.826` queries), `weap_sup=1` no round 22 do Match 2 (`88.131` queries), `own_double=0`, `ct_dual=0`, `ct_conc=0`, `cleanup_failures=0`, `TAC-05 23/23` IDs únicos (`dup=[]`), `stuck_replay=0`, `physical_inconsistency=0`, `max_origin_drift=0.02u`, `spikes plugin >20ms=0/128`.
- **Pendências futuras mantidas em aberto (Onda 5 NÃO iniciada):** `AUTH-04`, `MAP-02`, `MAP-03`, `MAP-04`, `MAP-05`, `MAP-06`, `MAP-07`, `ARQ-01`, `ARQ-02`, `ARQ-03`, `MOD-01`, `MOD-02`, `MOD-03`, `PERF-09`.
- **Chancela humana:** `HUMAN_HOMOLOGATED = NENHUM` (`APPROVED_BY_USER` **não** emitido).

---

## 5. Atualização da Onda 4.2 (Fechamento Funcional dos Residuais Táticos — Sem Remover Histórico)

- **Relatório canônico:** `CsBot_Onda4_2_Fechamento_Funcional.md`
- **Veredito canônico:** `WAVE4_2_PARTIAL` (`AGENT_REVIEWED`; `APPROVED_BY_USER` **não** emitido)
- **Evidência bruta:** `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/wave4_2_match_audit.json` (`fe008dc9d9298170dca51d895cccfc208ab6cd84bc20e6b52c7a5babb9c9bc68`)
- **DLL validada:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` (`0bbc55e945e738bbd3db31687cce840f99014507fb84e5976fd6efdc1495e7d2`)
- **Integridade protegida/anterior:** `16/16` intactos conforme `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/baseline_manifest.json`
- **Suites automatizadas e controladas:** `228/228` xUnit (`PASS`), `10/10` Python (`PASS`), `WAVE4_2_FUNCTIONAL_SUITE` `12/12` (`PASS`), `WAVE4_FLASH_SUITE` `4/4` x2 (`PASS`, repetibilidade bit-exata), `FUNCTIONAL_GAPS` `24/24` (`PASS`)
- **Revisão independente:** Neon Alto Round 1 (`BLOCKED`, 4 bloqueadores corrigidos) -> Round 2 (`APPROVED`)
- **Partida MR12 não-scriptada:** `CT 12 x 9 TR`, `21` rounds oficiais completos em `debug_match_20261227_101801.md` (`TIMEOUT` em `1803.26s`, `match_completed.flag=False`, `second_match_started=False`, `0` exceções, `113.583` ticks, `63.85 Hz`, `MLMOVE 28.389/28.389`, `0` NaN/Inf, `OnTick P99=7.7609ms`, `Arb P99=1.5412ms`)

| Item Onda 4.2 | Escopo | Classificação | `IMPLEMENTED` | `CONTROLLED_VALIDATED` | `ORGANIC_VALIDATED` | `RESIDUAL_OPEN` | `HUMAN_HOMOLOGATED` |
|---|---|---|---|---|---|---|---|
| 1 | `W4F2` — `AntiFlashTurnAway` (Etapa C `_botStates` + `CCSBot.InhibitLookAroundTimestamp`/`LookYaw`/`LookPitch`/`LookYawVel`/`LookPitchVel`) | `FIXED_AND_VALIDATED` (controlado) | Sim | Sim (`4/4` x2, `174.6°`, `afSteps=104`, `throwerBlind=0.24s`, `pfn=False`) | Não (`0` flash contextual orgânica; `2/2` bloq. seguras, `pfn=0`) | Amostra orgânica de flash contextual aprovada | `NENHUM` |
| 2 | `MOV-01` — Recuperações TR V4 (R03 `709->747` e R12 `641->541`) | `FIXED_PARTIALLY_VALIDATED` | Sim | Sim (`W42_MOV01_R03` e `R12` `PASS`, `unrecDelta=0`) | Parcial (`0` recorrência R03/R12; `5` novos eventos fail-closed `V4_RECOVERY_BUDGET_EXHAUSTED` em `389->504`, `611->693`, `541->540`, `1216->1133`, `757->981`) | `tr_unrecovered_stuck_count=5` em portais distintos | `NENHUM` |
| 3 | `TAC-01` — `MID_CONTROL` (`A..H`) | `FIXED_AND_VALIDATED` | Sim | Sim (`8/8` `A..H` `PASS`) | Sim (`17` commits CT V4; `WINDOW_CONTROL 17/17`: `6` chegada `p50=12.516s`, `5` combate, `6` rotação autorizada; `0` dual-owner) | Nenhum bloqueante | `NENHUM` |
| 4 | Utilitárias CT — `GrenadeDetonation` (`TryResolveAudioSectorAt` + `IsThickWallAcousticOcclusion` + âncora estática) | `FIXED_AND_VALIDATED` | Sim | Sim (`8/8` casos `PASS`, incl. `OCCLUDED` em `navDist=3286.65u`) | Sim (`7` `GrenadeDetonation` orgânicos, `15` diagnósticos: `NO_GRENADE_IN_RANGE=5`, `OCCLUDED=3`, `VALID_GRENADE_AUDIO=4`, `OVERRIDDEN_BY_OTHER_CUE=3`, `hidden_enemy_coords_exposed=false`) | Nenhum bloqueante | `NENHUM` |
| 5 | `AUTH-03` — Supressão isolada de arma (`NO_FIX_JUSTIFIED` no gate + observabilidade) | `FIXED_AND_VALIDATED` | Sim | Sim (`W42_AUTH03 PASS`) | Sim (`weapon_authority_audit_20261227_134742.json`, `weap_auth=1199`, `weap_sup=1` por `BOT_LOCOMOTION_THROW_GRENADE` / `UTILITY_THROW_OR_BRAKE_LOCKED`, `ct_suppressed=0`) | Nenhum bloqueante | `NENHUM` |
| 6 | Encerramento automático (`match_completed.flag` atômico + `tools/run_mr12_match.py` multi-sinal + cópia por `mtime`) | `IMPLEMENTED_PARTIALLY_VALIDATED` | Sim | Sim (`4/4` testes Python + `1/1` xUnit) | Parcial (`second_match_started=False`, `running_after=0`; `TIMEOUT` em `1803.26s` antes do fim orgânico em `CT 12 x 9 TR`) | Validar `match_completed.flag` orgânico com `--max-wait-sec` maior | `NENHUM` |
| 7 | Auditoria MLMOVE estrita (`tools/mlmove_audit_parser.py`) | `FIXED_AND_VALIDATED` | Sim | Sim (`6/6` testes Python) | Sim (`28.389/28.389` inferências exatas, `source_key=total_onnx_inferences`, `0` NaN/Inf, `16 Hz`, `p50=2.769ms`, `p95=3.010ms`) | Nenhum | `NENHUM` |

- **Rotação JSONL e legados (Onda 4.2):** `4/4` JSONLs V4 da sessão `match_20261227_131755` válidos (`0` inválidos, `0` BOM), `90/90` legados V4 rotacionados preservados intactos; `101/106` totais preservados (`5` streams append-only pré-existentes não-rotacionados cresceram: `diagnostic_replay_events.jsonl`, `opening_assignment_lifecycle.jsonl`, `positioning_one_bot_canary.jsonl`, `positioning_v3_ct_single_authority.jsonl`, `shadow_route_suggestions.jsonl`).
- **Pendências futuras mantidas em aberto (Onda 5 NÃO iniciada):** `AUTH-04`, `MAP-02`, `MAP-03`, `MAP-04`, `MAP-05`, `MAP-06`, `MAP-07`, `ARQ-01`, `ARQ-02`, `ARQ-03`, `MOD-01`, `MOD-02`, `MOD-03`, `PERF-09`, mais os residuais da Onda 4.2 (`tr_unrecovered_stuck_count=5`, `match_completed.flag` orgânico em fim natural e amostra orgânica de flash contextual aprovada).
- **Chancela humana:** `HUMAN_HOMOLOGATED = NENHUM` (`APPROVED_BY_USER` **não** emitido).

---

## Atualização — Onda 4.3 (Fechamento de Navegação TR V4, Recuperações e Pendências Funcionais)

- **Veredito canônico:** `WAVE4_3_PARTIAL` (`AGENT_REVIEWED`, `APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`).
- **Relatório canônico:** `CsBot_Onda4_3_Fechamento_Navegacao.md`.
- **DLL Release implantada:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5417984` bytes, SHA-256 `c17f16a2d093d07dc97ff73d43c19b2127e768b06a670de982608af58bb5aeeb` (`DEPLOY_PARITY = True`).
- **Proteção Regra 06:** `17/17` artefatos protegidos/anteriores intactos; backup da DLL baseline `0bbc55e945e738bbd3db31687cce840f99014507fb84e5976fd6efdc1495e7d2` salvo em `reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/backup_rule06/CsBotManager.dll.wave4_2.bak`.
- **Revisão independente (Regra 07):** `Wave 4.3 Code Reviewer` (`research`, `pro`) — rodada 1 `BLOCKED` (10 achados: 2 `ALTO`, 6 `MÉDIO`, 2 `BAIXO`), todos corrigidos e confirmados em rodada 2 como `APPROVED`; subagente encerrado (`0` ativos).
- **Status dos 7 itens de escopo da Onda 4.3:**
  1. `MOV-01` (5 portais TR V4): **PARCIAL (melhora expressiva)** — em cenário controlado `WAVE4_3_NAVIGATION_SUITE` (`6/6 PASS`, `5/5` portais cruzados com `unrecDelta = 0` e `noSkyLoop = True`); na MR12 real, `V4_RECOVERY_BUDGET_EXHAUSTED` caiu de `5` para `3` (`-40.0%`), com `0` esgotamentos em `389->504` (`17/17`), `541->540` (`18/19`), `1216->1133` (`16/17`) e `757->981` (`22/22`); residuais: `R05 611->693` (`X=-903.9`), `R06 960->962` (`750.1,-1146.8,-258.2`) e `R17 743->783` (`1135.3,243.2,-238.4`). `MaxRecoveriesPerPhase = 1` e `MaxRecoveriesGlobal = 2` preservados.
  2. Encerramento natural MR12: **FECHADO (`AUTOMATED_CHECK_PASS`)** — `W43_MATCH_END_FLAG` (`PASS`, `243` bytes, sem BOM) + MR12 real encerrada por `MATCH_COMPLETED_FLAG` (`flag=True`, `CT 8 x 13 TR`, `21` rounds oficiais, `second_match_started = False`, `running_dedicated_after_stop = 0`).
  3. Rotação dos 5 JSONLs legados: **FECHADO (`AUTOMATED_CHECK_PASS`)** — `SessionJsonlAsyncWriter` assíncrono, lock-free com barreira `TaskCompletionSource`, UTF-8 sem BOM; `overlap = 0`, `no_bom = True`, `valid_json = True` em 2 sessões consecutivas + MR12 (`9` JSONLs rotacionados), `legacy_intact = 5/5`.
  4. Falha histórica `CompetitiveAimUtilityClosureTests.F2_F3_WallObstructionCallback_BlocksContextualFlashAndHeWithoutRelaxingSafety`: **FECHADO (`AUTOMATED_CHECK_PASS`)** — `hegrenade` agora verifica parede frontal `140u` com 1 fallback de arco raso `-14°` *fail-closed* (`flatBlocked == false`), mantendo `HE_SAFETY_UNPROVEN_PRESERVED` e check pós-`EvaluateContextualHe`; `285/285` xUnit PASS + `10/10` Python PASS.
  5. Flashes contextuais residuais: **FECHADO (`AUTOMATED_CHECK_PASS`)** — `WAVE4_FLASH_SUITE` `4/4 PASS` (`W4F2`: `yawDelta=174.7°`, `throwerBlind=0.24s`, `nonThrowerBlinded=0`, `pfn=False`) + flash orgânica MR12 `utask_2_3` (`CtRetakeFlash`) com `3` inimigos cegados (`0.15s`, `0.64s`, `0.93s`), `maxAllyBlind=0.61s`, `nonThrowerBlinded=0`, `3` bloqueios preventivos `FLASH_SELF_BLIND_RISK`, `0` falsos negativos.
  6. `MID_CONTROL` / `WINDOW_CONTROL`: **DOCUMENTADO E OBSERVADO** — `STANDARD_2A_1MID_2B` (`17/17` commits CT V4), `CT:WINDOW_CONTROL` (`12/17` chegadas, `70.59%`), `CtFormationRole.Mid_Controller` mapeado em `MirageTacticalCatalog.cs` / `FormationSeatAllocator.cs`.
  7. Regressões Ondas 1–4.2: **FECHADO (`AUTOMATED_CHECK_PASS`)** — `FUNCTIONAL_GAPS` `24/24 PASS`, `MLMOVE` `27291/27291` (`0` NaN/Inf, `16 Hz`), `63.84 Hz`, `OnTick P99 = 7.8694ms`, `MovementArbitrator P99 = 1.7189ms`, `0` exceções, `0` leaks.
- **Itens mantidos abertos para Onda 5 (não iniciada — Regra 08):** `AUTH-04`, `MAP-02..07`, `ARQ-01..03`, `MOD-01..03`, `PERF-09`, além dos 3 casos residuais `MOV-01` (`611->693`, `960->962`, `743->783`).
- **Chancela humana:** `HUMAN_HOMOLOGATED = NENHUM` (`APPROVED_BY_USER` **não** emitido).

---

## Atualização — Onda 4.4 (Fechamento Cirúrgico dos Três Portais Residuais TR V4)

- **Veredito canônico:** `WAVE4_4_PARTIAL` (`AGENT_REVIEWED`, `APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`).
- **Relatório canônico:** `CsBot_Onda4_4_Fechamento_Portais.md`.
- **DLL Release implantada:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5438976` bytes, SHA-256 `72ad5806addd5eeb70dcd89705569b7985bdb8c92441b015258d09840d41c10f` (`DEPLOY_PARITY = True`).
- **Proteção Regra 06:** `18/18` artefatos protegidos/anteriores intactos; backup da DLL baseline `c17f16a2d093d07dc97ff73d43c19b2127e768b06a670de982608af58bb5aeeb` salvo em `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/backup_rule06/CsBotManager.dll.wave4_3.bak`.
- **Revisões independentes (Regra 07):** Rodada 1 (`APPROVED`), Rodada 2 (`BLOCKED` -> H1/M1/M2/M3/L1-L3 corrigidos -> `APPROVED`), R3 (`APPROVED`), R4 (`APPROVED`); todos os subagentes encerrados (`0` ativos).
- **Status dos 3 portais residuais `MOV-01` da Onda 4.4:**
  1. `611->693`: **FECHADO (`AUTOMATED_CHECK_PASS`)** — controlado `W44_PORTAL_611_693` `PASS` (`CROSSING_CONFIRMED`, `moved=81.0u`, `maxDz=62.2`, `unrecDelta=0`); MR12 real **`6/6` (100.00%)** cruzamentos com sucesso (`1` recuperado, **`0` esgotados**).
  2. `743->783`: **FECHADO (`AUTOMATED_CHECK_PASS`)** — controlado `W44_PORTAL_743_783` `PASS` (`CROSSING_CONFIRMED`, `moved=51.3u`, `maxDz=0.0`, `sawRec=True`, `unrecDelta=0`); MR12 real **`13/13` (100.00%)** cruzamentos com sucesso (**`0` esgotados**).
  3. `960->962`: **PARCIAL (melhora com `subProbe=1`, residual com bloqueio atrás)** — controlado `W44_PORTAL_960_962` `PASS` (`CROSSING_CONFIRMED`, `curArea=962`, `sawRec=True`, `unrecDelta=0`); MR12 real `20/24` (83.33%) cruzamentos (`2` recuperados via `_P1` em `R06 s8` e `R14 s2`, `2` esgotados em `R07 s1` e `R12 s1` na mesma quina `(750.1, -1146.8, -258.2)`).
- **Regressões e MR12 real (`match_20261227_201658`, `CT 6 x 13 TR`, `19` rounds oficiais):**
  - `WAVE4_4_PORTAL_SUITE` R5: `3/3 PASS`; `WAVE4_3_NAVIGATION_SUITE` R2: `6/6 PASS`; `FUNCTIONAL_GAPS` R2: `24/24 PASS`; `Wave4_4PortalClosureTests`: `13/13 PASS`; suíte xUnit direcionada R4: `269/269 PASS`.
  - `WAVE4_FLASH_SUITE` R2/R3: `3/4 PASS` (`W4F1/W4F2/W4F3` `PASS`, `W4F2` `yawDelta=174.1°`, `throwerBlind=0.24s`; `W4F4` falhou por `OBJECTIVE_LOCK:BombObjective:C4Carrier` ao selecionar `trs[0]` no setup do harness, sem regressão de produção).
  - Residuais MR12 `V4_RECOVERY_BUDGET_EXHAUSTED = 4`: `R07 s1 960->962`, `R12 s1 960->962`, `R08 s10 389->504` (`FINAL_APPROACH_V3`, `-690.5, 546.1, -82.1`), `R13 s7 510->573` (`828.8, 551.9, -250.3`).
  - Saúde global: `MATCH_COMPLETED_FLAG flag=True`, `second_match_started=False`, `running_dedicated_after_stop=0`, `MLMOVE 22762/22762` (`0` NaN/Inf, `16 Hz`, `p99=3.29ms`), `63.82 Hz`, `OnTick P99=8.4893ms`, `MovementArbitrator P99=2.1249ms`, `CT V4` `15` commits / `12` completed / `0` dual-owner, `legacy_intact=5/5`, `9` JSONLs rotacionados válidos sem BOM, `EXC=0`.
  - `MaxRecoveriesPerPhase = 1`, `MaxRecoveriesGlobal = 2`, `MaxBodyBlockYieldTicks = 38`, `StuckContinuousTicksThreshold = 64` e teto inclusivo de 48 ticks preservados.
- **Itens mantidos abertos para Onda 5 (não iniciada — Regra 08):** `AUTH-04`, `MAP-02..07`, `ARQ-01..03`, `MOD-01..03`, `PERF-09`, mais residuais `MOV-01` (`960->962` `R07/R12`, `389->504` `R08`, `510->573` `R13`) e seleção determinística não-C4 em `W4F4`.
- **Chancela humana:** `HUMAN_HOMOLOGATED = NENHUM` (`APPROVED_BY_USER` **não** emitido).

---

## Atualização — Onda 5 (Modularização, Arquitetura Multi-Mapa e Organização do Código)

- **Veredito canônico:** `WAVE5_AUTOMATED_PASS` (`AGENT_REVIEWED`, `APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`).
- **Relatório canônico:** `CsBot_Onda5_Arquitetura_Multimapa.md`.
- **DLL Release implantada:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5480960` bytes, SHA-256 `1dac4814493ff85ea20f582d43f72ac5a73915bfe6d22eaa9c3cc0ee1571e2d9` (`DEPLOY_PARITY = True`).
- **Perfil CT V4 externalizado em JSON:** `src/CsBotManager/MapProfiles/de_mirage_ct_v4_traversal_profiles.json` — SHA-256 `57bfbf21e31fa7a0bc6fb38e0c564b734b631ea4d6be4309aaccf644eb7057ca` (paridade local/servidor `True`).
- **Proteção Regra 06:** `19/19` artefatos protegidos/anteriores intactos; backup da DLL baseline da Onda 4.4 (`72ad5806addd5eeb70dcd89705569b7985bdb8c92441b015258d09840d41c10f`) salvo em `reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/backup_rule06/CsBotManager.dll.wave4_4.bak`.
- **Revisão independente (Regra 07):** `Wave 5 Architecture Reviewer` (`research`, `pro`) — **`APPROVED`** (`0 BLOCKER`, `3 MEDIUM` corrigidos e retestados antes do deploy, `5 LOW` registrados sem bloqueio); subagente encerrado (`0` ativos).
- **Status dos achados arquiteturais da Onda 5:**
  - `AUTH-04`: **`REFACTORED_AND_VALIDATED`** — `unsafe` isolado exclusivamente em `UnsafeCcsBotMemoryBridge` (`INativeBotMemoryBridge`), `21/21` offsets preservados literalmente.
  - `MAP-02..07`: **`REFACTORED_AND_VALIDATED`** — `SectorClassifierRegistry` (`18` call sites), `NavGraphFileLocator` (zero paths absolutos em `NavMeshGraph.cs` + `RegisterSearchDirectory(ModuleDirectory)` após catch real de runtime `NavOrProfileMissing`), `MapProfileManager.GetBuiltInSafeSpot`, `MapUtilityTargetRegistry` (`4` call sites), `MapTacticalCatalogRegistry` + `MapPlayableBounds` extensível, e `de_mirage_ct_v4_traversal_profiles.json` + loader *fail-closed* com cache (`8/8` arestas e `1/1` PortalChain com paridade exata).
  - `ARQ-01`: **`REFACTORED_AND_VALIDATED`** — `CsBotManagerPlugin.cs` (`11954 -> 10564` LOC) dividido em `Plugin/CsBotManagerPlugin.ChatCommands.cs` e `Plugin/CsBotManagerPlugin.V3AuthorityBridge.cs`.
  - `ARQ-02`: **`PARTIALLY_VALIDATED`** — `DefuseTraceWriter.cs`, `Locomotion/BotLocomotionDriver.BombAndDefuse.cs` (`4819 -> 4643` LOC) e `Utility/UtilityLineupTaskCoordinator.AuditExport.cs` (`3871 -> 3688` LOC); `EconomyManager`, `ProDuelAndPreAimController`, `OpeningRouteCanaryController` e coordenadores V3 mantidos como `NO_CHANGE_JUSTIFIED`.
  - `ARQ-03`: **`REFACTORED_AND_VALIDATED`** — `NativeLocomotionSlotStateStore.cs` (10 dicts por slot) e `Locomotion/MovementArbitratorContracts.cs` (`161` linhas extraídas).
  - `MOD-01..03`: **`REFACTORED_AND_VALIDATED`** — `Models.cs` (`54/54` tipos) dividido em 5 arquivos sob `Domain/Models/`; `IWorldPoint3D` implementado nos 7 tipos 3D; `UtilityTaskContracts.cs`; `PositioningSharedAuthorityContracts.cs`.
  - `PERF-09`: **`REFACTORED_AND_VALIDATED`** — `CsBotJsonOptions` (`0` `new JsonSerializerOptions` restantes em `src/`, `34` usos compartilhados); pool A\* de `NavMeshGraph.FindShortestAreaPath` em `NO_CHANGE_JUSTIFIED`.
- **Validações executadas:**
  - xUnit regressão: `244/244 PASS` (`0` falhas); xUnit direcionado pós-fix `NavGraphFileLocator`: `28/28 PASS`.
  - Suítes controladas CS2 (com flags V4): `FUNCTIONAL_GAPS` **`24/24 PASS`** (`56.7s`), `WAVE4_4_PORTAL_SUITE` **`3/3 PASS`** (`50.7s`), `WAVE4_3_NAVIGATION_SUITE` **`6/6 PASS`** (`49.2s`).
  - MR12 real (`match_20261228_003410`, `CT 13 x 7 TR`, `20` rounds oficiais, `1629.54s`): término natural (`MATCH_COMPLETED_FLAG flag=True`, `second_match_started=False`, `running_dedicated_after_stop=0`), `EXC=0`, `MLMOVE 25682/25682` (`0` NaN/Inf, `16 Hz`, `p99=3.324ms`), `63.83 Hz`, `OnTick P99=8.7223ms`, `MovementArbitrator P99=1.8843ms` (`-11.32%`), `BotLocomotionDriver_NavAndObjectives P99=1.7041ms` (`-12.81%`), `CT V4` `15` commits / `13` completed / `0` `edge_failures` / `0` `profile_mismatches` / `0` dual-owner, `TR V4` `20` commits / `6` completed / `0` concurrent / `0` leases ativos, `Utility` `170 req / 61 start / 57 conf / 55 det / 0 stuck / 0 phys_inc / max_drift=0.04u`, `WeaponAuthority` `0` supressões, `9/9` JSONLs rotacionados sem BOM, `5/5` legados intactos.
- **Residuais mantidos abertos (fora do escopo da Onda 5):**
  - `MOV-01`: `960->962` (`W44 R07/R12` e `W5 R12 s8`), `389->504` (`W44 R08`; `W5 14/14`), `510->573` (`W44 R13`), mais episódios observados em W5 (`R07 s9 783->789`, `R08 s2 757->981`, `R16 s7 1468->1496`).
  - `TAC-03`: seleção determinística não-C4 no setup de `W4F4` (`UtilityCoordinationScenarioRunner.Wave4ContextualFlash.cs`) e validação orgânica contínua de flashes contextuais.
- **Chancela humana:** `HUMAN_HOMOLOGATED = NENHUM` (`APPROVED_BY_USER` **não** emitido).

---

## Atualização — Fechamento Funcional Pós-Onda 5 (Continuidade Tática TR + Navegação PositioningV4)

- **Veredito canônico:** `FUNCTIONAL_TR_V4_PARTIAL` (`AGENT_REVIEWED`, `APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`).
- **Relatório canônico:** `CsBot_Fechamento_Funcional_TR_V4.md`.
- **DLL Release implantada:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5541888` bytes, SHA-256 `6185197512eb117b802300e12c8342edd5f4a64a4e7dc4be056d4f2ff1472c36` (`DEPLOY_PARITY = True`).
- **Proteção Regra 06:** `20/20` artefatos protegidos/anteriores intactos; backup da DLL baseline da Onda 5 (`1dac4814493ff85ea20f582d43f72ac5a73915bfe6d22eaa9c3cc0ee1571e2d9`, `5480960` bytes) salvo em `reports/melhorias_pro/melhoria_pro_v3/post_wave5_tr_v4_closure/backup_rule06/CsBotManager.dll.wave5.bak`.
- **Revisão independente (Regra 07):** `Independent Code Reviewer` (`research`, `pro`) — Rodada 1 `BLOCKED` (`3` P0 e `4` P1 corrigidos), Rodada 2 **`APPROVED`** (`0` bloqueadores P0/P1 remanescentes); subagente encerrado (`0` ativos).
- **Categorização explícita dos itens tratados e pendentes:**

| Item | `IMPLEMENTED` | `CONTROLLED_VALIDATED` | `ORGANIC_VALIDATED` | `PARTIALLY_VALIDATED` | `RESIDUAL_OPEN` | `HUMAN_HOMOLOGATED` |
|---|---|---|---|---|---|---|
| **Frente 1 — Continuidade Tática TR (`PositioningV4TacticalContinuity` + leases por slot + `JustSuspendedThisTick` + dano hostil com janela)** | Sim | Sim (`23/23` xUnit, `PW5_TR_LOCAL_PREEMPT_AND_RESUME PASS`, `PW5_TR_MULTI_ENEMY_ADAPT_OR_ABORT PASS`) | Parcial (`ENEMY_VISIBLE_INTERRUPTION: 9 -> 0`, `DAMAGE_INTERRUPTION: 1 -> 0`, `3` retomadas reais, `0` dual-owner, `0` leases órfãos) | Sim (`FIXED_PARTIALLY_VALIDATED`: `plans_completed = 0/17`, `2` handoffs V4→V3, `6` `TEAM_HOLD_TIMEOUT`) | `TEAM_HOLD_TIMEOUT` (`6` casos) e conversão final até `PLAN_COMPLETED` | `NENHUM` |
| **Frente 2 — Navegação TR V4 `MOV-01` (`MOV-RC1` + `MOV-RC2` + `MOV-RC3`)** | Sim | Parcial (`WAVE4_4 3/3 PASS`, `WAVE4_3 6/6 PASS`, `FUNCTIONAL_GAPS 24/24 PASS`, `PW5 5/6 PASS`; `PW5_NAV_960_962_SANDWICH` artefato `29.5u < 32.0u`) | Parcial (`0` recorrências em `783->789`, `757->981`, `960->962`, `1468->1496` na MR12 real) | Sim (`FIXED_PARTIALLY_VALIDATED`: `5/6` novos esgotamentos em `723->722`, `1/6` em `722->724`, `1` `STUCK_INSIDE_NARROW_CHOKE_CANCEL_FAIL_CLOSED` em `1139->1219`) | `723->722` (`[1190.9, 119.9, -163.9]`), `722->724` (`[1232, 141.3, -166.6]`), `1139->1219`, ajuste de espaçamento do harness `PW5_NAV_960_962_SANDWICH` | `NENHUM` |
| **Posicionamento e disciplina CT** | — | — | — | — | **Sim (mantido em aberto para avaliação posterior)** | `NENHUM` |
| **Utilitárias defensivas CT** | — | — | — | — | **Sim (mantido em aberto para avaliação posterior)** | `NENHUM` |
| **Flashes coordenadas TR** | — | — | — | — | **Sim (mantido em aberto para avaliação posterior)** | `NENHUM` |
| **Segurança das origens de lançamento** | — | — | — | — | **Sim (mantido em aberto para avaliação posterior)** | `NENHUM` |
| **`W4F4` (harness selecionando portador da C4)** | — | — | — | — | **Sim (`V4WeaponWriterBlocked`, mantido em aberto fora do escopo)** | `NENHUM` |
| **`ARQ-02` (modularização parcial)** | Sim (Onda 5) | Sim (Onda 5) | — | Sim | **Sim (mantido em aberto)** | `NENHUM` |
| **Demais resíduos arquiteturais da Onda 5** | — | — | — | — | **Sim (mantido em aberto)** | `NENHUM` |

- **Regressões e MR12 real (`match_20261228_023743`, `CT 13 x 4 TR`, `17` rounds oficiais, `1299.98s`):**
  - `MATCH_COMPLETED_FLAG flag=True`, `second_match_started=False`, `running_dedicated=0`, `STDOUT_EXCEPTIONS=0`.
  - `MLMOVE`: `20411/20411` (`100.00%`) válidas, `0` NaN/Inf, `16 Hz`.
  - `effective_tickrate_hz = 63.78 Hz`, `OnTick_Total P99 = 8.9723 ms` (`mean = 3.8569 ms`), `MovementArbitrator_ResolveAndApply P99 = 1.9729 ms` (`+4.70%` vs Onda 5 `1.8843 ms`).
  - `CT V4`: `10/13` (`76.92%`) concluídos, `0` leases residuais; `Plants = 11`, `Defuses = 6`, `Exploded = 0`.
  - `MaxRecoveriesPerPhase = 1`, `MaxRecoveriesGlobal = 2`, `MaxBodyBlockYieldTicks = 38`, `StuckContinuousTicksThreshold = 64` preservados literalmente.
- **Chancela humana:** `HUMAN_HOMOLOGATED = NENHUM` (`APPROVED_BY_USER` **não** emitido).

---

## Atualização — Governança, Contratos e Consolidação dos 13 Resíduos Ativos (`2026-12-28`)

- **Escopo:** Auditoria arquitetural e documentação permanente (`SEM ALTERAÇÕES FUNCIONAIS` em `src/`, `tests/`, lineups, ONNX ou binários).
- **Relatório canônico:** `CsBot_Governanca_Agentes_Arquitetura.md` (`AGENT_REVIEWED`, `APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`).
- **DLL preservada sem mutação:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5541888` bytes, SHA-256 `6185197512eb117b802300e12c8342edd5f4a64a4e7dc4be056d4f2ff1472c36` (`DEPLOY_PARITY = True`, `20/20` artefatos protegidos intactos).
- **Governança instalada:** `AGENTS.md` (`1.3.0-architecture-governance`), `docs/architecture/CONTRACTS.md`, `docs/architecture/SYSTEM_MAP.md`, `docs/quality/VALIDATION_GATES.md`, `docs/quality/CHECKPOINT_PROTOCOL.md`, `docs/agents/CENTRAL_INTEGRATOR.md`, `docs/agents/NAVIGATION.md`, `docs/agents/TACTICS.md`, `docs/agents/COMBAT.md`, `docs/agents/UTILITIES.md`.

### Catálogo Consolidado dos 13 Resíduos Ativos (Status Honesto — Nenhum Promovido Sem Prova Orgânica)

| ID Ativo | Domínio | Resumo Objetivo do Problema Residual | Status Honesto | Evidência de Origem | Próximo Gate / Ação |
|---|---|---|---|---|---|
| **`TR-01`** | `TACTICS` | Fragilidade residual na continuidade/adaptação macro TR após interrupção ou replanejamento (`AdaptOrReplan` / handoff V4→V3→Utility AI sem garantia consistente de retomada coletiva até o bombsite). | `PARTIALLY_VALIDATED` / `RESIDUAL_OPEN` | `CsBot_Fechamento_Funcional_TR_V4.md` (`2` `MULTI_ENEMY_CONFIRMED_REPLAN`, `1` `PREEMPTION_OSCILLATION_LIMIT`, `2` handoffs V4→V3) | Investigar junto a `TR-02` (`GATE A/B/E`) |
| **`TR-02`** | `TACTICS` + `COMBAT` + `NAVIGATION` | **MR12 Integrada (`match_20261229_130123`):** `PLAN_COMPLETED` subiu de `0/17` para **`3/23` (`13.04%`)**, `TEAM_HOLD_TIMEOUT = 0/23` (vs `6/17`), `ENEMY_VISIBLE_INTERRUPTION = 0/23`, `DAMAGE_INTERRUPTION = 0/23`, `3` retomadas e `3` adaptações/replanejamentos; porém `10/23` planos (`10/11 B_EXECUTE`) foram abortados por `MOV-01` (`V4_RECOVERY_BUDGET_EXHAUSTED`). | **`PARTIALLY_VALIDATED`** | `CsBot_Validacao_Integrada_MR12.md`, `positioning_v4_full_route_summary.json` | Corrigir `MOV-01` (`722->724`) para destravar conversão de `B_EXECUTE` |
| **`TR-03`** | `TACTICS` | Conversão de execução TR em objetivo/plant pós-handoff e cobertura coordenada do portador da C4 (evitar colapso em rounds difíceis ou atraso de execução como nos residuais de `Split B`). | `PARTIALLY_VALIDATED` / `RESIDUAL_OPEN` | `CsBot_Onda4_1_Fechamento_Residual.md`, `CsBot_Fechamento_Funcional_TR_V4.md` (`11` plants, `CT 13 x 4 TR`) | Validar conversão após fechar `TR-02` (`GATE E`) |
| **`MOV-01`** | `NAVIGATION` | **MR12 Integrada (`match_20261229_130123`):** portais anteriores com exposição real (`960->962` `12/12`, `611->693` `1/1`, `743->783` `6/6`, `389->504` `2/2`, `783->789` `7/7`, `757->981` `22/22`) tiveram **`0` esgotamentos** e `reentries_within_16t = 0`. Porém **`unrecovered_stuck_count = 10/23`** (vs `6/17`), com **`7/10` no mesmo ponto `722->724` `[1232.1, 138.6, -166.6]`** sem `recovery_attempt` antes de `CANCEL_FAIL_CLOSED`. `510->573` e `1468->1496` = `NOT_EXERCISED`; `1139->1219` = `INSUFFICIENT_EVIDENCE`. | **`CONFIRMED_DEFECT` (portal `722->724`) / `PARTIALLY_VALIDATED`** | `CsBot_Validacao_Integrada_MR12.md`, `positioning_v4_tick_trace_match_20261229_130123.jsonl` | Investigar e corrigir `722->724` (e `747->709`, `723->722`, `205->230`) após autorização humana |
| **`OBS-01`** | `OBSERVABILITY` / `GOVERNANCE` | **MR12 Integrada (`match_20261229_130123`):** `graphify-out/` atualizado (`24.085` nós) e `DecisionTraceAuditLogger` validado organicamente (`6.955` eventos válidos, UTF-8 sem BOM, `bad_lines = 0`: `DECISION:IGL=48`, `DECISION:UTILITY=103`, `AUTHORITY:MOVEMENT_ARBITRATOR=6.653`, `PHYSICAL_ACTION:UTILITY=48`, `RESULT:UTILITY=103`). `stage == INTENT` dedicado segue ausente (`0` emissões — P3). | **`PARTIALLY_VALIDATED`** | `CsBot_Validacao_Integrada_MR12.md`, `decision_trace_audit_match_20261229_130123.jsonl` | Adicionar emissor `INTENT` opcional em janela futura |
| **`QA-01`** | `QA` / `UTILITIES` | Harness `W4F4` (`UtilityCoordinationScenarioRunner.Wave4ContextualFlash.cs`) corrigido com `SelectEligibleTrThrowerForHarness` (`OrderBy(p => p.Slot)`, exclui portador da C4, checa `IsSlotActive`, `IsSlotObjectiveOrLeaseLocked`, `CanExternalWriterModifyWeapon` e `IsEnemyVisible`); `OBJECTIVE_LOCK` preservado intacto em produção. | **`FIXED_AND_CONTROLLED_VALIDATED`** | `CsBot_Bloco4_Utilitarias_Flashes.md` (`WAVE4_FLASH_SUITE 4/4`, `W4F4 slot=3 skipC4=2`, `B4_08 c4Slot=5 bloqueado, eligSlot=1 HE+MOL det=True`) | Manter regressão em futuras execuções |
| **`QA-02`** | `QA` / `NAVIGATION` | Harness `PW5_NAV_960_962_SANDWICH` reposicionado para `(765.0, -1110.0, -255.5)` (`|dx|=14.9u`, `|dy|=36.8u >= 32.0u`, `dist2D=39.70u < 48.0u`, sem sobreposição de AABBs 32x32). | **`FIXED_AND_CONTROLLED_VALIDATED`** | `CsBot_Bloco1_MOV01_Recovery_Estrutural.md` (`POST_WAVE5_TR_V4_SUITE 6/6 PASS`, `PW5_NAV_960_962_SANDWICH PASS`, `curArea=962`, `sawRec=True`, `unrecDelta=0`) | Manter regressão em futuras execuções |
| **`QA-03`** | `QA` / `GOVERNANCE` | **Bloco 5 (`QA-03`):** Consolidada matriz `docs/quality/REGRESSION_MATRIX_BY_BEHAVIOR_CLASS.md` (`24/24` classes sem duplicação de cenários) e runner `tools/run_consolidated_regression.py` (`PASS` / `FLAKY_PASS_ON_RETRY` / `FUNCTIONAL_DEFECT`, soma de exceções em todas tentativas + `stderr_log`). Execução completa: `147/147` xUnit, `5/5` Python, `51/51` CS2 (`exc=0`, `flaky=[]`, `defects=[]`). | **`FIXED_AND_CONTROLLED_VALIDATED`** | `CsBot_Bloco5_Preparacao_Validacao_Integrada.md`, `consolidated_regression_report.json` | Manter runner consolidado nos próximos gates (`GATE D/E`) |
| **`CT-01`** | `TACTICS` | **MR12 Integrada (`match_20261229_130123`):** **`20/20` planos CT V4 concluídos** (`9` full 5/5 + `11` degraded), `0` cancelamentos, `0` `member_losses`, `0` `edge_failures`, `0` `dual_owner`, `0` `ownership_gap`; `3/23` deferidos ao IGL (`R01`, `R13`, `R18`); drift em `DEFENSIVE_HOLD`: `A_ANCHOR=0.0u`, `B_ANCHOR=1.3u avg / 22.8u max`, `CONNECTOR=0.1u avg`. **Ressalvas:** `WINDOW_CONTROL` `18/20` chegadas com `facing_sector=0/18` e `held=0/18`; `rotation_events=0` (`NOT_EXERCISED`). | **`ORGANIC_VALIDATED` (com ressalva P2 em `WINDOW_CONTROL`)** | `CsBot_Validacao_Integrada_MR12.md`, `positioning_v4_ct_full_team_summary.json` | Auditar `facing`/`held` de `WINDOW_CONTROL` |
| **`TR-04`** | `TACTICS` / `NAVIGATION` | **MR12 Integrada (`match_20261229_130123`) — CAUSA-RAIZ CONFIRMADA (P1):** **`21/23` rounds oficiais** (`R02..R07`, `R09..R23`, e `R01` antes do `ft_end` `t=1705`) tiveram movimento físico do portador da C4 **antes do `ROUND_FREEZE_END`** (`66.40u`–`377.52u`; **`835.96u` em `R13`**). `BombObjective` publica `C4Carrier_AdvanceToSite_A/B` no tick do `ROUND_START`, e `MovementAuthorityIsolation.ApplyCorridorSteer` chama **`pawn.Teleport(null, null, vel)`** (`VELOCITY_ONLY_TELEPORT`: `4.213x` em C4, `30x` em não-C4, **`has_pos = 0/12.104`**). Controle natural `R08` (`HoldStop`): `tp=0`, `disp=0.00u`. | **`CONFIRMED_DEFECT` (P1)** | `CsBot_Validacao_Integrada_MR12.md`, `freeze_time_c4_audit_match_20261229_130123.jsonl` | Autorizar guarda de `isFreezeTime` em `BombObjective` e `MovementAuthorityIsolation.ApplyCorridorSteer` |
| **`UTL-01`** | `UTILITIES` | **MR12 Integrada (`match_20261229_130123`):** `0/3` flashes orgânicas aprovadas (`FLASH_SELF_BLIND_RISK=2`, `FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE=1`), `false_negatives=0`, `allies_blinded=0`, `max_ally_blind=0.00s`, `stuck_replay=0`, `phys_inc=0`, `max_drift=0.03u`. **Achado:** `7/7` `TR:molotov` contextuais completaram com `PHYSICAL_MISS`. | **`PARTIALLY_VALIDATED`** | `CsBot_Validacao_Integrada_MR12.md`, `flash_safety_contextual_audit.json`, `utility_task_audit_20261229_133150.json` | Auditar geometria/alcance das `7/7` `TR:molotov` `PHYSICAL_MISS` e oportunidade de flash |
| **`UTL-02`** | `UTILITIES` | **MR12 Integrada (`match_20261229_130123`):** CT `28/63` smokes (`28 VERIFIED`), `3/3` HEs (`1 HE_DAMAGE_VERIFIED`, `1 VERIFIED`, `1 PHYSICAL_MISS`), `0/2` `incgrenade` (`2` canceladas legítimas). `ct_audio_defense`: `123` evals, `15` `grenade_audio_records` (`1 VALID_GRENADE_AUDIO`, `2 OCCLUDED`, `hidden_enemy_coords_exposed=false`). | **`ORGANIC_VALIDATED` (smokes/HE/áudio)** / **`PARTIALLY_VALIDATED` (incgrenade/flash)** | `CsBot_Validacao_Integrada_MR12.md`, `utility_task_audit_20261229_133150.json`, `ct_audio_defense_audit_20261229_133150.json` | Monitorar conversão orgânica de `incgrenade` e flash defensiva |
| **`UTL-03`** | `UTILITIES` | **MR12 Integrada (`match_20261229_130123`):** `STANDSPOT_EXPOSED_KNOWN_THREAT` atuou organicamente (`371` filtros pré-plano + `12` cancelamentos de smoke: `10 CT` + `2 TR`), `stuck_replay=0`, `physical_inconsistency=0`, `max_origin_drift=0.03u`. | **`ORGANIC_VALIDATED`** | `CsBot_Validacao_Integrada_MR12.md`, `utility_task_audit_20261229_133150.json` | Manter regressão em futuras partidas |
| **`ARC-01`** | `ARCHITECTURE` | **Bloco 5 (`ARC-01`):** Reavaliação de `ARQ-02` e `PERF-09` sem refatoração especulativa: `NavMeshGraph` A* já utiliza `ConcurrentDictionary` (`_pathCache`/`_filteredPathCache`), e pool compartilhado traz risco de reentrância sem ganho medido. Novos loggers criados de forma isolada em `src/CsBotManager/Telemetry/`. | **`NO_CHANGE_JUSTIFIED`** | `CsBot_Bloco5_Preparacao_Validacao_Integrada.md`, `CsBot_Onda5_Arquitetura_Multimapa.md` | Reabrir apenas se surgir evidência causal de ganho em runtime |
| **`ARC-02`** | `ARCHITECTURE` | Nomenclatura histórica de classes, métodos e arquivos que ainda carregam rótulos de ondas/fases antigas (ex.: `PositioningV3*`, `OpeningRouteCanary*`, `2b12_r1_*`, `Wave*`). Backlog estritamente cosmético/organizacional — zero impacto funcional. | **`RESIDUAL_OPEN`** | Registro formal na Validação Integrada Final MR12 (`2026-12-29`) | Avaliar apenas em janela arquitetural pós-homologação |

- **Preservação integral:** Todos os 19 Pontos Mestres (Seção 1), os registros de `AUTH-01..07`, `MAP-01..07`, `TAC-01..06`, `MOV-01`, `PERF-01..09`, `LAT-01`, `ARQ-01..04`, `MOD-01..03`, e os relatórios das Ondas 1–5 e Pós-Onda 5 permanecem intactos acima.
- **Chancela humana:** `HUMAN_HOMOLOGATED = NENHUM` (`APPROVED_BY_USER = FALSE`).

---

## Atualização — Bloco 1: `MOV-01` (Correção Estrutural de Navegação e Recovery TR V4)

- **Veredito canônico:** `MOV01_CONTROLLED_PASS` (`AGENT_REVIEWED`, `APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`).
- **Relatório canônico:** `CsBot_Bloco1_MOV01_Recovery_Estrutural.md` (13 seções completas).
- **Diagnóstico de origem:** `CsBot_Diagnostico_Integrado_MOV01_TR02.md` (`0f582c5097d37da14663e4df5381a2c98308a2dfb34d0caa88b66de3a5ff9722`).
- **DLL Release implantada:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5579776` bytes, SHA-256 `52b20018636c703639b7f6185683e0278e6c99a44f76f6580894d1c3be3a19e4` (`DEPLOY_PARITY = True`).
- **Proteção Regra 06:** `20/20` artefatos protegidos/anteriores intactos; backup da DLL baseline Pós-Onda 5 (`6185197512eb117b802300e12c8342edd5f4a64a4e7dc4be056d4f2ff1472c36`, `5541888` bytes) salvo em `reports/melhorias_pro/melhoria_pro_v3/block1_mov01_structural/backup_rule06/CsBotManager.dll.post_wave5.bak`.
- **Invariantes congelados preservados:** `MaxRecoveriesPerPhase = 1`, `MaxRecoveriesGlobal = 2`, `MaxBodyBlockYieldTicks = 38`, `StuckContinuousTicksThreshold = 64`, teto de recovery `48`/`40` ticks. `PositioningV4TacticalContinuity.cs` (`TR-02`) e `MovementAuthorityIsolation.cs` intactos.
- **Revisões independentes (Regra 07):** 4 rodadas `research` (`pro`, read-only) — R1 `BLOCKED` (12 findings) -> R2 `APPROVED` -> R3 `APPROVED` (1 `P2` + 3 `P3`) -> R4 `BLOCKED` (`P1` falso positivo em `memPerp`) -> R4 follow-up **`APPROVED`** (`0` `P0/P1/P2`); todos os subagentes encerrados (`0` ativos).
- **Validações executadas (sem MR12):**
  - xUnit Release direcionado: **`245/245 PASS`** (`100.00%`, `0` falhas, `0` ignorados, `1m06s`).
  - Servidor CS2 controlado (`44/44`, `100.00%`, `STDOUT_EXCEPTIONS = 0`, `RUNNING_CS2 = 0`): `BLOCK1_MOV01_SUITE 5/5`, `POST_WAVE5_TR_V4_SUITE 6/6`, `WAVE4_4_PORTAL_SUITE 3/3`, `WAVE4_3_NAVIGATION_SUITE 6/6`, `FUNCTIONAL_GAPS 24/24`.

| Item Bloco 1 | `IMPLEMENTED` | `CONTROLLED_VALIDATED` | `ORGANIC_VALIDATED` | `PARTIALLY_VALIDATED` | `RESIDUAL_OPEN` | `HUMAN_HOMOLOGATED` |
|---|---|---|---|---|---|---|
| **`M1` — Memória pós-recovery + não cruzar `BlockedAnchor`** | Sim | Sim (`C1`, `C1_743`, `B1_M1_M2_PORTAL_723_722`, `B1_M1_PORTAL_722_724`, `W44_PORTAL_743_783`) | **NÃO (`ORGANIC_VALIDATION_PENDING`)** | Sim | Validação orgânica MR12 | `NENHUM` |
| **`M2` — Progresso físico separado durante recovery + sem `BodyBlockYield` em recovery** | Sim | Sim (`C2`, `C3`, end-to-end `EvaluateBotTick`, `C2_ActiveRecoveryNeverFreezesOnBodyBlockYield`, `B1_M1_M2_PORTAL_723_722`) | **NÃO (`ORGANIC_VALIDATION_PENDING`)** | Sim | Validação orgânica MR12 | `NENHUM` |
| **`M3` — Overshoot off-route / snap estreito seguro / `OFF_ROUTE_RETURN_TO_SRC`** | Sim | Sim (`C4`, `B1_M3_OVERSHOOT_1139_1219` `hullBlk=False` + `OFF_ROUTE_UNRECOVERABLE`) | **NÃO (`ORGANIC_VALIDATION_PENDING`)** | Sim | Validação orgânica MR12 (caminhada pós-rejoin em partida) | `NENHUM` |
| **`M4` — Volume 3D `TraceHullShape` em `IsHullSegmentClear` + plano `z+19u`** | Sim | Sim (`C5` A/B + `narrowOk`, `B1_M4_LOW_OBSTACLE_HULL_PROBE` `blk=False` em `389->504`) | **NÃO (`ORGANIC_VALIDATION_PENDING`)** | Sim | Não há brush baixo estático em `723->722`/`960->962`; observação `P3` `topRes` em quina | `NENHUM` |
| **`M5` — `useInternalNavSteerFallback` / `ExplicitSpecialTransition`** | Não alterado (`NO_CHANGE_JUSTIFIED`) | Preservado (`PW5 6/6`, `W4.3 6/6`) | — | — | Mantido em observação | `NENHUM` |
| **`QA-02` — Espaçamento AABB `PW5_NAV_960_962_SANDWICH`** | Sim | Sim (`POST_WAVE5 6/6 PASS`, `curArea=962`) | N/A (harness controlado) | Não | Nenhum | `NENHUM` |
| **`TR-01`, `TR-02`, `TR-03`, `OBS-01`, `QA-01`, `QA-03`, `CT-01`, `UTL-01..03`, `ARC-01`** | Sem alteração no Bloco 1 | — | — | — | **Sim (todos preservados intactos)** | `NENHUM` |

- **Chancela humana:** `HUMAN_HOMOLOGATED = NENHUM` (`APPROVED_BY_USER = FALSE`). Parada obrigatória aguardando aprovação humana (Regra `08`).

---

## Atualização — Bloco 3: `CT-01` (Posicionamento, Disciplina Defensiva e Rotações CT)

- **Veredito canônico:** `CT01_CONTROLLED_PASS` (`AGENT_REVIEWED`, `APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`).
- **Relatório canônico:** `CsBot_Bloco3_CT01_Disciplina_Posicionamento.md` (14 seções completas).
- **DLL Release implantada:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5709824` bytes, SHA-256 `12493832eb7e1f2080c9ecf425822b1f9832e6c72b38d30b666379487fafbaba` (`DEPLOY_PARITY = True`).
- **Proteção Regra 06:** `20/20` artefatos protegidos/anteriores intactos; backup da DLL baseline Bloco 2 (`00a389f378e69ead164ab8d23c529be3f02e1604c70e598fd1f24845e685cf7c`, `5636096` bytes) salvo em `reports/melhorias_pro/melhoria_pro_v3/block3_ct01_discipline/backup_rule06/CsBotManager.dll.block2_tr02.bak`.
- **Invariantes congelados preservados:** `MaxRecoveriesPerPhase = 1`, `MaxRecoveriesGlobal = 2`, `MaxBodyBlockYieldTicks = 38`, `StuckContinuousTicksThreshold = 64`. Zero controladores paralelos, zero teleporte posicional (`pawn.Teleport(null, angle, null)` somente para giro angular suave `<= 6.0 deg/tick`), zero conhecimento privilegiado de inimigos.
- **Revisões independentes read-only (Regras 07/09):**
  - Rodada inicial (`CT-01 Code Reviewer`): R1 `BLOCKED` (`2 P1`, `4 P2`, `7 P3`) -> corrigidos -> R2 **`APPROVED`** (`0 P0/P1/P2`).
  - Delta 1 (`CT-01 Delta Reviewer` — angular turn, `MapSiteResolver`, `markCombatActiveNow`): **`APPROVED`** (`P0:0 | P1:0 | P2:1 | P3:3`).
  - Delta 2 (`CT-01 Post-Handoff Delta Reviewer` — `IsCertifiedCtDefensiveHandoff`, `SpotHold_` angular turn, remoção `"apartments"`): **`APPROVED`** (`P0:0 | P1:0 | P2:0 | P3:3`).
  - Delta 3 (`CT-01 TimedHold & Preempt Reviewer` — `TimedHold` look, `float.IsFinite`, `!hasAntiFlashLook`, `suppressStagingRedirect`): **`APPROVED`** (`P0:0 | P1:0 | P2:0 | P3:2`).
  - Delta 4 (`CT-01 HoldStop Brake Reviewer` — `SilenceNativePathingForUtilityBrake` em `TimedHold(`/`SpotHold_`): **`APPROVED`** (`P0:0 | P1:0 | P2:1 | P3:2`).
  - Todos os subagentes encerrados (`0` ativos).
- **Validações executadas (sem MR12):**
  - xUnit Release direcionado (12 classes, `-- RunConfiguration.MaxCpuCount=1`): **`212/212 PASS`** (`100.00%`, `0` falhas, `0` ignorados, `2s`).
  - Servidor CS2 controlado na mesma DLL final (`51/51`, `100.00%`, `STDOUT_EXCEPTIONS = 0`, `RUNNING_CS2 = 0`): `BLOCK3_CT01_SUITE 5/5`, `WAVE4_2_FUNCTIONAL_SUITE 12/12`, `FUNCTIONAL_GAPS 24/24`, `BLOCK1_MOV01_SUITE 5/5`, `BLOCK2_TR02_SUITE 5/5`.

| Item Bloco 3 | `IMPLEMENTED` | `CONTROLLED_VALIDATED` | `ORGANIC_VALIDATED` | `PARTIALLY_VALIDATED` | `RESIDUAL_OPEN` | `HUMAN_HOMOLOGATED` |
|---|---|---|---|---|---|---|
| **`CT-01` — Chegada, orientação watch-yaw e hold pós-handoff (`C1/C2/C12/C13`)** | Sim | Sim (`B3_C1_C2_C12_C13 PASS`, `arr=5/5`, `faceOk=5/5`, `focusHold=1.75s`, `anchorHold=9.25s`, `anchorYawErr=0.9°`, `leasesAfter=0`, `dual=0`) | **NÃO (`ORGANIC_VALIDATION_PENDING`)** | Sim | Drift residual pós-chegada (`B_ANCHOR` `65.3→128.7u`, `WINDOW_CONTROL` `70.2→98.5u`) e validação orgânica MR12 | `NENHUM` |
| **`CT-01` — Contato isolado, fake atrasado e pressão simultânea A/B (`C3/C5/C9`)** | Sim | Sim (`B3_C3_C5_C9 PASS`, `isoOk=True`, `fakeDelayedBlocked=True`, `simBlocked=True`, `leases=5/5`) | **NÃO (`ORGANIC_VALIDATION_PENDING`)** | Sim | Validação orgânica MR12 | `NENHUM` |
| **`CT-01` — Rotação autorizada por rush confirmado (`C4/C8`)** | Sim | Sim (`B3_C4_C8 PASS`, `autoRot=True`, `losses=0->0`, `anchorKept=True`, `delta=192.1u`) | **NÃO (`ORGANIC_VALIDATION_PENDING`)** | Sim | Validação orgânica MR12 | `NENHUM` |
| **`CT-01` — Preempção de combate sem `MoveTo` imediato e retorno (`C7/C11`)** | Sim | Sim (`B3_C7_C11 PASS`, `preempt=True`, `noImmMove=True`, `leasesKept=4`, `losses=0`, `closed=266.4u`) | **NÃO (`ORGANIC_VALIDATION_PENDING`)** | Sim | Validação orgânica MR12 | `NENHUM` |
| **`CT-01` — Morte de aliado e retake pós-plant (`C6/C10`)** | Sim | Sim (`B3_C6_C10 PASS`, `deathOk=True`, `leasesAfterPlant=0`, `retakeCloser=4/4`) | **NÃO (`ORGANIC_VALIDATION_PENDING`)** | Sim | Validação orgânica MR12 | `NENHUM` |
| **`TR-04` — Movimento/teleporte do portador da C4 antes do fim do freeze time** | Não (registro preservado) | Não | Não | — | **Sim (`RESIDUAL_OPEN` — investigar na partida integrada final)** | `NENHUM` |
| **`MOV-01`, `TR-01`, `TR-02`, `TR-03`, `UTL-01..03`, `QA-01`, `QA-03`, `OBS-01`, `ARC-01`** | Preservados | `MOV-01` `5/5`, `TR-02` `5/5`, `W4.2` `12/12`, `FG` `24/24` | — | — | **Sim (todos preservados intactos)** | `NENHUM` |

- **Chancela humana:** `HUMAN_HOMOLOGATED = NENHUM` (`APPROVED_BY_USER = FALSE`). Parada obrigatória aguardando aprovação humana (Regra `08`).

---

## Atualização — Bloco 4: Utilitárias, Flashes e Segurança Tática (`UTL-01..03`, `QA-01`)

- **Veredito canônico:** `UTL_CONTROLLED_PASS` (`AGENT_REVIEWED`, `APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`).
- **Relatório canônico:** `CsBot_Bloco4_Utilitarias_Flashes.md`.
- **DLL Release implantada:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5775360` bytes, SHA-256 `742a22d0f37fb7b922f31f60a77356c49c44461792c9f67103b0d3ceada8cc7c` (`DEPLOY_PARITY = True`).
- **Proteção Regra 06:** `20/20` artefatos protegidos/anteriores intactos; backup da DLL baseline Bloco 3 (`12493832eb7e1f2080c9ecf425822b1f9832e6c72b38d30b666379487fafbaba`, `5709824` bytes) salvo em `reports/melhorias_pro/melhoria_pro_v3/block4_utility_safety/backup_rule06/CsBotManager.dll.block3_ct01.bak`.
- **Invariantes congelados preservados:** `MaxRecoveriesPerPhase = 1`, `MaxRecoveriesGlobal = 2`, `MaxBodyBlockYieldTicks = 38`, `StuckContinuousTicksThreshold = 64`, `FlashSafetyPolicy.MaxSafeAllyBlindDurationSeconds = 0.75f`, `OBJECTIVE_LOCK`, zero conhecimento privilegiado de inimigos, `de_mirage_lineups.json` intacto (`36304c43fcb11d972b6492d552235f219698c3dab7b88f1427379cd16bc9cd52`).
- **Revisão independente read-only (Regras 07/09):** `Block 4 Utility & Safety Reviewer` -> **`APPROVED`** (`P0:0 | P1:0 | P2:3 | P3:4`); todas as `3` P2 e `2` P3 principais foram corrigidas antes do deploy; `3` P3 não bloqueantes permanecem registradas no relatório canônico; subagente encerrado (`0` ativos).
- **Correção adicional capturada em validação controlada:** `B4_01` revelou `NullReferenceException` real em `CsBotManagerPlugin.cs:1134` dentro de `GetExecuteEntryTraderSlots` durante `OnGrenadeThrown` quando `_currentTrPlan != null && _currentTrPlan.ExecuteCoordination == null`; corrigido com `if (st != null)`, eliminando todas as exceções (`exc=0`).
- **Validações executadas (sem MR12):**
  - xUnit Release direcionado (14 classes, `-- RunConfiguration.MaxCpuCount=1`): **`142/142 PASS`** (`100.00%`, `0` falhas, `0` ignorados, `2s`).
  - Servidor CS2 controlado na mesma DLL final (**`51/51 PASS`**, `100.00%`, `stdout_exceptions = 0`, `RUNNING_DEDICATED = 0`): `BLOCK4_UTILITY_SUITE 8/8`, `WAVE4_FLASH_SUITE 4/4`, `BLOCK1_MOV01_SUITE 5/5`, `BLOCK2_TR02_SUITE 5/5`, `BLOCK3_CT01_SUITE 5/5`, `FUNCTIONAL_GAPS 24/24` (nota honesta: 1ª execução de `FUNCTIONAL_GAPS` teve timeout intermitente em `X7` `23/24`; reexecução limpa na mesma DLL sem edição de código concluiu `24/24 PASS`).

| Item Bloco 4 | `IMPLEMENTED` | `CONTROLLED_VALIDATED` | `ORGANIC_VALIDATED` | `PARTIALLY_VALIDATED` | `RESIDUAL_OPEN` | `HUMAN_HOMOLOGATED` |
|---|---|---|---|---|---|---|
| **`UTL-01` — Flashes coordenadas TR + guarda NRE `ExecuteCoordination`** | Sim | Sim (`B4_01 PASS`, `B4_02 PASS`, `WAVE4_FLASH_SUITE 4/4`, `nonThrowerBlinded=0`, `maxAllyBlind=0.00s`) | **NÃO (`ORGANIC_VALIDATION_PENDING`)** | Sim | Validação orgânica MR12 (`GATE E`) + P3 `behindCover` quando `wallFn == null` | `NENHUM` |
| **`UTL-02` — Utilitárias defensivas CT sob smoke ativa** | Sim | Sim (`B4_05 PASS smokeSec=bombsite_a smokeFilter=True MOL+HE det=True`, `B4_06 PASS nonThrowerBlinded=0 maxAllyBlind=0.24s antiFlash=True`) | **NÃO (`ORGANIC_VALIDATION_PENDING`)** | Sim | Validação orgânica MR12 (`GATE E`) | `NENHUM` |
| **`UTL-03` — Segurança de `StandSpots` (multi-mapa)** | Sim | Sim (`B4_03 PASS err2D=106u/260u segDist=55u`, `B4_04 PASS ProtectedCover`, `B4_07 PASS COMBAT_INTERRUPTION+STANDSPOT_EXPOSED_KNOWN_THREAT`) | **NÃO (`ORGANIC_VALIDATION_PENDING`)** | Sim | Validação orgânica MR12 (`GATE E`) + 2 P3 menores (`dist2D` de exposição de abordagem e promoção contextual omitindo `isInternalContextAllowed`) | `NENHUM` |
| **`QA-01` — Harness `W4F4` (`SelectEligibleTrThrowerForHarness`)** | Sim | Sim (`W4F4 PASS slot=3 skipC4=2`, `B4_08 PASS c4Slot=5 bloqueado, eligSlot=1 HE+MOL det=True`) | `N/A` (harness) | Não | Não (`FIXED_AND_CONTROLLED_VALIDATED`) | `NENHUM` |
| **`TR-04` — Movimento/teleporte do portador da C4 antes do fim do freeze time** | Não (preservado) | Não | Não | — | **Sim (`RESIDUAL_OPEN` — intocado no Bloco 4)** | `NENHUM` |
| **`MOV-01`, `TR-01`, `TR-02`, `TR-03`, `CT-01`, `OBS-01`, `QA-03`, `ARC-01`** | Preservados | `MOV-01 5/5`, `TR-02 5/5`, `CT-01 5/5`, `FG 24/24` | — | — | **Sim (todos preservados intactos)** | `NENHUM` |

- **Chancela humana:** `HUMAN_HOMOLOGATED = NENHUM` (`APPROVED_BY_USER = FALSE`). Parada obrigatória aguardando aprovação humana (Regra `08`).

---

## Atualização — Validação Integrada Final MR12 (Auditoria Forense Blocos 1–5)

- **Veredito canônico:** **`INTEGRATED_VALIDATION_PARTIAL`** (`AGENT_REVIEWED`, `APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`).
- **Relatório canônico (17 seções):** `CsBot_Validacao_Integrada_MR12.md`.
- **Checkpoint estruturado:** `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/execution_checkpoint.json` (`csbot_checkpoint_v1`).
- **Partida executada:** `match_20261229_130123` (`de_mirage`, `MR12`, `10` bots, `64 Hz`, `ai_competitive.cfg` original, sem código modificado, sem deploy novo) — **`CT 13 x 10 TR`**, `23` rounds oficiais (`CTsWin=13`, `TargetBombed=4`, `TargetSaved=3`, `BombDefused=3`), encerramento natural via `MATCH_COMPLETED_FLAG` (`WIN_PANEL_MATCH`), `elapsed=1839.66s`, `second_match_started=false`, `running_dedicated_after_stop=0`.
- **Integridade preservada:** DLL `20d66698a94e6e7bc065580d9ad5b3dd080d96d092af35284cdaf7a6d9c9d187` (`DEPLOY_PARITY=True`), `20/20` artefatos protegidos intactos, `ai_competitive.cfg` intacto, `0` exceções reais em `stdout`/`stderr`, `MLMOVE 29.016/29.016` (`16 Hz`, `0 NaN/Inf`), `OnTick P99 = 8.1052 ms`, `MovementArbitrator P99 = 1.7804 ms`, `dual_owner=0`, `active_leases=0`.
- **Classificações orgânicas consolidadas:**
  - `TR-04`: **`CONFIRMED_DEFECT` (P1)** — `21/23` rounds com `EARLY_MOVEMENT` antes do `ROUND_FREEZE_END` (`66.40u–377.52u`; `835.96u` em `R13`) via `BombObjective:C4Carrier_AdvanceToSite_*` + `MovementAuthorityIsolation.ApplyCorridorSteer` (`pawn.Teleport(null,null,vel)`, `4.213x` em C4, `has_pos=0`). Controle natural `R08`: `tp=0`, `disp=0.00u`.
  - `MOV-01`: **`CONFIRMED_DEFECT` (P1 em `722->724`) / `PARTIALLY_VALIDATED`** — `10/23` `V4_RECOVERY_BUDGET_EXHAUSTED` (`7/10` em `722->724 [1232.1, 138.6, -166.6]`); portais anteriores expostos (`960->962`, `611->693`, `743->783`, `389->504`, `783->789`, `757->981`) com `0` esgotamentos; `510->573` e `1468->1496` = `NOT_EXERCISED`; `1139->1219` = `INSUFFICIENT_EVIDENCE`.
  - `TR-02`: **`PARTIALLY_VALIDATED`** — `PLAN_COMPLETED = 3/23` (vs `0/17`), `TEAM_HOLD_TIMEOUT = 0/23` (vs `6/17`), `ENEMY_VISIBLE_INTERRUPTION = 0/23`, `10/11` `B_EXECUTE` bloqueados por `MOV-01`.
  - `CT-01`: **`ORGANIC_VALIDATED` (com ressalva P2 em `WINDOW_CONTROL`)** — `20/20` planos concluídos (`0` cancel, `0` losses, `0` edge_fail), `3` deferidos ao IGL; `WINDOW_CONTROL` `18/20` chegadas com `facing=0/18`, `held=0/18`; `rotation_events=0` (`NOT_EXERCISED`).
  - `UTL-01`: **`PARTIALLY_VALIDATED`** (`0/3` flashes orgânicas, `allies_blinded=0`, `7/7` `TR:molotov` `PHYSICAL_MISS`).
  - `UTL-02`: **`ORGANIC_VALIDATED`** (smokes `28/28 VERIFIED`, HEs `3/3`, áudio CT) / **`PARTIALLY_VALIDATED`** (`incgrenade` `0/2`).
  - `UTL-03`: **`ORGANIC_VALIDATED`** (`STANDSPOT_EXPOSED_KNOWN_THREAT` `371` filtros + `12` cancelamentos).
  - `OBS-01`: **`PARTIALLY_VALIDATED`** (`6.955` eventos válidos, sem BOM, `INTENT` dedicado ainda `0`).
  - `ARC-02`: **`RESIDUAL_OPEN`** (nomenclatura histórica de classes, métodos e arquivos — backlog pós-homologação).
- **Chancela humana:** `HUMAN_HOMOLOGATED = NENHUM` (`APPROVED_BY_USER = FALSE`). Parada obrigatória aguardando revisão humana (Regra `08`)., Qualidade, Resíduos Arquiteturais e Preparação da Validação Integrada

- **Veredito canônico:** `BLOCK5_READY_FOR_INTEGRATED_VALIDATION` (`AGENT_REVIEWED`, `APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`).
- **Relatório canônico:** `CsBot_Bloco5_Preparacao_Validacao_Integrada.md` (13 seções completas).
- **Checkpoint estruturado:** `reports/melhorias_pro/melhoria_pro_v3/block5_integrated_prep/execution_checkpoint.json` (`csbot_checkpoint_v1`).
- **DLL Release implantada:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5821440` bytes, SHA-256 `20d66698a94e6e7bc065580d9ad5b3dd080d96d092af35284cdaf7a6d9c9d187` (`DEPLOY_PARITY = True`).
- **Proteção Regra 06:** `20/20` artefatos protegidos/anteriores intactos; backup da DLL baseline Bloco 4 (`742a22d0f37fb7b922f31f60a77356c49c44461792c9f67103b0d3ceada8cc7c`, `5775360` bytes) salvo em `reports/melhorias_pro/melhoria_pro_v3/block5_integrated_prep/backup_rule06/CsBotManager.dll.block4_utility.bak`.
- **Invariantes congelados preservados:** `MaxRecoveriesPerPhase = 1`, `MaxRecoveriesGlobal = 2`, `MaxBodyBlockYieldTicks = 38`, `StuckContinuousTicksThreshold = 64`, `FlashSafetyPolicy.MaxSafeAllyBlindDurationSeconds = 0.75f`. Zero correção preventiva em `TR-04`, zero partida MR12 executada.
- **Revisão independente read-only (Regras 07/09):** `Block 5 Observability & Safety Reviewer` — Rodada 1 `BLOCKED` (`P0:0 | P1:2 | P2:6 | P3:8`) -> corrigidos todos os `2 P1`, `6 P2` e `4 P3` rápidos -> Rodada 2 **`APPROVED`** (`P0:0 | P1:0 | P2:0 | P3:4`); subagente encerrado (`0` ativos).
- **Graphify reconstruído (`2026-12-29`):** AST determinístico puro (`graphify v0.9.131`), `24.085` nós, `65.304` arestas, `600` comunidades (`graphify-out/graph.json` `789234a3c97a42246e8977b19cebe2094966dfaa8b95b53f913862be00224ac4`); `8/8` nós-chave verificados; `analyze_graph_impact.py --strict` = **`PASS`** (`5/5` fluxos críticos).
- **Validações executadas (sem MR12):**
  - xUnit Release consolidado (15 classes): **`147/147 PASS`** (`100.00%`, `0` falhas, `3s`).
  - Python `unittest` do runner consolidado: **`5/5 PASS`**.
  - CS2 controlado via `tools/run_consolidated_regression.py` (`--profile full --flakiness-retries 1`): **`51/51 PASS`** (`24/24` classes, `stdout_exceptions_total = 0`, `flaky_suites = []`, `functional_defects = []`, `running_dedicated_after = 0`): `BLOCK4_UTILITY_SUITE 8/8`, `WAVE4_FLASH_SUITE 4/4`, `BLOCK1_MOV01_SUITE 5/5`, `BLOCK2_TR02_SUITE 5/5`, `BLOCK3_CT01_SUITE 5/5`, `FUNCTIONAL_GAPS 24/24`.
  - JSONLs reais: `6/6` `decision_trace_audit_match_*.jsonl` válidos (`593` eventos, `0` inválidos, sem BOM) e `6/6` `freeze_time_c4_audit_match_*.jsonl` válidos (`29.008` eventos, `0` inválidos, sem BOM, **`0` `POSITION_TELEPORT`**).

| Item Bloco 5 | Status Honesto | `IMPLEMENTED` | `CONTROLLED_VALIDATED` | `ORGANIC_VALIDATED` | `RESIDUAL_OPEN` | `HUMAN_HOMOLOGATED` |
|---|---|---|---|---|---|---|
| **`OBS-01` — Graphify + `DecisionTraceAuditLogger`** | `IMPLEMENTED` / `CONTROLLED_VALIDATED` / **`ORGANIC_VALIDATION_PENDING`** | Sim | Sim (`6/6` JSONLs, `593` eventos, `graphify` `PASS`) | Não | Validação MR12 + 2 P3 menores (`debug_logs` hardcoded, `INTENT` sem emissor dedicado) | `NENHUM` |
| **`QA-03` — Matriz 24 classes + runner consolidado** | **`FIXED_AND_CONTROLLED_VALIDATED`** | Sim | Sim (`24/24` classes, `51/51` CS2, `147/147` xUnit, `5/5` Python) | `N/A` (infra QA) | 2 P3 menores no runner (`stdout_exceptions=0` no branch timeout, nome `failed_scenarios_on_attempt_1`) | `NENHUM` |
| **`ARC-01` — `ARQ-02` e `PERF-09`** | **`NO_CHANGE_JUSTIFIED`** | N/A | N/A | N/A | Reabrir somente com evidência causal | `NENHUM` |
| **`TR-04` — Instrumentação observacional C4 freeze-time** | **`RESIDUAL_OPEN, ROOT_CAUSE_UNKNOWN`** | Sim (logger apenas) | Sim (`6/6` JSONLs, `29.008` eventos, `POSITION_TELEPORT=0`) | Não | **Sim (`ROOT_CAUSE_UNKNOWN` — sem correção preventiva)** | `NENHUM` |
| **`MOV-01`, `TR-02`, `CT-01`, `UTL-01..03`** | **`CONTROLLED_VALIDATED, ORGANIC_VALIDATION_PENDING`** | Sim (Blocos 1–4) | Sim (`51/51` consolidado) | Não | Validação orgânica integrada MR12 (`GATE E`) | `NENHUM` |
| **`QA-01`, `QA-02`** | **`FIXED_AND_CONTROLLED_VALIDATED`** | Sim | Sim | `N/A` (harness) | Não | `NENHUM` |

- **Chancela humana:** `HUMAN_HOMOLOGATED = NENHUM` (`APPROVED_BY_USER = FALSE`). Parada obrigatória aguardando aprovação humana (Regra `08`). (Correção Estrutural da Continuidade Tática TR)

- **Veredito canônico:** `TR02_CONTROLLED_PASS` (`AGENT_REVIEWED`, `APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`).
- **Relatório canônico:** `CsBot_Bloco2_TR02_Continuidade_Tatica.md` (15 seções completas).
- **Diagnóstico de origem:** `CsBot_Diagnostico_Integrado_MOV01_TR02.md` (`0f582c5097d37da14663e4df5381a2c98308a2dfb34d0caa88b66de3a5ff9722`).
- **DLL Release implantada:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5636096` bytes, SHA-256 `00a389f378e69ead164ab8d23c529be3f02e1604c70e598fd1f24845e685cf7c` (`DEPLOY_PARITY = True`).
- **Proteção Regra 06:** `20/20` artefatos protegidos/anteriores intactos; backup da DLL baseline Bloco 1 (`52b20018636c703639b7f6185683e0278e6c99a44f76f6580894d1c3be3a19e4`, `5579776` bytes) salvo em `reports/melhorias_pro/melhoria_pro_v3/block2_tr02_continuity/backup_rule06/CsBotManager.dll.block1_mov01.bak`.
- **Invariantes congelados preservados:** `MaxRecoveriesPerPhase = 1`, `MaxRecoveriesGlobal = 2`, `MaxBodyBlockYieldTicks = 38`, `StuckContinuousTicksThreshold = 64`, `ResumeHysteresisTicks = 48`, `MaxLocalPreemptionTicks = 256`, `MaxTeamHoldTicks = 224`.
- **Revisões independentes (Regra 07):** 2 rodadas `research` (`pro`, somente leitura) — R1 `BLOCKED` (`0×P0`, `3×P1`, `5×P2`, `4×P3`) -> R2 **`APPROVED`** (`0×P0`, `0×P1`, `0×P2`, `3×P3` não bloqueantes); subagente encerrado (`0` ativos).
- **Validações executadas (sem MR12):**
  - xUnit Release direcionado: **`256/256 PASS`** (`100.00%`, `0` falhas, `0` ignorados, `1m06s`, inclui `19/19` em `Block2Tr02ContinuityTests` cobrindo `C1–C16`).
  - Servidor CS2 controlado (`40/40`, `100.00%`, `STDOUT_EXCEPTIONS = 0`, `RUNNING_CS2 = 0`): `BLOCK2_TR02_SUITE 5/5`, `BLOCK1_MOV01_SUITE 5/5` (rerun pós-setup transitório `4/5`), `POST_WAVE5_TR_V4_SUITE 6/6`, `FUNCTIONAL_GAPS 24/24`.

| Item Bloco 2 | `IMPLEMENTED` | `CONTROLLED_VALIDATED` | `ORGANIC_VALIDATED` | `PARTIALLY_VALIDATED` | `RESIDUAL_OPEN` | `HUMAN_HOMOLOGATED` |
|---|---|---|---|---|---|---|
| **`T1` — Hold coletivo indevido / suporte contextual** | Sim | Sim (`C5`, `C6`, `B2_T1_T6_SUPPORT_AND_C4_COVER` `movedSup=35.1u`) | **NÃO (`ORGANIC_VALIDATION_PENDING`)** | Sim | Validação orgânica MR12 | `NENHUM` |
| **`T2` — Timeout e histerese (`224t` vs `256t+48t`) + `H-TR-03`** | Sim | Sim (`C2`, `BoundaryTick256`, `B2_CYCLE_PREEMPT_RESUME_COMPLETE`) | **NÃO (`ORGANIC_VALIDATION_PENDING`)** | Sim | Validação orgânica MR12 | `NENHUM` |
| **`T3` — Replanejamento real (`TryHandleV4MacroReplan`) + `TAC-05`** | Sim | Sim (`C12`, `BuildV4MacroReplanInput`, `B2_CYCLE_ADAPT_OR_REPLAN_PROGRESS` `PIVOT_OTHER_SITE rev=2 moved=41.4u`) | **NÃO (`ORGANIC_VALIDATION_PENDING`)** | Sim | Validação orgânica MR12 | `NENHUM` |
| **`T4` — Contexto legítimo de inimigos + `H-TR-01` (áudio)** | Sim | Sim (`C9`, `C10`, `B2_T4_T5_OTHER_SECTOR_AND_SPACED_FIGHTS`) | **NÃO (`ORGANIC_VALIDATION_PENDING`)** | Sim | Validação orgânica MR12 | `NENHUM` |
| **`T5` — Preempções repetidas / oscilação + `H-TR-02` (lock utilitária)** | Sim | Sim (`C3`, `C4`, `C11`, `B2_T4_T5_OTHER_SECTOR_AND_SPACED_FIGHTS` `generalLockUnaffected=True`) | **NÃO (`ORGANIC_VALIDATION_PENDING`)** | Sim | Validação orgânica MR12 | `NENHUM` |
| **`T6` — Proteção física do portador da C4 (`ProtectC4Cover`)** | Sim | Sim (`C7`, `ProtectC4Cover_FailClosedOnNullTrace`, `B2_T1_T6_SUPPORT_AND_C4_COVER` `movedCover=20.9u`) | **NÃO (`ORGANIC_VALIDATION_PENDING`)** | Sim | Validação orgânica MR12 (`P3` vetor direcional da ameaça) | `NENHUM` |
| **`MOV-01`, `TR-01`, `TR-03`, `CT-01`, `UTL-01..03`, `QA-01`, `OBS-01`, `QA-03`, `ARC-01`** | Preservados | `MOV-01` regredido `5/5 + 6/6 + 24/24` | — | — | **Sim (todos preservados intactos)** | `NENHUM` |

- **Chancela humana:** `HUMAN_HOMOLOGATED = NENHUM` (`APPROVED_BY_USER = FALSE`). Parada obrigatória aguardando aprovação humana (Regra `08`).

---

## Atualização — Bloco 3: `CT-01` (Posicionamento, Disciplina Defensiva e Rotações CT)

- **Veredito canônico:** `CT01_CONTROLLED_PASS` (`AGENT_REVIEWED`, `APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`).
- **Relatório canônico:** `CsBot_Bloco3_CT01_Disciplina_Posicionamento.md` (14 seções completas).
- **DLL Release implantada:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5709824` bytes, SHA-256 `12493832eb7e1f2080c9ecf425822b1f9832e6c72b38d30b666379487fafbaba` (`DEPLOY_PARITY = True`).
- **Proteção Regra 06:** `20/20` artefatos protegidos/anteriores intactos; backup da DLL baseline Bloco 2 (`00a389f378e69ead164ab8d23c529be3f02e1604c70e598fd1f24845e685cf7c`, `5636096` bytes) salvo em `reports/melhorias_pro/melhoria_pro_v3/block3_ct01_discipline/backup_rule06/CsBotManager.dll.block2_tr02.bak`.
- **Invariantes congelados preservados:** `MaxRecoveriesPerPhase = 1`, `MaxRecoveriesGlobal = 2`, `MaxBodyBlockYieldTicks = 38`, `StuckContinuousTicksThreshold = 64`. Zero controladores paralelos, zero teleporte posicional (`pawn.Teleport(null, angle, null)` somente para giro angular suave `<= 6.0 deg/tick`), zero conhecimento privilegiado de inimigos.
- **Revisões independentes read-only (Regras 07/09):**
  - Rodada inicial (`CT-01 Code Reviewer`): R1 `BLOCKED` (`2 P1`, `4 P2`, `7 P3`) -> corrigidos -> R2 **`APPROVED`** (`0 P0/P1/P2`).
  - Delta 1 (`CT-01 Delta Reviewer` — angular turn, `MapSiteResolver`, `markCombatActiveNow`): **`APPROVED`** (`P0:0 | P1:0 | P2:1 | P3:3`).
  - Delta 2 (`CT-01 Post-Handoff Delta Reviewer` — `IsCertifiedCtDefensiveHandoff`, `SpotHold_` angular turn, remoção `"apartments"`): **`APPROVED`** (`P0:0 | P1:0 | P2:0 | P3:3`).
  - Delta 3 (`CT-01 TimedHold & Preempt Reviewer` — `TimedHold` look, `float.IsFinite`, `!hasAntiFlashLook`, `suppressStagingRedirect`): **`APPROVED`** (`P0:0 | P1:0 | P2:0 | P3:2`).
  - Delta 4 (`CT-01 HoldStop Brake Reviewer` — `SilenceNativePathingForUtilityBrake` em `TimedHold(`/`SpotHold_`): **`APPROVED`** (`P0:0 | P1:0 | P2:1 | P3:2`).
  - Todos os subagentes encerrados (`0` ativos).
- **Validações executadas (sem MR12):**
  - xUnit Release direcionado (12 classes, `-- RunConfiguration.MaxCpuCount=1`): **`212/212 PASS`** (`100.00%`, `0` falhas, `0` ignorados, `2s`).
  - Servidor CS2 controlado na mesma DLL final (`51/51`, `100.00%`, `STDOUT_EXCEPTIONS = 0`, `RUNNING_CS2 = 0`): `BLOCK3_CT01_SUITE 5/5`, `WAVE4_2_FUNCTIONAL_SUITE 12/12`, `FUNCTIONAL_GAPS 24/24`, `BLOCK1_MOV01_SUITE 5/5`, `BLOCK2_TR02_SUITE 5/5`.

| Item Bloco 3 | `IMPLEMENTED` | `CONTROLLED_VALIDATED` | `ORGANIC_VALIDATED` | `PARTIALLY_VALIDATED` | `RESIDUAL_OPEN` | `HUMAN_HOMOLOGATED` |
|---|---|---|---|---|---|---|
| **`CT-01` — Chegada, orientação watch-yaw e hold pós-handoff (`C1/C2/C12/C13`)** | Sim | Sim (`B3_C1_C2_C12_C13 PASS`, `arr=5/5`, `faceOk=5/5`, `focusHold=1.75s`, `anchorHold=9.25s`, `anchorYawErr=0.9°`, `leasesAfter=0`, `dual=0`) | **NÃO (`ORGANIC_VALIDATION_PENDING`)** | Sim | Drift residual pós-chegada (`B_ANCHOR` `65.3→128.7u`, `WINDOW_CONTROL` `70.2→98.5u`) e validação orgânica MR12 | `NENHUM` |
| **`CT-01` — Contato isolado, fake atrasado e pressão simultânea A/B (`C3/C5/C9`)** | Sim | Sim (`B3_C3_C5_C9 PASS`, `isoOk=True`, `fakeDelayedBlocked=True`, `simBlocked=True`, `leases=5/5`) | **NÃO (`ORGANIC_VALIDATION_PENDING`)** | Sim | Validação orgânica MR12 | `NENHUM` |
| **`CT-01` — Rotação autorizada por rush confirmado (`C4/C8`)** | Sim | Sim (`B3_C4_C8 PASS`, `autoRot=True`, `losses=0->0`, `anchorKept=True`, `delta=192.1u`) | **NÃO (`ORGANIC_VALIDATION_PENDING`)** | Sim | Validação orgânica MR12 | `NENHUM` |
| **`CT-01` — Preempção de combate sem `MoveTo` imediato e retorno (`C7/C11`)** | Sim | Sim (`B3_C7_C11 PASS`, `preempt=True`, `noImmMove=True`, `leasesKept=4`, `losses=0`, `closed=266.4u`) | **NÃO (`ORGANIC_VALIDATION_PENDING`)** | Sim | Validação orgânica MR12 | `NENHUM` |
| **`CT-01` — Morte de aliado e retake pós-plant (`C6/C10`)** | Sim | Sim (`B3_C6_C10 PASS`, `deathOk=True`, `leasesAfterPlant=0`, `retakeCloser=4/4`) | **NÃO (`ORGANIC_VALIDATION_PENDING`)** | Sim | Validação orgânica MR12 | `NENHUM` |
| **`TR-04` — Movimento/teleporte do portador da C4 antes do fim do freeze time** | Não (registro preservado) | Não | Não | — | **Sim (`RESIDUAL_OPEN` — investigar na partida integrada final)** | `NENHUM` |
| **`MOV-01`, `TR-01`, `TR-02`, `TR-03`, `UTL-01..03`, `QA-01`, `QA-03`, `OBS-01`, `ARC-01`** | Preservados | `MOV-01` `5/5`, `TR-02` `5/5`, `W4.2` `12/12`, `FG` `24/24` | — | — | **Sim (todos preservados intactos)** | `NENHUM` |

- **Chancela humana:** `HUMAN_HOMOLOGATED = NENHUM` (`APPROVED_BY_USER = FALSE`). Parada obrigatória aguardando aprovação humana (Regra `08`).

---

## Atualização — Bloco 4: Utilitárias, Flashes e Segurança Tática (`UTL-01..03`, `QA-01`)

- **Veredito canônico:** `UTL_CONTROLLED_PASS` (`AGENT_REVIEWED`, `APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`).
- **Relatório canônico:** `CsBot_Bloco4_Utilitarias_Flashes.md`.
- **DLL Release implantada:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5775360` bytes, SHA-256 `742a22d0f37fb7b922f31f60a77356c49c44461792c9f67103b0d3ceada8cc7c` (`DEPLOY_PARITY = True`).
- **Proteção Regra 06:** `20/20` artefatos protegidos/anteriores intactos; backup da DLL baseline Bloco 3 (`12493832eb7e1f2080c9ecf425822b1f9832e6c72b38d30b666379487fafbaba`, `5709824` bytes) salvo em `reports/melhorias_pro/melhoria_pro_v3/block4_utility_safety/backup_rule06/CsBotManager.dll.block3_ct01.bak`.
- **Invariantes congelados preservados:** `MaxRecoveriesPerPhase = 1`, `MaxRecoveriesGlobal = 2`, `MaxBodyBlockYieldTicks = 38`, `StuckContinuousTicksThreshold = 64`, `FlashSafetyPolicy.MaxSafeAllyBlindDurationSeconds = 0.75f`, `OBJECTIVE_LOCK`, zero conhecimento privilegiado de inimigos, `de_mirage_lineups.json` intacto (`36304c43fcb11d972b6492d552235f219698c3dab7b88f1427379cd16bc9cd52`).
- **Revisão independente read-only (Regras 07/09):** `Block 4 Utility & Safety Reviewer` -> **`APPROVED`** (`P0:0 | P1:0 | P2:3 | P3:4`); todas as `3` P2 e `2` P3 principais foram corrigidas antes do deploy; `3` P3 não bloqueantes permanecem registradas no relatório canônico; subagente encerrado (`0` ativos).
- **Correção adicional capturada em validação controlada:** `B4_01` revelou `NullReferenceException` real em `CsBotManagerPlugin.cs:1134` dentro de `GetExecuteEntryTraderSlots` durante `OnGrenadeThrown` quando `_currentTrPlan != null && _currentTrPlan.ExecuteCoordination == null`; corrigido com `if (st != null)`, eliminando todas as exceções (`exc=0`).
- **Validações executadas (sem MR12):**
  - xUnit Release direcionado (14 classes, `-- RunConfiguration.MaxCpuCount=1`): **`142/142 PASS`** (`100.00%`, `0` falhas, `0` ignorados, `2s`).
  - Servidor CS2 controlado na mesma DLL final (**`51/51 PASS`**, `100.00%`, `stdout_exceptions = 0`, `RUNNING_DEDICATED = 0`): `BLOCK4_UTILITY_SUITE 8/8`, `WAVE4_FLASH_SUITE 4/4`, `BLOCK1_MOV01_SUITE 5/5`, `BLOCK2_TR02_SUITE 5/5`, `BLOCK3_CT01_SUITE 5/5`, `FUNCTIONAL_GAPS 24/24` (nota honesta: 1ª execução de `FUNCTIONAL_GAPS` teve timeout intermitente em `X7` `23/24`; reexecução limpa na mesma DLL sem edição de código concluiu `24/24 PASS`).

| Item Bloco 4 | `IMPLEMENTED` | `CONTROLLED_VALIDATED` | `ORGANIC_VALIDATED` | `PARTIALLY_VALIDATED` | `RESIDUAL_OPEN` | `HUMAN_HOMOLOGATED` |
|---|---|---|---|---|---|---|
| **`UTL-01` — Flashes coordenadas TR + guarda NRE `ExecuteCoordination`** | Sim | Sim (`B4_01 PASS`, `B4_02 PASS`, `WAVE4_FLASH_SUITE 4/4`, `nonThrowerBlinded=0`, `maxAllyBlind=0.00s`) | **NÃO (`ORGANIC_VALIDATION_PENDING`)** | Sim | Validação orgânica MR12 (`GATE E`) + P3 `behindCover` quando `wallFn == null` | `NENHUM` |
| **`UTL-02` — Utilitárias defensivas CT sob smoke ativa** | Sim | Sim (`B4_05 PASS smokeSec=bombsite_a smokeFilter=True MOL+HE det=True`, `B4_06 PASS nonThrowerBlinded=0 maxAllyBlind=0.24s antiFlash=True`) | **NÃO (`ORGANIC_VALIDATION_PENDING`)** | Sim | Validação orgânica MR12 (`GATE E`) | `NENHUM` |
| **`UTL-03` — Segurança de `StandSpots` (multi-mapa)** | Sim | Sim (`B4_03 PASS err2D=106u/260u segDist=55u`, `B4_04 PASS ProtectedCover`, `B4_07 PASS COMBAT_INTERRUPTION+STANDSPOT_EXPOSED_KNOWN_THREAT`) | **NÃO (`ORGANIC_VALIDATION_PENDING`)** | Sim | Validação orgânica MR12 (`GATE E`) + 2 P3 menores (`dist2D` de exposição de abordagem e promoção contextual omitindo `isInternalContextAllowed`) | `NENHUM` |
| **`QA-01` — Harness `W4F4` (`SelectEligibleTrThrowerForHarness`)** | Sim | Sim (`W4F4 PASS slot=3 skipC4=2`, `B4_08 PASS c4Slot=5 bloqueado, eligSlot=1 HE+MOL det=True`) | `N/A` (harness) | Não | Não (`FIXED_AND_CONTROLLED_VALIDATED`) | `NENHUM` |
| **`TR-04` — Movimento/teleporte do portador da C4 antes do fim do freeze time** | Não (preservado) | Não | Não | — | **Sim (`RESIDUAL_OPEN` — intocado no Bloco 4)** | `NENHUM` |
- **Chancela humana:** `HUMAN_HOMOLOGATED = NENHUM` (`APPROVED_BY_USER = FALSE`). Parada obrigatória aguardando aprovação humana (Regra `08`).

---

## Atualização — Fechamento dos Defeitos P1 (`TR-04` + `MOV-01`)

- **Veredito canônico:** **`P1_CONTROLLED_PASS`** (`AGENT_REVIEWED`, `APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`).
- **Relatório canônico:** `CsBot_Fechamento_P1_TR04_MOV01.md`.
- **Checkpoint estruturado:** `reports/melhorias_pro/melhoria_pro_v3/p1_tr04_mov01_closure/execution_checkpoint.json` (`csbot_checkpoint_v1`).
- **DLL Release implantada:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5859328` bytes, SHA-256 `ebafd86978f6458bf4d4f2f3cd49b6834612c2ed754f6b60baa3c97d5dc753d3` (`DEPLOY_PARITY = True`).
- **Proteção Regra 06:** `20/20` artefatos protegidos intactos; backup da DLL baseline Bloco 5 (`20d66698a94e6e7bc065580d9ad5b3dd080d96d092af35284cdaf7a6d9c9d187`, `5821440` bytes) salvo em `reports/melhorias_pro/melhoria_pro_v3/p1_tr04_mov01_closure/backup_rule06/CsBotManager.dll.block5_baseline.bak`.
- **Invariantes congelados preservados:** `MaxRecoveriesPerPhase = 1`, `MaxRecoveriesGlobal = 2`, `MaxBodyBlockYieldTicks = 38`, `StuckContinuousTicksThreshold = 64`, `FlashSafetyPolicy.MaxSafeAllyBlindDurationSeconds = 0.75f`, `0` teleportes posicionais adicionados, `0` hardcodes de Mirage adicionados.
- **Revisões independentes read-only (Regras 07/09):** `3/3` **`APPROVED`** (`P1 TR-04 & MOV-01 Code Reviewer` R2 `APPROVED`, `P1 Delta Code Reviewer` R2 `APPROVED`, `Final Anchor Delta Reviewer` `APPROVED`); `0` subagentes ativos.
- **Validações controladas sobre a DLL `ebafd869...` (sem MR12):**
  - xUnit Release: **`158/158 PASS`** (`147/147` em `consolidated_regression_report.json` + `11/11` em `P1Tr04AndMov01ClosureTests`).
  - `P1_TR04_MOV01_SUITE` (`p1_tr04_mov01_suite_verify_report.json`, `a9`): **`6/6 PASS`** (`exc=0`, `54.8s`; `freezeDisp=(0.00u,0.00u,0.00u)`, `suppressed=120/447`, `723->722->724=100.6u`, `722->724=62.7u`, `748->746->747->709=60.2u`, `205->230=51.5u`).
  - Blocos 1–4 + Flash (`consolidated_regression_report.json`): **`27/27 PASS`** (`exc=0`): `BLOCK4_UTILITY_SUITE 8/8`, `WAVE4_FLASH_SUITE 4/4`, `BLOCK1_MOV01_SUITE 5/5`, `BLOCK2_TR02_SUITE 5/5`, `BLOCK3_CT01_SUITE 5/5`.
  - `FUNCTIONAL_GAPS` (`functional_gaps_verify_report.json`, `a3`): **`24/24 PASS`** (`exc=0`, `52.9s`). **Divulgação honesta de flake:** `consolidated_regression_report.json` registrou `a1=23/24` (`X7` `CtAdvanceCancelTimeout`) e `a2=23/24` (`D6` `enemyVisible=False`), classificados como `FLAKY_NATIVE_PERCEPTION_OBSERVED`; arquivo preservado intacto.
  - Telemetria JSONL (`10/10` arquivos `freeze_time_c4_audit_match_20261229_17*.jsonl`, `30.394` eventos, `0` inválidos, `0` BOM): **`0/29.744`** `PAWN_TELEPORT_CALL` com `is_freeze_time=true` e **`0/29.744`** com `teleport_has_pos=true`. `10/10` `decision_trace_audit_match_20261229_17*.jsonl` (`771` eventos, `0` inválidos, `0` BOM).

| Item P1 | Status Atual | `IMPLEMENTED` | `CONTROLLED_VALIDATED` | `ORGANIC_VALIDATED` | `RUNTIME_PROVEN` | `RESIDUAL_OPEN` | `HUMAN_HOMOLOGATED` |
|---|---|---|---|---|---|---|---|
| **`TR-04` — Guarda de freeze-time (produtor + consumidor)** | **`FIXED_AND_CONTROLLED_VALIDATED` / `ORGANIC_VALIDATION_PENDING`** | Sim | Sim (`2/2` cenários freeze `0.00u`, `0/29.744` tp em freeze) | **Não** | **Não** | Validação orgânica em MR12 completa | `NENHUM` |
| **`MOV-01` — Steering proativo, memória de obstáculo e âncora canônica de portal** | **`FIXED_AND_CONTROLLED_VALIDATED` / `ORGANIC_VALIDATION_PENDING`** | Sim | Sim (`4/4` cenários físicos `P1_MOV01` + `BLOCK1 5/5`) | **Não** | **Não** | Validação orgânica MR12 (`722->724`, `747->709`, `723->722`, `205->230`) + `510->573`, `1468->1496`, `1139->1219` | `NENHUM` |
| **`TR-02`, `UTL-01`, `CT-01`, `UTL-02`, `OBS-01`, `ARC-02` + 19 Pontos Mestres** | Preservados | Sim (Blocos 1–5) | Regredidos (`27/27` + `24/24` verify) | Conforme MR12 anterior | Conforme MR12 anterior | **Sim (todos preservados intactos)** | `NENHUM` |

- **Chancela humana:** `HUMAN_HOMOLOGATED = NENHUM` (`APPROVED_BY_USER = FALSE`). Parada obrigatória aguardando aprovação humana (Regra `08`).

---

## Fechamento Técnico Final Pré-Homologação (`2026-12-29`, sem MR12)

- **Relatório canônico:** `CsBot_Fechamento_Residual_PreHomologacao.md` — veredito **`PREHOMOLOGATION_PARTIAL`** (`AGENT_REVIEWED`, `APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`).
- **Checkpoint estruturado:** `reports/melhorias_pro/melhoria_pro_v3/prehomologation_final_closure/execution_checkpoint.json` (`csbot_checkpoint_v1`).
- **Configuração MR12 preparada (NÃO executada):** `reports/melhorias_pro/melhoria_pro_v3/prehomologation_final_closure/mr12_final_launch_config.json` (`auto_start: false`).
- **DLL Release única final:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5922304` bytes, SHA-256 `60466d45d86b3c9ebe6e88a5211afe62f71a6aa9b27ce95a9d60306d26a07984` (`DEPLOY_PARITY = True`, backup P1 `ebafd869...` em `backup_rule06/CsBotManager.dll.p1_baseline.bak`, `20/20` artefatos protegidos intactos).
- **Validações na DLL `60466d45...`:**
  - Build Release `0` erros; xUnit **`164/164 PASS`** (`17` classes, `ARC-02` aplicado); Python `test_perf10_latency_correlator.py` **`8/8 PASS`**.
  - Matriz CS2 controlada (`10` rodadas, `exc=0`): **`108/111`** (`PREHOMOLOGATION_RESIDUAL_SUITE 6/6`, `BLOCK4 7/8` [com `B4_08 PASS` e `B4_07 FAIL` `enemyVis=False`], `P1_TR04_MOV01 6/6`, `WAVE4_FLASH 4/4`, `BLOCK1 5/5`, `BLOCK2 5/5`, `BLOCK3 5/5`, `FUNCTIONAL_GAPS 24/24, 23/24, 23/24` [`D6 3/3 PASS`, `X7 1/3 PASS` com `stage=Completed`]).
  - Telemetria JSONL (`10` arquivos cada): `OBS-01` **`8.784/8.784`** `INTENT` com `correlation_id` (`bad=0`, `bom=False`); `TR-04` **`0/30.338`** `PAWN_TELEPORT_CALL` em freeze (`bad=0`, `bom=False`); `PERF-10` **`31/31`** janelas válidas (`pre_count>=320` em `21/31`, `detects_client_hud_color=false`).
  - Revisões independentes read-only: **`2/2 APPROVED`** (`PreHomologation Code Reviewer` R2 + `UTL-01 Ballistic Delta Reviewer`); `0` subagentes ativos; `0` processos `cs2.exe -dedicated`.

| Item | Status Atual | `RESIDUAL_OPEN` | `HUMAN_HOMOLOGATED` |
|---|---|---|---|
| **`TR-04`**, **`MOV-01`**, **`UTL-01`**, **`UTL-02`**, **`CT-01`**, **`OBS-01`** | `FIXED_AND_CONTROLLED_VALIDATED` / `ORGANIC_VALIDATION_PENDING` | Validação orgânica na MR12 final | `NENHUM` |
| **`PERF-10`** | `INSTRUMENTED_AWAITING_CLIENT_CAPTURE` | Captura orgânica lado cliente + `csbot_latmark` | `NENHUM` |
| **`ARC-02`** | `IMPLEMENTED_AND_VERIFIED` | Nenhum no escopo de testes/governança | `NENHUM` |
| **`QA (X7 / B4_07 / D6)`** | `OPEN_PARTIAL` (`X7 1/3`, `B4_07 0/1`, `D6 3/3`) | Investigar `stage=Completed` em `X7` e janela `enemyVis` em `B4_07` | `NENHUM` |
| **`TR-02` + 19 Pontos Mestres** | Preservados | **Sim (todos preservados intactos)** | `NENHUM` |

- **Parada obrigatória (Regra `08`):** aguardando aprovação humana para corrigir `X7`/`B4_07` ou disparar a MR12 final orgânica.

---

## Fechamento QA Pré-MR12 — `X7` e `B4_07` (`2026-12-29`, sem MR12)

- **Relatório canônico:** `CsBot_Fechamento_QA_PreMR12.md` — veredito **`QA_PREMR12_PARTIAL`** (`AGENT_REVIEWED`, `APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`).
- **Checkpoint estruturado:** `reports/melhorias_pro/melhoria_pro_v3/qa_pre_mr12_closure/execution_checkpoint.json` (`csbot_checkpoint_v1`).
- **DLL Release final:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5928448` bytes, SHA-256 `fdb97ce45310989e9648ad1f87831c306bc0cd050a262e32e7ebe17dde370e61` (`DEPLOY_PARITY = True`, backup baseline `60466d45...` salvo em `backup_rule06/CsBotManager.dll.pre_qa_baseline.bak`, `20/20` artefatos protegidos intactos).
- **Causa-raiz e correção:**
  - `X7` (gap real de produção): `UtilityLineupTaskCoordinator.IsSlotAlive` e `DeterministicUtilityThrowCoordinator.IsBotValidAndAlive` só consultavam `pawn.Bot?.IsEnemyVisible`, ignorando confirmação visual legítima via `SpottedByMask`. Adicionado `PerceptionAndIntelService.HasConfirmedVisualEnemyThreatPure(...)` (puro, zero-alocação, zero info privilegiada).
  - `B4_07`: adicionada higiene de setup (`ClearNavigation` + `IsStopping = true` sem travar `actor` nem forçar `IsEnemyVisible`) e diagnósticos completos (`native`, `perc`, `dist`, `occ`, `eAlive`, `aYaw`).
- **Validações (`28` execuções CS2, `0` exceções, `1409.1s`):**
  - Build Release `0` erros; xUnit **`164/164 PASS`** (`17` classes); Python **`8/8 PASS`**.
  - **`X7`**: **`10/10 PASS`** isolado (`9` `PlayerHurtDuringThrow`, `1` `CancelledByEnemyVisible`; `3` com `activeWep=` vazio no tick da troca) + **`1/1 PASS`** em `FUNCTIONAL_GAPS` (`24/24`).
  - **`B4_07`**: **`10/10 PASS`** isolado (`7` `native+perc`, `1` `native=False/perc=True`, `2` `enemyVis=False` bloqueados por `FLASH_THROWER_EXPOSED_OPEN_LOS`) + **`1/1 PASS`** em `BLOCK4_UTILITY_SUITE`.
  - **Regressões (`61/63`):** `FUNCTIONAL_GAPS 24/24`, `P1_TR04_MOV01 6/6`, `PREHOMOLOGATION_RESIDUAL_SUITE 6/6`, `WAVE4_FLASH 4/4`, `BLOCK1 5/5`, `BLOCK2 5/5`, `BLOCK3 5/5`, **`BLOCK4 6/8`** (`B4_05`: `MOL_REJ:EnemyVisibleBeforeThrow | HE_REJ:HE_EARLY_WALL_BOUNCE_RISK`; `B4_08`: `HE_REJ:HE_ALLY_SPLASH_RISK`).
  - `10/10` não comprova ausência absoluta de flakiness (`n=10`).

| Item | Status Atual | `RESIDUAL_OPEN` | `HUMAN_HOMOLOGATED` |
|---|---|---|---|
| **`X7`** | `CONTROLLED_VALIDATED_10_OF_10` *(com ressalva amostral e `activeWep=` em `3/10`)* | Verificar assert de `activeWep` pós-troca; validação orgânica MR12 | `NENHUM` |
| **`B4_07`** | `CONTROLLED_VALIDATED_10_OF_10` *(com ressalva de giro do bot em `2/10`)* | Estabilizar yaw inicial do harness sem forçar `IsEnemyVisible` | `NENHUM` |
| **`BLOCK4` (`B4_05`, `B4_08`)** | `OPEN_HARNESS_SAFETY_REJECTION` (`6/8`) | Higiene de bots secundários no harness sem relaxar segurança | `NENHUM` |
| **`TR-04`, `MOV-01`, `UTL-01`, `UTL-02`, `CT-01`, `OBS-01`, `PERF-10`, `ARC-02`, `TR-02` + 19 Pontos Mestres** | Preservados | **Sim (todos preservados intactos)** | `NENHUM` |

- **Parada obrigatória (Regra `08`):** aguardando autorização humana para MR12 orgânica final ou higiene de `B4_05`/`B4_08`.

---

## Estabilização Final do Harness Pré-MR12 (`2026-12-29`, sem MR12)

- **Relatório canônico:** `CsBot_Estabilizacao_Final_Harness.md` — veredito **`HARNESS_PARTIAL`** (`AGENT_REVIEWED`, `APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`).
- **Checkpoint estruturado:** `reports/melhorias_pro/melhoria_pro_v3/harness_final_stabilization/execution_checkpoint.json` (`csbot_checkpoint_v1`).
- **DLL Release final:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5931008` bytes, SHA-256 `eb0b6cd644290b7260a47d22a6b09608440a31c49171e693cd2c69e3ed01ade9` (`DEPLOY_PARITY = True`, backup `fdb97ce4...` em `backup_rule06/CsBotManager.dll.pre_harness_baseline.bak`, `20/20` artefatos protegidos intactos).
- **Alterações (somente harness, zero relaxamento de segurança):** `_parkedScenarioSlots` com `RoundLifecycle HoldStop` em `BLOCK4_UTILITY_SUITE` (`enemy`/`c4Bot`/secundários estacionados; atores livres) + janela estrita de assentamento em `X7` (`ProDuelAndPreAimController.IsFirearmWeapon`, `<=0.50s` dentro dos `7.0s` originais).
- **Resultados (`48` execuções CS2, `0` exceções, `2421.8s`, xUnit `164/164`, Python `8/8`):**
  - **`B4_05` isolado:** **`10/10 PASS`** (porém `FAIL` encadeado em `BLOCK4`).
  - **`B4_07` isolado:** **`10/10 PASS`** (`7` `native+perc`; `3` `enemyVis=False` na borda `Z=-119` bloqueados por `FLASH_THROWER_EXPOSED_OPEN_LOS`).
  - **`B4_08` isolado:** **`3/10 PASS`** (`3` `HE_ALLY_SPLASH_RISK`, `4` `MOL_REJ:CONTEXTUAL_THROW_WALL_OBSTRUCTION`).
  - **`X7` isolado:** **`6/10 PASS`** (`3` falhas reais com `activeWep=""` por `500 ms` após `PlayerHurtDuringThrow`; `1` `CtAdvanceCancelTimeout`; `1` `CancelledByEnemyVisible`, `1` `EnemyVisibleBeforeThrow`).
  - **Regressões (`60/63`):** `FUNCTIONAL_GAPS 24/24`, `P1_TR04_MOV01 6/6`, `PREHOMOLOGATION_RESIDUAL_SUITE 6/6`, `BLOCK2 5/5`, `BLOCK3 5/5`, `WAVE4_FLASH 4/4`, **`BLOCK4 6/8`** (`B4_05`, `B4_08`), **`BLOCK1 4/5`** (`B1_M1_M2_PORTAL_723_722`: `NO_CERTIFIED_PATH`).

| Item | Status Atual | `RESIDUAL_OPEN` | `HUMAN_HOMOLOGATED` |
|---|---|---|---|
| **`B4_05`** | `ISOLATED_10_OF_10_PASS / CHAINED_FAIL` | Isolamento entre `B4_04`→`B4_05` encadeado | `NENHUM` |
| **`B4_07`** | `ISOLATED_10_OF_10_PASS` (`3/10` borda `Z=-119`) | Monitorar drift de `actor` sem forçar `IsEnemyVisible` | `NENHUM` |
| **`B4_08`** | `OPEN_FAIL_3_OF_10` | `HE_ALLY_SPLASH_RISK` (`3`) e `WALL_OBSTRUCTION` (`4`) | `NENHUM` |
| **`X7`** | `OPEN_PARTIAL_6_OF_10` | Investigar `activeWep=""` por `500 ms` após `PlayerHurtDuringThrow` | `NENHUM` |
| **`BLOCK1` (`B1_M1_M2`)** | `OPEN_INTERMITTENT_4_OF_5` | `NO_CERTIFIED_PATH` em `botB` | `NENHUM` |
| **`TR-04`, `MOV-01`, `UTL-01/02`, `CT-01`, `OBS-01`, `PERF-10`, `ARC-02`, `TR-02` + 19 Pontos Mestres** | Preservados | **Sim (todas as pendências orgânicas preservadas)** | `NENHUM` |

- **Parada obrigatória (Regra `08`):** aguardando autorização explícita do usuário para investigar `X7`/`B4_08`/`B1_M1_M2` ou executar a MR12 orgânica final.

---

## Diagnóstico Causal Final — `X7` + `B4_05`/`B4_08` + `MOV-01` (`2026-12-29`, sem MR12)

- **Relatório canônico:** `CsBot_Diagnostico_Causal_Final.md` — veredito **`FINAL_CAUSAL_PARTIAL`** (`AGENT_REVIEWED`, `APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`).
- **Checkpoint estruturado:** `reports/melhorias_pro/melhoria_pro_v3/final_causal_closure/execution_checkpoint.json` (`csbot_checkpoint_v1`).
- **DLL Release final:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5932032` bytes, SHA-256 `0f7ef41c62e9253d77d5740b836ab5d871dca2895d7289d1c921c96855c189e2` (`DEPLOY_PARITY = True`, backup `eb0b6cd6...` em `backup_rule06/CsBotManager.dll.pre_causal_baseline.bak`, `20/20` artefatos protegidos intactos).
- **Correções:**
  - **Produção (`X7`):** removido `activeWeapon?.Remove()` em `CheckGrenadeEquipWatchdog`/`CheckGrenadeHurtWatchdog`, recuperação de `ActiveWeapon == null` autorizada via `WeaponAuthorityGate.TryAuthorizeWrite`, eliminação de dupla troca (`cancelledTask`/`cancelledThrow`), fallback `slot1`/`slot2` apenas com alça nula, e `RestoreBestFirearm` condicional em `CancelTaskInternal` / `RestoringAndContinuing`. Revisão independente R2: **`APPROVED`** (`0 P0/P1/P2`).
  - **Harness (`B4_05`, `B4_08`, `MOV-01`):** `minWait=0.50f` + `PrepareB4_05Phase1HeThrower` (inclusive em `!okMol`), `elig` em `B4_08` movido para `(-539.0, -1930.0, -180.0)` (`486.4u` de `escada_a`), e `botB` aterrado em `(1216.0, -211.0, -164.0)` em `Block1Mov01`.
- **Resultados (`38` execuções CS2, `0` exceções, `1994.8s`, xUnit `165/165`, Python `8/8`):**
  - **Regressões (`8` suítes):** **`63/63 PASS` (`100.00%`)** (`BLOCK4 8/8`, `BLOCK1 5/5`, `P1_TR04_MOV01 6/6`, `FUNCTIONAL_GAPS 24/24`, `PREHOMOLOGATION_RESIDUAL_SUITE 6/6`, `BLOCK2 5/5`, `BLOCK3 5/5`, `WAVE4_FLASH 4/4`).
  - **`B4_05` isolado:** **`10/10 PASS`**.
  - **`X7` isolado:** **`9/10 PASS`** (evolução `6/10 → 9/10`; `1` falha residual: `x7_rep_03` com `activeWep=""` por `500 ms`).
  - **`B4_08` isolado:** **`6/10 PASS`** (evolução `3/10 → 6/10`; `3` `MOL(threw=False,det=False)`, `1` `HE_ALLY_SPLASH_RISK`).

| Item | Status Atual | `RESIDUAL_OPEN` | `HUMAN_HOMOLOGATED` |
|---|---|---|---|
| **`B4_05`** | `RESOLVED_CONTROLLED_10_OF_10_AND_CHAINED` | Validação orgânica MR12 | `NENHUM` |
| **`MOV-01` (`B1_M1_M2`)** | `RESOLVED_CONTROLLED_BLOCK1_5_OF_5` | Validação orgânica MR12 (`723->722`, `722->724`, etc.) | `NENHUM` |
| **`X7`** | `IMPROVED_9_OF_10` (`FUNCTIONAL_GAPS 24/24`) | Residual `x7_rep_03` (`activeWep=""` `500 ms`) | `NENHUM` |
| **`B4_08`** | `IMPROVED_6_OF_10` (`BLOCK4 8/8`) | `3` `MOL(threw=False,det=False)` e `1` `HE_ALLY_SPLASH_RISK` | `NENHUM` |
| **`TR-04`, `UTL-01/02`, `CT-01`, `OBS-01`, `PERF-10`, `ARC-02`, `TR-02` + 19 Pontos Mestres** | Preservados | **Sim (todas as pendências orgânicas + notas `P3` da revisão preservadas)** | `NENHUM` |

- **Parada obrigatória (Regra `08`):** aguardando autorização explícita do usuário para MR12 orgânica final sobre a DLL `0f7ef41c...` ou investigação adicional de `x7_rep_03`/`B4_08`.
---

## Validação Orgânica Final MR12 (`match_20261230_001509`, `2026-12-29`)

- **Relatório canônico:** `CsBot_MR12_Organica_Final.md` — veredito **`FINAL_ORGANIC_MR12_PARTIAL`** (`REAL` | `AGENT_REVIEWED` | `APPROVED_BY_USER = FALSE` | `HUMAN_HOMOLOGATED = NENHUM`).
- **Checkpoint estruturado:** `reports/melhorias_pro/melhoria_pro_v3/final_organic_mr12/execution_checkpoint.json` (`csbot_checkpoint_v1`).
- **Matriz de evidências:** `reports/melhorias_pro/melhoria_pro_v3/final_organic_mr12/phase_evidence_matrix.json`.
- **Partida executada:** `de_mirage`, `MR12`, `10` bots, `64 Hz`, `ai_competitive.cfg`, **CT `13 × 10` TR**, `23` rounds oficiais, `WIN_PANEL_MATCH`, `1994.74 s`, `second_match_started = false`, `running_dedicated_after_stop = 0`, `0` exceções, `20/20` artefatos protegidos intactos, **zero alterações de código/configuração**.
- **DLL baseline:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` (`0f7ef41c62e9253d77d5740b836ab5d871dca2895d7289d1c921c96855c189e2`, `DEPLOY_PARITY = True`).

| Item | Status Pós-MR12 | `RESIDUAL_OPEN` | `HUMAN_HOMOLOGATED` |
|---|---|---|---|
| **`TR-04`** | `PASS_ORGANIC_OBSERVED` (`23/23` `NORMAL_FREEZE_RELEASE`, `0/7947` TP em freeze, `0/241` `disp>0.5u`) | Revisão humana | `NENHUM` |
| **`OBS-01`** | `PASS_ORGANIC_OBSERVED` (`162158/162158` com `intent_source`) | Revisão humana | `NENHUM` |
| **`CT-01`** | `PASS_ORGANIC_OBSERVED` (`19/19` planos CT, `13` 5/5 + `6` degradados, `141/141` tracks c/ mov.) | Revisão humana | `NENHUM` |
| **`MLMOVE` / Percepção / `AUTH-03`** | `PASS_ORGANIC_OBSERVED` (`30077` inf., `0` NaN/Inf; `0/2622339` mismatch; `6418/6418` auth) | Revisão humana | `NENHUM` |
| **`B4_08`** | `PASS_ORGANIC_PARTIAL` (`R3` e `R23` pares HE+Mol; bloqueios de segurança ativos) | `R23` molotov `err2D=509u`; `10×` controlado residual | `NENHUM` |
| **`X7`** | `PARTIAL_ORGANIC` (`44/44` lançadas restauradas, `46/46` `InconsistencyReason=NONE`) | `39` cancelamentos pré-throw sem snapshot `ActiveWeapon` em `tasks[]`; `x7_rep_03` preservado | `NENHUM` |
| **`UTL-01/02`** | `PARTIAL_ORGANIC` (`44/46` lançadas: `33` smoke, `5` HE, `6` mol/inc; `0/3` flash aprovadas) | `0` flashes orgânicas; `1` smoke `R21` não atribuída | `NENHUM` |
| **`MOV-01`** | `FAIL_ORGANIC_RESIDUAL` | **`8x` `OFF_ROUTE_UNRECOVERABLE` (`1139->1219`, `area=1204`) + `5x` `V4_RECOVERY_BUDGET_EXHAUSTED` (`723->722`/`722->724`/`574->541`/`718->719`)** | `NENHUM` |
| **`TR-02`** | `FAIL_ORGANIC_RESIDUAL` | **`0/23` planos TR V4 concluídos** (`23/23` cancelados, `9/23` handoffs aprovados) | `NENHUM` |
| **`PERF-10`** | `INSTRUMENTED_AWAITING_CLIENT_CAPTURE` | `32` janelas (`R1..R4` somente), `0` cliente, `56786/125621` (`45.20%`) ticks > `15.625 ms` | `NENHUM` |
| **`ARC-02` + Notas `P3` + 19 Pontos Mestres** | Preservados | **Sim (todos os resíduos históricos preservados)** | `NENHUM` |

- **Parada obrigatória (Regra `08`):** aguardando revisão humana após a MR12 orgânica final.
---

## Diagnóstico Integrado Pós-MR12 (`MOV-01` + `TR-02` + `PERF-10` + `X7`, `2026-12-29`, sem MR12)

- **Relatório canônico:** `CsBot_Diagnostico_Integrado_PosMR12.md` — veredito **`POST_MR12_PARTIAL`** (`CONTROLLED_SERVER_SCENARIO` | `AGENT_REVIEWED` | `HUMAN_HOMOLOGATED = NENHUM`).
- **Checkpoint estruturado:** `reports/melhorias_pro/melhoria_pro_v3/post_mr12_integrated/execution_checkpoint.json` (`csbot_checkpoint_v1`).
- **Matriz de evidências:** `reports/melhorias_pro/melhoria_pro_v3/post_mr12_integrated/phase_evidence_matrix.json`.
- **DLL Release final:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5951488` bytes, SHA-256 `f85c803fbfe02385a9cb932f349b10414719a1f509ef6dd92f26f8913d6c2290` (`DEPLOY_PARITY = True`, backup `0f7ef41c62e9253d77d5740b836ab5d871dca2895d7289d1c921c96855c189e2`, `20/20` artefatos protegidos intactos).
- **Revisão independente R2:** **`APPROVED`** (`0 P0`, `0 P1`, `0 P2`; `0` subagentes ativos).
- **Testes:** xUnit **`182/182 PASS`** (`18` classes), Python **`14/14 PASS`**, matriz CS2 controlada **`63/64` a1 / `64/64` final** (`0` exceções, `BLOCK1 6/6`, `BLOCK2 5/5`, `P1_TR04 6/6`, `FUNCTIONAL_GAPS 24/24`, `BLOCK4 8/8`, `PREHOMOL 5/6 -> 6/6 FLAKY_PASS_ON_RETRY`, `BLOCK3 5/5`, `WAVE4_FLASH 4/4`).

| Item | Status Pós-Correção (Controlado) | `RESIDUAL_OPEN` | `HUMAN_HOMOLOGATED` |
|---|---|---|---|
| **`MOV-01` / `TR-02`** | `CONTROLLED_FIXED_PASS` (`BLOCK1 6/6`, `BLOCK2 5/5`, xUnit `182/182`) | Validação orgânica MR12 (`1139->1219` com `hullDropBlk=True` observado, `723->722`/`722->724`, `plans_completed`) | `NENHUM` |
| **`PERF-10`** | `CONTROLLED_BOUNDED_FIXED` (`24` auto / `8` manuais / `1` por round / JSON fora de `OnTick`) | Captura cliente+servidor; `PerceptionAndIntelService.CallsTotal` em fim de round natural | `NENHUM` |
| **`X7`** | `INSTRUMENTED_READ_ONLY` (`Equipped` vs `DeployReady`, `isCombatEmergency` real) | Validação orgânica em cancelamento pré-throw real; `x7_rep_03` histórico | `NENHUM` |
| **`PH_UTL01_WallObstruction`** | `FLAKY_PASS_ON_RETRY` (`a1` `EnemyVisibleBeforeThrow`, `a2` `6/6 PASS`) | Monitorar estabilidade do harness | `NENHUM` |
| **`TR-04`, `CT-01`, `OBS-01`, `B4_08`, `UTL-01/02`, `ARC-02` + Notas `P3` + 19 Pontos Mestres** | Preservados | **Sim (todos os resíduos históricos preservados)** | `NENHUM` |

- **Parada obrigatória (Regra `08`):** aguardando avaliação explícita do usuário antes de qualquer nova MR12.
---

## Validação Orgânica Integrada MR12 Pós-Correções (`match_20261230_081727`, `2026-12-30`)

- **Relatório canônico:** `CsBot_MR12_Validacao_PosCorrecoes.md` — veredito **`POST_FIX_MR12_PARTIAL`** (`REAL` | `AGENT_REVIEWED` | `HUMAN_HOMOLOGATED = NENHUM`).
- **Checkpoint estruturado:** `reports/melhorias_pro/melhoria_pro_v3/post_fix_organic_mr12/execution_checkpoint.json` (`csbot_checkpoint_v1`).
- **Matriz de evidências:** `reports/melhorias_pro/melhoria_pro_v3/post_fix_organic_mr12/phase_evidence_matrix.json`.
- **DLL Release avaliada:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5951488` bytes, SHA-256 `f85c803fbfe02385a9cb932f349b10414719a1f509ef6dd92f26f8913d6c2290` (`DEPLOY_PARITY = True`, `20/20` artefatos protegidos intactos).
- **Partida única não-scriptada:** `match_20261230_081727` (`debug_match_20261230_051734.md`), **CT `16 × 13` TR (`29` rounds oficiais OT)**, `MATCH_COMPLETED_FLAG`, `2403.34 s`, `0` exceções, `0` processos dedicados ativos pós-término, `second_match_started = false`.

| Item | Status Pós-MR12 | `RESIDUAL_OPEN` | `HUMAN_HOMOLOGATED` |
|---|---|---|---|
| **`TR-04`** | `PASS_ORGANIC_OBSERVED` (`29/29` oficiais `NORMAL_FREEZE_RELEASE`, `0/9936` TP em freeze, `0/301` `disp>0.5u`) | Avaliação do usuário | `NENHUM` |
| **`OBS-01`** | `PASS_ORGANIC_OBSERVED` (`201914/201914` com `intent_source`) | Avaliação do usuário | `NENHUM` |
| **`CT-01`** | `PASS_ORGANIC_OBSERVED` (`23/23` planos CT: `10` 5/5 + `13` degradados, `173/173` tracks c/ mov.) | Avaliação do usuário | `NENHUM` |
| **`MLMOVE` / Percepção / `AUTH-03`** | `PASS_ORGANIC_OBSERVED` (`36106` inf., `0` NaN/Inf; `0/2873727` mismatch; `5741/5741` auth) | Avaliação do usuário | `NENHUM` |
| **`MOV-01` (`1139->1219`)** | `PASS_ORGANIC_OBSERVED` (`11/11` aterrissaram em `1219+`, `0/11` `OFF_ROUTE_UNRECOVERABLE`) | Avaliação do usuário | `NENHUM` |
| **`MOV-01` (geral)** | `PARTIAL_ORGANIC_RESIDUAL` (`2` planos `V4_RECOVERY_BUDGET_EXHAUSTED` vs `5` na anterior) | `R13` (`723->722`, `18` rec.) e `R26` (`722->724`, `s=7`) | `NENHUM` |
| **`TR-02`** | `PARTIAL_ORGANIC_GAIN` (`18/29` = `62.07%` concluídos vs `0/23`, `19/29` handoffs, `0` `OFF_ROUTE`) | `11/29` cancelados (`4` multi-enemy, `4` morte, `2` rec., `1` timeout) | `NENHUM` |
| **`X7`** | `PARTIAL_ORGANIC_INSTRUMENTED` (`76/90` confirmados, `0` perda real em round ativo) | `7/90` `DeployReady=false@32t`, `2/90` `RoundEndReset`, `1` `OBSERVING`, `x7_rep_03` hist. | `NENHUM` |
| **`B4_08`** | `PASS_ORGANIC_PARTIAL` (`R08`/`R26`/`R28` HE+Mol/Inc; `R26` `heDamage=1`; bloqueios ativos) | Dispersão `R08`/`R28`; `10×` controlado hist. | `NENHUM` |
| **`UTL-01/02`** | `PARTIAL_ORGANIC` (`59` lançadas, `58` det. atrib., `48` eff., `0` aliados cegos) | `0/15` flashes aprovadas; `2` det. não atribuídas | `NENHUM` |
| **`PERF-10`** | `INSTRUMENTED_AWAITING_CLIENT_CAPTURE` (`24` janelas em `24` rounds; P95 `18.0275 ms`, P99 `21.4899 ms`) | `0` amostras cliente; `75799/152051` (`49.85%`) ticks > `15.625 ms` | `NENHUM` |
| **`ARC-02` + Notas `P3` + 19 Pontos Mestres** | Preservados | **Sim (todos os resíduos históricos preservados)** | `NENHUM` |

- **Parada obrigatória (Regra `08`):** aguardando avaliação e decisão explícita do usuário antes de qualquer correção ou nova partida.
---

## Fechamento Causal dos Resíduos Pós-MR12 (`MOV-01` + `X7` + `UTL-01/02` + `PERF-10`, `2026-12-30`, sem MR12)

- **Relatório canônico:** `CsBot_Fechamento_Residual_PosMR12.md` — veredito **`POST_MR12_RESIDUAL_PARTIAL`** (`CONTROLLED_SERVER_SCENARIO` | `AGENT_REVIEWED` | `HUMAN_HOMOLOGATED = NENHUM`).
- **Checkpoint estruturado:** `reports/melhorias_pro/melhoria_pro_v3/post_mr12_residual_closure/execution_checkpoint.json` (`csbot_checkpoint_v1`).
- **Matriz de evidências:** `reports/melhorias_pro/melhoria_pro_v3/post_mr12_residual_closure/phase_evidence_matrix.json`.
- **DLL Release final:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5954560` bytes, SHA-256 `e95426d0eb8c057933a0128c003b3f5bca37b3cbdbe783369f2463d3dfcb3b2b` (`DEPLOY_PARITY = True`, backup `f85c803fbfe02385a9cb932f349b10414719a1f509ef6dd92f26f8913d6c2290`, `20/20` artefatos protegidos intactos).
- **Revisão independente R2:** **`APPROVED`** (`0 P0`, `0 P1`, `0 P2`; `0` subagentes ativos).
- **Testes:** xUnit **`91/91 PASS`** (`9` classes), Python **`18/18 PASS`**, matriz CS2 controlada **`64/65` a1 / `65/65` final** (`0` exceções; `a1` falhou apenas por overlap de spawn `21.08u < 32u` no novo cenário `B1_RESIDUAL_723_722_724_SIDE_ALLY`, corrigido para `dist=41.3u` → `a2` `7/7 PASS`).

| Frente | `IMPLEMENTED` | `CONTROLLED_VALIDATED` | `ORGANIC_VALIDATED` | `PARTIALLY_VALIDATED` | `RESIDUAL_OPEN` | `HUMAN_HOMOLOGATED` |
|---|---|---|---|---|---|---|
| **`MOV-01` (`723->722->724`)** | Sim (`IsTeammateDirectlyAhead` + back-step 2-seg.) | **`PASS`** (`BLOCK1 7/7`, `B1_RESIDUAL` `navIdx=0->2`, `curArea=724`, `maxDz=0.6`) | Pendente (nova MR12) | Sim | Confirmar organicamente em MR12 | `NENHUM` |
| **`X7` (`DeployReady` / `RoundEndReset`)** | Sim (`96t`, `freshRead`, `ROUND_END_RESET`, `ResetForRound`) | **`PASS`** (`91/91` xUnit, `FG 24/24`, `PREHOMOL 6/6`) | Pendente (nova MR12) | Sim | Confirmar em MR12; `x7_rep_03` hist. | `NENHUM` |
| **`UTL-01/02` (flashes)** | Preservado (`0.75f` intacto) | **`PASS`** (`WAVE4_FLASH 4/4`, `BLOCK4 8/8`) | `0/15` aprovadas (MR12 ant.) | Sim | `SAFETY_POLICY_CORRECT` / `NO_SAFE_OPPORTUNITY` | `NENHUM` |
| **`PERF-10` (`RoundStartTransition`)** | Sim (`unchecked <= 8u`, `allowAutoTrigger` guard) | **`PASS`** (`91/91` xUnit, `18/18` Python) | Pendente (`22/24` ant. em `EventRoundStart`) | Sim | Captura cliente+servidor (`0` cliente); serializar `RoundStartTransitionSpikes` | `NENHUM` |
| **`TR-04`, `CT-01`, `TR-02`, `OBS-01`, `MLMOVE`, `AUTH-03`, `ARC-02` + 19 Pontos Mestres** | Preservados | **`PASS`** (`65/65` final) | MR12 anterior | Sim | **Sim (resíduos históricos preservados)** | `NENHUM` |

- **Parada obrigatória (Regra `08`):** aguardando autorização explícita do usuário para próxima validação orgânica MR12 ou captura pareada `PERF-10`.
---

## Validação Orgânica Final Pré-Homologação MR12 (`match_20261230_125757`, `2026-12-30`)

- **Relatório canônico:** `CsBot_MR12_Final_PreHomologacao.md` — veredito **`FINAL_PREHOMOLOGATION_PARTIAL`** (`REAL` | `AGENT_REVIEWED` | `HUMAN_HOMOLOGATED = NENHUM`).
- **Checkpoint estruturado:** `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/execution_checkpoint.json` (`csbot_checkpoint_v1`).
- **Matriz de evidências:** `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/phase_evidence_matrix.json`.
- **DLL Release avaliada:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5954560` bytes, SHA-256 `e95426d0eb8c057933a0128c003b3f5bca37b3cbdbe783369f2463d3dfcb3b2b` (`DEPLOY_PARITY = True`, `20/20` artefatos protegidos intactos).
- **Partida única não-scriptada:** `match_20261230_125757` (`debug_match_20261230_095804.md`), **CT `5 × 13` TR (`18` rounds oficiais)**, `WIN_PANEL_MATCH` / `MATCH_COMPLETED_FLAG`, `1493.47 s`, `0` exceções, `0` processos dedicados ativos pós-término, `second_match_started = false`.

| Requisito | Classificação Orgânica | `RESIDUAL_OPEN` | `HUMAN_HOMOLOGATED` |
|---|---|---|---|
| **`X7`** | **`PASS_ORGANIC_OBSERVED`** (`53/53` confirmados em round ativo, `5` mortos, `2` `RoundEndReset`, `0` `NOT_DEPLOYED`, `0` `NO_FIREARM`, `0` `REAL_BLOCK`, `rd_max=70t`) | `x7_rep_03` histórico | `NENHUM` |
| **`MOV-01` (`723->722`/`722->724` e `1139->1219`)** | **`PASS_ORGANIC_OBSERVED`** (`0` exhausted em `723->722`/`722->724`; `5/5` landed em `1139->1219`) | Não nos alvos | `NENHUM` |
| **`MOV-01` (geral)** | **`PARTIAL_ORGANIC`** (`3` planos `V4_RECOVERY_BUDGET_EXHAUSTED` em `611->693`, `524->611`, `718->719`) | **Sim** | `NENHUM` |
| **`TR-02`** | **`PARTIAL_ORGANIC`** (`7/18` concluídos, `7/18` handoffs, `0` `OFF_ROUTE_UNRECOVERABLE`) | `11/18` cancelados (`5` morte, `3` rec., `2` multi-enemy, `1` timeout) | `NENHUM` |
| **`TR-04` / `CT-01` / `OBS-01` / `MLMOVE` / `AUTH-03` / `Percepção` / `C4`** | **`PASS_ORGANIC_OBSERVED`** (`18/18` TR-04, `0` TP freeze; `16/16` CT-01; `137.556/137.556` OBS-01; `22.323` inf `0` NaN; `2.336/2.336` auth; `0/1.719.309` mismatch; `11/13` plant, **`5/5` defused**) | Avaliação do usuário | `NENHUM` |
| **`UTL-01/02`** | **`PARTIAL_ORGANIC`** (`28/28` lançadas & det. atrib., `24/28` eff., `0` aliados cegos; `1/13` flash aprovada e barrada por parede) | `0` flashes detonadas | `NENHUM` |
| **`ECON`** | **`PARTIAL_ORGANIC`** (`36` registros, `post_buy_downgrades_count = 1`) | Verificar `1` downgrade | `NENHUM` |
| **`PERF-10`** | **`INSUFFICIENT_EVIDENCE`** (`CLIENT_CAPTURE_UNAVAILABLE`, `0` cliente; `18` janelas, `16` `SERVER` / `2` `PLUGIN`, spike a `+63t` no freeze) | **Sim** (captura cliente+servidor; serializar `RoundStartTransitionSpikes`) | `NENHUM` |
| **`ARC-02` + Notas `P3` + 19 Pontos Mestres** | Preservados | **Sim (resíduos históricos preservados)** | `NENHUM` |

- **Parada obrigatória (Regra `08`):** aguardando revisão e autorização explícita do usuário antes da homologação prática ou de novas correções.

## Correções Arquiteturais de Autoridade/Safety (`2026-12-30`, sem MR12)

- **Relatório canônico:** `CsBot_Correcoes_Arquiteturais_Autoridade_Seguranca.md`.
- **Baseline:** `reports/correcoes_autoridade_baseline_20261230T211018Z.txt`.
- **Diff auditável:** `reports/correcoes_autoridade_diff_20261230T211552Z.patch`.
- **Classificação:** `AGENT_REVIEWED` / `IMPLEMENTED_UNVALIDATED` (sem homologação humana, sem partida executada).

| Item | Classificação | Evidência técnica | Resíduo |
|---|---|---|---|
| **AUTH-LOOK** (writes diretos de `LookAtSpot`) | **`IMPLEMENTED_UNVALIDATED`** + exceção `NO_CHANGE_JUSTIFIED` | Callback anti-flash e preempção imediata CT migrados para caminho do `MovementArbitrator` (sem escrita direta em plugin). Exceção mantida no pre-aim do `NativeCcsBotLocomotionBridge` por isolamento de steering em lease canário (`NO_CHANGE_JUSTIFIED`). | Validar em ambiente CS2 completo se há equivalência temporal de preempção visual. |
| **AUTH-WEAPON** (switch sem gate obrigatório) | **`IMPLEMENTED_UNVALIDATED`** | `ForceEquipBestFirearm` agora realiza autorização via `BotWeaponAuthorityGate` quando `authorizationChecked=false`; `ForceSwitchToBestCombatWeapon` passou a emergencial (`isCombatEmergency=true`); caminhos internos V4 explicitamente marcados como `authorizationChecked=true`. | Validar supressões/autorizações reais em telemetria de runtime. |
| **AUTH-STOP** (conflitos potenciais de writers) | **`IMPLEMENTED_UNVALIDATED`** | Fluxo CT de ameaça imediata deixou de escrever `IsStopping` direto e passou a publicar intent no `MovementArbitrator` (`ReleaseHoldAndRepath` com look sanitizado). | Validar ausência de jitter em transições `HoldStop <-> ImmediateThreatPreemption`. |
| **StandSpotSafetyEvaluator fail-open** | **`IMPLEMENTED_UNVALIDATED`** | Pré-entrada agora **fail-closed** quando `KnownThreats` ou checker de oclusão estão indisponíveis (`STANDSPOT_SAFETY_DATA_UNAVAILABLE`); contexto interno mantém fallback permitido e penalizado. | Validar impacto em seleção de utilitárias sob baixa observabilidade. |
| **ECON FULL_ECO→LIGHT_BUY inconsistente** | **`IMPLEMENTED_UNVALIDATED`** | Reclassificação `LIGHT_BUY` por armadura agora exige investimento real no freeze (`SpentDuringFreezeTime>0`), evitando falso positivo por armadura carregada de rounds anteriores. | Confirmar no replay orgânico se o downgrade pós-buy foi reduzido sem regressão econômica. |

- **19 requisitos mestres e resíduos históricos:** preservados, sem remoção de pendências prévias.
- **Parada obrigatória (Regra `08`):** aguardando validação posterior no ambiente completo do CS2.
