# CsBot — Fechamento Técnico Final Pré-Homologação

> **Veredito canônico:** **`PREHOMOLOGATION_PARTIAL`** (`CONTROLLED_SERVER_SCENARIO` + `UNIT_TEST`, **sem** partida MR12 completa nesta missão).  
> **Rótulo de revisão (Regra `05`):** **`AGENT_REVIEWED`** | `APPROVED_BY_USER = FALSE` | `HUMAN_HOMOLOGATED = NENHUM`.  
> **Parada obrigatória (Regra `08`):** nenhuma MR12 foi executada automaticamente; aguardando decisão explícita do usuário humano.

---

## 1. Resumo Executivo e Veredito

Esta entrega consolida as correções residuais e a instrumentação de observabilidade executadas sobre a baseline aprovada do fechamento P1 (`TR-04` + `MOV-01`), preparando o projeto CsBot para a validação orgânica final MR12 e posterior homologação humana.

- **DLL única final compilada, implantada e testada:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` (`5922304` bytes, SHA-256 `60466d45d86b3c9ebe6e88a5211afe62f71a6aa9b27ce95a9d60306d26a07984`, `DEPLOY_PARITY = true`).
- **O que foi fechado e validado fisicamente em servidor CS2 real (`PASS`):**
  - **`UTL-01` (balística parabólica de molotov/incendiária e checagem de arco de 6 segmentos):** `PH_UTL01_TrMolotov_OpenLane_BallisticFireVerified` atingiu `err2D=48.5u`, `pitch=-1.41°`, `floorFireInChokepoint=True(dz=2u)`; `PH_UTL01_TrMolotov_WallObstruction_FailClosed` rejeitou fail-closed com `PHYSICAL_STATE_INVALID:CONTEXTUAL_THROW_WALL_OBSTRUCTION`.
  - **`UTL-02` (utilitárias defensivas CT):** `PH_UTL02_CtIncendiary_RushDenial_FireVerified` atingiu `err2D=44.3u`, `pitch=6.00°`, `floorFireInChokepoint=True(dz=2u)`.
  - **`CT-01` (`WINDOW_CONTROL` hold dwell):** `PH_CT01_WindowControl_FullDwellFacingAndHeld` sustentou os `64` ticks exigidos com `EyeAngles.Y` real girando `192.5° -> 130.0°` (`minYawErr=0.5°`, `leasesAfter=0`).
  - **`OBS-01` (estágio dedicado `INTENT`):** `8.784/8.784` registros `INTENT` com `correlation_id` não vazio (`missing_corr=0`, `bad=0`, `bom=False`) nos `10` arquivos JSONL gerados pelas `10` rodadas controladas; cenário `PH_OBS01` registrou `intentCount=950`, `missingCorr=0`.
  - **`PERF-10` (instrumentação diagnóstica sem otimização):** `31/31` janelas `perf10_latency_windows_*.jsonl` válidas (`pre_count>0` em `31/31`, `pre_count>=320` em `21/31`, `detects_client_hud_color=false` em `31/31`, `bad=0`, `bom=False`), `tests/test_perf10_latency_correlator.py` **`8/8 PASS`**. Status: **`INSTRUMENTED_AWAITING_CLIENT_CAPTURE`**.
  - **`ARC-02` (nomenclatura funcional):** regra `10` adicionada ao `AGENTS.md`, `6` classes/arquivos de teste renomeados para nomes funcionais e `tools/run_consolidated_regression.py` atualizado com todas as `17` classes (`164/164 PASS`).
  - **`TR-04` e `MOV-01` (regressão P1 preservada):** `P1_TR04_MOV01_SUITE 6/6 PASS`, `BLOCK1_MOV01_SUITE 5/5 PASS` e `0/30.338` chamadas `PAWN_TELEPORT_CALL` com `is_freeze_time=true` (e `0/30.338` com `teleport_has_pos=true`).
  - **`B4_08` (portador C4 bloqueado e lançador elegível):** **`PASS`** (`c4Slot=6` bloqueado por `OBJECTIVE_LOCK:BombObjective:C4Carrier`; `eligSlot=1` concluiu `HE` e `MOL` com detonação confirmada).
- **Por que o veredito é `PREHOMOLOGATION_PARTIAL` (fail-closed, sem mascaramento):**
  - Na bateria única de `10` rodadas sobre a DLL `60466d45...`, o placar total foi **`108/111`** (`exc=0`, `parity=true`, `20/20` artefatos protegidos intactos):
    1. `BLOCK4_UTILITY_SUITE`: `7/8` — `B4_07_EnemyVisibleDuringEquip_And_StandSpotSafety` falhou com `enemyVis=False` (as verificações de `StandSpotSafetyEvaluator` passaram: `exposed=ExposedPreEntryRejected:STANDSPOT_EXPOSED_KNOWN_THREAT` e `protected=ProtectedCover`).
    2. `FUNCTIONAL_GAPS` (`3` execuções): `24/24`, `23/24`, `23/24` — `D6` estabilizou em `3/3 PASS`, mas `X7_CtAdvanceDuringPrep_CancelsUtilityAndEquipsWeapon` passou apenas em `1/3` (`run1` PASS; `run2` e `run3` expiraram com `CtAdvanceCancelTimeout(stage=Completed,...)`).

---

## 2. Baseline, Integridade e Backup (Regra `06`)

- **Manifesto de baseline:** `reports/melhorias_pro/melhoria_pro_v3/prehomologation_final_closure/baseline_manifest.json` (`5139` bytes, SHA-256 `0f3ebde5fc67c678b0779931e34c14f97cf7d2e1516341c0cfd174b4801821b0`).
- **Git HEAD:** `b629cdc5f2eceb617a481a8fe2e6f1971cacab14` (`246` entradas dirty pré-existentes no início da sessão, preservadas sem descarte).
- **DLL baseline (fechamento P1):** `5859328` bytes, SHA-256 `ebafd86978f6458bf4d4f2f3cd49b6834612c2ed754f6b60baa3c97d5dc753d3` (`DEPLOY_PARITY = true`).
- **Backup imutável pré-alteração:** `reports/melhorias_pro/melhoria_pro_v3/prehomologation_final_closure/backup_rule06/CsBotManager.dll.p1_baseline.bak` (`5859328` bytes, SHA-256 `ebafd86978f6458bf4d4f2f3cd49b6834612c2ed754f6b60baa3c97d5dc753d3`).
- **DLL final pós-correções:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` e `<CS2_SERVER_DIR>/game/csgo/addons/counterstrikesharp/plugins/CsBotManager/CsBotManager.dll` — `5922304` bytes, SHA-256 `60466d45d86b3c9ebe6e88a5211afe62f71a6aa9b27ce95a9d60306d26a07984`, `DEPLOY_PARITY = true`.
- **Artefatos protegidos (Regra `06`):** **`20/20` intactos** antes e depois da execução.
- **Processos CS2 dedicados ativos ao término:** `0`.
- **Subagentes ativos ao término:** `0`.

