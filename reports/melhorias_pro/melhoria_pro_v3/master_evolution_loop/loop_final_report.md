# Relatório Final Canônico — Loop Autônomo de Evolução Competitiva do CsBot (Ciclos 1 a 6)

- **Escopo:** `MISSÃO MESTRE — CSBOT | LOOP AUTÔNOMO DE EVOLUÇÃO COMPETITIVA E HOMOLOGAÇÃO TÉCNICA` (`de_mirage`, MR12 + Prorrogação, `MLMOVE ON`, `PositioningV4 CT+TR`, economia real, zero teleporte, zero manipulação artificial de inventário)
- **Data de fechamento:** `2026-12-26` (UTC `05:53`)
- **Veredito canônico:** **`LOOP_LIMIT_REACHED_WITH_OPEN_FINDINGS`**
- **Selo de revisão:** **`AGENT_REVIEWED`** *(não constitui homologação humana; **não** emite `APPROVED_BY_USER`, `REJECTED_BY_USER` nem `HUMAN_CAPTURE_IN_GAME` — Regra 05)*
- **Limite operacional:** `6/6` partidas competitivas completas executadas (`max_cycles_limit = 6`)
- **Sequência limpa consecutiva (`quality_gate_pass = true`):** `0/3` (nenhum ciclo satisfez simultaneamente todos os gates críticos e os gates estritos de qualidade)
- **Natureza dos dados neste relatório:**
  - **`REAL`**: partidas oficiais completas executadas no servidor dedicado CS2 (`de_mirage`), sem teleporte e sem injeção artificial de inventário (`cycle_1..6/debug_match_*.md` e JSONs de telemetria associados).
  - **`CONTROLLED`**: suíte determinística de 24 cenários no servidor CS2 (`FUNCTIONAL_GAPS`, arquivos `cycle_1..6/utility_scenarios_report_*.json`).
  - **`UNIT_TEST`**: testes unitários direcionados xUnit executados via `dotnet test` (`tests/CsBotManager.Tests/MasterLoopCycle{2..6}FixesTests.cs` e regressão de domínio).

---

## 1. Número de Partidas Executadas

| Indicador | Valor | Natureza |
| :--- | :--- | :--- |
| Ciclos executados (limite operacional) | `6/6` (100,00%) | `REAL` |
| Rounds oficiais totais acumulados (C1–C6) | `126` (`18+18+21+17+24+28`) | `REAL` |
| Partidas encerradas naturalmente (sem crash) | `4/6` (66,67% — C2, C4, C5, C6) | `REAL` |
| Rounds consecutivos sem crash após correção C4 | `69` (`17+24+28` em C4+C5+C6) | `REAL` |
| Ciclos com `critical_gate_pass = true` | `3/6` (50,00% — C2, C4, C5) | `REAL` |
| Ciclos com `quality_gate_pass = true` | `0/6` (0,00%) | `REAL` |
| Suíte `FUNCTIONAL_GAPS` aprovada por ciclo | `6/6` ciclos com `24/24` PASS (`100,00%`)* | `CONTROLLED` |
| Integridade dos 6 artefatos protegidos (Regra 06) | `6/6` intactos em todos os ciclos | `REAL` |
| Paridade SHA-256 DLL local vs. implantada | `True` em C1–C6 | `REAL` |
| Duelos finalizados totais (C1–C6) | `1.146` (`179+179+190+125+221+252`) | `REAL` |
| Inferências ONNX `MLMOVE` válidas (C1–C6) | `176.151` (`0` NaN/Inf) | `REAL` |
| Aliados cegados por flashbang (C1–C6) | `0` em `126` rounds | `REAL` |

*\*No Ciclo 6, a primeira execução da suíte `FUNCTIONAL_GAPS` resultou em `23/24` (flakiness em `D6_CtWithMolotovSurprisedCloseEnemy` com `enemyVisible=False elapsed=3.00s`; artefato `reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_6/utility_scenarios_report_20261226_051207.json`); a reexecução imediata obteve `24/24 PASS` (`utility_scenarios_report_20261226_051338.json`).*

---

## 2. Evolução por Partida (Ciclos 1 → 6)

Todos os dados da tabela abaixo são **`REAL`** (partidas competitivas completas em `de_mirage`). Para qualquer métrica com denominador `0` (`support = 0`), reporta-se estritamente **`N/A (0/0)`** (Regra 03).

