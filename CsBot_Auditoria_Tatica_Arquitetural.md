# Auditoria Tática, de Movimentação, Arquitetural e de Latência — CsBot

- **Modo de execução:** `DIAGNÓSTICO FORENSE + READ-ONLY` (zero alterações de código de produção, `src/`, `tests/`, `MapProfiles/`, binários nativos, ONNX ou `ai_competitive.cfg` original)
- **Rótulo de revisão:** `AGENT_REVIEWED` (nenhuma chancela humana `APPROVED_BY_USER` foi emitida ou solicitada nesta execução)
- **Natureza dos dados:** `REAL` (medições diretas de servidor dedicado CS2, código-fonte real e artefatos no disco; eventuais projeções/recomendações marcadas como `INFERRED`)
- **Mapa / Formato:** `de_mirage` / `MR12` (`mp_maxrounds 24`)
- **Diretório de evidências:** `reports/melhorias_pro/melhoria_pro_v3/tactical_arch_audit/`
- **Veredito preliminar:** `AUDIT_COMPLETE_WITH_RECOMMENDATIONS` (encerramento formal na Seção 17)

---

## 1. Sumário Executivo

- **Escopo cumprido integralmente em modo `READ-ONLY`:** zero arquivos de código de produção (`src/`, `tests/`, `MapProfiles/`, DLLs, ONNX ou `ai_competitive.cfg` original) foram alterados. O arquivo temporário `ai_competitive_notv_tmp.cfg` (`tv_enable 0`) foi criado apenas durante os testes comparativos/MR12 e removido automaticamente no `finally`.
- **Evidências reais coletadas nesta sessão:**
  - Baseline e hashes SHA-256 (`6/6` artefatos protegidos intactos; `CsBotManager.dll` local == servidor).
  - Comparação controlada `CSTV ON` vs `CSTV OFF` (`45s` cada) + partida competitiva completa **MR12 (`23` rounds oficiais, `CT 13–10 TR`, `128.475` ticks, `0` exceções/crashes, `32.114` inferências MLMOVE com `0` NaN/Inf, `0` replays presos, `0` inconsistências físicas, `0` aliados cegados)**.
  - Auditoria estática determinística de `171` arquivos `.cs` (`115.501` LOC, excl. `bin/`/`obj/`) + auditoria arquitetural forense (`AUTH-01..07`, `PERF-01..09`, `MAP-01..09`, `ARQ-01..04`, `MOD-01..03`).
- **Principais descobertas críticas:**
  1. **`AUTH-01` (P0 — confirmado no disco):** `IsV4ControlledSlot` e `TryAuthorizeExternalWeaponWriterForV4` omitem `_positioningV4CtCoordinator` (CT V4), abrindo concorrência direta com `BotLocomotionDriver.UpdateTick` e writers de arma; na partida real houve **`60.044` escritas de arma suprimidas** no lado TR V4 (`MOV-01`), provando disputa crônica de autoridade.
  2. **`MAP-01` (P1 — confirmado no disco):** `TrMacroPivotController.BombACenter` está hardcoded em `(-1160, -2150, -168)` — **`761.64u` deslocado** do centro real do Site A em `src/CsBotManager/MapProfiles/de_mirage.json` `(-400, -2100, -170)`, afetando classificação de C4 mais próxima e pivô macro.
  3. **`PERF-01` / `PERF-02` / `LAT-01` (P1 — confirmados em código + runtime):** desativar CSTV (`tv_enable=0`) **não resolveu** jitter/tail latency no MR12 completo (`P95 = 24.85 ms`, `P99 = 30.47 ms`, `13.76%` > `20ms` vs `3.04%` na partida anterior `tv_enable=1`). O gargalo real está no plugin: `BotLocomotionDriver_Total` (`402.56s`), `MovementArbitrator_ResolveAndApply` (`137.20s`), `MicroMoveEngine_OnTick` (`117.93s`) e spikes `max = 107.72 ms` (`PositioningV4_TR` fazendo `7.494` `File.AppendAllText` síncronos!).
  4. **`TAC-01` (P1 — runtime):** **100% dos 12/12 tracks CT fora de `VALID_HOLD`/`TACTIC_FOLLOWED`** foram exclusivamente no spot `mid_connector_top_hold_underpass` (`WINDOW_CONTROL = 5/12 = 41.67%`, `MID_CONTROL = 6/11 = 54.55%`), enquanto âncoras e rotadores tiveram `100%`.
  5. **`TAC-03` (P1 — runtime):** colapso de portfólio de utilitárias TR — **`25/25` (100%) foram smokes**, sendo **`23/25` (92%)** o único lineup `tr_a_ct_smoke_from_ramp_staging` (`5` lançadas/detonadas, `3` com efeito), com **`0` flashes, `0` molotovs e `0` HEs TR** executadas apesar da economia ter comprado `161` smokes, `154` flashes, `44` molotovs e `50` HEs na soma dos 2 times.
  6. **`TAC-04` (P1 — runtime):** **`8/23` rounds (`34.8%`) encerraram por `TargetSaved`** e apenas `3/23` (`13.0%`) tiveram C4 plantada (`2 BombDefused`, `1 TargetBombed`), mais `3` travamentos não recuperados em V4 TR (`V4_RECOVERY_BUDGET_EXHAUSTED`).
  7. **Controles positivos confirmados:** mira calibrada na altura da cabeça (`112/140 = 80.0%` headshot kills, erro vertical médio `+0.35°`, `native_stomach_aim_bias_detected = false`), `0` vazamento de coordenadas ocultas em `ct_audio_defense_audit`, `0` falsos negativos na `FlashSafetyPolicy`, `0` inconsistências físicas e `0` replays presos em `37` arremessos confirmados.

---

## 2. Baseline, Integridade e Ambiente de Execução

Fonte verificável: `reports/melhorias_pro/melhoria_pro_v3/tactical_arch_audit/baseline_manifest.json` (`data_nature: REAL`).

### 2.1 Hardware e Ambiente

| Item | Valor observado |
|---|---|
| CPU | `Intel(R) Xeon(R) CPU E5-2660 v3 @ 2.60GHz` (`10C / 20T`) |
| RAM | `32 GB` |
| GPU | `AMD Radeon RX 6600M (8 GB)` |
| Processos `cs2.exe -dedicated` pré-execução | `0` |
| Processos cliente `cs2.exe` pré-execução | `0` |
| Estado Git inicial (arquivos dirty/untracked) | `166` (snapshot em `reports/melhorias_pro/melhoria_pro_v3/tactical_arch_audit/git_status_start.txt`) |

### 2.2 Flags de Execução

| Flag / Parâmetro | Valor |
|---|---|
| `CSBOT_POSITIONING_SHADOW_DISABLED` | `true` |
| `CSBOT_POSITIONING_V4_ENABLED` | `true` |
| `CSBOT_POSITIONING_V4_FULL_ROUTE_ENABLED` | `true` |
| `CSBOT_POSITIONING_V4_TR_TWO_BOT_ENABLED` | `true` |
| `CSBOT_POSITIONING_V4_CT_FULL_TEAM_ENABLED` | `true` |
| `CSBOT_POSITIONING_V4_CT_FIVE_BOT_ENABLED` | `true` |
| `CSBOT_POSITIONING_V4_CT_ROTATION_ENABLED` | `true` |
| `MLMOVE` | `ON` (`16 Hz`) |
| Mapa / Formato | `de_mirage` / `MR12` |

### 2.3 Hashes SHA-256 Verificados no Disco (64 caracteres hexadecimais)

| Artefato | Caminho lógico | SHA-256 | Match |
|---|---|---|---|
| `CsBotManager.dll` (local) | `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` | `296a8f9f5d572f98a64ae7156091399b0f4d936e3f76d9808ffc60f2ad6ba1af` | `true` |
| `CsBotManager.dll` (servidor) | `plugins/CsBotManager/CsBotManager.dll` (servidor dedicado) | `296a8f9f5d572f98a64ae7156091399b0f4d936e3f76d9808ffc60f2ad6ba1af` | `true` |
| `BotAimImprover.dll` (ativo) | `plugins/BotAimImprover/BotAimImprover.dll` (servidor dedicado) | `2bf55530fb85ff7ad5c6750fb7984309f4e0e6f0e6b09c9963eb0409d5077cd6` | `true` |
| `server.dll` | `game/csgo/bin/win64/server.dll` (servidor dedicado) | `c30c577958c46dacb8558a0187494e40ad1e1131b0b77ea561de143e12a98026` | `true` |
| `ai_competitive.cfg` (original preservado) | `game/csgo/cfg/ai_competitive.cfg` (servidor dedicado) | `dd5842f17c5a484aa7714a1802b6e4dd61575c45678b162d4252ec03c4419b9e` | `true` |
| `BotController.dll` (protegido 1/6) | `addons/BotController/bin/win64/BotController.dll` | `c957e7cdec12a0e8ee20cb45c18bd1f16d2dfeebf5b5f2324a3adbfabb314756` | `true` |
| `BotControllerApi.dll` (protegido 2/6) | `shared/BotControllerApi/BotControllerApi.dll` | `d0fe3c696654de54c4bb31341cf7e02c6414108e97295ed99e9663fc653f7849` | `true` |
| `BotControllerImpl.dll` (protegido 3/6) | `plugins/BotControllerImpl/BotControllerImpl.dll` | `3e5cea0532c30b416bb23626b111b22ffdbf63ed251decf7bc91c5705b83b1e2` | `true` |
| `mlmove_de_mirage.onnx` (protegido 4/6) | `models/mlmove_de_mirage.onnx` (servidor dedicado) | `6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522` | `true` |
| `cs2_flash_ballistics.json` (protegido 5/6) | `src/CsBotManager/MapProfiles/cs2_flash_ballistics.json` | `155702d6988a98e7e80c8be085025cbbfc1ea7751cb76e334451e0b58727f879` | `true` |
| `de_mirage_lineups.json` (protegido 6/6) | `src/CsBotManager/MapProfiles/de_mirage_lineups.json` | `36304c43fcb11d972b6492d552235f219698c3dab7b88f1427379cd16bc9cd52` | `true` |

---

## 3. Comparação Controlada CSTV (`tv_enable 1` vs `tv_enable 0`)

Fonte verificável: `reports/melhorias_pro/melhoria_pro_v3/tactical_arch_audit/cstv_comparison.json` (`data_nature: REAL`, mesma DLL `296a8f9f5d572f98a64ae7156091399b0f4d936e3f76d9808ffc60f2ad6ba1af`, `client_cs2_count = 0` → `CLIENT_LATENCY_NOT_MEASURED`). A execução `tv_enable 0` usou apenas o arquivo temporário `ai_competitive_notv_tmp.cfg` (`tmp_cfg_deleted: true`), preservando intacto `ai_competitive.cfg` (`dd5842f17c5a484aa7714a1802b6e4dd61575c45678b162d4252ec03c4419b9e`).

### 3.1 Tabela Comparativa (Paired + Referência Histórica `tv_enable 1`)

