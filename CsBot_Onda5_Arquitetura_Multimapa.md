# CsBot — Onda 5: Modularização, Arquitetura Multi-Mapa e Organização do Código

**Status de revisão:** `AGENT_REVIEWED` (`APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`)  
**Veredito canônico da Onda 5:** **`WAVE5_AUTOMATED_PASS`** *(sem alteração funcional comprovada em suítes controladas e partida MR12 completa; residuais `MOV-01` e `TAC-03` mantidos abertos explicitamente fora do escopo)*  
**Baseline preservada (Onda 4.4):** `CsBotManager.dll` SHA-256 `72ad5806addd5eeb70dcd89705569b7985bdb8c92441b015258d09840d41c10f` (`5438976` bytes)  
**Nova build implantada (Onda 5):** `CsBotManager.dll` SHA-256 `1dac4814493ff85ea20f582d43f72ac5a73915bfe6d22eaa9c3cc0ee1571e2d9` (`5480960` bytes, `DEPLOY_PARITY = True`)  
**Perfil CT V4 externalizado em JSON:** `src/CsBotManager/MapProfiles/de_mirage_ct_v4_traversal_profiles.json` SHA-256 `57bfbf21e31fa7a0bc6fb38e0c564b734b631ea4d6be4309aaccf644eb7057ca` (`11066` bytes, paridade local/servidor `True`)  
**Artefatos protegidos/anteriores:** `19/19` intactos (`100.00%`)  
**Origem dos dados:** `REAL` (compilação Release, testes unitários xUnit, suítes controladas em servidor CS2 dedicado e partida competitiva MR12 não-scriptada em `de_mirage`).

---

## 1. Resumo Executivo

A Onda 5 executou a modularização estrutural, o isolamento de operações `unsafe`/nativas e a separação entre regras globais e dados específicos de `de_mirage`, preservando integralmente o comportamento competitivo, os contratos públicos, os budgets de recuperação (`MaxRecoveriesPerPhase = 1`, `MaxRecoveriesGlobal = 2`), os 21 offsets nativos de `server.dll`, os modelos ONNX e todos os 19 artefatos protegidos.

Destaques objetivos:
- **`AUTH-04`:** `unsafe` isolado exclusivamente em `src/CsBotManager/Native/INativeBotMemoryBridge.cs` (`UnsafeCcsBotMemoryBridge`), com `21/21` offsets preservados literalmente e zero ocorrências de `unsafe` no restante de `src/CsBotManager/`.
- **`MAP-02..07`:** Registros multi-mapa para classificação de setores (`SectorClassifierRegistry`), localização portátil de `nav_graph` (`NavGraphFileLocator`), consolidação de safe spots (`MapProfileManager.GetBuiltInSafeSpot`), resolução de alvos de utilitárias (`MapUtilityTargetRegistry`), catálogos táticos (`MapTacticalCatalogRegistry`), bounds registráveis (`MapPlayableBounds`) e externalização JSON *fail-closed* dos perfis CT V4 (`de_mirage_ct_v4_traversal_profiles.json` com paridade `8/8` arestas e `1/1` PortalChain).
- **Achado real de runtime capturado e corrigido na própria Onda 5:** A primeira rodada das suítes CS2 revelou `StartTrV4Failed:NavOrProfileMissing` (`WAVE4_4_PORTAL_SUITE: 0/3`, `WAVE4_3_NAVIGATION_SUITE: 1/6`, `FUNCTIONAL_GAPS: 23/24` com `X5: STANDSPOT_UNREACHABLE`) porque no carregador do CounterStrikeSharp `NavGraphFileLocator` não recebia `ModuleDirectory` e `NavMeshGraph.Default` cacheava `null` via `Lazy`. A correção portátil (`NavGraphFileLocator.RegisterSearchDirectory(ModuleDirectory)` + retry seguro no `NavMeshGraph.Default` + caminhada de roots `asmDir`/`baseDir`/`cwd`) resolveu imediatamente as 3 suítes (`24/24`, `3/3`, `6/6`).
- **`ARQ-01..03`, `MOD-01..03`, `PERF-09`:** `Models.cs` (`1161` LOC, `54` tipos públicos) dividido em 5 arquivos de domínio sem perda nem alteração de serialização JSON; `CsBotManagerPlugin.cs` reduzido de `11954` para `10565` LOC; `BotLocomotionDriver.cs` reduzido de `4819` para `4643` LOC; `UtilityLineupTaskCoordinator.cs` reduzido de `3871` para `3688` LOC; `MovementArbitrator.cs` com contratos extraídos (`161` LOC); `33` instâncias duplicadas de `new JsonSerializerOptions` substituídas por `CsBotJsonOptions.*` (`0` restantes em `src/`).
- **Validação independente (Regra 07):** Revisor somente-leitura (`Wave 5 Architecture Reviewer`, `research`, `pro`) emitiu **`APPROVED`** (`0 BLOCKER`, `3 MEDIUM`, `5 LOW`); todos os `3` itens `MEDIUM` foram corrigidos e retestados antes do deploy final. Subagente encerrado (`0` ativos).
- **Desempenho e estabilidade em MR12 real (`match_20261228_003410`, `CT 13 x 7 TR`, `20` rounds oficiais):** Zero regressão funcional ou de latência. `MovementArbitrator_ResolveAndApply` P99 caiu **`-11.32%`** (`2.1249 -> 1.8843 ms`), `BotLocomotionDriver_NavAndObjectives` P99 caiu **`-12.81%`** (`1.9544 -> 1.7041 ms`), `CT V4` completou `13/15` planos com `0` falhas de aresta (vs `1` na Onda 4.4) e `0` tentativas de recovery local (vs `6`), `MLMOVE` executou `25682/25682` inferências (`0` NaN/Inf, `16 Hz`), `0` exceções e `9/9` JSONLs rotacionados sem BOM com `5/5` legados intactos.

