# CsBot — Onda 4.2: Fechamento Funcional dos Residuais Táticos

## 1. Cabeçalho, Escopo, Classificação e Veredito Canônico

- **Data:** `2026-12-27`
- **Onda:** `Onda 4.2 — Fechamento Funcional dos Residuais Táticos` (sem iniciar a Onda 5 arquitetural)
- **Rótulo de revisão:** `AGENT_REVIEWED`
- **Declaração de revisão humana (Regra 05):** `APPROVED_BY_USER = FALSE` (`HUMAN_HOMOLOGATED = NENHUM`). Nenhuma aprovação, inspeção manual ou captura humana em jogo foi reivindicada.
- **Veredito canônico:** **`WAVE4_2_PARTIAL`**
- **Justificativa sintética do veredito:** Todos os 4 gates controlados passaram com `100%` (`12/12` `WAVE4_2_FUNCTIONAL_SUITE`, `4/4` x2 `WAVE4_FLASH_SUITE` com repetibilidade bit-exata em `W4F2`, `24/24` `FUNCTIONAL_GAPS`), além de `228/228` testes xUnit, `10/10` testes Python, `16/16` artefatos protegidos/anteriores intactos, paridade local/servidor da DLL, `MLMOVE 28389/28389` (`0` NaN/Inf), `GrenadeDetonation` orgânico (`7` eventos, `15` diagnósticos, `0` vazamento de coordenada), `AUTH-03` (`weap_sup=1` auditável, `ct_suppressed=0`), `CT V4` (`17` commits, `0` dual-owner) e latência inferior à Onda 4.1 (`OnTick P99 7.7609 ms vs 7.9983 ms`, `Arb P99 1.5412 ms vs 1.8186 ms`). O veredito permanece `PARTIAL` (e não `AUTOMATED_PASS`) por três residuais objetivos da partida MR12: (a) `TIMEOUT` do runner em `1803.26s` em `CT 12 x 9 TR` sem alcançar `match_completed.flag` orgânico (`gate5=false`); (b) `tr_unrecovered_stuck_count=5` em portais distintos dos antigos R03/R12 (`gate7=false`); e (c) `5` streams JSONL legados append-only não-rotacionados que cresceram fora da rotação V4 (`101/106` preservados no total, `90/90` legados V4 rotacionados intactos; `gate9=false`).
- **Natureza dos dados:** `REAL` (telemetria real do servidor CS2 dedicado, `de_mirage`, MR12 não-scriptado) e `CONTROLLED_SERVER_SCENARIO` (suítes controladas no servidor CS2 real, explicitamente diferenciadas em cada seção).

---

## 2. Baseline, Backup Regra 06 e Integridade dos 16 Artefatos Protegidos e Anteriores