| Métrica | `cstv_on` (esta sessão, `tv_enable=1`) | `cstv_off` (esta sessão, `tv_enable=0`) | Ref. histórica `prev_after_full_standard` (`tv_enable=1`) | Ref. histórica `prev_after_full_detailed` (`tv_enable=1`) | Delta `cstv_off` vs `cstv_on` |
|---|---|---|---|---|---|
| Duração medida / Ticks | `45.32s` / `2879` | `45.30s` / `2879` | `N/D` / `2879` | `N/D` / `2879` | `0` ticks |
| Bots médios ativos | `10.00` | `9.36` | `9.43` | `9.52` | `-0.64` bot |
| Tickrate efetivo (Hz) | `63.53` | `63.56` | `63.69` | `63.66` | `+0.03 Hz` |
| Tick wall Δ P50 (ms) | `14.5845` | `15.0414` | `15.0297` | `15.1598` | `+0.4569 ms` (`+3.1%`) |
| Tick wall Δ P95 (ms) | `19.4325` | `19.2177` | `19.7013` | `19.0922` | `-0.2148 ms` (`-1.1%`) |
| Tick wall Δ P99 (ms) | `67.8311` | `26.7917` | `26.5542` | `25.0561` | `-41.0394 ms` (`-60.5%`) |
| Tick wall Δ Max (ms) | `120.5733` | `288.1884` | `167.6269` | `128.2394` | `+167.6151 ms` (outlier) |
| Ticks > budget (`15.625ms`) | `1312/2879` (`45.571%`) | `1410/2879` (`48.975%`) | `1394/2879` (`48.420%`) | `1396/2879` (`48.489%`) | `+3.404 pp` |
| Ticks > `20 ms` | `119/2879` | `74/2879` | `128/2879` | `92/2879` | `-45` (`-37.8%`) |
| Ticks > `31.25 ms` | `40/2879` | `20/2879` | `20/2879` | `15/2879` | `-20` (`-50.0%`) |
| Spikes `>24ms` ou GC Gen2 | `61` | `33` | `N/D` | `N/D` | `-28` (`-45.9%`) |
| Overrun acumulado (ms) | `4974.155` | `4298.543` | `4054.522` | `3985.345` | `-675.612 ms` (`-13.6%`) |
| `OnTick_Total` P50 / P95 / P99 (ms) | `4.212 / 12.232 / 49.866` | `3.942 / 11.778 / 19.339` | `N/D` | `N/D` | P99 `-30.527 ms` (`-61.2%`) |
| `MLMOVE` P50 / P95 / Max (ms, `1127` infs) | `2.889 / 3.215 / 4.923` | `2.861 / 3.127 / 3.966` | `2.851 / 3.125 / 3.636` | `2.876 / 3.165 / 3.687` | estável (`~0.03–0.09 ms`) |
| CPU equivalente (cores) / host | `0.934` (`4.67%` de `20T`) | `0.949` (`4.74%` de `20T`) | `N/D` | `N/D` | `+0.015` core |
| CPU processo OS avg (`1 core` = `100%`) | `102.25%` (`max 212.45%`) | `91.17%` (`max 227.28%`) | `101.81%` | `95.61%` | `-11.08 pp` (`-10.8%`) |
| GC `Gen0 / Gen1 / Gen2` | `492 / 76 / 1` | `375 / 34 / 0` | `388 / 27 / 0` | `334 / 42 / 0` | `-117 / -42 / -1` |
| Heap gerenciado avg / peak (MB) | `30.71 / 38.61` | `29.25 / 37.48` | `29.96 / 36.17` | `28.46 / 35.35` | `-1.46 / -1.13 MB` |
| RSS OS avg / peak (MB) | `1276.42 / 1413.23` | `1290.02 / 1411.75` | `1299.30 / 1425.52` | `1287.13 / 1406.06` | `+13.60 / -1.48 MB` |
| Overhead profiler (µs/tick) | `0.866` | `0.933` | `N/D` | `N/D` | `+0.067 µs` |

### 3.2 Breakdown `OnTick` por Componente (`45s` / `2880` chamadas)

| Componente | `cstv_on` Total (ms) | `cstv_on` P50 / P95 / P99 / Max (ms) | `cstv_off` Total (ms) | `cstv_off` P50 / P95 / P99 / Max (ms) |
|---|---|---|---|---|
| `OnTick_Total` | `18264.85` | `4.212 / 12.232 / 49.866 / 208.221` | `16273.88` | `3.942 / 11.778 / 19.339 / 204.035` |
| `BotLocomotionDriver_Total` | `12504.17` | `2.683 / 9.991 / 32.134 / 90.614` | `10597.06` | `2.388 / 9.544 / 16.487 / 69.790` |
| `MovementArbitrator_ResolveAndApply` | `5855.27` | `1.086 / 4.754 / 18.254 / 85.345` | `4280.26` | `0.953 / 4.397 / 12.688 / 68.924` |
| `BotLocomotionDriver_NavAndObjectives` | `3466.45` | `1.024 / 2.024 / 9.154 / 25.526` | `3248.91` | `0.859 / 2.330 / 9.202 / 21.562` |
| `MicroMoveEngine_OnTick` | `2863.15` | `0.043 / 3.929 / 4.406 / 19.570` | `2758.49` | `0.043 / 3.752 / 4.301 / 19.446` |
| `PositioningV4_TR` | `998.92` | `0.315 / 0.840 / 1.135 / 109.756` | `993.37` | `0.312 / 0.812 / 1.087 / 108.728` |
| `OpeningRouteAndShadow` | `1037.57` | `0.268 / 0.598 / 0.920 / 4.745` | `987.68` | `0.266 / 0.529 / 0.900 / 2.530` |
| `PositioningV4_CT` | `867.46` | `0.001 / 0.848 / 1.012 / 32.592` | `849.84` | `0.001 / 0.828 / 0.986 / 31.406` |
| `RadarTelemetryService` | `852.41` | `0.261 / 0.437 / 0.875 / 2.531` | `851.66` | `0.261 / 0.414 / 0.857 / 2.990` |
| `UtilityTaskCoordinator_Schedule` | `160.49` | `0.001 / 0.002 / 1.082 / 54.981` | `158.09` | `0.001 / 0.002 / 1.023 / 55.039` |
| `MobilityController` | `17.55` | `0.000 / 0.055 / 0.067 / 0.999` | `18.16` | `0.000 / 0.051 / 0.059 / 2.017` |
| `CombatAdapter` | `8.83` | `0.000 / 0.009 / 0.010 / 4.569` | `8.87` | `0.000 / 0.009 / 0.013 / 4.432` |

### 3.3 Interpretação Técnica (Sem Causalidade Indevida)

- **Não é possível atribuir causalidade exclusiva ao CSTV** com apenas 45s por condição:
  1. `cstv_on` rodou com `active_bots_avg = 10.00` e sofreu `1` coleta `GC Gen2` (`76` Gen1, `492` Gen0), enquanto `cstv_off` rodou com `9.36` bots e `0` Gen2 (`34` Gen1, `375` Gen0).
  2. Duas execuções anteriores com `tv_enable=1` na mesma DLL (`prev_after_full_standard` e `prev_after_full_detailed`) já registraram `P99 = 26.5542 ms` e `25.0561 ms` (`>31.25ms = 20` e `15`), virtualmente idênticos ao `cstv_off` (`26.7917 ms`, `>31.25ms = 20`).
  3. O custo dominante comprovado está **dentro do próprio plugin** (`BotLocomotionDriver_Total = 10.6–12.5s` e `MovementArbitrator_ResolveAndApply = 4.3–5.9s` em 45s, com spikes `max = 108.7–109.8 ms` em `PositioningV4_TR` — compatível com o I/O síncrono identificado em `PERF-01` e as alocações em `PERF-02`).
  4. `cstv_off` apresentou `max = 288.1884 ms` (pico isolado), portanto desativar CSTV **não elimina** spikes de cauda oriundos do plugin ou do host. A partida MR12 completa com `tv_enable 0` (Seção 4) fornece amostra mais longa (`~90k` ticks) para reforçar o comparativo.

---

## 4. Visão Geral da Partida Competitiva MR12 (`tv_enable 0`)

Fontes verificáveis: `reports/melhorias_pro/melhoria_pro_v3/tactical_arch_audit/tactical_audit_summary.json` e `reports/melhorias_pro/melhoria_pro_v3/tactical_arch_audit/match_mr12/artifacts_manifest.json` (`data_nature: REAL`, `232` artefatos coletados).

### 4.1 Resultado, Estabilidade e Telemetria Geral

| Métrica | Valor observado |
|---|---|
| Rounds oficiais / Placar final | `23` (`CT 13–10 TR`, marcador `[FIM_PARTIDA] = true`) |
| `tv_enable` / `tmp_cfg_deleted` | `0` (`ai_competitive_notv_tmp.cfg`) / `true` |
| `client_cs2_count` / Latência cliente | `0` / `CLIENT_LATENCY_NOT_MEASURED` |
| DLL carregada (`build_dll_sha256`) | `296a8f9f5d572f98a64ae7156091399b0f4d936e3f76d9808ffc60f2ad6ba1af` |
| Exceções (`debug_match` / `stdout`) | `0` / `0` |
| Motivos de fim de round | `CTsWin: 9`, `TargetSaved: 8` (`34.8%`), `TerroristsWin: 3`, `BombDefused: 2`, `TargetBombed: 1` (`19/23 = 82.6%` vitórias do lado CT somando os 2 halves: 1º half `9–3`, 2º half `10–1`; placar final por equipe `CT 13–10 TR`, reforçando `TAC-03`/`TAC-04`) |
| `MLMOVE` inferências / NaN/Inf (in/out) | `32.114` / `0` / `0` (`p50=2.812 ms`, `p95=2.962 ms`, `p99=3.171 ms`, `max=7.989 ms`) |
| Reconciliação `MicroMove` | `published=38.510`, `direct_wins=25.014`, `suppressed=13.496`, `hyst=3.435`, `applied=28.449`, `residual=0` |
| Duelos (`duel_telemetry`) | `473` encontros, `172` finalizados (`113W / 59L = 65.7%`), `counter_strafe_braked = 69.05%`, `p50_acq = 156.2 ms`, `erro inicial médio = 3.9°` |
| Forensics de mira | `165/446 = 37.0%` head hits, `39/446 = 8.74%` stomach hits, `112/140 = 80.0%` headshot kills, `pitch médio vs cabeça = +0.35°`, `native_stomach_aim_bias_detected = false` |
| Percepção auditiva CT (`ct_audio_defense`) | `134` avaliações, `hidden_enemy_coordinates_exposed = false` (`IsolatedStep: 42`, `VisualConfirmedContact: 75`, `SustainedActivity: 7`, `SuspectedFake: 6`, `EstimatedMultiSource: 4`) |
| Economia pós-compra (`46` registros time×round) | `161` smokes, `154` flashes, `44` molotovs, `50` HEs, `3` downgrades pós-compra |

### 4.2 Latência do Servidor MR12 (`tv_enable=0`) vs Referência MR12 (`tv_enable=1`)

| Métrica | MR12 `tv_enable=0` (esta auditoria) | MR12 ref. `tv_enable=1` (`flash_latency_closure`) | Comparação |
|---|---|---|---|
| Ticks medidos / Duração parede | `128.475` / `2062.31s` (`34m22s`) | `91.790` / `1476.23s` (`24m36s`) | `+40.0%` ticks |
| Tickrate efetivo / Bots médios | `62.28 Hz` / `7.25` | `62.17 Hz` / `7.11` | `+0.11 Hz` |
| Tick wall Δ `P50 / P95 / P99 / Max` (ms) | `15.090 / 24.852 / 30.471 / 2849.391` | `15.466 / 18.143 / 27.327 / 2645.952` | P95 `+37.0%`, P99 `+11.5%` |
| Ticks > budget (`15.625 ms`) | `60.651/128.475` (`47.208%`) | `45.479/91.790` (`49.547%`) | `-2.339 pp` |
| Ticks > `20 ms` / > `31.25 ms` | `17.678` (`13.76%`) / `1.567` (`1.22%`) | `2.786` (`3.04%`) / `447` (`0.49%`) | mais cauda no run longo |
| GC `Gen0 / Gen1 / Gen2` | `15.521 / 917 / 22` | `11.936 / 539 / 17` | proporcional + picos |
| CPU equivalente / host (`20T`) | `0.795` core (`3.98%`) | `0.785` core (`3.93%`) | equivalente |
| RSS OS avg / peak (MB) | `1578.75 / 1669.32` | `N/D` | — |