---

## 2. Backup Regra 06 e Procedimento de Rollback

- **Manifesto de baseline:** `reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/baseline_manifest.json` (SHA-256 `39e2061c6e6c56a7a65a60175ec4b52c234acebb8b600be020b64e4629d051d6`, `9550` bytes).
- **Backup imutável da DLL da Onda 4.4:** `reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/backup_rule06/CsBotManager.dll.wave4_4.bak` (SHA-256 `72ad5806addd5eeb70dcd89705569b7985bdb8c92441b015258d09840d41c10f`, `5438976` bytes).
- **Rollback determinístico:** (1) confirmar `0` processos `cs2.exe -dedicated`; (2) copiar `backup_rule06/CsBotManager.dll.wave4_4.bak` sobre `CsBotManager.dll` na pasta de plugins do servidor dedicado; (3) confirmar SHA-256 `72ad5806addd5eeb70dcd89705569b7985bdb8c92441b015258d09840d41c10f`.

---

## 3. Status por Achado da Onda 5

| ID | Classificação | Resumo objetivo da mudança / justificativa |
|---|---|---|
| `AUTH-04` | `REFACTORED_AND_VALIDATED` | `src/CsBotManager/Native/INativeBotMemoryBridge.cs` (`UnsafeCcsBotMemoryBridge`) isola 100% do código `unsafe` e os `21/21` offsets de `CCSBot`. `NativeCcsBotLocomotionBridge` não é mais `unsafe` e roteia toda leitura/escrita por `MemoryBridge` (com `ResetMemoryBridgeToDefault()` e teste com fake bridge). |
| `MAP-02` | `REFACTORED_AND_VALIDATED` | Criado `src/CsBotManager/Domain/Maps/ISectorClassifier.cs` (`ISectorClassifier`, `MirageSectorClassifierAdapter`, `ProfileDrivenSectorClassifier`, `SectorClassifierRegistry`). Migrados `18` call sites em 8 arquivos para `SectorClassifierRegistry.Active`, conectado em `MapProfileManager.LoadProfile`. Lookup case-insensitive em `PlantZones` corrigido após review. |
| `MAP-03` | `REFACTORED_AND_VALIDATED` | Criado `src/CsBotManager/Domain/Maps/NavGraphFileLocator.cs` (zero caminhos absolutos hardcoded em `NavMeshGraph.cs`, suporte a `CSBOT_MAP_PROFILES_DIR` e `RegisterSearchDirectory(ModuleDirectory)`). `NavMeshGraph.Default` passou a tentar novamente caso `RegisteredSearchDirectory` mude após retorno `null` inicial. |
| `MAP-04` | `REFACTORED_AND_VALIDATED` | Consolidado `MapProfileManager.GetBuiltInSafeSpot(string side)` e removido literal duplicado `(-1299.0f, -1160.9f, -168.0f)` em `BotLocomotionDriver.cs`. |
| `MAP-05` | `REFACTORED_AND_VALIDATED` | Criado `src/CsBotManager/Domain/Maps/IMapUtilityTargetResolver.cs` (`MirageUtilityTargetResolver`, `ProfileDrivenUtilityTargetResolver`, `MapUtilityTargetRegistry`). Adicionado `TryResolveTacticalUtilityTarget` em `UtilityLineupTaskCoordinator.cs`; migrados `4` call sites em `CtDefenseController.cs` e `PacingAndFallbackController.cs`; lookup case-insensitive em `PlantZones` corrigido após review. |
| `MAP-06` | `REFACTORED_AND_VALIDATED` | Criado `src/CsBotManager/TacticalCatalogs/MapTacticalCatalogRegistry.cs` (com `Register`/`Unregister`); migrados `TacticalUtilityIglEngine.cs` e `Commands/UnifiedHumanCommandRouter.cs` (parâmetro opcional `mapName`). Adicionados `RegisterBounds`/`UnregisterBounds`/`TryGetBoundsForMap` e `DefaultMirageBounds` thread-safe em `MapPlayableBounds.cs`. |
| `MAP-07` | `REFACTORED_AND_VALIDATED` | Externalizados os perfis CT V4 de `de_mirage` em `src/CsBotManager/MapProfiles/de_mirage_ct_v4_traversal_profiles.json` + carregador *fail-closed* `PositioningV4CtEdgeProfileLoader.cs` + `GetCachedForMap`/`CreateForMap`/`CreateEmptyForMap` em `PositioningV4CtEdgeProfileRegistry`. Paridade verificada (`8/8` arestas, `1/1` PortalChain, `EDGE_MISMATCHES=[]`, `PORTAL_CHAIN_MISMATCHES=[]`). Conectado em `PositioningV4CtFullTeamPlannerAndCoordinator.cs` e `PositioningV4CtRouteNavigator.cs`. |
| `ARQ-01` | `REFACTORED_AND_VALIDATED` | Extraídos `src/CsBotManager/Plugin/CsBotManagerPlugin.ChatCommands.cs` (`1049` LOC, todos os `[ConsoleCommand]` de chat) e `src/CsBotManager/Plugin/CsBotManagerPlugin.V3AuthorityBridge.cs` (`380` LOC, snapshots de telemetria V3 e ciclo de vida de abertura). `CsBotManagerPlugin.cs` caiu de `11954` para `10565` LOC (`27` comandos, `0` duplicados). |
| `ARQ-02` | `PARTIALLY_VALIDATED` | Extraídos `src/CsBotManager/Diagnostics/DefuseTraceWriter.cs` (instanciável com `Default`), `src/CsBotManager/Locomotion/BotLocomotionDriver.BombAndDefuse.cs` (`BotLocomotionDriver.cs` `4819 -> 4643` LOC) e `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.AuditExport.cs` (`UtilityLineupTaskCoordinator.cs` `3871 -> 3688` LOC). Classificado como `PARTIALLY_VALIDATED` porque `OpeningRouteCanaryController.cs`, `EconomyManager.cs`, `ProDuelAndPreAimController.cs` e coordenadores V3 receberam `NO_CHANGE_JUSTIFIED` nesta onda para evitar fatiamento mecânico e risco em lógica sensível. |
| `ARQ-03` | `REFACTORED_AND_VALIDATED` | Encapsulados os 10 dicionários `static` por slot de `NativeCcsBotLocomotionBridge` em `src/CsBotManager/Native/NativeLocomotionSlotStateStore.cs` e extraídos os contratos/enums de `MovementArbitrator.cs` (`161` linhas) para `src/CsBotManager/Locomotion/MovementArbitratorContracts.cs`, sem alterar resolução de 64 Hz ou buffers. |
| `MOD-01` | `REFACTORED_AND_VALIDATED` | `src/CsBotManager/Models.cs` (`1161` LOC, `54` tipos públicos) dividido em 5 arquivos sob `src/CsBotManager/Domain/Models/` (`TacticalEnumsAndOrders.cs`, `EconomyAndSaveModels.cs`, `MapProfileModels.cs`, `AdaptationAndObjectiveModels.cs`, `VoiceCommandModels.cs`), mantendo `namespace CsBotManager;` e 100% dos atributos JSON; arquivo original removido após verificação `54/54` (`0` faltantes, `0` extras). |
| `MOD-02` | `REFACTORED_AND_VALIDATED` | Criado `src/CsBotManager/Domain/Contracts/IWorldPoint3D.cs` com extensões `ToCsVector`/`Distance2DTo`/`Distance3DTo`, implementado em `MapVector3`, `MapChokepoint`, `MapPlantSpot`, `CtVec3`, `GroundOrigin`, `EyePosition` e `WorldAimPoint` sem alterar propriedades JSON. Extraídos DTOs de utilitárias para `src/CsBotManager/Utility/UtilityTaskContracts.cs`. |
| `MOD-03` | `REFACTORED_AND_VALIDATED` | Criado `src/CsBotManager/PositioningV4/Contracts/PositioningSharedAuthorityContracts.cs` (`PositioningAuthorityPhaseKind`, `IPositioningAuthorityLeaseSummary`, `PositioningAuthorityLeaseSnapshot`) sem unificar as FSMs independentes de CT/TR/V3. |
| `PERF-09` | `REFACTORED_AND_VALIDATED` | Criado `src/CsBotManager/Serialization/CsBotJsonOptions.cs` (`Indented`, `Compact`, `CaseInsensitive`, `IndentedCaseInsensitive`). Substituídas todas as instâncias duplicadas `new JsonSerializerOptions` (`0` restantes em `src/`, `34` usos somente-leitura). **Pool A\* em `NavMeshGraph.FindShortestAreaPath`:** `NO_CHANGE_JUSTIFIED` (risco de estado residual/aliased array em chamadas reentrantes sem ganho mensurável comprovado no perfil MR12 atual, onde `BotLocomotionDriver_NavAndObjectives` P99 já caiu para `1.7041 ms`). |