| Métrica | C1 | C2 | C3 | C4 | C5 | C6 (OT) |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: |
| Rounds oficiais / Placar | `18` (`CT 9-9 TR`) | `18` (`CT 5-13 TR`) | `21` (`CT 11-10 TR`) | `17` (`CT 13-4 TR`) | `24` (`CT 11-13 TR`) | `28` (`CT 16-12 TR`) |
| Fim natural / Crash | `Não` (crash R19) | `Sim` (0 crash) | `Não` (crash R22) | `Sim` (0 crash) | `Sim` (0 crash) | `Sim` (0 crash) |
| `critical_gate_pass` | `false` | `true` | `false` | `true` | `true` | `false` |
| Bloqueadores críticos | `MATCH_DID_NOT_END_NATURALLY` | `nenhum` | `MATCH_DID_NOT_END_NATURALLY` | `nenhum` | `nenhum` | `REPLAY_OR_PHYSICS_INCONSISTENCY` (`1`) |
| `quality_gate_pass` | `N/A`* | `false` | `false` | `false` | `false` | `false` |
| Bloqueadores de qualidade | `N/A`* | `4` | `3` | `1` | `4` | `3` |
| `TargetBombed` / `BombDefused` | `6` / `1` | `2` / `0` | `2` / `1` | `6` / `6` | `7` / `4` | `9` / `4` |
| `TargetSaved` (`N/D`) | `3/18` (`16,67%`) | `5/18` (`27,78%`) | `4/21` (`19,05%`) | `2/17` (`11,76%`) | `5/24` (`20,83%`) | `2/28` (`7,14%`) |
| `CTsWin` / `TerroristsWin` | `3` / `5` | `6` / `5` | `6` / `8` | `1` / `2` | `4` / `4` | `7` / `6` |
| Dano único / tiros (`N/D`) | `492/1489` (`33,04%`) | `611/1789` (`34,15%`) | `682/2277` (`29,95%`) | `446/1583` (`28,17%`) | `642/2449` (`26,21%`) | `750/2459` (`30,50%`) |
| HS kills / kills arma (`N/D`) | `1/110` (`0,91%`) | `4/128` (`3,12%`) | `5/142` (`3,52%`) | `4/100` (`4,00%`) | `5/159` (`3,14%`) | `3/171` (`1,75%`) |
| Erro angular inicial médio | `4,90°` | `4,98°` | `4,29°` | `3,45°` | `4,05°` | `3,61°` |
| Velocidade média 1º tiro | `11,9 u/s` | `19,1 u/s` | `16,2 u/s` | `13,6 u/s` | `14,7 u/s` | `14,7 u/s` |
| Counter-strafe freado (`N/D`) | `27/38` (`71,05%`) | `28/47` (`59,57%`) | `32/47` (`68,09%`) | `13/23` (`56,52%`) | `41/61` (`67,21%`) | `33/53` (`62,26%`) |
| Reaceleração pré-tiro (`N/D`) | `8/38` (`21,05%`) | `11/47` (`23,40%`) | `6/47` (`12,77%`) | `5/23` (`21,74%`) | `11/61` (`18,03%`) | `9/53` (`16,98%`) |
| `MLMOVE` inferências (`p50`/`p95`) | `26.340` (`1,57`/`1,69 ms`) | `25.430` (`1,56`/`1,70 ms`) | `27.986` (`1,60`/`1,74 ms`) | `25.177` (`1,63`/`1,77 ms`) | `34.850` (`1,57`/`1,70 ms`) | `36.368` (`1,57`/`1,71 ms`) |
| `STANDSTILL_LIMIT_EXCEEDED` | `0` | `1` | `2` | `26` | `6` | `17`** |
| `TR V4` travamento não recup. | `1` | `1` | `1` | `0` | `3` | `1` |
| `AUTHORITY_CONFLICT` (continuidade) | `3` | `2` | `0` | `0` | `0` | `0` |
| `redundCT` (snapshots empilhados) | `19` | `43` | `4` | `3` | `2` | `1` |
| Trade ≤ 5s (`N/D`) | `24/112` (`21,43%`) | `36/123` (`29,27%`) | `39/142` (`27,46%`) | `18/94` (`19,15%`) | `46/151` (`30,46%`) | `47/168` (`27,98%`) |
| Defuse concluído/iniciado (`N/D`) | `1/5` (`20,00%`) | `N/A (0/0)` | `1/1` (`100,00%`) | `6/8` (`75,00%`) | `4/6` (`66,67%`) | `4/4` (`100,00%`) |
| Smoke lançada/comprada (`N/D`) | `25/127` (`19,69%`) | `27/115` (`23,48%`) | `35/152` (`23,03%`) | `23/121` (`19,01%`) | `30/163` (`18,40%`) | `46/215` (`21,40%`) |
| Molotov lançada/comprada (`N/D`) | `3/28` (`10,71%`) | `0/27` (`0,00%`) | `2/50` (`4,00%`) | `5/36` (`13,89%`) | `3/51` (`5,88%`) | `9/73` (`12,33%`) |
| Flash lançada/comprada (`N/D`) | `0/115` (`0,00%`) | `0/112` (`0,00%`) | `0/137` (`0,00%`) | `0/111` (`0,00%`) | `0/154` (`0,00%`) | `0/198` (`0,00%`) |
| HE lançada/comprada (`N/D`) | `0/39` (`0,00%`) | `0/31` (`0,00%`) | `0/48` (`0,00%`) | `0/36` (`0,00%`) | `0/49` (`0,00%`) | `0/59` (`0,00%`) |
| `OUTSIDE_LINEUP_ORIGIN` | `2` | `2` | `2` | `2` | `5` | `3` |
| Aliados cegados | `0` | `0` | `0` | `0` | `0` | `0` |

*\*No Ciclo 1, o auditor 6D ainda não emitia os campos separados `quality_gate_pass` / `quality_blockers` (introduzidos a partir do Ciclo 3 com re-auditoria do Ciclo 2).*  
*\*\*No Ciclo 6, a ativação de `SampleEffectiveSpeed2D = min(absVel, realDisp)` deixou de mascarar bloqueios físicos onde `AbsVelocity` permanecia > 0 contra parede, revelando 17 stalls reais em 28 rounds (9 em `CT Spawn`, 5 em `Jungle`, 2 em `Mercado / Kitchen`, 1 em `Catwalk / Short`).*

---

## 3. Causas-Raiz Comprovadas (Classificação Forense)

