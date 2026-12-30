# CsBot — Onda 4.1: Fechamento Cirúrgico dos Residuais Táticos

- **Data:** `2026-12-27`
- **Status / Veredito:** **`WAVE4_1_PARTIAL`**
- **Revisão:** `AGENT_REVIEWED` (**negação explícita:** este relatório **não** contém, **não** reivindica e **não** substitui aprovação humana `APPROVED_BY_USER`)
- **Escopo:** Fechamento cirúrgico dos 8 residuais táticos da Onda 4 (`WAVE4_PARTIAL`), sem iniciar Onda 5 (`AUTH-04`, `MAP-02..07`, `ARQ-01..03`, `MOD-01..03`, `PERF-09` permanecem abertos)
- **Política de caminhos e hashes:** estritamente relativos à raiz do repositório; hashes SHA-256 completos (64 hexadecimais) conferidos em disco

---

## 1. Baseline

- **Baseline Onda 4 (backup imutável Regra 06):** `reports/melhorias_pro/melhoria_pro_v3/wave4_1_residual_closure/backups/CsBotManager.wave4_baseline.dll` (`5232640` bytes, SHA-256 `43207c489963e9ec4d9af11a28899aed988c3c641126169d40177a34a10a4b19`)
- **Manifesto de baseline:** `reports/melhorias_pro/melhoria_pro_v3/wave4_1_residual_closure/baseline_manifest.json` (`6835` bytes, SHA-256 `6b791eeb50a34a93e7d78bad70f4e8a332764fe14aff73500f78a8a6e1207eaf`)
- **DLL final compilada e implantada (Onda 4.1):** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` (`5306368` bytes, SHA-256 `25b3f1f97665eec26a7df9ada3040599e05ee54a8ac7d4af1aa08a95ea9a865a`, `DEPLOY_PARITY = True`)
- **Integridade dos 15/15 artefatos protegidos/anteriores:** `15/15` intactos (`100.0%`, conferidos em `reports/melhorias_pro/melhoria_pro_v3/wave4_1_residual_closure/wave4_1_match_audit.json`, SHA-256 `e19cb4c3567e94e85fd36d736f4a43acf4e74ee303760f6c869ab69c972aa763`):
  - `BotController.dll`: `c957e7cdec12a0e8ee20cb45c18bd1f16d2dfeebf5b5f2324a3adbfabb314756`
  - `BotControllerApi.dll`: `d0fe3c696654de54c4bb31341cf7e02c6414108e97295ed99e9663fc653f7849`
  - `BotControllerImpl.dll`: `3e5cea0532c30b416bb23626b111b22ffdbf63ed251decf7bc91c5705b83b1e2`
  - `mlmove_de_mirage.onnx`: `6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522`
  - `cs2_flash_ballistics.json`: `155702d6988a98e7e80c8be085025cbbfc1ea7751cb76e334451e0b58727f879`
  - `de_mirage_lineups.json`: `36304c43fcb11d972b6492d552235f219698c3dab7b88f1427379cd16bc9cd52`
  - `de_mirage.json`: `6a14ddadb15850b568e556c0d96b7d1f4d0f32b3cdedcbf1f4d6b855c247a097`
  - `BotAimImprover.dll`: `2bf55530fb85ff7ad5c6750fb7984309f4e0e6f0e6b09c9963eb0409d5077cd6`
  - `server.dll`: `c30c577958c46dacb8558a0187494e40ad1e1131b0b77ea561de143e12a98026`
  - `ai_competitive.cfg`: `dd5842f17c5a484aa7714a1802b6e4dd61575c45678b162d4252ec03c4419b9e`
  - `CsBot_Auditoria_Tatica_Arquitetural.md`: `ce2ed92058057722f188e4d9e26217567ebcb413d8ac87af7d3c7b19a12253d6`
  - `CsBot_Onda1_Correcao_Autoridade_Integridade.md`: `b794bbc9e52425b2d5f456046877cae556ca1d51d2000fa300c9cf39ae1c9198`
  - `CsBot_Onda2_Performance_Equivalencia.md`: `9ed2785a7044f8b9bb68753c9dbd2fdabf52d55fb6e7ae5798dd3cd022ff72e5`
  - `CsBot_Onda3_Performance_Autoridade.md`: `0ec92fead0361f6d57ec7a2691817ed940bbea6a65d94fe7a5da134dc645babb`
  - `CsBot_Onda4_Inteligencia_Tatica.md`: `cbfad91ca4b342c3fa998fb3af3475471a656529462da05ae1073f83e0b1de3d`
- **Comando de rollback determinístico:** restaurar `reports/melhorias_pro/melhoria_pro_v3/wave4_1_residual_closure/backups/CsBotManager.wave4_baseline.dll` sobre `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` e sobre o plugin do servidor dedicado, confirmando SHA-256 `43207c489963e9ec4d9af11a28899aed988c3c641126169d40177a34a10a4b19`.

## 2. Diagnóstico

Os 8 residuais investigados a partir da Onda 4 (`WAVE4_PARTIAL`, `CsBot_Onda4_Inteligencia_Tatica.md`) foram:

1. **Item 1 (`TAC-03` — Flash contextual `W4F2`):** falhava com `FLASH_CONTEXTUAL_OUT_OF_BALLISTIC_RANGE` (`wallOccluded=true`) e, em execuções físicas intermediárias desta Onda 4.1, expôs giro insuficiente de `AntiFlashTurnAway` (`54.7°–91.8°` em `1.625s`, chegando a `throwerBlind=0.88s`).
2. **Item 2 (`TAC-03` — Smoke TR B):** `0/28` (`0.0%`) usos orgânicos de `tr_b_market_smoke_from_apps` na Onda 4; todas as smokes TR usavam `tr_a_ct_smoke_from_ramp_staging`.
3. **Item 3 (`TAC-03` — Molotov ofensiva):** `TrExecuteMolotov` tinha validação apenas em cenário controlado (`W4F4`), com `0` ocorrências orgânicas na Onda 4.
4. **Item 4 (`TAC-01` — `MID_CONTROL`):** amostra insuficiente na Onda 4 (`n = 1`, `1/1`).
5. **Item 5 (`TAC-04` — Split B `R04` e `R18`):** `R04` com portador da C4 travado em Top Mid (`speed=0`, `unstuck_events=0`); `R18` oscilando antes de entrar em `InBombZone=true` no Bomb B (`ActivePlantHold` expirado).
6. **Item 6 (`MOV-01` — Rotação de JSONL):** `positioning_v4_tick_trace.jsonl` e logs CT em nome fixo acumulavam sessões distintas (incluindo linha truncada prévia `#8703`).
7. **Item 7 (`TAC-06` — Log IGL diferido):** `[V4_CT_DEFERRED_TO_IGL]` exibia `:CT_STANDARD_212` espúrio quando a decisão real era não `2-1-2`.
8. **Item 8 (Utilitárias defensivas CT):** `AudioCueKind.GrenadeDetonation` sem chamadores reais em produção; clustering cinemático colapsava fontes distintas quando `dt > 0.50s`; faltava classificação canônica de 7 estados.

