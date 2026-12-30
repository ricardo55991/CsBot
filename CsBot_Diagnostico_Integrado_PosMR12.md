# CsBot — Diagnóstico Integrado Pós-MR12 (`MOV-01` + `TR-02` + `PERF-10` + `X7`)

- **Veredito Canônico:** **`POST_MR12_PARTIAL`**
- **Motivo do veredito parcial (anti-ilusão / Regra `01`):** todas as correções estruturais foram implementadas, revisadas (`APPROVED`, `0 P0/P1/P2`), validadas em **`182/182` xUnit (`18` classes)**, **`14/14` Python** e **`64/64` cenários controlados CS2** (`63/64` na tentativa 1 + `PREHOMOLOGATION` `6/6` na tentativa 2 = `FLAKY_PASS_ON_RETRY`, `0` exceções). Porém, **nenhuma nova MR12 completa foi executada** (conforme instrução), e permanecem observações reais para validação orgânica futura (`hullDropBlk=True` na borda `1204->1219`, `PerceptionAndIntelService.CallsTotal` aguardando export de fim de round natural e `PERF-10` aguardando captura cliente+servidor).
- **Natureza do dado:** Fase A = `REAL` (`match_20261230_001509`); Fase E = `CONTROLLED_SERVER_SCENARIO` (sem MR12 completa).
- **Rótulo de revisão:** `AGENT_REVIEWED` (`HUMAN_HOMOLOGATED = NENHUM` | chancela do usuário pendente).
- **Parada obrigatória (Regra `08`):** nenhuma MR12 foi iniciada automaticamente; aguardando avaliação explícita do usuário.
- **Data UTC:** `2026-12-30T02:06:57.216149+00:00`

---

## 1. Integridade, Baseline e DLL Final

| Item | Valor | SHA-256 (64 hex) |
|---|---|---|
| Baseline DLL (backup Regra `06`) | `reports/melhorias_pro/melhoria_pro_v3/post_mr12_integrated/backup_rule06/CsBotManager.dll.pre_post_mr12.bak` | `0f7ef41c62e9253d77d5740b836ab5d871dca2895d7289d1c921c96855c189e2` |
| **DLL Release Final (`DEPLOY_PARITY = True`)** | `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` (`5951488` B) | `f85c803fbfe02385a9cb932f349b10414719a1f509ef6dd92f26f8913d6c2290` |
| Artefatos protegidos | **`20/20`** intactos | `reports/melhorias_pro/melhoria_pro_v3/post_mr12_integrated/baseline_manifest.json` (`4c91e60194ef54697d2cf8473d05016960b90b71c745699e07bd35a762ef4cda`) |
| Budgets congelados e `FlashSafetyPolicy` | `MaxRecoveriesPerPhase=1`, `MaxRecoveriesGlobal=2`, `MaxBodyBlockYieldTicks=38`, `StuckContinuousTicksThreshold=64`, `0.75f` | Intactos |
| Revisão independente (R2) | **`APPROVED`** (`0 P0`, `0 P1`, `0 P2`; `0` subagentes ativos) | Subagente encerrado após R2 |
| Servidores CS2 dedicados ativos | `0` | Encerramento limpo |

---

## 2. Fase A — Causas-Raiz Forenses (`match_20261230_001509`, `REAL`)

Artefato bruto: `reports/melhorias_pro/melhoria_pro_v3/post_mr12_integrated/fase_a_forensic_correlation.json` (`108101fdbe453b8c39173755c6c6ce18ad6ac723a2d63e63fedfb85cdd46df3d`).

1. **`1139->1219` (`8/8 = 100.00%` dos `B_EXECUTE` que atingiram `FINAL_APPROACH_V3`):**
   - `8/8` episódios (`R1, R2, R6, R10, R13, R14, R19, R22`) idênticos (`+36` ticks após entrar em `1139`): o bot salta no degrau (`vz=+277.5 -> +27.5`), atinge `z=-12.3` no ar, `ProjectPoint` projeta no trim elevado adjacente `area=1204` (`z=-44`, sem aresta NavMesh direta para `1219`), e `EvaluateTraversal` abortava com `OFF_ROUTE_UNRECOVERABLE` em pleno ar por ignorar `velZ`.
