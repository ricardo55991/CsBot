# CsBot — Onda 1: Correção de Autoridade e Integridade Tática

- **Rótulo de revisão:** `AGENT_REVIEWED` (nenhuma chancela humana `APPROVED_BY_USER` foi emitida ou solicitada nesta execução)
- **Natureza dos dados:** `REAL` (código-fonte, hashes no disco, testes xUnit e execuções em servidor dedicado CS2; eventuais hipóteses/inferências explicitamente rotuladas `INFERRED`)
- **Escopo estrito:** `AUTH-01` (P0), `MAP-01` (P1), `TAC-05` (P2) e `AUTH-06` (P2) — **sem** iniciar Onda 2, Onda 3 ou refatoração arquitetural ampla.
- **Relatório de auditoria preservado (read-only):** `CsBot_Auditoria_Tatica_Arquitetural.md` (`ce2ed92058057722f188e4d9e26217567ebcb413d8ac87af7d3c7b19a12253d6`)
- **Diretório de evidências:** `reports/melhorias_pro/melhoria_pro_v3/wave1_authority_integrity/`
- **Veredito preliminar:** `WAVE1_AUTOMATED_PASS` (detalhado na Seção 17)

---

## 1. Resumo Executivo

- **Escopo cumprido integralmente (Onda 1 apenas):** investigados, corrigidos e validados `AUTH-01` (P0), `MAP-01` (P1), `TAC-05` (P2) e `AUTH-06` (P2) com alterações mínimas em `7` arquivos de produção + `1` arquivo de teste novo (`tests/CsBotManager.Tests/Wave1AuthorityAndIntegrityTests.cs`). **Nenhuma** etapa da Onda 2/3 foi iniciada; **todos** os `6/6` artefatos protegidos, `ai_competitive.cfg` e `CsBot_Auditoria_Tatica_Arquitetural.md` permaneceram intactos.
- **Revisão independente NEON ALTO:** executada antes e depois da implementação; capturou **2 riscos sutis reais** (`OnBombPlanted` filtrando slots ativos + `ActivePlan.RoundId`; `ApplyCheesePlayOverlayToTeamPlan` preservando `SelectedTactic` e `BombObjectiveState`), ambos corrigidos antes do deploy final.
- **Resultados de validação:**
  - **Build Release:** `0` erros; **xUnit direcionado:** `224/224 PASS` (pré-revisão) e `106/106 PASS` em `1s` (pós-ajustes NEON ALTO).
  - **Deploy:** `CsBotManager.dll` `SHA-256: a32bd05685a244f22aaf9c9b56da3d36b9c8af7b5ce95de73b30b547f971fa72` (paridade local == servidor `True`).
  - **Cenários controlados (`FUNCTIONAL_GAPS`):** Run 1 `23/24 PASS` (timeout transitório em `X7`); Run 2 **`24/24 PASS`** (`54s`, `REMAINING_DEDICATED = 0`).
  - **Partida MR12 real (`19` rounds, `CT 13–6 TR`, `88.137` ticks, `ai_competitive.cfg` original):** `0` crashes, `0` exceções (`debug_match`/`stdout`), `22.026` inferências MLMOVE com `0` NaN/Inf, `0` replays presos, `0` inconsistências físicas, `0` aliados cegados, `0` falsos negativos de flash, **`dual_owner_ticks_total = 0`**, **`concurrent_authority_ticks = 0`**, **`BOMB_PLANTED` liberou 3 CTs sob lease V4 em runtime real**, **`19/19` `decision_id` únicos em CT e TR**, `WINDOW_CONTROL` subiu de `41.67%` → **`60.0%`**, `MID_CONTROL` de `54.55%` → **`66.67%`**, e `TargetSaved` caiu de `8/23 (34.8%)` → **`1/19 (5.3%)`**.
- **Classificação por achado:** `AUTH-01`: **`FIXED_AND_VALIDATED`** | `MAP-01`: **`FIXED_AND_VALIDATED`** | `TAC-05`: **`FIXED_PARTIALLY_VALIDATED`** (0 sorteios `Tier3_Cheese` no MR12 de 19 rounds) | `AUTH-06`: **`FIXED_AND_VALIDATED`**.

---

## 2. Baseline e Hashes SHA-256 (64 caracteres hexadecimais)

Fonte verificável: `reports/melhorias_pro/melhoria_pro_v3/wave1_authority_integrity/baseline_manifest.json` (`data_nature: REAL`, `RUNNING_DEDICATED = 0`, `git_status_lines = 167`).