**Top componentes acumulados no `OnTick` (MR12 `tv_enable=0`):** `OnTick_Total = 570.16s` (`p50=3.511, p95=7.491, p99=9.033, max=420.576 ms`); `BotLocomotionDriver_Total = 402.56s` (`70.6%`); `MovementArbitrator_ResolveAndApply = 137.20s` (`24.1%`); `BotLocomotionDriver_NavAndObjectives = 132.34s` (`23.2%`); `MicroMoveEngine_OnTick = 117.93s` (`20.7%`); `OpeningRouteAndShadow = 45.30s`; `RadarTelemetryService = 39.45s`; `PositioningV4_CT = 16.28s` (`max=112.752 ms`); `PositioningV4_TR = 14.28s` (`max=107.719 ms`); `UtilityTaskCoordinator_Schedule = 6.90s` (`max=54.775 ms`).

> **Conclusão `LAT-01`:** desligar CSTV **não eliminou** picos de cauda nem ticks acima de `20 ms` (`13.76%` em `tv_enable=0` vs `3.04%` em `tv_enable=1`). Não é recomendado desativar `tv_enable` permanentemente com base nesta evidência; atacar `PERF-01..04` no plugin oferece ganho estrutural comprovado.

---

## 5. Frente A1 — Auditoria de Posicionamento CT por Round

Fonte verificável: `reports/melhorias_pro/melhoria_pro_v3/tactical_arch_audit/tactical_audit_summary.json` (`a1_ct_positioning`).

### 5.1 Resumo Executivo CT V4 e Classificação Canônica (`115` tracks = `23 rounds × 5 bots`)

- **`v4_ct_summary`:** `23/23` `initial_5_of_5_commits`, `13` planos completados (`11` full team, `2` degradados), **`10` planos cancelados coletivamente** (`8` `DEGRADED_COVERAGE_UNSAFE_COMBAT_PREEMPTION`, `2` `CT_GLOBAL_DEADLINE_EXCEEDED`), **`0` violações** (`knife_at_risk`, `duplicate_destination`, `partial_commit`, `simultaneous_five_ct_rotations`, `simultaneous_site_abandonments`, `ownership_gap_ticks`, `dual_owner_ticks`, `egress_capacity`, `cleanup_failures`).
- **Intenções efetivamente cometidas pelo V4 CT (versus IGL):** apenas `STANDARD_2A_1MID_2B: 12` e `PASSIVE_DEFAULT: 11` (`rotation_events = 0`), embora o IGL no `debug_match` tenha pedido `HEAVY_PALACE_RAMP_A`, `HEAVY_ANCHOR_B` e `ECO_STACK_GAMBLE_B` (`TAC-06`).
- **Estágios autoritativos CT:** `OrdersPublished=115`, `OrdersConsumed=115`, `MovementObserved=115`, `Progressing=115`, `Arrived=103/115 (89.57%)`, `FacingSector=92/115 (80.00%)`, `Held=83/115 (72.17%)`, `Terminal_Held=61`, `Terminal_Cancelled=16` (`ENEMY_VISIBLE_INTERRUPTION`).
- **Tags canônicas (`115` tracks CT):** `VALID_HOLD: 88` (`76.5%`), `TACTIC_FOLLOWED: 15` (`13.0%`), `TACTIC_PARTIALLY_FOLLOWED: 6` (`5.2%`), `AUTHORIZED_REPOSITION: 6` (`5.2%`), `FAILED_TO_REACH: 0`, `JUSTIFIED_ROTATION: 0`, `UNJUSTIFIED_ABANDONMENT: 0`, `INSUFFICIENT_EVIDENCE: 0`.

### 5.2 Desempenho por Papel CT (`TAC-01` e `TAC-02`)

| Papel CT | Tracks | Seguido/Hold | Taxa | Distância movida média | P50 `min_dist_dest_2d` | Tags |
|---|---|---|---|---|---|---|
| `A_ANCHOR` | `23` | `23/23` | `100.0%` | `1067.4u` | `36.4u` | `VALID_HOLD: 17, TACTIC_FOLLOWED: 6` |
| `B_ANCHOR` | `23` | `23/23` | `100.0%` | `1203.9u` | **`149.2u`** (`23/23 > 100u`) | `VALID_HOLD: 18, TACTIC_FOLLOWED: 5` (`TAC-02`) |
| `CONNECTOR_ROTATOR` | `12` | `12/12` | `100.0%` | `895.0u` | `25.7u` | `VALID_HOLD: 10, TACTIC_FOLLOWED: 2` |
| `FLEX_ROTATOR` | `23` | `23/23` | `100.0%` | `1072.4u` | `24.6u` | `VALID_HOLD: 23` |
| `SUPPORT` | `11` | `11/11` | `100.0%` | `895.1u` | `25.7u` | `VALID_HOLD: 9, TACTIC_FOLLOWED: 2` |
| `MID_CONTROL` | `11` | `6/11` | **`54.55%`** | `1277.5u` | `75.8u` | `VALID_HOLD: 6, TACTIC_PARTIALLY_FOLLOWED: 3, AUTHORIZED_REPOSITION: 2` (`TAC-01`) |
| `WINDOW_CONTROL` | `12` | `5/12` | **`41.67%`** | `1190.6u` | **`650.4u`** | `VALID_HOLD: 5, TACTIC_PARTIALLY_FOLLOWED: 3, AUTHORIZED_REPOSITION: 4` (`TAC-01`) |

- **Achado cirúrgico `TAC-01`:** **12 de 12** tracks CT que não atingiram `VALID_HOLD`/`TACTIC_FOLLOWED` em toda a partida pertenciam exclusivamente ao destino `mid_connector_top_hold_underpass` (`6` interrompidos por `ENEMY_VISIBLE_INTERRUPTION` em trânsito e `6` ainda em `Progressing` com `226.6–1180.4u` restantes).
- **Achado cirúrgico `TAC-02`:** `23/23` tracks `B_ANCHOR` (`ct_b_site_market_crossfire_1868`) pararam sistematicamente entre `142.9u` e `149.7u` do destino e mesmo assim receberam status `Arrived` / `VALID_HOLD`.

### 5.3 Panorama Round a Round (`R01–R23`, Incl. `TAC-05`)

| Round | Placar pós | Vencedor (`motivo`) | Tags CT V4 (`5` bots) | IGL CT (`decision_id`) | Observação |
|---|---|---|---|---|---|
| `R01` | `0-1` | TR (`TerroristsWin`) | `VALID_HOLD:5` | `R3_CT_CT_ECO_STACK_GAMBLE_A_3ff42a` | — |
| `R02` | `1-1` | CT (`TargetSaved`) | `VALID_HOLD:4, PARTIAL:1` | `R4_CT_CT_STANDARD_2_1_2_BALANCED_45d5aa` | `MID_CONTROL` `226.6u` (`mid_connector_top_hold_underpass`) |
| `R03` | `2-1` | CT (`BombDefused`) | `VALID_HOLD:4, PARTIAL:1` | `R5_CT_CT_2_1_2_HEAVY_ANCHOR_B_c6d5b6` | `WINDOW_CONTROL` `650.4u` (`mid_connector_top_hold_underpass`) |
| `R04` | `3-1` | CT (`TargetSaved`) | `VALID_HOLD:5` | `R6_CT_HEAVY_PALACE_RAMP_A_1dba62` | — |
| `R05` | `4-1` | CT (`CTsWin`) | `VALID_HOLD:3, FOLLOWED:1, REPOS:1` | `R7_CT_STANDARD_2_1_2_BALANCED_290bbb` | `WINDOW_CONTROL` contato visual (`956.2u`) |
| `R06` | `4-2` | TR (`TerroristsWin`) | `VALID_HOLD:4, PARTIAL:1` | `R8_CT_STANDARD_2_1_2_BALANCED_fac61a` | `MID_CONTROL` `226.6u` |
| `R07` | `5-2` | CT (`CTsWin`) | `VALID_HOLD:3, FOLLOWED:1, REPOS:1` | `R9_CT_HEAVY_ANCHOR_B_253210` | `WINDOW_CONTROL` contato visual (`892.5u`) |
| `R08` | `5-3` | TR (`TerroristsWin`) | `VALID_HOLD:5` | `R10_CT_HEAVY_PALACE_RAMP_A_1edf43` | — |
| `R09` | `6-3` | CT (`TargetSaved`) | `VALID_HOLD:3, FOLLOWED:1, REPOS:1` | `R11_CT_STANDARD_2_1_2_BALANCED_22c000` | `WINDOW_CONTROL` contato visual (`882.5u`) |
| `R10` | `7-3` | CT (`CTsWin`) | `VALID_HOLD:3, FOLLOWED:1, PARTIAL:1` | `R12_CT_STANDARD_2_1_2_BALANCED_5ad551` | `MID_CONTROL` `1009.9u` |
| `R11` | `8-3` | CT (`CTsWin`) | `VALID_HOLD:5` | `R13_CT_HEAVY_ANCHOR_B_739b20` | — |
| `R12` | `9-3` | CT (`TargetSaved`) | `VALID_HOLD:5` | `R14_CT_HEAVY_PALACE_RAMP_A_19f65b` | virada de lado (`CT 9–3 TR`) |
| `R13` | `4-9` | CT (`TargetSaved`) | `VALID_HOLD:5` | `R15_CT_ECO_STACK_GAMBLE_B_d4d992` | pistol 2º half (IGL pediu stack B; V4 usou `STANDARD`/`PASSIVE`) |
| `R14` | `5-9` | CT (`CTsWin`) | `VALID_HOLD:2, FOLLOWED:2, REPOS:1` | `R16_CT_HEAVY_ANCHOR_B_355325` | `MID_CONTROL` contato visual (`648.5u`) |
| `R15` | `6-9` | CT (`CTsWin`) | `VALID_HOLD:2, FOLLOWED:2, PARTIAL:1` | `R17_CT_STANDARD_2_1_2_BALANCED_5c37c5` | `WINDOW_CONTROL` `1180.4u` |
| `R16` | `6-10` | TR (`TargetBombed`) | `VALID_HOLD:5` | `R18_CT_HEAVY_PALACE_RAMP_A_9b73f1` | única explosão C4 |
| `R17` | `7-10` | CT (`TargetSaved`) | `VALID_HOLD:5` | **`R19_CT_STANDARD_2_1_2_BALANCED_0a8cee`** | **`TAC-05`: `decision_id` repetido em R18** |
| `R18` | `8-10` | CT (`TargetSaved`) | `VALID_HOLD:5` | **`R19_CT_STANDARD_2_1_2_BALANCED_0a8cee`** | **`TAC-05`: mesmo `decision_id` de R17 (CT e TR)** |
| `R19` | `9-10` | CT (`CTsWin`) | `VALID_HOLD:3, FOLLOWED:1, REPOS:1` | **`R21_CT_HEAVY_ANCHOR_B_80014b`** | **`TAC-05`: `decision_id` repetido em R20** |
| `R20` | `10-10` | CT (`CTsWin`) | `VALID_HOLD:2, FOLLOWED:2, REPOS:1` | **`R21_CT_HEAVY_ANCHOR_B_80014b`** | **`TAC-05`: mesmo `decision_id` de R19 (CT e TR)** |
| `R21` | `11-10` | CT (`BombDefused`) | `VALID_HOLD:5` | `R23_CT_HEAVY_PALACE_RAMP_A_a0e1a0` | 2º defuse bem-sucedido |
| `R22` | `12-10` | CT (`TargetSaved`) | `VALID_HOLD:5` | `R24_CT_STANDARD_2_1_2_BALANCED_6cf804` | — |
| `R23` | `13-10` | CT (`CTsWin`) | `VALID_HOLD:2, FOLLOWED:2, PARTIAL:1` | `R25_CT_HEAVY_ANCHOR_B_dece84` | `WINDOW_CONTROL` `346.8u` |