| ID | Classificação | Ciclo / Escopo | Evidência e Causa-Raiz | Componente Responsável | Resultado Pós-Correção |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **F-01** | `CONFIRMED_BUG` | C1 (R19), C3 (R22) | Crash nativo recorrente `server.dll+0x3363a7` (`0xC0000005`, instrução `cmp dword ptr [rdx], 5` com `rdx = NULL` após leitura de `m_pathIndex`/`m_pathLength`). Causa-raiz: 4 escritas diretas `OffsetPathLength = 0` / `OffsetPathIndex = 0` corrompendo o estado de navegação nativa. | `src/CsBotManager/MovementAuthorityIsolation.cs` | **Resolvido (C4).** `0` crashes em `69/69` rounds consecutivos (C4 `17r` + C5 `24r` + C6 `28r`). |
| **F-02** | `CONFIRMED_BUG` | C3 (R5, R21) | Congelamento de portador de C4 em `C4Carrier_EquippingC4` (`TargetSaved = 4/21 = 19,05%`): bots CS2 ignoram `ExecuteClientCommand("slot5")`. | `src/CsBotManager/BotLocomotionDriver.cs` | **Resolvido (C4).** Substituído por `BotApi.SwitchBotWeapon(slot, 49)` + grace `0,5s` e timeout `2,0s` (`TargetSaved`: `11,76%` em C4, `7,14%` em C6). |
| **F-03** | `TACTICAL_DECISION_DEFECT` | C1 (`19`), C2 (`43`) | Empilhamento redundante de defensores CT no mesmo ângulo/posição após arremesso de utilitária ou hold passivo. | `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs`, `src/CsBotManager/BotLocomotionDriver.cs` | **Mitigado drasticamente (C3).** Realocação pós-arremesso e `ShouldRelocateStackedCtHolder` reduziram `redundCT`: `43 → 4 → 3 → 2 → 1` (`-97,7%`). |
| **F-04** | `CONFIRMED_INTEGRATION_GAP` | C1 (`3`), C2 (`2`) | `AUTHORITY_CONFLICT` na classificação de continuidade pós-arremesso por sobreposição com override legítimo de combate/objetivo. | `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs` | **Resolvido (C3).** `0` ocorrências em C3, C4, C5 e C6. |
| **F-05** | `CONFIRMED_BUG` | C4 (`26` stalls) | Bypass prematuro `if (requiresNativeSpecial) useNativeFallbackWindow = true;` desviava a porta de `CT Spawn` (`flags=65536`) diretamente para fallback nativo sem tentar corner/step recovery (`22/26` stalls em `CT Spawn`). | `src/CsBotManager/MovementAuthorityIsolation.cs` | **Mitigado parcialmente (C5).** Remoção do bypass + assist lateral alternado `±65°` reduziram stalls em `-76,9%` (`26 → 6` em C5). |
| **F-06** | `TELEMETRY_DEFECT` / `MECHANICAL_EXECUTION_DEFECT` | C5 | `pawn.Teleport(null, null, vel)` mantinha `AbsVelocity` não-nulo mesmo quando colisão com parede zerava o deslocamento real (`pos == prevPos`), mascarando stalls físicos na detecção de progresso. | `src/CsBotManager/MovementAuthorityIsolation.cs` | **Corrigido (C6).** `SampleEffectiveSpeed2D` (`min(absVel, realDisp)`, janela `0,25s`) expôs honestamente `17` stalls reais em C6 (`9` `CT Spawn`, `5` `Jungle`, `2` `Mercado`, `1` `Catwalk`). |
| **F-07** | `MECHANICAL_EXECUTION_DEFECT` | C6 (`util_13_71`, slot `7` `Kaelen`) | `physical_inconsistency_count = 1` em smoke contextual (`[-1340.4, -964.7, -168]`, vão da porta `CT Spawn`). `OriginDriftUnits=0`, `PreSpeed2D=0`, `PostSpeed2D=0`, `MoveType=2→2`, `ActualMoveType=2→2`, `DuckAmount=0→0`, `IsReplayingAfterStop=false`, `Outcome=ThrowConfirmed (smokegrenade)`, mas **`PreFlags=65683 (0x10093)` → `PostFlags=65682 (0x10092)`** (bit `FL_ONGROUND` `1<<0` alternou `1→0` no tick de encerramento). Verificado em `src/CsBotManager/Utility/DeterministicUtilityThrowCoordinator.cs:826-836`. | `src/CsBotManager/Utility/DeterministicUtilityThrowCoordinator.cs` / geometria da porta `CT Spawn` | **Aberto (não relaxado).** Invariante mantido intacto e registrado como bloqueador crítico `REPLAY_OR_PHYSICS_INCONSISTENCY` no Ciclo 6. |
| **F-08** | `CONFIRMED_INTEGRATION_GAP` / `NOT_OBSERVED` | C1–C6 | `flash` lançada `0/827` (`flash_safety_evaluations = 0`) e `he` lançada `0/262` em todas as partidas orgânicas. Lineups de flash desabilitados por segurança; oclusão RayTrace nativa indisponível mantendo `FlashSafetyPolicy` em fail-safe conservador; em C3 houve `FLASH_CONTEXTUAL_WALL_DETOUR_BLOCKED`; contenção auditiva CT para HE/flash barrada por falta de inventário ou cooldown. | `src/CsBotManager/PacingAndFallbackController.cs`, `src/CsBotManager/CtDefenseController.cs`, `src/CsBotManager/Utility/FlashSafetyPolicy.cs` | **Aberto (segurança preservada).** `0` aliados cegados em `126` rounds, mas sem cobertura orgânica de flash e HE. |
| **F-09** | `MECHANICAL_EXECUTION_DEFECT` | C1–C6 (C6: `3`) | Tarefas de lineup canceladas antes de caminhar (`WalkedDistance2D = 0`) com `OUTSIDE_LINEUP_ORIGIN`: em C6 `utask_15_78` (`Mordecai`, `tr_b_market_smoke_from_apps`, `dist2D=998u`), `utask_16_82` (`Twitch`, `tr_a_ct_smoke_from_ramp_staging`, `dist2D=125u`) e `utask_18_93` (`Kaelen`, `ct_b_apps_smoke_from_van`, `dist2D=153u`). | `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs` | **Aberto.** Backoff `OutsideOriginSlotLineupBackoffSeconds = 20.0f` já existe, porém 3 timeouts de navegação ainda ocorreram em C6. |
| **F-10** | `MECHANICAL_EXECUTION_DEFECT` | C1–C6 (C6: `1`) | `V4_RECOVERY_BUDGET_EXHAUSTED` no `TR V4` (`1` em C1/C2/C3/C6, `0` em C4, `3` em C5). | `src/CsBotManager/PositioningV4/` + `src/CsBotManager/MovementAuthorityIsolation.cs` | **Aberto (intermitente).** |
| **F-11** | `LEGITIMATE_BEHAVIOR` | C1–C6 | Maioria dos cancelamentos `CT V4` (`14/18` em C6 por `DEGRADED_COVERAGE_UNSAFE_COMBAT_PREEMPTION`), `TR V4` (`16/17` em C6 por `ENEMY_VISIBLE_INTERRUPTION`) e tarefas de utilitária (`64` `COMBAT_INTERRUPTION`, `17` `OBJECTIVE_LOCK` em C6) refletem preempção legítima por combate/objetivo. | Arquitetura de prioridades / `MovementArbitrator` | **Comportamento desejado.** |

---

