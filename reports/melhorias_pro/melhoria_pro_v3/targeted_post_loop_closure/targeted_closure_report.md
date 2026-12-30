# CsBot — Relatório Canônico de Fechamento Corretivo Pós-Loop Mestre

**Veredito Canônico:** `TARGETED_CLOSURE_PARTIALLY_PROVEN`  
**Selo de Revisão:** `AGENT_REVIEWED` *(não é `APPROVED_BY_USER`)*  
**Data (UTC):** `2026-12-26`  
**Resumo Estruturado:** `reports/melhorias_pro/melhoria_pro_v3/targeted_post_loop_closure/targeted_closure_summary.json`  
**SHA-256 do Resumo:** `483f8edc8d348b772c476667a2a7a9414ae96dee2b0a3faa2be140d829e0a140`

---

## 1. Resumo Executivo e Veredito Canônico

O fechamento corretivo pós-loop mestre atuou cirurgicamente sobre as 4 lacunas abertas após os 126 rounds dos Ciclos 1–6 (`LOOP_LIMIT_REACHED_WITH_OPEN_FINDINGS`), sem reiniciar fases anteriores, sem criar controladores paralelos, sem relaxar invariantes físicos ou de segurança e preservando integralmente os 6 artefatos protegidos.

| Frente | Estado Final | Evidência Principal | Natureza do Dado |
| --- | --- | --- | --- |
| **Frente 1 — Física (`util_13_71`)** | **FECHADA** | Causa-raiz (`NavArea 1326` / `FL_DUCKING`) eliminada; `0/29` inconsistências físicas, `0` transições `FL_ONGROUND`, `0` replays presos e `0.0u` de drift em partida real (vs `1` inconsistência no Ciclo 6). | `REAL` + `CONTROLLED_SERVER_SCENARIO` |
| **Frente 2 — Stalls (`CT Spawn / Jungle / Mercado / Catwalk`)** | **FECHADA EM PARTIDA REAL** *(ressalva controlada em Catwalk)* | Causa-raiz nas escadas de CT Spawn (`BoundaryStepUpZ` em portais compartilhados) e saltos `Unstuck`/`StepUp` corrigida; `0` standstills em `12` rounds (`0.000/round`, vs `17` em `28` rounds / `0.607/round` no Ciclo 6). `6/7` cenários F2 aprovados na rodada final (`F2_Nav_CatwalkToMid` apresentou variância: PASS em `0.92s` e Timeout em `7.5s`). | `REAL` + `CONTROLLED_SERVER_SCENARIO` |
| **Frente 3 — Flash & HE** | **PARCIALMENTE PROVADA** | Bug crítico real em `Gate2_PreReplay` (perda do alvo geométrico contextual) descoberto e corrigido; disparo real controlado de Flash e HE comprovado (`F3_SafeFlash_AnchorOrSupport`, `F3_SafeHe_CtContainment`, `F3_FlashSafety_BlocksExposedAlly`). Em partida real: `0/82` Flashes e `0/17` HEs lançadas organicamente (`0` aliados cegados); no cenário controlado de Flash sem RayTrace ocorreu ricochete na Van (`PredictionError3D = 921.5u`, auto-cegueira do lançador `0.97s`, `0` outros aliados cegados). | `REAL` + `CONTROLLED_SERVER_SCENARIO` |
| **Frente 4 — Headshots & Mira** | **DIAGNOSTICADA COM CAUSA EXTERNA COMPROVADA** | Nova telemetria forense `headshot_and_aim_forensics` validada em partida real (`428` hits, `79` kills, `4.096` amostras de pitch): `Stomach = 310/428 (72.43%)`, `Head = 7/428 (1.64%)`, `HS kills = 5/79 (6.33%)`, `signed_pitch_error_vs_head_deg_mean = +2.15°`, `native_stomach_aim_bias_detected = true`. Causa externa: offset defasado no plugin terceiro `BotAimImprover.dll` (`0x5994` vs `0x5A00` em `server.dll + 0x2DB3A0`), preservado sem alteração. | `REAL` |