## 3. Causas-raiz

1. **Item 1 (`W4F2` + `AntiFlashTurnAway`):** o `SetupProbe` do cenário omitia `EvaluateContextualFlashPhysicalGuards` e testava candidatos fora de `[180u, 820u]`; o clamp de lançamento usava `-16°` bloqueando arcos altos atrás de cobertura; e `MovementArbitrator.cs` gravava apenas `bot.LookAtSpot[0..2]` (velocidade de giro ociosa no `CCSBot`), insuficiente para completar `180°` dentro de `1.625s`.
2. **Item 2 (`Smoke TR B`):** `tr_b_market_smoke_from_apps` está posicionado em `(-2104.0, -544.0, -164.0)` (NavArea `1868`, lado sul do Mercado, não B Apps `(-1112, 687, -80)`), gerando `navDist ~ 3429–3452u` (`eta = 18.7–18.9s > 14.5s`) a partir de B Apps, além de deadline rígido de `10.0–10.5s` no scheduler.
3. **Item 3 (`TrExecuteMolotov`):** `ApplyExecuteOrders` disparava apenas uma vez no `EntryWindowOpened` (bots ainda distantes), `TrExecuteHE` disputava o mesmo tick e o site B listava apenas `"mercado"`.
4. **Item 4 (`MID_CONTROL`):** além de amostra pequena (`n = 1`), no harness controlado os bots eram estacionados fora do piso certificado (`Z = -168` em vez de `-262..-264.5`) e `OnTick` retornava antes de `UpdatePositioningV4CtFullTeamTick()` durante cenários ativos.
5. **Item 5 (`Split B R04/R18`):**
   - `R04`: `BombObjective` suprimia `Unstuck` em trânsito; em urgência `<= 45s`, aliados a `<= 180u` permaneciam em `SpotHold_PASSIVE_HOLD`.
   - `R18`: o `func_bomb_target` B real medido em Mirage é `X=[-2216..-1880], Y=[72..440], z=-151`, deixando `b_safe_default_van` (`-1850, 300`) e `b_open_short_apps` (`-1750, 350`) respectivamente `30u` e `130u` a **leste** do volume válido; além disso, após `ClearNavigation(slot)`, o portador TR da C4 podia ficar órfão fora de `_botStates` em `BotLocomotionDriver`.
6. **Item 6 (`MOV-01`):** `PositioningV4TelemetryLogger` e `PositioningV4CtTelemetryLogger` gravavam em arquivos fixos em modo append, e o logger CT usava UTF-8 com BOM sem `FlushTraceQueue`.
7. **Item 7 (`TAC-06`):** `CsBotManagerPlugin.cs` sobrescrevia incondicionalmente `humanSidePlan.PlayId = tacticalDecision.PlayId` (`CT_STANDARD_212`), apagando o `PlayId` real vindo de `TacticalUtilityIglEngine`.
8. **Item 8 (CT defensivas):** ausência de ligação entre detonações TR e `AudioCueKind.GrenadeDetonation`; condição `|| dt > 0.50f` no clustering de `PerceptionAndIntelService.cs`; e ausência de resumo canônico por categoria.

## 4. Correções

