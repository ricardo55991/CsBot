# CsBot — Onda 3: Performance, Autoridade e Integração entre Controladores

- **Rótulo de revisão:** `AGENT_REVIEWED` (nenhuma chancela humana `APPROVED_BY_USER` foi emitida ou solicitada nesta execução)
- **Natureza dos dados:** `REAL` (medições diretas em servidor dedicado CS2, código-fonte real, hashes verificados e testes xUnit)
- **Escopo estrito:** `PERF-02`, `AUTH-02`, `AUTH-03` e `AUTH-05`
- **Tracker mestre persistente:** `CsBot_Master_Issues_Tracker.md`
- **Diretório de evidências:** `reports/melhorias_pro/melhoria_pro_v3/wave3_performance_authority/`
- **Veredito canônico:** **`WAVE3_AUTOMATED_PASS`**

---

## 1. Baseline

- **Onda 1 preservada:** `WAVE1_AUTOMATED_PASS` (`CsBot_Onda1_Correcao_Autoridade_Integridade.md`, SHA-256 `b794bbc9e52425b2d5f456046877cae556ca1d51d2000fa300c9cf39ae1c9198`).
- **Onda 2 preservada:** `WAVE2_AUTOMATED_PASS` (`CsBot_Onda2_Performance_Equivalencia.md`, SHA-256 `9ed2785a7044f8b9bb68753c9dbd2fdabf52d55fb6e7ae5798dd3cd022ff72e5`).
- **Auditoria preservada:** `CsBot_Auditoria_Tatica_Arquitetural.md` (SHA-256 `ce2ed92058057722f188e4d9e26217567ebcb413d8ac87af7d3c7b19a12253d6`).
- **Backup reversível (Regra 06):** `reports/melhorias_pro/melhoria_pro_v3/wave3_performance_authority/backups/CsBotManager.dll.pre_wave3.bak` (`8fd1dce88e9b24e31583d5ee1021d1000f210dd056552d625a4e09b1e428339f`).
- **Manifesto de baseline:** `reports/melhorias_pro/melhoria_pro_v3/wave3_performance_authority/baseline_manifest.json` (`6/6` artefatos protegidos intactos, `mismatches = []`, `RUNNING_DEDICATED = 0`).

---

## 2. Diagnóstico por Achado

- **`PERF-02` (P1 — `OPTIMIZED_AND_VALIDATED`):** dois gargalos combinados explicavam `MovementArbitrator_ResolveAndApply` e os spikes periódicos de `8` ticks (`65–75 ms`, `5–7 GC0`): (a) realocação de listas, 5+ pipelines LINQ e chave string em `MovementArbitrator` a `64 Hz`; (b) em `MovementAuthorityIsolation.ApplyTacticalNavMeshMoveTo` (cache `_lastNavSteerBySlot` expira a cada `8` ticks), `NavMeshGraph.TryGetWalkableSteerTargetAlongPath` e `TryGetNextSteerTargetAlongPath` usavam `ProjectPointCached` em bots móveis e `ComputeShortestAreaPath` chamava `EvaluateDirectedEdgeTraversability(u, v)` sem cache (`2.544` áreas, `6.381` arestas dirigidas), alocando listas em `GetPortalWidth`/`ComputeClosestBoundaryPair2D` e `DirectedEdgeTraversabilityResult` em cada expansão.
- **`AUTH-02` (P1 — `FIXED_AND_VALIDATED`):** escritas diretas em `LookAtSpot` fora do `MovementArbitrator` em `BotLocomotionDriver.cs` (`ImmediateThreat`, `AlertTeammateTradeLegitimately`, `AlertNearbyTeammatesOfThreat`), falta de guardas em `BadPitchWatchdog` / `recentCombatDamage` / `OnContextualFlashWarning`, ausência de sanitização em `CsBotManagerPlugin.PositioningV4CtFullTeam.cs`, e omissão de `bot.LookAtSpotTimestamp = effectiveTime` em `MovementAuthorityIsolation.cs`.
- **`AUTH-03` (P1 — `FIXED_AND_VALIDATED`):** das `58.460` escritas TR suprimidas na Onda 2, a quase totalidade vinha de queries **read-only** ou chamadas **fantasmas** antes de verificar necessidade real de troca (`CheckGrenadeEquipWatchdog`, `MobilityController.UpdateTick`, `UtilityLineupTaskCoordinator`, `PacingAndFallbackController`, `CsBotManagerPlugin`, `UtilityCoordinationScenarioRunner.*`). Somado a `_suppressed` ilimitado em `PositioningV4WeaponAuthorityLease`, dupla escrita em `ForceEquipKnifeForCanary`, watchdog inline sem gate e `Server.NextFrame` sem revalidação.
- **`AUTH-05` (P2 — `FIXED_AND_VALIDATED`):** lacunas de ciclo de vida de ownership em `OnRoundStart` (sem limpar V4 TR/CT/Canary em `mp_restartgame`/swap), `OnMapStart`, `OnPlayerDeath` (não notificava V4 antes de reatribuir utilitárias), `OnBombPlanted` (não cancelava TR V4), `OnBombBeginPlant`/`OnBombBeginDefuse`, skip de morte/bomba em `UpdatePositioningV4*` quando tarefa de utilitária estava ativa, e ausência de `externalOwnerCheck` cruzado em `TryCommitFreezePlan`.

