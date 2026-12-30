# CsBot — Fechamento dos Defeitos P1 (`TR-04` + `MOV-01`)

- **Data:** `2026-12-29`
- **Veredito canônico:** **`P1_CONTROLLED_PASS`**
- **Rótulo de revisão:** `AGENT_REVIEWED` (`APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`)
- **Escopo:** Correção cirúrgica e validação controlada (sem partida MR12 completa) dos dois defeitos P1 confirmados na validação integrada `match_20261229_130123` (`CsBot_Validacao_Integrada_MR12.md`).
- **Natureza dos dados desta validação:** `REAL` (execuções controladas no servidor dedicado CS2 com física/NavMesh reais + testes unitários xUnit + telemetria JSONL real).

---

## 1. Resumo Executivo e Proveniência de Artefatos

| Artefato | Tamanho (bytes) | SHA-256 (64 hex) | Papel |
|---|---:|---|---|
| `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` | `5859328` | `ebafd86978f6458bf4d4f2f3cd49b6834612c2ed754f6b60baa3c97d5dc753d3` | DLL Release final (paridade `DEPLOY_PARITY = True` com o servidor) |
| `reports/melhorias_pro/melhoria_pro_v3/p1_tr04_mov01_closure/backup_rule06/CsBotManager.dll.block5_baseline.bak` | `5821440` | `20d66698a94e6e7bc065580d9ad5b3dd080d96d092af35284cdaf7a6d9c9d187` | Backup imutável Regra `06` (baseline Bloco 5) |
| `reports/melhorias_pro/melhoria_pro_v3/p1_tr04_mov01_closure/baseline_manifest.json` | `4616` | `91d00313bfe93d49d0958344a51e1b4a4d5671f09dd19d9ab6c2314cd96236c2` | Manifesto de baseline (`20/20` protegidos intactos) |
| `reports/melhorias_pro/melhoria_pro_v3/p1_tr04_mov01_closure/p1_tr04_mov01_suite_verify_report.json` | `12455` | `1b2b5d22d31ed83e168df2b172d8d65121e76e0d0d79e08800a0337c10d4f638` | `P1_TR04_MOV01_SUITE` (`a9`, `6/6 PASS`, `exc=0`) sobre `ebafd869...` |
| `reports/melhorias_pro/melhoria_pro_v3/p1_tr04_mov01_closure/p1_tr04_mov01_suite_report.json` | `12450` | `c3acb9d5fb9336b024f83c2852be55994bd879cf119e4ce2a7e573e216fea850` | Execução anterior `a8` (`6/6 PASS`, mesma fonte) |
| `reports/melhorias_pro/melhoria_pro_v3/p1_tr04_mov01_closure/consolidated_regression_report.json` | `20124` | `7f3048c9afaa0412b7ba862b25ebea24c2410e08e1fdad2df1ea9d395da6f51d` | Regressão consolidada (`50/51`, `exc=0`, `24/24` classes; flake `X7`/`D6` preservado) |
| `reports/melhorias_pro/melhoria_pro_v3/p1_tr04_mov01_closure/functional_gaps_report_a1.json` | `72551` | `b7ab5444155e0d173670ec5bcbe5de194b476a1ab89cf813f6bfab408dbe39b2` | `FUNCTIONAL_GAPS` `a1`: `23/24` (falha em `X7`) |
| `reports/melhorias_pro/melhoria_pro_v3/p1_tr04_mov01_closure/functional_gaps_report_a2.json` | `73151` | `926f6267129cc01a46c3787aa898cd15b21befed56426c746f26f5e2a0adb999` | `FUNCTIONAL_GAPS` `a2`: `23/24` (falha em `D6`) |
| `reports/melhorias_pro/melhoria_pro_v3/p1_tr04_mov01_closure/functional_gaps_verify_report.json` | `73082` | `cd2d8244036966c84c2810f960a8abd29ad86cee082c06d95acbeb1527086abf` | `FUNCTIONAL_GAPS` `a3` verify: `24/24 PASS` (`exc=0`, `52.9s`) |
| `reports/melhorias_pro/melhoria_pro_v3/p1_tr04_mov01_closure/block4_utility_suite_report.json` | `15570` | `8d23f72f920f179441b0dcf13678cff0ac79c0eb6d481dc972ecb2951d389234` | `BLOCK4_UTILITY_SUITE` (`8/8 PASS`) |
| `reports/melhorias_pro/melhoria_pro_v3/p1_tr04_mov01_closure/wave4_flash_suite_report.json` | `14542` | `2e4b891d07145dd5d9f011b7c8f7a74ce9b41b30622a8fe2e3c2179c0830acd3` | `WAVE4_FLASH_SUITE` (`4/4 PASS`) |
| `reports/melhorias_pro/melhoria_pro_v3/p1_tr04_mov01_closure/block1_mov01_suite_report.json` | `10704` | `61deb8b1f3d705a6ba7e5f717f0e909c4eeb246bf30742ea4ccfe75aa4b6eea8` | `BLOCK1_MOV01_SUITE` (`5/5 PASS`) |
| `reports/melhorias_pro/melhoria_pro_v3/p1_tr04_mov01_closure/block2_tr02_suite_report.json` | `9563` | `2163d78bdfb0653f0bbc46ba4699f73a1e01703bccae9b7a59f886c4e0827f7e` | `BLOCK2_TR02_SUITE` (`5/5 PASS`) |
| `reports/melhorias_pro/melhoria_pro_v3/p1_tr04_mov01_closure/block3_ct01_suite_report.json` | `355077` | `1a980077b925cb9c997776a8bd7508a54f85c1d08f66184232d018f995717c5e` | `BLOCK3_CT01_SUITE` (`5/5 PASS`) |
| `reports/melhorias_pro/melhoria_pro_v3/p1_tr04_mov01_closure/block5_server_tick_latency_audit.json` | `13370` | `69cb5b1792f276b3982a2eae69e06e8e5332e90646dde773f8342f33247d2ea0` | Latência de tick (janela controlada curta `3455` ticks) |
| `reports/melhorias_pro/melhoria_pro_v3/p1_tr04_mov01_closure/block5_component_latency_audit.json` | `5887` | `ff82fe7e3c8d195d4fef8504097cd9143407384047fe8eade295900717a92d32` | Latência por componente (`ebafd869...`) |
| `reports/melhorias_pro/melhoria_pro_v3/p1_tr04_mov01_closure/block5_mlmove_latency_audit.json` | `1223` | `3b4434ea0adb56089f8ffe26268c9a420776b99d0740547ab48d6491cb220690` | Estado MLMOVE ONNX (`ebafd869...`) |
| `CsBot_Validacao_Integrada_MR12.md` | `32805` | `73048aa782c726039022ab92546b71f3353e008ce3f0f2343d2d51dae8b11bf6` | Evidência de origem (MR12 `match_20261229_130123`) |