- **`src/CsBotManager/CsBotManagerPlugin.cs`:** preservação do `humanSidePlan.PlayId` real (Item 7); rotação `RotatePositioningV4LoggersForNewSession("MAP_START")` em `OnMapStart` e flush no fim da partida (Item 6); `UpdateExecuteSupportUtilityTick` a cada `32` ticks com early-check `!_isBombPlanted` (Item 3); `RecordTrGrenadeDetonationForCtAudio` ligado em smoke (somente quando `ctReadout.TriggersEnemyPressure`, com `skipReportBombPressure` para evitar duplo `ReportBombPressure` e filtrado para ouvintes `ctBots`), HE, flash e molotov TR (Item 8); probe controlado `TriggerControlledCtAudioContainmentProbe`.
- **`src/CsBotManager/CtDefenseController.cs`:** parâmetro opcional `skipReportBombPressure` em `EvaluateDefensiveAudioAndContainment` preservando registro causal `MID_SUPPORT_ROTATE`.
- **`src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtFullTeamPlannerAndCoordinator.cs` e `PositioningV4CtFullTeamContracts.cs`:** tag real em `DEFERRED_TO_IGL_NON_2_1_2_FORMATION:{tag}` sem `CT_STANDARD_212` genérico; logger CT rotacionado por `sessionId`, UTF-8 sem BOM, filas assíncronas para trace e eventos, `FlushTraceQueue(TimeSpan)`.
- **`src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs`, `CsBotManagerPlugin.PositioningV4.cs` e `CsBotManagerPlugin.PositioningV4CtFullTeam.cs`:** logger TR rotacionado por `sessionId`, UTF-8 sem BOM, `Dispose()` antes de recriar coordenador CT, preservação de `reason` na rotação e helpers controlados `TickControlledCtV4ForScenario` / `FlushCtV4TelemetryForControlledScenario` / `GetCtV4TraceRecordsWritten`.
- **`src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs` e `PacingAndFallbackController.cs`:** clamp de raio contextual `-38°..35°` (range `180..820u` e `FlashSafetyPolicy` intactos); `ComputeLineupPlayDeadlineSeconds` (`14.5s` TR smoke pré-plant `>= 35s`); retry dinâmico de smoke no execute (`<= 3`); alvos `"b_van"`, `"b_short_pillar"`, `"b_bench"`; `BuildCtDefensiveUtilityCategorySummary` com os 7 estados canônicos, incluindo `NO_RELIABLE_OCCLUSION` em `blockedSafety` e `other_opp_count` sem mascarar rejeições como `NOT_AVAILABLE`.
- **`src/CsBotManager/BotLocomotionDriver.cs`:** `UnstuckActiveUntil` alinhado a `+0.40s` (igual a `ExpiresAtTime`); `ShouldDeferBombTransitForActiveUnstuck`; liberação de aliado parado à frente da C4 (`<= 80u`) e redirecionamento em urgência `<= 45s`; `TryClampPlantCoordIntoLiveBombTarget` com cache gravado só quando `!IsEmpty`, snap NavMesh (`ProjectPoint(..., 64.0f)`) dentro dos bounds reais do `func_bomb_target` e fallback `b_site_default_plant_box` para `spotCount == 0 || outsideProfileZoneB || (C4ApproachSpotIndex == 0 && X > -1900.0f)`; guarda anti-orfandade Etapa B com `_plugin?.IsSpotTestActive != true`, `ContainsKey` pré-`TryAdd` (zero alocação em steady state) e alinhamento com `UtilityThrowCoordinator.IsSlotActive`.
- **`src/CsBotManager/MovementArbitrator.cs`:** `ComputeSmoothAntiFlashStepAngles` com validação `float.IsFinite` em todos os parâmetros, aritmética modular `NormalizeYawDeg` e clamp de `pitch` em `[-89, 89]`; guards adicionais em `hasAntiFlashLook` (`pawn.IsDefusing`, `weapon_c4` com `StartedArming`, `SpotHold_CombatTurn`); passo angular suave de `8.0°/tick` via `pawn.Teleport(null, angle, null)` após validar finitude.
- **`src/CsBotManager/Perception/PerceptionAndIntelService.cs`:** envelope cinemático `sep <= cfg.AudioDistinctSourceMinSepUnits + dt * 250.0f`.
- **`src/CsBotManager/Utility/FlashSafetyPolicy.cs`:** apenas helper somente-leitura `GetAuditRecordsSnapshot()` sob `lock (_gate)` (nenhum threshold alterado; `MaxSafeAllyBlindDurationSeconds = 0.75f` preservado).
- **Harnesses e testes:** `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.Wave4ContextualFlash.cs`, `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.Wave4_1Residual.cs` e `tests/CsBotManager.Tests/Wave4_1ResidualClosureTests.cs`.

## 5. Revisão técnica

Três ciclos independentes de revisão técnica somente-leitura (`research`, `Model=pro`, `AGENT_REVIEWED`, nenhum arquivo editado pelos revisores, subagentes encerrados ao final):

1. **Rodada 1 (`Revisor Tecnico Onda 4.1`):** identificou 4 bloqueadores (duplo `ReportBombPressure`/evento duplicado de smoke; cache negativo permanente de `func_bomb_target` + override de spot alternado; mascaramento de `NO_RELIABLE_OCCLUSION`/`OTHER` como `NOT_AVAILABLE`; rotulagem honesta dos harnesses sintéticos/puros e limpeza de `tmpDir`). Todos corrigidos e re-auditados -> **`APPROVED`**.
2. **Rodada 2 (`Revisor Delta Onda 4.1`):** auditou snap NavMesh em `TryClampPlantCoordIntoLiveBombTarget`, fallback B, `GetAuditRecordsSnapshot`, `FlushCtV4TelemetryForControlledScenario` e ajustes dos harnesses -> **`APPROVED` (zero bloqueadores)**.
3. **Rodada 3 (`Revisor AntiFlash e C4 Onda 4.1`):** identificou B1 (`while` / `float.IsNaN` vs `float.IsFinite` em `ComputeSmoothAntiFlashStepAngles` e `TrySanitizeLookAtTarget`), B2 (`pawn.IsDefusing`, `StartedArming`, `SpotHold_CombatTurn` no guard de `hasAntiFlashLook`), B3 (`IsSpotTestActive` na Etapa B), P1 (`ContainsKey` antes de `new TrackedBotNavState`) e expansão do teste unitário (wrap-around, `NaN`/`±Infinity`). Todos corrigidos e re-auditados -> **`APPROVED`**.

