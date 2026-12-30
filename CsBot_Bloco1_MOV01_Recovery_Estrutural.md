# CsBot — Bloco 1: `MOV-01` (Correção Estrutural de Navegação e Recovery TR V4)

- **Data:** `2026-12-28`
- **Veredito Canônico:** **`MOV01_CONTROLLED_PASS`** *(sem partida MR12 completa — validação orgânica permanece `ORGANIC_VALIDATION_PENDING`)*
- **Rótulo de Revisão:** `AGENT_REVIEWED` (`APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`)
- **Escopo:** Correção estrutural das causas-raiz `M1–M4` (`M5 = NO_CHANGE_JUSTIFIED`) e do artefato de harness `QA-02`. **Bloco 2 (`TR-02`) e partida MR12 não executados.**
- **Referência Diagnóstica:** `CsBot_Diagnostico_Integrado_MOV01_TR02.md` (`57434` bytes, SHA-256 `0f582c5097d37da14663e4df5381a2c98308a2dfb34d0caa88b66de3a5ff9722`)

---

## 1. Baseline e Integridade

- **Manifesto de baseline:** `reports/melhorias_pro/melhoria_pro_v3/block1_mov01_structural/baseline_manifest.json` (`5329` bytes, SHA-256 `447a5b572d65a45932b1f90b5d4165913bf2129672de8e9531636155b038b5e8`).
- **Git HEAD inicial:** `b629cdc5f2eceb617a481a8fe2e6f1971cacab14` (`227` entradas prévias em `git status`).
- **DLL baseline (Pós-Onda 5):** `5541888` bytes, SHA-256 `6185197512eb117b802300e12c8342edd5f4a64a4e7dc4be056d4f2ff1472c36`.
- **Backup imutável Regra 06:** `reports/melhorias_pro/melhoria_pro_v3/block1_mov01_structural/backup_rule06/CsBotManager.dll.post_wave5.bak` (`5541888` bytes, SHA-256 `6185197512eb117b802300e12c8342edd5f4a64a4e7dc4be056d4f2ff1472c36`).
- **DLL Release final (Bloco 1):** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` (`5579776` bytes, SHA-256 `52b20018636c703639b7f6185683e0278e6c99a44f76f6580894d1c3be3a19e4`, `DEPLOY_PARITY = True`).
- **Artefatos protegidos:** `20/20` (`100.00%`) intactos antes e após o deploy (`BotController.dll`, `BotControllerApi.dll`, `BotControllerImpl.dll`, `BotAimImprover.dll`, `server.dll`, `mlmove_de_mirage.onnx`, `MapProfiles/*.json`, `ai_competitive.cfg` e relatórios canônicos anteriores).
- **Processos CS2 residuais:** `RUNNING_CS2 = 0` antes e após todas as execuções.
- **Procedimento de rollback determinístico:** restaurar `reports/melhorias_pro/melhoria_pro_v3/block1_mov01_structural/backup_rule06/CsBotManager.dll.post_wave5.bak` sobre a DLL local e de deploy no servidor CS2, confirmando SHA-256 `6185197512eb117b802300e12c8342edd5f4a64a4e7dc4be056d4f2ff1472c36`.

---

## 2. Causas-Raiz `M1–M5` e Achados Físicos Durante a Validação

| ID | Descrição Causal | Evidência / Natureza | Decisão |
|---|---|---|---|
| **`M1`** | `ClearActiveRecovery` apagava o histórico da direção falhada; após recuo, o steering reapontava para o mesmo bloqueio. | `723->722` (MR12 Pós-Onda 5, `5/6` esgotamentos) + `W44_PORTAL_743_783` na reexecução intermediária (`STATIC_CODE_AUDIT` + `CONTROLLED_SERVER_SCENARIO`) | **CORRIGIDO** (`PostRecoveryPortalMemory` com TTL `96` ticks + seleção lateral em aresta compartilhada + não cruzar `BlockedAnchor` + guarda `2B.12-R4` + passada 2 no mesmo lado do escape). |
| **`M2`** | `StuckController.Evaluate` contabilizava recuo intencional de recovery como falta de progresso, queimando a janela de `64` ticks. Adicionalmente, durante a validação controlada em CS2, descobriu-se que `causalBodyBlock` disparava `HoldStop: true` + `ActiveRecoveryStalledTicks = 0` por `38` ticks **dentro do próprio recovery ativo**, impedindo `P1/P2` de rodar em `B1_M1_M2_PORTAL_723_722`. | `5/5` eventos `723->722` esgotando `64` ticks pós-recovery + trace `positioning_v4_tick_trace_match_20261228_105410.jsonl` (`CONTROLLED_SERVER_SCENARIO`) | **CORRIGIDO** (`RecoveryProgressMinGainUnits = 0.75` unificado, distância finita em sub-probe `P1/P2`, saída limpa em `inNarrowChoke` sem resetar contadores, `!inp.InActiveRecovery` em `causalBodyBlock`). |
| **`M3`** | Overshoot físico fora da rota certificada sobre fatias estreitas de choke (`1139->1219->1224->1232` caindo em `1227`) gerava falha rígida ou risco de inversão de `180°`. | `1139->1219` (R13 Pós-Onda 5, `STATIC_CODE_AUDIT` + `CONTROLLED_SERVER_SCENARIO`) | **CORRIGIDO** (`OFF_ROUTE_OVERSHOOT_REJOIN` em 2 passes exigindo portal real no Pass 0, `OFF_ROUTE_RETURN_TO_SRC` com `OffRouteOvershootRejoin = false`, `FORWARD_NEAREST_AREA_SNAP_CROSSED_NARROW` com `effSrcArea`/`lateralCoord`/traversabilidade, e `OFF_ROUTE_UNRECOVERABLE` fail-closed). |
| **`M4`** | Ausência de verificação de volume físico 3D (`TraceHullShape`) na seleção de recovery em piso plano. **Achado empírico real no servidor CS2:** os probes em `723->722` e `960->962` retornaram `F10=1.000, F19=1.000, F24=1.000, blk=False` (ausência de brush baixo estático), e `389->504` retornou `F10=0.000, F19=1.000, F24=1.000, blk=False` (sem falso positivo no degrau). Na validação de `W44_PORTAL_743_783`, usar `tryTraceNavHull` como hard-reject em `IsSegmentClear` matava corredores estreitos `< 29u` com aliado. | `B1_M4_LOW_OBSTACLE_HULL_PROBE` + `W44_PORTAL_743_783` (`CONTROLLED_SERVER_SCENARIO`) | **CORRIGIDO** (`TryTraceNavigationHullBetween` mede piso físico real e topo `> 18u`; movido de `IsSegmentClear` para preferência forte em `IsHullSegmentClear`; fallback de linha em `az + 19.0f` para `|dzSeg| <= 6.5f`). O ganho em `723->722` veio principalmente de `M1+M2`. |
| **`M5`** | Risco latente em `useInternalNavSteerFallback` (`OPENING_TRANSIT`) / `ExplicitSpecialTransition`. | `NavMeshGraph.FindShortestAreaPath` já usa `allowExplicitSpecialTransition = false`; `0/4294` ticks com `rawDist2D > 120.0f` (`max = 98.1u`); regressão `2B.12-R6` preservada (`STATIC_CODE_AUDIT`) | **`NO_CHANGE_JUSTIFIED`** (nenhuma edição aplicada). |
| **`QA-02`** | `PW5_NAV_960_962_SANDWICH` posicionava bloqueador com sobreposição de AABBs 32x32 (`29.5u < 32.0u`, depois `|dx|=27.9u, |dy|=26.8u`). | `CONTROLLED_SERVER_SCENARIO` | **CORRIGIDO** (reposicionado para centroide caminhável de `area 960` em `(765.0, -1110.0, -255.5)`: `|dx|=14.9u`, `|dy|=36.8u >= 32.0u`, `dist2D=39.70u < 48.0u`). |

### Detalhe Forense das 2 Correções Descobertas na Validação em Servidor Real
1. **`W44_PORTAL_743_783` (intermediária `2/3` -> final `3/3 PASS`):**
   - *Causa 1A (`M1`):* após escapar para oeste (`1135.8 -> 1122.2`), `tMin=(1121.5, 250)` tinha `distBlocked=15.9u < 28.0u` e foi descartado; `M1` escolheu `tMax=(1167.0, 250)` a leste, cruzando de volta sobre `BlockedAnchor` (`segDist=2.1u`). Resolvido rejeitando segmentos que cruzam `BlockedAnchor` (`crossBlockThreshold = Math.Min(10.0, Math.Max(0.0, distBotBlk * 0.65))`) e adicionando passada 2 (`distBlocked >= 14.0`, mesmo lado do escape).
   - *Causa 1B (`M4`):* `tryTraceNavHull` como rejeição dura em `IsSegmentClear` eliminava o bypass noroeste `(1095.1, 249.4)` em corredor `< 29u` entre parede e aliado. Resolvido restringindo `tryTraceNavHull` à preferência em `IsHullSegmentClear`.
2. **`B1_M1_M2_PORTAL_723_722` (intermediária `4/5` -> final `5/5 PASS`):**
   - No trace `positioning_v4_tick_trace_match_20261228_105410.jsonl`, `slot=1` iniciou recovery em `t=1618` e ficou congelado por exatamente `38` ticks (`t=1627..1664`) por `ShouldYieldForBodyBlock = true` (`HoldStop: true` + `ActiveRecoveryStalledTicks = 0`) causado por aliado parado a `< 48u`, expirando o recovery de `48` ticks com apenas `1.5u` deslocados. Resolvido com o guard `!inp.InActiveRecovery` em `causalBodyBlock`.

---

## 3. Alterações Implementadas

| Arquivo | Resumo Cirúrgico das Mudanças | Hardcode `de_mirage` Novo? |
|---|---|---|
| `src/CsBotManager/NavMeshGraph.cs` | Adicionado `TryGetPortalSegment` zero-alloc (`stackalloc float[16]`, `dSq2D`, `double.IsFinite`, validação `float.IsFinite` nos 6 extremos). | Não |
| `src/CsBotManager/PositioningV4/PositioningV4CertifiedPortalTraversalController.cs` | `PostRecoveryPortalMemory`, seleção lateral `M1` em 3 passes (`2B.12-R4`, rejeição de cruzamento `min(10.0, 0.65 * distBotBlk)`, passada 2 no mesmo lado do escape), `FORWARD_NEAREST_AREA_SNAP_CROSSED_NARROW` com validações completas (`effSrcArea`, `lateralCoord`, traversabilidade), `OFF_ROUTE_OVERSHOOT_REJOIN` em 2 passes, `OFF_ROUTE_RETURN_TO_SRC` (`OffRouteOvershootRejoin = false`), `OFF_ROUTE_UNRECOVERABLE` fail-closed. | Não |
| `src/CsBotManager/PositioningV4/PositioningV4CorridorSteeringController.cs` | `PortalDigest`/`OffRouteOvershootRejoin` no resultado, forwarding `postRecoveryMemory`/`currentTick`, `IsSegmentClear` (`dzSeg > 6.5f`, probe plano `az + 19.0f`), `IsHullSegmentClear` usando `tryTraceNavHull` como preferência forte 3D sem hard-reject, e preferência `IsDiverseFromFailed` em `P0`/Passos 1–2. | Não |
| `src/CsBotManager/PositioningV4/PositioningV4StuckAndRecoveryController.cs` | Campos opcionais `InActiveRecovery`/`RecoveryPhysicalProgressMade`; retorno `ACTIVE_RECOVERY_MAKING_PHYSICAL_PROGRESS` sem queimar `_noProgressTicks`/`_oscTicksBySlot`; guard `!inp.InActiveRecovery` em `causalBodyBlock`. Constantes `1/2/38/64` intactas. | Não |
| `src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs` | Estado `PostRecoveryMemory` + `ActiveRecovery*`, `TryTraceNavigationHull`, `RecoveryProgressMinGainUnits = 0.75` unificado, inicialização finita em sub-probe `P1/P2`, saída limpa em `inNarrowChoke` (`ClearActiveRecovery` sem reset de contadores), `FinalizeCompletedRecovery` (`>= 12.0u` memória, `>= 18.0u` reset transitório), limpeza em progresso/fase/preempção/retomada/cancelamento. | Não |
| `src/CsBotManager/Plugin/CsBotManagerPlugin.V3AuthorityBridge.cs` | `TryTraceSolidWallBetween` preservado; adicionados `TryTraceNavigationHullBetween` (piso físico real + hull `physZ+18.5..66.5` + `lowRes` com checagem de topo `> 18.0u`) e `ProbeNavigationHullFractions` (exclusivo do cenário diagnóstico). | Não |
| `src/CsBotManager/PositioningV4/CsBotManagerPlugin.PositioningV4.cs` | Wiring de `TryTraceNavigationHull` no coordinator e `ExportControlledLatencyAuditJson`. | Não |
| `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.cs` | Registro de `_block1Mov01Mode` / `BLOCK1_MOV01_SUITE`. | Não |
| `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.PostWave5TrV4.cs` | `QA-02`: blocker de `PW5_NAV_960_962_SANDWICH` reposicionado para `(765.0f, -1110.0f, -255.5f)`. | Apenas cenário de mapa |
| `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.Block1Mov01.cs` | 5 cenários controlados `B1_*` (`B1_M1_M2_PORTAL_723_722`, `B1_M1_PORTAL_722_724`, `B1_M3_OVERSHOOT_1139_1219`, `B1_M4_LOW_OBSTACLE_HULL_PROBE`, `B1_C6_ALLY_BLOCK_AND_C10_FAILCLOSED`). | Apenas cenário de mapa |
| `tests/CsBotManager.Tests/Block1Mov01StructuralTests.cs` | Matriz `C1..C10` + regressão dos 6 portais + testes end-to-end `EvaluateBotTick`, `C1_743` (`mem` + `memPerp`), `C2_ActiveRecoveryNeverFreezesOnBodyBlockYield`, `C5` A/B simétrico + `narrowOk`. | Apenas testes |

---

## 4. Contratos e Invariantes Preservados

- **Budgets congelados (`PositioningV4StuckAndRecoveryController.cs`):** `MaxRecoveriesPerPhase = 1`, `MaxRecoveriesGlobal = 2`, `MaxBodyBlockYieldTicks = 38`, `StuckContinuousTicksThreshold = 64`.
- **Teto de duração de recovery (`PositioningV4TeamPlannerAndCoordinator.cs`):** `48` ticks (`TANGENTIAL_OBSTACLE_BYPASS`) / `40` ticks (demais estratégias).
- **`TryTraceSolidWallBetween`:** preservado literalmente (`(Contents)0x3001UL`, `minClearFraction = 0.985f`).
- **Arquivos de outros domínios estritamente intactos no Bloco 1:** `PositioningV4TacticalContinuity.cs` (`TR-02`), `MovementAuthorityIsolation.cs` (`M5`), `MovementArbitrator.cs`, `MicroMoveEngine.cs`, `FlashSafetyPolicy.cs`, `MapProfiles/*.json`, `*.onnx`.
- **Autoridades únicas:** `AUTH-02` (`MovementArbitrator`), `AUTH-03` (`BotWeaponAuthorityGate`), `AUTH-04` (`UnsafeCcsBotMemoryBridge`), `AUTH-05` (`SlotOwnershipLeaseView`) preservadas sem controladores paralelos.

---

## 5. Revisão Técnica Independente (Regra `07` / `09` — Read-Only)

| Rodada | Subagente / Papel | Veredito | Principais Findings e Desfecho |
|---|---|---|---|
| **R1** | `Block 1 MOV-01 Independent Code Reviewer` (`research`, `pro`) | `BLOCKED` | `0` P0, `4` P1 (banda morta `[0.5, 0.75)` + `double.MaxValue`, choke resetando contadores, validações de `FORWARD_NEAREST_AREA_SNAP_CROSSED_NARROW`, `lowRes` vs `sv_stepsize=18u`/offset NavMesh), `5` P2 (`2B.12-R4` em M1, flag `OFF_ROUTE_RETURN_TO_SRC`, micro-oscilação, AABB `QA-02`, lacunas de teste), `3` P3 (`stackalloc[8]`/2D, `allProbesValid`, `ComputePortalDigest` pré-existente diferido). **11/11 in-scope corrigidos.** |
| **R2** | Mesmo revisor (`research`, `pro`) | **`APPROVED`** | `0` P0, `0` P1, `0` P2; `11/11` corrigidos confirmados. `3` notas `P3 LOW` registradas (`topRes` em quina `18.0..18.5u`, comentário `AbortAndReturn` em `C1`, explicitar `saw_recovery`/vetor `rejoin` no relatório). Encerrado (`kill_all`). |
| **R3** | `Block 1 MOV-01 Round 3 Reviewer` (`research`, `pro`) | **`APPROVED`** | Revisão do diff de `W44_PORTAL_743_783`: `0` P0, `0` P1, `1` P2 (degeneração em semiplano na banda `12..17.9u`), `3` P3 (contrato futuro `tryTraceWall: null`, coord sintética em `B1_M3`, acumulador `hullCalls` em `C5`). Encerrado (`kill_all`). |
| **R4** | `Block 1 MOV-01 Round 4 Reviewer` (`research`, `pro`) | `BLOCKED` -> **`APPROVED`** | Guard `!inp.InActiveRecovery` aprovado de primeira; detectado `P1` matemático no `P2` da R3 (`distBotBlk - 1.0` ainda descartava o cone lateral em `d=13.6u`, gerando falso positivo no fallback `mid + 28*n`) + `P3` em `C2_ActiveRecoveryNeverFreezesOnBodyBlockYield`. Corrigido para `Math.Min(10.0, Math.Max(0.0, distBotBlk * 0.65))` e testes endurecidos; follow-up retornou **`APPROVED`** (`0` P0, `0` P1, `0` P2; `1` nota `P3` informativa sobre teto `10.0u < 14.0u` mitigado por `minDistBlocked` e `enforceDirCheck`). Encerrado (`kill_all`). |

- **Subagentes ativos ao encerrar:** `0`.
- **Nota de transparência (`P3` preservadas):** (a) `topRes` no eixo central em raspagem lateral de quina (`18.0..18.5u`); (b) `B1_M3_OVERSHOOT_1139_1219` valida o vetor de rejoin via `TryTraceNavigationHullBetween` sem caminhada física pós-rejoin e usa coordenada sintética `(-1800, 200, -164)` à frente do plano `1139->1219` para exercitar `OFF_ROUTE_UNRECOVERABLE`; (c) em `C1`, o sub-caso `enemyVisible: true` com `continuityContext == null` exercita `AbortAndReturn` (a limpeza em `LOCAL_COMBAT_PREEMPTION` reside em `PositioningV4TeamPlannerAndCoordinator.cs:834`); (d) teto `10.0u` no filtro `crossBlock` é conservador contra bloqueio de portais médios; (e) `ComputePortalDigest` pré-existente permanece fora de escopo.

---

## 6. Testes por Classe de Comportamento (`UNIT_TEST`)

- **Comando reproduzível:**
  ```powershell
  dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj -c Release -p:SkipCsBotDeploy=true --no-restore --nologo --filter "FullyQualifiedName~Block1Mov01StructuralTests|FullyQualifiedName~PostWave5TrV4ClosureTests|FullyQualifiedName~Wave4_4PortalClosureTests|FullyQualifiedName~Wave4_3NavigationClosureTests|FullyQualifiedName~Wave3PerformanceAndAuthorityTests|FullyQualifiedName~PositioningV4"
  ```
- **Resultado oficial:** **`245/245 PASS` (`100.00%`, `0` falhas, `0` ignorados, `1m06s`)** — natureza: `UNIT_TEST`.

| Classe | Cobertura em `Block1Mov01StructuralTests.cs` | Status |
|---|---|---|
| `C1` | `C1_RecoveryMemoryRedirectsAwayFromFailedObstacleAndP0AvoidsFailedDir` (incl. `2B.12-R4`, expiração, limpeza em `topoProgressed` e `AbortAndReturn`) + `C1_M1_DoesNotCrossBackThroughBlockedAnchorOnMediumPortal_743_783` (`mem` + `memPerp` sem fallback) | `PASS` |
| `C2` | `C2_ActiveRecoveryWithPhysicalProgressDoesNotBurnStuckWindow` + `C2_C3_EndToEnd_DeadbandOscillationAndSubProbeInit_ViaEvaluateBotTick` + `C2_ChokeEntryDuringActiveRecovery_DoesNotResetStuckOrWriteMemory` + `C2_ActiveRecoveryNeverFreezesOnBodyBlockYield` | `PASS` |
| `C3` | `C3_ActiveRecoveryWithoutPhysicalProgressCancelsFailClosedWithoutInfiniteLoop` + end-to-end deadband/oscilação | `PASS` |
| `C4` | `C4_OffRouteOvershootRejoinsWithoutArtificialIndexAdvanceOr180Oscillation` (incl. `OFF_ROUTE_RETURN_TO_SRC` com `OffRouteOvershootRejoin=false` e `FORWARD_NEAREST_AREA_SNAP_CROSSED_NARROW` positivo e negativo lateral) | `PASS` |
| `C5` | `C5_LowObstacleDetectedOnFlatGroundWithoutBlockingWalkableStep` (obstáculo `20u` em `z+19u`, meio-fio `15u` sem falso positivo, preferência simétrica A/B `743->783->789`, `narrowOk` sem hard-reject, degrau `389->504`) | `PASS` |
| `C6` | `C6_AllyBodyBlockYieldRespects38TickBudgetAndAvoidsBlocker` (`blocker = (765.0, -1110.0)`) | `PASS` |
| `C7` | `C7_NarrowChokeStillCancelsFailClosedWhenPhysicallyInsideChoke` | `PASS` |
| `C8` | `C8_PhaseChangeDuringRecoveryClearsActiveStateAndPostRecoveryMemory` | `PASS` |
| `C9` | `C9_HealthyPortalWithoutRecoveryPreservesExactDefaultSteering` | `PASS` |
| `C10` | `C10_ImpossibleRecoveryAndUnreachableOffRouteCancelFailClosedWithinFrozenBudgets` | `PASS` |
| `6 Portais` | `Regression_SixTargetPortals_SegmentAndTraversalInvariants` (`723->722`, `722->724`, `1139->1219`, `960->962`, `389->504`, `510->573`) | `PASS` |
| `Budgets` | `FrozenRecoveryBudgets_Block1_RemainLiteral` (`1/2/38/64`) | `PASS` |

---

## 7. Cenários Físicos Controlados no Servidor CS2 (`CONTROLLED_SERVER_SCENARIO`)

- **Suíte:** `BLOCK1_MOV01_SUITE` -> **`5/5 PASS` (`100.00%`, `46.5s`)** — artefato: `reports/melhorias_pro/melhoria_pro_v3/block1_mov01_structural/block1_mov01_suite_report.json` (`10699` bytes, SHA-256 `f41ec746966e9873388826decc71dd875eabdc9de291fcb5113ac3c0b8b784ec`).

| Cenário | Resultado | `saw_recovery` | Evidência Principal |
|---|---|---|---|
| `B1_M1_M2_PORTAL_723_722` | `PASS` | `True` | `crossed=True`, `moved=48.0u`, `navIdx=0->1`, `curArea=722`, `pos=(1237.4,129.1,-168.0)`, `maxDz=0.0`, `reversals=1`, `unrecDelta=0` |
| `B1_M1_PORTAL_722_724` | `PASS` | `True` | `crossed=True`, `moved=60.7u`, `navIdx=0->1`, `curArea=724`, `pos=(1177.7,155.5,-105.1)`, `maxDz=61.6` (1 salto normal CS2 `<= 68.0u`), `reversals=0`, `unrecDelta=0` |
| `B1_M3_OVERSHOOT_1139_1219` | `PASS` | N/A | `curArea=1227`, `OFF_ROUTE_OVERSHOOT_REJOIN`, `nextIdx=0`, `rejoin=True`, `hullBlk=False`, `failClosed=OFF_ROUTE_UNRECOVERABLE`, `tgt=(-1445.5,698.0,-51.0)` *(verifica vetor `rejoin`, sem caminhada pós-rejoin)* |
| `B1_M4_LOW_OBSTACLE_HULL_PROBE` | `PASS` | N/A | Ver tabela de frações abaixo (`b389 == False`, zero falso positivo em degrau caminhável) |
| `B1_C6_ALLY_BLOCK_AND_C10_FAILCLOSED` | `PASS` | `True` | `crossed=True`, `moved=13.2u`, `curArea=962`, `maxDz=0.0`, `reversals=0`, `leasesAfter=0`, `wpLeasesAfter=0`, `exhausted=False` |

### Tabela Empírica `B1_M4_LOW_OBSTACLE_HULL_PROBE` (`CONTROLLED_SERVER_SCENARIO`)

| Segmento | `F10` | `F19` | `F24` | `hull_blocked` | Interpretação |
|---|---|---|---|---|---|
| `723->722` (`(1190.3,119.9,-163.9) -> (1190.3,145.0,-163.9)`) | `1.000` | `1.000` | `1.000` | `False` | Livre de brush estático baixo; travamento prévio era `M1+M2` / `BodyBlockYield` |
| `960->962` (`(750.1,-1146.8,-258.2) -> (723.8,-1172.8,-256.5)`) | `1.000` | `1.000` | `1.000` | `False` | Livre de brush estático baixo |
| `389->504` (`(-690.5,546.1,-94.0) -> (-690.5,520.0,-82.1)`) | `0.000` | `1.000` | `1.000` | `False` | Degrau/rampa caminhável detectado em `F10`, corretamente **não** bloqueado (`blk=False`) |

---

## 8. Performance e Latência (`CONTROLLED_SERVER_SCENARIO`)

> [!NOTE]
> As métricas abaixo provêm exclusivamente da execução controlada `BLOCK1_MOV01_SUITE` (`1856` ticks, `30.41s`, `active_bots_avg = 2.41`). **Não** são diretamente comparáveis a partidas MR12 (`10` bots / `~1200s`), cuja avaliação de performance permanece `ORGANIC_VALIDATION_PENDING`.

- **Tickrate efetivo do servidor:** `61.04 Hz` (`tick_wall_delta_ms`: `mean = 16.3774 ms`, `p50 = 15.428 ms`, `p95 = 17.8458 ms`, `p99 = 30.8661 ms`, `max = 694.2477 ms` no carregamento inicial; `ticks_over_20ms = 27`, `ticks_over_31_25ms = 18`).
- **GC e memória:** `gen0 = 45`, `gen1 = 8`, `gen2 = 1`, `managed_heap_avg_mb = 30.41`, `managed_heap_peak_mb = 48.29`.
- **Componentes principais (`block1_mov01_component_latency_audit.json`, `build_dll_sha256 = 52b20018636c703639b7f6185683e0278e6c99a44f76f6580894d1c3be3a19e4`):**

| Componente | Chamadas | `MeanMs` | `P50Ms` | `P95Ms` | `P99Ms` | `MaxMs` |
|---|---|---|---|---|---|---|
| `OnTick_Total` | `1462` | `2.7165` | `1.1129` | `5.4433` | `9.9274` | `270.9129` |
| `BotLocomotionDriver_Total` | `1856` | `1.8557` | `0.7556` | `4.5919` | `6.4007` | `151.9788` |
| `BotLocomotionDriver_NavAndObjectives` | `1856` | `0.3283` | `0.1858` | `0.4828` | `1.3505` | `63.7155` |
| `MovementArbitrator_ResolveAndApply` | `1856` | `0.3553` | `0.2272` | `0.5163` | `1.5097` | `85.5847` |
| `MicroMoveEngine_OnTick` | `1856` | `0.9589` | `0.0387` | `3.5808` | `4.5233` | `75.6985` |
| `PositioningV4_TR` | `32` | `5.2708` | `0.4070` | `1.8627` | `152.8934` | `152.8934` |
| `PositioningV4_CT` | `32` | `0.4778` | `0.0003` | `0.0014` | `15.2781` | `15.2781` |
| `RadarTelemetryService` | `1462` | `0.3820` | `0.2710` | `0.7571` | `1.1824` | `37.2351` |

- **MLMOVE (`block1_mov01_mlmove_latency_audit.json`):** `loaded = True`, `enabled = True`, `warmup = 3.024 ms`, `total_onnx_inferences = 0`, `input_nan_or_inf_count = 0`, `output_nan_or_inf_count = 0` *(cenários curtos `B1_*` encerraram antes do disparo de inferência 16 Hz em combate/nav; validação de carga MLMOVE permanece vinculada à MR12 futura)*.

---

## 9. Suítes de Regressão Controladas (`CONTROLLED_SERVER_SCENARIO`)

- **Total agregado:** **`44/44 PASS` (`100.00%`)**, **`STDOUT_EXCEPTIONS = 0/5` (`0` ocorrências)**, **`RUNNING_CS2 = 0`** após cada execução.

| Suíte | Resultado `(N/D)` | `%` | Duração | Destaques |
|---|---|---|---|---|
| `BLOCK1_MOV01_SUITE` | `5/5` | `100.00%` | `46.5s` | Todos os 5 cenários `B1_*` aprovados |
| `POST_WAVE5_TR_V4_SUITE` | `6/6` | `100.00%` | `44.5s` | `QA-02` (`PW5_NAV_960_962_SANDWICH`) aprovado (`curArea=962`, `sawRec=True`, `unrecDelta=0`) |
| `WAVE4_4_PORTAL_SUITE` | `3/3` | `100.00%` | `46.5s` | `611->693`, `960->962` e **`W44_PORTAL_743_783` restaurado** (`moved=52.8u`, `sawRec=True`, `unrecDelta=0`) |
| `WAVE4_3_NAVIGATION_SUITE` | `6/6` | `100.00%` | `46.5s` | `389->504`, `611->693`, `541->540`, `1216->1133`, `757->981`, `W43_MATCH_END_FLAG` (`243` B, sem BOM) |
| `FUNCTIONAL_GAPS` | `24/24` | `100.00%` | `50.5s` | Sem regressão funcional nas 24 lacunas históricas |

---

## 10. Hashes SHA-256 Completos, Deploy Parity e Inventário de Artefatos

### Código-Fonte Modificado e Binário Final

| Caminho (relativo à raiz) | Bytes | SHA-256 (64 hex) |
|---|---|---|
| `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` | `5579776` | `52b20018636c703639b7f6185683e0278e6c99a44f76f6580894d1c3be3a19e4` |
| `src/CsBotManager/NavMeshGraph.cs` | `65949` | `7840e8ed818190cc22cdf781d0bcc8bef0a7e45e54a32d915f04f4b4f84cc4d4` |
| `src/CsBotManager/PositioningV4/PositioningV4CertifiedPortalTraversalController.cs` | `31842` | `3758e55a1553f4e41bae5c68118bbd92ae9cf809d22c3e7d2f8fcc35d6231145` |
| `src/CsBotManager/PositioningV4/PositioningV4CorridorSteeringController.cs` | `40115` | `ad78e6138ccc8755fab2339de3319fd4c3f29c58654766fcc06b56454976826a` |
| `src/CsBotManager/PositioningV4/PositioningV4StuckAndRecoveryController.cs` | `19346` | `0da5b3d2f1481776aa45b0ddc91d40a0b9e45e5f808bb253b9cbd33c7562fbe4` |
| `src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs` | `92393` | `942fca66bb278d945457609ad2e1eea31d631edc92667197559e0134cb5932ce` |
| `src/CsBotManager/PositioningV4/CsBotManagerPlugin.PositioningV4.cs` | `42728` | `bc76c356200afdbc8e3191e8987746ed32b81203e484fba7b6b1d923c634cf06` |
| `src/CsBotManager/Plugin/CsBotManagerPlugin.V3AuthorityBridge.cs` | `24098` | `939f6523759a4fe39cba0a466ffbfeb41522dc1331174bd36e7efd084e9dfffe` |
| `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.cs` | `50529` | `170fd61ea8e90b3c08c91112c8e28662d949927a6e163eacb3f3e3e9d23c8d91` |
| `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.PostWave5TrV4.cs` | `19892` | `9561186464dcf4292b60f6efe066ed99c4165131c2d3654a86cfe2b2c971db4f` |
| `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.Block1Mov01.cs` | `19013` | `d827c470c7afc4f4bfde69b84c9cb85670e366259a66a0c8534d7dfa535c6ac2` |
| `tests/CsBotManager.Tests/Block1Mov01StructuralTests.cs` | `36508` | `e3c1662668080ea5a668cce1c73fb191687864ff0e388433d62861316ee33284` |

### Artefatos de Evidência Bruta (`reports/melhorias_pro/melhoria_pro_v3/block1_mov01_structural/`)

| Caminho (relativo à raiz) | Bytes | SHA-256 (64 hex) |
|---|---|---|
| `reports/melhorias_pro/melhoria_pro_v3/block1_mov01_structural/backup_rule06/CsBotManager.dll.post_wave5.bak` | `5541888` | `6185197512eb117b802300e12c8342edd5f4a64a4e7dc4be056d4f2ff1472c36` |
| `reports/melhorias_pro/melhoria_pro_v3/block1_mov01_structural/baseline_manifest.json` | `5329` | `447a5b572d65a45932b1f90b5d4165913bf2129672de8e9531636155b038b5e8` |
| `reports/melhorias_pro/melhoria_pro_v3/block1_mov01_structural/controlled_suites_summary.json` | `1581` | `e4befbb266779b326eff932d11e15974c4df8a07fabe06776ca01e51a1828b84` |
| `reports/melhorias_pro/melhoria_pro_v3/block1_mov01_structural/block1_mov01_suite_report.json` | `10699` | `f41ec746966e9873388826decc71dd875eabdc9de291fcb5113ac3c0b8b784ec` |
| `reports/melhorias_pro/melhoria_pro_v3/block1_mov01_structural/post_wave5_tr_v4_suite_report.json` | `12258` | `66f2b81b13f1921ec4f4bfd833c2fff787e958bcc5e8cff92bc3b80427e9c4ca` |
| `reports/melhorias_pro/melhoria_pro_v3/block1_mov01_structural/wave4_4_portal_suite_report.json` | `7660` | `4c6a3bce315337abc72eb483113b02ff317125c0d4414e3df6e234512fb8162b` |
| `reports/melhorias_pro/melhoria_pro_v3/block1_mov01_structural/wave4_3_navigation_suite_report.json` | `11707` | `4d8acc455eac8fb7cc53b24e4346232271b2033e44f62956c4e23491568a1251` |
| `reports/melhorias_pro/melhoria_pro_v3/block1_mov01_structural/functional_gaps_report.json` | `73078` | `ba49799e43509defd0ba032b15bfa724d53a84e5cc814d9d8a79c4813a09fa33` |
| `reports/melhorias_pro/melhoria_pro_v3/block1_mov01_structural/block1_mov01_component_latency_audit.json` | `5865` | `c734e4b7031e779d00033c7df3a711be6b75532c3958dbf48bc4e59a8a491772` |
| `reports/melhorias_pro/melhoria_pro_v3/block1_mov01_structural/block1_mov01_server_tick_latency_audit.json` | `6372` | `2b3d7887470cec2e806b4ca926df2fe8b016a330531c5824f3f552161cc331ef` |
| `reports/melhorias_pro/melhoria_pro_v3/block1_mov01_structural/block1_mov01_mlmove_latency_audit.json` | `1224` | `f1ad060f3b32db4ad157395bc90ccd68a0cb24b4db12f2cd0bb26ba640277aa6` |
| `reports/melhorias_pro/melhoria_pro_v3/block1_mov01_structural/block1_mov01_suite_stdout.log` | `158286` | `0f6f085bc182b9a9239d479725b8aba42ca29e118fe83de19cb68086723ec458` |
| `reports/melhorias_pro/melhoria_pro_v3/block1_mov01_structural/post_wave5_tr_v4_suite_stdout.log` | `152555` | `b9dc4f1ca4051c1457004dfd49ade1140d230b8a30ce67fb043ff1dfdb48a97b` |
| `reports/melhorias_pro/melhoria_pro_v3/block1_mov01_structural/wave4_4_portal_suite_stdout.log` | `158078` | `4beae4ff457ea42d06931c39110dfa0aa833f62349e14bf6f47c312f8b39f968` |
| `reports/melhorias_pro/melhoria_pro_v3/block1_mov01_structural/wave4_3_navigation_suite_stdout.log` | `159977` | `6300258bc8319504da56e65133b12cb97a2878056b3b1d1768013f6f941142c7` |
| `reports/melhorias_pro/melhoria_pro_v3/block1_mov01_structural/functional_gaps_stdout.log` | `175719` | `ef58fb524e7660edf1d887adba94d624355b533502e45d3a68e7eca1dcfca24c` |

- **Paridade local ↔ servidor CS2:** `DEPLOY_PARITY = True` (`5579776` bytes, SHA-256 `52b20018636c703639b7f6185683e0278e6c99a44f76f6580894d1c3be3a19e4`).

---

## 11. Pendências Residuais Preservadas

- **`MOV-01`:** **`ORGANIC_VALIDATION_PENDING`** — não encerrado globalmente até execução de partida MR12 completa e observação orgânica de zero recorrências em `723->722`, `722->724`, `1139->1219`, `743->783`, `960->962`, `389->504` e `510->573`, bem como carga real de MLMOVE (`16 Hz`).
- **Todos os demais resíduos preservados intactos (sem promoção e sem alteração):** `TR-01`, `TR-02` (Bloco 2 não iniciado), `TR-03`, `OBS-01` (`graphify-out` congelado em `b629cdc5`), `QA-01` (`W4F4`), `QA-03`, `CT-01`, `UTL-01`, `UTL-02`, `UTL-03`, `ARC-01`, e `M5 = NO_CHANGE_JUSTIFIED`.
- **Observações `P3 LOW` não bloqueantes:** documentadas na Seção 5.

---

## 12. Atualização do Tracker Mestre

- `CsBot_Master_Issues_Tracker.md` atualizado preservativamente (nenhum item dos 19 Pontos Mestres, Ondas 1–5 ou Pós-Onda 5 foi removido ou sobrescrito):
  - `MOV-01`: `IMPLEMENTED` / `CONTROLLED_VALIDATED` / `PARTIALLY_VALIDATED` / `ORGANIC_VALIDATION_PENDING`.
  - `QA-02`: `FIXED_AND_CONTROLLED_VALIDATED` (`PW5_NAV_960_962_SANDWICH PASS`).
  - Seção anexada: `Atualização — Bloco 1: MOV-01 (Correção Estrutural de Navegação e Recovery TR V4)`.
  - `HUMAN_HOMOLOGATED = NENHUM` (`APPROVED_BY_USER = FALSE`).

---

## 13. Veredito Canônico

- **Veredito:** **`MOV01_CONTROLLED_PASS`**
- **Natureza da chancela:** `AGENT_REVIEWED` (`AUTOMATED_CHECK_PASS`)
- **`APPROVED_BY_USER`:** `FALSE`
- **`HUMAN_HOMOLOGATED`:** `NENHUM`
- **Resumo quantitativo:** `245/245` xUnit (`100.00%`), `44/44` cenários controlados CS2 (`100.00%`), `0/5` logs com exceções, `20/20` artefatos protegidos intactos, `DEPLOY_PARITY = True`, `RUNNING_CS2 = 0`, `ACTIVE_SUBAGENTS = 0`.
- **Parada obrigatória (Regra `08`):** Nenhuma partida MR12 ou etapa do Bloco 2 (`TR-02`) será iniciada sem autorização explícita do usuário humano.
