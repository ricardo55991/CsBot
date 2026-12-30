# CsBot — Bloco 5: Observabilidade, Qualidade, Resíduos Arquiteturais e Preparação da Validação Integrada

- **Data:** `2026-12-29`
- **Veredito Canônico:** **`BLOCK5_READY_FOR_INTEGRATED_VALIDATION`**
- **Rótulo de Revisão:** `AGENT_REVIEWED` (`APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`)
- **Escopo:** `OBS-01`, `QA-03`, `ARC-01` e instrumentação puramente observacional de `TR-04` (sem partida MR12 completa e sem correção preventiva em `TR-04`).
- **Checkpoint Estruturado:** `reports/melhorias_pro/melhoria_pro_v3/block5_integrated_prep/execution_checkpoint.json`

> [!IMPORTANT]
> Todos os resultados abaixo referem-se a validação **controlada** (`UNIT` / `CONTROLLED`). Nenhuma partida MR12 completa foi executada neste bloco (`ORGANIC_VALIDATION_PENDING`). Nenhuma chancela humana (`APPROVED_BY_USER`) foi emitida (Regra `05`).

---

## 1. Baseline e Integridade Prévia

| Campo | Valor Verificado |
|---|---|
| `GIT_HEAD` | `b629cdc5f2eceb617a481a8fe2e6f1971cacab14` |
| Working tree (`git status --short`) | `242` entradas |
| DLL Baseline (Bloco 4 `UTL_CONTROLLED_PASS`) | `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` (`5775360` bytes) |
| SHA-256 Baseline | `742a22d0f37fb7b922f31f60a77356c49c44461792c9f67103b0d3ceada8cc7c` |
| Backup Regra `06` | `reports/melhorias_pro/melhoria_pro_v3/block5_integrated_prep/backup_rule06/CsBotManager.dll.block4_utility.bak` (`5775360` bytes, SHA-256 `742a22d0f37fb7b922f31f60a77356c49c44461792c9f67103b0d3ceada8cc7c`) |
| Manifest Regra `06` | `reports/melhorias_pro/melhoria_pro_v3/block5_integrated_prep/baseline_manifest.json` (`4706` bytes, SHA-256 `6de941349c3a88093b6c3f241a27e8fa23f0b1e922fd82ac502a0efd79b8a92b`) |
| Artefatos protegidos intactos | `20/20` (`100.00%`) |
| Budgets congelados preservados | `MaxRecoveriesPerPhase = 1`, `MaxRecoveriesGlobal = 2`, `MaxBodyBlockYieldTicks = 38`, `StuckContinuousTicksThreshold = 64` |
| `FlashSafetyPolicy` preservada | `MaxSafeAllyBlindDurationSeconds = 0.75f` |

---

## 2. Graphify Atualizado (`OBS-01` — Parte A)

Reconstrução executada em modo **AST determinístico puro** (`graphify v0.9.131`, custo `0` tokens) sobre `5761` arquivos de código (`5147` extraídos + `614` em cache), substituindo o grafo congelado de `2026-12-22`.

| Métrica | Antes (`2026-12-22`) | Depois (`2026-12-29`) |
|---|---|---|
| Nós | `21190` | `24085` |
| Arestas | `50358` | `65304` |
| Comunidades | — | `600` (`480` exibidas, `120` omitidas) |
| Extração | — | `86% EXTRACTED`, `14% INFERRED` (`9414`, conf. média `0.84`), `0% AMBIGUOUS` |
| Custo de tokens | — | `0 input / 0 output` |
| Saúde do grafo | — | `missing_endpoint_edges = 0`, `self_loop_edges = 25`, `dangling_endpoint_edges = 8674` (símbolos externos NuGet/.NET) |
| Aviso HTML | — | `24085 > 5000` nós (limite de visualização HTML) |