### Itens Explicitamente Mantidos em `NO_CHANGE_JUSTIFIED`
- `OpeningRouteCanaryController.cs`, `EconomyManager.cs`, `ProDuelAndPreAimController.cs`, `PositioningV3CtSingleAuthorityCoordinator.cs`, `PositioningV3TrSingleAuthorityCoordinator.cs`: fora do escopo de refatoração segura da Onda 5 para evitar fatiamento cosmético ou regressão em Economia/Mira/V3.
- Pool de arrays no A\* de `NavMeshGraph.FindShortestAreaPath`: risco > benefício comprovado.
- Paths legados pré-existentes em `SpotRecordingController.cs` e `SpotTestRunner.cs`: ferramentas offline/diagnóstico fora do escopo de `NavMeshGraph.cs` (`MAP-03`).
- Constantes padrão pré-existentes em `DefuseTraceWriter.cs`: movidas verbatim de `BotLocomotionDriver.cs` sem alterar semântica.

---

## 4. Delta Arquitetural (Antes x Depois)

| Arquivo principal | LOC antes (Onda 4.4) | LOC depois (Onda 5) | Módulos extraídos |
|---|---:|---:|---|
| `src/CsBotManager/CsBotManagerPlugin.cs` | `11954` | `10565` | `Plugin/CsBotManagerPlugin.ChatCommands.cs` (`1049`), `Plugin/CsBotManagerPlugin.V3AuthorityBridge.cs` (`380`) |
| `src/CsBotManager/BotLocomotionDriver.cs` | `4819` | `4643` | `Diagnostics/DefuseTraceWriter.cs` (`130`), `Locomotion/BotLocomotionDriver.BombAndDefuse.cs` (`104`) |
| `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs` | `3871` | `3688` | `Utility/UtilityTaskContracts.cs` (`237`), `Utility/UtilityLineupTaskCoordinator.AuditExport.cs` (`192`) |
| `src/CsBotManager/Models.cs` | `1161` *(removido)* | `0` | 5 arquivos em `src/CsBotManager/Domain/Models/` (`54/54` tipos) |
| `src/CsBotManager/MovementAuthorityIsolation.cs` | `2045` | `2016` | `Native/INativeBotMemoryBridge.cs` (`121`), `Native/NativeLocomotionSlotStateStore.cs` (`47`) |
| `src/CsBotManager/MovementArbitrator.cs` | `2211` | `2050` | `Locomotion/MovementArbitratorContracts.cs` (`165`) |