---

## 6. Frente A2 — Auditoria de Utilitárias TR e Estado do Site

Fonte verificável: `reports/melhorias_pro/melhoria_pro_v3/tactical_arch_audit/tactical_audit_summary.json` (`a2_tr_utilities`).

### 6.1 Funil Global e Portfólio TR (`TAC-03`)

- **Arremessos globais (`utility_throw_audit`, ambos os times):** `108` solicitados → `41` iniciados (`67` rejeitados: `COMBAT_INTERRUPTION: 41`, `OBJECTIVE_LOCK: 9`, `OTHER: 8`, `OUTSIDE_LINEUP_ORIGIN: 5`, `PHYSICAL_STATE_INVALID: 4`) → **`37` confirmados por `EventGrenadeThrown`** (`4` cancelados por dano), **`0` replays presos**, **`0` inconsistências físicas**, **`0.0u` max origin drift**.
- **Tarefas TR (`25` de `97` totais; `CT = 72`):**
  - **Tipo:** `smoke = 25/25` (`100.0%`); **`flashbang = 0`**, **`molotov = 0`**, **`hegrenade = 0`**.
  - **Lineups:** `tr_a_ct_smoke_from_ramp_staging = 23/25` (`92.0%`), contextual `LineupId = null = 2/25` (`8.0%`).
  - **Desfecho:** `Cancelled = 20/25` (`80.0%`: `COMBAT_INTERRUPTION: 16`, `OBJECTIVE_LOCK: 4`); `Completed = 5/25` (`20.0%`: `5` lançadas, `5` detonadas, **`3` `TacticalEffectVerified`**, `2` `PHYSICAL_MISS` — ambas as smokes contextuais sem lineup `utask_6_18` e `utask_21_80`).
  - **Segurança:** `allies_blinded_tasks = 0` (`flash_safety_contextual_audit`: `6` avaliações, `1` aprovada, `5` bloqueadas — `3` `FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE`, `2` `FLASH_SELF_BLIND_RISK`, `0` falsos negativos).
- **Molotov pós-plant (`post_plant_molotov_decisions`):** `7` avaliações, **`0` lançamentos** (`PreserveMolotovForPostPlantDefuse: 6`, `PostPlantUnsafePosition_KeepFirearm: 1`).
- **HE contextual (`he_contextual_audit`):** `2` avaliações (`2` aprovadas, `0` bloqueadas — ambas no lado CT).
- **Amostras de oportunidades não aproveitadas (`256`):** `OBJECTIVE_PRIORITY: 124` (`48.4%`), `LINEUP_UNAVAILABLE: 68` (`26.6%`), `NO_TACTICAL_OPPORTUNITY: 38` (`14.8%`), `NO_INVENTORY: 26` (`10.2%`). Inclui `TR:flashbang:SKIPPED = 14`, `TR:smoke:SKIPPED = 28`, `TR:smoke:REJECTED = 65`.
- **Contexto CT (`72` tarefas):** `68` smokes (`32` lançadas, `29` detonadas, `26` com efeito), `2` HEs, `1` molotov, `1` flash (`utask_21_88`, bloqueada por auto-flash); `0` aliados cegados.
- **Estado do site nas tarefas TR:** a maioria das tentativas TR ocorreu em `PRE_EXECUTE`/`SITE_CONTESTED` (canceladas por contato visual em `16/25`). Apenas `3/23` rounds chegaram a `POST_PLANT`. Os dados de telemetria bruta **não gravam explicitamente** o enum `PRE_EXECUTE/SITE_CONTESTED/SITE_CONTROLLED/POST_PLANT/EMERGENCY_ESCAPE` por tarefa (limitação registrada na Seção 16).

### 6.2 Todas as 5 Smokes TR Lançadas e Detonadas

| Round | TaskId | Lineup | Erro chegada | Detonada | Efeito tático | Continuidade pós-arremesso |
|---|---|---|---|---|---|---|
| `R03` | `utask_3_7` | `tr_a_ct_smoke_from_ramp_staging` | `29.6u` | `true` | `VERIFIED` | `MOVEMENT_OBSERVED (52.5u)` |
| `R03` | `utask_3_9` | `tr_a_ct_smoke_from_ramp_staging` | `29.2u` | `true` | `VERIFIED` | `LEGITIMATE_HOLD (16.6u)` |
| `R06` | `utask_6_18` | `null` (contextual) | `0.0u` | `true` | `PHYSICAL_MISS` | `MOVEMENT_OBSERVED (52.8u)` |
| `R11` | `utask_11_43` | `tr_a_ct_smoke_from_ramp_staging` | `29.6u` | `true` | `VERIFIED` | `INSUFFICIENT_EVIDENCE (5.7u)` |
| `R21` | `utask_21_80` | `null` (contextual) | `0.0u` | `true` | `PHYSICAL_MISS` | `MOVEMENT_OBSERVED (52.4u)` |

---

## 7. Frente A3 — Auditoria de Movimentação, Rota, Stalls e Tempo até Abertura

Fontes verificáveis: `tactical_audit_summary.json` (`a3_movement`), `positioning_v4_ct_full_team_summary.json` e `positioning_v4_full_route_summary.json`.

| Métrica | CT V4 (`115` tracks) | TR V4 (`46` tracks) |
|---|---|---|
| Planos cometidos / completados / cancelados | `23 / 13 / 10` | `23 / 10 / 13` (`ENEMY_VISIBLE: 10`, `V4_RECOVERY_BUDGET_EXHAUSTED: 3`) |
| Distância movida 2D média por track | `895–1277.5u` (conforme papel) | `1919.0u` |
| Stucks não recuperados / Fallback restorations | `0` (`edge_failures = 0`, `egress_failures = 0`) | **`3` (`unrecovered_stuck_count`)** / `13` |
| Tempo de chegada (`arrival_s`: `P50 / P95 / Max`, `n=103`) | `0.00s* / 16.34s / 16.34s` | `N/D` (campo ausente para TR) |
| Tempo em hold (`hold_s`: `P50 / P95 / Max`, `n=103`) | `9.47s / 15.77s / 15.83s` | `N/D` |
| `egress_hold_ticks` / `spawn_departure_wave_releases` | **`10.456`** / `92` (`0` hold no spawn) | — |
| `suppressed_weapon_writes_count` | — | **`60.044`** (`~2.611/round`, evidência direta de `AUTH-01`/`AUTH-03`) |
| `tick_trace_records_written` | `12.410` (fila async, `0` erros) | **`7.494`** (**síncrono `File.AppendAllText`, `PERF-01`**) |
| Tags canônicas de movimentação | `MOVEMENT_PROGRESS: 115` | `MOVEMENT_PROGRESS: 46` |
| Continuidade pós-utilitária (global) | `MOVEMENT_OBSERVED: 8`, `LEGITIMATE_HOLD: 28`, `INSUFFICIENT_EVIDENCE: 1` | — |
| Tentativas de reatribuição / detonações não atribuídas | `20` / `3` | — |

*\*Nota: `arrival_s P50 = 0.00s` indica que o primeiro evento `OrdersPublished` foi emitido próximo/após a janela de `Arrived` em metade dos tracks analisados (ou timestamp agregado no mesmo tick de consolidação) — limitação de instrumentação para tempo exato de saída de spawn (`INSUFFICIENT_EVIDENCE` para `spawn_exit_time_s`).*

- **Classificação global de progresso navegável (`nav_progress_classification_counts`):** `LATERAL_MOVEMENT: 26.944`, `PROGRESSING: 21.668`, `LEGITIMATE_HOLD: 3.468`, `BUDDY_BLOCK: 1.036`, `WORLD_BLOCK: 405`, `INSUFFICIENT_EVIDENCE: 160`.
- **Ocorrências `NO_MOVEMENT` / `standstill` MLMOVE:** `CombatHold: 12.534`, `GeometryBlock: 3.554`, `AuthorizedHold: 2.802`, `Airborne: 290`. Os `3.554` ticks de `GeometryBlock` combinados aos `3` `V4_RECOVERY_BUDGET_EXHAUSTED` em V4 TR e `405` eventos `WORLD_BLOCK` confirmam atrito geométrico real em pontos de estrangulamento da Mirage.

---

## 8. Frente B1 — Oportunidades de Performance sem Alterar Comportamento

Fontes verificáveis: `reports/melhorias_pro/melhoria_pro_v3/tactical_arch_audit/architecture_static_audit.json` (`171` arquivos `.cs`, `115.501` LOC, `102.068` não vazias, excluindo `bin/` e `obj/`), medição real de componentes (`cstv_comparison.json`) e inspeção estática `AGENT_REVIEWED`.

Resumo quantitativo global: `Utilities.GetPlayers()` = `83`, `Utilities.FindAllEntities*` (incl. genéricos) = `19`, operações LINQ = `1.775`, `new List/Dictionary/HashSet/ConcurrentDictionary` = `433`, `lock (...)` = `360`, chamadas NavMesh = `82`, chamadas ONNX = `49`, `JsonSerializer.*` = `72`, I/O/log = `108`.