---

## 3. Causas-Raiz

- Recomposição geométrica e alocações por aresta dentro do loop interno do A* (`NavMeshGraph`), aliadas a LINQ e realocação de listas a `64 Hz` (`MovementArbitrator`).
- Escritas diretas em `LookAtSpot` ignorando o canal central do `MovementArbitrator` e omissão de `LookAtSpotTimestamp`.
- Reutilização do método com efeito colateral (`TryAuthorizeExternalWeaponWriter`) como consulta read-only e antes de checar se havia troca real, somada à retenção ilimitada de `_suppressed`.
- Ausência de helper único de encerramento de ownership nos hooks de ciclo de vida e de projeção de auditoria única sobre os coordenadores existentes.

---

## 4. Alterações

Quinze arquivos alterados + três arquivos novos (nenhuma alteração em binários protegidos, `BotAimImprover.dll`, `server.dll`, `ai_competitive.cfg`, `mlmove_de_mirage.onnx` ou `MapProfiles/`):

1. **`PERF-02`:**
   - `src/CsBotManager/NavMeshGraph.cs`: `CachedDirectedEdge` pré-computado `1x` no construtor (`_directedEdgeCache`, ~`6.381` arestas dirigidas, imutável), reutilizado em `ComputeShortestAreaPath`, `IsTraversableDirectedEdge`, `GetPortalWidth` e `EvaluateDirectedEdgeTraversability`; `ProjectPoint` (não cacheado) para origem móvel em `TryGetNextSteerTargetAlongPath` e `TryGetWalkableSteerTargetAlongPath`.
   - `src/CsBotManager/MovementArbitrator.cs`: limpeza in-place em `BeginTick`; `ResetRound` ampliado; `ResolveAllIntents` pula slots vazios; `_resolveScratchLock` + buffers reutilizáveis; `StableInsertionSort` com comparador exato; `EmptySuppressedIntents` (zero aliasing); `_suppressedByWinnerWriter` com tupla `(MovementIntentSource, MovementIntentSource)`; loops `for` zero-alloc em `ApplyWinningIntent`.