---

## 5. Testes Unitários, Revisão Independente e Suítes Controladas CS2

### 5.1 Compilação e xUnit
- **Build Release final (com deploy):** `0` erros, `0` avisos.
- **Suíte xUnit de regressão ( pré-fix `NavGraphFileLocator` ):** **`244/244 PASS`** (`0` falhas, `0` ignorados).
- **Suíte xUnit direcionada pós-hardening e pós-fix `NavGraphFileLocator`:** **`28/28 PASS`** (`0` falhas, `0` ignorados; `Wave5ArchitectureAndMultiMapTests`, `Wave4_4PortalClosureTests`, `PositioningV4CtEdge*`, `MapProfile*`).
- **Revisão independente (`Wave 5 Architecture Reviewer`, `research`, `pro`):** **`APPROVED`** (`0 BLOCKER`, `3 MEDIUM` corrigidos antes do deploy, `5 LOW` registrados sem bloqueio). Subagente encerrado (`0` ativos).

### 5.2 Suítes Controladas no Servidor CS2

| Suíte | Rodada 1 (sem env V4) | Rodada 2 (antes fix `NavGraphFileLocator`) | **Rodada Final (DLL `1dac4814...`)** | Fórmula (N/D) | Relatório bruto |
|---|---|---|---|---|---|
| `FUNCTIONAL_GAPS` | `23/24` (`X5`) | `23/24` (`X5: STANDSPOT_UNREACHABLE`) | **`24/24 PASS`** (`56.7s`) | `24/24 = 100.00%` | `reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/functional_gaps_report.json` |
| `WAVE4_4_PORTAL_SUITE` | `0/3` (`TrV4CoordinatorInactive`) | `0/3` (`NavOrProfileMissing`) | **`3/3 PASS`** (`50.7s`) | `3/3 = 100.00%` | `reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/wave4_4_portal_suite_report.json` |
| `WAVE4_3_NAVIGATION_SUITE` | `1/6` (`TrV4CoordinatorInactive`) | `1/6` (`NavOrProfileMissing`) | **`6/6 PASS`** (`49.2s`) | `6/6 = 100.00%` | `reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/wave4_3_navigation_suite_report.json` |

---

## 6. Comparação MR12 Completa: Onda 4.4 x Onda 5

- **Comando reproduzível:** `python tools/run_mr12_match.py --out-dir reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/match_mr12 --max-wait-sec 2700`
- **Auditoria:** `python tools/audit_wave4_4_match.py --match-dir reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/match_mr12 --baseline-manifest reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/baseline_manifest.json --out reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/wave5_match_audit.json`
- **Sessão:** `match_20261228_003410` (`debug_match_20261227_213416.md`), `33` artefatos coletados, encerramento natural (`MATCH_COMPLETED_FLAG`, `second_match_started = False`, `running_dedicated_after_stop = 0`).