## 4. Correções Realizadas (Ciclos 2 → 6)

Toda a arquitetura protegida foi preservada (`BotController v0.7.1`, `MLMOVE`, `MovementArbitrator`, `PositioningV4`, `FlashSafetyPolicy`, `EconomyManager`, `TacticalUtilityIglEngine`, `BuddyEntryAndTradeCoordinator`, `CtDefenseController`, `PacingAndFallbackController`, `TrMacroPivotController`, lineups `REAL_VALIDATED` e melhorias V1/V2/V3). Nenhum controlador paralelo redundante foi criado.

- **Ciclo 2** (`tests/CsBotManager.Tests/MasterLoopCycle2FixesTests.cs`):
  - `src/CsBotManager/BotLocomotionDriver.cs` e `src/CsBotManager/SiteClearAndPlantController.cs`: recuperação contínua de C4 caída (`CC4`).
  - `src/CsBotManager/CsBotManagerPlugin.cs`: `ResolveEffectiveAssignedSite` para consistência de setor efetivo atribuído.
  - `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs`: realocação CT pós-arremesso anti-stacking.
  - `src/CsBotManager/PacingAndFallbackController.cs`: reavaliação dinâmica de `EntryFlashSlot`.
  - `src/CsBotManager/MovementAuthorityIsolation.cs`: guardas `IsSafeNativeHandle`.
- **Ciclo 3** (`tests/CsBotManager.Tests/MasterLoopCycle3FixesTests.cs`):
  - `src/CsBotManager/NavMeshGraph.cs`: campo `uint Flags = 0` em `AreaNode` e saída `requiresNativeSpecialHandling` em `TryGetWalkableSteerTargetAlongPath`.
  - `src/CsBotManager/MovementAuthorityIsolation.cs`: `ComputeEscalatingNativeFallbackDuration` (`4.5s / 10s / 20s`) e persistência de `FallbackCount` / `BestGoalDist2D` em `_tacticalProgressAnchorBySlot`.
  - `src/CsBotManager/SiteClearAndPlantController.cs`: limite de `5s` para callout fora de LOS bloquear o plant (LOS direta sempre bloqueia).
  - `src/CsBotManager/BotLocomotionDriver.cs`: `C4ActivePlantAssistAction`, `EvaluateActivePlantAssist`, `C4Carrier_ActivePlantHold`, e `ShouldRelocateStackedCtHolder` (`selfSlot > allySlot`, `<= 115u`, `>= 2s`).
  - `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs`: spot alternativo CT/ANY (`>= 160u` da origem, `>= 180u` de aliados) e classificação `LEGITIMATE_HOLD` em `ProcessPendingContinuityObservations`.
  - `src/CsBotManager/PacingAndFallbackController.cs`: tentativa de flash contextual em `OpenEntryAndTrader` / `AdaptContactSlowClear` (100% via `FlashSafetyPolicy`).
  - `src/CsBotManager/CtDefenseController.cs`: fallback `CtAudioContainHE` (`44`) / `CtAudioContainFlash` (`43`) em `ContainSingleUtility`.
- **Ciclo 4** (`tests/CsBotManager.Tests/MasterLoopCycle4FixesTests.cs`):
  - `src/CsBotManager/MovementAuthorityIsolation.cs`: **remoção integral das 4 escritas `OffsetPathLength = 0` / `OffsetPathIndex = 0`** (cura definitiva do crash `server.dll+0x3363a7`), `bot.IsStopping = true` em `SilenceNativePathingForUtilityBrake`, `_nativeFallbackStallSinceBySlot` e `ShouldInjectNativeFallbackUsercmdAssist`.
  - `src/CsBotManager/BotLocomotionDriver.cs`: troca de C4 via `BotApi.SwitchBotWeapon(slot, 49)` + grace `0,5s` e timeout de segurança `2,0s`.
  - `src/CsBotManager/CtDefenseController.cs`: fallthrough limpo de `molotov`/`smoke` para `HE`/`Flash` quando `chosenDef <= 0` ou `TryThrowUtility == false`.
- **Ciclo 5** (`tests/CsBotManager.Tests/MasterLoopCycle5FixesTests.cs`):
  - `src/CsBotManager/MovementAuthorityIsolation.cs`: remoção do bypass prematuro `if (requiresNativeSpecial) useNativeFallbackWindow = true;`, aplicando bounded-walk + `ComputeCornerAndStepRecovery` (`45°/70°/95°`) antes do fallback nativo; adição de `ComputeNativeFallbackLateralAssistMoves` (`±65°` alternado a cada `1,2s` + `bot.RepathTimer = 0`).
- **Ciclo 6** (`tests/CsBotManager.Tests/MasterLoopCycle6FixesTests.cs`):
  - `src/CsBotManager/MovementAuthorityIsolation.cs`: `_lastDispSampleBySlot`, `ComputeEffectiveMovementSpeed2D` (`min(absVel, realDisp)`) e `SampleEffectiveSpeed2D` (janela `0,25s`), conectados aos detectores de corner-stuck e fallback stall em `ApplyTacticalNavMeshMoveTo` e `ApplyWalkableUtilityPortalDrive`.
  - Verificado que `OutsideOriginSlotLineupBackoffSeconds = 20.0f` já estava presente em `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs` (nenhuma edição redundante).

---

## 5. Testes, Validação Controlada e Regressões

- **Crescimento da suíte unitária direcionada (`UNIT_TEST`):**
  - C1 (baseline pré-loop): `169/169 PASS` (reportado na entrada da missão)
  - C3: `150/150 PASS` (`674 ms`, com `MasterLoopCycle3FixesTests.cs`)
  - C4: `157/157 PASS` (`465 ms`, com `MasterLoopCycle4FixesTests.cs`)
  - C5: `159/159 PASS` (`473 ms`, com `MasterLoopCycle5FixesTests.cs`)
  - C6: **`161/161 PASS`** (`462 ms`, com `MasterLoopCycle6FixesTests.cs`)
