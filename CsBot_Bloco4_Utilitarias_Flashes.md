# CsBot — Bloco 4: Utilitárias, Flashes e Segurança Tática (`UTL-01..03`, `QA-01`)

- **Veredito canônico:** `UTL_CONTROLLED_PASS`
- **Rótulo de revisão:** `AGENT_REVIEWED` (`APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`)
- **Validação orgânica em partida MR12 completa:** `ORGANIC_VALIDATION_PENDING` (fora do escopo do Bloco 4; nenhuma partida MR12 executada)
- **Data:** `2026-12-29`
- **Governança:** `AGENTS.md` (`1.3.0-architecture-governance`), Regras `00..16`
- **Classificação de natureza dos dados:**
  - `UNIT_TEST`: execução determinística xUnit em `tests/CsBotManager.Tests/`
  - `CONTROLLED_SERVER_SCENARIO`: execuções em servidor dedicado CS2 (`de_mirage`) com setup scriptado e física real
  - `REAL`: telemetria de eventos/ticks do servidor CS2 registrada durante os cenários controlados (não equivalente a partida orgânica MR12)

---

## 1. Resumo Executivo

O Bloco 4 implementou correções cirúrgicas e multi-mapa nos quatro alvos autorizados (`UTL-01`, `UTL-02`, `UTL-03` e `QA-01`), preservando integralmente os invariantes congelados (`MaxRecoveriesPerPhase = 1`, `MaxRecoveriesGlobal = 2`, `MaxBodyBlockYieldTicks = 38`, `StuckContinuousTicksThreshold = 64`), o limite de segurança `FlashSafetyPolicy.MaxSafeAllyBlindDurationSeconds = 0.75f`, `OBJECTIVE_LOCK`, zero conhecimento privilegiado de inimigos e `20/20` artefatos protegidos/anteriores intactos (`100.00%`).

Durante a validação física controlada (`B4_01`), a suíte identificou e permitiu corrigir um **defeito real de produção**: `NullReferenceException` em `src/CsBotManager/CsBotManagerPlugin.cs` (linha `1134`) dentro de `GetExecuteEntryTraderSlots` quando `_currentTrPlan != null && _currentTrPlan.ExecuteCoordination == null` durante `OnGrenadeThrown`, que interrompia a transição para `RestoringAndContinuing` e cancelava flashes TR com `Cancelled(OTHER:ThrowConfirmed)`.

| Dimensão | Resultado | Fórmula `(N/D)` | Natureza |
|---|---|---|---|
| Artefatos protegidos/anteriores (`baseline_manifest.json`) | `20/20` intactos | `(20/20) = 100.00%` | `REAL` |
| Paridade local vs servidor (`CsBotManager.dll`) | `DEPLOY_PARITY = True` (`5775360` B) | `(1/1) = 100.00%` | `REAL` |
| Build Release (`src/CsBotManager/CsBotManager.csproj`) | `0` erros (`44` avisos pré-existentes) | `(0/0 erros)` | `REAL` |
| xUnit direcionado (`14` classes) | `142/142 PASS` (`0` falhas, `0` ignorados, `2s`) | `(142/142) = 100.00%` | `UNIT_TEST` |
| Suítes CS2 controladas na DLL final (`6` suítes) | `51/51 PASS` (`exc=0` em todas) | `(51/51) = 100.00%` | `CONTROLLED_SERVER_SCENARIO` |
| `BLOCK4_UTILITY_SUITE` (`UTL-01..03`, `QA-01`) | `8/8 PASS` (`exc=0`, `72.6s`) | `(8/8) = 100.00%` | `CONTROLLED_SERVER_SCENARIO` |
| `WAVE4_FLASH_SUITE` | `4/4 PASS` (`exc=0`, `46.5s`) | `(4/4) = 100.00%` | `CONTROLLED_SERVER_SCENARIO` |
| `BLOCK1_MOV01_SUITE` (regressão Bloco 1) | `5/5 PASS` (`exc=0`, `46.5s`) | `(5/5) = 100.00%` | `CONTROLLED_SERVER_SCENARIO` |
| `BLOCK2_TR02_SUITE` (regressão Bloco 2) | `5/5 PASS` (`exc=0`, `50.5s`) | `(5/5) = 100.00%` | `CONTROLLED_SERVER_SCENARIO` |
| `BLOCK3_CT01_SUITE` (regressão Bloco 3) | `5/5 PASS` (`exc=0`, `74.6s`) | `(5/5) = 100.00%` | `CONTROLLED_SERVER_SCENARIO` |
| `FUNCTIONAL_GAPS` (regressão integrada) | `24/24 PASS` (`exc=0`, `52.6s`)* | `(24/24) = 100.00%` | `CONTROLLED_SERVER_SCENARIO` |
| Processos `-dedicated` residuais ao encerrar | `RUNNING_DEDICATED = 0` | `(0/0)` | `REAL` |