| Métrica | Onda 4.4 (`match_20261227_201658`) | Onda 5 (`match_20261228_003410`) | Delta / Avaliação |
|---|---|---|---|
| Placar / rounds oficiais | `CT 6 x 13 TR` (`19` rounds, `1446.82s`) | `CT 13 x 7 TR` (`20` rounds, `1629.54s`) | Término natural |
| Exceções | `0` | `0` | Paridade |
| Tickrate efetivo / ticks medidos | `63.82 Hz` (`91076` ticks) | `63.83 Hz` (`102753` ticks) | `+0.01 Hz` |
| `OnTick_Total` P50 / P95 / P99 (ms) | `3.6253 / 7.4998 / 8.4893` | `3.4479 / 7.5626 / 8.7223` | dP99 `+2.74%` |
| `MovementArbitrator_ResolveAndApply` P50 / P95 / P99 (ms) | `0.9404 / 1.6768 / 2.1249` | `0.8132 / 1.5652 / 1.8843` | **dP99 `-11.32%`** |
| `BotLocomotionDriver_Total` P50 / P95 / P99 (ms) | `2.2638 / 6.3314 / 7.3712` | `2.0948 / 6.1079 / 7.1759` | **dP99 `-2.65%`** |
| `BotLocomotionDriver_NavAndObjectives` P50 / P95 / P99 (ms) | `0.8317 / 1.4686 / 1.9544` | `0.7537 / 1.3819 / 1.7041` | **dP99 `-12.81%`** |
| `MicroMoveEngine_OnTick` P99 (ms) | `3.8985` | `3.9653` | dP99 `+1.71%` |
| `PositioningV4_TR` P99 (ms) | `0.4893` | `0.5128` | dP99 `+4.80%` |
| `PositioningV4_CT` P99 (ms) | `0.9648` | `0.9561` | **dP99 `-0.90%`** |
| `OpeningRouteAndShadow` P99 (ms) | `1.2823` | `1.2760` | **dP99 `-0.49%`** |
| `RadarTelemetryService` P99 (ms) | `1.2590` | `1.2374` | **dP99 `-1.72%`** |
| CPU processo / host % | `0.742` cores (`3.71%`) | `0.775` cores (`3.88%`) | `+0.17 pp` |
| GC0 / GC1 / GC2 | `4808 / 561 / 17` | `5260 / 605 / 17` | Proporcional aos ticks |
| Heap gerenciado avg / peak (MB) | `41.09 / 63.11` | `39.85 / 67.25` | Avg menor |
| `tick_wall_delta_ms` P50 / P95 / P99 (ms) | `15.6391 / 18.1813 / 20.2479` | `15.4396 / 24.7052 / 30.3529` | Jitter de host em rajada (`OnTickPluginMs` apenas `3.2–6.8 ms` nos spikes; tickrate `63.83 Hz` inalterado) |
| `MLMOVE` inferências / NaN / Hz | `22762 / 0 / 16 Hz` | `25682 / 0 / 16 Hz` | `100.00%` válidas |
| `MLMOVE` latência P50 / P95 / P99 / Max (ms) | `2.806 / 3.073 / 3.290 / 4.376` | `2.818 / 3.160 / 3.324 / 4.084` | `0` spikes > 10ms |
| CT V4 `committed / completed / cancelled` | `15 / 12 (9+3) / 3` | `15 / 13 (9+4) / 2` | `edge_failures=0`, `local_recovery=0` |
| CT V4 `concurrent / gap / dual / egress_fail / leases` | `0 / 0 / 0 / 0 / 0` | `0 / 0 / 0 / 0 / 0` | Limpo |
| CT V4 `profile_mismatches / stale / dup` | `0 / 0 / 0` | `0 / 0 / 0` | JSON `MAP-07` em produção |
| TR V4 `committed / completed / cancelled` | `19 / 5 / 14` | `20 / 6 / 14` | `handoffs=8`, `concurrent=0`, `leases=0` |
| TR V4 `exhausted` (`V4_RECOVERY_BUDGET_EXHAUSTED`) | `4` | `4` | Residual conhecido (`MOV-01`) |
| Utilitárias `req / start / conf / det` | `143 / 49 / 48 / 45` | `170 / 61 / 57 / 55` | `stuck=0`, `phys_inc=0` |
| `max_origin_drift_units` | `0.06u` | `0.04u` | Estável |
| `FlashSafety` `eval / blocked / fn` | `6 / 6 / 0` | `1 / 1 / 0` | `0` falsos negativos |
| `WeaponAuthority` `ro / auth / sup` | `75985 / 3871 / 0` | `80407 / 3827 / 0` | `0` supressões |
| JSONL `rotated / no_bom / valid / legacy` | `9 / True / True / 5/5` | `9 / True / True / 5/5` | Limpo |

### Portais TR V4 na Partida MR12 da Onda 5 (`MOV-01`)
- `611->693`: `7/7` (`rec_ok=0`, `exh=0`, `maxDz=62.1u`)
- `960->962`: `20/22` (`rec_ok=4`, `exh=1`, `maxDz=59.8u`)
- `743->783`: `15/15` (`rec_ok=1`, `exh=0`, `maxDz=0.0u`)
- `389->504`: `14/14` (`rec_ok=1`, `exh=0`, `maxDz=0.0u`)
- `541->540`: `15/15` (`rec_ok=0`, `exh=0`, `maxDz=99.1u`)
- `1216->1133`: `13/18` (`rec_ok=0`, `exh=0`, `maxDz=98.4u`)
- `757->981`: `22/23` (`rec_ok=0`, `exh=1`, `maxDz=1.1u`)

