# CsBot — Bloco 3 (`CT-01`): Posicionamento, Disciplina Defensiva e Rotações CT

- **Veredito Canônico:** **`CT01_CONTROLLED_PASS`**
- **Rótulo de Revisão (Regra `05`):** **`AGENT_REVIEWED`**
- **Aprovação Humana:** `APPROVED_BY_USER = FALSE` | `HUMAN_HOMOLOGATED = NENHUM`
- **Validação Orgânica:** **`ORGANIC_VALIDATION_PENDING`** *(nenhuma partida MR12 completa executada neste bloco, conforme escopo autorizado)*
- **Data:** `2026-12-29`
- **DLL Release Implantada e Validada:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` (`5709824` bytes, SHA-256 `12493832eb7e1f2080c9ecf425822b1f9832e6c72b38d30b666379487fafbaba`, `DEPLOY_PARITY = True`)

---

## 1. Resumo Executivo e Veredito Canônico

O Bloco 3 (`CT-01`) investigou e corrigiu causalmente os defeitos reais de posicionamento, orientação defensiva (`watch-yaw`), permanência pós-handoff, anti-fake e preempção de combate no fluxo CT do **CsBot**, sem criar controladores paralelos, sem relaxar budgets congelados e sem introduzir conhecimento privilegiado.

Resultados verificados na DLL final (`12493832eb7e1f2080c9ecf425822b1f9832e6c72b38d30b666379487fafbaba`):

| Frente / Gate | Resultado | Fórmula `(N/D)` | Natureza do Dado |
|---|---|---|---|
| Build Release (`CsBotManager.csproj`) | `0` erros | `(0/0)` erros | `STATIC_AUDIT` |
| xUnit direcionado (12 classes, sequencial) | **`PASS`** | **`212/212` (`100.00%`)** | `UNIT_TEST` |
| `BLOCK3_CT01_SUITE` (CS2 dedicado) | **`PASS`** | **`5/5` (`100.00%`)** | `CONTROLLED_SERVER_SCENARIO` |
| Suítes de regressão CS2 (4 suítes) | **`PASS`** | **`46/46` (`100.00%`)** | `CONTROLLED_SERVER_SCENARIO` |
| Total controlado unificado CS2 | **`PASS`** | **`51/51` (`100.00%`)** | `CONTROLLED_SERVER_SCENARIO` |
| Exceções em `stdout` nas 5 suítes | `0` | `(0/5)` suítes com exceção | `CONTROLLED_SERVER_SCENARIO` |
| Processos `cs2.exe -dedicated` remanescentes | `0` | `(0)` ativos | `CONTROLLED_SERVER_SCENARIO` |
| Artefatos protegidos (Regra `06`) | **`INTACT`** | **`20/20` (`100.00%`)** | `STATIC_AUDIT` |
| Revisões independentes read-only (Regras `07`/`09`) | **`APPROVED`** | `5/5` rodadas finais aprovadas (`0 P0`, `0 P1`) | `STATIC_AUDIT` |
| Validação orgânica MR12 | **`PENDING`** | N/A (`0/1` partidas neste bloco) | `STATIC_AUDIT` |
| Homologação humana (`APPROVED_BY_USER`) | **`FALSE`** | `HUMAN_HOMOLOGATED = NENHUM` | `STATIC_AUDIT` |

> **Veredito:** `CT01_CONTROLLED_PASS` — todas as classes comportamentais `C1–C13` e as 4 suítes de regressão passaram na mesma DLL implantada. A promoção para `ORGANIC_VALIDATED` depende de autorização humana para partida MR12 integrada (Regra `08`).

---

## 2. Baseline, Integridade e Proteção Regra 06

- **Baseline de entrada (Bloco 2 `TR-02`):** `reports/melhorias_pro/melhoria_pro_v3/block3_ct01_discipline/backup_rule06/CsBotManager.dll.block2_tr02.bak`
  - Tamanho: `5636096` bytes
  - SHA-256: `00a389f378e69ead164ab8d23c529be3f02e1604c70e598fd1f24845e685cf7c`
- **Manifesto de baseline:** `reports/melhorias_pro/melhoria_pro_v3/block3_ct01_discipline/baseline_manifest.json`
  - Tamanho: `7098` bytes
  - SHA-256: `3414a1d3450dfccb02ca7b728bcc1aa1266b683fd1262f59998414cb3e733b13`
- **Artefatos protegidos verificados após o deploy final:** **`20/20` (`100.00%`) intactos** (inclui `BotController.dll`, `BotControllerApi.dll`, `BotControllerImpl.dll`, `BotAimImprover.dll`, `server.dll`, `mlmove_de_mirage.onnx`, perfis e manifests protegidos).
- **Procedimento de rollback determinístico:** restaurar `reports/melhorias_pro/melhoria_pro_v3/block3_ct01_discipline/backup_rule06/CsBotManager.dll.block2_tr02.bak` sobre a DLL local e do servidor, conferindo SHA-256 `00a389f378e69ead164ab8d23c529be3f02e1604c70e598fd1f24845e685cf7c`.

---

## 3. Reconstrução da Cadeia IGL → PositioningV4 CT → Execução Física

A investigação rastreou a cadeia completa entre planejamento macro, alocação de vagas, arbitragem de movimento e devolução pós-abertura:

1. **IGL → `TacticalPlan`:** seleciona estratégia e valida compatibilidade com V4 CT via `PositioningV4CtFullTeamPlanner.EvaluateIglCtPlanCompatibilityForV4` (diferindo corretamente formações não suportadas como Eco Stack ou 1-3-1 ao IGL).
2. **`PositioningV4CtFullTeamPlanner` → Execução (`PositioningV4CtFullTeamExecutionCoordinator`):** distribui os 5 CTs (`STANDARD_2A_1MID_2B`: `A_ANCHOR`, `CONNECTOR_ROTATOR`, `WINDOW_CONTROL`, `B_ANCHOR`, `FLEX_ROTATOR`), mantendo leases exclusivos por slot em `SlotOwnershipLeaseView`.
3. **Interrupções e handoff:**
   - **Conclusão (`PLAN_COMPLETED`):** `AnchorCtTeamInCertifiedDefensiveSpots` entrega exclusivamente `LastCompletedSlots` à Utility AI com `isCertifiedCtDefensiveHandoff: true`, preservando o spot certificado de abertura e aplicando `HoldPosition`.
   - **Preempção por combate:** `ReleaseMemberForCombatPreemption` libera somente o slot ameaçado (`CombatPreemptedCount++`, sem inflar `MemberLosses`), preservando os outros 4 leases V4 e chamando `RestoreCanaryBotToUtilityAi(..., suppressStagingRedirect: true)` + `RegisterAssignedCtDefensiveSpot(..., markCombatActiveNow: true)`.
   - **Rotação autorizada:** `EvaluateDefensiveAudioAndContainment` → `ReportBombPressure` → `TryGetExclusivePressureSite` (anti-fake) → `tick % 32` (`ReleaseSlotsForAuthorizedRotation` preservando mínimo de 1 âncora viva por bombsite).
   - **Bomba plantada / morte:** `BOMB_PLANTED` cancela simetricamente todos os leases V4 CT (`leasesAfterPlant = 0`) e entrega os sobreviventes ao retake.
4. **Execução física (`MovementArbitrator` → `CCSBot`):** autoridade única sobre `LookAtSpot`, giro angular suave (`<= 6.0 deg/tick`, `pawn.Teleport(null, angle, null)`) e freio nativo `SilenceNativePathingForUtilityBrake` em `HoldStop` autorizado.

---

## 4. Causas-Raiz Confirmadas (`CT-D1` a `CT-D6` + Achados Pós-Handoff)

| ID | Camada | Causa-Raiz Comprovada | Evidência de Descoberta |
|---|---|---|---|
| `CT-D1` | `MovementArbitrator.cs` | Em Source 2, com `IsStopping = true`, apenas gravar `bot.LookAtSpot` não girava ângulos grandes de yaw (ex.: `FLEX_ROTATOR` preso em `113.0°`, `WINDOW_CONTROL` em `161.4°`). | `BLOCK3_CT01_SUITE` Run 1 (`1/5`) |
| `CT-D2` | `PositioningV4CtFullTeam` | `AnchorCtTeamInCertifiedDefensiveSpots` precisava restringir o handoff final a `LastCompletedSlots`, e `TryEmitTeamHandoffIfReady` precisava disparar ao liberar o último membro por combate ou rotação. | Auditoria estática + revisão `CT-01` R1 |
| `CT-D3` | `MapSiteResolver.cs` | `NormalizeToken("b_apartments")` gerava `"b apartments"`, ausente em `ExactAliases`, retornando `ResolvedSite.Unknown` e ignorando o reset anti-fake A/B. | `BLOCK3_CT01_SUITE` Run 1 (`B3_C3_C5_C9`) |
| `CT-D4` | `BotLocomotionDriver.cs` + `PositioningV4CtFullTeam` | Na preempção V4 por combate, `_lastCtEnemyVisibleTimeBySlot[slot]` não era inicializado (`-100f` implícito) e `RestoreCanaryBotToUtilityAi` redirecionava o bot para staging no mesmo tick do combate (`noImmMove = false`). | `BLOCK3_CT01_SUITE` Runs 1 e 3 (`B3_C7_C11`) |
| `CT-D5` | `CtDefenseController.cs` + `MidRoundAdapter.cs` + `CsBotManagerPlugin.cs` | Pressão cega em `OnSmokeGrenadeDetonate` / cross-team em `ExecuteFakeAndExplode`, falta de janela exclusiva anti-fake (`hasA && hasB`), e fallback CT pós-kill para spot `"spawn"`. | Auditoria estática + revisão `CT-01` R1 |
| `CT-D6` | `UtilitySpotAssignmentValidator.cs` | Spots certificados de abertura CT contendo `"retake"` no ID (`ct_retake_b_kitchen_entry`, `ct_retake_a_ticket_hold_ramp`) eram rejeitados com `RETAKE_INELIGIBLE` no handoff V4 → Utility AI e substituídos silenciosamente (virando o bot `114°` fora do ângulo). | `BLOCK3_CT01_SUITE` Run 2 (`B3_C1_C2_C12_C13`) |
| `CT-D7` | `BotLocomotionDriver.cs` (`TimedHold`) + `MovementArbitrator.cs` | `TimedHold(` emitia `HoldStop` com `LookX/Y/Z = null` (pulando `SpotHold_PASSIVE_HOLD`), e `SilenceNativePathingForUtilityBrake` só era chamado para `UtilityTaskStabilizeBrake`, permitindo deslizamento residual de `22–31 u/s` após chegada. | `BLOCK3_CT01_SUITE` Runs 3 e 4 (`B3_C1_C2_C12_C13`) |

---

## 5. Correções Cirúrgicas Aplicadas (Sem Controladores Paralelos)

1. **`src/CsBotManager/PositioningV4/CtFullTeam/CtDisciplineClassifier.cs`:** criado classificador determinístico de 9 classes canônicas + `CtDisciplineTransitionRecord`.
2. **`src/CsBotManager/MovementArbitrator.cs`:**
   - Adicionados `ComputeWatchLookPoint` e `ApplyDefensiveWatchLookIfEligible` com as 5 guardas de segurança (`!HasActiveAntiFlashLook`, `!IsUtilityThrowActiveSlot`, `!IsEnemyVisible`, `!isDefusingPhysically`, `!isArmingC4Physically`), `TrySanitizeLookAtTarget`, guardas `float.IsFinite` e giro angular suave `maxStepDegPerTick: 6.0f` via `pawn.Teleport(null, new QAngle(nextPitch, nextYaw, 0f), null)` (zero alteração posicional/velocidade).
   - Em `ApplyIntent`: giro angular suave estendido para `SpotHold_` (exceto `SpotHold_CombatTurn`) e `TimedHold(` com `!hasAntiFlashLook` e guardas `float.IsFinite`.
   - Em `ApplyIntent` (etapa 3): estendido `SilenceNativePathingForUtilityBrake` para `HoldStop` autorizado não-combate (`TimedHold(` e `SpotHold_` exceto `SpotHold_CombatTurn`).
3. **`src/CsBotManager/UtilitySpotAssignmentValidator.cs`:** adicionada propriedade `IsCertifiedCtDefensiveHandoff`; TR continua bloqueado com `WRONG_SIDE` e CT sem a flag continua recebendo `RETAKE_INELIGIBLE`.
4. **`src/CsBotManager/BotLocomotionDriver.cs`:**
   - `RegisterAssignedCtDefensiveSpot(..., bool markCombatActiveNow = false)` semeia `_lastCtEnemyVisibleTimeBySlot[slot] = now` em interrupções de combate.
   - `NavigateToSpot(..., bool isCertifiedCtDefensiveHandoff = false)` com dupla trava `&& controller.Team == CsTeam.CounterTerrorist`.
   - `TimedHold(` propaga `state.LookX/Y/Z` (`LookDuration = 0.5f`) somente quando `!bot.IsEnemyVisible && !recentDmgTimed`.
5. **`src/CsBotManager/PositioningV4/CtFullTeam/CsBotManagerPlugin.PositioningV4CtFullTeam.cs`:**
   - `AnchorCtTeamInCertifiedDefensiveSpots` restrito a `LastCompletedSlots` e passando `isCertifiedCtDefensiveHandoff: true`.
   - `RestoreCtV4TeamToUtilityAi` calcula `isCombatInterruption` (`ENEMY_VISIBLE` / `DAMAGE` / `COMBAT_PREEMPTION`), passa `suppressStagingRedirect: isCombatInterruption` a `RestoreCanaryBotToUtilityAi` e `markCombatActiveNow: isCombatInterruption` a `RegisterAssignedCtDefensiveSpot`.
   - `ResolveReinforceSpotForSite` multi-mapa e `SyncRotatedSlotOrder` com spots distintos.
6. **`src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtFullTeamPlannerAndCoordinator.cs`:** `CombatPreemptedCount`, `LastCompletedSlots`, `ReleaseMemberForCombatPreemption`, `TryEmitTeamHandoffIfReady` e laço indexado em `EvaluateBotTick`.
7. **`src/CsBotManager/Tactics/MapSiteResolver.cs`:** adicionados aliases ingleses inequívocos (`"b apartments"`, `"apartments b"`, `"b apps"`, `"b market"`, `"b kitchen"`, `"b van"`, `"b bench"`, `"b short"`, `"ramp a"`, `"a palace"`, `"a stairs"`). O alias ambíguo `"apartments"` (que colide com `de_inferno.json` Site A) foi **removido** após revisão delta.
8. **`src/CsBotManager/CtDefenseController.cs`, `src/CsBotManager/MidRoundAdapter.cs`, `src/CsBotManager/CsBotManagerPlugin.cs`:** janela exclusiva anti-fake `EvaluateExclusivePressureSite`, remoção de pressão cega em smokes / cross-team em `ExecuteFakeAndExplode`, bloqueio de fallback CT para `"spawn"`, e rastreamento apenas de dano hostil.
9. **`src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.Block3Ct01.cs`:** 5 cenários físicos controlados cobrindo `C1–C13` com reset limpo de `CtDefenseController`, snapshots `_b3Samples.ToArray()`, separação acústica `>= 320u` em `B3_C4_C8`, posicionamento direcional em `B3_C7_C11` e janela de hold de `17.0s` em `B3_C1_C2_C12_C13`.

---

## 6. Classificador Canônico de Comportamento CT (9 Classes)

Implementado em `src/CsBotManager/PositioningV4/CtFullTeam/CtDisciplineClassifier.cs` (`3623` bytes, SHA-256 `e607b837cb319d105b19dd46526ca85d9522a5948cfe7b36c8d88974c28d5af2`), permitindo auditar cada transição com registro estruturado (`CtDisciplineTransitionRecord`):

- `TACTIC_FOLLOWED`
- `HOLD_DISCIPLINED`
- `JUSTIFIED_COMBAT_INTERRUPTION`
- `AUTHORIZED_ROTATION`
- `JUSTIFIED_REPOSITION`
- `POST_COMBAT_RETURN`
- `PREMATURE_ABANDONMENT`
- `FAILED_TO_REACH`
- `INSUFFICIENT_EVIDENCE`

*(Nota: nenhum bot parado com `HoldStop` autorizado ou interrompido legitimamente por combate é classificado erroneamente como falha.)*

---

## 7. Revisão Independente Read-Only (Regras `07` e `09`)

Todas as revisões foram conduzidas por subagentes `research` (`pro`) estritamente somente-leitura (`EnableWriteTools = false`) e todos os subagentes foram encerrados após aprovação (`0` ativos):

| Rodada | Escopo Revisado | Veredito | Severidades | Desfecho |
|---|---|---|---|---|
| Inicial R1→R2 | Implementação completa `CT-D1..CT-D5` | R1 `BLOCKED` → R2 **`APPROVED`** | R1: `2 P1, 4 P2, 7 P3` → R2: `0 P0/P1/P2` | Todos os bloqueadores corrigidos antes do deploy |
| Delta 1 | Angular turn em `ApplyDefensiveWatchLookIfEligible`, `MapSiteResolver`, `markCombatActiveNow` | **`APPROVED`** | `P0:0 | P1:0 | P2:1 | P3:3` | P2 (`"apartments"` bare) removido no Delta 2 |
| Delta 2 | `IsCertifiedCtDefensiveHandoff`, `SpotHold_` angular turn, remoção `"apartments"` | **`APPROVED`** | `P0:0 | P1:0 | P2:0 | P3:3` | Os 3 P3 corrigidos no Delta 3 |
| Delta 3 | `TimedHold` look, `float.IsFinite`, `!hasAntiFlashLook`, `suppressStagingRedirect` | **`APPROVED`** | `P0:0 | P1:0 | P2:0 | P3:2` | P3-A/P3-B registrados como hardening opcional |
| Delta 4 | `SilenceNativePathingForUtilityBrake` em `TimedHold(`/`SpotHold_` (`MovementArbitrator.cs:1782-1794`) | **`APPROVED`** | `P0:0 | P1:0 | P2:1 | P3:2` | P2 (`RepathTimer` residual `<=1.0s` ao quebrar hold direto para `IsEnemyVisible`) e 2 P3 registrados como não-bloqueantes |

---

## 8. Matriz de Testes Unitários xUnit (Classes `C1–C13`)

Comando reproduzível executado em Release com `-- RunConfiguration.MaxCpuCount=1`:

- **Resultado total:** **`212/212 PASS` (`100.00%`, `0` falhas, `0` ignorados, `2s`)** — natureza: `UNIT_TEST`.
- **12 classes executadas:**
  1. `Block3Ct01DisciplineTests` (`C1–C13`, classificador, budgets congelados `1/2/38/64`, `LastCompletedSlots`, aliases `MapSiteResolver`, cooldown `CT-D4`, `IsCertifiedCtDefensiveHandoff`)
  2. `Block2Tr02ContinuityTests`
  3. `Block1Mov01StructuralTests`
  4. `PositioningV4CtFullTeamStage2Tests`
  5. `CtAudioDefenseIntelligenceTests`
  6. `FiveBotCtCanary2B96Tests`
  7. `FormationAndCommandRouterTests`
  8. `HumanCtPositionPolicyTests`
  9. `Wave1AuthorityAndIntegrityTests`
  10. `Wave3PerformanceAndAuthorityTests`
  11. `Wave4_2FunctionalClosureTests`
  12. `Wave5ArchitectureAndMultiMapTests`

---

## 9. Validação Controlada no Servidor CS2 — `BLOCK3_CT01_SUITE` (`5/5 PASS`)

Artefato bruto: `reports/melhorias_pro/melhoria_pro_v3/block3_ct01_discipline/block3_ct01_suite_report.json` (`354948` bytes, SHA-256 `d32765c779acd138ca7ef8fe91703b550db925d0d6c852c2ec8235c3e4ef0872`, natureza: `CONTROLLED_SERVER_SCENARIO`, `exc = 0`, `74.6s`).

| Cenário | Status | Duração | Evidência Resumida |
|---|---|---|---|
| `B3_C1_C2_C12_C13_FullTeamArrivalFacingAndHold` | **`PASS`** | `17.0s` | `arr=5/5 faceOk=5/5 focusHold=1.75s anchorHold=9.25s focusYawErr=14.6deg anchorYawErr=0.9deg completed=True leasesAfter=0 dual=0` |
| `B3_C3_C5_C9_IsolatedContactFakeAndSimultaneousAB` | **`PASS`** | `3.22s` | `isoOk=True fakeDelayedBlocked=True simBlocked=True noExclStill=True leases=5/5` |
| `B3_C4_C8_ConfirmedRushAuthorizedRotation` | **`PASS`** | `3.45s` | `action=ContainUrgentUtility autoRot=True slots=[5,2] losses=0->0 anchorKept=True distA=1110.1->918.0(delta=192.1u)` |
| `B3_C7_C11_CombatPreemptionReturnAndExpiredOrder` | **`PASS`** | `6.61s` | `preempt=True noImmMove=True leasesKept=4 losses=0 retTrig=True dist=452.3->185.9(closed=266.4u)` |
| `B3_C6_C10_AllyDeathRedistributionAndBombPlantRetake` | **`PASS`** | `4.42s` | `deathOk=True leasesAfterPlant=0 retakeCloser=4/4` |

Detalhamento por função em `B3_C1_C2_C12_C13_FullTeamArrivalFacingAndHold`:

| Função CT | Spot | Chegou | `min_dist_2d` | `final_dist_2d` | `arrival_s` | `hold_s` | `yaw_err_deg` |
|---|---|---|---|---|---|---|---|
| `A_ANCHOR` | `a_triple_box_hold` | Sim | `36.4u` | `36.4u` | `7.75s` | `9.25s` | `1.1°` |
| `CONNECTOR_ROTATOR` | `ct_retake_a_ticket_hold_ramp` | Sim | `25.5u` | `25.5u` | `7.25s` | `9.00s` | `3.9°` |
| `WINDOW_CONTROL` | `mid_connector_top_hold_underpass` | Sim | `70.2u` | `98.5u` | `13.00s` | `1.75s` | `14.6°` |
| `B_ANCHOR` | `ct_b_site_market_crossfire_1868` | Sim | `65.3u` | `128.7u` | `7.50s` | `9.25s` | `0.9°` |
| `FLEX_ROTATOR` | `ct_retake_b_kitchen_entry` | Sim | `24.5u` | `24.5u` | `7.00s` | `9.00s` | `2.5°` |

*(Transparência técnica: em `B_ANCHOR` o deslizamento residual pós-chegada caiu de `65.2→207.9u` / `29.8°` para `65.3→128.7u` / `0.9°`, e em `WINDOW_CONTROL` ficou em `70.2→98.5u` / `14.6°`. Ambos devem ser observados na partida orgânica MR12.)*

---

## 10. Regressão Controlada nas Suítes Anteriores (`46/46` — Total `51/51`)

Todas executadas na mesma DLL Release final (`12493832eb7e1f2080c9ecf425822b1f9832e6c72b38d30b666379487fafbaba`), consolidadas em `reports/melhorias_pro/melhoria_pro_v3/block3_ct01_discipline/controlled_suites_summary.json` (`1701` bytes, SHA-256 `bbdd8738d2619021f815e33dd95e9069d60d04877e5f1aa68bfde09ae2d24d14`):

| Suíte | Resultado | Fórmula `(N/D)` | Tempo | Exceções `stdout` | Dedicados Ativos Pós | Relatório Bruto |
|---|---|---|---|---|---|---|
| `BLOCK3_CT01_SUITE` | **`PASS`** | `5/5` (`100.00%`) | `74.6s` | `0` | `0` | `reports/melhorias_pro/melhoria_pro_v3/block3_ct01_discipline/block3_ct01_suite_report.json` |
| `WAVE4_2_FUNCTIONAL_SUITE` | **`PASS`** | `12/12` (`100.00%`) | `66.5s` | `0` | `0` | `reports/melhorias_pro/melhoria_pro_v3/block3_ct01_discipline/wave4_2_functional_suite_report.json` |
| `FUNCTIONAL_GAPS` | **`PASS`** | `24/24` (`100.00%`) | `54.5s` | `0` | `0` | `reports/melhorias_pro/melhoria_pro_v3/block3_ct01_discipline/functional_gaps_report.json` |
| `BLOCK1_MOV01_SUITE` | **`PASS`** | `5/5` (`100.00%`) | `46.5s` | `0` | `0` | `reports/melhorias_pro/melhoria_pro_v3/block3_ct01_discipline/block1_mov01_suite_report.json` |
| `BLOCK2_TR02_SUITE` | **`PASS`** | `5/5` (`100.00%`) | `50.5s` | `0` | `0` | `reports/melhorias_pro/melhoria_pro_v3/block3_ct01_discipline/block2_tr02_suite_report.json` |
| **Total Unificado** | **`PASS`** | **`51/51` (`100.00%`)** | `292.6s` | **`0`** | **`0`** | `reports/melhorias_pro/melhoria_pro_v3/block3_ct01_discipline/controlled_suites_summary.json` |

---

## 11. Impacto de Latência e Saúde de Runtime (Telemetria Controlada)

Natureza do dado: `CONTROLLED_SERVER_SCENARIO` (capturada durante `BLOCK3_CT01_SUITE` com `6.14` bots ativos em média — **não** substitui benchmark orgânico MR12).

- **`block3_ct01_server_tick_latency_audit.json`** (`17231` bytes, SHA-256 `a703cd9a8ce95a192fc659e62215b9315e08f35ae5743b0d3e9d1b67c12a63da`):
  - `effective_tickrate_hz = 62.18 Hz` | `total_ticks_measured = 3688` | `tick_budget_ms = 15.625 ms`
  - `tick_wall_delta_ms`: `mean = 16.0805 ms`, `p50 = 15.4383 ms`, `p95 = 17.6718 ms`, `p99 = 28.0312 ms`, `max = 821.74 ms`
  - `overruns`: `1805/3688` (`48.943%` > `15.625 ms`), `ticks_over_20ms = 77`, `ticks_over_31_25ms = 26`
- **`block3_ct01_component_latency_audit.json`** (`5864` bytes, SHA-256 `63f56a00ac11c6a4dfdaad048214d887e1fecc492e843d3ac355eda45d5eaa60`):
  - `OnTick_Total`: `calls=1462`, `mean=2.7308ms`, `p50=1.0991ms`, `p95=5.5647ms`, **`p99=9.1396ms`**, `max=287.603ms`
  - `MovementArbitrator_ResolveAndApply`: `calls=3688`, `mean=0.3985ms`, `p50=0.2567ms`, `p95=1.0249ms`, **`p99=1.4659ms`**, `max=93.6386ms`
  - `BotLocomotionDriver_NavAndObjectives`: `calls=3688`, `mean=0.3451ms`, `p50=0.1952ms`, `p95=0.851ms`, **`p99=1.232ms`**, `max=63.3817ms`
  - `PositioningV4_CT`: `calls=32`, `mean=0.5046ms`, `p50=0.0003ms`, `p95=0.0016ms`, `p99=16.1338ms`
  - `PositioningV4_TR`: `calls=32`, `mean=5.7963ms`, `p50=0.4383ms`, `p95=2.0656ms`, `p99=170.0763ms`
  - `PerceptionAndIntelService`: `calls=0` *(cenários controlados acionam métodos diretamente)*
- **`block3_ct01_mlmove_latency_audit.json`** (`1224` bytes, SHA-256 `8684b514f993c061974a2ddf590854801f2839de0478d3dccf78985bc190d506`):
  - `total_onnx_inferences = 0` (`N/A` — `BLOCK3_CT01_SUITE` não exerce inferência MLMOVE livre).

---

## 12. Preservação de Invariantes, Budgets Congelados e Multi-Mapa

- **Budgets congelados verificados em `src/CsBotManager/PositioningV4/PositioningV4StuckAndRecoveryController.cs`:**
  - `MaxRecoveriesPerPhase = 1`
  - `MaxRecoveriesGlobal = 2`
  - `MaxBodyBlockYieldTicks = 38`
  - `StuckContinuousTicksThreshold = 64`
- **Autoridades preservadas:** `MovementArbitrator` (`AUTH-02`), `BotWeaponAuthorityGate` (`AUTH-03`), `UnsafeCcsBotMemoryBridge` (`AUTH-04`), `SlotOwnershipLeaseView` (`AUTH-05`), `FlashSafetyPolicy`, `BotController v0.7.1`, `MLMOVE 16 Hz`.
- **Zero conhecimento privilegiado:** nenhuma coordenada oculta de inimigos exposta (`hidden_enemy_coords_exposed = false` em `B3_C3_C5_C9`).
- **Multi-mapa limpo:** `ResolveReinforceSpotForSite` consulta o perfil carregado sem IDs literais de `de_mirage`; alias ambíguo `"apartments"` removido de `MapSiteResolver.cs`.

---

## 13. Resíduos Mantidos em Aberto (Incluindo `TR-04` e `ORGANIC_VALIDATION_PENDING`)

1. **`CT-01` (`ORGANIC_VALIDATION_PENDING`):** validado em cenário controlado (`5/5`, `212/212` xUnit), ainda pendente de validação orgânica em partida MR12 completa. Observar também o pequeno deslizamento residual pós-chegada em `B_ANCHOR` (`65.3→128.7u`) e `WINDOW_CONTROL` (`70.2→98.5u`).
2. **`TR-04` (`RESIDUAL_OPEN`):** *Possível movimento ou teleporte do portador da C4 antes do fim do freeze time — a ser investigado na partida integrada final.*
3. **Observações não-bloqueantes dos revisores Delta:**
   - **P2 (Delta 4):** `RepathTimer` residual de até `1.0s` quando o bot quebra `SpotHold_`/`TimedHold(` diretamente para `IsEnemyVisible == true` (`MovementArbitrator.cs:1922`).
   - **P3 (Delta 3 & 4):** guardar `L2020` com `!hasAntiFlashLook`, validar `float.IsFinite` em `pawn.AbsOrigin` antes de `SilenceNativePathingForUtilityBrake`, evitar refresh final de `RepathTimer` no tick `TimedHold(0.0s)` e reutilizar `HasRecentCombatDamageForSlot` em `recentDmgTimed`.
4. **Todos os resíduos anteriores preservados intactos em `CsBot_Master_Issues_Tracker.md`:** `MOV-01` (`ORGANIC_VALIDATION_PENDING`), `TR-02` (`ORGANIC_VALIDATION_PENDING`), `TR-01`, `TR-03`, `UTL-01..03`, `QA-01`, `QA-03`, `OBS-01`, `ARC-01`.

---

## 14. Comandos Reproduzíveis, Inventário de Evidências Brutas e Selos de Governança

### Comandos Reproduzíveis
```powershell
dotnet build src/CsBotManager/CsBotManager.csproj -c Release --nologo -v q
dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj -c Release --nologo -v minimal --filter "FullyQualifiedName~Block3Ct01DisciplineTests|FullyQualifiedName~Block2Tr02ContinuityTests|FullyQualifiedName~Block1Mov01StructuralTests|FullyQualifiedName~PositioningV4CtFullTeamStage2Tests|FullyQualifiedName~CtAudioDefenseIntelligenceTests|FullyQualifiedName~FiveBotCtCanary2B96Tests|FullyQualifiedName~FormationAndCommandRouterTests|FullyQualifiedName~HumanCtPositionPolicyTests|FullyQualifiedName~Wave1AuthorityAndIntegrityTests|FullyQualifiedName~Wave3PerformanceAndAuthorityTests|FullyQualifiedName~Wave4_2FunctionalClosureTests|FullyQualifiedName~Wave5ArchitectureAndMultiMapTests" -- RunConfiguration.MaxCpuCount=1
```

### Inventário Completo de Evidências Brutas e Fontes (SHA-256 64-hex)

| Caminho Relativo | Bytes | SHA-256 |
|---|---|---|
| `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` | `5709824` | `12493832eb7e1f2080c9ecf425822b1f9832e6c72b38d30b666379487fafbaba` |
| `reports/melhorias_pro/melhoria_pro_v3/block3_ct01_discipline/backup_rule06/CsBotManager.dll.block2_tr02.bak` | `5636096` | `00a389f378e69ead164ab8d23c529be3f02e1604c70e598fd1f24845e685cf7c` |
| `reports/melhorias_pro/melhoria_pro_v3/block3_ct01_discipline/baseline_manifest.json` | `7098` | `3414a1d3450dfccb02ca7b728bcc1aa1266b683fd1262f59998414cb3e733b13` |
| `reports/melhorias_pro/melhoria_pro_v3/block3_ct01_discipline/controlled_suites_summary.json` | `1701` | `bbdd8738d2619021f815e33dd95e9069d60d04877e5f1aa68bfde09ae2d24d14` |
| `reports/melhorias_pro/melhoria_pro_v3/block3_ct01_discipline/block3_ct01_suite_report.json` | `354948` | `d32765c779acd138ca7ef8fe91703b550db925d0d6c852c2ec8235c3e4ef0872` |
| `reports/melhorias_pro/melhoria_pro_v3/block3_ct01_discipline/wave4_2_functional_suite_report.json` | `20616` | `c02911c1b928da3b73a66822b7df3acd2fdd4d3a42920b2753fd4aaad650b7fa` |
| `reports/melhorias_pro/melhoria_pro_v3/block3_ct01_discipline/functional_gaps_report.json` | `73158` | `5afe3dc8a329ae57ef874de6090c69fb73512f3d3726165d2f5fe0301204e35a` |
| `reports/melhorias_pro/melhoria_pro_v3/block3_ct01_discipline/block1_mov01_suite_report.json` | `10702` | `67f9a95515785fa0539757db561dfb135c1ddd65768a917058f105a60b6d50cf` |
| `reports/melhorias_pro/melhoria_pro_v3/block3_ct01_discipline/block2_tr02_suite_report.json` | `9564` | `33d5b6b6358780f38c0c0419941d8e116ef1d92402d9c1bc68030d750d64bb6c` |
| `reports/melhorias_pro/melhoria_pro_v3/block3_ct01_discipline/block3_ct01_component_latency_audit.json` | `5864` | `63f56a00ac11c6a4dfdaad048214d887e1fecc492e843d3ac355eda45d5eaa60` |
| `reports/melhorias_pro/melhoria_pro_v3/block3_ct01_discipline/block3_ct01_server_tick_latency_audit.json` | `17231` | `a703cd9a8ce95a192fc659e62215b9315e08f35ae5743b0d3e9d1b67c12a63da` |
| `reports/melhorias_pro/melhoria_pro_v3/block3_ct01_discipline/block3_ct01_mlmove_latency_audit.json` | `1224` | `8684b514f993c061974a2ddf590854801f2839de0478d3dccf78985bc190d506` |
| `src/CsBotManager/PositioningV4/CtFullTeam/CtDisciplineClassifier.cs` | `3623` | `e607b837cb319d105b19dd46526ca85d9522a5948cfe7b36c8d88974c28d5af2` |
| `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtFullTeamPlannerAndCoordinator.cs` | `78424` | `92963783ee105c7eb1586ef94fa855be34f5ca1c6e6be21983103f86b7f79471` |
| `src/CsBotManager/PositioningV4/CtFullTeam/CsBotManagerPlugin.PositioningV4CtFullTeam.cs` | `44905` | `279d96440de4aeda08872d7896c2810a64c0424387dca9d2a222e71d90a14b8c` |
| `src/CsBotManager/MovementArbitrator.cs` | `98911` | `9ba2035f4f0f7a8362d67900bb01ef6f7bc15fa9ec06834235ae867889e6f43f` |
| `src/CsBotManager/BotLocomotionDriver.cs` | `237595` | `00555f41b6e69c93c6c0b594e44384aeb3e0d45e31c8fdcce5930489c617085c` |
| `src/CsBotManager/UtilitySpotAssignmentValidator.cs` | `14000` | `986aaf70a77f7f571082ddf197ef100c9fc6e790518980d9016e45a86a7c4e53` |
| `src/CsBotManager/Tactics/MapSiteResolver.cs` | `7930` | `5abeb729481dadd609aca5e9ae75a26384ccc78a1937059b449e12be5ea38116` |
| `src/CsBotManager/CtDefenseController.cs` | `74883` | `56eee091a57265941f06e2422e1460769674e2638b1a5bd24a4d1ed148611b6a` |
| `src/CsBotManager/MidRoundAdapter.cs` | `28372` | `0f8da6407d92db3cf431159dd3f8efb04d1a64a3870a682f1e428128347c222c` |
| `src/CsBotManager/CsBotManagerPlugin.cs` | `566826` | `2831d5ad3d0f5042b123883c08779f18b56638ac443aeaa1da75a1cabe73aaac` |
| `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.Block3Ct01.cs` | `40461` | `f72aa9b8a9387aafd2b9861806378177ac7aec7d308ceb1bb3118efffaf3c34f` |
| `tests/CsBotManager.Tests/Block3Ct01DisciplineTests.cs` | `30810` | `a133500c335952b9c2fa557e79529f4bcf86825f69e46e83f819e7b0b719e445` |

### Selos de Governança (Regra `05` e Regra `08`)
- `VERDICT = CT01_CONTROLLED_PASS`
- `REVIEW_LABEL = AGENT_REVIEWED`
- `APPROVED_BY_USER = FALSE`
- `HUMAN_HOMOLOGATED = NENHUM`
- `ORGANIC_STATUS = ORGANIC_VALIDATION_PENDING`
- **Próximo passo:** parada obrigatória aguardando aprovação e comando explícito do usuário humano (Regra `08`).