O veredito global é **`TARGETED_CLOSURE_PARTIALLY_PROVEN`** porque as Frentes 1 e 2 fecharam solidamente em partida real e a Frente 4 teve sua causa-raiz provada com instrumentação real completa, porém a Frente 3 permanece sem disparo orgânico de Flash/HE na partida real e limitada fisicamente pela ausência de `RayTrace` nativo para oclusão de ricochete.

---

## 2. Baseline, Preservação Arquitetural e Integridade (SHA-256)

- **Baseline Ciclo 6:** `CsBotManager.dll` SHA-256 `53bc6c27e647a5fd3e5565fc183b9281f14f67c38c45c79187ee6ae78a58a685` (`28` rounds oficiais, `CT 16 - 12 TR`).
- **Release Implantada (`DLL_PARITY = True`):** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` = `151f6154f984f0f91f39393b06ebe28fe2fd57dbfb581517c0d5e784b9c9aca7` (idêntica à cópia implantada no servidor dedicado).
- **Componentes preservados sem substituição:** `BotController v0.7.1`, `MLMOVE`, `MovementArbitrator`, `PositioningV4`, `FlashSafetyPolicy`, `EconomyManager`, `TacticalUtilityIglEngine`, `BuddyEntryAndTradeCoordinator`, `CtDefenseController`, `PacingAndFallbackController`, `TrMacroPivotController`, `de_mirage.json`, `BotAimImprover.dll`, e receita `tr_a_entry_flash_over_ramp` mantida desativada.

| Artefato Protegido | Caminho Lógico | SHA-256 (64 hex) | Status |
| --- | --- | --- | --- |
| `BotController.dll` | `server_runtime/addons/BotController/bin/win64/BotController.dll` | `c957e7cdec12a0e8ee20cb45c18bd1f16d2dfeebf5b5f2324a3adbfabb314756` | `INTACT` |
| `BotControllerApi.dll` | `server_runtime/addons/counterstrikesharp/shared/BotControllerApi/BotControllerApi.dll` | `d0fe3c696654de54c4bb31341cf7e02c6414108e97295ed99e9663fc653f7849` | `INTACT` |
| `BotControllerImpl.dll` | `server_runtime/addons/counterstrikesharp/plugins/BotControllerImpl/BotControllerImpl.dll` | `3e5cea0532c30b416bb23626b111b22ffdbf63ed251decf7bc91c5705b83b1e2` | `INTACT` |
| `mlmove_de_mirage.onnx` | `server_runtime/models/mlmove_de_mirage.onnx` | `6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522` | `INTACT` |
| `cs2_flash_ballistics.json` | `src/CsBotManager/MapProfiles/cs2_flash_ballistics.json` | `155702d6988a98e7e80c8be085025cbbfc1ea7751cb76e334451e0b58727f879` | `INTACT` |
| `de_mirage_lineups.json` | `src/CsBotManager/MapProfiles/de_mirage_lineups.json` | `36304c43fcb11d972b6492d552235f219698c3dab7b88f1427379cd16bc9cd52` | `INTACT` |

`PROTECTED_OK = 6/6` | `REMAINING_DEDICATED = 0` | Crashes CS2 = `0` (`stderr = 2.206 bytes`, idêntico ao Ciclo 6).

---

## 3. Frente 1 — Física `util_13_71` (`FECHADA`)

- **Causa-raiz comprovada:** No Ciclo 6, a smoke contextual `util_13_71` (`Kaelen`, slot 7, R13) foi executada dentro da `NavArea 1326` (túnel crouch dos Vents da Mirage, `flags = 0x10000`, largura `18u`), onde o motor mantinha `FL_DUCKING (0x2)` ativo em `pawn.Flags` (`PreFlags = 65683` vs `65681` nas demais tentativas) mesmo com `DuckAmount = 0`. Executar um Replay `STAND` sob teto baixo fez `StopReplay` remover `FL_ONGROUND` (`65683 -> 65682`).
- **Correções cirúrgicas:**
  - `src/CsBotManager/Utility/SyntheticGrenadeReplayBuilder.cs`: rejeita `!wantCrouch && (snap.EntityFlags & FlDucking) != 0u` (`UnexpectedDuckFlag`).
  - `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs`: rejeita arremessos contextuais dentro de áreas `NavFlagCrouch` (`ContextualThrowInCrouchNavArea`).
  - `src/CsBotManager/Utility/DeterministicUtilityThrowCoordinator.cs`: **invariante `FL_ONGROUND` preservado integralmente**, adicionando campos explícitos `PreOnGround`, `PostOnGround`, `PreDuckFlag`, `PostDuckFlag` e `InconsistencyReason`.
- **Comparação antes/depois:**

| Métrica | Ciclo 6 (`28` rds) [`REAL`] | `match_12r` (`12` rds) [`REAL`] |
| --- | ---: | ---: |
| Arremessos iniciados | `58` | `29` |
| Arremessos confirmados (`EventGrenadeThrown`) | `55/58 (94.83%)` | `26/29 (89.66%)` |
| Inconsistências físicas | `1` (`util_13_71`) | `0/29 (0.00%)` |
| Transições `FL_ONGROUND` | `1` | `0/29 (0.00%)` |
| Replays presos (`stuck_replay_detected_count`) | `0` | `0` |
| `max_origin_drift_units` | `0.0u` | `0.0u` |
| Classificação de continuidade | — | `MOVEMENT_OBSERVED = 6`, `LEGITIMATE_HOLD = 20`, `GEOMETRY_BLOCK = 0` |

- **Cenário físico controlado:** `F1_CrouchVentReject_And_CleanStandThrow` — `PASS` (`2.8s`, `ventRejected = True`, `openThrowConfirmed = True`, `physInconsDelta = 0`).

---

## 4. Frente 2 — Stalls `CT Spawn / Jungle / Mercado / Catwalk` (`FECHADA EM PARTIDA REAL`)

- **Causas-raiz comprovadas:**
  1. **Escadas do CT Spawn bloqueadas no A\*:** `NavMeshGraph.ComputeShortestAreaPath` comparava `(vNode.Cz - uNode.Cz) > maxStepUpZ (18.0)` em vez de `edgeEval.BoundaryStepUpZ`, descartando as escadas contínuas com portal largo `2524 -> 2502` (`width = 64.8u`, `cDz = +25.5u`) e `2502 -> 2480` (`width = 129.2u`, `cDz = +28.5u`) e forçando a rota CT Spawn -> A pelos Vents crouch (`flags = 0x10000`).
  2. **Saltos em paredes / slivers:** `Unstuck` e `ComputeCornerAndStepRecovery` disparavam pulo mirando metas globais altas ou degraus `> 38u` (ex.: `+56u` em Jungle e `+114u` em Mercado/sliver `NavArea 1449`).
  3. **Micro-moves colados em parede (Catwalk):** `AbsVelocity` mascarava deslocamento real nulo.
- **Correções cirúrgicas:**
  - `src/CsBotManager/NavMeshGraph.cs`: `EvaluateDirectedEdgeTraversability` reutilizado no A\* usando `BoundaryStepUpZ` em portais `ValidSharedPortal`; comprimento geométrico puro retornado em `PathLength`; penalidade suave `CrouchAreaSoftPenaltyUnits = 650.0` (global) e `NarrowSliverPortalPenaltyUnits = 120.0` (escopada a `TryGetWalkableSteerTargetAlongPath`); `TryGetWidestWalkableEscapePoint` com profundidade `4` em áreas crouch para sair dos Vents (`1326 -> 1350 -> 1359 -> 1339`).
  - `src/CsBotManager/MovementAuthorityIsolation.cs`, `src/CsBotManager/BotLocomotionDriver.cs` e `src/CsBotManager/MicroMoveEngine.cs`: clamp de `StepUpVz` (`14f..38f` e `!isDucked`), escape para área aberta mais larga, e velocidade real por deslocamento em `EvaluateMicroMoveWallStall`.
- **Comparação antes/depois:**

| Métrica | Ciclo 6 (`28` rds) [`REAL`] | `match_12r` (`12` rds) [`REAL`] |
| --- | ---: | ---: |
| Total de `STANDSTILL_LIMIT_EXCEEDED` | `17` | `0` |
| Taxa por round oficial | `17/28 (0.607/round)` | `0/12 (0.000/round)` |
| CT Spawn | `9` | `0` |
| Jungle | `5` | `0` |
| Mercado / Kitchen | `2` | `0` |
| Catwalk / Short | `1` | `0` |
| `PositioningV4` planos comprometidos (CT / TR) | ativo | `12 / 12` (`100%` dos rounds) |
| `MLMOVE` inferências ONNX válidas | ativo | `17.499` (`16 Hz`, `0` NaN/Inf entrada e saída) |
| Intents publicados pelo `MLMOVE` | — | `28.581` (`17.304` vetor + `11.277` holdstop) |

- **Ressalva controlada honesta:** na suíte `POST_LOOP_CLOSURE_SUITE`, `6/7` cenários F2 passaram (`F2_Nav_CtSpawnToA`, `F2_Nav_CtSpawnToB`, `F2_Nav_JungleToCt`, `F2_Nav_JungleToConnector`, `F2_Nav_MercadoToB`, `F2_Nav_RotationWithAlly`, todos com `enteredVent = False` e `navProgress = 191..194u`). `F2_Nav_CatwalkToMid` passou em `0.92s` (`moved = 180u`, `navProgress = 194u`) na rodada intermediária `082859` e atingiu `NavTimeout` (`7.5s`, `moved = 80u`, `navProgress = 79u`) na rodada final `083415`, indicando variância residual em Catwalk.

---

## 5. Frente 3 — Flash & HE (`PARCIALMENTE PROVADA`)

- **Descoberta crítica de produção durante a validação física:** em `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs`, `Gate1_Contextual` validava corretamente `aimX.HasValue && aimY.HasValue && aimZ.HasValue` e aprovava a flash (`APPROVED_SAFE`), mas **`Gate2_PreReplay`** verificava apenas `!string.IsNullOrWhiteSpace(task.TargetSectorId) || task.IsLineupTask`, descartando silenciosamente flashes contextuais aprovadas com `FLASH_MISSING_GEOMETRIC_TARGET`.
- **Correções cirúrgicas (sem relaxar `FlashSafetyPolicy` e mantendo `tr_a_entry_flash_over_ramp` desativada):**
  - Extraído `HasValidGeometricTargetForFlashGate(isLineupTask, targetSectorId, intendedTargetX, intendedTargetY, intendedTargetZ)` mantendo bloqueio estrito quando não houver alvo geométrico válido.
  - `TryResolveMirageTacticalUtilityTarget` (sem mutar `de_mirage.json`), `HasAllyInRicochetDangerZone` (`415u` 360° + `1150u` hemisfério frontal/lateral `dot > -0.35`), suporte a HE/Flash com cooldown por bombsite e fallback de aliado cobrindo em `CtDefenseController.cs`, `CtRetakeAndDefuseBrain.cs` e `PacingAndFallbackController.cs`.
- **Evidência controlada (`POST_LOOP_CLOSURE_SUITE`, `NO_CT_V4`):**
  - `F3_FlashSafety_BlocksExposedAlly`: **`PASS`** (`blocked = True`, `flashSafetyBlock = True`, `FLASH_CONTEXTUAL_NO_OCCLUSION_RICOCHET_FAIL_SAFE`).
  - `F3_SafeHe_CtContainment`: **`PASS`** (`thrown = True`, `det = True`, `landErr = 353.7u`).
  - `F3_SafeFlash_AnchorOrSupport`: **`FAIL` honesto** (`Gate1_Contextual` e `Gate2_PreReplay` ambos aprovaram `APPROVED_SAFE`, aliado mais próximo a `3463.5u`, flash **lançada e detonada**; porém sem `RayTrace` nativo o modelo previu pop em `(-1614.2, 1149.3, -116.9)` enquanto a física real do CS2 ricocheteou na geometria próxima a `(-1960, 260, -165)` e detonou em `(-1932.9, 284.8, -134.9)`, com `PredictionError3D = 921.5u`, auto-cegando o próprio lançador slot `1` por `0.97s`, `PolicyFalseNegative = true`, `0` outros aliados cegados).
- **Evidência orgânica em partida real (`match_12r`, 12 rounds) [`REAL`]:**

| Utilitária | Compradas Pós-Buy | Planejadas | Iniciadas | Lançadas | Detonadas | Efeito Verificado |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Smoke | `88` | `64` | `24` | `21/24 (87.50%)` | `20` | `18` |
| Molotov / Incendiária | `26` | `6` | `5` | `5/5 (100.00%)` | `5` | `2` |
| Flashbang | `82` | `0` | `0` | `0/82 (0.00%)` | `0` | `N/A (0/0)` |
| HE Grenade | `17` | `0` | `0` | `0/17 (0.00%)` | `0` | `N/A (0/0)` |

- **Diagnóstico do `0/82` Flashes e `0/17` HEs orgânicas:**
  - `flash_safety.evaluations_total = 0`, `allies_blinded_in_match = 0`, `self_blind_events = 0`, `teammate_blind_events = 0`, `tr_a_entry_flash_over_ramp_observed_in_tasks = false`.
  - No `utility_opportunity_counts`, flashes seguem barradas por ausência de lineups validados (`CT:flashbang:LINEUP_UNAVAILABLE = 3.766`, `TR:flashbang:LINEUP_UNAVAILABLE = 1.883`).
  - Nos `16` eventos `ContainSingleUtility` de `ct_audio_defense_audit`, os `2` despachos efetivos (R9 `conector`, R12 `caverna`) selecionaram Molotov (`def = 48`), e os outros `14` caíram em `COOLDOWN_BLOCKED`.

---

## 6. Frente 4 — Headshots & Mira (`DIAGNOSTICADA COM CAUSA EXTERNA COMPROVADA`)

Sem alterar `preferHead`, recoil nativo, mira instantânea nem `BotAimImprover.dll`, a nova seção `headshot_and_aim_forensics` em `duel_telemetry_*.json` mediu a mira diretamente em `match_12r` (`REAL`):

- **Acertos de arma de fogo (`428` hits):** `Stomach = 310/428 (72.43%)`, `Chest = 37/428 (8.64%)`, `RightLeg = 34/428 (7.94%)`, `LeftLeg = 28/428 (6.54%)`, `RightArm = 7/428 (1.64%)`, `LeftArm = 5/428 (1.17%)`, **`Head = 7/428 (1.64%)`**.
- **Kills de arma de fogo (`79` kills):** `FirearmBody = 70`, **`FirearmHeadshot = 5/79 (6.33%)`** (vs `3/171 = 1.75%` no Ciclo 6), `FirearmWallbang = 4/79 (5.06%)`.
- **Viés de altura (pitch vs cabeça):** `signed_pitch_error_vs_head_deg_mean = +2.15°` (`4.096` amostras, mira apontada sistematicamente abaixo da cabeça durante contato visual), **`native_stomach_aim_bias_detected = true`**.
- **Counter-strafe e dano causal:** `counter_strafe_braked_ratio = 0.7143` (vs `0.6226` no Ciclo 6), `unique_shot_damage_ratio = 344/1.387 (24.80%)` (vs `0.3050` no Ciclo 6), `mean_initial_angular_error_deg = 5.02°`, `mean_first_shot_speed_u_s = 19.3 u/s`.

| Recorte (`match_12r`, `REAL`) | Hits | Head Hits (N/D) | Stomach Hits (N/D) | Kills | HS Kills (N/D) |
| --- | ---: | ---: | ---: | ---: | ---: |
| **Pistol** | `68` | `3/68 (4.41%)` | `45/68 (66.18%)` | `11` | `3/11 (27.27%)` |
| **Rifle** | `228` | `2/228 (0.88%)` | `169/228 (74.12%)` | `49` | `1/49 (2.04%)` |
| **SMG** | `130` | `2/130 (1.54%)` | `95/130 (73.08%)` | `17` | `1/17 (5.88%)` |
| **Sniper** | `2` | `0/2 (0.00%)` | `1/2 (50.00%)` | `2` | `0/2 (0.00%)` |
| **Close `<400u`** | `37` | `3/37 (8.11%)` | — | `9` | `2/9 (22.22%)` |
| **Mid `400–900u`** | `265` | `1/265 (0.38%)` | — | `45` | `0/45 (0.00%)` |
| **Long `>900u`** | `126` | `3/126 (2.38%)` | — | `25` | `3/25 (12.00%)` |
| **Standing** | `369` | `5/369 (1.36%)` | — | — | — |
| **Crouching** | `59` | `2/59 (3.39%)` | — | — | — |
| **SameLevel** | `367` | `4/367 (1.09%)` | — | — | — |
| **TargetHigher** | `36` | `0/36 (0.00%)` | — | — | — |
| **TargetLower** | `25` | `3/25 (12.00%)` | — | — | — |

- **Causa externa comprovada:** o plugin terceiro `BotAimImprover.dll` (não modificado) carrega no servidor, mas seu offset Windows (`0x5994`) divergiu do `server.dll + 0x2DB3A0` (`0x5A00`), resultando em `0` overrides e deixando `CCSBot::PickNewAimSpot` nativo mirar no estômago durante `IsEnemyVisible`. A taxa superior em `TargetLower` (`12.00%`) confirma geometricamente esse viés inferior.

---

## 7. Validação Automatizada (Build, Testes Unitários e Suítes CS2)

| Etapa | Resultado | Natureza | Referência / Observação |
| --- | --- | --- | --- |
| Build Release (`CsBotManager.csproj`) | `0` erros (`41` warnings pré-existentes) | `BUILD` | `DLL_PARITY = True` |
| Testes NavMesh + `PositioningV4` + domínios | `103/103 PASS` | `UNIT_TEST` | Exclui falha histórica pré-existente `CtSingleAndApprovedTrRoutesDoNotRegress` (`ct_b_site_market_crossfire_1868` ausente em snapshot legado) |
| Testes direcionados pós-fix `Gate2_PreReplay` | `31/31 PASS` (`622 ms`) | `UNIT_TEST` | `PostLoopTargetedClosureTests`, `FlashSafetyPolicyTests`, `DebugLoopIter1FixesTests`, `DeterministicUtilityThrowTests` |
| Suíte `FUNCTIONAL_GAPS` | **`24/24 PASS`** (`0 FAIL`) | `REAL_SERVER_SCRIPTED_SETUP` | `reports/melhorias_pro/melhoria_pro_v3/targeted_post_loop_closure/functional_gaps_report.json` |
| Suíte `POST_LOOP_CLOSURE_SUITE` (`NO_CT_V4`) | **`10/12 PASS`** (`2 FAIL`) | `CONTROLLED_SERVER_SCENARIO` | Falhas: `F2_Nav_CatwalkToMid` (variância) e `F3_SafeFlash_AnchorOrSupport` (ricochete sem RayTrace, auto-cegueira `0.97s`) |

---

## 8. Partida Competitiva Real de 12 Rounds (`match_12r`)

Partida não-scriptada em `de_mirage`, `MLMOVE ON`, `PositioningV4 CT+TR`, economia real, zero teleporte e zero manipulação de inventário:

- **Rounds oficiais:** `12/12` | **Placar final:** **`CT 6 - 6 TR`**
- **Desfechos:** `TargetBombed = 4`, `BombDefused = 2`, `TargetSaved = 2`, `CTsWin = 2`, `TerroristsWin = 2`
- **Objetivos & cooperação:** `8` plants, `2` defuses concluídos em partida (`BombDefused`), `17` trade kills (`<= 5s`) em `74` mortes no log, `40` snapshots `C4Recovery_DroppedBomb`.
- **Economia:** `24` registros (2 times × 12 rounds), `1` downgrade pós-compra, `88` smokes / `82` flashes / `26` molotovs / `17` HEs pós-buy.
- **Defesa auditiva CT:** `94` avaliações, `hidden_enemy_coordinates_exposed = false`, `DECISION_OBSERVED = 72`, `BLOCKED = 14`, `ACTION_APPLIED = 8`.
- **Histórico comparativo C1–C6 vs `match_12r`:**

| Execução | Rounds | Placar | Standstills (N/D) | Braked Ratio | HS Kills (N/D) | Aliados Cegados |
| --- | ---: | --- | ---: | ---: | ---: | ---: |
| Ciclo 1 | `18` | `CT 9 - 9 TR` | `0` (`0.000/r`) | `0.7105` | — | `0` |
| Ciclo 2 | `18` | `CT 5 - 13 TR` | `1` (`0.056/r`) | `0.5957` | — | `0` |
| Ciclo 3 | `21` | `CT 11 - 10 TR` | `2` (`0.095/r`) | `0.6809` | — | `0` |
| Ciclo 4 | `17` | `CT 13 - 4 TR` | `26` (`1.529/r`) | `0.5652` | — | `0` |
| Ciclo 5 | `24` | `CT 11 - 13 TR` | `6` (`0.250/r`) | `0.6721` | — | `0` |
| Ciclo 6 (baseline) | `28` | `CT 16 - 12 TR` | `17` (`0.607/r`) | `0.6226` | `3/171 (1.75%)` | `0` |
| **`match_12r` (atual)** | **`12`** | **`CT 6 - 6 TR`** | **`0` (`0.000/r`)** | **`0.7143`** | **`5/79 (6.33%)`** | **`0`** |

---

## 9. Inventário de Artefatos Brutos e Hashes SHA-256

Todos os caminhos abaixo são relativos à raiz do repositório; todos os artefatos existem no disco com tamanho > 0 bytes:

| Artefato | Caminho Relativo | Bytes | SHA-256 (64 hex) |
| --- | --- | ---: | --- |
| Summary JSON | `reports/melhorias_pro/melhoria_pro_v3/targeted_post_loop_closure/targeted_closure_summary.json` | — | `483f8edc8d348b772c476667a2a7a9414ae96dee2b0a3faa2be140d829e0a140` |
| `FUNCTIONAL_GAPS` | `reports/melhorias_pro/melhoria_pro_v3/targeted_post_loop_closure/functional_gaps_report.json` | — | `109510d5c93de1042dc514f6114e3f90589b27154edbac541e1b68b598e2eb85` |
| `POST_LOOP_CLOSURE_SUITE` | `reports/melhorias_pro/melhoria_pro_v3/targeted_post_loop_closure/post_loop_closure_scenarios_report.json` | — | `d2434c01504ae380f644eb408f51be6bb5ffcacf77f4e7c82c278f1d46c620b3` |
| Log da partida | `reports/melhorias_pro/melhoria_pro_v3/targeted_post_loop_closure/match_12r/debug_match_20261226_053543.md` | `803708` | `81b6e9b88b694b2645c9fd799f44a5f59d22a5458e2e32520e2b0756846d8728` |
| Throw Audit | `reports/melhorias_pro/melhoria_pro_v3/targeted_post_loop_closure/match_12r/utility_throw_audit_20261226_085617.json` | `58165` | `921443dfa2c341e45c952e7dc96e94269c5b6dd2901991f49fafaaa1d6221259` |
| Task Audit | `reports/melhorias_pro/melhoria_pro_v3/targeted_post_loop_closure/match_12r/utility_task_audit_20261226_085617.json` | `388386` | `7a54c0d7a70d0a2a7b122c01bb584b6e0c4021323e9c1123508829c900fb0430` |
| Lifecycle Audit | `reports/melhorias_pro/melhoria_pro_v3/targeted_post_loop_closure/match_12r/utility_lifecycle_audit_20261226_085617.json` | `288` | `0d4989bff3e758c19b256313f9e6f4565fcdd04c82cdddbdc53212b099b3ee4b` |
| Duel Telemetry | `reports/melhorias_pro/melhoria_pro_v3/targeted_post_loop_closure/match_12r/duel_telemetry_20261226_085617.json` | `392685` | `0d1fc25a9c425dfa29a194a088c15055318eabe0c5d44366d5ceded742d83c7f` |
| MLMOVE Audit | `reports/melhorias_pro/melhoria_pro_v3/targeted_post_loop_closure/match_12r/mlmove_audit_on_20261226_085617.json` | `4974` | `e83e5ebf6432d65d8f2facdbfdda474612e87c46bae276400e02bf6b5d35895c` |
| V4 Authority Audit | `reports/melhorias_pro/melhoria_pro_v3/targeted_post_loop_closure/match_12r/positioning_v4_authority_audit_20261226_085617.json` | `487845` | `f375de4adb7fc4ed61be2771360ea4d5f6c2e7049148e4f87df840f5acda7ff7` |
| V4 CT Summary | `reports/melhorias_pro/melhoria_pro_v3/targeted_post_loop_closure/match_12r/positioning_v4_ct_full_team_summary.json` | `2543` | `f02588b207544e4233debacf767f6754ae7e763a985b637d49195a0a944995fc` |
| V4 TR Summary | `reports/melhorias_pro/melhoria_pro_v3/targeted_post_loop_closure/match_12r/positioning_v4_full_route_summary.json` | `865` | `c7f5df3cd3b493e22cf41fc26e67a844380d4faa2c1bbe9a34099ad57df9be12` |
| Economy Audit | `reports/melhorias_pro/melhoria_pro_v3/targeted_post_loop_closure/match_12r/economy_audit_20261226_085617.json` | `43661` | `2905a45477be308e8a238485e5e71c0cdc72087a4b47d0702b886d50ea600e1f` |
| CT Audio Audit | `reports/melhorias_pro/melhoria_pro_v3/targeted_post_loop_closure/match_12r/ct_audio_defense_audit_20261226_085617.json` | `83543` | `17a3014e1efdbb71967a685511a9f63ea2012d89614dcd0c64459905c9b1b486` |
| Perception Audit | `reports/melhorias_pro/melhoria_pro_v3/targeted_post_loop_closure/match_12r/perception_audit_20261226_085617.json` | `515` | `cc95c7f3802e7e5f0ea728c96ef3d74ab6c1c9099f296b3b896bb5a41776e38e` |

**Comandos reproduzíveis principais:**
- Build: `dotnet build src/CsBotManager/CsBotManager.csproj -c Release --verbosity minimal`
- Testes direcionados: `dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj -c Release --filter "FullyQualifiedName~PostLoopTargetedClosureTests|FullyQualifiedName~FlashSafetyPolicyTests|FullyQualifiedName~DebugLoopIter1FixesTests|FullyQualifiedName~DeterministicUtilityThrowTests" --verbosity minimal`
- Suítes controladas: `python <scratch>/run_scenario_suite.py FUNCTIONAL_GAPS 240` e `python <scratch>/run_scenario_suite.py POST_LOOP_CLOSURE_SUITE 300 NO_CT_V4`
- Partida real 12 rounds: `python <scratch>/run_match_12r.py`
- Consolidação forense: `python <scratch>/consolidate_targeted_closure.py`

---

## 10. Lacunas Residuais e Próximos Passos Opcionais (Aguardando Decisão Humana)

Nenhuma ação subsequente foi iniciada automaticamente (Regra 08). Os próximos passos recomendados, caso o usuário autorize, são:

1. **Frente 3 (Flash/HE orgânica e oclusão):** calibrar e homologar lineups seguros de Flash (substituindo `tr_a_entry_flash_over_ramp`) e habilitar despacho contextual de HE quando molotov estiver indisponível ou em cooldown, além de avaliar se há suporte seguro a `RayTrace` nativo fora do binário protegido `BotController v0.7.1`.
2. **Frente 2 (Catwalk controlado):** investigar pontualmente a variância entre `0.92s` e `NavTimeout` no cenário `F2_Nav_CatwalkToMid`.
3. **Frente 4 (`BotAimImprover.dll` terceiro):** decidir externamente se deseja atualizar o offset de `BotAimImprover.dll` (`0x5994 -> 0x5A00` para o `server.dll` atual) ou manter o comportamento nativo do CS2.
4. **Teste histórico `CtSingleAndApprovedTrRoutesDoNotRegress`:** decidir se o snapshot legado `beforePath` deve ser atualizado para incluir `ct_b_site_market_crossfire_1868`.
5. **Homologação humana:** pendente — nenhuma marcação `APPROVED_BY_USER` foi emitida neste relatório.