2. **`723->722` e `722->724` (`6` registros com `recovery_exhausted` em `R5, R9, R16, R20, R23`):**
   - Causa compartilhada dupla: (a) `ConsecutivePhysicalWallContactTicks` era zerado em `stepDisp >= 1.5 || speed2D >= 60.0` (só incrementava se `speed2D < 25.0`), então deslize tangencial contra parede nunca gravava `RecentObstacle` antes dos `64` ticks; (b) `PostRecoveryMemory` selecionava candidato na aresta sem validar `IsLineClearForSteering(tryTraceWall, tryTraceNavHull)` e marcava `usedPostRecoveryAltTarget=true`, pulando o contorno proativo de 2 segmentos (`Passo B`).
3. **`574->541` (`R9 s=9`, `R23 s=10`) e `718->719` (`R16 s=10`):**
   - **Não são falhas de navegação** (`4` registros `NOT_STUCK`, `recovery_attempt=false`): eram os parceiros saudáveis no tick do cancelamento coletivo quando o outro bot esgotou recovery em `723->722` ou `722->724`.
4. **Correlação latência × navegação:**
   - **Nenhuma relação causal demonstrada.** `8/8` falhas `1139->1219` são idênticas ao milímetro independente de spikes; nos `128` spikes recentes `>24 ms` em regime permanente, **`0/128` (`0.00%`)** têm `OnTickPluginMs >= 12 ms` (`max = 8.907 ms`) e **`128/128` (`100.00%`)** são `SERVER_TICK_SPIKE`.
   - O esgotamento de `32/32` janelas `PERF-10` em `R1..R4` ocorreu por ausência de cota por round e ausência de supressão de warmup/pausa.

---

## 3. Correções Cirúrgicas Implementadas (Multi-Mapa, Zero Budgets Alterados)

- **Fase B (`MOV-01` / `TR-02`):**
  - `src/CsBotManager/PositioningV4/PositioningV4CertifiedPortalTraversalController.cs`:
    - Validação de `IsLineClearForSteering(tryTraceWall, tryTraceNavHull)` nos candidatos de `PostRecoveryMemory` e `rejoinPass`.
    - Guarda genérica **`AIRBORNE_PORTAL_CROSSING`** restrita a `15.0 <= |velZ| <= 350.0`, `botInCorridor`, `dz <= AllowedVerticalDeltaU` (`72u`) e `dist2DToPortalEarly <= 96u`.
    - Fallback restrito de descida de trim/meio-fio adjacente **estritamente fail-closed** (`tryTraceWall != null`, `dzDown` em `(6u, 48u]`, `dist2D <= 96u`, `IsLineClearForSteering` incluindo raio de joelho `az+19u` na descida `dzSeg < -6.5f` e `tryTraceNavHull`).
  - `src/CsBotManager/PositioningV4/PositioningV4CorridorSteeringController.cs`: repasse do parâmetro opcional `botVelZ`.
  - `src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs`: repasse de `velZ`; `passTraceForStep = needProactiveTrace || !curAreaOnExpectedRoute`; exclusão de `AIRBORNE_PORTAL_CROSSING` do cache proativo; reset de `ConsecutivePhysicalWallContactTicks` em `TEMPORARY_TEAM_HOLD` e `BodyBlock (<48u)`; detecção de deslize tangencial (`fwdSpeed <= 12.0 && prevNoNavGain`, limiar `12` ticks = `187.5 ms`).
- **Fase C (`PERF-10`):**
  - `src/CsBotManager/Diagnostics/LatencyAlertCorrelationBuffer.cs`: preservados `RingCapacity=1024` e `MaxWindowsPerMatch=32`; adicionados `ReservedManualWindows=8`, `MaxAutoWindowsPerMatch=24` e `MaxAutoWindowsPerRound=1`; `SerializeWindow` movido para a thread de fundo `DrainLoop` (zero alocação JSON em `OnTick`); `_lastAutoTriggerMs` protegido por `lock (_ringGate)`.
  - `src/CsBotManager/CsBotManagerPlugin.cs`: `isWarmupNow = IsEngineWarmup()` cacheado uma única vez por tick e `allowAutoTrigger: !isWarmupNow && !_isGameManuallyPaused`.
  - `src/CsBotManager/BotLocomotionDriver.cs`: span `LatencyComponentId.PerceptionAndIntelService` envolvendo `CombatThreatDetector.FindImmediateThreat(...)`.
