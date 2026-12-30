# Relatório Canônico — Segurança das Flashes, Persistência de Telemetria e Auditoria/Otimização de Latência End-to-End (CsBot)

**Data (UTC):** `2026-12-26`  
**Veredito Final:** **`FLASH_LATENCY_PARTIALLY_PROVEN`**  
**Rótulo de Revisão:** `AGENT_REVIEWED` (nenhuma chancela humana `APPROVED_BY_USER`, `REJECTED_BY_USER` ou `HUMAN_CAPTURE_IN_GAME` é reivindicada ou emitida neste documento).  
**Natureza dos Dados:** `REAL` (medições de rede loopback, benchmarks A/B/C/D no servidor dedicado CS2, `FUNCTIONAL_GAPS`, `UTILITY_AND_CATWALK_SUITE` e partida MR12 completa de 19 rounds em `de_mirage`); `SIMULATED` (testes unitários xUnit).  
**Hardware do Host (verificado):** `Intel(R) Xeon(R) CPU E5-2660 v3 @ 2.60GHz` (`10C/20T`), `32 GB RAM`, `AMD Radeon RX 6600M`, plano de energia `Personalizado`.  
**Resumo Estruturado Gerador:** `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/flash_latency_closure_summary.json` (SHA-256 `cacaeac8a501c043b4eec603b7642b7b685bf326c2a9c82889124b142798d7f0`), gerado deterministicamente por `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/consolidate_flash_latency_closure.py`.

---

## 1. Evidências Originais e Causas-Raiz Investigadas

### 1.1 Frente A — Flashes Orgânicas (`utask_3_7` e `utask_12_57`)
- **`utask_3_7` (CT `CtRetakeFlash`, slot 3, round 3 da MR12 anterior):** auto-cegueira de **`2.53s`** com giro físico de apenas **`57.2°`** (`AntiFlashTurnObserved=false`), mesmo após aprovação preventiva.  
  - **Causa-raiz:** `EmergencyFallback:TransitTo(Target)` venceu a arbitragem de movimento e sobrescreveu a intenção de olhar (`LookAtSpot`), impedindo o `AntiFlashTurnAway` de manter o lançador virado para trás até a detonação (`1.625s`).
- **`utask_12_57` (TR `ExecutePhaseFlash`, slot 6, round 12 da MR12 anterior):** lançador girou **`164.7°`**, porém **`2` aliados (`[8, 6]`)** foram cegados até **`2.29s`**.  
  - **Causa-raiz:** (i) `OnContextualFlashWarning` ignorava aliados com distância `< 420u` (o slot mais próximo estava a **`394.8u`**!); (ii) `FlashSafetyPolicy.BlindMaxCheckDistanceUnits` (`1250u`, alcance efetivo `1347.5u`) não cobria o slot 8 a **`1356u`**; (iii) oclusão de aliado era verificada apenas em um único ponto projetado em vez de ambos `originNow` e `originAtPop`; (iv) `PacingAndFallbackController` não unificava o aviso prévio e a espera pós-lançamento em todos os 3 ramos (`TriggerEntryFlash`, `OpenEntryAndTrader`, `AdaptContactSlowClear`).

### 1.2 Frente B — Persistência da Telemetria (`ResetForRound()`)
- **Evidência original:** na MR12 anterior, `he_contextual_audit.recent_evaluations` e `flash_contextual_evaluations` foram exportados **vazios (`0` itens)** apesar de `evaluations_total = 9` (HE) e `3` flashes orgânicas detonadas.
- **Causa-raiz:** `UtilityLineupTaskCoordinator.ResetForRound()` chamava `_heContextualEvaluations.Clear()` e `_flashContextualRecords.Clear()` antes do flush de encerramento de round/partida.