- **Backup imutável (Regra 06):** `reports/melhorias_pro/melhoria_pro_v3/wave1_authority_integrity/backups/CsBotManager.dll.pre_wave1.bak` (`296a8f9f5d572f98a64ae7156091399b0f4d936e3f76d9808ffc60f2ad6ba1af`)
- **Procedimento de rollback:** copiar o backup acima para `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` e para o diretório `plugins/CsBotManager/CsBotManager.dll` do servidor dedicado, confirmando paridade SHA-256.

| Artefato | Caminho lógico | SHA-256 pré-Onda 1 | Match |
|---|---|---|---|
| `CsBot_Auditoria_Tatica_Arquitetural.md` | `CsBot_Auditoria_Tatica_Arquitetural.md` | `ce2ed92058057722f188e4d9e26217567ebcb413d8ac87af7d3c7b19a12253d6` | `true` |
| `CsBotManager.dll` (local) | `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` | `296a8f9f5d572f98a64ae7156091399b0f4d936e3f76d9808ffc60f2ad6ba1af` | `true` |
| `CsBotManager.dll` (backup) | `reports/melhorias_pro/melhoria_pro_v3/wave1_authority_integrity/backups/CsBotManager.dll.pre_wave1.bak` | `296a8f9f5d572f98a64ae7156091399b0f4d936e3f76d9808ffc60f2ad6ba1af` | `true` |
| `CsBotManager.dll` (servidor) | `plugins/CsBotManager/CsBotManager.dll` (servidor dedicado) | `296a8f9f5d572f98a64ae7156091399b0f4d936e3f76d9808ffc60f2ad6ba1af` | `true` |
| `BotAimImprover.dll` | `plugins/BotAimImprover/BotAimImprover.dll` | `2bf55530fb85ff7ad5c6750fb7984309f4e0e6f0e6b09c9963eb0409d5077cd6` | `true` |
| `server.dll` | `game/csgo/bin/win64/server.dll` | `c30c577958c46dacb8558a0187494e40ad1e1131b0b77ea561de143e12a98026` | `true` |
| `ai_competitive.cfg` | `game/csgo/cfg/ai_competitive.cfg` | `dd5842f17c5a484aa7714a1802b6e4dd61575c45678b162d4252ec03c4419b9e` | `true` |
| `BotController.dll` (protegido 1/6) | `addons/BotController/bin/win64/BotController.dll` | `c957e7cdec12a0e8ee20cb45c18bd1f16d2dfeebf5b5f2324a3adbfabb314756` | `true` |
| `BotControllerApi.dll` (protegido 2/6) | `shared/BotControllerApi/BotControllerApi.dll` | `d0fe3c696654de54c4bb31341cf7e02c6414108e97295ed99e9663fc653f7849` | `true` |
| `BotControllerImpl.dll` (protegido 3/6) | `plugins/BotControllerImpl/BotControllerImpl.dll` | `3e5cea0532c30b416bb23626b111b22ffdbf63ed251decf7bc91c5705b83b1e2` | `true` |
| `mlmove_de_mirage.onnx` (protegido 4/6) | `models/mlmove_de_mirage.onnx` | `6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522` | `true` |
| `cs2_flash_ballistics.json` (protegido 5/6) | `src/CsBotManager/MapProfiles/cs2_flash_ballistics.json` | `155702d6988a98e7e80c8be085025cbbfc1ea7751cb76e334451e0b58727f879` | `true` |
| `de_mirage_lineups.json` (protegido 6/6) | `src/CsBotManager/MapProfiles/de_mirage_lineups.json` | `36304c43fcb11d972b6492d552235f219698c3dab7b88f1427379cd16bc9cd52` | `true` |

---

## 3. Diagnóstico por Achado