## 6. Testes

- **Compilação Release (`src/CsBotManager/CsBotManager.csproj`):** `0` erros (40 avisos pré-existentes).
- **Suíte unitária direcionada (13 classes em `tests/CsBotManager.Tests/`):** **`173/173` (`100.0%`) `PASS`**, `0` falhas, `0` ignorados, `707 ms` (natureza: `PURE_UNIT_CHECK`).
- **Suíte de regressão controlada `FUNCTIONAL_GAPS` (servidor CS2 real, V4 ON):** **`24/24` (`100.0%`) `PASS`** em `reports/melhorias_pro/melhoria_pro_v3/wave4_1_residual_closure/controlled/functional_gaps_report.json` (`73033` bytes, SHA-256 `524ddec497e4fb319d43af247d8d54b1d00ceb4e5790057a663541abaea4d270`, natureza: `CONTROLLED_SERVER_SCENARIO`).
- **Suíte controlada `WAVE4_1_RESIDUAL_SUITE` (servidor CS2 real, V4 ON):** **`7/7` (`100.0%`) `PASS`** em `reports/melhorias_pro/melhoria_pro_v3/wave4_1_residual_closure/controlled/wave4_1_residual_report.json` (`14857` bytes, SHA-256 `b6df8fd0a7ff843737c6109a9153a716a8adb5c3301a737555fd0866811a7407`, natureza: `CONTROLLED_SERVER_SCENARIO`).
- **Suíte controlada `WAVE4_FLASH_SUITE` (servidor CS2 real, NO_ALL_V4):** **`3/4` (`75.0%`) `PASS`** em `reports/melhorias_pro/melhoria_pro_v3/wave4_1_residual_closure/controlled/wave4_flash_suite_report.json` (`13770` bytes, SHA-256 `ed335d335b481828e795655e3a224c21120c1dc90d576207c89dd649ad8a670b`, natureza: `CONTROLLED_SERVER_SCENARIO`).

## 7. W4F1/W4F2/W4F3

- **Classificação do Item 1:** **`FIXED_PARTIALLY_VALIDATED`**
- **Evidência controlada (`CONTROLLED_SERVER_SCENARIO`):**
  - `W4F1_CtRetakeFlash_ExposedOpenLos_Rejected`: **`PASS`** (`enq=False`, `rej=FLASH_THROWER_EXPOSED_OPEN_LOS`, `wallOccluded=False`).
  - `W4F2_CtRetakeFlash_FromCoverBehindWall_ApprovedAndSafe`: **`FAIL` apenas pelo ângulo de giro** — `threw=True`, `det=True`, `warnAt=24.328`, `wallOccluded=True`, `alliesBlinded=0`, `nonThrowerBlinded=0`, `throwerBlind=0.00s`, `maxAllyBlind=0.00s`, `pfn=False`, `enemiesBlinded=0`, `class=NO_TACTICAL_GAIN`, **`antiFlashTurn=False` (`anti_flash_yaw_delta_deg=49.8° < 60.0°`)**. Antes do giro suave em `MovementArbitrator`, `throwerBlind` atingiu `0.85–0.88s` (`pfn=True`); após a correção caiu para **`0.00s`**, porém o delta observado no momento da detonação ficou em `49.8°` (limiar `60.0°` não foi relaxado).
  - `W4F3_CtRetakeFlash_EnemyVisiblePreemption_CombatsInsteadOfBlind`: **`PASS`** (`enemyVis=True`, `enq=False`, `rej=COMBAT_INTERRUPTION:EnemyVisibleBeforeThrow`, `replaying=False`).
  - `W4F4_TrExecuteUtility_HeAndMolotovToEnemyHolds`: **`PASS`** (`HE_STAGE=Completed, threw=True`, `MOL_REJECTED:CONTEXTUAL_THROW_WALL_OBSTRUCTION`).
- **Evidência orgânica (`REAL`, `reports/melhorias_pro/melhoria_pro_v3/wave4_1_residual_closure/match_mr12/flash_safety_contextual_audit.json`, SHA-256 `7d70886817ba743d3df5cc6d29519fda684260b915e7ec309d2aa4d1fbd03a07`):** `organic_flash_contextual_count=0`, `0` aliados cegados (`max_ally_blind=0.00s`), `0` falsos negativos (`INSUFFICIENT_EVIDENCE` orgânica).

## 8. Smoke TR B