- **Fase D (`X7` — zero alteração da lógica de armas):**
  - `src/CsBotManager/Utility/UtilityTaskContracts.cs` e `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs`: `PreThrowCancelWeaponAuditRecord` com `TicksToFirearmEquipped` separado de `TicksToFirearmReady`; `WeaponRestored = true` e `CANCELLED_FIREARM_CONFIRMED` somente quando `snap.IsFirearm && snap.DeployReady` (timeout equipado sem deploy → `CANCELLED_EQUIPPED_NOT_DEPLOYED`); `TryReadWeaponEquipSnapshot(..., isCombatEmergency)` fiel à categoria de cancelamento; exclusão de `taser`/`healthshot`/`shield`; cópia iterada fora de `lock (_gate)`.

---

## 4. Resultados de Testes e Regressões (Sem MR12 Completa)

### 4.1 Unitários e Python
- **Build Release (`CsBotManager` + `CsBotManager.Tests`):** `0` erros.
- **xUnit (`18` classes, incluindo `PostMr12IntegratedClosureTests`):** **`182/182 PASS` (`100.00%`)**.
- **Python (`test_perf10_latency_correlator.py` + `test_mlmove_audit_parser.py`):** **`14/14 PASS` (`100.00%`)**.

### 4.2 Matriz Controlada CS2 (`8` suítes, boots isolados, `0` exceções)

| Suíte | Tentativa 1 | Tentativa 2 | Status Final | Artefato / SHA-256 |
|---|---|---|---|---|
| `BLOCK1_MOV01_SUITE` | `6/6` | `N/A` | **`PASS`** (`B1_M3_AIRBORNE_1139_1219_REAL` incluído) | `block1_mov01_suite_report.json` (`54b43b95f4b255e09110f1b192899806250cf8ee3f9c850e3848a303519afb64`) |
| `BLOCK2_TR02_SUITE` | `5/5` | `N/A` | **`PASS`** | `block2_tr02_suite_report.json` (`585beb7bd0446156566fa20434e2507a39aeab3051b8f97335ea46ac63738a34`) |
| `P1_TR04_MOV01_SUITE` | `6/6` | `N/A` | **`PASS`** | `p1_tr04_mov01_suite_report.json` (`86d6c5d5e6b31d514f3d41745064a91c7036a2f95690aa668dd5bb61ba095840`) |
| `FUNCTIONAL_GAPS` | `24/24` | `N/A` | **`PASS`** (`X7`: `weapon_ak47`, `settleMs=0`) | `functional_gaps_report.json` (`05281ba2fcf2205067ff487f787b999fccb1706ec2d64bad744098161895116f`) |
| `BLOCK4_UTILITY_SUITE` | `8/8` | `N/A` | **`PASS`** | `block4_utility_suite_report.json` (`a108968ceeec768afcff3bb18d59530434d012022a153be006d6d98e1b4d9f10`) |
| `PREHOMOLOGATION_RESIDUAL_SUITE` | `5/6` | `6/6` | **`FLAKY_PASS_ON_RETRY`** (`PH_UTL01_WallObstruction`: `EnemyVisibleBeforeThrow` em `a1`) | `prehomologation_residual_suite_report_a2.json` (`a5215cca961281b3caec01977d062b0c2e601b594b608e3e16158fe936192917`) |
| `BLOCK3_CT01_SUITE` | `5/5` | `N/A` | **`PASS`** | `block3_ct01_suite_report.json` (`45fc2a2f201edaa235e2c4bddebf116c80e7a4095cb2faa044321569d4891481`) |
| `WAVE4_FLASH_SUITE` | `4/4` | `N/A` | **`PASS`** | `wave4_flash_suite_report.json` (`0ebda06e0379d909c6734d6197d118a6f6fe8450d597253565e33072a916a314`) |
| **Total** | **`63/64` (`98.44%`)** | **`64/64` (`100.00%`)** | `7` `PASS` + `1` `FLAKY_PASS_ON_RETRY` | `post_mr12_matrix_summary.json` (`8e71a78ec406adc64ec455fd0397a8d74994b022db1b4d558221980e3006310a`) |