2. **`AUTH-03`:**
   - `src/CsBotManager/BotWeaponAuthorityGate.cs` *(novo)*: fachada leve delegada separando `CanExternalWriterModify` (read-only) de `TryAuthorizeWrite` (telemetria real), sem criar gerenciador paralelo.
   - `src/CsBotManager/PositioningV4/PositioningV4WeaponAuthority.cs`: `MaxSuppressedHistory = 512`, `_suppressedCount` separado e `CanExternalWriterModify` read-only.
   - `src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs` e `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtFullTeamPlannerAndCoordinator.cs`: `CanExternalWriterModifyWeapon` read-only (+ `externalOwnerCheck` opcional em TR `TryCommitFreezePlan`).
   - `src/CsBotManager/BotLocomotionDriver.cs`: `TryAuthorizeWeaponWrite`, `CanExternalWriterModifyWeapon`, gate movido para depois da detecção real em `CheckGrenadeEquipWatchdog`, proteção no watchdog inline e `ForceEquipKnifeForCanary` com escrita única.
   - `src/CsBotManager/MobilityController.cs`: query read-only no loop, `TryAuthorizeWeaponWrite` antes de `slot3`, `ApplyTacticalBrake(bot, bool isCombatEmergency = false)` (emergência real somente em `isEnemyVisible || recentDanger`) e guarda em `Server.NextFrame`.
   - `src/CsBotManager/EconomyManager.cs`: `ExternalWeaponWriteAllowedCheck` verificado antes e dentro de `Server.NextFrame` em `EquipBestWeapon`.
   - `src/CsBotManager/CombatAdapter.cs`: troca de emergência `slot2` registrada via `WeaponAuthorityGate.TryAuthorizeWrite(..., isCombatEmergency: true)`.
   - Queries read-only migradas em `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs`, `src/CsBotManager/PacingAndFallbackController.cs`, `src/CsBotManager/CsBotManagerPlugin.cs`, `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.FunctionalGaps.cs`, `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.MelhoriasPro2.cs` e `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.ResidualClosure.cs`.
3. **`AUTH-02`:**
   - `src/CsBotManager/MovementAuthorityIsolation.cs`: `bot.LookAtSpotTimestamp = effectiveTime;`.
   - `src/CsBotManager/BotLocomotionDriver.cs` + `src/CsBotManager/MovementArbitrator.cs`: `ImmediateThreatLookOnly` publicado com `Scope = MovementScope.LocalMicroMove`, `IsStopping = state.IsHoldingSpot` e `ExpiresAtTime = currentTime + 0.04f`; merge de `Look*` sobre `CounterStrafe` no mesmo tick sem perder brake/stop; removidas escritas diretas em `AlertTeammateTradeLegitimately` (fallback com `LookX/Y/Z = null`) e `AlertNearbyTeammatesOfThreat`; guardas de `HasActiveAntiFlashLook`/`UtilityThrow`/`UtilityTask` em `BadPitchWatchdog` e `recentCombatDamage`.
   - `src/CsBotManager/CsBotManagerPlugin.cs` (`OnContextualFlashWarning`): guardas `!mp.IsDefusing`, `!UtilityThrowCoordinator.IsSlotActive` e `TrySanitizeLookAtTarget`.
   - `src/CsBotManager/PositioningV4/CtFullTeam/CsBotManagerPlugin.PositioningV4CtFullTeam.cs`: `ClearAntiFlashLookOverride` e `TrySanitizeLookAtTarget` na preempção visual.
4. **`AUTH-05`:**
   - `src/CsBotManager/SlotOwnershipLeaseView.cs` *(novo)*: projeção e auditoria determinística de precedência e double ownership sobre os donos reais existentes.
   - `src/CsBotManager/PositioningV4/CsBotManagerPlugin.PositioningV4.cs`: `CanAcquireExclusiveSlotOwner`, `ReleaseAllTransientSlotOwners` (inclui `_openingCanaryGuard.FinalizeActiveSession`), `ReleaseSlotOwnerOnDeath` (filtra `victimSlot` no restore coletivo) e `ReleaseSlotOwnerOnBombInteraction`; morte/invalidez/bomba verificadas antes do skip de utilitária.
   - `src/CsBotManager/PositioningV4/CtFullTeam/CsBotManagerPlugin.PositioningV4CtFullTeam.cs`: `externalOwnerCheck` cruzado e verificação de morte/invalidez antes do skip de utilitária.
   - `src/CsBotManager/CsBotManagerPlugin.cs`: wiring completo, `ReleaseAllTransientSlotOwners` em `OnMapStart`, `OnRoundStart`, `OnRoundEnd` (removida duplicata) e `Unload`; cancelamento TR V4 em `OnBombPlanted`; `ReleaseSlotOwnerOnDeath` em `OnPlayerDeath`; `ReleaseSlotOwnerOnBombInteraction` em `OnBombBeginDefuse`/`OnBombBeginPlant`; evento `AUTH_SUMMARY` em `OnRoundEnd`.