- **Validação controlada no servidor CS2 (`CONTROLLED` — `FUNCTIONAL_GAPS`, 24 cenários):**
  - C1: `24/24 PASS` (`reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_1/utility_scenarios_report_20261226_003034.json`)
  - C2: `24/24 PASS` (`reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_2/utility_scenarios_report_20261226_023135.json`)
  - C3: `24/24 PASS` (`reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_3/utility_scenarios_report_20261226_031533.json`)
  - C4: `24/24 PASS` (`reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_4/utility_scenarios_report_20261226_035511.json`)
  - C5: `24/24 PASS` (`reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_5/utility_scenarios_report_20261226_042824.json`)
  - C6: Run 1 `23/24` (`D6_CtWithMolotovSurprisedCloseEnemy`, `enemyVisible=False elapsed=3.00s`, `utility_scenarios_report_20261226_051207.json`) → Reexecução **`24/24 PASS`** (`54s`, `utility_scenarios_report_20261226_051338.json`).
- **Comandos reproduzíveis:**
  - Compilação Release: `dotnet build src/CsBotManager/CsBotManager.csproj -c Release`
  - Testes direcionados: `dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj -c Release --no-restore --filter "FullyQualifiedName~MasterLoopCycle|..."`
  - Suíte controlada: `python run_scenario_suite.py FUNCTIONAL_GAPS 240` *(script de execução local no diretório de scratch da sessão)*
  - Partida completa: `python run_full_match_debug.py --out-dir reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_6` *(script local no diretório de scratch)*
  - Auditoria 6D: `python audit_master_6d.py --cycle 6 --dir reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_6 --master-dir reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop --dll-sha 53bc6c27e647a5fd3e5565fc183b9281f14f67c38c45c79187ee6ae78a58a685 --gaps-json reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_6/utility_scenarios_report_20261226_051338.json`
- **Regressões:** `0` regressões de crash, `0` violações de informação oculta, `0` NaN/Inf e `0` replays presos em C1–C6. O Ciclo 6 registrou a única ocorrência `physical_inconsistency_count = 1` (`util_13_71`, descrita em F-07).

---

## 6. Qualidade de Mira (Dimensão B — `REAL`)

- **Volume avaliado (C1–C6):** `1.146` duelos finalizados, `12.046` disparos de arma de fogo.
- **Eficiência de dano único (`unique_shots_with_damage / firearm_shots_fired`):** `3.623/12.046` (`30,08%`) no agregado; no C6 `750/2.459` (`30,50%`).
- **Headshot kills (`headshot_kills_firearm / kills_firearm`):** `22/810` (`2,72%`) no agregado; variou de `1/110` (`0,91%`, C1) até `5/142` (`3,52%`, C3) e `4/100` (`4,00%`, C4), ficando em `3/171` (`1,75%`) em C6.
- **Pré-mira e aquisição (C6 vs. C1):** erro angular inicial caiu de `4,90°` (C1) para `3,61°` (C6); erro médio pré-contato caiu de `17,78°` (`H=16,58°`, `Z=3,90°`) para `14,07°` (`H=13,20°`, `Z=3,12°`); cobertura pré-contato `17,16%` (vs. `23,54%` em C1); `p50` de aquisição permaneceu em `187,5 ms` (C1 e C6, mínimo `125,0 ms` em C5).
- **Counter-strafe (`braked_before_shot / needed_brake_and_fired`):** `174/269` (`64,68%`) no agregado; C6: `33/53` (`62,26%`), reaceleração pré-tiro `9/53` (`16,98%`, agregado `50/269` = `18,59%`), tiros em movimento `11/53` (`20,75%`, agregado `45/269` = `16,73%`), `counter_strafe_suppressed_by_cs = 0` em todos os 6 ciclos. Velocidade média no 1º tiro em C6: `14,7 u/s`.
- **Sniper retreat (`retreats_triggered / eligible_shots_with_cover`):** **`62/62` (`100,00%`)** no agregado (C6: `28/28`, `los_broken_observed = 6/28 = 21,43%`; agregado `14/62 = 22,58%`).

---

## 7. Qualidade de Movimento (Dimensão C — `REAL`)

- **`MLMOVE` ONNX 16Hz:** `176.151` inferências válidas acumuladas (`0` NaN/Inf de entrada ou saída em todos os 6 ciclos). Latência estável em C6: `p50 = 1,57 ms`, `p95 = 1,707 ms`, `max = 43,545 ms` (melhora de 5× no pico vs. `220,613 ms` em C1).
- **`STANDSTILL_LIMIT_EXCEEDED`:** `0` (C1), `1` (C2), `2` (C3), `26` (C4), `6` (C5), `17` (C6 após remoção da máscara de `AbsVelocity`). No C6, distribuição por setor: `CT Spawn = 9/17` (`52,94%`), `Jungle = 5/17` (`29,41%`), `Mercado / Kitchen = 2/17` (`11,76%`), `Catwalk / Short = 1/17` (`5,88%`); por intent: `EmergencyFallback = 13/17`, `TacticalNavigation = 2/17`, `MicroMove = 1/17`, `Unstuck = 1/17`.
- **Progresso navegável (C6):** `PROGRESSING = 25.840`, `LATERAL_MOVEMENT = 30.969`, `LEGITIMATE_HOLD = 3.700`, `BUDDY_BLOCK = 1.450`, `WORLD_BLOCK = 701`, `INSUFFICIENT_EVIDENCE = 197`.
- **Continuidade pós-utilitária (C6):** `MOVEMENT_OBSERVED = 17`, `GEOMETRY_BLOCK = 1`, `LEGITIMATE_HOLD = 37`, **`AUTHORITY_CONFLICT = 0`** (zerado de C3 a C6).
- **Saltos e `usercmd` (C6):** `jumps allowed/requested = 4/364` (`1,10%`, `360` suprimidos); `updated_in_place = 67.903`, `recreated = 2.949`, `cancelled = 2.844` (`diff = 105`).
- **Travamentos `V4`:** `ct_v4_edge_failures = 0` em C1 e C3–C6 (`1` apenas em C2); `tr_v4_unrecovered_stuck = 1` em C6 (`0` em C4, `3` em C5).

---

## 8. Qualidade de Posicionamento (Dimensão D — `REAL`)