### 4.3 Perfil de Performance Controlado vs Baseline (`PERF-10`)
- Fonte controlada nova DLL: `reports/melhorias_pro/melhoria_pro_v3/post_mr12_integrated/controlled_latency_profile.json` (`695` amostras reais do servidor em `perf10_controlled_sample_windows.jsonl`, `f129db97a3d01ab54f326febf756d995b67f4aa1a3d19c7413641fb8d2ee14f2`):
  - `tick_dt_ms`: `p50=15.552 ms`, `p95=16.336 ms`, `p99=41.04 ms`, `max=932.279 ms` (vs baseline MR12 `p50=15.096 ms`, `p95=27.143 ms`, `p99=31.863 ms`, `max=638.763 ms` — cenários controlados têm menos combate simultâneo, não comparável diretamente a MR12 orgânica).
  - `OnTick_Total`: `p50=0.602 ms`, `p95=4.947 ms`, `p99=17.181 ms`, `max=628.616 ms`.
  - `MovementArbitrator`: `p99=1.96 ms` | `Locomotion`: `p99=6.787 ms` | `MLMOVE`: `p99=3.348 ms`.
  - **`PerceptionAndIntelService`:** instrumentado e aprovado na revisão R2; `CallsTotal` em arquivo de exportação de fim de round é **`N/A` nesta execução controlada** (pois os boots de cenário encerram no `done.flag` antes de `OnRoundEnd`, exportando `0` ticks acumulados).

---

## 5. Pendências e Observações Honestas Preservadas

1. **Validação orgânica pendente (sem MR12 executada):** comprovar em próxima MR12 autorizada: queda real das `8/8` falhas `1139->1219` e das `5` `V4_RECOVERY_BUDGET_EXHAUSTED`, taxa `plans_completed` de TR V4, cobertura `PERF-10` em `R1..R24`, `PerceptionAndIntelService.CallsTotal > 0` em `csbot_component_latency_audit.json`, e `PreThrowCancelWeaponAudit` populado em cancelamentos pré-throw reais (`X7`).
2. **Observação física em `B1_M3_AIRBORNE_1139_1219_REAL`:** no drop estático `1204->1219`, `wallDropBlk=False` e **`hullDropBlk=True`**. Como `AIRBORNE_PORTAL_CROSSING` mantém o bot avançando no ar para `1219`, a validação orgânica deve confirmar que o bot pousa em `1219` sem cair em `OFF_ROUTE_OVERSHOOT_REJOIN` contra a quina do trim.
3. **Notas `P3` não-bloqueantes da revisão R2:** finalizar `"OBSERVING_EQUIPPED_DEPLOYING"` em `ResetForRound`, usar `SetCancelContinuityStatusIfEligible` nesse ramo, restaurar valor anterior de `_lastAutoTriggerMs` em caso de falha concorrente, e resíduos pré-existentes de portabilidade (`ARC-02`, defaults Mirage, `caminho absoluto de debug_logs em `CsBotManagerPlugin.cs``).
4. **Resíduos históricos preservados:** `FLAKY_PASS_ON_RETRY` de `PH_UTL01_WallObstruction` (`a1`), `x7_rep_03` (`500 ms` histórico), `B4_08` controlado (`6/10` histórico), `UTL-01/02` (`0` flashes orgânicas na MR12, `1` smoke `R21` não atribuída), `PERF-10` (`AWAITING_CLIENT_CAPTURE`), e os `19` requisitos originais do tracker.
5. **Chancela do usuário:** pendente (`HUMAN_HOMOLOGATED = NENHUM`). **Parada obrigatória (Regra `08`)** — nenhuma MR12 foi iniciada automaticamente.