> **Nota de proveniência de build (Regra `01`):** Nenhuma alteração de código-fonte ocorreu após `2026-12-29 14:09:21.032`. O `p1_tr04_mov01_suite_report.json` (`a8`, `14:12:56`) executou sobre o build anterior `ca4e24b1329ad7c56c84ecc444149a817895a3074d0b589cb876fd1fa7bfef14`; em `14:13:20.664`, `run_consolidated_regression.py` (`dotnet test -c Release`) recompilou e implantou automaticamente `ebafd86978f6458bf4d4f2f3cd49b6834612c2ed754f6b60baa3c97d5dc753d3` (mesmos `5859328` bytes, alvo `DeployPlugin`). Para garantir paridade estrita de hash, `P1_TR04_MOV01_SUITE` foi reexecutada diretamente sobre `ebafd869...` (`a9`, `p1_tr04_mov01_suite_verify_report.json`, **`6/6 PASS`**). Assim, todas as 7 suítes CS2 (`57/57`) têm evidência direta no hash final `ebafd869...`.

- **`git HEAD`:** `b629cdc5f2eceb617a481a8fe2e6f1971cacab14`
- **Artefatos protegidos:** `20/20` intactos (`100.00%`).

---

## 2. Causas-Raiz Confirmadas

### 2.1 `TR-04` (P1) — Movimento físico do portador da C4 durante freeze-time
Na partida orgânica `match_20261229_130123`, `21/23` (`91.30%`) rounds oficiais registraram deslocamento físico do portador da C4 antes de `ROUND_FREEZE_END` (`66.40u–377.52u`; `835.96u` no `R13`). A causa-raiz foi a ausência de guarda de freeze-time tanto no produtor (`BombObjective:C4Carrier_AdvanceToSite_*` via `BotLocomotionDriver`) quanto no consumidor (`MovementAuthorityIsolation.ApplyCorridorSteer` invocando `pawn.Teleport(null, null, vel)` `4.213` vezes em C4, `30` vezes em não-C4, `has_pos=0`). No controle natural `R08`, houve `0` chamadas e `0.00u` de deslocamento.