- **Artefatos gerados (natureza `REAL`):**
  - `graphify-out/graph.json`: `41831032` bytes | SHA-256 `789234a3c97a42246e8977b19cebe2094966dfaa8b95b53f913862be00224ac4`
  - `graphify-out/GRAPH_REPORT.md`: `118329` bytes | SHA-256 `7275fdd2d9ce2148ca28da9bd7eff82dfd7f1e4d2be458bd85b6d670a1b6454d`
  - `reports/melhorias_pro/melhoria_pro_v3/block5_integrated_prep/graph_impact_report.json`: `108111` bytes | SHA-256 `9b28eb935fcd03bdea38ed2c038f76d881ab00824e75070bdf44b0c261271ce9`
  - `docs/architecture/SYSTEM_MAP.md`: `13546` bytes | SHA-256 `30edfc4b159353c6d542adecc8f4b2099fd464f6a96dce67ad4209fd4136ba38`
- **Verificação de nós-chave (`8/8 = 100.00%`):** `PositioningV4TacticalContinuity`, `StandSpotSafetyEvaluator`, `BotWeaponAuthorityGate`, `SlotOwnershipLeaseView`, `UnsafeCcsBotMemoryBridge`, `DecisionTraceAuditLogger`, `FreezeTimeC4AuditLogger`, `run_consolidated_regression`.
- **Análise de impacto estrita:** `python .agents/skills/csbot-graph-impact/scripts/analyze_graph_impact.py --strict` → **`verdict: PASS`**, `5/5` fluxos críticos analisados.

---

## 3. Instrumentação de Rastreabilidade (`OBS-01` — Parte B)

- **Arquivo criado:** `src/CsBotManager/Telemetry/DecisionTraceAuditLogger.cs` (`10726` bytes, SHA-256 `32783388e2cd38f6acbbd2044e00c381372afbba7a185faaeae50cd842912305`).
- **Arquitetura leve e assíncrona:** `BlockingCollection` limitada a `4096` entradas, `TryAdd` não-bloqueante (zero I/O síncrono por tick), codificação UTF-8 sem BOM, flush em lote quando a fila esvazia, deduplicação por transição, sanitização `float.IsFinite` e `Dispose()` seguro (só libera fila/CTS quando `Join(2000)` retorna `true`).
- **Pontos instrumentados:**
  - `src/CsBotManager/CsBotManagerPlugin.cs` (`576506` bytes, SHA-256 `1c5749c4b6e9808c5c9d7f8324c8eed431a33925e7d05635b20b076237553b87`): `DECISION:IGL`, wiring de `OnArbitrationTransition` e `OnUtilityDecisionTrace` (com `team` e `has_c4` reais), cleanup em `Unload`.
  - `src/CsBotManager/MovementArbitrator.cs` (`100427` bytes, SHA-256 `5d4bf5505b96eabc16c2614d8bb33a4b5d68f8e43ceaf37cf7147d0c3da84d7a`): `AUTHORITY:MOVEMENT_ARBITRATOR` somente em transição real (`WinningSource`/`WinningKind`/`IsStopping`).
  - `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs` (`184281` bytes, SHA-256 `f048580f27e6d7bda22dbeb2e0b5958b6b974e9ecfad1b775e715a4ebe49e04c`): `DECISION:UTILITY`, `PHYSICAL_ACTION:UTILITY`, `RESULT:UTILITY`.
- **Evidência real capturada (`6/6` arquivos válidos, `bad_lines = 0`, sem BOM, `593` eventos, natureza `REAL`):**
  - Distribuição: `DECISION:IGL = 24`, `DECISION:UTILITY = 19`, `AUTHORITY:MOVEMENT_ARBITRATOR = 524`, `PHYSICAL_ACTION:UTILITY = 11`, `RESULT:UTILITY = 15`.

| Arquivo (`reports/melhorias_pro/melhoria_pro_v3/block5_integrated_prep/`) | Bytes | Linhas | `bad_lines` | BOM | SHA-256 |
|---|---|---|---|---|---|
| `decision_trace_audit_match_20261229_122251.jsonl` | `95572` | `229` | `0` | `false` | `be869e69c33c43714c645ef6c232b52dfdbe2c1c67284be62d39acc94e05feca` |
| `decision_trace_audit_match_20261229_122421.jsonl` | `42239` | `101` | `0` | `false` | `cb8a9bd0a101106c77d7b797225ec0d51e11580a0e81d418c89e99a99643a93e` |
| `decision_trace_audit_match_20261229_122512.jsonl` | `12132` | `28` | `0` | `false` | `e2a8df0efd2d26cac54e5270ac9e77277472f9e2fef1f4b5bbc015da04c3f85f` |
| `decision_trace_audit_match_20261229_122604.jsonl` | `18008` | `42` | `0` | `false` | `5f3c40b59bdaa04262d20c00156d4df69498c75286f3104b1705072f8706069e` |
| `decision_trace_audit_match_20261229_122659.jsonl` | `32926` | `77` | `0` | `false` | `7e90c5cec4076a0c255767b61d9fb8b54389ec14e339de4c198fbc5abd7a53e1` |
| `decision_trace_audit_match_20261229_122819.jsonl` | `49257` | `116` | `0` | `false` | `0316c8ff1bd4f24a9b25fb7ef39daf50c2df8ae90c9d33648b4e9ab1880e0773` |

