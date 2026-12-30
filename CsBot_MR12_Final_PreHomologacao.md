# CsBot — Validação Orgânica Final Pré-Homologação (`match_20261230_125757`)

- **Veredito Canônico:** **`FINAL_PREHOMOLOGATION_PARTIAL`**
- **Data/Hora UTC:** `2026-12-30T13:25:52.052817+00:00`
- **Natureza do Dado:** `REAL` (partida MR12 única, competitiva e não-scriptada, servidor CS2 dedicado 64 Hz, economia real)
- **Rótulo de Revisão:** `AGENT_REVIEWED` (`HUMAN_HOMOLOGATED = NENHUM`)
- **Placar Oficial:** **CT `5` × `13` TR** (`18` rounds oficiais, encerramento natural `MATCH_COMPLETED_FLAG` em `1493.47 s`)
- **DLL Avaliada:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` (`5954560` B, SHA-256 `e95426d0eb8c057933a0128c003b3f5bca37b3cbdbe783369f2463d3dfcb3b2b`)
- **Baseline Comparativa:** `match_20261230_081727` (`CsBot_MR12_Validacao_PosCorrecoes.md`, CT `16 × 13` TR, `29` rounds, DLL `f85c803fbfe02385a9cb932f349b10414719a1f509ef6dd92f26f8913d6c2290`)

---

## 1. Baseline e Escopo Executado

- Uma única partida MR12 completa (`de_mirage`, `10` bots, `64 Hz`, `ai_competitive.cfg`), zero alterações de código/configuração durante a partida, nenhuma segunda partida iniciada.
- Validação orgânica direta das correções implementadas em `CsBot_Fechamento_Residual_PosMR12.md`: `MOV-01` (`IsTeammateDirectlyAhead` + back-step 2-segmentos), `X7` (`PreThrowCancelWeaponObserveMaxTicks=96`, `CANCELLED_ROUND_END_RESET`, `DeployDelayClassification`) e `PERF-10` (filtro `isRoundStartTransition`).

---

## 2. Preflight e Integridade

- **Paridade DLL local vs servidor:** `deploy_parity = True` (`e95426d0eb8c057933a0128c003b3f5bca37b3cbdbe783369f2463d3dfcb3b2b`).
- **`ai_competitive.cfg`:** SHA-256 `dd5842f17c5a484aa7714a1802b6e4dd61575c45678b162d4252ec03c4419b9e`.
- **`mlmove_de_mirage.onnx`:** SHA-256 `6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522` (`is_neural_model_loaded = True`).
- **Artefatos protegidos (Regra `06`):** pré `20/20`, pós `20/20`.
- **Git HEAD no preflight:** `b629cdc5f2eceb617a481a8fe2e6f1971cacab14` (`dirty_count = 259`).
- **Captura de cliente `PERF-10`:** **`CLIENT_CAPTURE_UNAVAILABLE`** (`0` processos `cs2` cliente / `PresentMon` / `CapFrameX` / `RTSS` ativos).
- **Exceções registradas:** **`0`** (`exception_samples = []`).
- **Processos dedicados antigos / após término:** `0` / `0`.

---

## 3. Resultado da Partida

- **Match ID:** `match_20261230_125757` (`debug_match_20261230_095804.md`)
- **Encerramento:** natural por `WIN_PANEL_MATCH` / `MATCH_COMPLETED_FLAG`, `second_match_started = False`.
- **Duração wall:** `1493.47 s` | **Ticks medidos:** `93959` (`effective_tickrate_hz = 63.79 Hz`, média de bots ativos `6.81`).
- **Objetivos C4 reais:** **`11/13`** `Planted` (`2` `Exploded`), **`5/5`** `Defused` (**`100.00% (5/5)`**).

---

## 4. `MOV-01` — Navegação Física e Recovery

- **Vitória comprovada nos portais alvo da missão anterior:**
  - **`723->722`:** **`0`** `V4_RECOVERY_BUDGET_EXHAUSTED` (vs `1` plano / `2` bots em `match_20261230_081727`; `12` tentativas de recovery resolvidas sem esgotamento).
  - **`722->724`:** **`0`** `V4_RECOVERY_BUDGET_EXHAUSTED` (vs `1` plano em `match_20261230_081727`).
  - **`1139->1219` (`AIRBORNE_PORTAL_CROSSING`):** **`100.00% (5/5)`** aterrissagens confirmadas em `1219+`, **`0.00% (0/5)`** falhas `OFF_ROUTE_UNRECOVERABLE`.
- **Total `portal_off_route_fails` na partida:** **`0`**.
- **Top portais com `recovery_attempts`:** `{"723->722": 12, "611->693": 2, "524->611": 1, "1114->1113": 1, "760->748": 1}`.
- **Resíduo real observado (`3` planos `V4_RECOVERY_BUDGET_EXHAUSTED` em outros portais):**
  - `R03` `s=8`: `area=611`, `portal=611->693`, `pos=[-925.4, 558.1, -81.7]`, `vel=[46.2, 135.1, 0]`, `RECOVERY_EXHAUSTED`.
  - `R13` `s=2`: `area=520`, `portal=524->611`, `pos=[-783.5, 570.8, -81.9]`, `vel=[0, 0, 0]`, `RECOVERY_EXHAUSTED`.
  - `R17` `s=7`: `area=718`, `portal=718->719`, `pos=[1222, 72.8, -163.9]`, `vel=[-46.6, 0, 0]`, `RECOVERY_EXHAUSTED`.

### 4.1 Estatísticas dos Portais Alvo

| Portal | `recovery_attempts` | `airborne` | `off_route_rejoin` | Motivos de progresso registrados |
|---|---:|---:|---:|---|
| `1139->1219` | `0` | `5` | `0` | DESTINATION_NAV_AREA_REACHED=5, AIRBORNE_PORTAL_CROSSING=5 |
| `723->722` | `12` | `0` | `0` | DESTINATION_NAV_AREA_REACHED=15 |
| `722->724` | `0` | `0` | `0` | DESTINATION_NAV_AREA_REACHED=15 |
| `574->541` | `0` | `0` | `0` | DESTINATION_NAV_AREA_REACHED=10 |
| `718->719` | `0` | `0` | `0` | DESTINATION_NAV_AREA_REACHED=14 |
| `747->709` | `0` | `0` | `0` | DESTINATION_NAV_AREA_REACHED=5 |
| `205->230` | `0` | `0` | `0` | N/A (sem passagens registradas) |

### 4.2 Episódios `1139->1219` (`5/5` Confirmados)

| Round | Slot | Airborne | Aterrissou `1219+` | Falha `OFF_ROUTE` | Sequência de nav areas |
|---|---:|:---:|:---:|:---:|---|
| R01 | `1` | `True` | `True` | `False` | `1139 → 1139 → 1138 → 1173 → 1204 → 1204 → 1204 → 1219 → 1224` |
| R06 | `1` | `True` | `True` | `False` | `1139 → 1139 → 1138 → 1173 → 1204 → 1204 → 1204 → 1219 → 1224` |
| R07 | `8` | `True` | `True` | `False` | `1139 → 1139 → 1138 → 1173 → 1204 → 1204 → 1204 → 1219 → 1224` |
| R10 | `8` | `True` | `True` | `False` | `1139 → 1139 → 1138 → 1173 → 1204 → 1204 → 1204 → 1219 → 1224` |
| R18 | `6` | `True` | `True` | `False` | `1139 → 1139 → 1138 → 1173 → 1204 → 1204 → 1204 → 1219 → 1224` |

---

## 5. `TR-02` — Execuções Táticas TR V4

- **Resumo:** `18` comprometidos → **`38.89% (7/18)`** concluídos, **`61.11% (11/18)`** cancelados, **`38.89% (7/18)`** handoffs V4→V3 aprovados.
- **Cancelamentos por motivo:** `{"BOT_DEATH_OR_INVALID": 5, "V4_RECOVERY_BUDGET_EXHAUSTED": 3, "MULTI_ENEMY_CONFIRMED_REPLAN": 2, "LOCAL_PREEMPTION_TIMEOUT": 1}` (**`0` `OFF_ROUTE_UNRECOVERABLE`**!).
- **Invariantes:** `concurrent_authority_ticks = 0`, `knife_at_risk_violations = 0`, `simultaneous_choke_violations = 0`.

| Round | Tick | Plano | Motivo |
|---|---:|---|---|
| R02 | `7717` | `v4_r2_A_EXECUTE_s8_10` | `BOT_DEATH_OR_INVALID` |
| R03 | `12182` | `v4_r3_B_EXECUTE_s8_10` | `V4_RECOVERY_BUDGET_EXHAUSTED` |
| R04 | `16440` | `v4_r4_A_EXECUTE_s8_10` | `MULTI_ENEMY_CONFIRMED_REPLAN` |
| R05 | `19239` | `v4_r5_A_EXECUTE_s8_10` | `BOT_DEATH_OR_INVALID` |
| R08 | `33345` | `v4_r8_A_EXECUTE_s5_10` | `BOT_DEATH_OR_INVALID` |
| R09 | `37609` | `v4_r9_A_EXECUTE_s1_8` | `BOT_DEATH_OR_INVALID` |
| R12 | `56903` | `v4_r12_A_EXECUTE_s8_10` | `LOCAL_PREEMPTION_TIMEOUT` |
| R13 | `62113` | `v4_r13_B_EXECUTE_s2_7` | `V4_RECOVERY_BUDGET_EXHAUSTED` |
| R15 | `74948` | `v4_r15_A_EXECUTE_s6_9` | `MULTI_ENEMY_CONFIRMED_REPLAN` |
| R16 | `79077` | `v4_r16_A_EXECUTE_s6_9` | `BOT_DEATH_OR_INVALID` |
| R17 | `85204` | `v4_r17_B_EXECUTE_s6_7` | `V4_RECOVERY_BUDGET_EXHAUSTED` |

---

## 6. `X7` — Recuperação Física de Armas Pré-Throw (**`PASS_ORGANIC_OBSERVED`**)

- **Resultado orgânico exemplar (`60` auditorias pré-throw):**
  - **`CANCELLED_FIREARM_CONFIRMED` (`READY_CONFIRMED`):** **`88.33% (53/60)`**
  - **`CANCELLED_BOT_DEAD` (`BOT_DEAD`):** **`8.33% (5/60)`**
  - **`CANCELLED_ROUND_END_RESET` (`ROUND_END_RESET`):** **`3.33% (2/60)`**
  - **`CANCELLED_EQUIPPED_NOT_DEPLOYED`:** **`0.00% (0/60)`**
  - **`CANCELLED_NO_FIREARM_CONFIRMED`:** **`0.00% (0/60)`**
  - **`REAL_WEAPON_DEPLOY_BLOCK`:** **`0.00% (0/60)`**
- **Tempos reais medidos:**
  - `TicksToFirearmEquipped` (`n=55`): min **`0`**, mediana **`1`**, máx **`1`** ticks.
  - `TicksToFirearmReady` (`n=53`): min **`0`**, mediana **`1`**, **máx `70` ticks** (acima dos `32` ticks antigos — **comprovação orgânica direta** da correção de `PreThrowCancelWeaponObserveMaxTicks=96`!).
- **Integridade física de lançamentos:** `throw_inconsistencies = {"NONE": 33}`, `stuck_replay = 0`.

### 6.1 Todos os `7` Casos Não Confirmados (`5` Morte + `2` `RoundEndReset`)

| Status | `DeployDelayClassification` | Round | Slot | Lado | Granada | Motivo | Arma Cancel → Pós | `obs_ticks` |
|---|---|---|---:|---|---|---|---:|---:|
| `CANCELLED_BOT_DEAD` | `BOT_DEAD` | R06 | `6` | `CT` | `hegrenade` | `CONTEXTUAL_THROW_WALL_OBSTRUCTION` | `weapon_ak47` → `` | `53` |
| `CANCELLED_BOT_DEAD` | `BOT_DEAD` | R08 | `9` | `CT` | `smoke` | `PlayerHurtDuringThrow` | `weapon_smokegrenade` → `` | `1` |
| `CANCELLED_BOT_DEAD` | `BOT_DEAD` | R11 | `7` | `CT` | `smoke` | `PlayerHurtDuringThrow` | `weapon_smokegrenade` → `` | `1` |
| `CANCELLED_BOT_DEAD` | `BOT_DEAD` | R11 | `8` | `TR` | `molotov` | `PlayerHurtDuringThrow` | `weapon_molotov` → `` | `1` |
| `CANCELLED_ROUND_END_RESET` | `ROUND_END_RESET` | R12 | `8` | `TR` | `smoke` | `RoundEndReset` | `weapon_ak47` → `weapon_ak47` | `0` |
| `CANCELLED_BOT_DEAD` | `BOT_DEAD` | R16 | `6` | `TR` | `hegrenade` | `PlayerHurtDuringThrow` | `weapon_hegrenade` → `` | `14` |
| `CANCELLED_ROUND_END_RESET` | `ROUND_END_RESET` | R18 | `3` | `TR` | `smoke` | `RoundEndReset` | `weapon_galilar` → `weapon_galilar` | `0` |

---

## 7. `PERF-10` — Latência Cliente/Servidor

- **Status:** **`INSTRUMENTED_AWAITING_CLIENT_CAPTURE`** (**`CLIENT_CAPTURE_UNAVAILABLE`**, `0` amostras do cliente, `detects_client_hud_color = false`). **Não classificado como resolvido.**
- **Janelas capturadas:** `18` janelas em `18` rounds distintos (`max_per_round = 1`): `88.89% (16/18)` `SERVER_TICK_SPIKE`, `11.11% (2/18)` `PLUGIN_COMPONENT_SPIKE`.
- **Descoberta causal do gatilho:** em `R04`, o primeiro tick de freeze foi `15216` e o spike disparou em `15279` (**`delta_from_rstart = 63` ticks ≈ `1.00 s` dentro do freeze time**, **`65` ticks antes de `round_freezetime_end_tick`**!). Por isso o filtro `<= 8` ticks pós-`EventRoundStart` não suprimiu esse spike de `server.dll` (`218–299 ms`, enquanto `OnTick_Total` foi apenas `9.1–10.4 ms` em `R03..R17`).
- **Métricas de tick (`93959` ticks, `63.79 Hz`):** `p50=15.4419 ms`, `p95=24.1096 ms`, `p99=30.9351 ms`, `max=576.1912 ms`; `> 15.625 ms = 47.51% (44639/93959)`; `> 20 ms = 9832`; `> 31.25 ms = 765`.
- **CPU / GC / Memória:** `cpu_cores_equivalent = 0.76` (`3.80%` de `20` threads); `gc_gen0=6356`, `gen1=690`, `gen2=16`; heap médio `43.50 MB` (pico `63.90 MB`).
- **Nota de observabilidade (`P3`):** `RoundStartTransitionSpikes` ainda não é serializado no JSON de resumo (não disponível em disco para esta partida: **`N/A`**).

### 7.1 Janelas `PERF-10` (`18/18` Rounds)

| Round | Trigger Tick | Commit Tick | Delta vs Commit | Classificação | Max Tick | Max `OnTick` |
|---|---:|---:|---:|---|---:|---:|
| R01 | `1033` | `1705` | `-672` | `SERVER_TICK_SPIKE` | `93.46 ms` | `1.68 ms` |
| R02 | `6658` | `6723` | `-65` | `PLUGIN_COMPONENT_SPIKE` | `494.38 ms` | `33.08 ms` |
| R03 | `10499` | `10601` | `-102` | `SERVER_TICK_SPIKE` | `232.23 ms` | `10.43 ms` |
| R04 | `15279` | `15344` | `-65` | `SERVER_TICK_SPIKE` | `299.39 ms` | `9.35 ms` |
| R05 | `18220` | `18285` | `-65` | `SERVER_TICK_SPIKE` | `269.86 ms` | `9.92 ms` |
| R06 | `23124` | `23189` | `-65` | `SERVER_TICK_SPIKE` | `238.17 ms` | `9.81 ms` |
| R07 | `27951` | `28024` | `-73` | `SERVER_TICK_SPIKE` | `239.09 ms` | `9.19 ms` |
| R08 | `32261` | `32326` | `-65` | `SERVER_TICK_SPIKE` | `268.89 ms` | `9.29 ms` |
| R09 | `36650` | `36715` | `-65` | `SERVER_TICK_SPIKE` | `264.05 ms` | `9.30 ms` |
| R10 | `43426` | `43491` | `-65` | `SERVER_TICK_SPIKE` | `218.32 ms` | `10.12 ms` |
| R11 | `51362` | `51427` | `-65` | `SERVER_TICK_SPIKE` | `260.50 ms` | `9.30 ms` |
| R12 | `55693` | `55758` | `-65` | `SERVER_TICK_SPIKE` | `280.86 ms` | `9.40 ms` |
| R13 | `60171` | `60421` | `-250` | `SERVER_TICK_SPIKE` | `241.54 ms` | `11.52 ms` |
| R14 | `68357` | `68357` | `0` | `SERVER_TICK_SPIKE` | `281.92 ms` | `9.94 ms` |
| R15 | `74121` | `74186` | `-65` | `SERVER_TICK_SPIKE` | `284.44 ms` | `9.15 ms` |
| R16 | `77756` | `77821` | `-65` | `SERVER_TICK_SPIKE` | `289.97 ms` | `10.05 ms` |
| R17 | `84714` | `84779` | `-65` | `SERVER_TICK_SPIKE` | `249.85 ms` | `9.52 ms` |
| R18 | `89232` | `89297` | `-65` | `PLUGIN_COMPONENT_SPIKE` | `230.71 ms` | `15.56 ms` |

---

## 8. Utilitárias e `FlashSafetyPolicy`

- **Funil orgânico:** `21918` avaliados → `178` planejadas → `88` aceitas → `28` confirmadas → **`28` detonações atribuídas (`0` não atribuídas!)** → **`85.71% (24/28)`** efeitos táticos verificados.
- **Eventos runtime:** `28` lançamentos (`17` smokes, `5` HE, `6` infernos, `0` flashes detonadas).
- **Cegueira aliada:** `allies_blinded_in_match = 0` (`max_ally_blind_duration = 0`).
- **Flashes (`FlashSafetyPolicy`, `0.75f` intacto):** **`1/13`** aprovada (`R17 s=10 CT`, `d=1749u, dot=-1, exp=0`), depois **bloqueada com segurança** por `CONTEXTUAL_THROW_WALL_OBSTRUCTION` (`WeaponRestored=True`, `0` aliados cegos). **`0`** flashes detonadas na partida (`false_negatives_total = 0`).
- **HE/Molotov combinados:** `R06` (`TR` mol+HE) e `R12` (`TR` mol+HE, ambas `eff=True`!).

---

## 9. `CT-01` — Disciplina Defensiva e Áudio

- **Planos CT V4:** **`100.00% (16/16)`** concluídos (`9` 5/5 + `7` degradados; `0` cancelados, `0` `concurrent_authority_ticks`, `0` `egress_failures`, `egress_hold_ticks = 5536`).
- **Tracks físicos:** **`100.00% (116/116)`** com movimento observado (`94` chegadas, `0` facing, `0` held).
- **Áudio defensivo CT:** `121` avaliações (`hidden_enemy_coordinates_exposed = False`): `{"PreserveKeepWeapon": 27, "ForceFirearmSurvival": 56, "HoldAngleAlert": 11, "ContainSingleUtility": 26, "PreserveForRetake": 1}`.

---

## 10. `TR-04` — Freeze Time e C4

- **Portador da C4:** **`100.00% (18/18)`** oficiais em `NORMAL_FREEZE_RELEASE` (`2` pré-oficiais).
- **Deslocamento e velocidade em freeze:** `disp > 0.5u = 0.00% (0/191)`, `max_freeze_disp_2d = 0.0u`, `max_freeze_speed_2d = 0.0u/s`.
- **Teleporte em freeze:** **`0.00% (0/6272)`** (`6272` registros fora de freeze).

---

## 11. `OBS-01` — Rastreabilidade Ponta a Ponta

- **`intent_source` preenchido:** **`100.00% (137556/137556)`**.
- **Distribuição por estágio:** `{"DECISION": 126, "INTENT": 134760, "AUTHORITY": 2554, "PHYSICAL_ACTION": 28, "RESULT": 88}`.

---

## 12. `MLMOVE` ONNX

- **Inferências:** `22323` (`15.26 Hz`, `SYNCHRONOUS_MAIN_THREAD`, `CPUExecutionProvider`).
- **Integridade numérica:** **`0`** `NaN/Inf` (`valid_outputs_count = 22323`), `intents_published = 38879`, `jumps_requested = 2549`.
- **Latência:** `mean=2.855 ms`, `p50=2.830 ms`, `p95=3.055 ms`, `p99=3.180 ms`, `max=3.839 ms`, `spikes > 10 ms = 0`.

---

## 13. Autoridade, Percepção, Duelos e Economia

- **`AUTH-03` (`WeaponAuthorityGate`):** `2336` escritas autorizadas, **`0`** suprimidas (`read_only_queries = 82623`).
- **Percepção:** `1719309` amostras, **`0.00% (0/1719309)`** divergências `slot` vs `index-1`, `3114` oclusões por smoke.
- **Duelos (`duel_telemetry`):** `366` encontros, `133` duelos finalizados (`79W / 54L`).
- **Economia:** `36` registros lado-round (`smokes=134`, `flashes=123`, `mol=40`, `he=43`, valor `97900`), **`post_buy_downgrades_count = 1`**.

---

## 14. Profiling por Componente (`17` Componentes)

| Componente | Chamadas | `/tick` | Média | P50 | P95 | P99 | Máximo |
|---|---:|---:|---:|---:|---:|---:|---:|
| `OnTick_Total` | `93960` | `1.00` | `4.4071 ms` | `4.2457 ms` | `8.6565 ms` | `9.6097 ms` | `466.064 ms` |
| `UtilityThrowCoordinator` | `93960` | `1.00` | `0.0023 ms` | `0.0011 ms` | `0.0020 ms` | `0.0310 ms` | `3.794 ms` |
| `PositioningV4_TR` | `89321` | `0.95` | `0.1677 ms` | `0.0005 ms` | `0.6457 ms` | `0.7476 ms` | `190.203 ms` |
| `PositioningV4_CT` | `89321` | `0.95` | `0.1393 ms` | `0.0003 ms` | `0.9358 ms` | `1.0729 ms` | `27.431 ms` |
| `OpeningRouteAndShadow` | `89321` | `0.95` | `0.3468 ms` | `0.2698 ms` | `0.6048 ms` | `1.3715 ms` | `40.362 ms` |
| `UtilityTaskCoordinator_Schedule` | `81832` | `0.87` | `0.0461 ms` | `0.0007 ms` | `0.0014 ms` | `1.9356 ms` | `64.109 ms` |
| `MobilityController` | `89321` | `0.95` | `0.0059 ms` | `0.0002 ms` | `0.0570 ms` | `0.0915 ms` | `12.408 ms` |
| `CombatAdapter` | `89321` | `0.95` | `0.0016 ms` | `0.0002 ms` | `0.0097 ms` | `0.0150 ms` | `4.527 ms` |
| `PacingController` | `89321` | `0.95` | `0.0025 ms` | `0.0003 ms` | `0.0010 ms` | `0.0061 ms` | `21.949 ms` |
| `BotLocomotionDriver_Total` | `93960` | `1.00` | `2.8160 ms` | `2.5872 ms` | `6.9126 ms` | `7.5788 ms` | `337.669 ms` |
| `UtilityTaskCoordinator_OnTick` | `89321` | `0.95` | `0.0174 ms` | `0.0023 ms` | `0.0612 ms` | `0.0998 ms` | `40.317 ms` |
| `MicroMoveEngine_OnTick` | `89321` | `0.95` | `0.9087 ms` | `0.0477 ms` | `3.7242 ms` | `4.0151 ms` | `72.581 ms` |
| `BotLocomotionDriver_NavAndObjectives` | `89321` | `0.95` | `0.8678 ms` | `0.8792 ms` | `1.6021 ms` | `2.0962 ms` | `126.343 ms` |
| `MovementArbitrator_ResolveAndApply` | `89321` | `0.95` | `0.9844 ms` | `0.9304 ms` | `1.7897 ms` | `2.1429 ms` | `152.171 ms` |
| `PerceptionAndIntelService` | `398406` | `4.24` | `0.0310 ms` | `0.0314 ms` | `0.0408 ms` | `0.0502 ms` | `25.293 ms` |
| `RadarTelemetryService` | `93960` | `1.00` | `0.0152 ms` | `0.0007 ms` | `0.0013 ms` | `0.5009 ms` | `20.210 ms` |
| `OnRoundEnd_AuditExport` | `18` | `0.00` | `0.1368 ms` | `0.1347 ms` | `0.1523 ms` | `0.1523 ms` | `0.152 ms` |

---

## 15. Comparação Orgânica: `match_20261230_081727` vs `match_20261230_125757`

| Métrica | MR12 Anterior (`match_20261230_081727`, 29 R) | MR12 Final (`match_20261230_125757`, 18 R) | Avaliação |
|---|---:|---:|---|
| Placar oficial | CT `16 × 13` TR (OT) | CT `5 × 13` TR | Encerramento natural em ambas |
| **`X7` `CANCELLED_FIREARM_CONFIRMED`** | `84.44% (76/90)` | **`88.33% (53/60)`** | **Salto decisivo (`0` `NOT_DEPLOYED`!)** |
| **`X7` `NOT_DEPLOYED` / `NO_FIREARM`** | `7/90` / `2/90` | **`0/60` / `0/60`** | **100% eliminado (`rd_max=70t`)** |
| **`MOV-01` `723->722` / `722->724` exhausted** | `2` planos (`R13`, `R26`) | **`0` / `0`** | **Eliminado nos alvos!** |
| **`MOV-01` outros portais exhausted** | `0` | `3` (`611->693`, `524->611`, `718->719`) | Resíduo migrou/exposto |
| **`MOV-01` `1139->1219` landed** | `100.00% (11/11)` | **`100.00% (5/5)`** | Preservado |
| `TR-02` `plans_completed` | `62.07% (18/29)` | `38.89% (7/18)` | `0` `OFF_ROUTE` em ambas |
| `CT-01` `plans_completed` | `100.00% (23/23)` | `100.00% (16/16)` | Preservado |
| `C4` `Defused` / `Begindefuse` | `8/14` | **`5/5`** | **`100.00%` (5/5) conversão!** |
| `PERF-10` tick P95 / P99 | `18.0275` / `21.4899 ms` | `24.1096` / `30.9351 ms` | Variância maior (spike `+63t` freeze) |
| `PERF-10` `PLUGIN_COMPONENT_SPIKE` | `8.33% (2/24)` | `11.11% (2/18)` | Predomínio `server.dll` |
| `FlashSafetyPolicy` aprovadas | `0/15` | `1/13` (barrada por parede) | `0` cegueiras aliadas |
| `post_buy_downgrades_count` | `0` | `1` | Verificar na próxima etapa |
| `MLMOVE` P95 / P99 / `NaN/Inf` | `2.868` / `2.969 ms` / `0` | `3.055` / `3.180 ms` / `0` | Estável |

---

## 16. Pendências Abertas e Limitações (`N/A` para Suporte Zero)

1. **`MOV-01` (3 novos portais residuais):** `R03` `611->693`, `R13` `524->611` e `R17` `718->719` atingiram `V4_RECOVERY_BUDGET_EXHAUSTED`.
2. **`PERF-10`:** **`CLIENT_CAPTURE_UNAVAILABLE`** (`0` amostras do cliente; não resolvido). O spike de `server.dll` (`218–299 ms`) ocorre a `delta_from_rstart = 63` ticks (`1.00 s` dentro do freeze time, fora da janela `<= 8` ticks de `EventRoundStart`). `RoundStartTransitionSpikes` ainda não é serializado em JSON (`N/A`).
3. **`UTL-01/02` flashes:** `0` flashes detonadas organicamente (`1/13` aprovada, bloqueada por parede no lançamento).
4. **Economia:** `1` `post_buy_downgrades_count` registrado (sem detalhe de registro em lista `records`).
5. **Qualidade de mira V4 (`aim_quality_status`):** `AIM_QUALITY_NOT_INSTRUMENTED` (`N/A`).

---

## 17. Tracker Mestre e Manifesto SHA-256

`CsBot_Master_Issues_Tracker.md` atualizado preservando os 19 itens mestres e todos os resíduos históricos (`HUMAN_HOMOLOGATED = NENHUM`).

| Artefato | Caminho Relativo | Tamanho | SHA-256 (64 chars) |
|---|---|---:|---|
| DLL Release Final | `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` | `5954560 B` | `e95426d0eb8c057933a0128c003b3f5bca37b3cbdbe783369f2463d3dfcb3b2b` |
| Preflight JSON | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/pre_match_preflight.json` | `738 B` | `02962598e64d2b695a00b10ebcf76d7016bc022b639f7eb41b40aa7bc073519d` |
| Termination Report | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/runner_termination_report.json` | `1445 B` | `278d15897075f3d465b2fa1f2942b563a06301c8a3a365e8a8610926759b6c4c` |
| Match Completed Flag | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/match_completed.flag` | `250 B` | `6cb52784ea2e1ed9395c5df060e8377c3a42d8a1ca19a1518fe18a8b5624230e` |
| Debug Markdown | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/debug_match_20261230_095804.md` | `1099928 B` | `09ae32c593230aae3a54126e925595075ea12ab185a578a70d842c47d60d1d9a` |
| Forensic Audit JSON | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/forensic_audit_report.json` | `118254 B` | `a3293de9b1c9915373641dfe0a5d6c236651cdc90cdaaea0d33f2b7750114739` |
| PERF-10 Correlation JSON | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/perf10_correlation_report.json` | `16624 B` | `ab18e3bf72bb2fc907b0f2a2d2b8061b3a354779c4934cd502a635cb2eedc51f` |
| PERF-10 Windows JSONL | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/perf10_latency_windows_match_20261230_125757.jsonl` | `2562156 B` | `d5aa81a5c19eb7510cb7f9fcdb7a5da268fbd0251645dd60d2ed80cc2d91099c` |
| Server Tick Latency JSON | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/server_tick_latency_audit.json` | `30487 B` | `8bacb9c0a048785729ecfef26aed58b6e7abc1c4ad5f163bccfdb2047e80a56e` |
| Component Latency JSON | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/csbot_component_latency_audit.json` | `6040 B` | `5ee1d4f37eb9feab51dd0fc338b95c271c2da1509d18bce85c1f4cc6b240bd65` |
| MLMOVE Latency JSON | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/mlmove_latency_audit.json` | `1261 B` | `3dd0cd0e109209221e840e7b6e8be8bc49a16f66693f602b4494977e64880ac4` |
| MLMOVE Audit JSON | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/mlmove_audit_on_20261230_132238.json` | `5033 B` | `04fe8f4cfe98b17ea6a7460ae2ea1f053c47692762e1eb37e94c9a1246d92918` |
| TR V4 Summary JSON | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/positioning_v4_full_route_summary.json` | `2780 B` | `2820d1af32269dbb3391cc13daf59b92652997d9882007b744ca89bc6d1ffcea` |
| TR V4 Events JSONL | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/positioning_v4_full_route_events_match_20261230_125757.jsonl` | `49158 B` | `3d2f8e210c8a1e9ef48a4ac949a8a9da99871ac076a23343d36c3ce3586e76f3` |
| TR V4 Tick Trace JSONL | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/positioning_v4_tick_trace_match_20261230_125757.jsonl` | `7200740 B` | `2e3e40216546cea7c23c52a4aa7cd4654e2036f6ff58eddb922e67f12826eaa3` |
| CT V4 Summary JSON | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/positioning_v4_ct_full_team_summary.json` | `2666 B` | `ea2eddcf697f48eebfb76f1352c5c1cf25ede6e71d11436bc84b4325606a0897` |
| CT Authority Audit JSON | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/positioning_v4_authority_audit_20261230_132238.json` | `791097 B` | `4801aa4508b44053f29ff8464d61f26492cd579cf1ba938421cd12386e236894` |
| CT Audio Defense JSON | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/ct_audio_defense_audit_20261230_132238.json` | `116138 B` | `5f3a018bbcc10e483b97d60b143d3b3501246d6b3e8941a8882605d0033284cf` |
| Utility Task Audit JSON | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/utility_task_audit_20261230_132238.json` | `574976 B` | `4a50c939596d969bab893090f198365c8fd535717cebe77c67c76bf2f6258901` |
| Utility Throw Audit JSON | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/utility_throw_audit_20261230_132238.json` | `110160 B` | `82d923538f44930e9690a48eef18c990edf778ebbb9430abe79864334a553b61` |
| Flash Safety JSON | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/flash_safety_contextual_audit.json` | `8742 B` | `0e8643997d4333c270e1d0ab3cbd49f2611fdcdb743bec045c5ef77506c8dc01` |
| TR-04 Summary JSON | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/freeze_time_c4_summary_match_20261230_125757.json` | `106395 B` | `72a7957f2fe8a986ecdf167d91521be7732ae8b3afc029c07ce6a616eba9dc37` |
| TR-04 Audit JSONL | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/freeze_time_c4_audit_match_20261230_125757.jsonl` | `5692767 B` | `1b7655b87281382a3abd3cfd4915f38e14020b2fc995a04681119021abcaee42` |
| OBS-01 Trace JSONL | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/decision_trace_audit_match_20261230_125757.jsonl` | `62053682 B` | `048e69aa81620f78873e975e01eb9b6988d4111fe87e5501256a1b31ffae442f` |
| Perception Audit JSON | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/perception_audit_20261230_132238.json` | `515 B` | `afe1472816910da2926dd3c87b16c0585b65f14ee1b7ae1fe6f531a0d62c8215` |
| Weapon Authority JSON | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/weapon_authority_audit_20261230_132238.json` | `637 B` | `5f02572a5d50d3af3c50e787414c13ab157a6d8302e0aba08a0ca5db300ee4f4` |
| Economy Audit JSON | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/economy_audit_20261230_132238.json` | `65394 B` | `7d756ef85aba59b7116a7eb42c3cf86213a071798bdd1241f92a1ab88b53abd3` |
| Duel Telemetry JSON | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/duel_telemetry_20261230_132238.json` | `401885 B` | `bcd96c1c7e30a5e928a5f752d87baea4249b3c892a7f5543656e5ab5a22ab733` |
| Runtime Events JSON | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/runtime_events_audit_20261230_125805.json` | `4278 B` | `154547b3e329cdef4a99be02e28a85f64b6d80dc57f5d8d437a1ccb322a63fb2` |
| Server Stdout Log | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/server_stdout.log` | `7467476 B` | `6e020b734ab29067d0c00732e779ac950fbc608384f822916dd790bd9277dba5` |
| Server Stderr Log | `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/server_stderr.log` | `2169 B` | `5003f0bc53b55f4efda3d63415098b231d31c741cc47a546034e90cb96879a5d` |