---

## 3. Invariantes Congelados Preservados

Verificados diretamente no código-fonte após as alterações:

| Invariante / Limite | Arquivo | Valor verificado | Status |
|---|---|---|---|
| `MaxRecoveriesPerPhase` | `src/CsBotManager/PositioningV4/PositioningV4StuckAndRecoveryController.cs` | `1` | Preservado |
| `MaxRecoveriesGlobal` | `src/CsBotManager/PositioningV4/PositioningV4StuckAndRecoveryController.cs` | `2` | Preservado |
| `MaxBodyBlockYieldTicks` | `src/CsBotManager/PositioningV4/PositioningV4StuckAndRecoveryController.cs` | `38` | Preservado |
| `StuckContinuousTicksThreshold` | `src/CsBotManager/PositioningV4/PositioningV4StuckAndRecoveryController.cs` | `64` | Preservado |
| `MaxSafeAllyBlindDurationSeconds` | `src/CsBotManager/Utility/FlashSafetyPolicy.cs` | `0.75f` | Preservado |
| Teleportes posicionais em produção | — | `0` adicionados | Preservado |
| Hardcodes de `de_mirage` em regras globais | — | `0` adicionados | Preservado |
| Otimizações especulativas em `PERF-10` | `src/CsBotManager/Diagnostics/LatencyAlertCorrelationBuffer.cs` | `0` (somente diagnóstico) | Preservado |

---

## 4. `UTL-01` — Balística de Fogo Contextual e Checagem Parabólica

- **Arquivos alterados:**
  - `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs` (`199351` bytes, SHA-256 `5537b1690bfa9b76455ab53bf66f8164a03f7ca056584b87aac1bf81bd94b360`)
  - `src/CsBotManager/PacingAndFallbackController.cs` (`56611` bytes, SHA-256 `16c68407f456dec8b5abbc7b1042f71a6e2de05da6571dc861b9b844de7b7db7`)