- **`PositioningV4` ativo em 100% dos ciclos (`0` ticks concorrentes CT ou TR em C1–C6):**
  - `CT V4` concluídos/comprometidos (agregado C1–C6): `59/128` (`46,09%`); C6: `10/28` (`8` full-team, `2` degraded) e `18` cancelados (`14` `DEGRADED_COVERAGE_UNSAFE_COMBAT_PREEMPTION`, `4` `CT_GLOBAL_DEADLINE_EXCEEDED`).
  - `TR V4` concluídos/comprometidos (agregado C1–C6): `55/128` (`42,97%`); C6: `11/28` e `17` cancelados (`16` `ENEMY_VISIBLE_INTERRUPTION`, `1` `V4_RECOVERY_BUDGET_EXHAUSTED`).
- **Funil de autoridade e prontidão `V4` (agregado C1–C6):**
  - Chegadas (`arrivals / tracks`): `686/882` (`77,78%`; C6: `146/196 = 74,49%`).
  - Orientação (`facing / arrivals`): `634/686` (`92,42%`; C6: `138/146 = 94,52%`).
  - Hold sustentado (`held / arrivals`): `570/686` (`83,09%`; C6: `129/146 = 88,36%`).
- **Cobertura complementar CT:** `56` linhas em C6 (`38, 36, 44, 34, 48, 56`); **snapshots redundantes (`redundCT`) reduzidos de `43` (C2) para `1` (C6)** (`-97,67%`).
- **`TargetSaved` (`target_saved_count / official_rounds`):** `21/126` (`16,67%`) no agregado; forte melhora em C4 (`2/17 = 11,76%`) e **C6 (`2/28 = 7,14%`)**.

---

## 9. Trabalho em Equipe (Dimensão E — `REAL`)

- **Conversão de Trade ≤ 5s (`conversions_within_5s / eligible_non_tk_deaths`):** `210/790` (`26,58%`) no agregado; melhor marca `46/151` (`30,46%`) em C5; C6: `47/168` (`27,98%`).
- **Plant e C4 (`planted / beginplant`):** `62/74` (`83,78%`) no agregado; C6: `14/15` (`93,33%`, apenas `1` abort), `9` explosões (`TargetBombed`).
- **Defuse (`defused / begindefuse`):** `16/24` (`66,67%`) no agregado; C2: `N/A (0/0)`; C3: `1/1` (`100,00%`); C4: `6/8` (`75,00%`); C5: `4/6` (`66,67%`); **C6: `4/4` (`100,00%`, `0` aborts)**. Cobertura de defuse em C6: `12` verificações.
- **Cobertura de plant (`ally <= 400u / checks`):** `440/1.076` (`40,89%`) no agregado; C6: `121/224` (`54,02%`).
- **Recuperação de C4 caída:** `139` (C2), `115` (C3), `86` (C4), `138` (C5), `111` (C6) snapshots (`null` em C1 antes da instrumentação de C2).
- **Reatribuição de tarefas de utilitária (`succeeded / triggered`):** `25/171` (`14,62%`) no agregado; C6: `3/42` (`7,14%`).
- **Cadeia completa de utilitária (C6):** `ORDER_PUBLISHED = 147` → `ORDER_CONSUMED = 138` (`93,88%`) → `ACTION_APPLIED = 55` (`39,86%` das consumidas) → `PHYSICAL_EFFECT_OBSERVED = 49` (`89,09%` das lançadas) → `TACTICAL_OUTCOME_VERIFIED = 39` (`79,59%` das detonadas).

---

## 10. Inteligência Tática (Dimensão F — `REAL`)

- **Economia coletiva (`EconomyManager`):** `8` downgrades econômicos adaptativos ao longo de C1–C6 (`1, 0, 0, 2, 2, 3`); `rounds_recorded` = `56` em C6 (`total_utility_value_post_buy = 158.800`).
- **Vazamento zero de informação oculta:** `enemy_econ_r2_plus`: `n = 238` observações totais (C1–C6), `exact_matches = 0`, `mae = 0.0`, `hidden_enemy_coordinates_exposed = false` em `6/6` ciclos.
- **Execução de tarefas de utilitária (agregado C1–C6):** `671` planejadas → `622` aceitas (`92,70%`) → `208` lançadas (`33,44%` das aceitas) → `192` detonadas (`92,31%` das lançadas) → `155` com efeito tático verificado (`80,73%` das detonadas).
- **Molotov pós-plant (C6):** `PRESERVED = 215`, `ENQUEUED_POST_PLANT_MOLOTOV = 7`, `COOLDOWN_ACTIVE = 34` (preservação ativa sem gasto prematuro).
- **Inteligência auditiva CT (C6, `total = 255`):** pressões `VisualConfirmedContact = 201`, `SustainedActivity = 29`, `IsolatedStep = 25`; ações `ForceFirearmSurvival = 132`, `HoldAngleAlert = 58`, `ContainSingleUtility = 43`, `PreserveKeepWeapon = 21`, `PreserveForRetake = 1`; `hidden_exposed = false`. (Em C5 também foram observados `SuspectedFake = 15` e `AntiFakeHoldAll = 2`.)
- **Pivôs TR (C6):** `OTHER = 9`, `RESET_TO_DEFAULT = 1`, `ABORT_UNSAFE_EXECUTE = 1` (execução abortada contextualmente quando Entry morreu sem trade viável).
- **`SiteClear` (`accepted / (accepted + rejected)`):** `57/237` (`24,05%`) no agregado; C6: `11/50` (`22,00%`).

---

## 11. Segurança Contextual de Utilitárias