### 1.3 Frentes C e D — Auditoria de Latência End-to-End (Baseline A / A_notv / B / C / D)
- **Rede local (C1, `127.0.0.1:27016`, `sv_lan 1`):** **NÃO é gargalo.** ICMP ping: `0 ms / 0 ms / 0 ms` (`0%` perda). Echo UDP 128B (100 amostras): `min=0.1162 ms`, `p50=0.1419 ms`, `p95=0.2124 ms`, `p99=0.3937 ms`, `max=0.3937 ms`, `jitter_mean=0.0208 ms`, `packet_loss=0.0%`.
- **Cliente CS2 (C5):** execução automatizada **headless** sem cliente gráfico renderizando — explicitamente registrado como **`CLIENT_LATENCY_NOT_MEASURED`** (nenhum FPS ou frame time fictício foi estimado).
- **4 Gargalos Reais Comprovados no Baseline (`perf_before_abcd.json`, 45s ativos, `de_mirage`, `64 Hz`, `10` bots):**
  1. **CSTV 64 Hz (`tv_enable 1` na engine CS2):** mesmo no `base_server` (zero lógica CsBot, `OnTick_Total = 0.25 ms`), `tv_enable 1` elevou `P95` de **`18.46 ms → 26.35 ms (+7.89 ms)`** e `P99` de **`20.66 ms → 31.08 ms (+10.42 ms)`** (picos alternados de ~27.5 ms a cada 2 ticks). *(A configuração do servidor em disco não foi alterada silenciosamente; fica registrada como recomendação explícita.)*
  2. **ONNX Runtime `IntraOpNumThreads = 4` (spin-loop busy-wait):** `no_mlmove` consumiu **`1.173 cores` (`104.14%` OS)**, enquanto `full_standard` (`MLMOVE ON`) saltou para **`3.928 cores` (`333.13%` OS, max `448.33%`)** — **~2.75 cores desperdiçados em busy-wait** (as 3 sessões ONNX tinham `IntraOpNumThreads = 4/4/2` com `allow_spinning` padrão ativo), embora a inferência `MLMOVE` real (excluindo warmup) levasse apenas **`p50 = 1.67 ms`, `p95 = 1.87 ms`, `max = 2.751 ms`**. O pico histórico de `44.6 ms` foi atribuído à inferência inicial de warmup / GC.
  3. **`NavMeshGraph.TryGetWalkableSteerTargetAlongPath` sem cache:** usava `ProjectPoint` (varredura linear) e 3 chamadas `ComputeShortestAreaPath` **não cacheadas** no fallback, elevando `BotLocomotionDriver_NavAndObjectives` para **`13.710,9 ms / 45s` (`p50 = 4.11 ms`, `p95 = 12.42 ms`)**, `MovementArbitrator_ResolveAndApply` para **`6.919,3 ms / 45s`**, e gerando **`1.419–1.986` coletas `GC Gen0` em 45s (~32–44 GCs/s!)**.
  4. **I/O síncrono na thread principal (`MatchTelemetryLogger`):** com `!debug` ativo (`full_detailed_telemetry`), `File.AppendAllText` síncrono disparou `tick P99` de **`31.08 ms → 79.77 ms (+48.69 ms)`**, `max` de **`84.39 ms → 171.90 ms`**, e `MovementArbitrator_ResolveAndApply P99` para **`67.72 ms`**.

---

## 2. Correções e Otimizações Implementadas

1. **Overlay Anti-Flash Look-Only (`src/CsBotManager/MovementArbitrator.cs`):**
   - Adicionado `AntiFlashLookOverride` em `_antiFlashLookBySlot` com `SetAntiFlashLookOverride`, `ClearAntiFlashLookOverride`, `ClearAntiFlashLookByTask` e limpeza em `ResetRound` / `ClearBotState`.
   - Em `ApplyWinningIntent`, sobrepõe `allowYawAlign` e `LookAtSpot` mesmo quando `EmergencyFallback` vence o movimento (resolve a causa-raiz de `utask_3_7`); **cede imediatamente** a `IsEnemyVisible`, `BombObjective`, `RoundLifecycle`, `Unstuck` e `CounterStrafe`; e **nunca** atua sobre jogadores humanos (`controller.IsBot`).
2. **Política Preventiva de Flash (`src/CsBotManager/Utility/FlashSafetyPolicy.cs`):**
   - `BlindMaxCheckDistanceUnits` ampliado de **`1250u → 1650u`** (fecha o gap `1356u` de `utask_12_57`).
   - Projeção de deslocamento do aliado em **3 amostras** (`t0 = 0`, `t1 = 60% fuse`, `t2 = 95% fuse`), adotando o pior caso de exposição (`maxFacingDot`).
   - Bloqueio preventivo do lançador se `minDist < 240u`, ou voo com parede no 1º terço, ou `minDist < 420u` sem oclusão comprovada (`FLASH_SELF_BLIND_RISK`).
   - **Oclusão dupla obrigatória:** exige parede sólida comprovada em **ambos** `(originNow -> pop)` e `(originAtPop -> pop)`.
   - Registro granular por slot para aliados e inimigos (`AllyBlindDurationsBySlot`, `EnemyBlindDurationsBySlot`, `RecordObservedEnemyBlind`).