5. **Testes:** `tests/CsBotManager.Tests/Wave3PerformanceAndAuthorityTests.cs` *(novo)*.

---

## 5. Revisão Neon

### 5.1 Revisão Pré-Implementação (`Revisor Pre-Impl Onda 3`, read-only)
- Validou todas as causas-raiz e descobriu agravantes extras (`TryGetNextSteerTargetAlongPath`, `GetPortalWidth`/`ComputeClosestBoundaryPair2D`, `UtilityLineupTaskCoordinator` antes de `hasInv`, watchdog inline, skip de morte/bomba em `UpdatePositioningV4*`, e preservação do contrato de `Suppressed*` em `Wave1AuthorityAndIntegrityTests`).

### 5.2 Revisão Pós-Implementação (`Revisor Pre-Impl Onda 3`, read-only)
- 1ª rodada (`CHANGES_REQUIRED`): aprovou `PERF-02` integralmente e apontou 3 ajustes cirúrgicos (`ImmediateThreatLookOnly` + `CounterStrafe`, `isCombatEmergency` em `ApplyTacticalBrake` + 3 writers via `WeaponAuthorityGate`, `FinalizeActiveSession` em `ReleaseAllTransientSlotOwners` + duplo restore em `ReleaseSlotOwnerOnDeath`).
- 2ª rodada (pós-correções): **`APPROVED`** confirmado em todos os 3 pontos e nos 2 testes unitários adicionados. Subagente encerrado via `manage_subagents(kill_all)`.

---

## 6. Testes

- **Build Release:** `dotnet build src/CsBotManager/CsBotManager.csproj -c Release` e `tests/CsBotManager.Tests/CsBotManager.Tests.csproj -c Release` — **`0` erros**.
- **Suíte xUnit direcionada (13 classes de Onda 1/2/3/Arbitragem/V4/Utilitárias, pós-ajustes Neon):** **`97/97 PASS` (`0` falhas, `0` ignorados, `2 s`)**.
  - *Nota transparente:* na 1ª execução (`95/96 PASS`), `ARampStepDown2B1024GTests.CtSingleAndApprovedTrRoutesDoNotRegress` falhou por fixture histórico pré-existente (`KeyNotFoundException: 'CT:ct_b_site_market_crossfire_1868'`), confirmado fora do escopo da Onda 3.
  - `Perf02_NavMeshGraph_DirectedEdgeCache_MatchesExactPortalWidthsAndTraversability` validou todas as `> 5.000` arestas dirigidas de `de_mirage_nav_graph.json` (`allowExplicitSpecialTransition = false` e `true`).
- **Suíte física `FUNCTIONAL_GAPS` (`24` cenários):** `reports/melhorias_pro/melhoria_pro_v3/wave3_performance_authority/controlled/utility_scenarios_report_20261227_022426.json` — **`24/24 PASS` na primeira tentativa em `51s`** (`REMAINING_DEDICATED = 0`).

---

## 7. Benchmarks

Comparativo pareado (`55s`, `10.0` bots em ambos, `de_mirage`, `64 Hz`, `tv_enable = 1`, `full_standard`, `3.519` ticks):
- Antes (DLL Onda 2): `reports/melhorias_pro/melhoria_pro_v3/wave3_performance_authority/bench_before.json`
- Depois (DLL Onda 3): `reports/melhorias_pro/melhoria_pro_v3/wave3_performance_authority/bench_after.json`
- Comparativo consolidado: `reports/melhorias_pro/melhoria_pro_v3/wave3_performance_authority/bench_before_after_comparison.json`