### 2.2 `MOV-01` (P1) — Esgotamentos recorrentes em `722->724` (`[1232.1, 138.6, -166.6]`)
`7/10` (`70.00%`) ocorrências de `V4_RECOVERY_BUDGET_EXHAUSTED` concentraram-se em `722->724` após o bot já ter gasto `1/1` recovery na travessia anterior `723->722` e escorregado para o bolso lateral fora de rota `AREA 798` (`connections=[722, 819]`). Além disso, `TryTraceNavigationHullBetween` (baseado em `Masks.PlayerSolidBrushOnly`) retornava `1.000` sem detectar o prop estático na passagem, e o cálculo de `remainingNavDistU` podia gerar progresso aparente falso por desigualdade triangular após expiração da memória de obstáculo.

---

## 3. Alterações Implementadas

### 3.1 `TR-04` — Proteção de freeze-time (produtor + consumidor + defesa em profundidade)
- `src/CsBotManager/MovementAuthorityIsolation.cs`: guarda volátil `IsFreezeTimeActive` em `ApplyIsolatedMoveTo`, `ApplyTacticalNavMeshMoveTo` (zera saídas) e `ApplyWalkableUtilityPortalDrive`.
- `src/CsBotManager/MovementArbitrator.cs`: estado `IsFreezeTimeThisTick`, contador `FreezeTimeMovementSuppressedCount`, `BeginTick(..., isFreezeTime)`, `SuppressAndCloseTickForFreeze`, `ClearPendingIntentsForFreeze` e defesa em profundidade em `ApplyWinningIntent`, `ApplyStandaloneAntiFlashLookIfEligible` e `ApplyDefensiveWatchLookIfEligible`.
- `src/CsBotManager/BotLocomotionDriver.cs`: `ShouldPublishPhysicalLocomotionIntents`, preservação de planejamento em `UpdateTick`/`UpdateTickCore` durante freeze (bloqueando apenas intenção física, micro-move, recovery C4 e watchdog) e guarda em `BadPitchWatchdog`.
- `src/CsBotManager/CsBotManagerPlugin.cs`: `IsEngineFreezePeriod`, `ResolveEffectiveFreezeTime`, `IsControlledRunnerActive`, `SetFreezeTimeState`, `IsEffectiveFreezeTime` e `ScenarioFreezeTimeOverride` (`internal`, `null` em produção); isolamento de cenário no `OnTick` e sincronização em `auto_spottest.flag`, `OnRoundStart`, `OnAnnouncePhaseEnd`, `OnRoundAnnounceMatchStart`, `OnRoundFreezeEnd`, `OnRoundEnd` e `Unload`.
- `src/CsBotManager/PositioningV4/CsBotManagerPlugin.PositioningV4.cs` e `src/CsBotManager/PositioningV4/CtFullTeam/CsBotManagerPlugin.PositioningV4CtFullTeam.cs`: guarda de freeze-time em `ApplyIsolatedHoldStop` antes de `pawn.Teleport` de velocidade.

### 3.2 `MOV-01` — Steering proativo com memória de obstáculo e âncora canônica de portal
- `src/CsBotManager/PositioningV4/PositioningV4CertifiedPortalTraversalController.cs`:
  - `RecentObstacleMemory` e `IsLineClearForSteering`;
  - Passo A proativo (alternativas de aresta ponderadas em `+0.15` na direção de `areas[idx+2]`);
  - Passo B proativo (desvio simétrico de 2 pernas com 12 offsets dentro do corredor + vizinhos 1-hop validando adjacência explícita em `avSrc.Connections`, `EvaluateDirectedEdgeTraversability`, `MinPortalWidthUnits` e `dz <= 20u`, mais retorno de bolso fora de rota via `avSrc.Centroid`);
  - `hitRadius` adaptativo (`8.0..18.0u`), guarda hull-clear em ambos `foundWp` e `foundEdgeAlt`, e ancoragem de `PortalPlaneSignedDistU`/`LateralPortalCoordU`.