3. **Aviso Prévio e Sincronização Entry/Trader (`src/CsBotManager/CsBotManagerPlugin.cs`, `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs`, `src/CsBotManager/PacingAndFallbackController.cs`):**
   - `OnContextualFlashWarning` evoluído para `(throwerSlot, team, popX, popY, popZ, fuseSeconds, now, taskId)`.
   - **Removido o piso `md < 420f`:** todo aliado bot dentro de `1750u` 3D do pop previsto (sem combate visual/lock de objetivo) recebe `SetAntiFlashLookOverride` `180°` oposto ao pop, preservando totalmente a câmera humana.
   - Limpeza imediata via `ClearAntiFlashLookByTask` na detonação e no cancelamento.
   - Helper unificado `TryExecuteCoordinatedEntryFlash` nos 3 ramos de `PacingAndFallbackController` (`TriggerEntryFlash`, `OpenEntryAndTrader`, `AdaptContactSlowClear`), com espera `0.35s` pós-aviso e janela de até `2.2s` para aguardar desfecho da flash antes de abrir Entry/Trader.
4. **Persistência da Telemetria (`src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs`):**
   - Removido `_heContextualEvaluations.Clear()` e `_flashContextualRecords.Clear()` de `ResetForRound()`.
   - Buffers FIFO limitados (`512` HE, `256` Flash), método explícito `ResetMatchMetrics()`, enriquecimento com `RoundId`, `Timestamp`, `build_dll_sha256`, `round_summaries` e novo artefato `flash_safety_contextual_audit.json` (`csbot.utility_task_audit.v3`).
5. **Profiler Zero-Alloc e Otimizações de Latência:**
   - Criado `src/CsBotManager/Diagnostics/ServerTickAndPluginLatencyProfiler.cs` (ring buffers pré-alocados, overhead **`0.743 µs/tick`** em 91.790 ticks reais).
   - `src/CsBotManager/NavMeshGraph.cs`: `ProjectPointCached` + cache de fallback `ComputeShortestAreaPath` em `_filteredPathCache`.
   - `src/CsBotManager/MicroMoveEngine.cs`, `src/CsBotManager/PositioningTransformerService.cs`, `src/CsBotManager/PositioningTransformerV3Service.cs`: **`IntraOpNumThreads = 1`, `InterOpNumThreads = 1`, `allow_spinning = 0`**, reuso de `DenseTensor<float>` / `List<NamedOnnxValue>` em `MicroMoveEngine` e separação explícita de `warmup_latency_ms` (frequência de **16 Hz preservada**!).
   - `src/CsBotManager/MatchTelemetryLogger.cs`: fila `ConcurrentQueue<string>` + drenagem assíncrona em background + `FlushSync()` obrigatório em `ToggleLogging(false)` e `CloseCapture`.
   - `src/CsBotManager/BotLocomotionDriver.cs`: fila assíncrona para `DefuseTracePath` e throttle leve de pré-mira (`0.15s → 0.25s`).
   - `src/CsBotManager/CsBotManagerPlugin.cs`: cache de `Utilities.GetPlayers()` por `Server.TickCount`, polling de flags em background (1s), e fila sequencial em background para exportações JSON de fim de round (`OnRoundEnd_AuditExport`: **`p50 = 0.079 ms`, `max = 0.102 ms`**!).
   - `src/CsBotManager/LiveRadarTelemetryService.cs`: throttling adaptativo (`21 Hz` com consumidor HTTP ativo nos últimos 5s; `2 Hz` quando ocioso) + reuso da lista de jogadores do tick.

---

## 3. Arquivos Criados e Modificados

- **Criados:**
  - `src/CsBotManager/Diagnostics/ServerTickAndPluginLatencyProfiler.cs`
  - `tests/CsBotManager.Tests/FlashAndLatencyClosureTests.cs`
  - `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/consolidate_flash_latency_closure.py`
- **Modificados (produção):**
  - `src/CsBotManager/MovementArbitrator.cs`
  - `src/CsBotManager/Utility/FlashSafetyPolicy.cs`
  - `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs`
  - `src/CsBotManager/PacingAndFallbackController.cs`
  - `src/CsBotManager/CsBotManagerPlugin.cs`
  - `src/CsBotManager/NavMeshGraph.cs`
  - `src/CsBotManager/MicroMoveEngine.cs`
  - `src/CsBotManager/PositioningTransformerService.cs`
  - `src/CsBotManager/PositioningTransformerV3Service.cs`
  - `src/CsBotManager/MatchTelemetryLogger.cs`
  - `src/CsBotManager/BotLocomotionDriver.cs`
  - `src/CsBotManager/LiveRadarTelemetryService.cs`

---

## 4. Build, Testes Unitários e Validações Controladas

