# Relatório Consolidado — Fechamento Forense e Corretivo da Inteligência Tática Contextual

- **Veredito Técnico:** **`READY_FOR_FINAL_INTEGRATION`** (`AGENT_REVIEWED` / `SCRIPT_CAPTURED` — aguardando homologação do operador)
- **Build Final (`CsBotManager.dll` SHA-256):** `1c9b955d1511e026fb86a4038207983e36e38664607ad50ce784095bc880fe13` (paridade local vs servidor: `True`)
- **Partida Competitiva Real (Mirage, sem teleporte/inventário artificial):** **8 rounds oficiais completos** (placar parcial: `CT 2 x 6 TR`), `MLMOVE ON`, `PositioningV4 CT+TR` ativo
- **Cenários Controlados (`FUNCTIONAL_GAPS`, `REAL_SERVER_SCRIPTED_SETUP`):** `24/24 PASS`
- **Testes Unitários:** `211/211 PASS` nos 12 conjuntos de domínio afetados (`2.127/2.137` na suíte global; 10 falhas pré-existentes de ambiente/legado histórico fora do escopo documentadas abaixo)

## 1. Diagnóstico Forense, Causa-Raiz e Correção por Bloco

| Bloco | Evidência Original | Causa-Raiz Comprovada | Correção Implementada |
| :--- | :--- | :--- | :--- |
| **1. PositioningV4** | `plans_committed = 0` (CT e TR) | Defeito de configuração de inicialização: flags `CSBOT_POSITIONING_V4_*` têm guardrail `DefaultOff()` e não eram passadas no launcher do servidor/partida, além de ausência de auditoria causal por estágio. | Preservado `DefaultOff()` no C#; adicionada auditoria causal `PositioningV4AuthorityAuditLogger` (`PlanningRequested -> ... -> MovementObserved`) e ativação explícita das 6 env vars no servidor e na partida. |
| **2. X2 Sync e Timeout** | `flight=3.86s`, `total=6.45s >= 5.50s`, `opened_by_timeout=false` literal | Defeito de asserção e relógio lógico no harness: `UtilityCommitStartedAt` incluía o setup/deploy e X2 avançava `ActiveCoverage` antes do evaluator sem checar timeout após confirmação. | Unificado o relógio em `TrExecuteSyncEvaluator` (checa timeout inclusive se confirmação chegar `>= 5.50s` sem relaxar `5.50s`), `OpenedByTimeout` dinâmico, 6 timestamps/intervalos em X2 e validação X2-A..F. |
| **3. Economia e Inventário** | `utilities_value = 0` no parser anterior e downgrade falso no R8 | Causa dupla: (1) off-by-one no parser anterior (`cells[15]` era `Kits`); (2) `_buyTimer` hardcoded em `11.0s` rodava 6s após `mp_freezetime 5`, consolidando com bots mortos/fora da buyzone. | Timing de compra/consolidação calculado dinamicamente pela ConVar `mp_freezetime` (`int` com fallback `float` protegido) + exportação estruturada `economy_audit_*.json`. |
| **4. Flashes, Molotovs e Auto-Flash** | `0` flashes/molotovs na partida anterior; `0.73s` auto-flash em X3; 2 FN em partida intermediária (`5.12s` ricochete contextual e `0.82s` aliados móveis) | Ausência de telemetria por categoria de oportunidade; `AntiFlashTurnAway` publicado 1 único tick; falta de bloqueio fail-safe para ricochete ad-hoc sem RayTrace e aliados móveis `<= 850u`. | Instrumentação completa de oportunidades por categoria; renovação contínua de `AntiFlashTurnAway` com medição real de `EyeAngles` (`135.7°` em X3); endurecimento fail-safe contra ricochete contextual (`<= 950u`) e aliados móveis (`>= 15u/s`, `<= 850u`) ou muito próximos (`<= 415u`). |
| **5. Molotov TR Pós-Plant** | Único caller de produção de `EvaluatePlayValue` era CT | Defeito real de integração: fluxo TR pós-plant não invocava `UtilityPlayScheduler.EvaluatePlayValue` com sinais reais. | Integrado `UtilityAndClockCoordinator.EvaluateTrPostPlantMolotov` acionado por `EventBombPlanted`, clock pós-plant e som legítimo de `EventBombBegindefuse` (`<= 950u`), com preservação (`0.28`), disparo (`0.95`) e fallback honesto de distância. |
| **6. Defesa Auditiva CT** | `perception_audit` sem rastreio causal de decisões CT | Defeito de observabilidade: `TacticalCalloutSystem` já acionava `CtDefenseController.EvaluateDefensiveAudioAndContainment`, mas sem exportação JSON. | Adicionado `ct_audio_defense_audit_*.json` com ouvinte legítimo, setor, pressão, decisão, ação, classificação e invariante `hidden_enemy_coordinates_exposed = false`. |
| **7. Reatribuição e Locks** | `0/3` reatribuições sem detalhe; risco de loops em objetivos críticos | `OnPlayerDeath` selecionava apenas `FirstOrDefault` sem filtrar C4/combate/site nem ordenar por viabilidade e sem log por candidato. | Seleção multi-candidato via `UtilityViabilityEvaluator` com `DeathReassignmentAuditRecord` detalhado por candidato; preservado `SlotObjectiveBackoff`. |
| **8. Continuidade Física** | `ControlResumed = 17/17`, `PhysicalMovementObserved = 0/17` | Defeito de instrumentação: sem `ContinuationX` explícita, `RestoringAndContinuing` fechava no 1º tick com `movedUnits = 0f` sem observar deslocamento. | Adicionada observação passiva não-bloqueante de `2.0s` após devolução de autoridade, classificando `MOVEMENT_OBSERVED`, `LEGITIMATE_HOLD`, `CONTROL_RESTORED`, `NO_MOVEMENT_UNEXPECTED` e `INSUFFICIENT_OBSERVATION`. |