- **Nota honesta (P3):** `DecisionTraceStage.INTENT` está definido no enum/switch/testes unitários, mas ainda não possui emissor dedicado em produção (o estágio de intenção trafega no campo `intent_source` dos eventos emitidos).

---

## 4. Matriz de Regressão por Classe de Comportamento (`QA-03` — Parte A)

- **Arquivo criado:** `docs/quality/REGRESSION_MATRIX_BY_BEHAVIOR_CLASS.md` (`5551` bytes, SHA-256 `518c608d52219d0e39735af649b63669dc922b53be2e936a5713a49963422041`).
- **Cobertura alcançada na execução consolidada:** `24/24` (`100.00%`) classes de comportamento cobertas, zero cenários duplicados e zero classes ausentes (`missing_classes = None`).

---

## 5. Runner Consolidado de Regressão (`QA-03` — Parte B)

- **Arquivo criado:** `tools/run_consolidated_regression.py` (`23572` bytes, SHA-256 `62c50ff75c26f56f09f13e2746e4e7a2bb4b734d1f6f3d687c41471f9b257b35`).
- **Testes unitários do runner:** `tests/test_consolidated_regression_runner.py` (`3171` bytes, SHA-256 `eddd0db99de8cd85da7539d01008c8269c6081d7070117e1a0ac574ca62df16f`).
- **Garantias implementadas:**
  - Preflight de DLL/paridade e limpeza de processos antes de rodar;
  - Execução de xUnit (15 classes) + 6 suítes CS2;
  - Classificação explícita: `PASS` / `FLAKY_PASS_ON_RETRY` / `FUNCTIONAL_DEFECT`;
  - Soma de exceções (`stdout_exceptions_total`) através de **todas** as tentativas + `stderr_log`;
  - Preservação de relatórios individuais por tentativa (`*_a{N}.json`);
  - Validação automática de integridade UTF-8 sem BOM dos JSONLs de `OBS-01` e `TR-04`.
- **Evidência bruta consolidada (`REAL`):** `reports/melhorias_pro/melhoria_pro_v3/block5_integrated_prep/consolidated_regression_report.json` (`15784` bytes, SHA-256 `69ef1290d6a5452d24f7a7bf08ab98f6913c0e4ddca34396b23547aa0fc702e5`).

---

## 6. Reavaliação Arquitetural (`ARC-01`: `ARQ-02` e `PERF-09`)

- **Veredito:** **`NO_CHANGE_JUSTIFIED`** (nenhuma refatoração especulativa realizada).
- **`ARQ-02`:** dividir `BotLocomotionDriver.cs` ou `UtilityLineupTaskCoordinator.cs` apenas por tamanho adicionaria risco de regressão sem benefício causal demonstrado. Os dois novos loggers foram isolados corretamente em `src/CsBotManager/Telemetry/`.
- **`PERF-09`:** `NavMeshGraph.cs` A* já utiliza `ConcurrentDictionary` (`_pathCache`/`_filteredPathCache`). Um pool compartilhado estático introduziria risco de reentrância/corrupção sem evidência de ganho medido em runtime.

---

## 7. `TR-04` — Instrumentação Observacional de Freeze-Time / C4

> [!WARNING]
> **ZERO correção preventiva aplicada em `TR-04`.** Nenhuma alteração em spawn, freeze time ou movimento foi realizada. Status preservado como **`RESIDUAL_OPEN, ROOT_CAUSE_UNKNOWN`**.