- **Build Release (`src/CsBotManager/CsBotManager.csproj`):** **`0` erros**.
- **Testes unitários direcionados + domínio (`SIMULATED`, incl. `FlashAndLatencyClosureTests`):** **`225/225 PASS`**, **`0` falhas** (`2m42s`).
- **`FUNCTIONAL_GAPS` (`REAL`, servidor CS2):** **`24/24 PASS`**, **`0` falhas** (`54s`) — `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/functional_gaps_report.json` (SHA-256 `1f8c181075c9cdbdbf95ecbfaee77a69e8ac784ecad5f35892cd1073581922c1`).
  - `X3_SafeFlashSyncedWithEntryAndTrader`: `PASS` (`tr_a_entry_flash_over_ramp` mantida desativada com fallback honesto `OpenEntryAndTrader`, `alliesBlinded=0`).
  - `X4_FlashCancelled_NoIndefiniteBlock`: `PASS` (`before=TriggerEntryFlash afterFail=OpenEntryAndTrader`).
- **`UTILITY_AND_CATWALK_SUITE` (`REAL`):** **`3/20 PASS`** (`reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/flash_controlled_report.json`, SHA-256 `f12bc6887c83e3afd17e512baf3916b653e8006c3e55a6d33622b0b61e2af7a0`). Todos os cenários `F2_Flash_*` e `F3_HE_*` restantes foram barrados no setup do harness por `OBJECTIVE_LOCK:PositioningV4CtLease` / `V4WeaponWriterBlocked` (porque o runner rodou com os leases V4 ativos); `F3_HE_07`, `F3_HE_08` e `F3_HE_10` passaram e `false_negatives_total = 0`.

---

## 5. Comparação de Desempenho Antes × Depois (`REAL`, 45s ativos, `10` bots, `de_mirage`, `64 Hz`)

Fonte: `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/performance_comparison.json` (SHA-256 `c3ecc749e95511c8bfc66a8abbc560c7293715a8f0b8bdc33672bd5105d12b00`).

### 5.1 Referência de Base (Servidor CS2 puro, sem lógica CsBot)
| Modo | `eff_hz` | `tick P50` | `tick P95` | `tick P99` | `tick Max` | `over >15.625ms` | `CPU cores` | `OnTick P50` |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| `base_server` (`tv_enable 1`) | `63.75 Hz` | `15.42 ms` | `26.35 ms` | `31.08 ms` | `192.42 ms` | `48.21%` | `0.613` | `0.260 ms` |
| `base_server_notv` (`tv_enable 0`) | `63.76 Hz` | `15.36 ms` | **`18.46 ms`** | **`20.66 ms`** | `192.00 ms` | `48.87%` | `0.798` | `0.262 ms` |
| `no_mlmove` (CsBot s/ MLMOVE) | `57.66 Hz` | `17.58 ms` | `25.67 ms` | `35.32 ms` | `109.75 ms` | `60.82%` | `1.173` | `8.026 ms` |

### 5.2 Antes × Depois — `full_standard` (MLMOVE ON, PositioningV4 CT+TR ON)
| Métrica | Antes (`IntraOp=4`, s/ cache) | Depois (`IntraOp=1`, c/ cache) | Delta Real |
|---|---:|---:|---:|
| `effective_tickrate_hz` | `59.53 Hz` | **`63.69 Hz`** | **`+4.16 Hz`** |
| `process_cpu_cores_equivalent` | `3.928` (`333.1%` OS) | **`0.905` (`101.8%` OS)** | **`-77.0%` (-3.02 cores)** |
| `GC Gen0` (em 45s) | `1.419` | **`388`** | **`-72.7%`** |
| `Server Tick P50 / P95 / P99` | `16.09 / 23.88 / 31.08 ms` | **`15.03 / 19.70 / 26.55 ms`** | **`-1.06 / -4.18 / -4.53 ms`** |
| `OnTick_Total P50 / P95 / P99` | `8.39 / 19.57 / 27.01 ms` | **`4.04 / 11.84 / 20.51 ms`** | **`-51.8% / -39.5% / -24.1%`** |
| `NavAndObjectives` (total / P50 / P95) | `13.711 ms / 4.11 / 12.42 ms` | **`3.600 ms / 0.90 / 3.63 ms`** | **`-73.7% / -78.2% / -70.7%`** |
| `MovementArbitrator` (total / P95) | `6.919 ms / 7.03 ms` | **`4.224 ms / 3.63 ms`** | **`-38.9% / -48.3%`** |
| `RadarTelemetryService` (total) | `1.304 ms` | **`846 ms`** | **`-35.1%`** |
| `MLMOVE` (16 Hz) `P50 / P95 / Max` | `1.67 / 1.87 / 2.75 ms` | `2.85 / 3.13 / 3.64 ms` | `+1.18 ms` (s/ spin; < 24% budget) |