- **Causa-raiz corrigida:**
  1. `ComputeContextualParabolicAngles` aplicava `parabolicArcZ = Clamp(dist2D * 0.40, 160, 650)`, causando overshoot severo em molotov/incendiária.
  2. A checagem de parede pré-lançamento olhava apenas `140u` em linha reta, deixando passar paredes de `B Apartments` entre `155..350u`.
  3. O recálculo estabilizado pré-lançamento sobrescrevia o solver de fogo com o modelo antigo (capturado pela revisão independente R1 `CHANGES_REQUESTED`).
  4. O CS2 aplica um viés vertical nativo de **`-9.0°`** (`effectivePitch = throwPitch + bias`); `TrySolveContextualFireBallisticAngles`, `IsContextualParabolicArcClear` (`6` segmentos, `t ∈ [0, 0.78 * flightTimeSec]`) e `TryPredictBallisticLanding2D` agora operam em `v0 = 675 u/s`, `g = 320 u/s²`, `bias = -9.0°`, fallback `±6°` (limite `260u`) e rejeição fail-closed `CONTEXTUAL_THROW_WALL_OBSTRUCTION`.
  5. `PacingAndFallbackController` passou a iterar sobre todos os candidatos TR elegíveis (depriorizando `CrouchNavArea`) em vez de `FirstOrDefault`, preservando `HasC4`, `!IsEnemyVisible`, leases e proximidade aliada.
  6. Comentários de documentação sincronizados com as constantes reais (`v0=675`, `g=320`, `bias=-9.0°`, `0..78%`, `±6°`).
- **Evidência física controlada (`prehomologation_residual_suite_report.json`):**
  - `PH_UTL01_TrMolotov_OpenLane_BallisticFireVerified`: **`PASS`** — `threw=True det=True eff=True err2D=48.5u pitch=-1.41° detail=floorFireInChokepoint=True(err2D=48u/280u,dz=2u)`.
  - `PH_UTL01_TrMolotov_WallObstruction_FailClosed`: **`PASS`** — `enq=False cat=PHYSICAL_STATE_INVALID det=CONTEXTUAL_THROW_WALL_OBSTRUCTION`.
- **Natureza do dado:** `CONTROLLED_SERVER_SCENARIO` (`REAL` dentro da engine CS2 controlada). Validação orgânica pendente na MR12 final.

---

## 5. `CT-01` — Hold Dwell e Orientação de `WINDOW_CONTROL`

- **Arquivos alterados:**
  - `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtFullTeamPlannerAndCoordinator.cs` (`78939` bytes, SHA-256 `8c4f5f37857c5978bf3c6423de83933516bf3bdeffe8970b0b08395a72e6c25f`)
  - `src/CsBotManager/PositioningV4/CtFullTeam/CsBotManagerPlugin.PositioningV4CtFullTeam.cs` (`46015` bytes, SHA-256 `d2f4b9934f64a6f5fd15e7967e87d9bf9ddd7a0e77b78883f55c0d2fb67fc325`)
- **Causa-raiz corrigida:**
  - `CompletePlanCleanly(tick)` encerrava todo o plano CT assim que *qualquer* bot adiantado atingia `>= 64` ticks de permanência, cortando o dwell do último CT (`WINDOW_CONTROL`). Agora `allActiveHeldMinDwell` exige que **todos** os `_leasedSlots` ativos cumpram `>= 64` ticks.
  - A auditoria `lookX/lookY` foi alinhada a `MovementArbitrator.ComputeWatchLookPoint(...)`.
- **Evidência física controlada (`prehomologation_residual_suite_report.json`):**
  - `PH_CT01_WindowControl_FullDwellFacingAndHeld`: **`PASS`** — `stayedActive=True completed=True dwellTicks=64 startYaw=192.5 finalYaw=130.0 minYawErr=0.5deg leasesAfter=0` (executando `ApplyDefensiveWatchLookIfEligible` e lendo `EyeAngles.Y` real da engine CS2).
- **Natureza do dado:** `CONTROLLED_SERVER_SCENARIO`. Validação orgânica pendente na MR12 final.

---

## 6. `UTL-02` — Utilitárias Defensivas CT

- **Escopo revisado:** `CtDefenseController.cs` e `CtRetakeAndDefuseBrain.cs` auditados sem necessidade de novos desvios; incendiárias CT (`def 48`) herdam o mesmo solver balístico calibrado e checagem parabólica de 6 segmentos.
- **Evidência física controlada (`prehomologation_residual_suite_report.json` e `block4_utility_suite_report.json`):**
  - `PH_UTL02_CtIncendiary_RushDenial_FireVerified`: **`PASS`** — `threw=True det=True eff=True err2D=44.3u pitch=6.00° detail=floorFireInChokepoint=True(err2D=44u/320u,dz=2u)`.
  - `B4_05_CtDefensiveHeAndMolotov_UnderActiveSmoke`: **`PASS`**.
  - `B4_06_CtRetakeFlash_CoveredThrowerSafeAndEffective`: **`PASS`**.
- **Natureza do dado:** `CONTROLLED_SERVER_SCENARIO`. Validação orgânica pendente na MR12 final.

---

## 7. `OBS-01` — Estágio Dedicado `INTENT` na Cadeia Causal