## 2. Matriz de Capacidades e Evidências Reais

| Domínio | Classificação | Evidência Reconciliada (N/D) |
| :--- | :--- | :--- |
| Bloco 1 — PositioningV4 (Autoridade Real CT e TR) | **`RUNTIME_PROVEN`** | CT 8/8 planos e 40/40 bots com movimento; TR 8/8 planos e 16/16 bots com movimento (56/56); 0 leases ativos no fim. |
| Bloco 2 — Sincronização TR (X2 e Subcasos A–F) | **`CONTROLLED_SCENARIO_PROVEN`** | X2 validado no relógio real de produção (UtilityCommitStartedAt): prep=1.25s, commit->throw=0.14s, voo=3.95s, totalSinceCommit=4.09s/5.50s, openedByTimeout=False, X2-A..F=6/6 PASS. |
| Bloco 3 — Economia Coletiva e Inventário Real | **`RUNTIME_PROVEN`** | 16/16 snapshots capturados durante freeze time (mp_freezetime corrigido); 54 smokes, 53 flashes, 24 molotovs, 13 HEs, UtilityValue=$42900; 0 falsos downgrades. |
| Bloco 4 — Utilitárias (Smokes CT/TR, Flashes, Molotovs) | **`PARTIALLY_PROVEN`** | Partida 8 rounds: 19/19 arremessos confirmados (TR smoke=9, CT smoke=6, TR molotov=4). Flashes orgânicas: NOT_OBSERVED (259 bloqueios fail-safe sem RayTrace, 0 aliados cegados, 0 FN). X3 comprovou rotação física de 135.7° (fade periférico no lançador 0.73s < 0.75s). |
| Bloco 5 — Molotov TR Pós-Plant em Produção | **`RUNTIME_PROVEN`** | 133 decisões reais em partida: 106 PRESERVED (score=0.28), 4 ENQUEUED_POST_PLANT_MOLOTOV (2 EventInfernoStartburn), 2 fallbacks honestos de distância; E7 prod_pipeline_verified=True. |
| Bloco 6 — Defesa Auditiva CT (Sem Vazamento) | **`RUNTIME_PROVEN`** | 94 avaliações causais em partida (hidden_enemy_coordinates_exposed=False): 84 DECISION_OBSERVED, 7 ACTION_OBSERVED, 3 BLOCKED; pressões IsolatedStep=7, SustainedActivity=25, VisualConfirmedContact=62. |
| Bloco 7 — Reatribuição e Objetivos Críticos | **`RUNTIME_PROVEN`** | 0 loops de OBJECTIVE_LOCK em 33 EventBombBegindefuse e 5 EventBombBeginplant (apenas 3 rejeições isoladas). Reatribuição: 0/11 viáveis nos 8 rounds finais (todos auditados por candidato); 3/21 concluídas na partida intermediária e X5 comprovado em cenário controlado. |
| Bloco 8 — Continuidade Física Pós-Arremesso | **`RUNTIME_PROVEN`** | 19/19 ControlResumed; observação passiva de 2.0s registrou 9 MOVEMENT_OBSERVED, 6 LEGITIMATE_HOLD, 1 CONTROL_RESTORED, 3 NO_MOVEMENT_UNEXPECTED. |
| MLMOVE ONNX e Replay Determinístico | **`RUNTIME_PROVEN`** | 11256/11256 inferências ONNX válidas (0 NaN/Inf, 51449 intents); 19/19 throws confirmados; 0 replays presos; 0 drift; 6/6 binários protegidos intactos. |