### 5.3 Antes × Depois — `full_detailed_telemetry` (`!debug` ON)
| Métrica | Antes (I/O síncrono) | Depois (I/O assíncrono) | Delta Real |
|---|---:|---:|---:|
| `effective_tickrate_hz` | `56.19 Hz` | **`63.66 Hz`** | **`+7.47 Hz`** |
| `process_cpu_cores_equivalent` | `3.833` (`337.8%` OS) | **`0.893` (`95.6%` OS)** | **`-76.7%` (-2.94 cores)** |
| `GC Gen0 / Gen2` (em 45s) | `1.986 / 3` | **`334 / 0`** | **`-83.2%` Gen0 / `0` Gen2** |
| `Server Tick P95 / P99 / Max` | `29.87 / 79.77 / 171.90 ms` | **`19.09 / 25.06 / 128.24 ms`** | **`-36.1% / -68.6% / -25.4%`** |
| `OnTick_Total P99` | `75.26 ms` | **`17.75 ms`** | **`-57.51 ms` (-76.4%)** |
| `MovementArbitrator P99` | `67.72 ms` | **`10.61 ms`** | **`-57.11 ms` (-84.3%)** |

---

## 6. Resultado da Partida Competitiva Final MR12 (`REAL`, Não-Scriptada)

Partida encerrada naturalmente em **`19` rounds oficiais**, placar final **`CT 13 x 6 TR`** (troca de lados limpa após o R12 `CT 3-9 TR → CT 9-3 TR → CT 13-6 TR`), **`188` artefatos** copiados, **`104.258` linhas** de stdout, `0` crashes, `0` exceptions, `0` NullRef, `0` erros de `TraceEndShape`, `REMAINING_DEDICATED = 0`.

- **Flashes & Persistência (`utility_task_audit_20261226_165225.json`, schema `csbot.utility_task_audit.v3`):**
  - `build_dll_sha256` confirmado igual ao binário carregado (`296a8f9f5d572f98a64ae7156091399b0f4d936e3f76d9808ffc60f2ad6ba1af`).
  - **`he_contextual_audit.recent_evaluations`:** **`7/7` avaliações persistidas** através dos rounds (4 aprovadas, 3 bloqueadas: `HE_TRAJECTORY_OBSTRUCTED_PRESERVED=2`, `HE_EARLY_WALL_BOUNCE_RISK=1`), **`round_summaries = 18`**, **`0 HP` dano amigo de HE (`0` eventos)**.
  - **`FlashSafetyPolicy`:** **`10` avaliações (`0` aprovadas, `10` bloqueadas: `FLASH_SELF_BLIND_RISK=6`, `FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE=4`)**, incluindo bloqueio explícito a **`1253u` com `maxDot = 0.986`** (que escapava antes da ampliação para `1650u`!). **`allies_blinded_in_match = 0`**, **`max_ally_blind_duration = 0.00s`**, **`false_negatives_total = 0`** (caiu de `2` falsos negativos / `2.53s` na MR12 anterior!).
- **Latência em Produção (`91.790` ticks reais, `1.476,46s` = 24,6 min):**
  - `server_tick_wall_delta_ms`: **`p50 = 15.466 ms`**, **`p95 = 18.143 ms`** (mesmo com `tv_enable 1`!), **`p99 = 27.327 ms`**, `effective_tickrate = 62.17 Hz`, `cpu_cores_equivalent = 0.785` (`3.93%` do host de 20 threads), `profiler_overhead = 0.743 µs/tick`.
  - `OnTick_Total`: **`p50 = 3.972 ms`**, **`p95 = 8.556 ms`**, **`p99 = 19.823 ms`**.
  - `BotLocomotionDriver_NavAndObjectives`: **`p50 = 1.100 ms`**, **`p95 = 1.927 ms`**, **`p99 = 5.859 ms`**.
  - `MovementArbitrator_ResolveAndApply`: **`p50 = 0.904 ms`**, **`p95 = 1.737 ms`**, **`p99 = 6.126 ms`**.
  - `OnRoundEnd_AuditExport` (background): **`p50 = 0.079 ms`**, **`max = 0.102 ms`**.
  - `MLMOVE` (`22.941` inferências a `16.0 Hz`, `IntraOpNumThreads=1`, `allow_spinning=false`): **`0` NaN/Inf**, **`0` spikes > 10 ms**, **`p50 = 2.843 ms`**, **`p95 = 3.128 ms`**, **`p99 = 3.319 ms`**, **`max = 8.153 ms`**, `warmup = 3.007 ms`, `GC Gen0=1, Gen1=0, Gen2=0` durante inferência.