| ID | Sev | Arquivo : Método : Linhas | Frequência | Evidência concreta de custo | Proposta técnica | Equivalência / Risco / Testes |
|---|---|---|---|---|---|---|
| `PERF-01` | **P1** | `src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs` (`RecordTickTrace` L219-229, `RecordEvent` L231-251, chamado em L896) | até `64 Hz` (plano TR V4 ativo) | Confirmado no código: `Directory.CreateDirectory(_logDir)` + `File.AppendAllText(..., JsonSerializer.Serialize(traceRecord) + "\n")` síncrono no tick principal; correlaciona com `PositioningV4_TR max = 108.7–109.8 ms` em `cstv_comparison.json` (`INFERRED` causalidade parcial). | Replicar fila `BlockingCollection` + `StreamWriter` em background já usada em `PositioningV4CtTelemetryLogger` (`PositioningV4CtFullTeamContracts.cs:L364-407`) e reusar `static readonly JsonSerializerOptions`. | Schema JSONL idêntico; risco baixo (fazer flush no `Dispose`/`OnRoundEnd`); teste unitário de drain/ordem. |
| `PERF-02` | **P1** | `src/CsBotManager/MovementArbitrator.cs` (`BeginTick` L465, `PublishDuringCollection` L634, `ResolveAllIntents` L744-761, `CollectAndResolveIntents` L794-942, `ApplyWinningIntent` L1163-1180) | `64 Hz × até 10 bots` | 2º maior consumidor do `OnTick` em runtime (`4.28–5.86s` acumulados em 45s; `P95 = 4.40–4.75 ms`, `P99 = 12.69–18.25 ms`). `_collectingIntentsBySlot.Clear()` força `GetOrAdd` a alocar `new List<MovementIntent>(4)` + closure por slot/tick; múltiplos `.Where().ToList()`, `.OrderBy().ThenByDescending().ThenBy().ToList()` e `.Except()`. | Limpar listas pré-alocadas por slot em vez de limpar o dicionário; buffers de candidatos/decisões reutilizáveis; seleção linear do vencedor preservando tie-break exato (`Source`, `GameTick desc`, `IsStopping`); criar arrays de auditoria só com lease ativo. | Equivalente se comparador preservado; risco médio (prioridade/histerese); testes determinísticos de desempate/histerese/expiração. |
| `PERF-03` | **P1** | `src/CsBotManager/PositioningV4/CtFullTeam/CsBotManagerPlugin.PositioningV4CtFullTeam.cs` (L251, L257); `src/CsBotManager/PositioningV4/CsBotManagerPlugin.PositioningV4.cs` (L165, L207) | `64 Hz × 5 CT` (+ TR) | `nav.ProjectPoint(...)` sem cache e `CombatThreatDetector.FindImmediateThreat(bot!, ...)` (`CombatAdapter.cs:L409`) chamam `Utilities.GetPlayers()` até `320×/s` só no loop CT V4. | Injetar `tickPlayersCached` (`CsBotManagerPlugin.cs:L1656`) e trocar `nav.ProjectPoint` por `nav.ProjectPointCached` (`NavMeshGraph.cs:L1180`). | Mesmo tick, sem mudança semântica; risco baixo; testes de V4 CT/TR e `CombatThreatDetector`. |
| `PERF-04` | **P1** | `CsBotManagerPlugin.cs` (L1765, L1799); `CombatAdapter.cs` (L105, L163, L351, L409); `BotLocomotionDriver.cs` (L1378, L1401, L2104, L3840, L3928, L4384, L4456); `MicroMoveEngine.cs` (L1237-1242); `UtilityLineupTaskCoordinator.cs` (L571); `MobilityController.cs` (L75); `LiveRadarTelemetryService.cs` (L211, L273, L338) | `16–64 Hz` / por evento | Múltiplos call sites refazem `Utilities.GetPlayers()`, `FindAllEntitiesByDesignerName<CC4/CPlantedC4>()` e `.Where().ToList()` em vez de consumir snapshot único do tick (`83` `GetPlayers` e `19` `FindAllEntities*` no código). | Passar `IReadOnlyList<CCSPlayerController> tickPlayers` e cache por tick de `CPlantedC4`/`CC4` a partir de `OnTick`; reusar buffers `List<CCSPlayerController>(16)`. | Equivalente (mesmo frame); risco baixo; validar null/invalid entities e `LiveRadarTelemetryService`. |
| `PERF-05` | **P2** | `src/CsBotManager/MapProfileManager.cs` (`GetPlantSpotsForSite` L337-350, `GetPlantZone` L311-330, `SelectSafeEscapeSpot` L204-280) | `64 Hz` (portador C4) | LINQ `.Where().OrderBy().ToList()` sob `lock (_profileLock)` chamado de `BotLocomotionDriver.cs:L1570`; fallback aloca `MapPlantZone` + 3 `MapVector3`. | Pré-indexar `Dictionary<string, IReadOnlyList<MapPlantSpot>>` imutável e fallbacks estáticos em `LoadProfile`. | Idêntico; risco baixo; testar reload de perfil e fallback. |
| `PERF-06` | **P2** | `src/CsBotManager/Perception/PerceptionAndIntelService.cs` (L129, L316-324, L426, L434, L589-592, L816) | múltiplas vezes/s | `.Where().ToList()` sob `lock (_gate)`; `EvaluateSectorAudioPressure` executa `.OrderBy(c => c.HeardAt)` duas vezes sobre `directCues`; `.OrderBy(c => c.Score).First()` em seleção de alvo. | Iterar `_activeSmokes.Values` sem alocar; ordenar `directCues` uma vez com `List.Sort`; busca linear do mínimo `Score`. | Idêntico; risco baixo; testes de percepção/smoke/histerese. |
| `PERF-07` | **P2** | `src/CsBotManager/LiveRadarTelemetryService.cs` (L138, L149, L172) | por evento UI/comando | `JsonSerializer.SerializeToUtf8Bytes` executado dentro de `lock (_syncRoot)`, bloqueando leitura HTTP concorrente. | Serializar fora do lock e trocar apenas referência `_cachedJsonBytes` dentro do lock (como já ocorre em L179-180). | Idêntico; risco muito baixo. |
| `PERF-08` | **P2** | `src/CsBotManager/CsBotManagerPlugin.cs` (L1689, L1703, L1718, L1728) | `1 Hz` (a cada 64 ticks) | Ainda executa `File.Exists` síncrono no `OnTick` mesmo já possuindo `PollScenarioFlagsAsyncIfDue` (L1660). | Confiar em `volatile bool _flag*Exists` populado pelo poll assíncrono. | Latência máxima de 1s para detectar remoção externa de flag; risco muito baixo. |
| `PERF-09` | **P3** | `MicroMoveEngine.cs` (L774, L827, L861, L902-903, L2251, L2332); `NavMeshGraph.cs` (L1023-1033); vários exporters | `16 Hz` / on-demand | ONNX já mitigado (`IntraOpNumThreads=1`, `InterOpNumThreads=1`, `allow_spinning=0`, tensores reutilizados); restam `new JsonSerializerOptions` repetidos e alocações em `FindShortestAreaPath` (`PriorityQueue`, 2 `Dictionary`, `List`). | Compartilhar `static readonly JsonSerializerOptions IndentedJson`; `ProjectPointCached` nos certificadores V4 CT; pool em A* só se profiling apontar calor. | Idêntico; risco muito baixo. |

---

## 9. Frente B2 — Separação Global vs Específico de Mapa (`de_mirage`)

| ID | Sev | Arquivo : Linhas | Evidência verificável | Classificação |
|---|---|---|---|---|
| `MAP-01` | **P1** | `src/CsBotManager/TrMacroPivotController.cs:L97-98` (usado em L261-262, L614) vs `src/CsBotManager/MapProfiles/de_mirage.json` / `MapProfileManager.cs:L315-327` / `BotLocomotionDriver.cs:L4288` | **Divergência física confirmada no disco:** `de_mirage.json` define Site A `(-400, -2100, -170)` e Site B `(-1800, 300, -160)`; `TrMacroPivotController` hardcoda `BombACenter = (-1160, -2150, -168)` (**desvio de `761.64u`** no eixo X em relação ao Site A real!) e `BombBCenter = (-1750, 380, -160)` (`94.34u` de desvio em B), afetando atribuição de C4 mais próxima e pivô macro. | `HARDCODED_MAP_DEPENDENCY` |
| `MAP-02` | **P2** | `BotLocomotionDriver.cs:L1643, L2842`; `CsBotManagerPlugin.cs:L3329`; `LiveRadarTelemetryService.cs:L470`; `MatchTelemetryLogger.cs:L512, L776, L930`; `MidRoundAdapter.cs:L487`; `TacticalOrderMaterializer.cs:L1030`; `TrMacroPivotController.cs:L158-893`; `CsBotManagerPlugin.PositioningV4CtFullTeam.cs:L104` | `18` call sites em `9` arquivos invocam `MirageSectorClassifier` diretamente sem contrato `ISectorClassifier`. | `HARDCODED_MAP_DEPENDENCY` |
| `MAP-03` | **P2** | `src/CsBotManager/NavMeshGraph.cs:L465-495` | `"de_mirage_nav_graph.json"` e caminhos absolutos de disco Windows hardcoded em `NavMeshGraph.cs:L483-484`. | `HARDCODED_MAP_DEPENDENCY` |
| `MAP-04` | **P3** | `MapProfileManager.cs:L157-174` e `BotLocomotionDriver.cs:L812-814` | `BuiltInCtSpawnSafeSpot` `(-1299, -1160.9, -168)` duplicado em dois arquivos. | `HARDCODED_MAP_DEPENDENCY` |
| `MAP-05` | **P2** | `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs:L993, L1721, L2039` | `TryResolveMirageTacticalUtilityTarget(...)` + fallback literal `"de_mirage"`. | `MAP_SPECIFIC_STRATEGY` |
| `MAP-06` | **P2** | `LiveRadarTelemetryService.cs:L51, L239`; `BotLocomotionDriver.cs:L916`; `MapProfileManager.cs:L27`; `TacticalUtilityIglEngine.cs:L113, L198, L892, L904`; `MapPlayableBounds.cs:L8, L23, L28-30, L82, L103` | Fallbacks implícitos para `"de_mirage"` e `new MirageTacticalCatalog()` direto sem fábrica de `IMapTacticalCatalog`. | `HARDCODED_MAP_DEPENDENCY` |
| `MAP-07` | **P2** | `PositioningV4CtFullTeamPlannerAndCoordinator.cs:L10, L13, L103, L607`; `PositioningV4CtPortalChainProfile.cs:L67, L301-304`; `PositioningV4CtEdgeTraversalProfile.cs:L102, L303-304`; `PositioningV4PhysicallyCertifiedPortalOverride.cs:L49`; `PositioningV4StagingRegionCatalog.cs:L22` | `CertifiedMapId = "de_mirage"`, `CreateDefaultMirageR2()` e vértices literais `CtVec3` hardcoded em C# (dados geométricos que pertencem a JSON versionado/assinado por mapa). | `MAP_PROFILE_DATA` |
| `MAP-08` | — | `TacticalCatalogs/MirageTacticalCatalog.cs:L8-10`; `MirageSectorClassifier.cs:L53` | Módulos dedicados ao mapa Mirage (separação correta do módulo; falta apenas registro/DI por mapa). | `LEGITIMATE_MAP_REFERENCE` |
| `MAP-09` | — | `TacticalCatalogs/IMapTacticalCatalog.cs:L7-18`; `Tactics/MapSiteResolver.cs`; `Domain/MapSiteContracts.cs` | Contratos agnósticos de mapa preparados para múltiplos mapas. | `GLOBAL_RULE` |

---

## 10. Frente B3 — GOD Classes e Decomposição Coesa

Base quantitativa (`architecture_static_audit.json`): `4` tipos `partial` distribuídos em múltiplos arquivos e `14` pares bidirecionais lexicais (ex.: `BotLocomotionDriver` forma pares bidirecionais com `CombatAdapter`, `CtRetakeAndDefuseBrain`, `DeterministicUtilityThrowCoordinator`, `MatchTelemetryLogger`, `MicroMoveEngine`, `MovementArbitrator`, `SiteClearAndPlantController`, `UtilityAndClockCoordinator`, `UtilityLineupTaskCoordinator`). Nota do Graphify (`GRAPH_REPORT.md` base `b629cdc5`): zero ciclos de importação no nível de projeto.