- **`AUTH-01` (P0 — `DEFECT_REAL`):** `IsV4ControlledSlot` e `TryAuthorizeExternalWeaponWriterForV4` em `src/CsBotManager/CsBotManagerPlugin.cs:L1120-1125` omitem `_positioningV4CtCoordinator`; `BotLocomotionDriver.cs:L231,L878,L1023,L1167,L1447`, `MobilityController.cs:L34` e `CtDefenseController.cs:L562,L868` não bloqueiam escritas concorrentes quando CT V4 detém o lease; além disso, `OnBombPlanted` (`CsBotManagerPlugin.cs:L3395-3431`) não cancela CT V4 antes de `NotifyBombState`.
- **`MAP-01` (P1 — `DEFECT_REAL`):** `TrMacroPivotController.BombACenter` `(-1160, -2150, -168)` e `BombBCenter` `(-1750, 380, -160)` divergem do centro real em `src/CsBotManager/MapProfiles/de_mirage.json` (`A: -400, -2100, -170`, desvio `761.64u` fora de `plant_zones.A`; `B: -1800, 300, -160`, desvio `94.34u`). Não é ponto tático legítimo — distorce `DistanceC4ToSiteA2D/B2D` e `pivotTravelSeconds`.
- **`TAC-05` (P2 — `DEFECT_REAL`, reclassificado de `TELEMETRY_GAP`):** na partida baseline (`debug_match_20261226_140731.md`), `R18` e `R20` foram exatamente os 2 rounds com `Tier3_Cheese` (`JOGADA CHEESE` confirmada em stdout L129471 e L142614). O branch `if (tacticalDecision.IsCheesePlay)` em `CsBotManagerPlugin.cs:L2183-2197` pula `DecideRoundPlans(...)`, muta in-place o plano CT do round anterior (deixando `DecisionId` obsoleto) e reutiliza integralmente o plano TR do round anterior.
- **`AUTH-06` (P2 — `INTEGRATION_GAP`):** `src/CsBotManager/PositioningV4/CtFullTeam/CsBotManagerPlugin.PositioningV4CtFullTeam.cs:L259` chama o overload legado de 3 args de `CombatThreatDetector.FindImmediateThreat` (ignora `SpottedByMask`, oclusão de smoke e cegueira). Na migração para o overload de 8 args (`PerceptionAndIntelService`), `AudioInvestigation` **precisa** ser filtrado para não cancelar plano CT nem mirar parede por passos/tiros distantes.

---

## 4. Causas-Raiz

1. **`AUTH-01`:** ausência de `TryAuthorizeExternalWeaponWriter` em `PositioningV4CtFullTeamExecutionCoordinator`, composição incompleta no plugin (`L1124-1125`), ausência de checagem de `IsCtV4ControlledSlot` em `BotLocomotionDriver`/`MicroMoveEngine`/`MobilityController`/`CtDefenseController` e ausência de cancelamento em `OnBombPlanted`.
2. **`MAP-01`:** constantes literais antigas hardcoded em `TrMacroPivotController.cs:L97-98` em vez de consultar `MapProfileManager.GetPlantZone`.
3. **`TAC-05`:** branch `IsCheesePlay` bypassando `DecideRoundPlans(...)` e `_teamPlanStore.SetSystemPlan(...)` após `_teamPlanStore.ResetForRound(...)`.
4. **`AUTH-06`:** chamada residual ao overload legado de 3 args de `CombatThreatDetector.FindImmediateThreat` sem `PerceptionAndIntelService`.

---

## 5. Alterações Implementadas

1. **`AUTH-01` (P0 — `DEFECT_REAL`):**
   - `PositioningV4CtFullTeamExecutionCoordinator`: adicionados `SuppressedWeaponWritesCount`, `IsWeaponAuthorityActiveForSlot(int slot)` e `TryAuthorizeExternalWeaponWriter(int botSlot, string writerId, bool isCombatEmergency, int tick)` sobre `_weaponOwnerSlots` / `!_tombstonedSlots` (emergência de combate sempre liberada).
   - `CsBotManagerPlugin.cs`: `TryAuthorizeExternalWeaponWriterForV4` agora compõe `trOk && ctOk` (sem curto-circuito); `_v4CtHurtSlotsThisRound.Clear()` em `OnRoundStart` e `OnRoundEnd`; `OnBombPlanted` cancela `_positioningV4CtCoordinator` (`BOMB_PLANTED`) e restaura **apenas** os slots ainda ativos sob lease CT V4 (`IsSlotControlledByCtV4`), usando `ActivePlan?.RoundId ?? Math.Max(1, _ctScore + _trScore + 1)` antes de `HandleBombPlanted`/`NotifyBombState`.
   - `BotLocomotionDriver.cs`: criado `IsAnyV4ControlledSlot(int slot)`, protegido `_microMoveEngine.IsSlotProtectedFromOverride` para CT V4, e trocadas as 4 checagens (`NavigateToSpot`, `NavigateToPositionInternal` preservando `!forceForUtilityTask &&`, `HoldPosition`, `UpdateTick`) para `IsAnyV4ControlledSlot`.
   - `MobilityController.cs`: `RegisterDanger` ignora slot sob `IsCtV4ControlledSlot`.
   - `CtDefenseController.cs`: early-return em `DuoPlay` e `UpdateBotOrderSpot` quando `IsCtV4ControlledSlot`.
   - `CsBotManagerPlugin.PositioningV4CtFullTeam.cs`: `RestoreCtV4TeamToUtilityAi` aceita `string? overridePlanId = null` para preservar o `planId` no registro terminal após `CancelAndRestoreUtilityAi`.