- **Arquivo criado:** `src/CsBotManager/Telemetry/FreezeTimeC4AuditLogger.cs` (`30180` bytes, SHA-256 `d95b55d368f91aeed18b4c575fb6e4ccf7e9785cff68e37609cc83a69c5ed304`).
- **Características:** `BlockingCollection(4096)` assíncrono, UTF-8 sem BOM, `_stateLock`, dedup `_currentRoundSummarized`, exportação atômica via `.tmp` + `File.Move`, `SafeFinite`, `Dispose()` seguro, `7` classificações canônicas (`INSUFFICIENT_EVIDENCE`, `NORMAL_FREEZE_RELEASE`, `POSITION_TELEPORT`, `VELOCITY_ONLY_TELEPORT`, `ANGLE_ONLY_TELEPORT`, `EARLY_MOVEMENT`, `VISUAL_ARTIFACT`).
- **Cobertura de instrumentação:** todos os `17` sites `pawn.Teleport(...)` não-cenário de produção + `OnRoundStart`, `OnPlayerSpawn`, `OnRoundFreezeEnd`, `EnforceC4Discipline` (observação pré/pós com `IsValid && PawnIsAlive`), `OnTick` (janela freeze + `32` ticks) e `OnRoundEnd` (snapshot main-thread).
- **Evidência real capturada (`6/6` JSONLs + `6/6` summaries, `bad_lines = 0`, sem BOM, `29008` eventos, natureza `REAL`):**
  - Tipos de evento: `PAWN_TELEPORT_CALL = 23261`, `FREEZE_MOVEMENT_SAMPLE = 5355`, `PLAYER_SPAWN = 174`, `RESPAWN_DURING_FREEZE = 60`, `FIRST_PHYSICAL_MOVEMENT = 60`, `FIRST_NAV_ORDER = 50`, `ROUND_START = 18`, `ROUND_FREEZE_SUMMARY = 12`, `C4_DISCIPLINE_OBSERVED = 12`, `ROUND_FREEZE_END = 6`.
  - Classificação dos `23261` `PAWN_TELEPORT_CALL`: `VELOCITY_ONLY_TELEPORT = 4949`, `INSUFFICIENT_EVIDENCE = 18312`, **`POSITION_TELEPORT = 0`** (`teleport_has_pos = true` em `0/23261`, `0.00%`).
  - *Nota:* Em cenários controlados de suíte, vários spawns/restarts ocorrem em `freeze_time` com `round_freezetime_end_tick = -1`; apenas uma partida orgânica MR12 poderá fechar a causa-raiz de `TR-04`.

| Arquivo JSONL (`reports/melhorias_pro/melhoria_pro_v3/block5_integrated_prep/`) | Bytes | Linhas | `bad_lines` | SHA-256 |
|---|---|---|---|---|
| `freeze_time_c4_audit_match_20261229_122251.jsonl` | `4191985` | `5007` | `0` | `6ad967f9523df7baa54ce9cf60051a9e961f8c3f174a8c8afe3afac7e747d665` |
| `freeze_time_c4_audit_match_20261229_122421.jsonl` | `2569321` | `3074` | `0` | `1ea5b260c22ce910531220f3dfa746f82cdc9037db22b4f6bc23985b52239b01` |
| `freeze_time_c4_audit_match_20261229_122512.jsonl` | `2093346` | `2517` | `0` | `525f014a1429298bada3a9fefdf91e7f42c6f6b437f9f8bb6b4e3b93de50ced5` |
| `freeze_time_c4_audit_match_20261229_122604.jsonl` | `1866814` | `2245` | `0` | `dcb27e5c3130602974df03e07b1b39b28cf0957e6f5a816d0eb8a909e5ae15a2` |
| `freeze_time_c4_audit_match_20261229_122659.jsonl` | `8605624` | `10316` | `0` | `584261724db2aaa7b81f83f09ac73ebb824f28abd92c7916976728154364432d` |
| `freeze_time_c4_audit_match_20261229_122819.jsonl` | `4885364` | `5849` | `0` | `8d873307ee719b424fe7949ffcf42b038d062d06d0d89cbd1ef862cbf24353e0` |