| ID | Sev | Classe (`LOC`) | Responsabilidades / Acoplamento / Estado / Testabilidade | Decomposição coesa recomendada |
|---|---|---|---|---|
| `ARQ-01` | **P1** | `CsBotManagerPlugin` (`11.423` + partials `407` + `352` = `12.182`) | `>10` razões para mudar (lifecycle CSSharp, cache, flags, 40+ comandos chat, pause/HUD, timers, V3 CT/TR Shadow+SingleAuthority quase espelhados em L6742-6910 vs L7953-8129, calibração, canary, bridge V4); `43` referências a I/O/log; `rough_fan_out = 47`; impossível testar isoladamente sem engine CS2. | Extrair `V3AuthorityPluginBridge`, `ScenarioAndBenchOrchestrator`, `ChatCommandHandlers`, `ShadowTelemetryAndCalibrationHost`; manter plugin como composition root fino. |
| `ARQ-02` | **P2** | `BotLocomotionDriver` (`4.467`) | Navegação NavMesh, plant/defuse C4, recuperação C4, `ForceEquipKnife`/`ForceEquipBestFirearm`, watchdog anti-pitch, trade alerts, `LookAtSpot` direto e tracing JSONL com estado `static` mutável (`_defuseTrace*`, L4292-4352); `rough_fan_in = 30`, `rough_fan_out = 20`. | Extrair `DefuseTraceWriter` (instanciável), `BombObjectiveNavigator`, `BotWeaponSwitcher`, `BadPitchWatchdog`. |
| `ARQ-02b` | **P2** | `UtilityLineupTaskCoordinator` (`3.794`) | 10+ DTOs, adapter CSSharp, heurísticas Mirage (`TryResolveMirageTacticalUtilityTarget`), guardas de flash, continuidade de detonações, scheduler, `16` blocos `lock` e export JSON. | Separar `UtilityTaskContracts`, `Cs2UtilityTaskRuntimeAdapter`, `UtilityTargetResolver`, `DetonationContinuityTracker`, `UtilityAuditExporter`. |
| `ARQ-02c` | **P2** | `OpeningRouteCanaryController` (`3.061`) | Enums/DTOs, allowlist `static readonly`, `OpeningRouteCanaryGuard`, stagger, NavMesh, geometria de bloqueador e I/O JSON. | Separar contratos, `CorridorBlockerGeometry` e carregar allowlist de dados externos. |
| `ARQ-02d` | **P2** | `PositioningV3CtSingleAuthorityCoordinator` (`2.862`) / `TrSingleAuthorityCoordinator` (`2.505`) | Duplicam FSM de handoff/lease, orçamento e loggers JSONL em paralelo para CT e TR. | Compartilhar helpers genéricos de transação de handoff/lease e extrair loggers/contratos. |
| `ARQ-02e` | **P2** | `EconomyManager` (`2.823`) | `16` tipos, drop policy, FSM de compra, transferência de C4 e `EquipBestWeapon` estático escrevendo comando de arma direto (L2693-2717). | Separar `EconomyContracts`, `C4FreezeTransferService` e rotear arma para `BotWeaponSwitcher`. |
| `ARQ-02f` | **P2** | `ProDuelAndPreAimController` (`2.375`) | 19+ records/enums, `ContextualPreAimPlanner` estático, tracker de duelos, FSM de sniper retreat, `21` blocos `lock` e export JSON. | Separar contratos, planner puro/testável e `CombatAuditExporter`. |
| `ARQ-03` | **P2** | `MovementAuthorityIsolation` (`2.040`) | Offsets `unsafe` em `CCSBot` (`OffsetMoveToGoalX/Y/Z/RouteType`, L911-914), múltiplos dicionários `static` mutáveis, `Teleport` e escrita direta em `LookAtSpot`. | Estado por instância + interface `INativeBotMemoryBridge` testável com guards de versão de `server.dll`. |
| `ARQ-03b` | **P2** | `MicroMoveEngine` (`2.335`) & `MovementArbitrator` (`1.740`) | `MicroMoveEngine` une ONNX lifecycle, `FileSystemWatcher`, feature builder, inferência 16 Hz, interpolação 64 Hz e export. `MovementArbitrator` une coleta, resolução, `Usercmd`, jump, anti-flash e telemetria. | Extrair `OnnxSessionHost` + `FogOfWarTensorBuilder`; em `MovementArbitrator`, `UsercmdMovementHandlePool` + `ArbitrationTelemetryCounters`. |
| `ARQ-03c` | **P3** | `NavMeshGraph` (`1.412`), `CtDefenseController` (`1.161`), `CtRetakeAndDefuseBrain` (`1.022`), `PacingAndFallbackController` (`958`) | Complexidade moderada; oportunidades pontuais (`NavGraphFileLocator`, `C4SmokeCoverageTracker`, export JSON). | Refatoração incremental orientada a testes. |
| `ARQ-04` | **P3** | `SiteClearAndPlantController` (`364`) | Coesa, responsabilidade única clara (escort/segurança de plant/recuperação C4). | **Não é GOD class** — manter como está. |

- **Observação de partials e código possivelmente órfão:** `UtilityCoordinationScenarioRunner` espalha `9` arquivos parciais dentro do assembly de produção (`Utility/`); `PositioningV4GlobalRoundCoordinator`, `PositioningV4FiveVFiveIntegrationCoordinator` e `PositioningV4TrFullTeamCoordinator` não são referenciados por `CsBotManagerPlugin.cs` (aparentemente exercitados apenas em testes/estágio).

---

## 11. Frente B4 — Organização de Modelos, DTOs e Contratos por Domínio

- **`MOD-01` (P2):** `src/CsBotManager/Models.cs` (`1.161` LOC: `28` enums, `21` classes, `5` records) mistura táticas, economia, perfil de mapa, adaptação, DTO de voz (`VoiceCommandPayload`) e lógica estática (`BombsiteParser`).
- **`MOD-02` (P2):** Fragmentação de representações 3D (`MapVector3` em `Models.cs:L1012`, `GroundOrigin`/`EyePosition`/`WorldAimPoint` em `Perception/WorldAimTypes.cs`, `CtVec3` em `PositioningV4CtEdgeTraversalProfile.cs:L56`, além de `Vector` do CSSharp) e DTOs de telemetria/API declarados no topo de serviços (`LiveRadarTelemetryService`, `UtilityLineupTaskCoordinator`, `ProDuelAndPreAimController`, `OpeningRouteCanaryController`).
- **`MOD-03` (P3):** Sobreposição conceitual entre contratos V3 e V4 (`PositioningV3TrContracts.cs` `959` LOC, `PositioningV4CtFullTeamContracts.cs` `529` LOC, `PositioningV4GlobalRoundContracts.cs` `267` LOC, `PositioningV4LifecycleContracts.cs` `226` LOC, `PositioningV4TrFullTeamContracts.cs` `151` LOC, `PositioningV4FiveVFiveContracts.cs` `140` LOC).

**Fronteiras propostas por domínio (sem pasta global `Models/`):**
- `Domain/MapProfile/` (`MapProfile`, `MapPlantZone`, `MapPlantSpot`, `MapChokepoint`, `TacticalSpot`)
- `Domain/Tactics/` (`TacticalPlan`, `BotTacticalOrder`, `CtFormationRole`, `BotRole`, `RoundTempo`, `RoundPhase`, `EngagementStance`, `ActiveAdaptationRecord`, `BombsiteParser`)
- `Domain/Economy/` (`BuyState`, `BuyCompletionState`, contratos `CompetitiveDropPolicy`)
- `Domain/Perception/` (`WorldAimTypes`, `AudioCue`, `VisualContactRecord`, `SmokeCloudSnapshot`)
- `Domain/Combat/` (`DuelEncounterRecord`, `CombatDamageEventRecord`, `CombatKillEventRecord`, `FiredShotRecord`, `PreAimCandidate`)
- `Domain/Utility/` (`UtilityTaskStage`, `UtilityTaskTraceRecord`, `FlashContextualTacticalRecord`, `UtilityTaskAuditSnapshot`)
- `Domain/Movement/` (`MovementIntent`, `MovementIntentSource`, `ArbitratedMovementDecision`, `DefuseObjectiveDecision`)
- `Telemetry/Radar/` (`RadarStateDto`, `RadarPlayerDto`, `RadarC4Dto`) e `Commands/Voice/` (`VoiceCommandPayload`)
- `PositioningV3/Contracts/` e `PositioningV4/Contracts/`

---

## 12. Auditoria de Hierarquia e Autoridade Única

### 12.1 Hierarquia Efetiva Observada

1. **Preemptores out-of-band (fora/antes do `MovementArbitrator`):**
   - `UtilityThrowCoordinator` (replay 64 Hz; `MovementArbitrator.cs:L880, L1068` cede e cancela `Usercmd`).
   - `PositioningV4` TR (`OnTick` L1753) e CT (`OnTick` L1759) — chamam `ApplyIsolatedMoveTo`/`pawn.Teleport`/`SwitchBotWeapon` direto.
   - `OpeningRouteCanary` (`LeaseManager`, `MovementArbitrator.cs:L833, L1155`).
2. **Dentro do `MovementArbitrator` (`MovementIntentSource`, menor = maior prioridade):**
   `1 RoundLifecycle` > `2 BombObjective` > `3 Unstuck` > `4 CounterStrafe` > `5 EmergencyFallback` > `6 TradeSpacing` > `7 TeamDeparturePassiveHold` > `8 MicroMove` (MLMOVE) > `9 TacticalNavigation`.
3. **Execução na engine:** `BotController` v0.7.1 (`IBotControllerApi`: `Start/Update/CancelUsercmdMovement`, `InjectUsercmd`, `SuppressUsercmd`, `SwitchBotWeapon`) + `NativeCcsBotLocomotionBridge` (`unsafe` memory writes + `pawn.Teleport`).

### 12.2 Violações e Controle Positivo

- **`AUTH-01` (P0) — Confirmado diretamente no disco (`CsBotManagerPlugin.cs:L1120-1125`):** `IsV4ControlledSlot` e `TryAuthorizeExternalWeaponWriterForV4` consultam **apenas** `_positioningV4Coordinator` (TR), omitindo `_positioningV4CtCoordinator` (CT). Em `BotLocomotionDriver.cs:L878, L1023, L1167, L1447` (`UpdateTick`), apenas `IsV4ControlledSlot` é verificado, permitindo concorrência direta de locomoção e escrita de arma sobre slots CT V4 controlados.
- **`AUTH-02` (P1):** Múltiplos writers diretos de `bot.LookAtSpot` fora do `MovementArbitrator` (`CsBotManagerPlugin.cs:L1244-1246`, `BotLocomotionDriver.cs:L2760-2762, L3890-3892, L3953-3955`, `CsBotManagerPlugin.PositioningV4CtFullTeam.cs:L266-268`, `MovementAuthorityIsolation.cs:L1014-1016`).
- **`AUTH-03` (P1):** Múltiplos writers de arma/ataque sem gate unificado (`CombatAdapter.cs:L137, L178, L199, L204`; `EconomyManager.cs:L2700, L2704, L2714`; `BotLocomotionDriver.cs:L4205-4207` chama `SwitchBotWeapon` **e** `ExecuteClientCommand("slot3")` simultaneamente; `MobilityController.cs:L167, L192, L201` sujeito ao gap `AUTH-01`).
- **`AUTH-04` (P1):** Writers diretos de velocidade/posição (`pawn.Teleport` + escrita `unsafe` `OffsetMoveToGoalX/Y/Z` em `MovementAuthorityIsolation.cs:L626-628, L662, L669, L911-917, L1004`; `CsBotManagerPlugin.PositioningV4.cs:L294`; `CsBotManagerPlugin.PositioningV4CtFullTeam.cs:L315`; `BotLocomotionDriver.cs:L1542`).
- **`AUTH-05` (P2):** Precedência entre `PositioningV4` TR/CT e subsistemas legados depende da ordem implícita em `CsBotManagerPlugin.OnTick` (L1753-1822), sem um `SlotOwnershipLease` único.
- **`AUTH-06` (P2):** `CsBotManagerPlugin.PositioningV4CtFullTeam.cs:L257` chama overload legado de `CombatThreatDetector.FindImmediateThreat` (`CombatAdapter.cs:L395`) que ignora `PerceptionAndIntelService` (sem `SpottedByMask`/oclusão de smoke).
- **`AUTH-07` (P3 / Controle positivo):** Cadeia de C4 Defuse preserva invariante físico CS2 (`IsStopping=false`, apenas `IN_USE`, watchdog anti-pitch respeita `isDefusingNowWatchdog`); ajuste menor pendente em `BotLocomotionDriver.cs:L1848` (`ExecuteClientCommand("-use; slot1")`).