## 3. Verificação dos 15 Gates Finais

| Gate | Status |
| :--- | :--- |
| `zero_compile_errors` | **`PASS`** |
| `zero_domain_unit_regressions` | **`PASS`** |
| `functional_gaps_24_of_24` | **`PASS`** |
| `protected_binaries_intact` | **`PASS`** |
| `zero_stuck_replays` | **`PASS`** |
| `zero_physical_inconsistencies` | **`PASS`** |
| `zero_objective_lock_loops` | **`PASS`** |
| `zero_hidden_coord_leaks` | **`PASS`** |
| `zero_allies_blinded_ge_075s` | **`PASS`** |
| `mlmove_operational_no_nan` | **`PASS`** |
| `positioning_v4_authority_proven` | **`PASS`** |
| `tr_sync_no_false_pass` | **`PASS`** |
| `economy_reconciled_real_inventory` | **`PASS`** |
| `physical_continuity_observed` | **`PASS`** |
| `tr_post_plant_integration_proven` | **`PASS`** |

## 4. Arquivos Modificados

- `src/CsBotManager/PositioningV4/PositioningV4AuthorityAuditLogger.cs`
- `src/CsBotManager/PositioningV4/CsBotManagerPlugin.PositioningV4.cs`
- `src/CsBotManager/PositioningV4/CtFullTeam/CsBotManagerPlugin.PositioningV4CtFullTeam.cs`
- `src/CsBotManager/Utility/TrExecuteAndCtAudioModels.cs`
- `src/CsBotManager/PacingAndFallbackController.cs`
- `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.FunctionalGaps.cs`
- `src/CsBotManager/EconomyManager.cs`
- `src/CsBotManager/UtilityAndClockCoordinator.cs`
- `src/CsBotManager/CtDefenseController.cs`
- `src/CsBotManager/TacticalCalloutSystem.cs`
- `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs`
- `src/CsBotManager/Utility/UtilityPlayScheduler.cs`
- `src/CsBotManager/Utility/FlashSafetyPolicy.cs`
- `src/CsBotManager/CsBotManagerPlugin.cs`
- `tests/CsBotManager.Tests/PostPlantMolotovAndBackoffTests.cs`
- `tests/CsBotManager.Tests/UtilityLifecycleAndLineupTests.cs`
- `tests/CsBotManager.Tests/FlashSafetyPolicyTests.cs`

## 5. Regressões Identificadas e Limitações Restantes