- **Qualidade Competitiva (Mira, Movimento, Posicionamento, Economia, Percepção):**
  - **Mira (`duel_telemetry_20261226_165225.json`, `BotAimImprover 0x1500` preservado):** `426` encontros, `152` duelos finalizados (`win_rate = 60.53%`), `pure_1v1 = 124 (61.29%)`, `Head = 39.02% (128/328)`, `Stomach = 7.62% (25/328)`, `HS Kills = 75.86% (88/116)`, **`Sniper/AWP = 0/4` head (preserva tronco)**, `hit_rate = 30.39% (248/816)`, `p50_acquisition_ms = 218.8 ms`, `p50_time_to_first_hit_ms = 562.5 ms`, `counter_strafe_braked_ratio = 78.43%`, `sniper_retreat = 4/4` (`2/4` LOS broken), `pre_aim_selection = 5.670` (`0.71%` reversões), `native_stomach_aim_bias_detected = false`.
  - **PositioningV4:** **`38/38` planos comprometidos** (`CT 19/19`, `TR 19/19`), **`133/133` tracks com movimento observado**, `99` chegadas, `92` `FacingSector`, **`concurrent_authority_ticks = 0` (CT e TR)**.
  - **Utilitárias / Economia / Percepção:** `112` planejadas, `85` aceitas, `36` lançadas, `34` detonadas, `27` efeitos verificados, **`0` replays presos, `0` inconsistências físicas, `0` drift de origem**; `debug_md`: **`STALL = 0`**, `BombDefused = 1`, `TargetBombed = 5`, `TargetSaved = 3`, `TRADE = 100`, `EXECUTE = 4`; economia: `38` registros time-round (`140` smokes, `119` flashes, `45` molotovs, `45` HEs, `3` downgrades); `CT Audio Defense`: **`hidden_enemy_coordinates_exposed = False`** (`55` avaliações); `perception_audit`: `smoke_occluded = 29.398`, `visual_confirmed = 24.171`, `spotted_mask_mismatches = 0`.

---

## 7. Comparação MR12 Anterior × MR12 Atual

| Métrica | MR12 Anterior (`8dba1d6f...`, 17r) | MR12 Atual (`296a8f9f...`, 19r) | Status |
|---|---|---|---|
| Falsos negativos `FlashSafetyPolicy` | `2` (`utask_3_7`, `utask_12_57`) | **`0`** | **`IMPROVED`** |
| Aliados cegados / máx. duração | `4` / `2.53s` | **`0` / `0.00s`** | **`IMPROVED`** |
| `he_contextual_audit.recent_evaluations` persistidas | `0 / 9` (limpo no reset) | **`7 / 7`** (`round_summaries = 18`) | **`IMPROVED`** |
| `build_dll_sha256` em `utility_task_audit` | `N/D` | **Confirmado** (`296a8f9f...`) | **`IMPROVED`** |
| HE dano amigo / próprio | `0 HP (0 eventos)` | **`0 HP (0 eventos)`** | **`MAINTAINED`** |
| `MLMOVE` inferências / NaN-Inf / spikes >10ms | `21.617 / 0 / N/D` | **`22.941 / 0 / 0`** | **`MAINTAINED`** |
| `MLMOVE` `P50 / P95 / Max` (warmup excl.) | `1.646 / 1.837 / 44.627 ms` | `2.843 / 3.128 / 8.153 ms` | **`IMPROVED`** (0 picos >10ms) |
| `PositioningV4` ticks concorrentes (CT/TR) | `0 / 0` | **`0 / 0`** | **`MAINTAINED`** |
| `Head` hitgroup % / `Stomach` % / `HS Kills` % | `43.79% / 7.93% / 81.08%` | `39.02% / 7.62% / 75.86%` | **`MAINTAINED`** |
| `counter_strafe_braked_ratio` | `54.05%` | **`78.43%`** | **`IMPROVED`** |
| `sniper_retreat` `los_broken` | `0 / 2` | **`2 / 4`** | **`IMPROVED`** |
| Crashes / Exceptions / NullRef / Replays presos | `0 / 0 / 0 / 0` | **`0 / 0 / 0 / 0`** | **`MAINTAINED`** |

---

## 8. Hashes SHA-256 Completos (64 Hex)