---

## 13. Matriz Consolidada de Achados (13 Campos)

Classificação canônica permitida: `DEFECT_REAL`, `INTEGRATION_GAP`, `TELEMETRY_GAP`, `OPTIMIZATION_OPPORTUNITY`, `ARCHITECTURAL_DEBT`, `MAP_COUPLING`, `CONTROLLED_LIMITATION`, `NO_DEFECT`.

| 1. ID | 2. Sev | 3. Tipo | 4. Domínio | 5. Arquivo / Módulo | 6. Linha / Evidência | 7. Sintoma / Impacto | 8. Causa raiz | 9. Impacto competitivo | 10. Proposta | 11. Risco | 12. Esforço | 13. Gate de validação |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| `AUTH-01` | **P0** | `DEFECT_REAL` | Autoridade única | `src/CsBotManager/CsBotManagerPlugin.cs`, `BotLocomotionDriver.cs` | `L1120-1125`; `BotLocomotionDriver.cs:L878,1023,1167,1447` | CT V4 pode concorrer com `BotLocomotionDriver` e writers de arma | `IsV4ControlledSlot` e `TryAuthorizeExternalWeaponWriterForV4` omitem `_positioningV4CtCoordinator` | Alto (perda de controle/troca de arma indevida em CT) | Unificar `SlotAuthorityRegistry` cobrindo TR e CT V4 | Médio | Baixo | Teste unitário + runtime CT V4 (`0` concorrentes) |
| `MAP-01` | **P1** | `DEFECT_REAL` | Mapa / Pivô TR | `src/CsBotManager/TrMacroPivotController.cs` vs `MapProfiles/de_mirage.json` | `L97-98,261-262,614` (`-1160,-2150` vs `-400,-2100`) | Centro do Site A errado em `761.64u` (`94.34u` em B) | Coordenadas literais antigas hardcoded fora de `MapProfileManager` | Alto (decisão de C4 mais próxima e pivô macro enviesados) | Ler `MapProfileManager.GetPlantZone("A"/"B")` como fonte única | Baixo | Baixo | Testes de `TrMacroPivotController` + partida MR12 |
| `PERF-01` | **P1** | `OPTIMIZATION_OPPORTUNITY` | Latência / I/O | `src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs` | `L219-229,896`; runtime `7.494` writes, `max=107.7–109.8 ms` | Spikes de `~108 ms` em `PositioningV4_TR` | `Directory.CreateDirectory` + `File.AppendAllText` síncronos no tick | Médio-Alto (jitter perceptível em 64 Hz) | Replicar `BlockingCollection` + `StreamWriter` de CT V4 | Baixo | Baixo | Benchmark 45s (`PositioningV4_TR max < 10 ms`) + drain test |
| `PERF-02` | **P1** | `OPTIMIZATION_OPPORTUNITY` | Latência / GC | `src/CsBotManager/MovementArbitrator.cs` | `L465,634,744-761,794-942,1163-1180`; runtime `137.20s` total (`24.1%` `OnTick`) | 2º maior custo de `OnTick` + pressão de GC Gen0 | `Clear()` do dicionário + closures + múltiplos LINQ por slot/tick | Alto (contribui para `47.2%` ticks > budget) | Listas pré-alocadas por slot + seleção linear sem LINQ | Médio | Médio | Testes de desempate/histerese + bench `MovementArbitrator` |
| `PERF-03` | **P1** | `OPTIMIZATION_OPPORTUNITY` | Latência / V4 | `CsBotManagerPlugin.PositioningV4CtFullTeam.cs`, `CsBotManagerPlugin.PositioningV4.cs` | `L251,257` (CT); `L165,207` (TR) | Até `320×/s` `Utilities.GetPlayers()` + `ProjectPoint` sem cache | Loops V4 ignoram `tickPlayersCached` e `ProjectPointCached` | Médio (CPU/GC desnecessários) | Injetar snapshot de players e usar `ProjectPointCached` | Baixo | Baixo | Testes V4 CT/TR + bench 45s |
| `PERF-04` | **P1** | `OPTIMIZATION_OPPORTUNITY` | Latência / Engine | `CsBotManagerPlugin.cs`, `CombatAdapter.cs`, `BotLocomotionDriver.cs`, `MicroMoveEngine.cs`, `LiveRadarTelemetryService.cs` | `83` `GetPlayers` e `19` `FindAllEntities*` estáticos | Consultas repetidas à engine e alocações em `16–64 Hz` | Falta de passagem centralizada de snapshot do tick | Médio | Propagar `tickPlayers` e cache de `CC4/CPlantedC4` | Baixo | Médio | Suíte direcionada + bench 45s |
| `AUTH-02` | **P1** | `INTEGRATION_GAP` | Autoridade / Mira | `CsBotManagerPlugin.cs`, `BotLocomotionDriver.cs`, `MovementAuthorityIsolation.cs` | `L1244-1246`; `L2760,3890,3953`; `L1014-1016` | Sobrescrita direta de `bot.LookAtSpot`/`SafeTime`/`IsStopping` | Writers diretos fora do `MovementArbitrator` | Médio-Alto (risco em anti-flash/trade/defuse) | Canal único de intenção de olhar no `MovementArbitrator` | Médio | Médio | Testes de anti-flash + trade + defuse |
| `AUTH-03` | **P1** | `INTEGRATION_GAP` | Autoridade / Arma | `CombatAdapter.cs`, `EconomyManager.cs`, `BotLocomotionDriver.cs` | `L137,178,199,204`; `L2700-2714`; `L4205-4207` | `60.044` escritas de arma suprimidas (`MOV-01`); duplo comando `slot3`+`SwitchBotWeapon` | Múltiplos writers sem gate unificado | Médio (conflitos de arma/faca) | `BotWeaponAuthorityGate` único | Médio | Médio | Runtime MR12 (`suppressed` reduzido em >90%) |
| `AUTH-04` | **P1** | `ARCHITECTURAL_DEBT` | Autoridade / Física | `MovementAuthorityIsolation.cs`, `PositioningV4*.cs`, `BotLocomotionDriver.cs` | `L626-669,911-917,1004`; `L294`; `L315`; `L1542` | Risco de `0xC0000005` e disputa de velocidade entre `Usercmd` e `Teleport` | Ponteiros `unsafe` em `CCSBot` + `Teleport` direto | Alto em atualização de `server.dll` | Interface `INativeBotMemoryBridge` + `Teleport` restrito | Alto | Alto | Gate de hash `server.dll` + testes físicos |
| `TAC-01` | **P1** | `DEFECT_REAL` | Posicionamento CT | `MapProfiles/de_mirage.json`, `PositioningV4CtFullTeam` | `12/12` falhas CT em `mid_connector_top_hold_underpass` (`WINDOW 41.7%`, `MID 54.6%`) | Meio descoberto ou CT interrompido em trânsito | Spot/rota exposta precocemente + deadline CT global | Alto (perda sistemática do controle de Meio) | Revisar rota/cobertura de transição para Meio/Janela + timing | Médio | Médio | MR12 (`WINDOW/MID >= 80%`) |
| `TAC-03` | **P1** | `INTEGRATION_GAP` | Utilitárias TR | `UtilityLineupTaskCoordinator`, `PacingAndFallbackController`, `FlashSafetyPolicy` | `25/25` TR smokes (`23` um único lineup); `0` flash/molotov/HE; `2/2` contextuais `PHYSICAL_MISS` | Executes TR sem flash, molotov ou HE apesar de compra completa | `COMBAT_INTERRUPTION (16/25)`, `OBJECTIVE_PRIORITY (124/256)`, `LINEUP_UNAVAILABLE (68/256)` e fail-safe | Alto (ataques previsíveis e sem abertura) | Diversificar lineups validados e pré-janelas seguras TR (sem relaxar segurança) | Médio | Alto | MR12 (≥2 tipos TR + `0` aliados cegados) |
| `TAC-04` | **P1** | `DEFECT_REAL` | Pacing / Objetivo TR | `TrMacroPivotController`, `BotLocomotionDriver`, V4 TR | `8/23` (`34.8%`) `TargetSaved`; apenas `3/23` (`13.0%`) C4 plantada; `3` stucks V4 TR | TR perde no relógio sem tentar plant | Combinação de `MAP-01`, `3` `V4_RECOVERY_BUDGET_EXHAUSTED` e pacing tardio | Alto (vitórias CT artificiais por tempo) | Corrigir `MAP-01`, investigar os `3` stucks V4 TR e gatilho de compromisso | Médio | Médio | MR12 (`TargetSaved <= 15%`, plants >= 35%) |
| `MOV-01` | **P1** | `INTEGRATION_GAP` | Movimentação / Contenção | V4 TR/CT + writers de arma + NavMesh | `suppressed_weapon_writes = 60.044`; `egress_hold_ticks = 10.456`; `GeometryBlock = 3.554`; `WORLD_BLOCK = 405` | Alto atrito de egresso/arma e 3 stucks não recuperados TR | Falta de gate único de arma (`AUTH-03`) e funis estreitos | Médio-Alto | Resolver `AUTH-03` + auditar 3 pontos de stuck V4 TR | Médio | Médio | MR12 (`unrecovered_stuck = 0`) |
| `LAT-01` | **P1** | `NO_DEFECT` *(sobre CSTV)* / `OPTIMIZATION_OPPORTUNITY` | Latência servidor | `ai_competitive.cfg` vs plugin | MR12 `tv=0`: `P95=24.85ms`, `>20ms=13.76%` vs `tv=1`: `P95=18.14ms`, `>20ms=3.04%` | Desligar CSTV não resolveu jitter de cauda | Gargalo dominante no plugin (`BotLocomotionDriver 70.6%`) + `GC Gen2` | Alto | Manter `tv_enable 1` no original; priorizar `PERF-01..04` | Baixo | — | Benchmark comparativo pós `PERF-01..04` |
| `ARQ-01` | **P1** | `ARCHITECTURAL_DEBT` | Arquitetura | `src/CsBotManager/CsBotManagerPlugin.cs` | `11.423` LOC (+`759` partials), `fan_out=47`, `43` I/O | Altíssimo custo de manutenção e regressão | Acúmulo de >10 responsabilidades + espelhamento V3 CT/TR | Médio (dificulta evoluções seguras) | Extração incremental (`V3AuthorityPluginBridge`, `ScenarioOrchestrator`, etc.) | Médio | Alto | Build + `225/225` testes + `FUNCTIONAL_GAPS 24/24` |
| `TAC-02` | **P2** | `DEFECT_REAL` | Posicionamento CT | `PositioningV4CtFullTeam` / `ct_b_site_market_crossfire_1868` | `23/23` `B_ANCHOR` com `min_dist_dest_2d = 142.9–149.7u` marcados `VALID_HOLD` | Âncora B para `~149u` antes da coordenada oficial | Tolerância de chegada / borda final do portal CT B | Baixo-Médio (ângulo subótimo no site B) | Verificar destino/tolerância do portal `ct_b_site_market_crossfire_1868` | Baixo | Baixo | Teste CT B (`min_dist_dest_2d <= 65u`) |
| `TAC-05` | **P2** | `TELEMETRY_GAP` | IGL / Log | `debug_match` / `TacticalUtilityIglEngine` | `R17=R18` (`R19_CT_..._0a8cee`), `R19=R20` (`R21_CT_..._80014b`) | `decision_id` repetido em rounds consecutivos | Cache/reset de `decision_id` ou índice de round no logger | Baixo (compromete rastreabilidade) | Auditar geração de `decision_id` e reset por round oficial | Baixo | Baixo | Teste unitário `round_id` único por round |
| `TAC-06` | **P2** | `INTEGRATION_GAP` | Estratégia CT | `PositioningV4CtFullTeam` vs IGL CT | `intents_committed = STANDARD:12, PASSIVE:11`, `rotation_events=0` vs IGL `HEAVY_A/B`, `ECO_STACK_B` | Formações IGL ricas não refletem no V4 CT | Mapeamento restrito de intents no planner CT V4 | Médio (defesa CT previsível) | Ampliar mapeamento intent IGL → plano V4 CT (incluindo stack eco) | Médio | Médio | MR12 (≥3 intents CT + `rotation_events >= 1` qd cabível) |
| `PERF-05..08` | **P2** | `OPTIMIZATION_OPPORTUNITY` | Latência / Locks | `MapProfileManager`, `PerceptionAndIntelService`, `LiveRadarTelemetryService`, `CsBotManagerPlugin` | `MapProfileManager:L337`; `Perception:L426,434,589`; `Radar:L138,149,172`; `Plugin:L1689-1728` | LINQ/JSON sob `lock` e `File.Exists` no `OnTick` | Alocação evitável e trabalho síncrono em seção crítica | Baixo-Médio | Pré-indexação, sort único, serializar fora do lock, confiar em `volatile` | Baixo | Baixo | Testes unitários + bench |
| `MAP-02..07` | **P2** | `MAP_COUPLING` | Multi-mapa | `MirageSectorClassifier` (`18` sites), `NavMeshGraph`, `UtilityLineupTaskCoordinator`, V4 CT | `9` arquivos chamam `MirageSectorClassifier`; paths Windows absolutos | Bloqueia suporte limpo a outros mapas | Ausência de `ISectorClassifier` e fábrica `IMapTacticalCatalog` | Baixo hoje / Alto para expansão | Introduzir interfaces por mapa e externalizar perfis JSON | Baixo | Alto | Teste com perfil mock `de_dust2` |
| `ARQ-02..03` | **P2** | `ARCHITECTURAL_DEBT` | Modularidade | `BotLocomotionDriver`, `UtilityLineupTaskCoordinator`, `OpeningRouteCanaryController`, `EconomyManager`, `ProDuelAndPreAimController`, `MovementAuthorityIsolation`, `MicroMoveEngine` | `2.040–4.467` LOC, `14` pares bidirecionais, `static` mutáveis | Acoplamento e baixa testabilidade isolada | Acúmulo de contratos + I/O + domínio + engine no mesmo arquivo | Baixo-Médio | Decomposição incremental por responsabilidade | Médio | Alto | Testes de domínio + build |
| `MOD-01..02` | **P2** | `ARCHITECTURAL_DEBT` | Contratos | `Models.cs`, `WorldAimTypes.cs`, `CtVec3`, DTOs em serviços | `1.161` LOC / `34` tipos em `Models.cs`; `4` tipos de vetor 3D | Dificulta descoberta e evolução de contratos | Mistura de domínio, DTO API e perfil de mapa | Baixo | Organizar em `Domain/<Subdomínio>/`, `Telemetry/Radar/`, `PositioningV4/Contracts/` | Baixo | Médio | Build + testes |
| `AUTH-05..06` | **P2** | `INTEGRATION_GAP` | Autoridade / Percepção | `CsBotManagerPlugin.OnTick`, `CsBotManagerPlugin.PositioningV4CtFullTeam.cs` | `OnTick:L1753-1822`; `L257` chama `FindImmediateThreat` legado | Precedência implícita e perda de oclusão de smoke na ameaça CT V4 | Falta de `SlotOwnershipLease` e overload sem `PerceptionAndIntelService` | Médio | Migrar para overload com `PerceptionAndIntelService` | Baixo | Baixo | Testes de smoke occlusion CT V4 |
| `PERF-09` / `MOD-03` / `MAP-04` / `ARQ-04` / `AUTH-07` | **P3** | `CONTROLLED_LIMITATION` / `NO_DEFECT` | Diversos | `MicroMoveEngine`, `NavMeshGraph`, `SiteClearAndPlantController`, Defuse | `SiteClearAndPlantController = 364` LOC; Defuse `IsStopping=false` + `IN_USE` | Sem defeito crítico; ajustes cosméticos opcionais | ONNX já mitigado; `BotController` v0.7.1 preservado | Baixo | Compartilhar `JsonSerializerOptions`, remover `ExecuteClientCommand("-use; slot1")` | Muito baixo | Baixo | Testes de defuse |