- **Classificação do Item 2:** **`FIXED_AND_VALIDATED`** (`CONTROLLED_VALIDATED` + `ORGANIC_VALIDATED`)
- **Diagnóstico espacial confirmado:** `tr_b_market_smoke_from_apps` (`de_mirage_lineups.json`, intacto) está em `(-2104.0, -544.0, -164.0)` (NavArea `1868`, sul do Mercado), `navDist=3452u` (`eta=18.9s > 14.5s`) a partir de B Apps.
- **Evidência controlada (`W41_SmokeTrB_FromApps_SelectedThrownDetonated`, `CONTROLLED_SERVER_SCENARIO`):** **`PASS`** — Fase 1 rejeitou legitimamente de B Apps (`ETA_EXCEEDS_PLAY_DEADLINE: eta=18.9s > dl=14.5s, nav=3452u`); Fase 2 (aproximação navegável área `1405`) atingiu `arr=True`, `err2D=21.2u`, `threw=True`, `det=True`, `eff=True`.
- **Evidência orgânica (`REAL`, `utility_task_audit_20261227_114759.json`, SHA-256 `9ecf30a0ba69815543f1fd7ad401775d42e48a0b005fd888448546c8b47ab14a`):** **`8` selecionadas -> `4/8 (50.0%)` lançadas -> `4/4 (100.0%)` detonadas -> `4/4 (100.0%)` `TacticalEffectVerified`** (vs **`0/28` (`0.0%`)** na Onda 4!). As `4` não lançadas foram cancelamentos legítimos (`3` `EnemyVisibleBeforeThrow`, `1` `BombObjective:NavPriority`). Comparativo: `tr_a_ct_smoke_from_ramp_staging` teve `21` selecionadas (`4/21` lançadas, `4/4` det/eff), demonstrando equilíbrio real A/B (`4` vs `4` smokes efetivas).

## 9. Molotov ofensiva

- **Classificação do Item 3:** **`FIXED_AND_VALIDATED`** (`CONTROLLED_VALIDATED` + `ORGANIC_VALIDATED`)
- **Evidência controlada (`W41_TrMolotov_ExecuteA_And_B`, `CONTROLLED_SERVER_SCENARIO`):** **`PASS`** — A (`(-120,-1660,-168)` -> `escada_a`) `threw=True, det=True`; B (`(-1888,250.5,-160)` -> `b_van`) `threw=True, det=True`.
- **Evidência orgânica (`REAL`, `utility_task_audit_20261227_114759.json`):**
  - `TrExecuteMolotov`: **`6` selecionadas -> `5/6 (83.3%)` lançadas -> `5/5 (100.0%)` detonadas** (`1` cancelamento legítimo `EnemyVisibleBeforeThrow`; vs `0` na Onda 4).
  - `TrExecuteHE`: **`7` selecionadas -> `7/7 (100.0%)` lançadas -> `7/7 (100.0%)` detonadas -> `4/7 (57.1%)` `TacticalEffectVerified`**.
  - `TrPostPlantMolotovDeny`: **`1/1` lançada e detonada**.

## 10. MID_CONTROL

- **Classificação do Item 4:** **`FIXED_PARTIALLY_VALIDATED`**
- **Evidência controlada (`W41_MidControl_ArrivalAndAuthorizedRotation`, `CONTROLLED_SERVER_SCENARIO` + `PURE_UNIT_CHECK` na asserção de preempção):** **`PASS`** — `midSlot=5`, `arrived=True`, `dist2D=71.3u <= 72.0u`, `elapsed=13.02s`, `rotOk=True`, `rotCount=2`, `reason=CONFIRMED_PRESSURE_A`, `losses=0->0`, `traceWritten=474`, `preVis[PURE_UNIT_CHECK]=True/False`.
- **Evidência orgânica (`REAL`, `positioning_v4_authority_audit_20261227_114759.json`, SHA-256 `9b094c183ce8af4c79991f1d17c561e1e36e1e90e94a7ee39c9cb03ef15145a2`):** `MID_CONTROL` teve `n = 2` (`0/2` chegadas completas, ambos `COMBAT_INTERRUPTION`, `p50_min_dist_2d=786.9u` — preempção legítima em duelo). Demais papéis CT orgânicos: `A_ANCHOR 18/18 (100.0%, 36.3u)`, `B_ANCHOR 18/18 (100.0%, 69.6u)`, `CONNECTOR_ROTATOR 15/16 (93.8%, 25.8u)`, `FLEX_ROTATOR 14/18 (77.8%, 24.7u)`, `SUPPORT 2/2 (100.0%, 25.7u)`, `WINDOW_CONTROL 8/16 (50.0%, 12.516s, 5 AUTHORIZED_REPOSITION, 3 COMBAT_INTERRUPTION)`. `zero_dt_arrivals = 0`.

## 11. Split B R04/R18

- **Classificação do Item 5:** **`FIXED_PARTIALLY_VALIDATED`**
- **Evidência controlada (`CONTROLLED_SERVER_SCENARIO`):**
  - `W41_SplitB_R04_BuddyAndTransitUnstuck`: **`PASS`** (`maxDisp2D=101.1u`, `elapsed=0.95s`).
  - `W41_SplitB_R18_BombB_EnterTriggerAndPlant`: **`PASS`** (`inZone=True`, `enterAt=8.11s`, `arming=True`, `hasC4=True`, `pos=(-2043,330,-160)`, `navGoal=(-1850,300,-160)`). Bounds reais de Mirage capturados: `A:[-616..-264,-2328..-1972,z=-168]`, `B:[-2216..-1880,72..440,z=-151]`.