- **Arquivos alterados:**
  - `src/CsBotManager/Telemetry/DecisionTraceAuditLogger.cs` (`10894` bytes, SHA-256 `a471808adf0ea0c4c73e8b2795145271adbd78b8b87e3c58f84f60c5e5c8e0bb`) — deduplicação por `(slot, stage, subsystem, intentSource, actionKind)`.
  - `src/CsBotManager/MovementArbitrator.cs` (`107046` bytes, SHA-256 `ca48e737910549b7dcde134f81d3a6b960e3f406633c30d8622e8dc1599714c9`) — evento `OnIntentTrace`.
  - `src/CsBotManager/CsBotManagerPlugin.cs` (`584788` bytes, SHA-256 `208d8bcb3d6bb098885e43e2b30b2e1ecea961b532f670115bfea846904af413`) — conexão e desregistro em `Unload`.
  - `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs` — emissão de `INTENT` correlacionado por `taskId`.
- **Auditoria agregada nos `10` arquivos `decision_trace_audit_*.jsonl` da bateria final:**
  - Total de eventos: **`9.243`** (`DECISION=77`, **`INTENT=8.784`**, `AUTHORITY=336`, `PHYSICAL_ACTION=17`, `RESULT=29`).
  - `INTENT` sem `correlation_id`: **`0/8.784` (`0.00%`)**.
  - Linhas inválidas: **`0`**.
  - BOM UTF-8: **`False`**.
  - Cenário `PH_OBS01_IntentStage_CausalChainObserved`: **`PASS`** (`intentCount=950`, `missingCorr=0`, `badLines=0`, `hasBom=False`, `writeErr=0`).

---

## 8. `PERF-10` — Instrumentação Diagnóstica de Latência e Correlação Cliente/Servidor

- **Status:** **`INSTRUMENTED_AWAITING_CLIENT_CAPTURE`** (zero otimizações aplicadas).
- **Arquivos criados/alterados:**
  - `src/CsBotManager/Diagnostics/LatencyAlertCorrelationBuffer.cs` (`18053` bytes, SHA-256 `d59eb23c684f54e6dda91625557b2b7ef223682a67223f597d81ab9354060ba3`) — ring buffer zero-alloc de `1024` ticks, teto de `32` janelas/partida, trigger automático `> 31.25 ms` (cooldown `10 s`), `DetectsClientHudColor => false`, polling de `perf10_marker.flag` executado em background no `DrainLoop` (zero syscalls de disco no `OnTick`).
  - `src/CsBotManager/Diagnostics/ServerTickAndPluginLatencyProfiler.cs` (`20276` bytes, SHA-256 `b962d9aeb8fd4b2076a3914fb910f1e4731a91e7d1d4c522d110192dc17f034d`).
  - `tools/correlate_perf10_latency.py` (`8222` bytes, SHA-256 `0b2d6d132108c4a7e14575952d8309b99441571481dd421eea6b4c3675fcab50`).
  - `tests/test_perf10_latency_correlator.py` (`3532` bytes, SHA-256 `656a782586f82088209cf77f6b3ffbd9e08ad5169924ab66d25f597e0f34f3c7`) — **`8/8 PASS`** (`0.001 s`).
  - `docs/quality/PERF10_CLIENT_TELEMETRY_GUIDE.md` (`2213` bytes, SHA-256 `6802f00c8b41d5a64a58b447948e21a40cafd67377dfafc6b87d98ac28adba37`) — guia apontando `<CS2_SERVER_DIR>/debug_logs/perf10_marker.flag`.
- **Evidência nos `10` arquivos `perf10_latency_windows_*.jsonl` desta rodada:**
  - Total de janelas gravadas: **`31`** (`pre_count > 0` em **`31/31`**, `pre_count >= 320` em **`21/31`**, `detects_client_hud_color = false` em **`31/31`**, `bad = 0`, `bom = False`).
  - Cenário `PH_PERF10_MarkerWindow_JsonlGenerated`: **`PASS`**.

---

## 9. `ARC-02` — Nomenclatura Funcional

Regra `10` incorporada em `AGENTS.md` (`18491` bytes, SHA-256 `1ab485b435ff7777ba08e5a40dc762f5dd7350ad59d3d207bc2997be72957581`). Renomeações concluídas em `tests/CsBotManager.Tests/` e sincronizadas em `tools/run_consolidated_regression.py` (`23669` bytes, SHA-256 `4a70335732da50f7c3d454e2ae0bf687a25be6b1bdf834efae9d496c29220035`) e `docs/quality/REGRESSION_MATRIX_BY_BEHAVIOR_CLASS.md` (`5826` bytes, SHA-256 `ccac4a25f89d5b0f7829151986c71d6b172abd8c0f745d01dede6f129d7a8e69`):