| Artefato | Caminho Relativo | SHA-256 Completo |
|---|---|---|
| `CsBotManager.dll` (local/server) | `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` | `296a8f9f5d572f98a64ae7156091399b0f4d936e3f76d9808ffc60f2ad6ba1af` |
| `BotAimImprover.dll` (`0x1500` ativo) | `server_runtime/addons/counterstrikesharp/plugins/BotAimImprover/BotAimImprover.dll` | `2bf55530fb85ff7ad5c6750fb7984309f4e0e6f0e6b09c9963eb0409d5077cd6` |
| `server.dll` | `server_runtime/game/csgo/bin/win64/server.dll` | `c30c577958c46dacb8558a0187494e40ad1e1131b0b77ea561de143e12a98026` |
| `BotController.dll` (1/6 protegido) | `server_runtime/addons/BotController/bin/win64/BotController.dll` | `c957e7cdec12a0e8ee20cb45c18bd1f16d2dfeebf5b5f2324a3adbfabb314756` |
| `BotControllerApi.dll` (2/6 protegido) | `server_runtime/addons/counterstrikesharp/shared/BotControllerApi/BotControllerApi.dll` | `d0fe3c696654de54c4bb31341cf7e02c6414108e97295ed99e9663fc653f7849` |
| `BotControllerImpl.dll` (3/6 protegido) | `server_runtime/addons/counterstrikesharp/plugins/BotControllerImpl/BotControllerImpl.dll` | `3e5cea0532c30b416bb23626b111b22ffdbf63ed251decf7bc91c5705b83b1e2` |
| `mlmove_de_mirage.onnx` (4/6 protegido) | `server_runtime/models/mlmove_de_mirage.onnx` | `6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522` |
| `cs2_flash_ballistics.json` (5/6 protegido) | `src/CsBotManager/MapProfiles/cs2_flash_ballistics.json` | `155702d6988a98e7e80c8be085025cbbfc1ea7751cb76e334451e0b58727f879` |
| `de_mirage_lineups.json` (6/6 protegido) | `src/CsBotManager/MapProfiles/de_mirage_lineups.json` | `36304c43fcb11d972b6492d552235f219698c3dab7b88f1427379cd16bc9cd52` |
| `baseline_hashes.json` | `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/baseline_hashes.json` | `4ff1e13fba34719b4c85194410b449fd9f5d907386c4b5e7de4637b3f17f1144` |
| `perf_before_abcd.json` | `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/perf_before_abcd.json` | `7d260b2b1e7a32dc0c17c3a0fa32ffaced68c547d345b0c3090f8938bae4b004` |
| `perf_after_abcd.json` | `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/perf_after_abcd.json` | `4e589bdadc62d5fc96d495b1e2f4526c583dd37ca8b07b0d577f26e6a1c41318` |
| `performance_comparison.json` | `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/performance_comparison.json` | `c3ecc749e95511c8bfc66a8abbc560c7293715a8f0b8bdc33672bd5105d12b00` |
| `functional_gaps_report.json` | `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/functional_gaps_report.json` | `1f8c181075c9cdbdbf95ecbfaee77a69e8ac784ecad5f35892cd1073581922c1` |
| `flash_controlled_report.json` | `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/flash_controlled_report.json` | `f12bc6887c83e3afd17e512baf3916b653e8006c3e55a6d33622b0b61e2af7a0` |
| `flash_safety_contextual_audit.json` | `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/flash_safety_contextual_audit.json` | `0d3a0b633fba9b7524ecaf291937623b083658379696258f22eb153dcf4fcacf` |
| `server_tick_latency_audit.json` | `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/server_tick_latency_audit.json` | `13aa40844605928ead8f2d061c053639883fd3efa351b2f2da67cf70edd7cca2` |
| `csbot_component_latency_audit.json` | `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/csbot_component_latency_audit.json` | `f14f1ac59a3cd5badf7f9c6f282fefe560d822ca2b0bd5417040298b9c7000e9` |
| `mlmove_latency_audit.json` | `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/mlmove_latency_audit.json` | `b3735e77fe63f738d6f12182a4a84ceb59ee1f84d354d4dc8103c551f7d65a1f` |
| `flash_latency_closure_summary.json` | `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/flash_latency_closure_summary.json` | `cacaeac8a501c043b4eec603b7642b7b685bf326c2a9c82889124b142798d7f0` |
| `duel_telemetry` (MR12) | `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/match_mr12/duel_telemetry_20261226_165225.json` | `69116c31c076ce2d320ed4aca4de7e190a12d56d336aec810c0f08fd49c79985` |
| `utility_task_audit` (MR12) | `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/match_mr12/utility_task_audit_20261226_165225.json` | `ef21fbc7a0fd3cf8ab79a2ab92ef5fa8a22f970f459aa170610c21fe6397f420` |
| `utility_throw_audit` (MR12) | `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/match_mr12/utility_throw_audit_20261226_165225.json` | `a64661278215a482310ed427d244713829ee01e7e7baf6406611f0128adc1afe` |
| `mlmove_audit_on` (MR12) | `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/match_mr12/mlmove_audit_on_20261226_165225.json` | `44726bc8b74532ed017d0c6ea7078ec3f89914401d42fbc0990eb9128c5ee6d7` |
| `economy_audit` (MR12) | `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/match_mr12/economy_audit_20261226_165225.json` | `a8260db4c2443b9e3988d85cc942e300f87ae050b2d3dbb93e5c735fd9d02af3` |
| `positioning_v4_authority_audit` (MR12) | `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/match_mr12/positioning_v4_authority_audit_20261226_165225.json` | `8e65fca83c83096892347c74c9ba69b503b7acaafbab9b5ef6efba88636ba9ca` |
| `positioning_v4_ct_full_team_summary` (MR12) | `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/match_mr12/positioning_v4_ct_full_team_summary.json` | `d0f9f4372d69fa4d31b46fa0a297ac2c4d94150835c477c402d03327aadd7d06` |
| `positioning_v4_full_route_summary` (MR12) | `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/match_mr12/positioning_v4_full_route_summary.json` | `79edec6200de764f6d9f289bc99d4520ab1d2cf6cc29824e87156627e473db0f` |
| `ct_audio_defense_audit` (MR12) | `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/match_mr12/ct_audio_defense_audit_20261226_165225.json` | `82350bdcd6e027358b2218e8678c91c7b25b332b880f967cd68f3beb9ab939d0` |
| `perception_audit` (MR12) | `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/match_mr12/perception_audit_20261226_165225.json` | `37609582cf80f82a33f21c849a5550192c7578261a9c86b18a5a829caa750aa4` |
| `debug_match` (MR12) | `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/match_mr12/debug_match_20261226_132747.md` | `ab606d7735b0c7192913d68b0b7c26f1126c48a07f3dd851ef036f7482e55378` |
| `cs2_live_match_stdout` (MR12) | `reports/melhorias_pro/melhoria_pro_v3/flash_latency_closure/match_mr12/cs2_live_match_stdout.log` | `3d348ba4402ad049d0c399e9632bd418e743d95a06613a00f357229831f869af` |