- **Evidência orgânica (`REAL`):** `TargetSaved` caiu para **`1/22 (4.5%)`** (R17, Fake A -> B, `Vex` em Catwalk `(-1104,-56)`), contra `2/20 (10.0%)` na Onda 4 e `7/24 (29.2%)` na Onda 3. `C4_IN_ZONE=11`, `ACTIVE_PLANT_HOLD=9`, `PLANT_CONFIRMED=5` (`4` `BombDefused`, `1` `TargetBombed`). O round `4` (`Split B pelo Meio/Catwalk e Tapete`) teve **`has_in_zone=True`, `has_active_plant_hold=True`, `plant_confirmed=True`**. Nota honesta: `tr_unrecovered_stuck=2` (rounds `3` e `12`, `V4_RECOVERY_BUDGET_EXHAUSTED`, mesmo valor da Onda 3; Onda 4 teve `0`).

## 12. JSONL por sessão

- **Classificação do Item 6:** **`FIXED_AND_VALIDATED`** (`CONTROLLED_VALIDATED` + `ORGANIC_VALIDATED`)
- **Evidência controlada (`W41_JsonlRotation_TwoSessions`):** **`PASS`** (`[DIRECT_LOGGER_ROTATION_TEST]`, `distinct=True`, `bad=0`, `tmpDir` limpo em `finally`).
- **Evidência orgânica (`REAL`, sessão `match_20261227_111838`, `wave4_1_match_audit.json`):**
  - `reports/melhorias_pro/melhoria_pro_v3/wave4_1_residual_closure/match_mr12/positioning_v4_tick_trace_match_20261227_111838.jsonl`: `7730344` bytes, `7349` linhas, `has_bom=false`, `invalid_json_lines=0` (`8df915c288afe7cb25b8ced482eed65a2bda703ee2767251b42d3c62bddc0d50`).
  - `reports/melhorias_pro/melhoria_pro_v3/wave4_1_residual_closure/match_mr12/positioning_v4_full_route_events_match_20261227_111838.jsonl`: `30643` bytes, `79` linhas, `has_bom=false`, `invalid_json_lines=0` (`2957dbac53705fe3a45b3467dc3c81b46d7aaff9b63a6b214bbc450a6d84cc1d`).
  - `reports/melhorias_pro/melhoria_pro_v3/wave4_1_residual_closure/match_mr12/positioning_v4_ct_tick_trace_match_20261227_111838.jsonl`: `7002609` bytes, `7815` linhas, `has_bom=false`, `invalid_json_lines=0` (`963bb8e011a999be4569a2d808ed8ac30132a56e24b2fa81b6d69e24a8a49361`).
  - `reports/melhorias_pro/melhoria_pro_v3/wave4_1_residual_closure/match_mr12/positioning_v4_ct_full_team_events_match_20261227_111838.jsonl`: `58381` bytes, `79` linhas, `has_bom=false`, `invalid_json_lines=0` (`5a31534027488ef11b1cb5ff05123f8e1fbddb3740895d602b4339085b6a2111`).
  - **Zero perda/overflow/erro:** `tr_trace_overflow=0`, `tr_trace_errors=0`, `ct_trace_overflow=0`, `ct_trace_errors=0` (`15322/15322` linhas válidas, `100.0%`).
  - **Preservação de histórico prévio:** `50/55 (90.9%)` arquivos `.jsonl` pré-existentes mantidos byte a byte idênticos. Os `5/55` mutados são estritamente logs legados de nome fixo pré-Onda 4.1 (`diagnostic_replay_events.jsonl`, `opening_assignment_lifecycle.jsonl`, `positioning_one_bot_canary.jsonl`, `positioning_v3_ct_single_authority.jsonl`, `shadow_route_suggestions.jsonl`); nenhum arquivo rotacionado V4 anterior foi alterado.

## 13. Log IGL

- **Classificação do Item 7:** **`FIXED_AND_VALIDATED`** (`CONTROLLED_VALIDATED` + `ORGANIC_VALIDATED`)
- **Evidência orgânica (`REAL`, `wave4_1_match_audit.json`):** `v4_ct_committed_count=19`, `v4_ct_deferred_count=4`, `v4_ct_rotation_executed_count=5`, **`spurious_ct_standard_212_count=0 (0/4)`**.
- **Os 4 logs reais emitidos:**
  - `round=6`: `CHEESE_SMOKE_PUSH_SURPRISE`
  - `round=13`: `CT_ECO_STACK_GAMBLE_B`
  - `round=14`: `CT_ECO_STACK_GAMBLE_A`
  - `round=21`: `CT_MID_AGGRESSIVE_DOMINANCE`

## 14. Utilitárias CT