### Eventos `V4_RECOVERY_BUDGET_EXHAUSTED` Observados na Onda 5 (mantidos abertos — fora do escopo da Onda 5)
1. `R07 s9 tick=35251` — `OPENING_TRANSIT`, portal `783->789` (área `743`), pos `(1146.0, 244.9, -239.8)`
2. `R08 s2 tick=43109` — `OPENING_TRANSIT`, portal `757->981` (área `757`), pos `(1227.4, -340.6, -164.8)`
3. `R12 s8 tick=61937` — `OPENING_TRANSIT`, portal `960->962` (área `960`), pos `(750.1, -1146.8, -258.2)`
4. `R16 s7 tick=84973` — `FINAL_APPROACH_V3`, portal `1468->1496` (área `1468`), pos `(-18.5, -1740.4, -167.9)`

---

## 7. Inventário Objetivo para TXT Consolidado da Investigação Conjunta de Residuais (`MOV-01` & `TAC-03`)

Lista enxuta e exata dos arquivos, métodos, contratos e logs para empacotar em um TXT único na próxima investigação conjunta:

### A. Residual `MOV-01` (`960->962`, `783->789`, `757->981`, `1468->1496`, `389->504`, `510->573`)
- **Código-fonte:**
  - `src/CsBotManager/PositioningV4/PositioningV4CorridorSteeringController.cs` — `SelectTopologicalRecoveryNode`, `EvaluateBypassCandidate`, `IsForwardBlockedOnStep`, `IsTeammateDirectlyAhead`
  - `src/CsBotManager/PositioningV4/PositioningV4StuckAndRecoveryController.cs` — máquina de recovery (`MaxRecoveriesPerPhase=1`, `MaxRecoveriesGlobal=2`, `MaxBodyBlockYieldTicks=38`, `StuckContinuousTicksThreshold=64`, cap `48` ticks)
  - `src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs` — ciclo de vida `OPENING_TRANSIT` -> `FINAL_APPROACH_V3` e cancelamento `V4_RECOVERY_BUDGET_EXHAUSTED`
  - `src/CsBotManager/MovementAuthorityIsolation.cs` — `NativeCcsBotLocomotionBridge` (ponte `MemoryBridge` / `SlotStore`)
  - `src/CsBotManager/NavMeshGraph.cs` — `TryGetWalkableSteerTargetAlongPath`, `TryGetWidestWalkableEscapePoint`, `FindShortestAreaPath`
- **Contratos / Dados:**
  - `src/CsBotManager/MapProfiles/de_mirage_nav_graph.json`
  - `src/CsBotManager/MapProfiles/de_mirage_ct_v4_traversal_profiles.json`
- **Logs / Telemetrias (Onda 4.4 & Onda 5):**
  - `reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/match_mr12/positioning_v4_full_route_events_match_20261228_003410.jsonl`
  - `reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/match_mr12/positioning_v4_tick_trace_match_20261228_003410.jsonl`
  - `reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/match_mr12/positioning_v4_full_route_summary.json`
  - `reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/wave5_match_audit.json`
  - `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/wave4_4_match_audit.json`

### B. Residual `TAC-03` (`W4F4` C4Carrier + flashes orgânicas contextuais)
- **Código-fonte:**
  - `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.Wave4ContextualFlash.cs` — setup de `W4F4` (seleção de `trs[0]`, que pode carregar a C4)
  - `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs` — `TryResolveTacticalUtilityTarget`, `EvaluateContextualFlashPhysicalGuards`, `IsContextualFlashThrowerExposedOpenLos`, `HasAllyInRicochetDangerZone`
  - `src/CsBotManager/Utility/UtilityTaskContracts.cs` — `FlashContextualTacticalRecord`, `ContextualHeEvaluation`, `UtilityTaskTraceRecord`
  - `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.AuditExport.cs` — `ExportFlashSafetyContextualAuditJson`
  - `src/CsBotManager/PacingAndFallbackController.cs` — disparo de flashes/utilitárias contextuais de execute
- **Logs / Telemetrias:**
  - `reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/match_mr12/flash_safety_contextual_audit.json` *(se presente)*
  - `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/wave4_flash_suite_r3_report.json`
  - `reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/match_mr12/utility_throw_audit.json` *(ou snapshot dentro de `wave5_match_audit.json`)*

---

## 8. Tabela Completa de Hashes SHA-256 (Caminhos Relativos ao Repositório)