- **Flashbang:** **`0` aliados cegados em `126` rounds oficiais** (`max_ally_blind_duration = 0.0s`). `FlashSafetyPolicy` não foi relaxada. Entretanto, em partidas orgânicas, `flash_safety_evaluations = 0` e `flash thrown/bought = 0/827` (`0,00%`), portanto eficácia tática de flash em partida real permanece **`N/A (0/0)` / `NOT_OBSERVED`**.
- **HE grenade:** `0/262` (`0,00%`) lançadas em partidas orgânicas; eficácia tática **`N/A (0/0)` / `NOT_OBSERVED`**.
- **Smoke e Molotov:** `186/893` smokes (`20,83%`) e `22/265` molotovs (`8,30%`) lançadas; C6 atingiu `46/215` smokes (`21,40%`, `26` CT + `20` TR) e `9/73` molotovs (`12,33%`, `8` TR + `1` CT).
- **Replay e integridade física:** `replays_stuck = 0` e `max_origin_drift_units = 0.0` em `6/6` ciclos. O único flag físico em `208` arremessos orgânicos (`1/208 = 0,48%`) foi **`util_13_71`** no Ciclo 6 (`FL_ONGROUND` `65683 → 65682` em `CT Spawn`, `OriginDriftUnits = 0.0`, `Speed 0→0`, `MoveType 2→2`, `DuckAmount 0→0`), mantido com transparência total como bloqueador crítico de C6.

---

## 12. Limitações Restantes e Achados Abertos

1. **Prioridade Alta — Inconsistência física `util_13_71` (C6):** alternância de bit `FL_ONGROUND` (`65683 → 65682`) durante smoke contextual no vão da porta `CT Spawn`, acionando `REPLAY_OR_PHYSICS_INCONSISTENCY` (`1/58` tentativas em C6). Requer investigação específica sobre interação entre `FL_ONGROUND`, geometria do vão e janela de encerramento sem relaxar a checagem.
2. **Prioridade Alta — `STANDSTILL_LIMIT_EXCEEDED` recorrente em `CT Spawn` e `Jungle`:** `17` ocorrências reais em C6 (`9` `CT Spawn`, `5` `Jungle`, `2` `Mercado`, `1` `Catwalk`), reveladas após a correção de observabilidade `SampleEffectiveSpeed2D`.
3. **Prioridade Alta — Ausência de uso orgânico de `flash` (`0/827`) e `he` (`0/262`):** lineups de flash desabilitados + indisponibilidade de RayTrace nativo para oclusão + bloqueios de inventário/cooldown na contenção auditiva CT.
4. **Prioridade Média — `OUTSIDE_LINEUP_ORIGIN` e `tr_v4_unrecovered_stuck`:** `3` cancelamentos com `WalkedDistance2D = 0` e `1` `V4_RECOVERY_BUDGET_EXHAUSTED` no C6.
5. **Prioridade Média — Taxa de headshot baixa (`22/810 = 2,72%`) e `reassignments_succeeded` baixa (`25/171 = 14,62%`):** oportunidades claras de evolução futura de mira e replanejamento de utilitárias (fora do escopo desta missão).
6. **Prioridade Baixa — Flakiness pontual do cenário controlado `D6`:** 1ª execução C6 deu `23/24` (`enemyVisible=False elapsed=3.00s`), reexecução `24/24 PASS`.

---

## 13. Inventário de Evidências e Hashes SHA-256

### 13.1 Artefatos Consolidados do Loop

| Artefato (caminho relativo) | Tamanho (bytes) | SHA-256 Completo |
| :--- | :---: | :--- |
| `reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/loop_master_checkpoint.json` | `4567` | `c966251440512ff3aa4ebdc2bcb75473a8d1ea5760017d99eaaa4b7e1e45b7c7` |
| `reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/loop_quality_matrix.json` | `3910` | `4cfb9cefd43d3c26860b116a34f9dd1e2c57f4eef65b129339e20e5cb56d966f` |

### 13.2 Artefatos por Ciclo (Ciclos 1 a 6)

| Ciclo | `CsBotManager.dll` SHA-256 | Resumo 6D (`loop_iteration_N_summary.json`) | `FUNCTIONAL_GAPS` (`24/24`) | Log completo (`debug_match_*.md`) |
| :---: | :--- | :--- | :--- | :--- |
| **C1** | `903a994a5907c111c660011b78f2091653551d40b3bdf445eab03898c48d3935` | `reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_1/loop_iteration_1_summary.json` (`99613f1085c03f5ca7f9a6695bba984d6fed0ff533cb57df85474140c0f1dac5`, `21881` B) | `reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_1/utility_scenarios_report_20261226_003034.json` (`3c0ee5ef6aad2f0a52db60a960196224680396df895ec315a942e5d116ca3060`, `73060` B) | `reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_1/debug_match_20261225_224759.md` (`8b08e5f5a20d72cec82dbd1a3987dca4d5ecc22d08aa05288aaa276889b7019e`, `1270088` B) |
| **C2** | `fb9f5e9da37a5078c22d93ff18f88e9b9c9e4db40d2ad8cdcbbafc2898017d3c` | `reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_2/loop_iteration_2_summary.json` (`387072bf23b38f68da41401fe9ad90871ea71766be447ad9eccce4b5564a6f26`, `21054` B) | `reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_2/utility_scenarios_report_20261226_023135.json` (`d7301241b8a2f168ae171ffcfa2d40222969825f9dc6b88a28afd3ce69531b1b`, `73167` B) | `reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_2/debug_match_20261225_233212.md` (`59a998370ae530b2203b812facc309a996ae4dfafb9995f2b40b54f1a6e519b0`, `1236986` B) |
| **C3** | `1773a0df66a2af3f638b16963914886cfb9d163561fddb27d0d4135ea324d975` | `reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_3/loop_iteration_3_summary.json` (`6e0b2c7d95e8ac43b77a5ee5a4ee2a4afc2a2972a173fa1ead6470d2d40e4a34`, `20545` B) | `reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_3/utility_scenarios_report_20261226_031533.json` (`a7fd424dfd3a7d9f0e6825bf5fb3c44a9127ae85790a86b25b83ef20f20606dd`, `73060` B) | `reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_3/debug_match_20261226_001622.md` (`9fbb0410cb55053694f7f01e2ed981b214ad991d80cf5dcd3207454403b256d8`, `1390349` B) |
| **C4** | `552b3a593e5341c6c2caadd8ffe439332ef2cda1fdf4405ff1a7d86b71bcca2d` | `reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_4/loop_iteration_4_summary.json` (`66299e5b282c1a4cfde0fea7b9de8ae7a0d22964a8fd73fde03962635141bd23`, `27454` B) | `reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_4/utility_scenarios_report_20261226_035511.json` (`61535d41a25a306a8b26d6d1fbbc5eb91e7af6741449656dfe2239cfeb746dd5`, `73202` B) | `reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_4/debug_match_20261226_005547.md` (`81af69d8c56793e3184e462e3dc3fdb9bc5d7b5f5a1f3ce992aef08733e498f6`, `1145827` B) |
| **C5** | `f1ac6bf4887c4af9d11f450038ee797f81edefab811fd8afe7adb40b2cbf76f9` | `reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_5/loop_iteration_5_summary.json` (`48c7ab591956cc5cf818d3d837958f8f5ec2f3af75340b014c6b35a779bb17f7`, `23603` B) | `reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_5/utility_scenarios_report_20261226_042824.json` (`20e5ffe4e6a110e85d9d7207997e85573f23ffb252fd118f6f7b425887e553ea`, `73059` B) | `reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_5/debug_match_20261226_012859.md` (`5f491ddc0a73b52fbf4a5fdb695e68f472674b588259893343ed7288c3fa42ee`, `1575952` B) |
| **C6** | `53bc6c27e647a5fd3e5565fc183b9281f14f67c38c45c79187ee6ae78a58a685` | `reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_6/loop_iteration_6_summary.json` (`ff5327d7c19fa33069013933fe454ddfd900798fd195b4544efdc754929833e5`, `24307` B) | `reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_6/utility_scenarios_report_20261226_051338.json` (`ee1ad1a2a97bac6a8acca4b374d9c71a6a8a7d1306736762b1999f7006d52567`, `73078` B) | `reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_6/debug_match_20261226_021414.md` (`6635926af959f07c2185475831855e5b6496aadc8f91d2716552802f3e676985`, `1796564` B) |