| Summary JSON (`reports/melhorias_pro/melhoria_pro_v3/block5_integrated_prep/`) | Bytes | SHA-256 |
|---|---|---|
| `freeze_time_c4_summary_match_20261229_122251.json` | `992` | `42e15ca3c115cbb5e4d2457d75b08e77a3090c0c848687c8df13021e9edc1c7c` |
| `freeze_time_c4_summary_match_20261229_122421.json` | `991` | `ba4f40a7e35173007da558d8176f7be3ca66cbad6c3d79f3006c57edef9cd9a6` |
| `freeze_time_c4_summary_match_20261229_122512.json` | `991` | `87bb856e8cf24928f289c3a0abc385bd00422e55797337a882445283cf1c2c5e` |
| `freeze_time_c4_summary_match_20261229_122604.json` | `991` | `4a762000b10cd19e5505cbfcee0c49db3a26bfc97ce15f352f6cd065b0474dac` |
| `freeze_time_c4_summary_match_20261229_122659.json` | `991` | `6472fdce79a79a5b023cf198042627904535b92cc151b28eae82e76efd4b2b07` |
| `freeze_time_c4_summary_match_20261229_122819.json` | `991` | `7746f19229060f086b6b40a8ec21166e6c6c3cce8bbf02be1e1109df753815b4` |

---

## 8. Testes e Revisão Independente

- **Build Release:** `0` erros (`47` warnings pré-existentes).
- **Revisão independente read-only (Regras `07`/`09`):** `Block 5 Observability & Safety Reviewer` — Rodada 1 `BLOCKED` (`P0:0 | P1:2 | P2:6 | P3:8`) → todos os `2` P1, `6` P2 e `4` P3 rápidos corrigidos → Rodada 2 **`APPROVED`** (`P0:0 | P1:0 | P2:0 | P3:4`); subagente encerrado (`0` ativos).
- **Comando consolidado reproduzível:**
  `python tools/run_consolidated_regression.py --profile full --flakiness-retries 1 --output-dir reports/melhorias_pro/melhoria_pro_v3/block5_integrated_prep`
- **Testes unitários Python:** `python -m unittest tests/test_consolidated_regression_runner.py` → **`5/5 PASS`** (`100.00%`).
- **Testes unitários xUnit (15 classes, inclui `tests/CsBotManager.Tests/Block5ObservabilityAndFreezeTests.cs` `10709` B, SHA-256 `4a1bd0656bd3817495792adc7a7d1a0dff8a03d7b6cbb66d4e05c2853e5dacdf`):** **`147/147 PASS`** (`100.00%`, `0` falhas, `0` ignorados, `3s`).
- **Suítes controladas no servidor CS2 (`51/51 PASS`, `100.00%`, `stdout_exceptions_total = 0`, `flaky_suites = []`, `functional_defects = []`, `running_dedicated_after = 0`):**

| Suíte CS2 | Resultado `(N/D)` | Tentativas | Flaky | Exceções | Relatório Bruto | SHA-256 |
|---|---|---|---|---|---|---|
| `BLOCK4_UTILITY_SUITE` | `8/8` (`100.00%`) | `1` | `false` | `0` | `reports/melhorias_pro/melhoria_pro_v3/block5_integrated_prep/block4_utility_suite_report.json` | `d06cb6eddfb7eac5d6af6c6b37e373503ab6fb4d46a779826b52c68d7827ef2f` |
| `WAVE4_FLASH_SUITE` | `4/4` (`100.00%`) | `1` | `false` | `0` | `reports/melhorias_pro/melhoria_pro_v3/block5_integrated_prep/wave4_flash_suite_report.json` | `f2d232e6d46f0c66df677cf6854da01da45fd68f7f423f9d28926f560a0e5155` |
| `BLOCK1_MOV01_SUITE` | `5/5` (`100.00%`) | `1` | `false` | `0` | `reports/melhorias_pro/melhoria_pro_v3/block5_integrated_prep/block1_mov01_suite_report.json` | `7fc42327ef91efba25262737cf3b03636eafdd0cd9120e5465fcba202f8f9526` |
| `BLOCK2_TR02_SUITE` | `5/5` (`100.00%`) | `1` | `false` | `0` | `reports/melhorias_pro/melhoria_pro_v3/block5_integrated_prep/block2_tr02_suite_report.json` | `fc5b146a7b478e1686e7ed1a43d2329867a7c197cef1f7e9ce4803fdfb4f7d49` |
| `BLOCK3_CT01_SUITE` | `5/5` (`100.00%`) | `1` | `false` | `0` | `reports/melhorias_pro/melhoria_pro_v3/block5_integrated_prep/block3_ct01_suite_report.json` | `3e71c64390cacba29c71e9335af118f4faeab3f8fb3aaa56562f34fd93ba4033` |
| `FUNCTIONAL_GAPS` | `24/24` (`100.00%`) | `1` | `false` | `0` | `reports/melhorias_pro/melhoria_pro_v3/block5_integrated_prep/functional_gaps_report.json` | `ddbead4a84b61886ce516593b8cec8ccb2d3ecff032f3ac50b64c89790eaa87d` |