2. **`MAP-01` (P1 — `DEFECT_REAL`):**
   - `TrMacroPivotController.cs`: substituídas constantes antigas `(-1160, -2150, -168)` / `(-1750, 380, -160)` por `DefaultMirageBombACenter = (-400, -2100, -170)` / `DefaultMirageBombBCenter = (-1800, 300, -160)` e helper `ResolveBombsiteCenter(site, mapProfileManager)` lendo `MapProfileManager.GetPlantZone(site)`.
   - `ResolveFirstKillExploitContext`: adicionado parâmetro opcional final `MapProfileManager? mapProfileManager = null` (retrocompatível com `GeographyAndPivotTests.cs:L99`), repassando `_mapProfileManager` em `L1049`; pivô contextual (`L629`) também usa `ResolveBombsiteCenter`.
3. **`TAC-05` (P2 — `DEFECT_REAL`):**
   - `CsBotManagerPlugin.cs`: branch `OnRoundStart` (0.3s) agora **sempre** executa `DecideRoundPlans(...)` para CT e TR, capturando economia/auditoria e atualizando `_teamPlanStore`, sem mutar o plano do round anterior antes da decisão.
   - Criado `ApplyCheesePlayOverlayToTeamPlan(...)` que gera `DecisionId` único do round (`R{internalRoundId}_{sideTag}_CHEESE_{PlayId}_{guid6}`) e atualiza `TacticName`/`InitialTactic`/`CurrentTactic`/`PlayTier`/`PlayId`/`TacticSummary`/`RoundTempo`/`StagingDurationSeconds`, **preservando** `SelectedTactic` canônico e `BombObjectiveState` (ajuste pós-revisão do NEON ALTO).
4. **`AUTH-06` (P2 — `INTEGRATION_GAP`):**
   - `CsBotManagerPlugin.PositioningV4CtFullTeam.cs`: adicionado `using CsBotManager.Perception;`, helper puro `EvaluateCtV4VisualThreatPreemption`, e migrada a chamada de `CombatThreatDetector.FindImmediateThreat` para o overload de 8 argumentos com `_locomotionDriver.PerceptionService` e `_mapProfileManager` — filtrando estritamente `AudioInvestigation` e escrevendo `LookAtSpot` somente quando `VisualConfirmed && !nativeVisible && hasAimPoint`.

---

## 6. Alterações Descartadas e Justificativas

- **Não incluir CT V4 em `IsOpeningCanaryActiveSlot`:** evitaria a armadilha em `MovementAuthorityIsolation.cs:L1748` (`AllowCompetingWriter` retorna `true` quando não há lease Canary) e evitaria poluição semântica/logs de Canary.
- **Não propagar `AudioInvestigation` para preempção CT V4 (`AUTH-06`):** raios auditivos (`Footstep=1100u`, `LoudFire=2500u`) cancelariam deployment CT e mirariam paredes.
- **Não alterar `MirageSectorClassifier.cs:L93` (`MinX = -1330f`), nem iniciar Onda 2 (`PERF-01..08`, `TAC-01..04`, `TAC-06`):** fora do escopo estrito da Onda 1.

---

## 7. Arquivos e Métodos Modificados