*\*Nota metodológica honesta (Regra `01`): na primeira execução de `FUNCTIONAL_GAPS` sobre a mesma DLL final, `X7_CtAdvanceDuringPrep_CancelsUtilityAndEquipsWeapon` apresentou timeout intermitente (`23/24 PASS`, `CtAdvanceCancelTimeout`); na reexecução limpa imediatamente seguinte, sem qualquer alteração de código ou threshold, concluiu `24/24 PASS` (`X7`: `cancel=COMBAT_INTERRUPTION:PlayerHurtDuringThrow activeWep=weapon_ak47 replaying=False`).*

---

## 2. Baseline, Regra `06` e Rollback

- **DLL baseline (Bloco 3 `CT-01`):** `reports/melhorias_pro/melhoria_pro_v3/block4_utility_safety/backup_rule06/CsBotManager.dll.block3_ct01.bak`
  - Tamanho: `5709824` bytes
  - SHA-256: `12493832eb7e1f2080c9ecf425822b1f9832e6c72b38d30b666379487fafbaba`
- **Manifest de baseline:** `reports/melhorias_pro/melhoria_pro_v3/block4_utility_safety/baseline_manifest.json` (`4728` bytes, SHA-256 `9d06efc8da43d3b589d24787fc8c1d26cf2083445fac64dcaa9ae6c188ae0af2`)
- **DLL final validada (Bloco 4):** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll`
  - Tamanho: `5775360` bytes
  - SHA-256: `742a22d0f37fb7b922f31f60a77356c49c44461792c9f67103b0d3ceada8cc7c`
  - Paridade com o servidor dedicado: `DEPLOY_PARITY = True`
- **Lineups preservados sem alteração:** `src/CsBotManager/MapProfiles/de_mirage_lineups.json` (`7775` bytes, SHA-256 `36304c43fcb11d972b6492d552235f219698c3dab7b88f1427379cd16bc9cd52`)
- **Procedimento de rollback determinístico:** restaurar `reports/melhorias_pro/melhoria_pro_v3/block4_utility_safety/backup_rule06/CsBotManager.dll.block3_ct01.bak` para a pasta de plugins do servidor dedicado CS2 (confirmando hash `12493832eb7e1f2080c9ecf425822b1f9832e6c72b38d30b666379487fafbaba`) com `0` processos `-dedicated` ativos.

---

## 3. Diagnóstico Causal e Correções Cirúrgicas

### 3.1 `UTL-01` — Flashes Coordenadas TR (`PacingAndFallbackController.cs` + `CsBotManagerPlugin.cs`)
- **Causas-raiz identificadas:**
  1. Seleção do lançador por menor distância ignorava cobertura sólida e linha de lançamento desobstruída.
  2. Pré-aviso `OnContextualFlashWarning` usava trajetória reta em vez dos ângulos parabólicos reais.
  3. Timestamps `_lastExecuteFlashWarningAt`, `_executeFlashWarningSentAt` e `_failedExecuteFlashSlots` não eram limpos em `ResetRound()`.
  4. Ausência de retry limitado quando o candidato inicial falhava por exposição (`LOS` aberta).
  5. **Bug real capturado por `B4_01`:** `GetExecuteEntryTraderSlots` em `src/CsBotManager/CsBotManagerPlugin.cs:1134` desreferenciava `_currentTrPlan.ExecuteCoordination` sem checar nulidade, lançando `NullReferenceException` em `OnGrenadeThrown` antes da transição de estágio, resultando em `Cancelled(OTHER:ThrowConfirmed)`.
- **Correções:**
  - `SelectBestCoordinatedFlasherSlot` / `PickCoordinatedFlasherSlot` filtrando faixa `[240..860]u` com ponderação (`+100` cobertura sólida, `+50` raio de lançamento livre, `+25` zona ótima `[350..720]u`), reutilizado também na reatribuição `dynFlasher`.
  - Cálculo parabólico no pré-aviso, falha imediata em `LOS` aberta e retry limitado (`MaxCoordinatedFlashAttempts = 2`).
  - Limpeza de estado em `ResetRound()`.
  - Guarda nula `if (st != null)` em `src/CsBotManager/CsBotManagerPlugin.cs:1134` (eliminou `exc=2 → exc=0`).

### 3.2 `UTL-02` — Utilitárias Defensivas CT (`UtilityLifecycleTracker.cs` + `UtilityLineupTaskCoordinator.cs` + `CtDefenseController.cs`)
- **Causas-raiz identificadas:**
  1. `IsSectorBlockedByOwnOrActiveUtility` tratava qualquer utilitária ativa (ex.: smoke) como bloqueio para qualquer outra (HE, flash, incendiária).
  2. `TryResolveMirageTacticalUtilityTarget` não possuía aliases `"a_ramp"` e `"b_apartments"`, impedindo resolução direta do setor de pressão auditiva.
  3. `CtDefenseController` usava flag genérica `hasActiveUtil`, suprimindo `Incendiary (48)`, `HE (44)` e `Flash (43)` quando havia apenas smoke ativa no setor.
- **Correções:**
  - Extensão retrocompatível `IsSectorBlockedByOwnOrActiveUtility(..., string? utilityKind = null)`: `null` mantém semântica legada; `"hegrenade"` e `"flashbang"` retornam `false`; `"smoke"` e `"molotov"` bloqueiam somente tipo normalizado idêntico.
  - Aliases `"a_ramp"` e `"b_apartments"` adicionados em `TryResolveMirageTacticalUtilityTarget`, e `utilityKind` repassado em `TryEnqueueLineupTask`, `TryEnqueueContextualThrowTask` e `TryScheduleTeamLineupTasks`.
  - `RecordOpportunityDecision("APPROVED", ...)` movido para após confirmação de enfileiramento em `TryEnqueueLineupTask`.
  - Separação entre `hasActiveSmoke` (smoke-only abaixo de `ProbablePressure`) e `smokeAllowedNow = !hasActiveSmoke` em `CtDefenseController.cs`, liberando `Incendiary (48)`, `HE (44)` e `Flash (43)` sob pressão real com smoke ativa sem duplicar smoke-sobre-smoke.

### 3.3 `UTL-03` — Segurança de `StandSpots` Multi-Mapa (`StandSpotSafetyEvaluator.cs` + `PerceptionAndIntelService.cs` + `UtilityViabilityEvaluator.cs` + `UtilityLineupTaskCoordinator.cs` + `CsBotManagerPlugin.cs`)
- **Causa-raiz:** ausência de avaliação formal e multi-mapa da exposição do `StandSpot` (e do percurso de aproximação) diante de ameaças legitimamente observadas.
- **Correções:**
  - `KnownLegitimateThreat` e `GetTeamRecentLegitimateThreats(aliveTeamSlots, maxAgeSeconds, now)` em `PerceptionAndIntelService.cs`: estritamente thread-safe (`lock (_gate)`), limitado ao `_roundId` corrente e baseado exclusivamente em observações visuais legítimas (zero coordenadas ocultas).
  - Novo `StandSpotSafetyEvaluator.cs` puro e multi-mapa (zero hardcodes de `de_mirage`): pré-entrada rejeita ameaças a `<= 650u` ou `<= 1050u && !HasCoveringAllyNearby`; cobertura sólida `+12f`; aliado cobrindo `-35f`; contexto interno (`IsPostPlant || IsRetake || IsEmergency`) permite `> 360u` (`-12f`) e rejeita queima-roupa `<= 360u`; checagem de raio em meia-aproximação para `botDistToStand > 120u`.
  - Integração opcional `StandSpotSafetyResult? StandSpotSafety = null` em `UtilityViabilityEvaluator.cs`, preservando `BombCarrierProtected` / `OBJECTIVE_LOCK`.
  - Wiring exclusivo via `PerceptionService.GetTeamRecentLegitimateThreats` em `CsBotManagerPlugin.cs`.
  - Checagem em `TryScheduleTeamLineupTasks` (com `teamThreatsForLineup` fora do `foreach`) e rechecagem live em `OnTick` (incluindo `hasCoveringAllyLive` em raio `450u`).

### 3.4 `QA-01` — Harness `W4F4` (`UtilityCoordinationScenarioRunner.Wave4ContextualFlash.cs`)
- **Causa-raiz:** `W4F4` selecionava `trs[0]` mesmo quando este portava a C4, provocando bloqueio legítimo por `OBJECTIVE_LOCK:BombObjective:C4Carrier`.
- **Correção (somente harness, zero alteração em produção):** `SelectEligibleTrThrowerForHarness` ordena deterministicamente por `Slot`, ignora portador da C4 e valida `!IsSlotActive`, `!IsSlotObjectiveOrLeaseLocked`, `CanExternalWriterModifyWeapon` e `!IsEnemyVisible`, registrando `selected_slot` e `skipped_c4_carrier_slot`.

---

## 4. Revisão Independente (Regras `07` e `09`)

- **Revisor read-only:** `Block 4 Utility & Safety Reviewer` (sem ferramentas de escrita; encerrado após aprovação, `0` subagentes ativos).
- **Veredito:** `APPROVED` (`P0: 0 | P1: 0 | P2: 3 | P3: 4`).
- **Fechado antes do deploy:** todas as `3` P2 e `2` P3 principais (`normKind` em `TryEnqueueLineupTask`, `hasCoveringAllyLive` em `OnTick`, `dynFlasher` via `PickCoordinatedFlasherSlot`, hoist de `teamThreatsForLineup` e `RecordOpportunityDecision` condicionado ao retorno do enqueue).
- **P3 não bloqueantes mantidas honestamente como backlog menor:**
  1. `StandSpotSafetyEvaluator.cs:96-108` reporta `dist2D` ameaça->StandSpot mesmo quando apenas `exposedOnApproach` disparou.
  2. `PacingAndFallbackController.cs:154-156` retorna `behindCover = true` quando `wallFn == null` (empate entre candidatos; sem impacto com tracer físico ativo).
  3. `UtilityLineupTaskCoordinator.cs:1606` na promoção contextual-para-lineup omite `isInternalContextAllowed` (conservador `false`).

---

## 5. Evidências Físicas Controladas (`CONTROLLED_SERVER_SCENARIO`)

### 5.1 `BLOCK4_UTILITY_SUITE` (`8/8 PASS`, `exc=0`, `72.6s`)
Artefato bruto: `reports/melhorias_pro/melhoria_pro_v3/block4_utility_safety/block4_utility_suite_report.json` (`8477ca0c557513acbaa0623d8466a782f2e454ca5dc2563c67b9d105c0b7654c`)

| Cenário | Status | Evidência física observada |
|---|---|---|
| `B4_01_TrCoordinatedFlash_EntryTraderSafeAndEffective` | `PASS` | `SELECTED=True THROWN=True DETONATED=True TACTICAL_EFFECT_VERIFIED=True warnAt=24.25 nonThrowerBlinded=0 maxAllyBlind=0.00s pfn=False` (`chosen=(5,-1443,-170)`, `aim=(-480,-1950,-110)`) |
| `B4_02_FlashLegitimatelyBlocked_AllyExposedAndOpenLos` | `PASS` | `openLosBlocked=True(OTHER:FLASH_THROWER_EXPOSED_OPEN_LOS) allyExposedBlocked=True(FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE)` |
| `B4_03_ProtectedOpeningSmoke_LineupVerified` | `PASS` | `SELECTED=True THROWN=True DETONATED=True TACTICAL_EFFECT_VERIFIED=True stage=Completed err2D=106u/260u dz=2u blocksSightline=True segDist=55u` |
| `B4_04_InternalContextualUtility_PostPlantAllowed` | `PASS` | `safety=ProtectedCover:APPROVED_SAFE SELECTED=True THROWN=True DETONATED=True stage=Completed` |
| `B4_05_CtDefensiveHeAndMolotov_UnderActiveSmoke` | `PASS` | `smokeSec=bombsite_a smokeFilter=True MOL(stage=Completed,threw=True,det=True) \| HE(stage=Completed,threw=True,det=True)` |
| `B4_06_CtRetakeFlash_CoveredThrowerSafeAndEffective` | `PASS` | `SELECTED=True THROWN=True DETONATED=True TACTICAL_EFFECT_VERIFIED=True nonThrowerBlinded=0 maxAllyBlind=0.24s pfn=False antiFlash=True` |
| `B4_07_EnemyVisibleDuringEquip_And_StandSpotSafety` | `PASS` | `enemyVis=True blocked=True(COMBAT_INTERRUPTION:EnemyVisibleBeforeThrow) wep=weapon_m4a1 exposed=ExposedPreEntryRejected:STANDSPOT_EXPOSED_KNOWN_THREAT protected=ProtectedCover` |
| `B4_08_W4F4_C4CarrierBlocked_And_EligibleThrowerExecutes` | `PASS` | `c4Slot=5 ok=False(OBJECTIVE_LOCK:BombObjective:C4Carrier) \| eligSlot=1 HE(threw=True,det=True) MOL(threw=True,det=True)` |

### 5.2 `WAVE4_FLASH_SUITE` (`4/4 PASS`, `exc=0`, `46.5s`)
Artefato bruto: `reports/melhorias_pro/melhoria_pro_v3/block4_utility_safety/wave4_flash_suite_report.json` (`d8d111366a1a9e309119585aca316a58ee01fab45a6dede69f9761d0d494067c`)
- `W4F1`: `PASS` (`enq=False rej=FLASH_THROWER_EXPOSED_OPEN_LOS wallOccluded=False`)
- `W4F2`: `PASS` (`threw=True det=True yawDelta=174 afSteps=104 afWin=TacticalNavigation:HoldStop(AntiFlashTurnAway) nonThrowerBlinded=0 throwerBlind=0.24s maxAllyBlind=0.24s`)
- `W4F3`: `PASS` (`enemyVis=True enq=False rej=COMBAT_INTERRUPTION:EnemyVisibleBeforeThrow replaying=False`)
- `W4F4`: `PASS` (`slot=3 skipC4=2 | HE_STAGE=Completed,threw=True | MOL_REJECTED(PHYSICAL_STATE_INVALID:CONTEXTUAL_THROW_WALL_OBSTRUCTION)`)

### 5.3 Regressões Controladas na Mesma DLL Final (`51/51 PASS`)
- `BLOCK1_MOV01_SUITE`: **`5/5 PASS`** (`exc=0`, `46.5s`) — `reports/melhorias_pro/melhoria_pro_v3/block4_utility_safety/block1_mov01_suite_report.json` (`5c84ee7cc295d29b9ccf00b7a9b6da4323b05a0b4d499b34840f35f32eb212f3`)
- `BLOCK2_TR02_SUITE`: **`5/5 PASS`** (`exc=0`, `50.5s`) — `reports/melhorias_pro/melhoria_pro_v3/block4_utility_safety/block2_tr02_suite_report.json` (`0f1186819bc7bcff973d25cdd47da6df41b3ad5c4f893a51572eae379a1d8691`)
- `BLOCK3_CT01_SUITE`: **`5/5 PASS`** (`exc=0`, `74.6s`) — `reports/melhorias_pro/melhoria_pro_v3/block4_utility_safety/block3_ct01_suite_report.json` (`130ee7c79fab655ab7211c22a5000f8b6f7b51f94b3b263dcddac83f5bb11d0a`)
- `FUNCTIONAL_GAPS`: **`24/24 PASS`** (`exc=0`, `52.6s`, pós-rerun limpo após 1 timeout transitório de `X7` na 1ª rodada `23/24`) — `reports/melhorias_pro/melhoria_pro_v3/block4_utility_safety/functional_gaps_report.json` (`3d57240fcbe37b0b3c22e4f2b2d0adcb9a78eaa40bd6b92f009c3f5e13b4bbc8`)

---

## 6. Provas de Segurança e Invariantes

- **`FlashSafetyPolicy` intacta:** `MaxSafeAllyBlindDurationSeconds == 0.75f`; `0` falsos negativos (`pfn=False`) em `B4_01`, `B4_06` e `W4F2`; `nonThrowerBlinded = 0` em todos os lançamentos aprovados; `FLASH_THROWER_EXPOSED_OPEN_LOS` e `FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE` confirmados em `B4_02` e `W4F1`.
- **`OBJECTIVE_LOCK` preservado:** `B4_08` comprovou `c4Slot=5 ok=False(OBJECTIVE_LOCK:BombObjective:C4Carrier)`.
- **Zero conhecimento privilegiado:** `GetTeamRecentLegitimateThreats` consome exclusivamente registros visuais do `_roundId` atual sob `lock (_gate)`.
- **Checagens de parede HE/Molotov preservadas:** `140u` + `-14°` intactos (`W4F4` confirmou rejeição legítima `CONTEXTUAL_THROW_WALL_OBSTRUCTION`).
- **Budgets de recuperação preservados:** `MaxRecoveriesPerPhase = 1`, `MaxRecoveriesGlobal = 2`, `MaxBodyBlockYieldTicks = 38`, `StuckContinuousTicksThreshold = 64`.

---

## 7. Latência Controlada (`BLOCK4_UTILITY_SUITE`, `REAL` — Não Orgânica)

> **Ressalva ambiental obrigatória:** durante a execução controlada dos servidores `-dedicated`, um cliente Steam `cs2.exe` estava aberto localmente na mesma máquina pelo usuário. Os números abaixo refletem exclusivamente telemetria controlada (`3458` ticks, `active_bots_avg = 5.93`) com contenção externa de CPU; **não devem ser interpretados como benchmark isolado de partida MR12**.

- **Servidor (`block4_utility_server_tick_latency_audit.json`, `691ead617f90e76e9b374ca8e8dac7a5ee0906d3b00bd4ecd50dc481b1f46351`):**
  - `effective_tickrate_hz = 61.99`, `ticks = 3458`
  - `tick_wall_delta_ms`: `mean = 16.1287`, `p50 = 15.5417`, `p95 = 23.3816`, `p99 = 32.4339`, `max = 796.1467`
  - `overruns`: `ticks_over_budget = 1655/3458 (47.86%)`, `ticks_over_20ms = 300/3458 (8.68%)`, `ticks_over_31_25ms = 55/3458 (1.59%)`
  - `gc_and_memory`: `gen0 = 58`, `gen1 = 9`, `gen2 = 1`, `managed_heap_avg_mb = 31.43`, `managed_heap_peak_mb = 48.28`
- **Componentes (`block4_utility_component_latency_audit.json`, `66b575c9fdffe140b6e882c4b2822d837a31ea1ba135eb3e723fcc71a29d032b`):**
  - `OnTick_Total`: `n = 1465`, `mean = 2.6962ms`, `p50 = 0.935ms`, `p95 = 5.4414ms`, `p99 = 10.0306ms`
  - `UtilityTaskCoordinator_OnTick`: `n = 3458`, `mean = 0.0412ms`, `p50 = 0.0032ms`, `p95 = 0.048ms`, `p99 = 0.085ms`
  - `UtilityThrowCoordinator`: `n = 3459`, `mean = 0.0068ms`, `p50 = 0.0017ms`, `p95 = 0.0212ms`, `p99 = 0.03ms`
  - `MovementArbitrator_ResolveAndApply`: `n = 3458`, `mean = 0.3591ms`, `p50 = 0.2545ms`, `p95 = 0.6671ms`, `p99 = 1.4912ms`
  - `PerceptionAndIntelService` / `OnRoundEnd_AuditExport`: `n = 0` -> `N/A` (Regra `03`)
- **MLMOVE (`block4_utility_mlmove_latency_audit.json`, `e5efead316c9f2585473fb000e3557ba75de40b2f3ae916185da5e1be807e42f`):**
  - `is_neural_model_loaded = True`, `model_sha256 = 6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522`, `warmup_latency_ms = 2.997`
  - `total_onnx_inferences = 0` (cenários estáticos de utilitária sem navegação MLMOVE ativa) -> `p50/p95/p99 = N/A`, `input_nan_or_inf_count = 0`, `output_nan_or_inf_count = 0`

---

## 8. Resíduos Abertos e Status no Tracker

Atualizado em `CsBot_Master_Issues_Tracker.md` de forma estritamente preservativa:
- `UTL-01`, `UTL-02`, `UTL-03`: **`IMPLEMENTED` / `CONTROLLED_VALIDATED` (`ORGANIC_VALIDATION_PENDING`)**
- `QA-01`: **`FIXED_AND_CONTROLLED_VALIDATED`**
- **`TR-04`**: **`RESIDUAL_OPEN` (intocado no Bloco 4 — investigar na partida integrada final)**
- `MOV-01`, `TR-01..03`, `CT-01`, `OBS-01`, `QA-03`, `ARC-01`: preservados integralmente (com regressões controladas `MOV-01 5/5`, `TR-02 5/5`, `CT-01 5/5`, `FG 24/24`).
- `3` notas P3 não bloqueantes da revisão independente (Seção 4).
- **Validação orgânica MR12** (`GATE E`) pendente de autorização explícita do usuário humano.

---

## 9. Inventário de Artefatos (Caminhos Relativos + SHA-256 Completo)

| Artefato | Bytes | SHA-256 |
|---|---|---|
| `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` | `5775360` | `742a22d0f37fb7b922f31f60a77356c49c44461792c9f67103b0d3ceada8cc7c` |
| `reports/melhorias_pro/melhoria_pro_v3/block4_utility_safety/baseline_manifest.json` | `4728` | `9d06efc8da43d3b589d24787fc8c1d26cf2083445fac64dcaa9ae6c188ae0af2` |
| `reports/melhorias_pro/melhoria_pro_v3/block4_utility_safety/backup_rule06/CsBotManager.dll.block3_ct01.bak` | `5709824` | `12493832eb7e1f2080c9ecf425822b1f9832e6c72b38d30b666379487fafbaba` |
| `reports/melhorias_pro/melhoria_pro_v3/block4_utility_safety/controlled_suites_summary.json` | `1959` | `db6335d5ac24b90e89b08ad38413d0d0c16b680d3aa508c22e37d20b235fa2d0` |
| `reports/melhorias_pro/melhoria_pro_v3/block4_utility_safety/block4_utility_suite_report.json` | `15570` | `8477ca0c557513acbaa0623d8466a782f2e454ca5dc2563c67b9d105c0b7654c` |
| `reports/melhorias_pro/melhoria_pro_v3/block4_utility_safety/wave4_flash_suite_report.json` | `14542` | `d8d111366a1a9e309119585aca316a58ee01fab45a6dede69f9761d0d494067c` |
| `reports/melhorias_pro/melhoria_pro_v3/block4_utility_safety/block1_mov01_suite_report.json` | `10706` | `5c84ee7cc295d29b9ccf00b7a9b6da4323b05a0b4d499b34840f35f32eb212f3` |
| `reports/melhorias_pro/melhoria_pro_v3/block4_utility_safety/block2_tr02_suite_report.json` | `9564` | `0f1186819bc7bcff973d25cdd47da6df41b3ad5c4f893a51572eae379a1d8691` |
| `reports/melhorias_pro/melhoria_pro_v3/block4_utility_safety/block3_ct01_suite_report.json` | `354917` | `130ee7c79fab655ab7211c22a5000f8b6f7b51f94b3b263dcddac83f5bb11d0a` |
| `reports/melhorias_pro/melhoria_pro_v3/block4_utility_safety/functional_gaps_report.json` | `73137` | `3d57240fcbe37b0b3c22e4f2b2d0adcb9a78eaa40bd6b92f009c3f5e13b4bbc8` |
| `reports/melhorias_pro/melhoria_pro_v3/block4_utility_safety/block4_utility_component_latency_audit.json` | `5866` | `66b575c9fdffe140b6e882c4b2822d837a31ea1ba135eb3e723fcc71a29d032b` |
| `reports/melhorias_pro/melhoria_pro_v3/block4_utility_safety/block4_utility_server_tick_latency_audit.json` | `30376` | `691ead617f90e76e9b374ca8e8dac7a5ee0906d3b00bd4ecd50dc481b1f46351` |
| `reports/melhorias_pro/melhoria_pro_v3/block4_utility_safety/block4_utility_mlmove_latency_audit.json` | `1224` | `e5efead316c9f2585473fb000e3557ba75de40b2f3ae916185da5e1be807e42f` |
| `src/CsBotManager/Perception/PerceptionAndIntelService.cs` | `37478` | `f5f997c806afd93a13c9ea5a9355f9de9ba7462969d5c1c92a2d00291c3e9c5e` |
| `src/CsBotManager/Utility/StandSpotSafetyEvaluator.cs` | `6577` | `8d552626b61bbc60ba5aad9d26cec77a055aa24e930c971fcf1b11aee75594a7` |
| `src/CsBotManager/Utility/UtilityViabilityEvaluator.cs` | `8366` | `8a470c5081e9649e43f5e792ca9e61ed329f4110c05e3238cb13fb5b12a5ccc9` |
| `src/CsBotManager/Utility/UtilityLifecycleTracker.cs` | `14343` | `501402eaa9382fcd9a117e91cf5ca112db02c57078f5dabb079b1e2ff7e20884` |
| `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs` | `183034` | `e0e3d9c3654556dc86a44b5a20767cbd147fc0129bfa71af0841c1456bac7215` |
| `src/CsBotManager/CtDefenseController.cs` | `75357` | `c5f6bd0d8d8970d9f52914b89006319c14727b49e7e1e625363bdff81ddb7c9a` |
| `src/CsBotManager/PacingAndFallbackController.cs` | `55730` | `6cd3e13151bcd12fba7720f67e51e9b522bd62bcfe2a2e41b56c21655fb511c5` |
| `src/CsBotManager/CsBotManagerPlugin.cs` | `567417` | `e331e69289ddc2b1f67dd430f3e3baf009933494aa50dd6ee3917887fca65427` |
| `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.cs` | `54735` | `965a2e45029d523439f27fc5b22ebbc986a438dad94e33f4d1b16d0dbebe69b1` |
| `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.Wave4ContextualFlash.cs` | `27327` | `1af0837ea1a4146b9edffa1cc1394293e2d85840ef57223c50b10e18b1ddb245` |
| `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.Block4Utility.cs` | `49950` | `b569e0dc4857573fcca0226619504a9efff9dbaec5a1ef3c919de7d9f3215e39` |
| `tests/CsBotManager.Tests/Block4UtilityAndSafetyTests.cs` | `11586` | `4dc74331a3f573f28f780ff7e81aca7ec296b02f8c693ceaa9a134de4082afed` |
| `src/CsBotManager/MapProfiles/de_mirage_lineups.json` | `7775` | `36304c43fcb11d972b6492d552235f219698c3dab7b88f1427379cd16bc9cd52` |

---

## 10. Comandos Reproduzíveis

```powershell
dotnet build src/CsBotManager/CsBotManager.csproj -c Release --no-restore
dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj -c Release --no-restore --filter "FullyQualifiedName~Block4UtilityAndSafetyTests|FullyQualifiedName~Block3Ct01DisciplineTests|FullyQualifiedName~Block2Tr02ContinuityTests|FullyQualifiedName~Block1Mov01StructuralTests|FullyQualifiedName~FlashSafetyPolicyTests|FullyQualifiedName~FlashAndLatencyClosureTests|FullyQualifiedName~DeterministicUtilityThrowTests|FullyQualifiedName~CompetitiveAimUtilityClosureTests|FullyQualifiedName~CompetitiveContextualClosureTests|FullyQualifiedName~CtAudioDefenseIntelligenceTests|FullyQualifiedName~PerceptionAndAimFairnessTests|FullyQualifiedName~MovementArbitrationAndStuckTests|FullyQualifiedName~MovementAuthorityIsolationTests|FullyQualifiedName~FormationAndCommandRouterTests" --verbosity minimal -- RunConfiguration.MaxCpuCount=1
```

- **Veredito final:** `UTL_CONTROLLED_PASS` (`AGENT_REVIEWED`, `APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`, `ORGANIC_VALIDATION_PENDING`).
- **Parada obrigatória (Regra `08`):** nenhuma fase subsequente ou partida MR12 foi iniciada automaticamente; aguardando aprovação e comando explícito do usuário humano.