| Dimensão / Métrica | BEFORE (Onda 2) | AFTER (Onda 3) | Variação |
|---|---|---|---|
| `ENGINE_OR_OS_JITTER` · `effective_tickrate_hz` | `63.89 Hz` | `63.87 Hz` | `-0.03%` |
| `ENGINE_OR_OS_JITTER` · `tick P50 / P95 / P99` | `15.62 / 18.66 / 22.38 ms` | `15.34 / 18.28 / 19.68 ms` | `-1.82% / -2.03% / -12.08%` |
| `PLUGIN_LATENCY` · `OnTick_Total` mean / P95 / P99 | `5.40 / 9.81 / 16.77 ms` | `4.75 / 7.86 / 9.14 ms` | **`-11.98% / -19.84% / -45.50%`** |
| **`PLUGIN_LATENCY` · `MovementArbitrator` mean / P95 / P99 / max** | `1.38 / 1.82 / 9.09 / 66.34 ms` | **`1.03 / 1.50 / 1.79 / 5.58 ms`** | **`-25.78% / -17.26% / -80.26% / -91.59%`** |
| `GC_PRESSURE` · `gc_gen0` (`per 1k ticks`) | `373` (`106.00`) | **`233` (`66.21`)** | **`-37.53%`** |
| `GC_PRESSURE` · spikes `GcGen0 >= 3` | `2` | **`0`** | **`-100.00%`** |
| Spikes `> 24ms`: total / plugin `>20ms` / motor-SO `<=10ms` | `23 / 15 / 4` | **`10 / 5 / 5`** | `-56.5% / -66.7% / +25%` |
| `AUTHORITY_CONTENTION` · `tr_suppressed_weapon_writes` | `3.900` | **`0`** | **`-100.00%`** |
| `tr_trace_integrity` (`lines / invalid_json`) | `461 / 0` | `461 / 0` | `overflow=0`, `write_err=0` |

---

## 8. Equivalência Funcional

- Todas as `6.381` arestas dirigidas do `NavMeshGraph` preservam valores exatos de `PortalWidthUnits` e `Traversable`.
- `MovementArbitrator` preserva prioridades, desempates estáveis, histerese, zero aliasing em `SuppressedIntents` e formato literal `"{Suppressed}_suppressed_by_{Winner}"`.
- `FUNCTIONAL_GAPS`: **`24/24 PASS`** em `51s`.
- `MLMOVE ONNX`: `32.374` inferências válidas, `0` `NaN`/`Inf`, `p50 = 2.796 ms`, `p95 = 3.072 ms`, `p99 = 3.211 ms`, `max = 3.875 ms`.
- Combate/mira: `195` duelos, `hs_kill_ratio = 72.97%`, `signed_pitch_err_mean = 0.36°`, `hidden_enemy_coords_exposed = false`.

---

## 9. Autoridade

- **`AUTH-02`:** `LookAtSpotTimestamp` corrigido; `CounterStrafe` herda `ImmediateThreatLookOnly` no mesmo tick sem perder brake/stop; `AlertTeammateTradeLegitimately` e `AlertNearbyTeammatesOfThreat` passam apenas pelo `MovementArbitrator`; `BadPitchWatchdog` respeita `AntiFlashLookOverride` e utilitárias.
- **`AUTH-03` (`AUTH_SUMMARY` no round 24 MR12):** `weap_ro_queries = 112.675`, `weap_auth = 3.745`, **`weap_sup = 0`**, `weap_emerg = 0`, `tr_suppressed_weapon_writes = 0` (caiu de `48.964` na Onda 1 e `58.460` na Onda 2).
- `ct_concurrent_authority_ticks = 0`, `tr_concurrent_authority_ticks = 0`, `ct_dual_owner_ticks_total = 0`.

---

## 10. Leases

- **`AUTH-05` (`AUTH_SUMMARY` no round 24 MR12):** `own_eval = 168`, **`own_double = 0`**, `own_rel = 52`, `own_death_rel = 2`, `own_plant_tr_rel = 0`, `own_binter_rel = 0`.
- Ao fim do MR12: `ct_active_leases_remaining = 0`, `ct_active_weapon_owners_remaining = 0`, `ct_active_safetime_owners_remaining = 0`, `ct_cleanup_failures = 0`, `tr_active_leases_remaining = 0`, `ct_ownership_gap_ticks_total = 0`.
- `externalOwnerCheck` cruzado ativo em `TryCommitFreezePlan` (TR e CT) e `ReleaseAllTransientSlotOwners` centralizado em `OnMapStart`, `OnRoundStart`, `OnRoundEnd` e `Unload`.