---

## 18. Veredito Final e Parada Obrigatória (Regra `08`)

- **Veredito Canônico:** **`FINAL_PREHOMOLOGATION_PARTIAL`**
- **Classificação por requisito:** `X7`, `TR-04`, `CT-01`, `OBS-01`, `MLMOVE`, `AUTH-03`, `Percepção`, `C4`, `1139->1219` = **`PASS_ORGANIC_OBSERVED`** | `MOV-01`, `TR-02`, `UTL-01/02`, `ECON` = **`PARTIAL_ORGANIC`** | `PERF-10` = **`INSUFFICIENT_EVIDENCE`** (`CLIENT_CAPTURE_UNAVAILABLE` + spike `+63t` no freeze).
- **Rótulo de Revisão:** **`AGENT_REVIEWED`** (`HUMAN_HOMOLOGATED = NENHUM`)
- **Alterações de código nesta missão:** **`false`** | **Segunda MR12:** **`false`**
- **Subagentes ativos:** **`0`** | **Processos CS2 dedicados ativos:** **`0`**
- **Parada obrigatória (Regra `08`):** aguardando autorização explícita do usuário para iniciar homologação prática ou tratar os resíduos remanescentes (`611->693`/`524->611`/`718->719`, spike `PERF-10` em `t_round_start + 63t` com captura pareada do cliente, `1` downgrade econômico).