| Nome anterior (histórico) | Nome funcional atual (`ARC-02`) |
|---|---|
| `Block5ObservabilityAndFreezeTimeTests` | `ObservabilityAndFreezeTimeTests` |
| `Block1Mov01Tests` | `NavigationRecoveryStructuralTests` |
| `Block2Tr02Tests` | `TrTacticalContinuityTests` |
| `Block3Ct01Tests` | `CtDefensiveDisciplineTests` |
| `Block4UtilitySafetyTests` | `UtilityCoordinationAndSafetyTests` |
| `P1Tr04AndMov01ClosureTests` | `FreezeTimeAndPortalNavigationTests` |

*(Símbolo `PositioningV4` e nomes de relatórios/artefatos históricos foram preservados por contrato, conforme Regra `10`.)*

---

## 10. `QA` — Diagnósticos `X7`, `D6` e Correção de Spawn em `B4_08`

- **`src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.Block4Utility.cs`** (`49955` bytes, SHA-256 `a4d66de4bb8954868dc0948166c598c1b7628abca095d52e632367dbaf543c34`):
  - Spawn do lançador elegível em `B4_08` movido do canto obstruído de T-Ramp `(180, -1680, -168)` para a lane aberta `(-539.0, -1782.5, -179.9)` yaw `90°`, preservando todos os asserts e a checagem estrita de 6 segmentos.
  - Resultado: **`B4_08_W4F4_C4CarrierBlocked_And_EligibleThrowerExecutes` = `PASS`** (`c4Slot=6`, `eligSlot=1`, `HE(threw=True,det=True,stage=Completed)`, `MOL(threw=True,det=True)`).
- **`src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.FunctionalGaps.cs`** (`83319` bytes, SHA-256 `cf228b2314479b34a070074720c96e6d370a28170a7d4794155b92a915b3e4b2`):
  - Adicionados snapshots diagnósticos não intrusivos em caso de falha (zero relaxamento de timeouts ou asserts).
- **Resultados em `3` rodadas consecutivas (`functional_gaps_run1..3_report.json`, `n=3`):**
  - **`D6_CtWithMolotovSurprisedCloseEnemy`:** **`3/3 PASS`** (`elapsed=0.03s`, `0.08s`, `1.23s`, `action=ForceFirearmSurvival`). *(Nota de tamanho amostral: `n=3` não garante eliminação absoluta de flake raro.)*
  - **`X7_CtAdvanceDuringPrep_CancelsUtilityAndEquipsWeapon`:** **`1/3 PASS`** (`FLAKY_UNRESOLVED`):
    - `run1`: `PASS` (`cancel=COMBAT_INTERRUPTION:PlayerHurtDuringThrow activeWep=weapon_ak47 replaying=False`).
    - `run2`: `FAIL` (`CtAdvanceCancelTimeout(stage=Completed,trSees=True,ctSees=False,dist=265u,occ=False,wep=)`).
    - `run3`: `FAIL` (`CtAdvanceCancelTimeout(stage=Completed,trSees=False,ctSees=True,dist=366u,occ=False,wep=weapon_ak47)`).
    - **Achado objetivo:** nas duas falhas o diagnóstico mostrou `stage=Completed` — a task `tr_a_ct_smoke_from_ramp_staging` concluiu antes de uma percepção mútua/cancelamento de preparo ocorrer.
- **`B4_07_EnemyVisibleDuringEquip_And_StandSpotSafety`:** **`FAIL`** (`0/1` na DLL `60466d45...`):
  - `enemyVis=False blocked=False(0:) wep=weapon_m4a1 exposed=ExposedPreEntryRejected:STANDSPOT_EXPOSED_KNOWN_THREAT protected=ProtectedCover`.
  - A parte estática/geométrica de segurança de StandSpot passou integralmente; apenas `actor.Bot.IsEnemyVisible` não ficou `true` dentro da janela de `2.5s`.

---

## 11. Revisões Independentes Read-Only (Regras `07` e `09`)

Ambas conduzidas por subagentes `research` estritamente somente-leitura, encerrados após retorno (`0` subagentes ativos):

1. **`PreHomologation Code Reviewer`**:
   - Rodada 1: `CHANGES_REQUESTED` (`2 P1`, `3 P2`, `4 P3` — incluindo recálculo sobrescrevendo solver de fogo em `UtilityLineupTaskCoordinator.cs`, `PH_CT01` com yaw simulado, dedup key em `DecisionTraceAuditLogger`, assert `eff` em `PH_UTL02`, polling de flag fora da main thread em `PERF-10`, `cosPitch`, caminho de flag no guia, asserts de `PH_OBS01`/`PH_PERF10` e prefixo residual de teste).
   - Todos os `9/9` achados corrigidos -> Rodada 2: **`APPROVED`** -> subagente encerrado.