- `src/CsBotManager/PositioningV4/PositioningV4CorridorSteeringController.cs`: encaminhamento de `tryTraceWall`, `tryTraceNavHull` e `recentObstacleMemory`.
- `src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs`:
  - `RecentObstacle` e cache proativo (com limpeza na expiração e bypass em `OffRouteOvershootRejoin`/`OFF_ROUTE_RETURN_TO_SRC`);
  - Feedback físico em tempo real (`ConsecutivePhysicalWallContactTicks`, `LastSteerDirX/Y`, `LastTickWasHoldStop`) resetado nos 7 pontos de `HoldStop: true` e transições de fase/preempção/handoff/progresso/recovery, injetando `RecentObstacleMemory` a cada 10 ticks contra props invisíveis a `PlayerSolidBrushOnly`;
  - Ancoragem canônica de `remainingNavDistU` no ponto médio do portal (elimina progresso fantasma por desigualdade triangular).

### 3.3 Testes e cenários adicionados
- `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.P1Tr04Mov01.cs` (`P1_TR04_MOV01_SUITE`, `6` cenários físicos) e integração/limpeza defensiva em `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.cs`.
- `tests/CsBotManager.Tests/P1Tr04AndMov01ClosureTests.cs` (`11` fatos xUnit).

---

## 4. Invariantes Congelados e Restrições Verificadas

| Invariante / Restrição | Valor Esperado | Valor Verificado | Status |
|---|---|---|---|
| `MaxRecoveriesPerPhase` | `1` | `1` (`PositioningV4StuckAndRecoveryController.cs`) | INTACTO |
| `MaxRecoveriesGlobal` | `2` | `2` (`PositioningV4StuckAndRecoveryController.cs`) | INTACTO |
| `MaxBodyBlockYieldTicks` | `38` | `38` (`PositioningV4StuckAndRecoveryController.cs`) | INTACTO |
| `StuckContinuousTicksThreshold` | `64` | `64` (`PositioningV4StuckAndRecoveryController.cs`) | INTACTO |
| `FlashSafetyPolicy.MaxSafeAllyBlindDurationSeconds` | `0.75f` | `0.75f` (`FlashSafetyPolicy.cs`) | INTACTO |
| Teleportes posicionais adicionados | `0` | `0` (`teleport_has_pos = 0/29744`) | INTACTO |
| Hardcodes de `de_mirage` adicionados em produção | `0` | `0` | INTACTO |

---

## 5. Revisões Independentes (Regras `07` / `09`)

| Revisor (somente leitura) | Rodada 1 | Rodada 2 | Rótulo | Ativo ao encerrar |
|---|---|---|---|---|
| `P1 TR-04 & MOV-01 Code Reviewer` | `CHANGES_REQUESTED` | `APPROVED` | `AGENT_REVIEWED` | Não |
| `P1 Delta Code Reviewer` | `CHANGES_REQUESTED` | `APPROVED` | `AGENT_REVIEWED` | Não |
| `Final Anchor Delta Reviewer` | `APPROVED` | `N/A` | `AGENT_REVIEWED` | Não |

- Total de revisores aprovados: **`3/3`** (`100.00%`). Subagentes ativos ao encerrar: **`0`**.

---

## 6. Resultados de Validação Controlada (sobre `ebafd869...`)

### 6.1 Testes Unitários xUnit (`Release`)
- `consolidated_regression_report.json` (`15` classes): **`147/147 PASS`** (`100.00%`, `0` falhas).
- `dotnet test ... --no-build --filter "FullyQualifiedName~P1Tr04AndMov01ClosureTests"`: **`11/11 PASS`** (`100.00%`, `0` falhas, `1 s`).
- Total consolidado xUnit (`16` classes): **`158/158 PASS`** (`100.00%`).

### 6.2 `P1_TR04_MOV01_SUITE` (`p1_tr04_mov01_suite_verify_report.json`, `a9`, `54.8s`, `exc=0`)