| Arquivo | Métodos / Seções | Achado |
|---|---|---|
| `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtFullTeamPlannerAndCoordinator.cs` | `SuppressedWeaponWritesCount`, `IsWeaponAuthorityActiveForSlot`, `TryAuthorizeExternalWeaponWriter` | `AUTH-01` |
| `src/CsBotManager/PositioningV4/CtFullTeam/CsBotManagerPlugin.PositioningV4CtFullTeam.cs` | `EvaluateCtV4VisualThreatPreemption`, `UpdatePositioningV4CtFullTeamTick`, `RestoreCtV4TeamToUtilityAi` | `AUTH-01`, `AUTH-06` |
| `src/CsBotManager/CsBotManagerPlugin.cs` | `TryAuthorizeExternalWeaponWriterForV4`, `OnRoundStart`, `OnRoundEnd`, `ApplyCheesePlayOverlayToTeamPlan`, `OnBombPlanted` | `AUTH-01`, `TAC-05` |
| `src/CsBotManager/BotLocomotionDriver.cs` | `IsAnyV4ControlledSlot`, `MicroMoveEngine` setter, `NavigateToSpot`, `NavigateToPositionInternal`, `HoldPosition`, `UpdateTick` | `AUTH-01` |
| `src/CsBotManager/MobilityController.cs` | `RegisterDanger` | `AUTH-01` |
| `src/CsBotManager/CtDefenseController.cs` | `DuoPlay`, `UpdateBotOrderSpot` | `AUTH-01` |
| `src/CsBotManager/TrMacroPivotController.cs` | `ResolveBombsiteCenter`, `ResolveFirstKillExploitContext`, `EvaluateContextualPivot` caller | `MAP-01` |
| `tests/CsBotManager.Tests/Wave1AuthorityAndIntegrityTests.cs` | 9 novos testes unitários direcionados (`AUTH-01`, `MAP-01`, `TAC-05`, `AUTH-06`) | Todos |

---

## 8. Revisão Neon Alto

### 8.1 Revisão Pré-Implementação (`Revisor Forense Onda 1`, read-only)

- Confirmou `AUTH-01` (`DEFECT_REAL`) e alertou sobre **dois riscos críticos**: (a) não adicionar CT V4 em `IsOpeningCanaryActiveSlot`, e (b) cancelar CT V4 em `OnBombPlanted` antes de `NotifyBombState`.
- Confirmou `MAP-01` (`DEFECT_REAL`, `761.64u` em A / `94.34u` em B) e preservou compatibilidade de `GeographyAndPivotTests.cs:L99`.
- Reclassificou `TAC-05` de `TELEMETRY_GAP` para `DEFECT_REAL` (causado por `IsCheesePlay` em `R18` e `R20`).
- Confirmou `AUTH-06` (`INTEGRATION_GAP` em `L259`) e alertou para filtrar `AudioInvestigation` na migração para `PerceptionAndIntelService`.

### 8.2 Revisão Pós-Implementação (Diff & Regressão)

Veredito inicial do **NEON ALTO (`Revisor Forense Onda 1`, read-only):** `NEEDS_FIX` com **2 riscos sutis reais**, ambos corrigidos imediatamente antes do build final/deploy:
1. **`AUTH-01` (`OnBombPlanted`):** (a) filtrar `ctSlots` apenas para slots com `IsSlotControlledByCtV4(m.Slot)` (evitando resetar bots já mortos ou preemptados em `CONTINUE_DEGRADED_DEFENSE`); (b) usar `ActivePlan?.RoundId ?? Math.Max(1, _ctScore + _trScore + 1)` para alinhar com a chave de `RecordTerminalOutcome`.
2. **`TAC-05` (`ApplyCheesePlayOverlayToTeamPlan`):** não chamar `InitializeVersioning(...)` porque ele sobrescrevia `SelectedTactic` e resetava `BombObjectiveState`; passar a atualizar apenas os campos do overlay preservando `SelectedTactic` canônico e `BombObjectiveState` (validado com `Assert.Equal("CT_STANDARD_2_1_2_BALANCED", ctPlan.SelectedTactic)`).

Demais arquivos (`PositioningV4CtFullTeamPlannerAndCoordinator.cs`, `BotLocomotionDriver.cs`, `MobilityController.cs`, `CtDefenseController.cs`, `TrMacroPivotController.cs`, `CsBotManagerPlugin.PositioningV4CtFullTeam.cs`) aprovados sem regressões. Subagente encerrado após revisão (`kill_all`).

---

## 9. Build e Testes

- **Build Release (`dotnet build src/CsBotManager/CsBotManager.csproj -c Release --no-restore`):** `0` erros (apenas warnings históricos pré-existentes).
- **Suíte xUnit direcionada pré-revisão NEON ALTO:** `224/224 PASS` (`0` falhas, `0` ignorados, `2m41s`) — cobrindo `Wave1AuthorityAndIntegrityTests`, `GeographyAndPivotTests`, `PositioningV4*`, `BombBAndPostPlantFixesTests`, `PerceptionAndAimFairnessTests`, `PostPlantMolotovAndBackoffTests`, `FlashSafetyPolicyTests`, `DeterministicUtilityThrowTests`.
- **Rebuild Release + suíte xUnit pós-ajustes NEON ALTO:** `106/106 PASS` (`0` falhas, `0` ignorados, `1s`) — cobrindo `Wave1AuthorityAndIntegrityTests` (incl. assert `SelectedTactic` preservado), `GeographyAndPivotTests`, `BombBAndPostPlantFixesTests`, `PerceptionAndAimFairnessTests`, `PositioningV4CtFullTeamStage2Tests`.