2. **`UTL-01 Ballistic Delta Reviewer`**:
   - Resultado: **`APPROVED`** (`0 P0/P1/P2`; `4` notas `P3` não bloqueantes — `3` comentários de documentação sincronizados neste fechamento) -> subagente encerrado.

---

## 12. Matriz Consolidada de Validação na DLL Final (`60466d45...`)

Resumo salvo em `reports/melhorias_pro/melhoria_pro_v3/prehomologation_final_closure/prehomologation_cs2_matrix_summary.json` (`28758` bytes, SHA-256 `f0a9111ed262681d379943b52a0124008c71189518b6eb6068fd2e1ac771659a`).

| Suíte / Gate | Resultado (`N/D`) | Exceções | Duração | Artefato | SHA-256 |
|---|---|---:|---:|---|---|
| Release Build (`CsBotManager.csproj`) | `0` erros / `51` avisos | 0 | `17.8s` | `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` | `60466d45d86b3c9ebe6e88a5211afe62f71a6aa9b27ce95a9d60306d26a07984` |
| xUnit (`17` classes, `--no-build`) | **`164/164`** | 0 | `3.0s` | `tests/CsBotManager.Tests/PreHomologationResidualClosureTests.cs` | `21c728cba143f4bda06f7792d5f13b23bd28c0c73f4fe564924a756d3391bfd9` |
| Python (`test_perf10_latency_correlator.py`) | **`8/8`** | 0 | `0.001s` | `tests/test_perf10_latency_correlator.py` | `656a782586f82088209cf77f6b3ffbd9e08ad5169924ab66d25f597e0f34f3c7` |
| `PREHOMOLOGATION_RESIDUAL_SUITE` | **`6/6`** | 0 | `52.9s` | `reports/melhorias_pro/melhoria_pro_v3/prehomologation_final_closure/prehomologation_residual_suite_report.json` | `f9b285e79f1c5d6fad43f061fd5f70f1d05c8b31d874fbf1be44efa72b0e3144` |
| `BLOCK4_UTILITY_SUITE` | **`7/8`** (`B4_07` fail) | 0 | `72.9s` | `reports/melhorias_pro/melhoria_pro_v3/prehomologation_final_closure/block4_utility_suite_report.json` | `75a4ab46c0f98467c6fb4a7301e6c5d1e0cca67bc971a887a3acd61fd29c0af6` |
| `P1_TR04_MOV01_SUITE` | **`6/6`** | 0 | `54.9s` | `reports/melhorias_pro/melhoria_pro_v3/prehomologation_final_closure/p1_tr04_mov01_suite_report.json` | `5e2c737a6b6b60d163876ec327a54fa428fd5021e32e9a6a0373dcb6fb9cfe4b` |
| `WAVE4_FLASH_SUITE` | **`4/4`** | 0 | `46.8s` | `reports/melhorias_pro/melhoria_pro_v3/prehomologation_final_closure/wave4_flash_suite_report.json` | `207d74edee0fcea2b9e1049fdb8559e0463fa6addc957af4b4fea9ef7a5e31f9` |
| `BLOCK1_MOV01_SUITE` | **`5/5`** | 0 | `46.8s` | `reports/melhorias_pro/melhoria_pro_v3/prehomologation_final_closure/block1_mov01_suite_report.json` | `6af5f922fa3fb1288fd9effa9a215956f6f766ed3eb56b37335f20e33e86fa86` |
| `BLOCK2_TR02_SUITE` | **`5/5`** | 0 | `50.8s` | `reports/melhorias_pro/melhoria_pro_v3/prehomologation_final_closure/block2_tr02_suite_report.json` | `d9d24e2f534bd9a8fe114270bd286e36e45bed1b5398e098490f799b19a9fa4a` |
| `BLOCK3_CT01_SUITE` | **`5/5`** | 0 | `76.9s` | `reports/melhorias_pro/melhoria_pro_v3/prehomologation_final_closure/block3_ct01_suite_report.json` | `86509f20e20842834647078641b5a957d632d03ac10b11b89a39cd331c1cd03f` |
| `FUNCTIONAL_GAPS` (`run1`) | **`24/24`** | 0 | `52.8s` | `reports/melhorias_pro/melhoria_pro_v3/prehomologation_final_closure/functional_gaps_run1_report.json` | `4b27eb62615eeec027e739d23cf1bf62b185d01637fb5342b6a4e0862339ca3e` |
| `FUNCTIONAL_GAPS` (`run2`) | **`23/24`** (`X7` fail) | 0 | `58.9s` | `reports/melhorias_pro/melhoria_pro_v3/prehomologation_final_closure/functional_gaps_run2_report.json` | `3a12405e2f950bd0b260d03f0454cffee324b7c1d8d900885f2ba883c4af5630` |
| `FUNCTIONAL_GAPS` (`run3`) | **`23/24`** (`X7` fail) | 0 | `60.9s` | `reports/melhorias_pro/melhoria_pro_v3/prehomologation_final_closure/functional_gaps_run3_report.json` | `6bde46f76644a5b4c3ebcec64f86d22555f1a9efca64c4499be29e9509ea5b02` |
| **Total CS2 controlado (`10` rodadas)** | **`108/111` (`97.30%`)** | **0** | **`574.6s`** | `reports/melhorias_pro/melhoria_pro_v3/prehomologation_final_closure/prehomologation_cs2_matrix_summary.json` | `f0a9111ed262681d379943b52a0124008c71189518b6eb6068fd2e1ac771659a` |