---

## 9. Performance sob Instrumentação (`REAL` — `BLOCK4_UTILITY_SUITE`, `3440` ticks)

| Artefato de Telemetria | Bytes | SHA-256 |
|---|---|---|
| `reports/melhorias_pro/melhoria_pro_v3/block5_integrated_prep/block5_server_tick_latency_audit.json` | `9326` | `da5ddf023eefbac2c56d67724a501c2f511ed10d9e55f6b1af463a992ddacbc1` |
| `reports/melhorias_pro/melhoria_pro_v3/block5_integrated_prep/block5_component_latency_audit.json` | `5873` | `748db940f52e0655f05580d168f77b0f279e4e4d7ac4c8f9540eec6ac5049b50` |
| `reports/melhorias_pro/melhoria_pro_v3/block5_integrated_prep/block5_mlmove_latency_audit.json` | `1223` | `27ee98cf073423af42ef9756f3ccdcdee7a253285a28b5aecfcf7514a4412df1` |

- **Servidor (`server_main_thread`, `6.04` bots médios):** `effective_tickrate_hz = 61.43 Hz`, `tick_wall_delta_ms`: `mean = 16.275 ms`, `p50 = 15.5743 ms`, `p95 = 17.3961 ms`, `p99 = 24.353 ms`, `max = 857.2225 ms`; overruns: `>budget (15.625ms) = 1683/3440 (48.92%)`, `>20ms = 42/3440 (1.22%)`, `>31.25ms = 28/3440 (0.81%)`.
- **GC e Memória:** `gen0 = 67`, `gen1 = 8`, `gen2 = 1`, `managed_heap_avg = 31.97 MB`, `managed_heap_peak = 49.75 MB`, CPU equivalente `0.812` cores (`4.06%` host).
- **Overhead do profiler:** `1.281 us/tick`.
- **Componentes (Regra `03`: suporte zero reportado como `N/A`):**

| Componente | Chamadas (`n`) | `MeanMs` | `P50Ms` | `P95Ms` | `P99Ms` | `MaxMs` |
|---|---|---|---|---|---|---|
| `OnTick_Total` | `1433` | `3.5626` | `1.5616` | `6.2307` | `14.1934` | `369.6353` |
| `BotLocomotionDriver_Total` | `3440` | `2.1828` | `0.9871` | `5.7116` | `7.6342` | `218.5755` |
| `MovementArbitrator_ResolveAndApply` | `3440` | `0.4862` | `0.3436` | `0.9242` | `1.9187` | `128.708` |
| `MicroMoveEngine_OnTick` | `3440` | `1.1002` | `0.0458` | `4.4519` | `5.0904` | `102.0303` |
| `BotLocomotionDriver_NavAndObjectives` | `3440` | `0.331` | `0.2135` | `0.4308` | `1.6189` | `85.9901` |
| `UtilityTaskCoordinator_OnTick` | `3440` | `0.0485` | `0.0031` | `0.0518` | `0.1053` | `43.5985` |
| `UtilityThrowCoordinator` | `3441` | `0.0072` | `0.0015` | `0.0189` | `0.0353` | `4.9538` |
| `RadarTelemetryService` | `1433` | `0.4516` | `0.3319` | `0.7321` | `1.5396` | `40.5482` |
| `PerceptionAndIntelService` | `0` | `N/A` | `N/A` | `N/A` | `N/A` | `N/A` |
| `OnRoundEnd_AuditExport` | `0` | `N/A` | `N/A` | `N/A` | `N/A` | `N/A` |
| `MLMOVE ONNX` (`is_neural_model_loaded = true`, `warmup = 3.28ms`) | `0` | `N/A` | `N/A` | `N/A` | `N/A` | `N/A` |