| Cenário | Resultado | Duração | Resumo Físico (`REAL`) |
|---|---|---:|---|
| `P1_TR04_FreezeTime_C4Carrier_TrNoC4_Ct_ZeroEarlyMovement` | `PASS` | `2.2s` | `freezeDisp=(c4=0.00u,tr=0.00u,ct=0.00u) afterDisp=(c4=41.4u,tr=41.5u,ct=40.9u) suppressed=120` |
| `P1_TR04_FreezeTime_Restart_And_HalftimeSync` | `PASS` | `4.91s` | `restartFreezeDisp=(c4=0.00u,tr=0.00u,ct=0.00u) release2Disp=(c4=41.4u,tr=41.5u,ct=40.9u) suppressed=447` |
| `P1_MOV01_Chain_723_722_724_RealProgress` | `PASS` | `3.41s` | `class=CROSSING_CONFIRMED moved=100.6u navIdx=0->3 curArea=743 maxDz=59.0 sawRec=True unrecDelta=0` |
| `P1_MOV01_Corner_722_724_Direct_1237_129` | `PASS` | `1.66s` | `class=CROSSING_CONFIRMED moved=62.7u navIdx=0->1 curArea=724 maxDz=62.9 sawRec=True unrecDelta=0` |
| `P1_MOV01_Portal_748_746_747_709` | `PASS` | `0.78s` | `class=CROSSING_CONFIRMED moved=60.2u navIdx=0->2 curArea=747 maxDz=0.0 sawRec=False unrecDelta=0` |
| `P1_MOV01_Portal_205_230` | `PASS` | `0.7s` | `class=CROSSING_CONFIRMED moved=51.5u navIdx=0->1 curArea=230 maxDz=0.6 sawRec=False unrecDelta=0` |

- Total `P1_TR04_MOV01_SUITE`: **`6/6 PASS`** (`100.00%`, `stdout_exceptions = 0`).

### 6.3 Regressão dos Blocos 1–5 e `FUNCTIONAL_GAPS`

| Suíte | Passou / Total | Exceções `stdout` | Observação |
|---|---:|---:|---|
| `BLOCK4_UTILITY_SUITE` | `8/8` (`100.00%`) | `0` | `PASS` na 1ª tentativa |
| `WAVE4_FLASH_SUITE` | `4/4` (`100.00%`) | `0` | `PASS` na 1ª tentativa |
| `BLOCK1_MOV01_SUITE` | `5/5` (`100.00%`) | `0` | `PASS` na 1ª tentativa |
| `BLOCK2_TR02_SUITE` | `5/5` (`100.00%`) | `0` | `PASS` na 1ª tentativa |
| `BLOCK3_CT01_SUITE` | `5/5` (`100.00%`) | `0` | `PASS` na 1ª tentativa |
| `FUNCTIONAL_GAPS` (`a1`) | `23/24` (`95.83%`) | `0` | Flake em `X7_CtAdvanceDuringPrep_CancelsUtilityAndEquipsWeapon` (`CtAdvanceCancelTimeout`) |
| `FUNCTIONAL_GAPS` (`a2`) | `23/24` (`95.83%`) | `0` | Flake em `D6_CtWithMolotovSurprisedCloseEnemy` (`enemyVisible=False elapsed=3.00s`) |
| `FUNCTIONAL_GAPS` (`a3` verify) | **`24/24`** (`100.00%`) | `0` | `functional_gaps_verify_report.json` (`52.9s`) |

> **Divulgação explícita de flake (`FLAKY_NATIVE_PERCEPTION_OBSERVED`):** O arquivo `reports/melhorias_pro/melhoria_pro_v3/p1_tr04_mov01_closure/consolidated_regression_report.json` foi preservado intacto com o registro `50/51` (`defects=['FUNCTIONAL_GAPS']`). `X7` falhou em `a1` e passou em `a2`/`a3`; `D6` falhou em `a2` e passou em `a1`/`a3`. Nenhum dos dois exercita `remainingNavDistU`, `TR-04` ou `MOV-01`. Nenhuma edição de código ocorreu entre `a1`, `a2` e `a3`.

### 6.4 Auditoria JSONL (`freeze_time_c4_audit` e `decision_trace_audit`)
- `freeze_time_c4_audit_match_20261229_17*.jsonl` (`10/10` arquivos da sessão final, `171212`..`172458`): **`30.394`** linhas, `0` inválidas, `0` BOM.
  - `PAWN_TELEPORT_CALL` totais (fora de freeze): `29.744`.
  - `PAWN_TELEPORT_CALL` com **`is_freeze_time = true`**: **`0 / 29.744`** (`0.00%`).
  - `PAWN_TELEPORT_CALL` com **`teleport_has_pos = true`**: **`0 / 29.744`** (`0.00%`).
- `decision_trace_audit_match_20261229_17*.jsonl` (`10/10` arquivos): **`771`** linhas, `0` inválidas, `0` BOM.

---

## 7. Latência em Janela Controlada (`ebafd869...`)