---

## 11. Deploy

- Build implantado: `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` (+ `.pdb`) com paridade exata local == servidor (`PARITY = True`).
- Nenhuma alteração em `ai_competitive.cfg`, `BotAimImprover.dll`, `server.dll`, `BotController*`, `mlmove_de_mirage.onnx`, `cs2_flash_ballistics.json` ou `de_mirage_lineups.json`.

---

## 12. SHA-256

| Artefato | SHA-256 completo (64 hex) | Status |
|---|---|---|
| `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` (Onda 3 final, local == servidor) | `6ebf672303f4dcf3734aac6ca569c903197aeca0bd8c90dbd61c57e3a2d034ea` | `DEPLOYED_PARITY_OK` |
| `reports/melhorias_pro/melhoria_pro_v3/wave3_performance_authority/backups/CsBotManager.dll.pre_wave3.bak` (Onda 2) | `8fd1dce88e9b24e31583d5ee1021d1000f210dd056552d625a4e09b1e428339f` | `BACKUP_INTACT` |
| `CsBot_Auditoria_Tatica_Arquitetural.md` | `ce2ed92058057722f188e4d9e26217567ebcb413d8ac87af7d3c7b19a12253d6` | `READONLY_INTACT` |
| `CsBot_Onda1_Correcao_Autoridade_Integridade.md` | `b794bbc9e52425b2d5f456046877cae556ca1d51d2000fa300c9cf39ae1c9198` | `READONLY_INTACT` |
| `CsBot_Onda2_Performance_Equivalencia.md` | `9ed2785a7044f8b9bb68753c9dbd2fdabf52d55fb6e7ae5798dd3cd022ff72e5` | `READONLY_INTACT` |
| `src/CsBotManager/MapProfiles/cs2_flash_ballistics.json` | `155702d6988a98e7e80c8be085025cbbfc1ea7751cb76e334451e0b58727f879` | `PROTECTED_INTACT` |
| `src/CsBotManager/MapProfiles/de_mirage_lineups.json` | `36304c43fcb11d972b6492d552235f219698c3dab7b88f1427379cd16bc9cd52` | `PROTECTED_INTACT` |
| `BotController.dll` (servidor) | `c957e7cdec12a0e8ee20cb45c18bd1f16d2dfeebf5b5f2324a3adbfabb314756` | `PROTECTED_INTACT` |
| `BotControllerApi.dll` (servidor) | `d0fe3c696654de54c4bb31341cf7e02c6414108e97295ed99e9663fc653f7849` | `PROTECTED_INTACT` |
| `BotControllerImpl.dll` (servidor) | `3e5cea0532c30b416bb23626b111b22ffdbf63ed251decf7bc91c5705b83b1e2` | `PROTECTED_INTACT` |
| `mlmove_de_mirage.onnx` (servidor) | `6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522` | `PROTECTED_INTACT` |
| `BotAimImprover.dll` (servidor) | `2bf55530fb85ff7ad5c6750fb7984309f4e0e6f0e6b09c9963eb0409d5077cd6` | `INTACT` |
| `server.dll` (servidor) | `c30c577958c46dacb8558a0187494e40ad1e1131b0b77ea561de143e12a98026` | `INTACT` |
| `ai_competitive.cfg` (servidor, `tv_enable 1`) | `dd5842f17c5a484aa7714a1802b6e4dd61575c45678b162d4252ec03c4419b9e` | `INTACT` |

---

## 13. Partida Real