---

## 10. Hashes e Paridade de Deploy

- **DLL Local Release:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5821440` bytes — SHA-256 `20d66698a94e6e7bc065580d9ad5b3dd080d96d092af35284cdaf7a6d9c9d187`
- **DLL Implantada no Servidor CS2:** `5821440` bytes — SHA-256 `20d66698a94e6e7bc065580d9ad5b3dd080d96d092af35284cdaf7a6d9c9d187`
- **Paridade (`DEPLOY_PARITY`):** `True`
- **Artefatos protegidos intactos:** `20/20` (`100.00%`)
- **Processos dedicados CS2 ativos após execução:** `0`

---

## 11. Pendências e Riscos Não Bloqueantes

1. **Validação orgânica integrada MR12 (`GATE E`):** pendente para `MOV-01`, `TR-02`, `CT-01`, `UTL-01..03` e `OBS-01` (`ORGANIC_VALIDATION_PENDING`).
2. **`TR-04` (`RESIDUAL_OPEN, ROOT_CAUSE_UNKNOWN`):** requer captura em partida orgânica MR12 para investigar causa-raiz; nenhuma correção preventiva foi aplicada.
3. **`TR-01` e `TR-03`:** mantidos abertos para avaliação na validação integrada.
4. **4 achados `P3` não bloqueantes da revisão R2 do Bloco 5:**
   - `CsBotManagerPlugin.cs:1137-1138`: caminho hardcoded para `debug_logs` (convenção pré-existente do plugin);
   - `CsBotManagerPlugin.cs:1170`: `DecisionTraceStage.INTENT` sem emissor dedicado em produção ainda;
   - `tools/run_consolidated_regression.py:342`: ramo de timeout/saída antecipada retorna `stdout_exceptions: 0` sem varrer logs (não mascara falha pois `timeout=True` já dispara retry/defeito);
   - `tools/run_consolidated_regression.py:116`: chave `failed_scenarios_on_attempt_1` agrega `attempts[:-1]` quando `flakiness_retries > 1`.
5. **Chancela humana:** `HUMAN_HOMOLOGATED = NENHUM` (`APPROVED_BY_USER = FALSE`).

---

## 12. Tracker Mestre Atualizado

`CsBot_Master_Issues_Tracker.md` atualizado de forma **estritamente preservativa** em `2026-12-29` (todos os 19 Pontos Mestres e histórico das Ondas 1–5 e Blocos 1–4 mantidos intactos):
- `OBS-01`: `IMPLEMENTED` / `CONTROLLED_VALIDATED` (`ORGANIC_VALIDATION_PENDING`)
- `QA-03`: `FIXED_AND_CONTROLLED_VALIDATED`
- `ARC-01`: `NO_CHANGE_JUSTIFIED`
- `TR-04`: `RESIDUAL_OPEN, ROOT_CAUSE_UNKNOWN`
- `MOV-01`, `TR-02`, `CT-01`, `UTL-01..03`: `CONTROLLED_VALIDATED, ORGANIC_VALIDATION_PENDING`
- `QA-01`, `QA-02`: `FIXED_AND_CONTROLLED_VALIDATED`

---

## 13. Veredito Final

- **Veredito Canônico:** **`BLOCK5_READY_FOR_INTEGRATED_VALIDATION`**
- **Rótulo de Revisão:** `AGENT_REVIEWED`
- **`APPROVED_BY_USER`:** `FALSE`
- **`HUMAN_HOMOLOGATED`:** `NENHUM`
- **Próximo passo recomendado (aguarda autorização humana — Regra `08`):** executar a partida integrada MR12 (`GATE E`) com `OBS-01` e `TR-04` ativos para validar organicamente os Blocos 1–5 e determinar a causa-raiz de `TR-04`.