| Caminho | Bytes | LOC | SHA-256 (64 hex) |
|---|---:|---:|---|
| `src/CsBotManager/Serialization/CsBotJsonOptions.cs` | `840` | `31` | `27acd8f15c435b493110ba5fbb92acc5d5c97004a272f10dccf7754c726c3bed` |
| `src/CsBotManager/Domain/Contracts/IWorldPoint3D.cs` | `994` | `35` | `7bb97ef1de0e3f984b3b41649d23a6baa08ecf8400d49265d110a62136e3130e` |
| `src/CsBotManager/Domain/Models/TacticalEnumsAndOrders.cs` | `14252` | `493` | `ca43ec425a2bde1af16b1e8a7bd8420735610aa3c12c609f01f706b00410dd76` |
| `src/CsBotManager/Domain/Models/EconomyAndSaveModels.cs` | `1375` | `59` | `05d059221914a0935234324f15bec92ad7ce30f4e5bb1409480cbec0677f142f` |
| `src/CsBotManager/Domain/Models/MapProfileModels.cs` | `7394` | `308` | `4f8aec3b516c29d9aae43487bb583b99c45b38f7fe6b30439aa5af2860406cdc` |
| `src/CsBotManager/Domain/Models/AdaptationAndObjectiveModels.cs` | `10012` | `288` | `8fe1cafd6637b192b24ad08920e23d39b1bcb6c4cc0ed99203eef1339b14a516` |
| `src/CsBotManager/Domain/Models/VoiceCommandModels.cs` | `631` | `24` | `d3b4e01e998f9d6bed1618d14232863780d9150e1b751aa367153ca595dea2e4` |
| `src/CsBotManager/Utility/UtilityTaskContracts.cs` | `10694` | `237` | `0cf37119822c4aa187368bfe25ddc46edb871ed14a7794147155ed43964aa6ce` |
| `src/CsBotManager/PositioningV4/Contracts/PositioningSharedAuthorityContracts.cs` | `934` | `33` | `e7de93e75d150fef328be241a9de354d6e53144c0f9b8f445410046d4648d139` |
| `src/CsBotManager/Domain/Maps/ISectorClassifier.cs` | `11540` | `329` | `1b7850e2819aa14821f22fb38c983dfa0f4a1ab5b61a357f89f101e45a52ea89` |
| `src/CsBotManager/Domain/Maps/NavGraphFileLocator.cs` | `4774` | `124` | `b29cd621257db2a5f10e547516989e04eb236e7ef2e5cca79caf63180dd1fc30` |
| `src/CsBotManager/Domain/Maps/IMapUtilityTargetResolver.cs` | `5507` | `160` | `bc9ad594b3c1f13c2b1443b9adc6801386f183429b182ddb017766173f119a6c` |
| `src/CsBotManager/TacticalCatalogs/MapTacticalCatalogRegistry.cs` | `2248` | `67` | `c4c092186e8a0a9c4367a9fef56a8e9d943bbc1624faacbf04ca47a72fb471d2` |
| `src/CsBotManager/MapProfiles/de_mirage_ct_v4_traversal_profiles.json` | `11066` | `286` | `57bfbf21e31fa7a0bc6fb38e0c564b734b631ea4d6be4309aaccf644eb7057ca` |
| `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtEdgeProfileLoader.cs` | `20369` | `525` | `c44655647437457c2ec47871efb4036c40d4aefa97874061d7f81b0aa9e99f6a` |
| `src/CsBotManager/Native/INativeBotMemoryBridge.cs` | `4764` | `121` | `c367783f211ce9c3086ac4b324cad506d0fc0d51b59579c35f1490690873855a` |
| `src/CsBotManager/Native/NativeLocomotionSlotStateStore.cs` | `2680` | `47` | `b19b080adbc7d62099431a79420464fb809c75837d6594f7858400b3922df2e3` |
| `src/CsBotManager/Diagnostics/DefuseTraceWriter.cs` | `4159` | `130` | `0c6297999c6ea863e72e5112c479b5cbca5b0420b38ef01ab71567df7b1a0c36` |
| `src/CsBotManager/Locomotion/MovementArbitratorContracts.cs` | `5089` | `165` | `58fe0d6e85418d276f80438ac7418801855bd799fe1050ea38e5412c190ff627` |
| `src/CsBotManager/Locomotion/BotLocomotionDriver.BombAndDefuse.cs` | `4731` | `104` | `50f97cecccef2bc37fdff1b37fcea4d78fc52a80a1c49368f2a1bb6e0efae1c0` |
| `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.AuditExport.cs` | `10862` | `192` | `08831f167b177d36f3f8976d2748e847298c36ea0887702526fffdb0cf3eae31` |
| `src/CsBotManager/Plugin/CsBotManagerPlugin.ChatCommands.cs` | `44593` | `1049` | `87df51607c2db2e9e367606cfddb290a9474d980e22107bd2f9e39346df909f2` |
| `src/CsBotManager/Plugin/CsBotManagerPlugin.V3AuthorityBridge.cs` | `18127` | `380` | `76e8e1420f75b36261842859ab623908bf5a97dbed8fc37405760f64d8ef08ac` |
| `src/CsBotManager/CsBotManagerPlugin.cs` | `565998` | `10565` | `677df9dbbdadd6987d1f6412a05848f29d16a799ae3843cec722a97f0e54c16f` |
| `src/CsBotManager/BotLocomotionDriver.cs` | `229280` | `4643` | `fb916a3b78b876b058e49bcc0b2d7a749a34f03e6fcde00a84f135087c43af12` |
| `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs` | `177452` | `3688` | `18215856464be3c67bb7627fdcd43d9c92df52571c418ece99d9880e29213c0f` |
| `src/CsBotManager/MovementAuthorityIsolation.cs` | `85190` | `2016` | `8ccc56b37fe7412d7fca6acdf3345edaf64885a4d3d237e068521adee0e32c1a` |
| `src/CsBotManager/MovementArbitrator.cs` | `90993` | `2050` | `3f4d370d07ad0d59ee09f4c0c9eee984d267dfe8a78e9fce6f6108e476ddcbca` |
| `src/CsBotManager/NavMeshGraph.cs` | `60657` | `1494` | `9cc013ce64cf5b5fc488e00e4579ed30bf803d0ea09b96036b6b5851e0e5ab97` |
| `src/CsBotManager/MapProfileManager.cs` | `41082` | `1059` | `50ce0da4c24f6d70dce3c960dfdbba5a6fe4dc5ec688402bd31cc8a0d73312d4` |
| `src/CsBotManager/MapPlayableBounds.cs` | `12252` | `311` | `330e17f602b57e05f3c84a372c484c96ee92b9d46ab969afb912b341f454c003` |
| `src/CsBotManager/TacticalUtilityIglEngine.cs` | `51824` | `1217` | `bfd4fbc6bfd9b35ce11ad2006d6b15c43b6d2c85fb44348a0ce534e99d0c09ac` |
| `src/CsBotManager/Commands/UnifiedHumanCommandRouter.cs` | `30143` | `672` | `32d0f5ca999418fb9e0d2669e129a540bc237088f306ee59f236fc79fa28fbbb` |
| `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtEdgeTraversalProfile.cs` | `18897` | `388` | `2444a5ffe85ddc7003e725ba82f3a158dfd9ba6ae245baaadd21e180fc2ca389` |
| `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtFullTeamPlannerAndCoordinator.cs` | `75264` | `1488` | `8464169fe8fa14774919d2a1282ff3a1d4cbdf0f00697d7f380b775b169df797` |
| `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtRouteNavigator.cs` | `11626` | `270` | `12ea09b23c57e21b521acb2d7f35836cd632750e8dd6db126fc3fd11435f067a` |
| `tests/CsBotManager.Tests/Wave5ArchitectureAndMultiMapTests.cs` | `18919` | `387` | `313e1af58dbf67f4cb136df9757ddd4822cfd73003e4aa12d4e54df3949b3d40` |
| `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` | `5480960` | `N/A` | `1dac4814493ff85ea20f582d43f72ac5a73915bfe6d22eaa9c3cc0ee1571e2d9` |
| `reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/backup_rule06/CsBotManager.dll.wave4_4.bak` | `5438976` | `N/A` | `72ad5806addd5eeb70dcd89705569b7985bdb8c92441b015258d09840d41c10f` |
| `reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/baseline_manifest.json` | `9550` | `214` | `39e2061c6e6c56a7a65a60175ec4b52c234acebb8b600be020b64e4629d051d6` |
| `reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/functional_gaps_report.json` | `73010` | `2028` | `4d2957859748c557b6a01d8ce71e09a7de882878f9c15c688f77b06563b73d75` |
| `reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/wave4_4_portal_suite_report.json` | `7664` | `216` | `f7c024d08306f1cc5059c217ff96ddc87b361c051ca8f703b2ea73cfb66a4045` |
| `reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/wave4_3_navigation_suite_report.json` | `11705` | `336` | `020d0f1f7e216595200140ec0609a977d15ef57f4834113a9c00ba6a96cbaf20` |
| `reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/wave5_match_audit.json` | `22016` | `673` | `aa7c9895fed38f04ff5da124fa5eb4271468a8876e3ce3509cad27567c145137` |
| `reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/match_mr12/server_tick_latency_audit.json` | `30573` | `1330` | `bfe9c1614304539f7e0b7bba32a5a6aa7a1b08968a63b7c7d2b4bc6127a9670e` |
| `reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/match_mr12/csbot_component_latency_audit.json` | `5979` | `234` | `732e9ea8d492df87c57ff4375fe3fd80e47a7eeba50fb56b734720b2ff20c85c` |
| `reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/match_mr12/mlmove_latency_audit.json` | `1259` | `45` | `13cb7fc2a8bf2d417ae251c65de407686920b88b31cd41c7b4017dcea690ccd5` |
| `reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/match_mr12/positioning_v4_ct_full_team_summary.json` | `2749` | `78` | `8cf17f3bc0b4c341c0081db69655f92d6369295dd924f9dd804684020c668c53` |
| `reports/melhorias_pro/melhoria_pro_v3/wave5_architecture_multimap/match_mr12/positioning_v4_full_route_summary.json` | `1120` | `33` | `3f8ab605af37976dda8ccdc7def4ea1845921939c90c6680e469bdc9ae9925d8` |

---

## 9. Declaração de Integridade e Encerramento (Regras 01, 05 e 08)

- Este relatório reflete exclusivamente execução automatizada (`AGENT_REVIEWED`, `AUTOMATED_CHECK_PASS`).
- **`APPROVED_BY_USER = FALSE`**, **`HUMAN_HOMOLOGATED = NENHUM`**.
- **Nota de governança (Regra 08):** Nenhuma nova onda foi iniciada automaticamente após o fechamento da Onda 5. Aguarda autorização explícita do usuário humano para iniciar a investigação conjunta dos residuais (`MOV-01` e `TAC-03`).