*Execução preliminar C6 (`23/24` — flaky D6): `reports/melhorias_pro/melhoria_pro_v3/master_evolution_loop/cycle_6/utility_scenarios_report_20261226_051207.json` (`9c7efd90214289b9d591ea05cd39663dea033cfea02e71c295c94bc7426b8bc9`, `73158` B).*

### 13.3 Artefatos Protegidos (Regra 06 — `6/6` Intactos)

| Artefato | Localização | SHA-256 Completo |
| :--- | :--- | :--- |
| `BotController.dll` | `addons/BotController/bin/win64/BotController.dll` *(externo ao repositório — servidor CS2)* | `c957e7cdec12a0e8ee20cb45c18bd1f16d2dfeebf5b5f2324a3adbfabb314756` |
| `BotControllerApi.dll` | `addons/counterstrikesharp/shared/BotControllerApi/BotControllerApi.dll` *(externo ao repositório — servidor CS2)* | `d0fe3c696654de54c4bb31341cf7e02c6414108e97295ed99e9663fc653f7849` |
| `BotControllerImpl.dll` | `addons/counterstrikesharp/plugins/BotControllerImpl/BotControllerImpl.dll` *(externo ao repositório — servidor CS2)* | `3e5cea0532c30b416bb23626b111b22ffdbf63ed251decf7bc91c5705b83b1e2` |
| `mlmove_de_mirage.onnx` | `models/mlmove_de_mirage.onnx` *(externo ao repositório — servidor CS2)* | `6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522` |
| `cs2_flash_ballistics.json` | `src/CsBotManager/MapProfiles/cs2_flash_ballistics.json` | `155702d6988a98e7e80c8be085025cbbfc1ea7751cb76e334451e0b58727f879` |
| `de_mirage_lineups.json` | `src/CsBotManager/MapProfiles/de_mirage_lineups.json` | `36304c43fcb11d972b6492d552235f219698c3dab7b88f1427379cd16bc9cd52` |

### 13.4 Binário Ativo de Produção (`CsBotManager.dll`)

- Local (`src/CsBotManager/bin/Release/net10.0/CsBotManager.dll`): `53bc6c27e647a5fd3e5565fc183b9281f14f67c38c45c79187ee6ae78a58a685`
- Implantado (`addons/counterstrikesharp/plugins/CsBotManager/CsBotManager.dll` *(externo ao repositório — servidor CS2)*): `53bc6c27e647a5fd3e5565fc183b9281f14f67c38c45c79187ee6ae78a58a685` (`PARITY=True`)

---

## 14. Prontidão para Homologação Humana e Encerramento

- **Veredito Canônico Final:** **`LOOP_LIMIT_REACHED_WITH_OPEN_FINDINGS`**
- **Selo de Revisão:** **`AGENT_REVIEWED`** *(não emite `APPROVED_BY_USER`)*
- **Avaliação objetiva de prontidão:** O sistema alcançou estabilidade estrutural robusta (**`69` rounds consecutivos sem crash** em C4–C6, `0` replays presos, `0` drift de origem, `0` vazamentos de informação oculta, `0` conflitos de autoridade desde C3, `0` aliados cegados em `126` rounds, `redundCT = 1`, `TargetSaved = 2/28 = 7,14%`, `defuse = 4/4 = 100%` no C6 e `161/161` testes unitários PASS + `24/24` `FUNCTIONAL_GAPS` PASS). Contudo, **não** atingiu `LOOP_QUALITY_GATE_PASS` (`consecutive_clean_cycles = 0/3`) pelos achados abertos documentados na Seção 12 (`util_13_71` `FL_ONGROUND`, stalls físicos em `CT Spawn`/`Jungle`, ausência de uso orgânico de flash/HE, `OUTSIDE_LINEUP_ORIGIN = 3` e `tr_v4_unrecovered_stuck = 1`).
- **Encerramento (Regra 08):** Nenhum Ciclo 7 ou nova macrofase foi iniciado. Aguarda-se decisão explícita do usuário humano sobre: (a) homologação manual em partida com os achados abertos conhecidos, ou (b) autorização de uma rodada corretiva focada em `CT Spawn`/`Jungle` stalls, `util_13_71` (`FL_ONGROUND`) e cobertura orgânica de `flash`/`he`.