- **Classificação do Item 8:** **`FIXED_PARTIALLY_VALIDATED`**
- **Evidência controlada (`W41_CtDefensiveUtility_Categories`, `SYNTHETIC_CUE_INJECTION` + pipeline real):** **`PASS`** (`probed=True`, `cp=caverna`, `level=ProbablePressure`, `estSrc=2`, `hasUtilSound=True`, `action=ContainSingleUtility`, `shouldThrow=True`, `all4Cats=True`).
- **Evidência orgânica (`REAL`, `utility_task_audit_20261227_114759.json` e `ct_audio_defense_audit_20261227_114759.json`, SHA-256 `aef0fe9deeeec7ffda5d65c1790d4cd1cdfe4c392bbe8cc65a08dc6cf54e9d15`):**
  - `81` tasks CT (`79` smoke, `1` molotov, `1` hegrenade), **`33/81 (40.7%)` lançadas**, **`31/33 (93.9%)` detonadas**, **`31/31 (100.0%)` `TacticalEffectVerified`**.
  - Resumo canônico de 7 estados (`ct_defensive_utility_categories`):
    - `smoke`: `TACTICAL_EFFECT_VERIFIED` (`79` sel, `33` thrown, `31` det, `31` eff)
    - `molotov`: `SELECTED` (`1` sel, cancelada por `EnemyVisibleBeforeThrow`)
    - `hegrenade`: `SELECTED` (`1` sel, cancelada por `PlayerHurtDuringThrow`)
    - `flashbang`: `BLOCKED_BY_SAFETY` (`0` sel, `10` bloqueios de segurança)
  - `ct_audio_defense_records = 103` (`WeaponFire: 101`, `Footstep: 2`, `hidden_enemy_coordinates_exposed=false`). **Ressalva honesta:** `0/103` registros `GrenadeDetonation` no `ct_audio_defense_audit` orgânico desta partida.

## 15. Partida MR12

- **Natureza:** `REAL` (não-scriptada, `de_mirage`, `10` bots, `64 Hz`, `MLMOVE ON`, `PositioningV4 CT+TR ON`, economia real, sem teleporte, sem inventário artificial, `ai_competitive.cfg` original).
- **Log bruto:** `reports/melhorias_pro/melhoria_pro_v3/wave4_1_residual_closure/match_mr12/debug_match_20261227_081911.md` (`1282653` bytes, SHA-256 `f22146ed3fcdc1ffd8baa32852d484d008de6ca03578fc405f625dffc67079f9`)
- **Manifesto de artefatos (`25` arquivos):** `reports/melhorias_pro/melhoria_pro_v3/wave4_1_residual_closure/match_mr12/artifacts_manifest.json` (`14875` bytes, SHA-256 `9cf920012730d378035eddb8177b924f0e31d194dadef0b68a60a3b908a174b5`)
- **Nota transparente de encerramento:** Match 1 encerrou naturalmente em **`CT 0 x 13 TR`** (`[FIM_PARTIDA]`, `13` rounds oficiais, `tick=64451`, `weap_sup=0`). Como `match_completed.flag` não foi encontrado na pasta de monitoramento, o servidor reiniciou para Match 2 (`GameCommencing`, `9` rounds selados adicionais `CT 4 x 5 TR`), totalizando **`22` rounds selados** (`CT 4 x 18 TR` acumulado; `CounterTerrorist=16`, `Terrorist=6`; `CTsWin=11`, `TerroristsWin=5`, `BombDefused=4`, `TargetBombed=1`, `TargetSaved=1`; `0` exceções em MD e stdout).
- **Nota de métricas:** os `22` rounds reais superam uma partida MR12 típica; `official_rounds=23` no parser conta `22` rounds selados mais o cabeçalho ativo no momento da parada do servidor.

## 16. Regressões

- **Autoridade e estado (Ondas 1–4):**
  - `weap_sup`: **`0/50826 (0.0%)` no Match 1 (`rounds 1..13`)**; **`1/88131 (0.001%)` no round 22 (Match 2)** — anomalia pontual registrada com transparência.
  - `own_double = 0`, `ct_dual_owner_ticks = 0`, `ct_concurrent_authority_ticks = 0`, `ct_cleanup_failures = 0`, `ct_active_leases_remaining = 0`, `tr_active_leases_remaining = 0`.
  - `TAC-05`: `23/23` IDs únicos CT e `23/23` IDs únicos TR (`dup=[]`).
  - Física: `stuck_replay_detected_count = 0`, `physical_inconsistency_count = 0`, `max_origin_drift_units = 0.02u`.
- **MLMOVE (`mlmove_audit_on_20261227_114759.json`, SHA-256 `cb039df3681648431e25fe018f069967a93e767f394c18989e177ed3c8e94f6a`; `mlmove_latency_audit.json`, SHA-256 `abc4c1243304e7f5f95358eb315888b24c959065a83a857a8c0fb338edc7c42f`):** **`27829/27829 (100.0%)` inferências válidas**, `16 Hz`, `0` NaN/Inf entrada/saída, `p50=2.747ms`, `p95=2.891ms`, `p99=2.989ms`, `max=3.823ms`, `0` spikes `>10ms`.
- **Performance vs Onda 4 (`server_tick_latency_audit.json`, SHA-256 `b165c9b736da9fafa99629e0184910cd928589518e306cbd0cd661e4f8500344`; `csbot_component_latency_audit.json`, SHA-256 `2d7d74fbcf5fb3e43f3e6a2d7a6565b15051a64e94b4cea89f92d74bb19c9f18`):**

| Métrica | Onda 4 (`20` rounds) | Onda 4.1 (`111345` ticks) | Delta |
|---|---:|---:|---:|
| Tickrate efetivo (Hz) | `63.85` | `63.83` | `-0.02 Hz` |
| `OnTick_Total` P95 / P99 (ms) | `7.3283 / 8.0091` | `7.1120 / 7.9983` | `-2.95% / -0.13%` |
| `MovementArbitrator` P95 / P99 (ms) | `1.4637 / 1.7397` | `1.5180 / 1.8186` | `+3.71% / +4.54%` |
| `PositioningV4_TR` P95 / P99 (ms) | `0.3889 / 0.4526` | `0.3889 / 0.4443` | `0.00% / -1.83%` |
| `PositioningV4_CT` P95 / P99 (ms) | `0.7643 / 0.9187` | `0.8072 / 0.9186` | `+5.61% / -0.01%` |
| `GC Gen0 / 1k ticks` | `50.97` | `51.54` | `+1.12%` |
| Spikes plugin `>20ms` | `0/128 (0.0%)` | `0/128 (0.0%)` | `0` |