---

## 13. Auditoria de Telemetria JSONL (`OBS-01`, `TR-04`, `PERF-10`)

Escopo estrito dos `10` arquivos de cada tipo gerados durante a bateria final sobre `60466d45...`:

| Fluxo | Arquivos | Eventos / Janelas | Indicador principal (`N/D`) | Inválidos | BOM UTF-8 |
|---|---:|---:|---|---:|---|
| `OBS-01` (`decision_trace_audit_*.jsonl`) | `10` | `9.243` | `INTENT` com `correlation_id`: **`8.784/8.784`** (`100%`); `DECISION=77`, `AUTHORITY=336`, `PHYSICAL_ACTION=17`, `RESULT=29` | `0` | `False` |
| `TR-04` (`freeze_time_c4_audit_*.jsonl`) | `10` | `30.988` | `PAWN_TELEPORT_CALL` em freeze: **`0/30.338`** (`0.00%`); `teleport_has_pos=true`: **`0/30.338`** (`0.00%`) | `0` | `False` |
| `PERF-10` (`perf10_latency_windows_*.jsonl`) | `10` | `31` janelas | `pre_count > 0`: **`31/31`** (`pre_count >= 320`: `21/31`); `detects_client_hud_color=false`: **`31/31`** | `0` | `False` |

---

## 14. Latência Comparativa vs Baseline MR12