---

## 14. Propostas Técnicas Priorizadas

1. **Corrigir `AUTH-01` + `MAP-01` (P0/P1 cirúrgicos):** unificar `SlotAuthorityRegistry` (TR+CT V4) e substituir `BombACenter`/`BombBCenter` literais em `TrMacroPivotController` por `MapProfileManager.GetPlantZone`.
2. **Eliminar spikes e calor de CPU sem mudar lógica (`PERF-01`, `PERF-03`, `PERF-04`, `PERF-05..08`):** fila async para `PositioningV4TelemetryLogger` TR, propagar `tickPlayersCached`/`ProjectPointCached`, pré-indexar `MapProfileManager`, tirar JSON de dentro do `lock` no Radar.
3. **Otimizar `MovementArbitrator` (`PERF-02`) e unificar writers (`AUTH-02`, `AUTH-03`, `AUTH-06`):** buffer reuse sem LINQ no `MovementArbitrator`, `BotWeaponAuthorityGate` único (eliminando as `60.044` supressões) e `PerceptionAndIntelService` no CT V4.
4. **Corrigir eficiência tática observada no MR12 (`TAC-01`, `TAC-02`, `TAC-03`, `TAC-04`, `TAC-05`, `TAC-06`):**
   - Revisar rota/cobertura de `mid_connector_top_hold_underpass` e tolerância de `ct_b_site_market_crossfire_1868`;
   - Investigar os `3` `V4_RECOVERY_BUDGET_EXHAUSTED` em TR e calibrar gatilho de compromisso contra `TargetSaved (34.8%)`;
   - Ampliar portfólio TR validado (flash/molotov/HE além de `tr_a_ct_smoke_from_ramp_staging`), mantendo `FlashSafetyPolicy` estrita;
   - Mapear intents IGL (`HEAVY_A/B`, `ECO_STACK`) no V4 CT e corrigir `decision_id` repetido (`R17/R18`, `R19/R20`).
5. **Decomposição arquitetural segura (`ARQ-01..03`, `MOD-01..02`, `MAP-02..07`):** somente após estabilizar os itens 1–4, extrair módulos por domínio e `ISectorClassifier`.

---

## 15. Plano de Implementação Ordenado por Dependência

| Onda | Escopo | Dependência | Risco |
|---|---|---|---|
| **Onda 1 (Correções P0/P1 cirúrgicas)** | `AUTH-01`, `MAP-01`, `TAC-05`, `AUTH-06` | Nenhuma | Baixo |
| **Onda 2 (Quick wins de latência)** | `PERF-01`, `PERF-03`, `PERF-04`, `PERF-05..08` | Nenhuma (paralelizável à Onda 1) | Baixo |
| **Onda 3 (Arbitragem e autoridade única)** | `PERF-02`, `AUTH-02`, `AUTH-03` (`BotWeaponAuthorityGate`), `AUTH-05` | Onda 1 | Médio |
| **Onda 4 (Fechamento tático Mirage)** | `TAC-01`, `TAC-02`, `TAC-04` (3 stucks TR), `TAC-06`, `TAC-03` | Ondas 1 e 3 | Médio |
| **Onda 5 (Modularização incremental)** | `ARQ-01..03`, `MOD-01..02`, `MAP-02..07`, `AUTH-04` (bridge testável) | Ondas 1–4 estabilizadas | Médio-Alto |

---

## 16. Gates de Validação e Limitações / Evidências Ausentes

### 16.1 Gates Obrigatórios para Futuras Implementações (Não Executados Nesta Auditoria Read-Only)

- Preservação obrigatória de SHA-256 dos `6/6` artefatos protegidos (`BotController.dll`, `BotControllerApi.dll`, `BotControllerImpl.dll`, `mlmove_de_mirage.onnx`, `cs2_flash_ballistics.json`, `de_mirage_lineups.json`) e `ai_competitive.cfg` (Regra 06).
- Onda 1–2: Build Release `0` erros + xUnit direcionados (`225/225+`) + `FUNCTIONAL_GAPS 24/24` + benchmark 45s (`PositioningV4_TR max < 10 ms`).
- Onda 3–4: partida competitiva MR12 real (`0` exceções, `0` replays presos, `0` aliados cegados, `suppressed_weapon_writes` reduzido em `>90%`, `WINDOW_CONTROL`/`MID_CONTROL >= 80%`, `TargetSaved <= 15%`, `unrecovered_stuck = 0`).

### 16.2 Limitações e Evidências Ausentes Explicitadas

1. **Latência de cliente (`CLIENT_LATENCY_NOT_MEASURED`):** ambas as baterias (CSTV e MR12) rodaram sem cliente CS2 conectado (`client_cs2_count = 0`); frame time, interp e RTT real do jogador não foram medidos.
2. **Causalidade CSTV incompleta:** a execução curta (`45s`) teve desequilíbrio de `active_bots_avg` (`10.00` vs `9.36`) e `1` `GC Gen2` em `cstv_on`; no MR12 longo (`tv_enable=0`), picos `>20ms` foram maiores que na referência `tv_enable=1`. Não há prova causal para desativar CSTV.
3. **Estado explícito do site em utilitárias TR:** os registros brutos `utility_task_audit` não gravam o enum `PRE_EXECUTE/SITE_CONTESTED/SITE_CONTROLLED/POST_PLANT/EMERGENCY_ESCAPE`; a classificação foi inferida parcialmente de `CallerSource`/cancelamento (`INFERRED`).
4. **Tempo exato de saída de spawn (`spawn_exit_time_s`):** não exportado explicitamente no `positioning_v4_authority_audit` (`arrival_s P50 = 0.00s` por alinhamento de janela); classificado como `INSUFFICIENT_EVIDENCE`.
5. **Subagente arquitetural:** baseado em inspeção estática (`AGENT_REVIEWED`) e `graphify-out/GRAPH_REPORT.md` (commit base `b629cdc5`); `3` achados críticos (`AUTH-01`, `MAP-01`, `PERF-01`) foram duplamente verificados pelo agente principal diretamente no código-fonte atual.
6. **Testes `UTILITY_AND_CATWALK_SUITE`:** não re-executados nesta auditoria read-only.

---

## 17. Veredito Canônico da Auditoria

- **Veredito:** `AUDIT_COMPLETE_WITH_RECOMMENDATIONS`
- **Rótulo de revisão:** `AGENT_REVIEWED` (sem chancela humana `APPROVED_BY_USER`)
- **Artefatos-raiz gerados nesta auditoria:**
  - `reports/melhorias_pro/melhoria_pro_v3/tactical_arch_audit/baseline_manifest.json`
  - `reports/melhorias_pro/melhoria_pro_v3/tactical_arch_audit/cstv_comparison.json`
  - `reports/melhorias_pro/melhoria_pro_v3/tactical_arch_audit/architecture_static_audit.json`
  - `reports/melhorias_pro/melhoria_pro_v3/tactical_arch_audit/tactical_audit_summary.json`
  - `reports/melhorias_pro/melhoria_pro_v3/tactical_arch_audit/match_mr12/artifacts_manifest.json`
- **Regra 08 (Parada Obrigatória):** esta sessão encerra após auditoria e verificação final de integridade. Nenhuma alteração de código ou nova fase será iniciada sem aprovação explícita do usuário.