- **Nota de integridade dos dados:** `audit_wave4_1_match.py` (`3facf0e2b72b8b88ed312cb6514d3f68c05b63b72ebf3a8ada74eb8d47ba8bb3`) reportou `mlmove_inferences: null` por ler uma chave legada; o valor exato `total_onnx_inferences = 27829` acima foi conferido diretamente em `mlmove_audit_on_20261227_114759.json`.

## 17. Riscos residuais

1. **`W4F2` `antiFlashTurn=False` (`49.8° < 60.0°`):** embora o giro suave tenha eliminado `throwerBlind` (`0.88s -> 0.00s`, `alliesBlinded=0`, `pfn=False`), o ângulo medido na detonação ficou abaixo de `60.0°`; ademais `organic_flash_contextual_count=0` nesta partida.
2. **Alinhamento nominal/espacial de `tr_b_market_smoke_from_apps`:** apesar do sucesso orgânico (`8` sel, `4/4` eff), o StandSpot protegido em `(-2104, -544, -164)` fica no sul do Mercado, não em B Apps. Uma smoke lançada diretamente de B Apps exigiria autorização explícita sob Regra 06 para editar `de_mirage_lineups.json`.
3. **`weap_sup=1` no round 22 (`1/88131` queries):** investigar qual writer isolado gerou a única supressão do Match 2 (Match 1 teve `0`).
4. **`tr_unrecovered_stuck=2` (rounds `3` e `12`):** mesma ordem de grandeza da Onda 3 (`2`), apesar de `R04`/`R18` terem passado nos cenários controlados e `TargetSaved` ter caído para `1/22 (4.5%)`.
5. **Ausência orgânica de `GrenadeDetonation` em `ct_audio_defense_audit`:** os `103` registros da partida foram `WeaponFire` (`101`) e `Footstep` (`2`), possivelmente por alcance de `1100u` ou precedência de eventos.
6. **Débitos arquiteturais mantidos (Onda 5, fora de escopo):** `AUTH-04`, `MAP-02..07`, `ARQ-01..03`, `MOD-01..03`, `PERF-09`, além dos `5` logs legados não-V4 append-only de nome fixo e `match_completed.flag` na transição entre partidas consecutivas.

## 18. Tracker atualizado

`CsBot_Master_Issues_Tracker.md` foi atualizado preservando integralmente os 19 pontos mestres originais e o histórico das Ondas 1–4, adicionando a Seção 4 com o registro da Onda 4.1 e separando `IMPLEMENTED`, `AUTOMATED_VALIDATED`, `CONTROLLED_VALIDATED`, `ORGANIC_VALIDATED`, `PARTIALLY_VALIDATED`, `RESIDUAL_OPEN` e `HUMAN_HOMOLOGATED = NENHUM`. As pendências `AUTH-04`, `MAP-02..07`, `ARQ-01..03`, `MOD-01..03`, `PERF-09` permanecem abertas.

## 19. Veredito

**Veredito canônico: `WAVE4_1_PARTIAL`** (`AGENT_REVIEWED`, **sem** `APPROVED_BY_USER`).

- **`FIXED_AND_VALIDATED` (`4/8`):** Item 2 (`Smoke TR B`: `8` sel / `4` eff orgânicos), Item 3 (`TrExecuteMolotov`: `6` sel / `5` det + `TrExecuteHE`: `7/7` det), Item 6 (`MOV-01` JSONL por sessão: `15322/15322` linhas válidas, zero BOM/overflow/erro), Item 7 (`TAC-06` log IGL: `0/4` `:CT_STANDARD_212` espúrios).
- **`FIXED_PARTIALLY_VALIDATED` (`4/8`):** Item 1 (`W4F1/W4F3/W4F4 PASS`, `W4F2` `0.00s` blind / `49.8° < 60°` / `0` orgânicas), Item 4 (`MID_CONTROL` controlado `71.3u` / orgânico `n=2` `COMBAT_INTERRUPTION`), Item 5 (`Split B R04/R18` controlados `PASS`, `TargetSaved=1/22`, porém `tr_unrecovered_stuck=2`), Item 8 (CT 7-state categories e `31` eff orgânicos, mas `0` `GrenadeDetonation` no audit de áudio CT).
- **`NO_FIX_JUSTIFIED` (`0/8`)** e **`BLOCKED_WITH_EVIDENCE` (`0/8`)**.
- **Regressão:** `15/15` artefatos protegidos/anteriores intactos, `173/173` unitários `PASS`, `24/24` `FUNCTIONAL_GAPS` `PASS`, `7/7` `WAVE4_1_RESIDUAL_SUITE` `PASS`, `0` exceções, `63.83 Hz`, `MLMOVE 27829/27829` válidos.
- **Parada obrigatória (Regra 08):** nenhuma ação da Onda 5 foi iniciada. Aguarda decisão e aprovação explícita do usuário humano.