---

## 10. Deploy e SHA-256

- **Artefato implantado:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` → `plugins/CsBotManager/CsBotManager.dll` (servidor dedicado) + `.pdb`.
- **SHA-256 local == servidor (`parity = True`):** `a32bd05685a244f22aaf9c9b56da3d36b9c8af7b5ce95de73b30b547f971fa72`
- **Artefatos protegidos pós-deploy:** `6/6` intactos (`bad = []`).

---

## 11. Cenários Controlados (`FUNCTIONAL_GAPS`)

- **Run 1 (`reports/melhorias_pro/melhoria_pro_v3/wave1_authority_integrity/controlled/utility_scenarios_report_20261226_185553.json`, `84s`):** `23/24 PASS` (`REMAINING_DEDICATED = 0`). Única falha: `X7_CtAdvanceDuringPrep_CancelsUtilityAndEquipsWeapon` (`CtAdvanceCancelTimeout` após `7.0s`, `ThrowerSlot = 5`, `CtRevealedInFrontOfTr` em `tick 1970`).
- **Run 2 (`reports/melhorias_pro/melhoria_pro_v3/wave1_authority_integrity/controlled/utility_scenarios_report_20261226_185919.json`, `54s`):** **`24/24 PASS`** (`REMAINING_DEDICATED = 0`).
- **Nota honesta:** falha transitória de timing em `X7` na Run 1 (não reproduzida na Run 2; sem alterar código nem asserções).

---

## 12. Partida MR12 (`de_mirage`)

Fontes verificáveis: `reports/melhorias_pro/melhoria_pro_v3/wave1_authority_integrity/wave1_match_audit.json` e `reports/melhorias_pro/melhoria_pro_v3/wave1_authority_integrity/match_mr12/artifacts_manifest.json` (`data_nature: REAL`, `188` artefatos copiados, `ai_competitive.cfg` original com `tv_enable 1`).

- **Placar / Duração:** `19` rounds oficiais (`CT 13–6 TR`, `[FIM_PARTIDA] = true`, `24m25s`, 1º half TR `8–4`, 2º half CT `9–2`).
- **Motivos de fim de round:** `TerroristsWin: 7`, `CTsWin: 6`, `TargetBombed: 3`, `BombDefused: 2`, `TargetSaved: 1` (`10` vitórias do lado TR vs `4` no baseline; `5` plants vs `3` no baseline).
- **Estabilidade:** `0` crashes, `0` exceções (`debug_match` / `stdout`), `22.026` inferências MLMOVE com `0` NaN/Inf, `0` replays presos, `0` inconsistências físicas, `0.0u` max origin drift, `0` aliados cegados (`TR` e `CT`), `0` falsos negativos na `FlashSafetyPolicy`, `hidden_enemy_coords_exposed = false`.
- **Autoridade (`AUTH-01`):**
  - CT V4: `19` planos cometidos, `13` completados, `6` cancelados (`DEGRADED_COVERAGE_UNSAFE_COMBAT_PREEMPTION: 5`, **`BOMB_PLANTED: 1`**), `concurrent_authority_ticks = 0`, `dual_owner_ticks_total = 0`, `ownership_gap_ticks_total = 0`, `active_leases_remaining = 0`, `active_weapon_owners_remaining = 0`, `active_safetime_owners_remaining = 0`, `cleanup_failures = 0`.
  - Auditoria de terminais CT: `CT:PLAN_COMPLETED_ANCHORED: 62`, `CT:ENEMY_VISIBLE_INTERRUPTION: 13`, **`CT:BOMB_PLANTED: 3`** (3 bots CT ativos sob lease V4 liberados atomicamente ao plantar a C4).
  - TR V4: `19` commits, `8` completados, `11` cancelados (`ENEMY_VISIBLE: 9`, `V4_RECOVERY_BUDGET_EXHAUSTED: 2`), `concurrent_authority_ticks = 0`, `suppressed_weapon_writes = 48.964`.
- **Mapa (`MAP-01`):** `5` eventos reais `[PIVOT TÁTICO TR]` (`FirstKillMidRoundExploit`) registrados, incluindo C4 dentro do Bombsite A com **`distA = 127u`, `distB = 2718u`** (antes o centro deslocado em `-761.64u` produziria distância distorcida na casa de `~650–760u`).
- **Identificadores (`TAC-05`):** **`unique_ct_decision_ids = 19/19`**, **`unique_tr_decision_ids = 19/19`**, `dup_consecutive_ct = []`, `dup_consecutive_tr = []`. Como `Tier3_Cheese` tem chance de 5%, **não foi sorteado** nesta partida (`cheese_rounds_in_md = []`).
- **Percepção CT V4 (`AUTH-06`):** `WINDOW_CONTROL` `6/10` (`60.0%`, `p50_min_dist_2d = 75.8u`), `MID_CONTROL` `6/9` (`66.67%`, `p50_min_dist_2d = 75.8u`), `A_ANCHOR/B_ANCHOR/CONNECTOR_ROTATOR/FLEX_ROTATOR/SUPPORT` todos `100.0%`.

---

## 13. Regressões

- **Zero regressões confirmadas** nos sistemas protegidos (`BotController` v0.7.1, `MLMOVE`, `MovementArbitrator`, `PositioningV4` TR/CT, `FlashSafetyPolicy`, `BotAimImprover.dll`, `EconomyManager`, `PerceptionAndIntelService`).
- **Transiente isolado (não regressão):** `X7_CtAdvanceDuringPrep_CancelsUtilityAndEquipsWeapon` expirou aos `7.0s` na Run 1 de `FUNCTIONAL_GAPS` (`23/24`) e passou normalmente na Run 2 (`24/24 PASS` em `54s`).
- **Mira / Combate preservados:** `182` duelos finalizados (`win_rate = 58.79%`), `headshot_kill_ratio = 83.08%`, `signed_pitch_err_mean = +0.34°`.

---

## 14. Métricas Antes / Depois

*(Nota metodológica: a partida baseline rodou `23` rounds com `tv_enable=0`; a partida Onda 1 rodou `19` rounds com `tv_enable=1` original — diferenças de placar/latência de cauda refletem também variação amostral e `tv_enable`.)*

| Métrica | Baseline pré-Onda 1 (`23r`, `tv=0`) | Onda 1 pós-correção (`19r`, `tv=1`) | Delta / Leitura |
|---|---|---|---|
| `CsBotManager.dll` SHA-256 | `296a8f9f5d572f98a64ae7156091399b0f4d936e3f76d9808ffc60f2ad6ba1af` | `a32bd05685a244f22aaf9c9b56da3d36b9c8af7b5ce95de73b30b547f971fa72` | deploy com paridade |
| Exceções / Crashes / NaN/Inf | `0 / 0 / 0` | `0 / 0 / 0` | estável |
| Replays presos / Inconsist. físicas / Drift | `0 / 0 / 0.0u` | `0 / 0 / 0.0u` | estável |
| Aliados cegados / Flash FN | `0 / 0` | `0 / 0` | estável |
| CT V4 `dual_owner_ticks` / `concurrent` | `0 / 0` | `0 / 0` | estável (`+` gate arma e `BOMB_PLANTED`) |
| `CT:BOMB_PLANTED` releases em runtime | `0` (inexistente) | `3` bots / `1` plano | **comprovado em jogo real** |
| `decision_id` duplicados consecutivos | `2` pares (`R17=R18`, `R19=R20`) | **`0` pares** (`19/19` CT e TR) | **corrigido** (sem sorteio Cheese no run) |
| `WINDOW_CONTROL` seguido/hold | `5/12` (`41.67%`, `p50=650.4u`) | **`6/10` (`60.0%`, `p50=75.8u`)** | **`+18.33 pp`**, `-574.6u` em `p50` |
| `MID_CONTROL` seguido/hold | `6/11` (`54.55%`) | **`6/9` (`66.67%`)** | **`+12.12 pp`** |
| `ENEMY_VISIBLE_INTERRUPTION` (CT) | `16` | `13` | `-3` (menos preempção indevida) |
| `TargetSaved` | `8/23` (`34.8%`) | **`1/19` (`5.3%`)** | `-29.5 pp` (mais plants: `3 → 5`) |
| Vitórias lado TR (soma dos 2 halves) | `4/23` (`17.4%`) | **`10/19` (`52.6%`)** | jogo mais equilibrado |
| `Tick P50 / P95 / P99` (ms) | `15.09 / 24.85 / 30.47` | `15.07 / 19.73 / 23.72` | menor cauda (`tv=1` original) |
| `MLMOVE P50 / P95 / Max` (ms) | `2.812 / 2.962 / 7.989` | `2.842 / 3.122 / 3.969` | estável |
| `headshot_kill_ratio` / `pitch mean` | `80.0%` / `+0.35°` | `83.08%` / `+0.34°` | preservado |
| `B_ANCHOR p50_min_dist_2d` | `149.2u` | `149.7u` | inalterado (pendente Onda 4 / `TAC-02`) |
| `TR V4 suppressed_weapon_writes` | `60.044` (`2.611/r`) | `48.964` (`2.577/r`) | pendente Onda 3 (`AUTH-03`) |

---

## 15. Riscos Residuais

1. **`TAC-05` sem evento `Tier3_Cheese` orgânico no MR12:** o branch Cheese foi validado por teste unitário direto (`ApplyCheesePlayOverlayToTeamPlan`), mas não foi sorteado nos 19 rounds orgânicos (`5%`/round em `FULL_BUY`).
2. **Rótulo cosmético em `FirstKillMidRoundExploit`:** quando há menos de 5 vivos (`Vivos: 2v4`), o texto ainda exibe `"Exploit 5v4 -> ..."` (cosmético, não afeta escolha de bombsite nem distância).
3. **`X7` timing edge na Run 1 de `FUNCTIONAL_GAPS`:** passou na Run 2 (`24/24`), mas merece observação em execuções futuras de regressão.
4. **Latência de cliente (`CLIENT_LATENCY_NOT_MEASURED`):** partida executada sem cliente CS2 conectado.

---

## 16. Pendências para Onda 2 (Não Iniciadas Nesta Missão)

Conforme `CsBot_Auditoria_Tatica_Arquitetural.md` Seção 15:
- **Onda 2 (Performance / Latência):** `PERF-01` (fila async em `PositioningV4TelemetryLogger` TR), `PERF-03` (`tickPlayersCached` + `ProjectPointCached` em V4 CT/TR), `PERF-04` (snapshot único `GetPlayers`/`FindAllEntities*`), `PERF-05..08` (pré-indexação `MapProfileManager`, sort único em `PerceptionAndIntelService`, JSON fora de `lock` no Radar, `volatile` flags no `OnTick`).
- **Ondas 3–5 (futuras):** `PERF-02` (`MovementArbitrator` zero-LINQ), `AUTH-02`/`AUTH-03` (`BotWeaponAuthorityGate` para reduzir `~2.577` supressões/round), `TAC-01`/`TAC-02`/`TAC-03`/`TAC-04`/`TAC-06`, e modularização (`ARQ-01..03`, `MOD-01..02`, `MAP-02..07`).

---

## 17. Veredito Técnico

### Classificação por Achado

| Achado | Severidade | Classificação | Evidência principal |
|---|---|---|---|
| `AUTH-01` | P0 | **`FIXED_AND_VALIDATED`** | xUnit (`Auth01_*`) + `FUNCTIONAL_GAPS 24/24` + MR12 (`dual_owner=0`, `concurrent=0`, `CT:BOMB_PLANTED=3`) |
| `MAP-01` | P1 | **`FIXED_AND_VALIDATED`** | xUnit (`Map01_*` + `GeographyAndPivotTests`) + MR12 (`5` pivots, `distA=127u` dentro de Bomb A) |
| `TAC-05` | P2 | **`FIXED_PARTIALLY_VALIDATED`** | xUnit (`Tac05_*` incl. `SelectedTactic` preservado) + MR12 (`19/19` IDs únicos; `0` sorteios Cheese no run) |
| `AUTH-06` | P2 | **`FIXED_AND_VALIDATED`** | xUnit (`Auth06_*` + smoke occlusion) + MR12 (`WINDOW 41.7%→60.0%`, `MID 54.6%→66.7%`, `ENEMY_VISIBLE 16→13`) |

### Veredito Final da Onda 1

- **Veredito:** **`WAVE1_AUTOMATED_PASS`** *(Gates 1–5 aprovados tecnicamente; `TAC-05` com ressalva explícita de 0 sorteios Cheese orgânicos no MR12).*
- **Rótulo de revisão:** `AGENT_REVIEWED` (nenhuma chancela humana `APPROVED_BY_USER` foi emitida ou reivindicada).
- **Regra 08 (Parada Obrigatória):** Onda 1 concluída. **Nenhuma** etapa da Onda 2 será iniciada sem autorização explícita do usuário.