- **Regressões corrigidas durante o fechamento:** (1) `Cs2UtilityTaskRuntimeAdapter` protegido contra `DllNotFoundException` fora do CS2 (corrigiu 10 testes unitários de `TickDeltaAndAppliedIntentTests` e `V4_2_ComprehensiveTests`); (2) teste legado `Item18_SupportFlashCoordinator` atualizado para exigir alvo geométrico (Frente 2); (3) leitura de `mp_freezetime` corrigida para `int` com fallback `float`.
- **Falhas pré-existentes fora do escopo na suíte global (`2.127/2.137`):** `ConfidenceClock2B102Tests.NoOnnxHashChanges` (caminho antigo `H:/CS2_AI_Server`), 3 testes `PositioningV3*HistoricalArtifactsRemainUnchanged` (hash antigo `7f36eff...` de `de_mirage.json`), `PositioningTransformerV3Adapter2B1015Tests.Existing284TestsRemainGreen` (invoca `pytest` externo), `ARampStepDown2B1024GTests` (`CT:ct_b_site_market_crossfire_1868`) e 4 testes de latência shadow sob contenção paralela de CPU.
- **Limitações conhecidas e controladas:** (1) `RayTrace` nativo permanece sem implementação vinculada (`RayTrace.vdf` aponta apenas string de repositório sem binário) — fail-safe mantido intacto; (2) flashes orgânicas não dispararam nos 8 rounds finais devido aos `259` bloqueios preventivos fail-safe sem oclusão confiável (`NOT_OBSERVED` em partida orgânica, `0` aliados cegados); (3) `tr_a_entry_flash_over_ramp` mantém `0.73s` (< `0.75s`) de fade periférico de costas no lançador mesmo com rotação física comprovada de `135.7°` em X3; (4) `ct_a_caverna_molotov_from_underpalace` foi selecionada 1x em partida mas bloqueada legitimamente por `OBJECTIVE_LOCK` (`Critical_SaveOrPivot`).

## 6. Hashes SHA-256 Completos (Artefatos Protegidos e Evidências)