> **Ressalva metodológica:** Os números abaixo vêm da janela controlada curta de `BLOCK4_UTILITY_SUITE` (`3.455` ticks com resets/spawns de cenário), e **não** substituem benchmark orgânico MR12.

- `server_tick_latency_audit.json`: `effective_tickrate_hz = 61.72`, `tick_wall_delta_ms` `p50 = 15.6031 ms`, `p95 = 16.9773 ms`, `p99 = 27.5864 ms` (`max = 931.4637 ms` em reset de cenário); GC `gen0=68 / gen1=9 / gen2=1`.
- `component_latency_audit.json`:
  - `OnTick_Total`: `P50 = 0.6183 ms`, `P95 = 1.8276 ms`, `P99 = 8.7612 ms`.
  - `MovementArbitrator_ResolveAndApply`: `P50 = 0.3119 ms`, `P95 = 0.8705 ms`, `P99 = 1.8849 ms`.
  - `MicroMoveEngine_OnTick`: `P50 = 0.0434 ms`, `P95 = 3.7307 ms`, `P99 = 4.0620 ms`.
  - `BotLocomotionDriver_NavAndObjectives`: `P50 = 0.1706 ms`, `P95 = 0.2842 ms`, `P99 = 1.2834 ms`.
- `mlmove_latency_audit.json`: `enabled_effectively = true`, `is_neural_model_loaded = true`, `model_sha256 = 6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522`, `warmup_latency_ms = 3.03`, `total_onnx_inferences = 0` na janela curta de `BLOCK4_UTILITY_SUITE`, `input_nan_or_inf_count = 0`, `output_nan_or_inf_count = 0`.

---

## 8. Classificação Honesta e Resíduos Preservados

- **`TR-04`**: **`FIXED_AND_CONTROLLED_VALIDATED` / `ORGANIC_VALIDATION_PENDING`** (não `RUNTIME_PROVEN` até validação orgânica em partida MR12 completa).
- **`MOV-01`**: **`FIXED_AND_CONTROLLED_VALIDATED` / `ORGANIC_VALIDATION_PENDING`** (não `RUNTIME_PROVEN` até validação orgânica em MR12; portais `510->573`, `1468->1496` e `1139->1219` permanecem pendentes de exercício orgânico).
- **Resíduos preservados intactos em `CsBot_Master_Issues_Tracker.md`:** `TR-02`, `UTL-01`, `CT-01`, `UTL-02`, `OBS-01`, `ARC-02` e todos os 19 Pontos Mestres.

---

## 9. Comandos Reproduzíveis e Rollback

### 9.1 Reprodução das verificações
```powershell
dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~P1Tr04AndMov01ClosureTests" --verbosity minimal -- RunConfiguration.MaxCpuCount=1
python tools/run_consolidated_regression.py --profile full --output-dir reports/melhorias_pro/melhoria_pro_v3/p1_tr04_mov01_closure
```

### 9.2 Rollback determinístico (Regra `06`)
```powershell
Copy-Item -Force "reports/melhorias_pro/melhoria_pro_v3/p1_tr04_mov01_closure/backup_rule06/CsBotManager.dll.block5_baseline.bak" "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
Copy-Item -Force "reports/melhorias_pro/melhoria_pro_v3/p1_tr04_mov01_closure/backup_rule06/CsBotManager.dll.block5_baseline.bak" "<CS2_SERVER_DIR>/game/csgo/addons/counterstrikesharp/plugins/CsBotManager/CsBotManager.dll"
```
(Hash pós-rollback esperado: `20d66698a94e6e7bc065580d9ad5b3dd080d96d092af35284cdaf7a6d9c9d187`, `5821440` bytes.)

---

## 10. Veredito e Parada Obrigatória (Regra `08`)

- **Veredito canônico:** **`P1_CONTROLLED_PASS`**
- **Revisão:** `AGENT_REVIEWED`
- **Chancela humana:** `APPROVED_BY_USER = FALSE` | `HUMAN_HOMOLOGATED = NENHUM`
- **Processos dedicados CS2 ativos ao encerrar:** `0`
- **Subagentes ativos ao encerrar:** `0`
- **Próximo passo sugerido (não iniciado automaticamente):** aguardar aprovação explícita do usuário humano (Regra `08`) antes de iniciar nova partida MR12 completa e não-scriptada para validar organicamente `TR-04` e `MOV-01`.