- **Baseline de entrada (Onda 4.1):** `CsBot_Onda4_1_Fechamento_Residual.md` (`8aa3c014ae226b7f55f028f46921e0598392d34c7bc3a28889610d148532a233`, `WAVE4_1_PARTIAL`).
- **Backup imutável pré-alteração (Regra 06):** `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/backups/CsBotManager.wave4_1_baseline.dll` (`25b3f1f97665eec26a7df9ada3040599e05ee54a8ac7d4af1aa08a95ea9a865a`, `5306368` bytes).
- **Manifest de baseline:** `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/baseline_manifest.json` (`9eef4a419bae982a2324141adfa7ab17449f44e4b13ce243b8964b7ed20f6ea5`, `5348` bytes).
- **DLL Release final validada e implantada:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` (`0bbc55e945e738bbd3db31687cce840f99014507fb84e5976fd6efdc1495e7d2`, `5394944` bytes, `DEPLOY_PARITY=True`).
- **Verificação dos 16/16 artefatos protegidos/anteriores (`16/16 = 100.0%` intactos; caminhos externos registrados em `baseline_manifest.json`):**

| Artefato | Referência relativa / lógica | SHA-256 completo (64 hex) | Status |
|---|---|---|---|
| `BotController.dll` | binário nativo protegido (`baseline_manifest.json`) | `c957e7cdec12a0e8ee20cb45c18bd1f16d2dfeebf5b5f2324a3adbfabb314756` | `INTACT` |
| `BotControllerApi.dll` | binário gerenciado protegido (`baseline_manifest.json`) | `d0fe3c696654de54c4bb31341cf7e02c6414108e97295ed99e9663fc653f7849` | `INTACT` |
| `BotControllerImpl.dll` | binário gerenciado protegido (`baseline_manifest.json`) | `3e5cea0532c30b416bb23626b111b22ffdbf63ed251decf7bc91c5705b83b1e2` | `INTACT` |
| `mlmove_de_mirage.onnx` | modelo ONNX protegido (`baseline_manifest.json`) | `6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522` | `INTACT` |
| `cs2_flash_ballistics.json` | `src/CsBotManager/MapProfiles/cs2_flash_ballistics.json` | `155702d6988a98e7e80c8be085025cbbfc1ea7751cb76e334451e0b58727f879` | `INTACT` |
| `de_mirage_lineups.json` | `src/CsBotManager/MapProfiles/de_mirage_lineups.json` | `36304c43fcb11d972b6492d552235f219698c3dab7b88f1427379cd16bc9cd52` | `INTACT` |
| `de_mirage.json` | `src/CsBotManager/MapProfiles/de_mirage.json` | `6a14ddadb15850b568e556c0d96b7d1f4d0f32b3cdedcbf1f4d6b855c247a097` | `INTACT` |
| `BotAimImprover.dll` | binário nativo protegido (`baseline_manifest.json`) | `2bf55530fb85ff7ad5c6750fb7984309f4e0e6f0e6b09c9963eb0409d5077cd6` | `INTACT` |
| `server.dll` | binário engine CS2 protegido (`baseline_manifest.json`) | `c30c577958c46dacb8558a0187494e40ad1e1131b0b77ea561de143e12a98026` | `INTACT` |
| `ai_competitive.cfg` | configuração servidor protegida (`baseline_manifest.json`) | `dd5842f17c5a484aa7714a1802b6e4dd61575c45678b162d4252ec03c4419b9e` | `INTACT` |
| `CsBot_Auditoria_Tatica_Arquitetural.md` | `CsBot_Auditoria_Tatica_Arquitetural.md` | `ce2ed92058057722f188e4d9e26217567ebcb413d8ac87af7d3c7b19a12253d6` | `INTACT` |
| `CsBot_Onda1_Correcao_Autoridade_Integridade.md` | `CsBot_Onda1_Correcao_Autoridade_Integridade.md` | `b794bbc9e52425b2d5f456046877cae556ca1d51d2000fa300c9cf39ae1c9198` | `INTACT` |
| `CsBot_Onda2_Performance_Equivalencia.md` | `CsBot_Onda2_Performance_Equivalencia.md` | `9ed2785a7044f8b9bb68753c9dbd2fdabf52d55fb6e7ae5798dd3cd022ff72e5` | `INTACT` |
| `CsBot_Onda3_Performance_Autoridade.md` | `CsBot_Onda3_Performance_Autoridade.md` | `0ec92fead0361f6d57ec7a2691817ed940bbea6a65d94fe7a5da134dc645babb` | `INTACT` |
| `CsBot_Onda4_Inteligencia_Tatica.md` | `CsBot_Onda4_Inteligencia_Tatica.md` | `cbfad91ca4b342c3fa998fb3af3475471a656529462da05ae1073f83e0b1de3d` | `INTACT` |
| `CsBot_Onda4_1_Fechamento_Residual.md` | `CsBot_Onda4_1_Fechamento_Residual.md` | `8aa3c014ae226b7f55f028f46921e0598392d34c7bc3a28889610d148532a233` | `INTACT` |

---

## 3. Diagnóstico Causal e Correção — Item 1 (`W4F2` / `AntiFlashTurnAway`)

- **Defeito original (Onda 4.1):** em `W4F2_CtRetakeFlash_FromCoverBehindWall_ApprovedAndSafe`, o giro do lançador ficou em `49.8° < 60.0°`.
- **Causa-raiz dupla comprovada:**
  1. `BotLocomotionDriver` (Etapa C) iterava apenas sobre `_botStates`, ignorando slots fora de `_botStates` que possuíam `AntiFlashLookOverride` ativo ou intents coletados.
  2. Mesmo após corrigir Etapa C (atingindo `afSteps=104`, `afPre=False`), 3 execuções consecutivas oscilaram (`168.1°` -> `137.7°` -> `58.6°`, `throwerBlind=0.83s`) porque `MovementArbitrator` alterava `pawn.Teleport(EyeAngles)` e `bot.LookAtSpot` sem inibir `CCSBot::UpdateLookingAround` (`bot.InhibitLookAroundTimestamp`) e sem sincronizar `bot.LookYaw`, `bot.LookPitch`, `bot.LookYawVel` e `bot.LookPitchVel`.
- **Correção aplicada (sem relaxar `delta >= 60.0°` nem `0.75s`):**
  - `src/CsBotManager/MovementArbitrator.cs`: adicionado `AntiFlashDiagSnapshot`, `CopySlotsWithCollectingIntentsOrAntiFlashInto`, `ApplyStandaloneAntiFlashLookIfEligible`, leitura de preempção/motivo e sincronização de `InhibitLookAroundTimestamp`/`LookYaw`/`LookPitch`/`LookYawVel`/`LookPitchVel` (com reset imediato em preempção por combate/C4/defuse).
  - `src/CsBotManager/BotLocomotionDriver.cs`: reuso zero-alloc de `_arbSlotsTickBuffer` na Etapa C e propagação de `preemptReason`/`winningWriter` nos 4 pontos `ClearAntiFlashLookOverride`.
  - `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs`: leitura do diagnóstico anti-flash antes de `ClearAntiFlashLookByTask`.
  - `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.Wave4ContextualFlash.cs`: telemetria detalhada em `W4F2` e estabilização de posição inicial em `W4F3` (`(-604.5, -1780.0, -173.3)`, área `1488`).
- **Evidência controlada (`CONTROLLED_SERVER_SCENARIO`, repetibilidade 2x bit-exata):**
  - Run 1 (`reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/controlled/wave4_flash_suite_run1_report.json`): `threw=True det=True warnAt=24.328 popAt=27.59375 yawT=30 yawD=-155.4 yawDelta=174.6 afSteps=104 afPre=False afWin=TacticalNavigation:HoldStop(AntiFlashTurnAway) alliesBlinded=1 nonThrowerBlinded=0 throwerBlind=0.24s maxAllyBlind=0.24s antiFlashTurn=True wallOccluded=True pfn=False`.
  - Run 2 (`reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/controlled/wave4_flash_suite_report.json`): resultado **idêntico** até a casa decimal (`yawDelta=174.6°`, `afSteps=104`, `throwerBlind=0.24s`, `nonThrowerBlinded=0`, `pfn=False`).
- **Evidência orgânica (`REAL`, MR12):** `0` flashes contextuais aprovadas organicamente; `2/2` avaliações `FlashSafetyPolicy` bloqueadas com segurança (`FLASH_SELF_BLIND_RISK: 1`, `FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE: 1`), `false_negatives_total = 0`, `organic_max_ally_blind_s = 0.0`.

---

## 4. Diagnóstico Causal e Correção — Item 2 (`MOV-01`: Recuperações TR V4)

- **Defeito original (Onda 4.1):** `tr_unrecovered_stuck = 2` (`R03` em `709->747` e `R12` em `641->541`, ambos `V4_RECOVERY_BUDGET_EXHAUSTED`).
- **Causa-raiz e correção (preservando `MaxRecoveriesPerPhase=1`, `MaxRecoveriesGlobal=2`):**
  - `src/CsBotManager/PositioningV4/PositioningV4CorridorSteeringController.cs`: `SelectTopologicalRecoveryNode` passou a validar candidatos laterais `{40.0, 24.0} x {prefSign, -prefSign}` via `nav.ProjectPoint(..., 32.0f)` exigindo área em `areas[idx..idx+2]` e produto escalar `>= -4.0` antes de aceitar.
  - `src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs`: limpeza de `ActiveRecoveryUntilTick`/`ActiveRecoveryStrategy` em `topoProgressed` e `OPENING_TRANSIT -> STAGING_APPROACH`; guarda `ShouldAuthorizeRecoveryStepUpJump` bloqueando salto em descida (`dz < -8.0f`) ou alta velocidade; aperto do step-up normal (`stepDisp < 0.65 && speed2D < 45.0`).
- **Evidência controlada (`WAVE4_2_FUNCTIONAL_SUITE`, `CONTROLLED_SERVER_SCENARIO`):**
  - `W42_MOV01_R03_TSpawn709To747_RecoveryAndProgress`: **`PASS`** (`navIdx=0->2`, `curArea=747`, `pos=(1213,-247,-165)`, `unrecDelta=0`).
  - `W42_MOV01_R12_TSpawnToBApps_Ramp641To541_NoSpuriousJump`: **`PASS`** (`navIdx=0->2`, `curArea=637`, `posZ=-245.3`, `sawRamp=True`, `recCleared=True`, `unrecDelta=0`).
- **Evidência orgânica (`REAL`, MR12 — `21` rounds):** `tr_plans_committed=21`, `tr_plans_completed=7`, `tr_plans_cancelled=14`, `0` recorrência dos antigos `R03 (709->747)` ou `R12 (641->541)`. Porém ocorreram **`5` novos episódios fail-closed `V4_RECOVERY_BUDGET_EXHAUSTED`** (`cleanup_completed=true`, `suppression_leases_remaining=0`, `0` crashes), registrados em `positioning_v4_full_route_events_match_20261227_131755.jsonl` e `positioning_v4_tick_trace_match_20261227_131755.jsonl`:

| Round | Tick | Plan ID | Slot | Fase | Área | Portal | Posição `[x, y, z]` | Cleanup |
|---|---|---|---|---|---|---|---|---|
| R01 | `3326` | `v4_r1_B_EXECUTE_s7_9` | `9` | `FINAL_APPROACH_V3` | `389` | `389->504` | `[-690.8, 568, -23.3]` | `true` (`leases=0`) |
| R05 | `24744` | `v4_r5_B_EXECUTE_s6_7` | `6` | `STAGING_APPROACH` | `611` | `611->693` | `[-914.8, 567.4, -23.1]` | `true` (`leases=0`) |
| R06 | `26905` | `v4_r6_B_EXECUTE_s1_9` | `1` | `OPENING_TRANSIT` | `541` | `541->540` | `[773.3, 599.7, -163.5]` | `true` (`leases=0`) |
| R15 | `82459` | `v4_r15_A_EXECUTE_s2_5` | `5` | `STAGING_APPROACH` | `1140` | `1216->1133` | `[360.6, -1522.4, -140.4]` | `true` (`leases=0`) |
| R19 | `99219` | `v4_r19_A_EXECUTE_s5_8` | `5` | `OPENING_TRANSIT` | `760` | `757->981` | `[1330.6, -391.7, -107]` | `true` (`leases=0`) |

- **Status do Gate 7:** `false` (`tr_unrecovered_stuck_count = 5`).

---

## 5. Diagnóstico Causal e Correção — Item 3 (`TAC-01`: `MID_CONTROL` e `WINDOW_CONTROL`)

- **Objetivo:** cobrir cenários controlados `A..H` para `MID_CONTROL` e observar execução real do papel de Meio CT sob V4 ativo.
- **Correções de suporte/harness:** guarda explícita `CtFlagsDisabled(IsCtFullTeamActive=False)` em `src/CsBotManager/PositioningV4/CtFullTeam/CsBotManagerPlugin.PositioningV4CtFullTeam.cs`; helpers controlados `TryTriggerControlledCtV4Rotation` e `TryTriggerControlledCtV4MemberLoss`; correção da ordem de checagem de chegada em `W42_MID_A` e alinhamento geométrico das áreas `728`/`800` em `W42_MID_C` e vetor de velocidade/visão em `W42_MID_B`/`G` em `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.Wave4_2Functional.cs`.
- **Evidência controlada (`WAVE4_2_FUNCTIONAL_SUITE`, `8/8 = 100.0%`):**
  - `W42_MID_A_NoContact_ArriveAndHold`: `PASS` (`arrived=True`, `dist2D=70.2u`, `arrAt=12.92s`, `handoffDone=True`, `preemptBeforeArr=False`).
  - `W42_MID_B_VisualContactInTransit_CombatPreempt`: `PASS` (`preempted=True`, `controlled=False`).
  - `W42_MID_C_CombatNearDestination_ReactsCleanly`: `PASS` (`preempted=True`, `controlled=False`, `dist2D=41.4u`).
  - `W42_MID_D_ConfirmedPressureA_AuthorizedRotation`: `PASS` (`rotOk=True`, `rotCnt=2`, `losses=4->4`).
  - `W42_MID_E_ConfirmedPressureB_AuthorizedRotation`: `PASS` (`rotOk=True`, `rotCnt=1`, `losses=4->4`).
  - `W42_MID_F_ReinforceRequest_HandledWithAnchorGuard`: `PASS` (`rotOk=True`, `rotCnt=2`, `leasesRemaining=3`, `losses=4->4`).
  - `W42_MID_G_ReturnAfterInterruption_ResumesCoverage`: `PASS` (`preempted=True`, `resumedNav=True`, `movedAfterResume=123.6u`, `target=(-520,-1035)`).
  - `W42_MID_H_TeammateDeath_DegradedOrFallbackClean`: `PASS` (`vicControlled=False`, `decision=CONTINUE_DEGRADED_DEFENSE`, `leasesAfter=4`).
- **Evidência orgânica (`REAL`, MR12 — `17` commits CT V4, `13` completed, `4` deferred, `6` rotações):**
  - Na intenção `STANDARD_2A_1MID_2B`, o papel de Meio é rotulado `WINDOW_CONTROL` (e não `MID_CONTROL`): **`17/17` contabilizados (`0` travados/perdidos)** — `6/17 (35.3%)` `ARRIVED` (`p50_elapsed_arrival_s=12.516s`), `5/17 (29.4%)` `COMBAT_INTERRUPTION`, `6/17 (35.3%)` `AUTHORIZED_REPOSITION`.
  - Demais papéis: `A_ANCHOR 17/17 (100.0%)`, `B_ANCHOR 16/17 (94.1%, p50_min_dist=69.6u, +1 COMBAT)`, `CONNECTOR_ROTATOR 15/17 (88.2%, +2 REPOS)`, `FLEX_ROTATOR 13/17 (76.5%, +4 REPOS)`.

---

## 6. Diagnóstico Causal e Correção — Item 4 (Utilitárias CT: `GrenadeDetonation`)

- **Defeito original (Onda 4.1):** `GrenadeDetonation = 0` em `ct_audio_defense_audit` porque `de_mirage.json` possui apenas 7 chokepoints legados esparsos.
- **Correção aplicada (mantendo `audibleRange=1100.0f`, `thickOcclusionNavDistLimit=1650.0f`, `AudioDedupeWindowSeconds=0.35f` e `hidden_enemy_coordinates_exposed=false`):**
  - `src/CsBotManager/MapProfileManager.cs`: `TryResolveAudioSectorAt` (Chokepoint -> `TacticalSpot` estático `<= 420u` -> centro de `MirageSectorClassifier.Volumes`).
  - `src/CsBotManager/Tactics/MapSiteResolver.cs`: aliases `mercado b`, `market b`, `cozinha b`, `kitchen b`, `ticket / ct`, `base ct / ticket`.
  - `src/CsBotManager/Perception/PerceptionAndIntelService.cs`: separação entre `sourceOrigin` (alcance) e `storedAnchorOrigin` (âncora estática em `AudioCue.EstimatedOrigin`).
  - `src/CsBotManager/CsBotManagerPlugin.cs`: classificação causal (`EVENT_NOT_REGISTERED`, `NO_GRENADE_IN_RANGE`, `OCCLUDED`, `DEDUPLICATED`, `OVERRIDDEN_BY_OTHER_CUE`, `VALID_GRENADE_AUDIO`) e helper puro `IsThickWallAcousticOcclusion(wallOccluded, navDist, 1650.0f)` fechando o fail-open quando `wallOccluded == true && !navDist.HasValue`.
  - `src/CsBotManager/CtDefenseController.cs`: exportação de `grenade_audio_diagnostics_by_status` e `grenade_audio_records`.
- **Evidência controlada (`W42_CTAUDIO_GrenadeDetonation_8Cases`):** **`PASS` (`8/8 = 100.0%`)** — `smoke=VALID_GRENADE_AUDIO`, `he=VALID_GRENADE_AUDIO`, `flash=VALID_GRENADE_AUDIO`, `mol=VALID_GRENADE_AUDIO`, `far=NO_GRENADE_IN_RANGE`, `occ=OCCLUDED` (Underpass área `796` -> piso Mercado área `1830`, `dist3D=1003.5u`, `navDist=3286.65u > 1650u`), `sim=VALID_GRENADE_AUDIO/DEDUPLICATED`, `fakeGuard=True(noMidRot=True)`.
- **Evidência orgânica (`REAL`, MR12):** `158` registros em `ct_audio_defense_audit_20261227_134742.json` (`WeaponFire=148`, `Footstep=3`, **`GrenadeDetonation=7`**), `15` diagnósticos causais (`NO_GRENADE_IN_RANGE=5`, `OCCLUDED=3`, `VALID_GRENADE_AUDIO=4`, `OVERRIDDEN_BY_OTHER_CUE=3`), **`hidden_enemy_coordinates_exposed=false`**.

---

## 7. Diagnóstico Causal e Correção — Item 5 (`AUTH-03`: Supressão Isolada de Arma)

- **Classificação técnica:** `NO_FIX_JUSTIFIED` na lógica do `BotWeaponAuthorityGate` (a supressão é proteção legítima contra escrita externa durante lease/lock de utilitária/V4).
- **Observabilidade forense adicionada:**
  - `src/CsBotManager/BotWeaponAuthorityGate.cs`: ring buffer `_recentSuppressions` (`64` entradas) com `BotSlot`, `Tick`, `WriterId`, `Reason`, `IsCombatEmergency`, `Detail`.
  - `src/CsBotManager/CsBotManagerPlugin.cs`: `ExportWeaponAuthorityAuditJson` + campo `sup_writers=[...]` em `[AUTH_SUMMARY]`.
  - `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtFullTeamContracts.cs` e `PositioningV4CtFullTeamPlannerAndCoordinator.cs`: `suppressed_weapon_writes_count` no summary CT.
- **Evidência controlada:** `W42_AUTH03_LegitimateSuppression_And_EmergencyPreempt` **`PASS`** (`nonEmerg=False`, `emerg=True`, `supDelta=1`, `emergDelta=1`, `reason=V4_WEAPON_AUTHORITY_LEASE`, `writer=BOT_LOCOMOTION_GRENADE_WATCHDOG`).
- **Evidência orgânica (`REAL`, MR12):** `weapon_authority_audit_20261227_134742.json` materializado (`b4dd67d4cd7b3d7f9356a34740f3391ad32ec493ba0f5366af1bd41625cad9e5`), `weap_ro_queries=91006`, `weap_auth=1199`, `weap_sup=1` (`BotSlot=9`, `WriterId=BOT_LOCOMOTION_THROW_GRENADE`, `Reason=UTILITY_THROW_OR_BRAKE_LOCKED`, `IsCombatEmergency=false`), `sup_writers="BOT_LOCOMOTION_THROW_GRENADE:1"`, `ct_suppressed_weapon_writes_count=0`, `tr_suppressed_weapon_writes_count=0`.

---

## 8. Diagnóstico Causal e Correção — Item 6 (Encerramento Automático de Partidas)

- **Defeito original:** ausência de `match_completed.flag` ao final natural, permitindo início de segunda partida no mesmo processo.
- **Correção aplicada:**
  - `src/CsBotManager/CsBotManagerPlugin.cs`: `BuildMatchCompletedFlagPayload` + `FinalizeAutomatedDebugCaptureAndWriteMatchCompletedFlag` (idempotente, flush de auditorias/filas V4, escrita atômica `.tmp` + `File.Move(..., overwrite: true)` UTF-8 sem BOM).
  - `tools/run_mr12_match.py`: detecção multi-sinal (`match_completed.flag`, `[FIM_PARTIDA]` em `debug_match_*.md`, `[FIM_PARTIDA]` / `Long frame (MatchEnded)` em stdout), `flush_wait_sec=12.0`, injeção das 8 flags V4 de produção e correção pós-execução para copiar JSONs de nome fixo atualizados por `mtime >= t_start - 1.0`.
- **Evidência unitária:** `4/4` testes Python (`tests/test_mr12_runner_termination.py`) e `1/1` teste xUnit (`Item6_MatchCompletedFlagPayload_IsValidStructuredJson`) `PASS`.
- **Evidência orgânica (`REAL`, MR12):** `second_match_started=false`, `running_dedicated_after_stop=0`. Ressalva honesta: a partida atingiu `max_wait_sec=1800` (`elapsed_sec=1803.26s`) em `CT 12 x 9 TR` (`21` rounds oficiais completos em `debug_match_20261227_101801.md`; runner registrou `progress official_rounds=23` aos `1794.1s`), portanto `termination_signal=TIMEOUT`, `match_completed_flag_present=false` (`gate5=false`). Os 4 JSONs de nome fixo gravados aos `13:47:42Z` foram copiados para `match_mr12/` com `build_dll_sha256` exato (`0bbc55e9...`) e `artifacts_manifest.json` atualizado (`27` artefatos).

---

## 9. Diagnóstico Causal e Correção — Item 7 (`MLMOVE`: Parser Estrito)

- **Defeito original (Onda 4.1):** `audit_wave4_1_match.py` retornava `mlmove_inferences = null` por buscar apenas chaves legadas em vez de `total_onnx_inferences`.
- **Correção aplicada:** `tools/mlmove_audit_parser.py` (`780ed1badb795663c5ccd667595a1c56fd2faec2023cd2498e1488c953e161ad`) priorizando `total_onnx_inferences` e `input_nan_or_inf_count + output_nan_or_inf_count`, com `break` imediato em `INVALID_TYPE` (sem fallback silencioso), validação `math.isfinite` em Hz e retorno `None` (nunca `0` fabricado) quando ausente/inválido.
- **Evidência unitária:** `6/6` testes Python (`tests/test_mlmove_audit_parser.py`) `PASS` (inclui validação do arquivo real da Onda 4.1).
- **Evidência orgânica (`REAL`, MR12):** `parse_ok=true`, `schema=csbot.mlmove_audit.v2`, `source_key_used=total_onnx_inferences`, **`total_inferences=28389`**, `valid_outputs_count=28389`, **`nan_or_inf_count=0`**, `observed_inference_hz=16`, `p50=2.769 ms`, `p95=3.010 ms`, `max=3.603 ms` (`gate6=true`).

---

## 10. Matriz de Build, Testes Unitários e Revisão Independente

- **Build Release:** `dotnet build src\CsBotManager\CsBotManager.csproj -c Release --no-restore -v minimal` -> **`0` erros** (`40` avisos pré-existentes).
- **xUnit direcionado (14 classes):** **`228/228 PASS (100.0%)`** em `742–963 ms` (`Wave4_2FunctionalClosureTests` inclui `Item4_ThickWallAcousticOcclusion_HandlesDisconnectedAndLongNavPaths`). Nota transparente: fora desse filtro de 14 classes, um teste histórico isolado (`CompetitiveAimUtilityClosureTests.F2_F3_WallObstructionCallback_BlocksContextualFlashAndHeWithoutRelaxingSafety`) falhou em `Expected: PHYSICAL_STATE_INVALID / Actual: OTHER` e não foi alterado por estar fora do escopo da Onda 4.2.
- **Testes Python:** `python -m unittest tests/test_mlmove_audit_parser.py tests/test_mr12_runner_termination.py -v` -> **`10/10 PASS (100.0%)`** em `0.017 s` (reexecutados após o ajuste de cópia por `mtime` em `tools/run_mr12_match.py`).
- **Revisão independente (`Neon Alto`):**
  - Round 1: `BLOCKED` (4 bloqueadores apontados: diagnóstico Etapa B `ClearAntiFlashLookOverride`, fallback de parser MLMOVE em chave primária corrompida + `inf` Hz, `AudioCue.EstimatedOrigin` vs âncora estática, retorno silencioso em teste R12 + caso 8 desconectado).
  - Todos os 4 bloqueadores foram corrigidos, recompilados e retestados.
  - Round 2: **`APPROVED`**. Subagente encerrado após aprovação (`0` subagentes ativos).

---

## 11. Resultados das Suítes Controladas (`CONTROLLED_SERVER_SCENARIO`)

Todas executadas na mesma DLL final (`0bbc55e945e738bbd3db31687cce840f99014507fb84e5976fd6efdc1495e7d2`, `DEPLOY_PARITY=True`, `PROTECTED_INTACT=16/16`), com as 8 variáveis `CSBOT_POSITIONING_*` explícitas (`v4_on=True` para `W42` e `FG`; `v4_on=False` para `WAVE4_FLASH_SUITE`).

| Suíte | Resultado `(N/D)` | Artefato relativo | SHA-256 completo (64 hex) |
|---|---|---|---|
| `WAVE4_2_FUNCTIONAL_SUITE` | **`12/12 (100.0%)`** | `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/controlled/wave4_2_functional_report.json` | `a6cf702a78c6195b3ec15fe162cd3a7ff8be6b09c9952eedd1d16a629bcadc65` |
| `WAVE4_FLASH_SUITE` (Run 1) | **`4/4 (100.0%)`** | `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/controlled/wave4_flash_suite_run1_report.json` | `4c6e48af4fee0fe47d56b5ef51c6dc8de052bdfa837d0e26118858fca1ef8f23` |
| `WAVE4_FLASH_SUITE` (Run 2) | **`4/4 (100.0%)`** | `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/controlled/wave4_flash_suite_report.json` | `d230d8fc5b146b295431d9c66fbf0c5b51b27d363457952fece6ddcfdea90f14` |
| `FUNCTIONAL_GAPS` | **`24/24 (100.0%)`** | `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/controlled/functional_gaps_report.json` | `a8858ec85868a42ce4a7994a35788191675862dda6c55b61ab7e3453ebd94858` |

Comando reproduzível MR12: `python tools/run_mr12_match.py --out-dir reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/match_mr12 --max-wait-sec 1800`

Comando reproduzível auditoria: `python reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/audit_wave4_2_match.py`

---

## 12. Auditoria da Partida MR12 Não-Scriptada (`REAL`)

- **Log principal:** `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/match_mr12/debug_match_20261227_101801.md` (`b6e5270a3a6f295ccf32dbbf0962ae9ecc0b34ce48ca3ffc99962be0ef654bfd`, `1269199` bytes).
- **Flags V4 confirmadas (`positioning_v4_authority_audit_20261227_134742.json`):** `TR_IsFullRouteTrTwoBotActive=true`, `CT_IsCtFullTeamActive=true`, `CT_IsCtPhysicalControlActive=true`, `CSBOT_POSITIONING_V4_CT_SHADOW_ONLY_ENABLED=false`.
- **Placar e rounds completos em `debug_match`:** **`CT 12 x 9 TR`** (`21` rounds oficiais parseados; runner viu `official_rounds=23` aos `1794.1s` antes do `TIMEOUT` aos `1803.26s`).
- **Distribuição por vencedor/motivo (`N=21`):** `CounterTerrorist=18`, `Terrorist=3`; `CTsWin=12`, `TargetSaved=5`, `TargetBombed=2`, `BombDefused=1`, `TerroristsWin=1`.
- **Exceções:** `exceptions_in_debug_md = 0`, `exceptions_in_stdout = 0`.
- **Economia e utilitárias (`economy_audit` / `utility_task_audit`):** `tr_tasks=36` (`smoke=22`, `hegrenade=8`, `molotov=6`), `ct_tasks=82` (`smoke=80`, `hegrenade=1`, `molotov=1`), pós-compra: `smokes=155`, `flashes=142`, `molotovs=48`, `he=52`.

---

## 13. Telemetria de Latência, Tickrate e GC vs Baseline Onda 4.1

- **Fontes (`build_dll_sha256` idêntico `0bbc55e9...`):** `csbot_component_latency_audit.json`, `server_tick_latency_audit.json`, `mlmove_latency_audit.json`.
- **Tickrate e GC:** `63.85 Hz`, `113583` ticks medidos, `GC0 = 5803` (`51.09 / 1k` ticks), `GC1 = 625`, `GC2 = 19`, heap médio `39.34 MB` / pico `59.59 MB`, `spikes plugin > 20 ms = 0/128 (0.0%)`.

| Componente | Mean (ms) | P50 (ms) | P95 (ms) | P99 Onda 4.2 (ms) | P99 Onda 4.1 (ms) | Max (ms) |
|---|---|---|---|---|---|---|
| `OnTick_Total` | `3.6776` | `3.0673` | `6.8293` | **`7.7609`** | `7.9983` | `366.6068` |
| `MovementArbitrator_ResolveAndApply` | `0.7661` | `0.6899` | `1.2209` | **`1.5412`** | `1.8186` | `132.8732` |
| `BotLocomotionDriver_Total` | `2.5174` | `1.7689` | `5.5622` | `6.4288` | — | `255.3361` |
| `BotLocomotionDriver_NavAndObjectives` | `0.6987` | `0.6249` | `1.1220` | `1.4799` | — | `121.8739` |
| `PositioningV4_TR` | `0.0838` | `0.0004` | `0.3852` | `0.4571` | — | `102.0047` |
| `PositioningV4_CT` | `0.0838` | `0.0003` | `0.8128` | `0.9455` | — | `41.7262` |
| `MicroMoveEngine_OnTick` | `0.8680` | `0.0410` | `3.4790` | `3.8031` | — | `76.9639` |
| `RadarTelemetryService` | `0.2987` | `0.2748` | `0.4335` | `0.9651` | — | `33.6506` |
| `CombatAdapter` | `0.0014` | `0.0001` | `0.0094` | `0.0145` | — | `4.2608` |
| `UtilityTaskCoordinator_OnTick` | `0.0120` | `0.0025` | `0.0499` | `0.0612` | — | `31.8285` |

- **Variação P99 vs Onda 4.1:** `OnTick_Total`: `-3.0%` (`-0.2374 ms`); `MovementArbitrator_ResolveAndApply`: `-15.2%` (`-0.2774 ms`).

---

## 14. Rotação de JSONLs por Sessão e Preservação de Legados

- **Sessão V4 isolada (`match_20261227_131755`, `0` BOM, `0` linhas inválidas, `0` overflow):**
  - `positioning_v4_ct_full_team_events_match_20261227_131755.jsonl`: `79` linhas (`57424` bytes, `bad=0`, `bom=false`).
  - `positioning_v4_ct_tick_trace_match_20261227_131755.jsonl`: `6090` linhas (`5456499` bytes, `bad=0`, `bom=false`).
  - `positioning_v4_full_route_events_match_20261227_131755.jsonl`: `73` linhas (`28324` bytes, `bad=0`, `bom=false`).
  - `positioning_v4_tick_trace_match_20261227_131755.jsonl`: `7194` linhas (`7551646` bytes, `bad=0`, `bom=false`).
- **Legados pré-partida:**
  - Arquivos V4 rotacionados (`*_match_*.jsonl`): **`90/90 (100.0%)` preservados intactos**.
  - Total geral (`pre_match_jsonl_snapshot.json`): **`101/106 (95.3%)` preservados intactos**; os `5` arquivos que cresceram são streams append-only pré-existentes não-rotacionados (`diagnostic_replay_events.jsonl`, `opening_assignment_lifecycle.jsonl`, `positioning_one_bot_canary.jsonl`, `positioning_v3_ct_single_authority.jsonl`, `shadow_route_suggestions.jsonl`), mantendo `gate9=false` por transparência estrita.

---

## 15. Verificação de Regressões das Ondas 1–4.1

- **`TAC-05`:** `21/21` `decision_id` CT únicos e `21/21` `decision_id` TR únicos (`dup_ct=[]`, `dup_tr=[]`).
- **`TAC-06`:** `17` commits CT V4, `4` diferidos ao IGL, `6` rotações autorizadas executadas.
- **`CT V4` autoridade/higiene:** `ct_dual_owner_ticks=0`, `ct_active_leases_remaining=0`, `ct_cleanup_failures=0`, `ct_suppressed_weapon_writes_count=0`.
- **`TR V4` higiene:** `tr_active_leases_remaining=0`, `tr_suppressed_weapon_writes_count=0`.
- **`FlashSafetyPolicy`:** `false_negatives_total=0` em MR12 e em ambas as execuções `WAVE4_FLASH_SUITE`.
- **Replays e física:** `stuck_replay_detected_count=0`, `physical_inconsistency_count=0`, `max_origin_drift_units=0`.
- **`AUTH_SUMMARY` final (R21):** `weap_ro_queries=91006`, `weap_auth=1199`, `weap_sup=1`, `weap_emerg=0`, `own_eval=127`, `own_double=0`, `own_rel=46`, `own_death_rel=0`, `own_plant_tr_rel=0`, `own_binter_rel=0`, `sup_writers="BOT_LOCOMOTION_THROW_GRENADE:1"`.

---

## 16. Matriz de Gates 1–9 e Regras de Governança

| Gate | Critério | Evidência `(N/D)` / Valor | Status |
|---|---|---|---|
| Gate 1 | `16/16` protegidos + paridade DLL | `16/16 (100.0%)`, `DEPLOY_PARITY=True` | `PASS` |
| Gate 2 | `WAVE4_2_FUNCTIONAL_SUITE` | `12/12 (100.0%)` | `PASS` |
| Gate 3 | `WAVE4_FLASH_SUITE` repetibilidade 2x | `4/4` e `4/4` (`W4F2=174.6°` x2) | `PASS` |
| Gate 4 | `FUNCTIONAL_GAPS` | `24/24 (100.0%)` | `PASS` |
| Gate 5 | Flags V4 MR12 + término natural + `0` exceções | Flags `true`, exceções `0`, **`TIMEOUT` em `1803.26s`, `flag=false`** | `FAIL` |
| Gate 6 | MLMOVE estrito (`0` NaN/Inf) | `28389/28389`, `nan_or_inf=0`, `16 Hz` | `PASS` |
| Gate 7 | TR V4 `unrecovered_stuck_count == 0` | `5` eventos fail-closed (nenhum R03/R12) | `FAIL` |
| Gate 8 | CT Audio `GrenadeDetonation` + sem vazamento | `7` orgânicos, `15` diagnósticos, `leak=false` | `PASS` |
| Gate 9 | Rotação JSONL + preservação total legados | `90/90` V4 intactos; **`101/106` total (`5` append-only)** | `FAIL` |

- **Governança (`AGENTS.md`):** Regras `01` (evidência bruta + SHA-256 64 hex), `03` (`N/A` respeitado; zero fabricação de `0` no parser MLMOVE), `04` (`REAL` vs `CONTROLLED_SERVER_SCENARIO` separados), `05` (`AGENT_REVIEWED`, `APPROVED_BY_USER = FALSE`), `06` (`16/16` protegidos intactos + backup prévio), `07` (Neon Alto `APPROVED`), `08` (parada obrigatória após emissão do veredito — Onda 5 **não** iniciada), `10`/`11` (`0` subagentes ativos ao encerrar).

---

## 17. Riscos Residuais, Itens Abertos e Procedimento de Rollback

- **Residuais abertos da Onda 4.2 (sem iniciar Onda 5):**
  1. `tr_unrecovered_stuck_count = 5` em `389->504`, `611->693`, `541->540`, `1216->1133`, `757->981` (todos fail-closed com `cleanup_completed=true`).
  2. Término natural orgânico (`match_completed.flag`) não alcançado dentro de `max_wait_sec=1800` (partida encerrou em `CT 12 x 9 TR` aos `1803.26s`). Recomenda-se `--max-wait-sec 2700` na próxima execução MR12 completa.
  3. `5` streams JSONL append-only legados não-rotacionados continuam crescendo entre sessões.
  4. `0` flashes contextuais aprovadas organicamente em MR12 (`2/2` bloqueadas corretamente pela `FlashSafetyPolicy`).
  5. Teste histórico fora do filtro de 14 classes (`CompetitiveAimUtilityClosureTests.F2_F3_WallObstructionCallback_BlocksContextualFlashAndHeWithoutRelaxingSafety`) permanece fora do escopo desta onda.
- **Backlog Onda 5 preservado (não iniciado):** `AUTH-04`, `MAP-02..07`, `ARQ-01..03`, `MOD-01..03`, `PERF-09`.
- **Rollback determinístico:**
  1. Garantir `0` processos `cs2.exe -dedicated` em execução.
  2. Restaurar `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/backups/CsBotManager.wave4_1_baseline.dll` (`25b3f1f97665eec26a7df9ada3040599e05ee54a8ac7d4af1aa08a95ea9a865a`) para o diretório de plugin do servidor CS2 e confirmar SHA-256 idêntico.
  3. Caso necessário, reverter via Git apenas os arquivos C#/Python alterados na Onda 4.2 (sem tocar nos `16/16` artefatos protegidos).

---

## 18. Registro Canônico de Artefatos, Hashes SHA-256 Completos e Declaração Final

| Artefato (caminho relativo à raiz do repositório) | Tamanho (bytes) | SHA-256 completo (64 hex) |
|---|---|---|
| `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` | `5394944` | `0bbc55e945e738bbd3db31687cce840f99014507fb84e5976fd6efdc1495e7d2` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/backups/CsBotManager.wave4_1_baseline.dll` | `5306368` | `25b3f1f97665eec26a7df9ada3040599e05ee54a8ac7d4af1aa08a95ea9a865a` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/baseline_manifest.json` | `5348` | `9eef4a419bae982a2324141adfa7ab17449f44e4b13ce243b8964b7ed20f6ea5` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/controlled/wave4_2_functional_report.json` | `20625` | `a6cf702a78c6195b3ec15fe162cd3a7ff8be6b09c9952eedd1d16a629bcadc65` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/controlled/wave4_flash_suite_run1_report.json` | `14430` | `4c6e48af4fee0fe47d56b5ef51c6dc8de052bdfa837d0e26118858fca1ef8f23` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/controlled/wave4_flash_suite_report.json` | `14430` | `d230d8fc5b146b295431d9c66fbf0c5b51b27d363457952fece6ddcfdea90f14` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/controlled/functional_gaps_report.json` | `73136` | `a8858ec85868a42ce4a7994a35788191675862dda6c55b61ab7e3453ebd94858` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/audit_wave4_2_match.py` | `31161` | `cdf8b63e3dddecb8072283334949bbcdcfff31be6184f80afa02e21fb29ec3f0` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/wave4_2_match_audit.json` | `31805` | `fe008dc9d9298170dca51d895cccfc208ab6cd84bc20e6b52c7a5babb9c9bc68` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/match_mr12/runner_termination_report.json` | `1155` | `5df61389b5dd05de29a551285ca0dfaccfd0d7a147fa0a0e2105fb30922258b6` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/match_mr12/artifacts_manifest.json` | `5538` | `be716f81e65cd55095f2404b3d87c887906dc664c0e887b4e339cd21a4c2378d` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/match_mr12/debug_match_20261227_101801.md` | `1269199` | `b6e5270a3a6f295ccf32dbbf0962ae9ecc0b34ce48ca3ffc99962be0ef654bfd` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/match_mr12/mlmove_audit_on_20261227_134742.json` | `4818` | `ab8b19480bcfb439d9ecabe3cb224cf410a22e9879734daa4dccb21ed7f76b59` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/match_mr12/ct_audio_defense_audit_20261227_134742.json` | `142291` | `cff9aea6f5484c9ec470c0127c36faf93ea50b8c0724d259ca7e20dde1350f66` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/match_mr12/weapon_authority_audit_20261227_134742.json` | `842` | `b4dd67d4cd7b3d7f9356a34740f3391ad32ec493ba0f5366af1bd41625cad9e5` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/match_mr12/positioning_v4_authority_audit_20261227_134742.json` | `779953` | `53c366fdb0df9bcf8d30dd2afb5778ea1be4e41412c348d9d23bf20513951e8a` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/match_mr12/utility_task_audit_20261227_134742.json` | `558707` | `33a7a3261738d6dcaefaa4b824df9305dd3aa86f432da55d08b412bc28a4aa24` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/match_mr12/utility_throw_audit_20261227_134742.json` | `105597` | `c9b981133c6e2affaf883fa08d5d4fbfe5951323349c323cb95b6f8c937631e2` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/match_mr12/economy_audit_20261227_134742.json` | `76067` | `1010e5fb91e78de4a7c82032980bfa6bc4906e3a3bbab7f0f0e724978a57d0e6` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/match_mr12/csbot_component_latency_audit.json` | `5983` | `55dd538114e4315d3b4f5d98b5718f76cb70d3e3819ae66b3ce6ebf313a6b4b7` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/match_mr12/server_tick_latency_audit.json` | `30508` | `044ad24488efe20e6f4a24cb6b386e82d2e1d980794e58119d77e730d9665aa3` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/match_mr12/flash_safety_contextual_audit.json` | `2130` | `0d6a8a933d7e3223d8b743b1eaacab77ffa957465dbbf6971bd7610b7f1a4528` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/match_mr12/mlmove_latency_audit.json` | `1259` | `486215a11f7f585924156fa1d88386e9f5514af7a629e61f791d1f8a25b0c963` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/match_mr12/positioning_v4_ct_full_team_summary.json` | `2725` | `85b4f6f12245b74d32aa8df80c1e8af49853d6e2fd107a76182b81e079d9a150` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_2_functional_closure/match_mr12/positioning_v4_full_route_summary.json` | `1122` | `132037d884941acbc1736a414d1c5a9ede5d48d8f91c0c7d524e7f63833c6a45` |
| `tools/mlmove_audit_parser.py` | `6024` | `780ed1badb795663c5ccd667595a1c56fd2faec2023cd2498e1488c953e161ad` |
| `tools/run_mr12_match.py` | `17042` | `f3297b8eb1d17c1fd4d78219302178d0a20551dd49cea7585012470c0235c30d` |

- **Declaração final:** Relatório emitido como **`AGENT_REVIEWED`**, com veredito canônico **`WAVE4_2_PARTIAL`**. **Não** contém nem implica aprovação humana (`APPROVED_BY_USER = FALSE`). Nenhuma fase subsequente (Onda 5) foi iniciada (Regra 08).