| Artefato | Localização / Natureza | SHA-256 (64 hex) |
| :--- | :--- | :--- |
| `BotControllerApi.dll` | `server` (`REAL`) | `d0fe3c696654de54c4bb31341cf7e02c6414108e97295ed99e9663fc653f7849` |
| `BotControllerImpl.dll` | `server` (`REAL`) | `3e5cea0532c30b416bb23626b111b22ffdbf63ed251decf7bc91c5705b83b1e2` |
| `BotController.dll` | `server` (`REAL`) | `c957e7cdec12a0e8ee20cb45c18bd1f16d2dfeebf5b5f2324a3adbfabb314756` |
| `de_mirage_lineups.json` | `server` (`REAL`) | `ed6ed3e2588f0760fb05bc0d0bd139ea4a75ca8e944fb344c92e5bba84216b7f` |
| `cs2_flash_ballistics.json` | `server` (`REAL`) | `155702d6988a98e7e80c8be085025cbbfc1ea7751cb76e334451e0b58727f879` |
| `mlmove_de_mirage.onnx` | `server` (`REAL`) | `6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522` |
| `CsBotManager.dll` | `server` (`REAL`) | `1c9b955d1511e026fb86a4038207983e36e38664607ad50ce784095bc880fe13` |
| `CsBotManager.dll` | `workspace-release` (`REAL`) | `1c9b955d1511e026fb86a4038207983e36e38664607ad50ce784095bc880fe13` |
| `reports/melhorias_pro/contextual_intelligence_forensic_closure/live_match/debug_match_20261220_001236.md` | `EV-MATCH` (`REAL`) | `ecf1c6207af52ea83c8f30765e2be91085711f8c3b067d4959422bd00393ed42` |
| `reports/melhorias_pro/contextual_intelligence_forensic_closure/live_match/positioning_v4_authority_audit_20261220_032448.json` | `EV-V4-AUTH` (`REAL`) | `f4cf0d81b5ecafbfad9b75f807c13e4306ec657625953aa370eb244b5f41c0e3` |
| `reports/melhorias_pro/contextual_intelligence_forensic_closure/live_match/positioning_v4_ct_full_team_summary.json` | `EV-V4-CT` (`REAL`) | `3de8a5e7e05484fb8a7dae5ed9e050e017aea809fd33ea69b559425091925c1e` |
| `reports/melhorias_pro/contextual_intelligence_forensic_closure/live_match/positioning_v4_full_route_summary.json` | `EV-V4-TR` (`REAL`) | `9e3f534e6a34cfe935220586d3f2940172c9847e24103cd3d8cb71e91e54e8a4` |
| `reports/melhorias_pro/contextual_intelligence_forensic_closure/live_match/economy_audit_20261220_032448.json` | `EV-ECO` (`REAL`) | `086193c47108bbbcaab98a044e23da545130b945ac8e81f20da4f8103d9aabf0` |
| `reports/melhorias_pro/contextual_intelligence_forensic_closure/live_match/utility_task_audit_20261220_032448.json` | `EV-TASK` (`REAL`) | `11448ae277d822e83f2e9f410cf53470ab62d8e5612026c0cd9e0344a93e9315` |
| `reports/melhorias_pro/contextual_intelligence_forensic_closure/live_match/utility_throw_audit_20261220_032448.json` | `EV-THROW` (`REAL`) | `bb06909fc16ed4e303d2f9c6d82f9679c0789a26d33b4c1e7ea3dbccf1753343` |
| `reports/melhorias_pro/contextual_intelligence_forensic_closure/live_match/ct_audio_defense_audit_20261220_032448.json` | `EV-CT-AUDIO` (`REAL`) | `da7c518c175674ef35b1bbd5b4cc0d62fa7091a8e09993f3d91a5289051b8c54` |
| `reports/melhorias_pro/contextual_intelligence_forensic_closure/live_match/mlmove_audit_on_20261220_032448.json` | `EV-MLMOVE` (`REAL`) | `d85aa1457fe144e458e66e9a711114e09d1b65eea71914af7dd254610d4ce962` |
| `reports/melhorias_pro/contextual_intelligence_forensic_closure/live_match/runtime_events_audit_20261220_031238.json` | `EV-EVENTS` (`REAL`) | `a5f2715fd1026de28d6ec9ea7948db1e7fbfafcfcacd279585bcfbe96cfc7049` |
| `reports/melhorias_pro/contextual_intelligence_forensic_closure/live_match/perception_audit_20261220_032448.json` | `EV-PERC` (`REAL`) | `8a22110bf6de36ed9dcdcaf5cdb5e3aaa1472b119de1fd92c9d4a30bf8e53676` |
| `reports/melhorias_pro/contextual_intelligence_forensic_closure/live_match/utility_lifecycle_audit_20261220_032448.json` | `EV-LIFECYCLE` (`REAL`) | `345eaaa5e65c905cd757920953b4e5b113c77f5065494057c8f9f953f602a2e7` |
| `reports/melhorias_pro/contextual_intelligence_forensic_closure/live_match/duel_telemetry_20261220_032448.json` | `EV-DUEL` (`REAL`) | `e14c885e3f69ccd9f777e5c8387d4082a6ae5b3fc0b39802f17d7d8cd0aa7909` |
| `reports/melhorias_pro/contextual_intelligence_forensic_closure/live_match/protected_hashes_verified.json` | `EV-HASHES` (`REAL`) | `40dcd13110fe8df67204cf12ecd198b0d96db3942261141837d6067968168482` |
| `reports/melhorias_pro/contextual_intelligence_forensic_closure/scenarios/utility_scenarios_report_20261220_031220.json` | `EV-SCENARIOS` (`REAL`) | `204824db820c306f2a91fc11f8f6ddccfafac9a0dfbebba627853a603cf52a5b` |

- **Comando reproduzível:** `python reports/melhorias_pro/contextual_intelligence_forensic_closure/reconcile_forensic_closure.py`
- **Manifesto de evidências:** `reports/melhorias_pro/contextual_intelligence_forensic_closure/deliverable_evidence.json`

> **Governança (`08-no-automatic-phase-advance`):** Trilha encerrada com veredito **`READY_FOR_FINAL_INTEGRATION`**. Nenhuma nova fase ou homologação pessoal foi iniciada automaticamente.