- **Evidências:** `reports/melhorias_pro/melhoria_pro_v3/wave3_performance_authority/wave3_match_audit.json`, `reports/melhorias_pro/melhoria_pro_v3/wave3_performance_authority/match_mr12/debug_match_20261226_232520.md`, `reports/melhorias_pro/melhoria_pro_v3/wave3_performance_authority/match_mr12/positioning_v4_tick_trace.jsonl`.
- **Resultado:** `24/24` rounds oficiais, **`CT 12 × 12 TR`** (empate no tempo regulamentar), `234` artefatos coletados, `exceptions = 0/0`, `motivos`: `TerroristsWin: 8`, `TargetSaved: 7`, `CTsWin: 5`, `TargetBombed: 4`. *(Nota: vitória/empate não é usada como prova de qualidade tática.)*
- **Evolução MR12 entre ondas (`tv_enable = 1`):**

| Métrica / Componente | Onda 1 (`19r / 88.137t`) | Onda 2 (`23r / 123.072t`) | Onda 3 (`24r / 129.517t`) |
|---|---|---|---|
| `effective_tickrate_hz` | `61.99 Hz` | `62.30 Hz` | **`63.85 Hz`** |
| `tick_wall_delta_ms` P50 / P95 / P99 / max | `15.07 / 19.73 / 23.72 / 4276.9 ms` | `15.09 / 26.32 / 31.78 / 2847.3 ms` | **`15.73 / 18.14 / 20.36 / 751.0 ms`** |
| `ticks_over_20ms` / `ticks_over_31_25ms` | `2.924 / 457` | `10.840 / 1.349` | **`1.797 / 141`** |
| Spikes `>24ms` com `OnTickPluginMs > 20ms` (últimos 128) | `82 / 128` (`64.1%`) | `1 / 128` (`0.8%`) | **`0 / 128` (`0.0%`)** |
| `gc_gen0_per_1k_ticks` | `139.01` | `124.37` | **`52.22` (`-62.4%` vs O1)** |
| `OnTick_Total` mean / P95 / P99 | `4.6122 / 8.6554 / 15.1693 ms` | `4.4105 / 7.9512 / 12.8848 ms` | **`3.6970 / 6.9747 / 7.7588 ms`** |
| `MovementArbitrator` mean / P95 / P99 | `1.1008 / 1.7631 / 4.8729 ms` | `1.0678 / 1.7816 / 6.5174 ms` | **`0.7529 / 1.3471 / 1.8594 ms`** |
| `BotLocomotionDriver_NavAndObjectives` P99 | `5.8991 ms` | `2.5123 ms` | **`1.5933 ms`** |
| `tr_suppressed_weapon_writes` | `48.964` | `58.460` | **`0` (`-100.0%`)** |

- **Promovido com evidência orgânica (`TAC-05`):** R8 sorteou `[CHEESE] Stack Tático 4 no Bomb B` (`R10_CT_CHEESE_CHEESE_4_STACK_B_7e98de` | `R10_TR_TR_SLOW_DEFAULT_MAP_CONTROL_56fd65`); `24/24` IDs únicos CT e `24/24` TR (`dup_consecutive = 0/0`).
- **Papéis CT:** `A_ANCHOR 100%`, `B_ANCHOR 100%` (`p50=149.7u`), `CONNECTOR_ROTATOR 100%`, `FLEX_ROTATOR 100%`, `SUPPORT 100%`, `WINDOW_CONTROL 75.0%` (`p50=75.8u`), `MID_CONTROL 58.33%` (`p50=75.8u`).
- **Trace TR (`PERF-01`):** `8.635` linhas UTF-8 válidas (`bad = 0`), `8.166` escritas nesta partida, `overflow = 0`, `write_errors = 0`.
- **Evento `utask_19_97` (`CtRetakeFlash`, `flash_fn = 1`, `max_blind = 3.79s`):** **nenhum outro aliado foi cegado** (`BlindDurationsBySlot: {"8": 3.79, "4": 0.97}`). No exato segundo `[00:57]` do lançamento por Kaelen (`slot 8`, `IsLineupTask = false`, `LineupId = null`), o bot acionou `Vision_Spotted` sobre o inimigo `slot 4` (Mordecai), o que legitimamente preemptou `AntiFlashTurnAway` (`49°`). Não foi causada por regressão de `PERF-02`/`AUTH-02`/`AUTH-03`/`AUTH-05`, e fica registrada como pendência de `TAC-03` (Onda 4).