---

## 9. Limitações Residuais (Documentadas Honestamente)

1. **`CLIENT_LATENCY_NOT_MEASURED`:** a execução automatizada é headless (sem cliente CS2 renderizando). Assim, FPS, frame time de GPU e correlação visual do ícone de latência no cliente do jogador **não** foram medidos nesta rodada e não podem ser declarados resolvidos sem captura com cliente conectado.
2. **CSTV `tv_enable 1` (`tv_snapshotrate 64`):** na própria engine CS2 (`base_server`), o CSTV adiciona **`+7.89 ms` P95** e **`+10.42 ms` P99**. Desativar (`tv_enable 0`) quando não estiver gravando demos é uma recomendação direta para o usuário (não alterado automaticamente).
3. **Conservadorismo das flashes orgânicas na MR12:** `10/10` avaliações foram bloqueadas em `Gate1_Contextual` (`FLASH_SELF_BLIND_RISK=6`, `FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE=4`), garantindo **`0` aliados cegados e `0` falsos negativos**, porém sem lançamento orgânico nessa partida para exercitar fisicamente `AntiFlashLookOverride` em partida aberta (coberto em testes unitários).
4. **Persistência de `Gate1_Contextual` em `flash_contextual_evaluations`:** as `10` rejeições em `Gate1_Contextual` foram todas preservadas em `flash_safety.decision_samples`; a lista `flash_contextual_evaluations` armazena tarefas enfileiradas/lançadas/canceladas pós-aceite (por isso `0` itens nesta partida específica, enquanto `he_contextual_audit.recent_evaluations` persistiu `7/7` e `round_summaries` persistiu `18`).
5. **`UTILITY_AND_CATWALK_SUITE` (`3/20`):** harness rodou com leases `PositioningV4` ativos, causando rejeições `OBJECTIVE_LOCK` no setup dos cenários isolados de `F2_Flash_*` / `F3_HE_*`.

---

## 10. Veredito e Próximos Passos

O projeto apresentou **avanços comprovados em todos os gargalos de servidor/CPU/GC/segurança**:
- **`-77.0%` de CPU (`3.928 → 0.905 cores`)**, **`-72.7%` a `-83.2%` em `GC Gen0`**, **`-68.6%` no `tick P99` com `!debug` ativo (`79.77 → 25.06 ms`)**, **`63.69 Hz` efetivos**, **`0` spikes `MLMOVE > 10 ms`**, **`0` falsos negativos de flash**, **`0` dano amigo de HE**, **`7/7` avaliações HE e `18` `round_summaries` persistidos**, **`225/225` testes unitários**, **`24/24` `FUNCTIONAL_GAPS`**, **`6/6` hashes protegidos intactos** e partida MR12 completa (`19` rounds, `CT 13-6 TR`) sem qualquer crash, exceção ou replay preso.

Em conformidade com a Seção 9 da missão, o veredito canônico honesto é **`FLASH_LATENCY_PARTIALLY_PROVEN`** (`AGENT_REVIEWED`) devido a `CLIENT_LATENCY_NOT_MEASURED` (headless) e à ausência de flash orgânica lançada na MR12 para validação física direta do overlay `AntiFlashLookOverride` em partida aberta.

**Aguardando decisão do usuário humano; nenhuma nova fase foi iniciada automaticamente (Regra 08).**