| Artefato / Referência | Escopo (`data_nature`) | `total_ticks` | `effective_tickrate_hz` | `OnTick_Total P99` | `MovementArbitrator P99` | `MLMOVE ONNX` |
|---|---|---:|---:|---:|---:|---|
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/server_tick_latency_audit.json` | MR12 orgânica (`REAL`) | `116.087` | **`63.82 Hz`** | **`8.1052 ms`** | **`1.7804 ms`** | `29.016/29.016` (`0 NaN/Inf`) |
| `CsBot_Fechamento_P1_TR04_MOV01.md` (último flush não-zero controlado) | Controlado P1 | — | `61.72 Hz` | `8.7612 ms` | `1.8849 ms` | — |
| `reports/melhorias_pro/melhoria_pro_v3/prehomologation_final_closure/block5_server_tick_latency_audit.json` | Boot snapshot (`proc.terminate()`) | **`0`** | `N/A` (sem flush de `OnUnload`) | `N/A` | `N/A` | `is_neural_model_loaded=true`, `warmup=3.223 ms` |

- **Observação metodológica honesta (Regra `01`/`03`):** o runner controlado encerra `cs2.exe` via `proc.terminate()` após gravar o JSON da suíte; logo, o flush final de `OnUnload` não ocorre nos arquivos `block5_*_latency_audit.json` (`total_ticks_measured = 0`, SHA-256 `40965b27f4a49b7585a84dd6826febd32856777539e8aad667e3a8933f4cfd48`, `160b02d65e1106bc74e704531905edefc2ffbfcd1192552411abc896333874b0`, `f97cf83a3914f5694ef75b18c467d979f5173c3403f881c10979de9bf5098785`). Métricas sobre `0` ticks são reportadas como **`N/A`**. A medição orgânica real pós-fechamento ocorrerá na MR12 final (quando o servidor encerrar naturalmente).

---

## 15. Matriz de Status e Pendências Residuais Preservadas

| Item | Status Atual | `IMPLEMENTED` | `CONTROLLED_VALIDATED` | `ORGANIC_VALIDATED` | `RUNTIME_PROVEN` | `RESIDUAL_OPEN` | `HUMAN_HOMOLOGATED` |
|---|---|---|---|---|---|---|---|
| **`TR-04`** | `FIXED_AND_CONTROLLED_VALIDATED` / `ORGANIC_VALIDATION_PENDING` | Sim | Sim (`P1 6/6`, `0/30.338` tp em freeze) | Não | Não | Validação orgânica MR12 | `NENHUM` |
| **`MOV-01`** | `FIXED_AND_CONTROLLED_VALIDATED` / `ORGANIC_VALIDATION_PENDING` | Sim | Sim (`P1 6/6`, `BLOCK1 5/5`) | Não | Não | Validação orgânica MR12 (`722->724`, `747->709`, `723->722`, `205->230`, `510->573`, `1468->1496`, `1139->1219`) | `NENHUM` |
| **`UTL-01`** | `FIXED_AND_CONTROLLED_VALIDATED` / `ORGANIC_VALIDATION_PENDING` | Sim | Sim (`PH_UTL01 2/2`, `B4_08 PASS`) | Não | Não | Validação orgânica MR12 (molotov/incendiária) | `NENHUM` |
| **`UTL-02`** | `FIXED_AND_CONTROLLED_VALIDATED` / `ORGANIC_VALIDATION_PENDING` | Sim | Sim (`PH_UTL02 PASS`, `B4_05/06 PASS`) | Não | Não | Validação orgânica MR12 | `NENHUM` |
| **`CT-01`** | `FIXED_AND_CONTROLLED_VALIDATED` / `ORGANIC_VALIDATION_PENDING` | Sim | Sim (`PH_CT01 PASS`, `BLOCK3 5/5`) | Não | Não | Validação orgânica MR12 (`WINDOW_CONTROL`) | `NENHUM` |
| **`OBS-01`** | `FIXED_AND_CONTROLLED_VALIDATED` / `ORGANIC_VALIDATION_PENDING` | Sim | Sim (`8.784/8.784` `INTENT` correlacionados) | Não | Não | Cobertura orgânica MR12 | `NENHUM` |
| **`PERF-10`** | `INSTRUMENTED_AWAITING_CLIENT_CAPTURE` | Sim | Sim (`31/31` janelas válidas, Python `8/8`) | Não | Não | Captura orgânica lado cliente + `csbot_latmark` | `NENHUM` |
| **`ARC-02`** | `IMPLEMENTED_AND_VERIFIED` | Sim | Sim (xUnit `164/164`) | N/A | N/A | Nenhum no escopo de testes/governança | `NENHUM` |
| **`QA (X7 / B4_07 / D6)`** | `OPEN_PARTIAL` (`X7` `1/3`, `B4_07` `0/1`, `D6` `3/3`) | Diagnóstico ativo | Parcial | Não | Não | Investigar por que `X7` conclui task (`stage=Completed`) antes do cancelamento e janela `enemyVis` em `B4_07` | `NENHUM` |
| **`TR-02` + 19 Pontos Mestres** | Preservados | Sim (Blocos 1–5) | `BLOCK2 5/5`, `WAVE4_FLASH 4/4` | Conforme MR12 anterior | Conforme MR12 anterior | **Sim (todos preservados intactos)** | `NENHUM` |

---

## 16. Configuração Preparada para MR12 Final (NÃO Executada)

Arquivo pronto e travado em modo manual: `reports/melhorias_pro/melhoria_pro_v3/prehomologation_final_closure/mr12_final_launch_config.json` (`1659` bytes, SHA-256 `a4f941987cbee1b29a37164602431407ce3e8e2ef2e22e9d85e710866e150aa9`).

- **`auto_start`: `false`** | **`requires_user_approval`: `true`**
- Mapa `de_mirage`, formato `MR12`, `10` bots, `64 Hz`, `ai_competitive.cfg`, economia real, zero cenários scriptados/inventário artificial/teleporte, limite `2700s`.
- Template de comando (somente mediante aprovação explícita do usuário):  
  `python tools/run_mr12_match.py --out-dir reports/melhorias_pro/melhoria_pro_v3/final_organic_mr12 --cfg ai_competitive.cfg --max-wait-sec 2700`

---

## 17. Governança, Chancela Humana e Próximo Passo

- **Rótulo canônico (Regra `05`):** **`AGENT_REVIEWED`**.
- **`APPROVED_BY_USER`:** **`FALSE`**.
- **`HUMAN_HOMOLOGATED`:** **`NENHUM`**.
- **Parada obrigatória (Regra `08`):** este ciclo encerra-se imediatamente após a emissão do veredito **`PREHOMOLOGATION_PARTIAL`**. Nenhum teste adicional, correção de `X7`/`B4_07` ou partida MR12 foi iniciado automaticamente.
- **Decisão solicitada ao usuário humano:**
  1. Autorizar investigar e corrigir `X7` (`stage=Completed`) e `B4_07` (`enemyVis=False`) antes da MR12 final, **ou**
  2. Autorizar executar diretamente a MR12 final orgânica com a configuração preparada em `mr12_final_launch_config.json`.