---

## 14. Regressões

- **Nenhuma regressão atribuída à Onda 3.** Zero crashes, zero exceções (`0/0`), zero `NaN`/`Inf`, zero `dual_owner`, zero `concurrent`, zero `active_leases_remaining`, zero `stuck_replay`, zero `physical_inconsistency`, zero erros JSONL.
- Dois achados documentados honestamente: (1) fixture histórico pré-existente `ARampStepDown2B1024GTests.CtSingleAndApprovedTrRoutesDoNotRegress` (`CT:ct_b_site_market_crossfire_1868`); (2) auto-cegueira contextual `utask_19_97` (`CtRetakeFlash` pré-existente com `Vision_Spotted` simultâneo).

---

## 15. Riscos Residuais

- **`TAC-03` (`utask_19_97`):** flashes contextuais não-lineup (`CtRetakeFlash`, `WarningSentAt: null`) podem auto-cegar o lançador quando `Vision_Spotted` interrompe o giro anti-flash.
- **`TAC-01..04`, `TAC-06`, `MOV-01`:** `B_ANCHOR p50 = 149.7u`, `rotation_events = 0`, `2` `V4_RECOVERY_BUDGET_EXHAUSTED` em TR V4, `TargetSaved = 7/24` (`29.2%`), diversidade ofensiva limitada e `spawn_exit_time_s` não instrumentado.
- **`AUTH-04`, `MAP-02..07`, `ARQ-01..03`, `MOD-01..03`, `PERF-09`:** dívidas estruturais/multi-mapa e offsets `unsafe` reservadas para a Onda 5.
- **Observações cosméticas do Neon Alto:** comentário XML acima de `TryAuthorizeWeaponWrite` em `BotLocomotionDriver.cs` e `ApplyTacticalBrake` reportado em `weap_ro_queries` em vez de `weap_auth`/`weap_sup`.

---

## 16. Tracker Atualizado

`CsBot_Master_Issues_Tracker.md` atualizado preservando o histórico das Ondas 1 e 2 e os 19 pontos mestres originais, com matriz de maturidade explícita (`IMPLEMENTED`, `AUTOMATED_VALIDATED`, `PARTIALLY_VALIDATED`, `HUMAN_HOMOLOGATED`, `RESIDUAL_OPEN`):
- `PERF-02` → **`OPTIMIZED_AND_VALIDATED`**
- `AUTH-02`, `AUTH-03`, `AUTH-05` → **`FIXED_AND_VALIDATED`**
- `TAC-05` → promovido para **`FIXED_AND_VALIDATED`** (sorteio orgânico `[CHEESE]` em R8)

---

## 17. Veredito

- **Veredito:** **`WAVE3_AUTOMATED_PASS`**
- **Revisão:** `AGENT_REVIEWED` (nenhuma chancela humana `APPROVED_BY_USER`)
- **Justificativa:** `PERF-02` eliminou os spikes periódicos de `8` ticks (`Arb P99 -80.26%` bench / `-71.5%` MR12, `OnTick P99 -48.9%` vs O1, `GC0/1k -58.0%` vs O2, `spikes plugin >20ms = 0/128`), `AUTH-03` eliminou `100%` das supressões fantasmas (`58.460 → 0` mantendo `weap_auth = 3.745` e `weap_ro_queries = 112.675`), `AUTH-02` unificou o canal de look e corrigiu `LookAtSpotTimestamp`, `AUTH-05` fechou o ciclo de vida de ownership (`own_double = 0`, `active_leases = 0`), e `TAC-05` foi validado organicamente em R8 `[CHEESE]`, com `97/97` xUnit, `24/24` `FUNCTIONAL_GAPS` (`51s`), aprovação `APPROVED` do Neon Alto e `24` rounds MR12 reais estáveis (`0` exceções, `0` `NaN`/`Inf`, `0` inconsistências físicas, `0` erros JSONL).
- **Bloqueio de avanço (Regra 08):** execução encerrada após este veredito; Onda 4 **não** iniciada.
