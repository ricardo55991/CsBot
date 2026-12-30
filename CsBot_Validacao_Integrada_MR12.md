# CsBot — Validação Integrada Final MR12 (Auditoria Forense dos Blocos 1–5)

- **Data:** `2026-12-29`
- **Veredito Canônico:** **`INTEGRATED_VALIDATION_PARTIAL`**
- **Rótulo de Revisão:** `AGENT_REVIEWED` (`APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`)
- **Modo:** Execução real não-scriptada + diagnóstico forense **somente leitura** (zero alterações em `src/`, `tests/`, `tools/`, lineups, modelos ONNX, binários nativos ou `ai_competitive.cfg`; zero recompilação e zero deploy).
- **Checkpoint Estruturado:** `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/execution_checkpoint.json`

> [!IMPORTANT]
> **Por que `INTEGRATED_VALIDATION_PARTIAL` e não `PASS`?** A partida terminou naturalmente (`CT 13 x 10 TR`) sem exceções, crashes, `NaN/Inf`, `dual_owner` ou regressões de performance, com `CT-01` `20/20` e `MLMOVE 29.016/29.016` íntegros. Porém, a auditoria orgânica **confirmou dois defeitos funcionais P1**: **`TR-04`** (movimento físico do portador da C4 antes do `ROUND_FREEZE_END` em `21/23` rounds via `VELOCITY_ONLY_TELEPORT`) e **`MOV-01`** (`10/23` `V4_RECOVERY_BUDGET_EXHAUSTED`, sendo `7/10` no mesmo ponto `722->724`), além de `7/7` `TR:molotov` com `PHYSICAL_MISS` e `WINDOW_CONTROL` com `facing=0/18`/`held=0/18`.

---

## 1. Baseline e Integridade

| Item | Valor Verificado |
|---|---|
| `GIT_HEAD` | `b629cdc5f2eceb617a481a8fe2e6f1971cacab14` |
| DLL Local Release | `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` (`5821440` B, SHA-256 `20d66698a94e6e7bc065580d9ad5b3dd080d96d092af35284cdaf7a6d9c9d187`) |
| Paridade Local/Servidor (`DEPLOY_PARITY`) | `True` (mesmo tamanho e SHA-256 antes e depois da partida) |
| Artefatos protegidos intactos | `20/20` (`100.00%`) antes e depois da partida |
| `ai_competitive.cfg` SHA-256 | `dd5842f17c5a484aa7714a1802b6e4dd61575c45678b162d4252ec03c4419b9e` (`1491` B, intacto) |
| `mlmove_de_mirage.onnx` SHA-256 | `6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522` |
| Servidores dedicados ativos antes/depois | `0` / `0` |
| Preflight manifest | `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/preflight_manifest.json` (`9cc7446d16f5c72ffa1f9d5f932fcbb6122167a80b0d99eec5bcd0488a50dd96`) |

---

## 2. Configuração da Partida

- **Comando reproduzível:** `python tools/run_mr12_match.py --out-dir reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12 --cfg ai_competitive.cfg --max-wait-sec 2700`
- **Mapa / Formato / Bots / Tickrate:** `de_mirage`, `MR12` (`mp_maxrounds 24`), `10` bots, `64 Hz`, `mp_freezetime 15`, `mp_roundtime_defuse 1.92`, `mp_c4timer 40`, `tv_enable 1`.
- **Flags de produção ativas:** `CSBOT_POSITIONING_SHADOW_DISABLED=true`, `CSBOT_POSITIONING_V4_ENABLED=true`, `CSBOT_POSITIONING_V4_FULL_ROUTE_ENABLED=true`, `CSBOT_POSITIONING_V4_TR_TWO_BOT_ENABLED=true`, `CSBOT_POSITIONING_V4_CT_FULL_TEAM_ENABLED=true`, `CSBOT_POSITIONING_V4_CT_FIVE_BOT_ENABLED=true`, `CSBOT_POSITIONING_V4_CT_ROTATION_ENABLED=true`, `CSBOT_POSITIONING_V4_CT_SHADOW_ONLY_ENABLED=false`.
- **Sistemas ativos:** `MLMOVE ON` (`16 Hz`), `PositioningV4 CT+TR ON`, economia real (`bot_eco_limit 16000`, `bot_autobuy 0`), `OBS-01` (`DecisionTraceAuditLogger`) e `TR-04` (`FreezeTimeC4AuditLogger`) ativos, zero teleporte artificial, zero inventário artificial, zero cenários scriptados.

---

## 3. Resultado e Rounds

- **`match_id`:** `match_20261229_130123` (`debug_match_20261229_100129.md`)
- **Placar Final:** **`CT 13 x 10 TR`** (`23` rounds oficiais completos)
- **Motivo de Encerramento:** natural via `MATCH_COMPLETED_FLAG` (`reason = WIN_PANEL_MATCH`), `second_match_started = false`, `running_dedicated_after_stop = 0`, duração total `1839.66s`.
- **Distribuição dos `23` rounds oficiais (`26` linhas `[FIM_ROUND]` incluindo `2` `GameCommencing` de transição warmup→live + `1` final):**
  - `CTsWin`: `13/23` (`56.52%`)
  - `TargetBombed`: `4/23` (`17.39%`)
  - `TargetSaved`: `3/23` (`13.04%`)
  - `BombDefused`: `3/23` (`13.04%`)
- **Consistência `TAC-05`:** `48/48` `correlation_id` de decisão IGL únicos (`dup = []`), `1` round `[CHEESE]` orgânico (`[CHEESE] Stack Tático 4 no Bomb B`).

---

## 4. `MOV-01` — Navegação TR V4

- **Classificação:** **`CONFIRMED_DEFECT` (P1 no portal `722->724`) / `PARTIALLY_VALIDATED` (melhora comprovada nos portais anteriores)**
- **Resumo geral:** `unrecovered_stuck_count = 10/23` (`43.48%`, piorou frente a `6/17 = 35.29%` na Pós-Onda 5), `narrow_choke_cancels = 0`, `reentries_within_16t = 0`.
- **Todos os `10` eventos `V4_RECOVERY_BUDGET_EXHAUSTED`:**

| Round | Tick | Plano | Slot | Portal | Área | Posição `[x, y, z]` | Nó Final |
|---|---|---|---|---|---|---|---|
| `R01` | `1941` | `v4_r1_B_EXECUTE_s8_9` | `s8` | `722->724` | `819` | `[1232.1, 144.8, -166.6]` | `CANCEL_FAIL_CLOSED` |
| `R04` | `17863` | `v4_r4_B_EXECUTE_s1_5` | `s5` | `747->709` | `748` | `[1240, -305, -164]` | `CANCEL_FAIL_CLOSED` |
| `R05` | `25959` | `v4_r5_B_EXECUTE_s1_8` | `s1` | `722->724` | `722` | `[1232.1, 138.6, -166.6]` | `CANCEL_FAIL_CLOSED` |
| `R08` | `37210` | `v4_r8_B_EXECUTE_s5_8` | `s8` | `722->724` | `722` | `[1232.1, 138.6, -166.6]` | `CANCEL_FAIL_CLOSED` |
| `R09` | `43469` | `v4_r9_B_EXECUTE_s5_8` | `s8` | `722->724` | `722` | `[1232.1, 138.6, -166.6]` | `CANCEL_FAIL_CLOSED` |
| `R12` | `56392` | `v4_r12_B_EXECUTE_s5_8` | `s5` | `723->722` | `723` | `[1189.4, 120, -164]` | `CANCEL_FAIL_CLOSED` |
| `R13` | `64836` | `v4_r13_B_EXECUTE_s2_7` | `s7` | `205->230` | `205` | `[442.3, 445.2, -261.7]` | `CANCEL_FAIL_CLOSED` |
| `R16` | `76739` | `v4_r16_B_EXECUTE_s2_10` | `s10` | `722->724` | `722` | `[1232.1, 138.6, -166.6]` | `CANCEL_FAIL_CLOSED` |
| `R20` | `96461` | `v4_r20_B_EXECUTE_s2_6` | `s2` | `722->724` | `722` | `[1232.1, 138.6, -166.2]` | `CANCEL_FAIL_CLOSED` |
| `R22` | `106076` | `v4_r22_B_EXECUTE_s7_10` | `s10` | `722->724` | `722` | `[1232.1, 138.6, -166.6]` | `CANCEL_FAIL_CLOSED` |

- **Padrão forense de `722->724` (`R08 s8`, ticks `37146..37210`):** após entrar na área `722` vindo de `723->722`, o bot desacelera monotonamente contra `[1232.1, 138.6, -166.6]` (`vy: 98.3 → 20.1 → 14.3 → 10.2 → 7.2 → 5.1 → 3.6 → 2.6 → 1.8 u/s`) com `stuck_classification = NOT_STUCK` e `recovery_attempt = false` em **todos** os ticks anteriores, pulando diretamente para `RECOVERY_EXHAUSTED / CANCEL_FAIL_CLOSED` em `37210`!
- **Exposição e desempenho por portal histórico (nunca promovendo portal sem exposição):**

| Portal | Ticks Expostos | Round-Slots | Cruzados | `recovery_attempt` (rs) | Esgotamentos (rs) | Status |
|---|---|---|---|---|---|---|
| `723->722` | `248` | `16` | `13` | `15` | `1` confirmado (`R12 s5`) | `CONFIRMED_DEFECT` (residual) |
| `722->724` | `75` | `13` | `6` | `0` | **`7`** (`R01/R05/R08/R09/R16/R20/R22`) | **`CONFIRMED_DEFECT` (P1)** |
| `1139->1219` | `6` | `1` | `0` | `0` | `0` | `INSUFFICIENT_EVIDENCE` |
| `960->962` | `34` | `12` | `12` | `0` | `0` | `ORGANIC_VALIDATED` |
| `611->693` | `9` | `1` | `1` | `0` | `0` | `INSUFFICIENT_EVIDENCE` (1/1) |
| `743->783` | `24` | `6` | `6` | `0` | `0` | `ORGANIC_VALIDATED` |
| `389->504` | `12` | `2` | `2` | `0` | `0` | `ORGANIC_VALIDATED` (n=2) |
| `510->573` | `0` | `0` | `0` | `0` | `0` | **`NOT_EXERCISED`** |
| `783->789` | `23` | `7` | `7` | `0` | `0` | `ORGANIC_VALIDATED` |
| `757->981` | `132` | `22` | `22` | `0` | `0` | `ORGANIC_VALIDATED` |
| `1468->1496` | `0` | `0` | `0` | `0` | `0` | **`NOT_EXERCISED`** |

*(Nota: no parser bruto de trace, `exh_rs` marcou `3` para `723->722` porque inclui o parceiro ativo em `723->722` durante cancelamento do outro slot; a conferência por slot mostra `R12 s5` como único slot efetivamente em `RECOVERY_EXHAUSTED` em `723->722`.)*

---

## 5. `TR-02` — Continuidade Tática TR

- **Classificação:** **`PARTIALLY_VALIDATED`**
- **Comparativo direto vs Pós-Onda 5 (`match_20261228_023743`):**

| Métrica | Pós-Onda 5 (`17` planos) | MR12 Integrada (`23` planos) | Variação |
|---|---|---|---|
| `PLAN_COMPLETED` | `0/17` (`0.00%`) | **`3/23` (`13.04%`)** | `+13.04 pp` |
| `TEAM_HOLD_TIMEOUT` | `6/17` (`35.29%`) | **`0/23` (`0.00%`)** | `-35.29 pp` |
| `ENEMY_VISIBLE_INTERRUPTION` | `0/17` (`0.00%`) | `0/23` (`0.00%`) | estável |
| `DAMAGE_INTERRUPTION` | `0/17` (`0.00%`) | `0/23` (`0.00%`) | estável |
| `V4_RECOVERY_BUDGET_EXHAUSTED` | `6/17` (`35.29%`) | **`10/23` (`43.48%`)** | `+8.19 pp` (**10/11 `B_EXECUTE`!**) |
| `BOT_DEATH_OR_INVALID` | — | `7/23` (`30.43%`) | — |
| `LOCAL_PREEMPTION_TIMEOUT` | — | `2/23` (`8.70%`) | — |
| `MULTI_ENEMY_CONFIRMED_REPLAN` | `2/17` (`11.76%`) | `1/23` (`4.35%`) | `-7.41 pp` |
| `plans_resumed_after_combat` | `3` | `3` | estável |
| `plans_adapted_or_replanned` | — | `3` | `3` macro replans |
| `handoffs_v4_to_v3_approved` | `2` | `3` | `+1` |
| `active_leases_remaining` | `0` | `0` | íntegro |

- **Decisões de continuidade:** `CONTINUE_PLAN = 91`, `LOCAL_COMBAT_PREEMPTION = 34` (`13` episódios), `ADAPT_OR_REPLAN = 3`, `TEMPORARY_TEAM_HOLD = 2`.
- **Violação zero:** `knife_at_risk_violations = 0`, `simultaneous_choke_violations = 0`, `concurrent_authority_ticks = 0`.
- **Tabela completa dos `23` planos TR V4:**

| Round | Intent | Slots | Status Final | Motivo Cancel. | Retom. | Adapt. | Resultado Round |
|---|---|---|---|---|---|---|---|
| `R01` | `B_EXECUTE` | `s8/9` | `CANCELLED` | `V4_RECOVERY_BUDGET_EXHAUSTED` (`722->724`) | `0` | `0` | `CT / TargetSaved` |
| `R02` | `A_EXECUTE` | `s8/9` | `CANCELLED` | `MULTI_ENEMY_CONFIRMED_REPLAN` | `0` | `1` | `CT / CTsWin` |
| `R03` | `A_EXECUTE` | `s5/8` | `CANCELLED` | `BOT_DEATH_OR_INVALID` | `0` | `0` | `TR / TargetBombed` |
| `R04` | `B_EXECUTE` | `s1/5` | `CANCELLED` | `V4_RECOVERY_BUDGET_EXHAUSTED` (`747->709`) | `0` | `0` | `CT / TargetSaved` |
| `R05` | `B_EXECUTE` | `s1/8` | `CANCELLED` | `V4_RECOVERY_BUDGET_EXHAUSTED` (`722->724`) | `0` | `0` | `CT / CTsWin` |
| `R06` | `A_EXECUTE` | `s1/9` | `CANCELLED` | `BOT_DEATH_OR_INVALID` | `0` | `0` | `CT / CTsWin` |
| `R07` | `A_EXECUTE` | `s5/8` | `CANCELLED` | `BOT_DEATH_OR_INVALID` | `0` | `0` | `CT / CTsWin` |
| `R08` | `B_EXECUTE` | `s5/8` | `CANCELLED` | `V4_RECOVERY_BUDGET_EXHAUSTED` (`722->724`) | `0` | `0` | `TR / TargetBombed` |
| `R09` | `B_EXECUTE` | `s5/8` | `CANCELLED` | `V4_RECOVERY_BUDGET_EXHAUSTED` (`722->724`) | `0` | `0` | `CT / CTsWin` |
| `R10` | `A_EXECUTE` | `s5/9` | `CANCELLED` | `BOT_DEATH_OR_INVALID` | `0` | `0` | `CT / CTsWin` |
| `R11` | `A_EXECUTE` | `s1/8` | **`PLAN_COMPLETED`** | `—` | `1` | `0` | `TR / TargetBombed` |
| `R12` | `B_EXECUTE` | `s5/8` | `CANCELLED` | `V4_RECOVERY_BUDGET_EXHAUSTED` (`723->722`) | `0` | `0` | `CT / TargetSaved` |
| `R13` | `B_EXECUTE` | `s2/7` | `CANCELLED` | `V4_RECOVERY_BUDGET_EXHAUSTED` (`205->230`) | `0` | `0` | `CT / BombDefused` |
| `R14` | `A_EXECUTE` | `s6/7` | `CANCELLED` | `LOCAL_PREEMPTION_TIMEOUT` | `0` | `1` | `CT / CTsWin` |
| `R15` | `A_EXECUTE` | `s6/7` | `CANCELLED` | `BOT_DEATH_OR_INVALID` | `1` | `0` | `CT / CTsWin` |
| `R16` | `B_EXECUTE` | `s2/10` | `CANCELLED` | `V4_RECOVERY_BUDGET_EXHAUSTED` (`722->724`) | `0` | `0` | `CT / CTsWin` |
| `R17` | `B_EXECUTE` | `s6/10` | **`PLAN_COMPLETED`** | `—` | `0` | `0` | `CT / BombDefused` |
| `R18` | `A_EXECUTE` | `s7/10` | `CANCELLED` | `LOCAL_PREEMPTION_TIMEOUT` | `0` | `1` | `TR / TargetBombed` |
| `R19` | `A_EXECUTE` | `s6/10` | **`PLAN_COMPLETED`** | `—` | `0` | `0` | `CT / CTsWin` |
| `R20` | `B_EXECUTE` | `s2/6` | `CANCELLED` | `V4_RECOVERY_BUDGET_EXHAUSTED` (`722->724`) | `0` | `0` | `CT / CTsWin` |
| `R21` | `A_EXECUTE` | `s2/10` | `CANCELLED` | `BOT_DEATH_OR_INVALID` | `1` | `0` | `CT / CTsWin` |
| `R22` | `B_EXECUTE` | `s7/10` | `CANCELLED` | `V4_RECOVERY_BUDGET_EXHAUSTED` (`722->724`) | `0` | `0` | `CT / CTsWin` |
| `R23` | `A_EXECUTE` | `s7/10` | `CANCELLED` | `BOT_DEATH_OR_INVALID` | `0` | `0` | `CT / BombDefused` |

---

## 6. `CT-01` — Disciplina Defensiva CT

- **Classificação:** **`ORGANIC_VALIDATED`** (com ressalva **P2** em `WINDOW_CONTROL` `facing/held`; rotação V4 **`NOT_EXERCISED`** nesta amostra)
- **Execução global:** **`20/20` planos CT V4 concluídos** (`9` `full_team_completions`, `11` `degraded_completions`), `0` cancelamentos, `0` `member_losses`, `0` `edge_failures`, `0` `profile_mismatches`, `0` `dual_owner_ticks_total`, `0` `ownership_gap_ticks_total`, `0` `cleanup_failures`, `80` `spawn_departure_wave_releases`.
- **Deferência correta ao IGL (`3/23` rounds não-2-1-2):** `R01 CT_ECO_STACK_GAMBLE_A`, `R13 CT_ECO_STACK_GAMBLE_A`, `R18 CHEESE_4_STACK_B`.
- **Seção 13 (chegada, facing e hold por papel) + drift estritamente em `DEFENSIVE_HOLD`:**

| Papel CT | Ordens | Chegadas `(N/D)` | `facing_sector` | `held` | Drift médio em `DEFENSIVE_HOLD` | Drift máx em `DEFENSIVE_HOLD` |
|---|---|---|---|---|---|---|
| `A_ANCHOR` | `20` | `20/20` (`100.00%`) | `20/20` (`100.00%`) | `19/20` (`95.00%`) | `0.0u` | `0.0u` |
| `B_ANCHOR` | `20` | `20/20` (`100.00%`) | `18/20` (`90.00%`) | `18/20` (`90.00%`) | **`1.3u`** | **`22.8u`** |
| `CONNECTOR_ROTATOR` | `20` | `20/20` (`100.00%`) | `20/20` (`100.00%`) | `19/20` (`95.00%`) | `0.1u` | `0.4u` |
| `FLEX_ROTATOR` | `20` | `20/20` (`100.00%`) | `20/20` (`100.00%`) | `18/20` (`90.00%`) | `10.2u` | `101.6u` |
| `WINDOW_CONTROL` | `20` | `18/20` (`90.00%`) | **`0/18` (`0.00%`)** | **`0/18` (`0.00%`)** | `0.0u` (`n=6`) | `0.0u` |

- **Avaliação do drift `B_ANCHOR` / `WINDOW_CONTROL`:** dentro de `DEFENSIVE_HOLD`, o drift observado (`B_ANCHOR 1.3u avg / 22.8u max`, `WINDOW_CONTROL 0.0u`) **não** reproduziu o padrão controlado (`65.3→128.7u`, `70.2→98.5u`). O deslocamento maior medido desde `DEFENSIVE_STAGING` (`B_ANCHOR 216.4u avg`) reflete a transição normal de `DEFENSIVE_STAGING` → `DEFENSIVE_HOLD`. A ressalva real observada é **`WINDOW_CONTROL` `facing_sector=0/18` e `held=0/18`** na telemetria Seção 13 (merece inspeção direcionada).
- **Naturalidade do giro angular:** zero chamadas `ANGLE_ONLY_TELEPORT` registradas durante freeze time em `freeze_time_c4_audit`.

---

## 7. `UTL-01..03` — Utilitárias e Segurança Tática

- **Funil global (`utility_task_audit_20261229_133150.json` e `utility_throw_audit_20261229_133150.json`):**
  - Candidatos avaliados: `26.160` (`NOT_TACTICALLY_JUSTIFIED` / filtros pré-plano: `OBJECTIVE_LOCK=10.528`, `ETA_EXCEEDS_PLAY_DEADLINE=6.118`, `INVENTORY_MISSING=5.819`, `COMBAT_INTERRUPTION=1.243`, `OPPOSITE_SITE_SUBSTITUTE_EXISTS=1.142`, `STANDSPOT_EXPOSED_KNOWN_THREAT=371`, `OPPOSITE_SITE_DEFENDER_PROTECTED=293`, `REPLAY_PRECONDITION=265`, `OPPOSITE_SITE_ANCHOR_PROTECTED=230`).
  - `SELECTED` (`tasks_planned` / `tasks_accepted`): `142` / `103`
  - `THROWN` (`throws_started` / `throws_confirmed`): `48` / `48` (`100.00%`)
  - `DETONATED`: `47` atribuídas (+ `1` não atribuída)
  - `TACTICAL_EFFECT_VERIFIED`: **`36/47` (`76.60%`)**
  - `BLOCKED_BY_SAFETY` / cancelamentos legítimos: `55` (`EnemyVisibleBeforeThrow=31`, `STANDSPOT_EXPOSED_KNOWN_THREAT=12`, `OBJECTIVE_LOCK=6`, `RoundEndReset=3`, `PlayerHurtDuringThrow=1`, `incgrenade=2`).
- **Breakdown por lado e tipo (`tasks_accepted = 103`):**

| Lado:Tipo | `Completed` | `Cancelled` | `VERIFIED` / `HE_DAMAGE_VERIFIED` | `PHYSICAL_MISS` | Indef./Cancel. |
|---|---|---|---|---|---|
| `CT:smoke` | `28` | `35` | **`28`** (`100.00%` das comp.) | `0` | `35` |
| `CT:hegrenade` | `3` | `0` | **`2`** (`1 HE_DAMAGE_VERIFIED`, `1 VERIFIED`) | `1` | `0` |
| `CT:incgrenade` | `0` | `2` | `N/A` (0 comp.) | `N/A` | `2` |
| `TR:smoke` | `8` | `18` | **`5`** | `2` | `19` |
| `TR:hegrenade` | `2` | `0` | **`1`** | `1` | `0` |
| `TR:molotov` | `7` | `0` | `0` | **`7` (`100.00%`)** | `0` |

- **Lineups principais:** `CT:ct_a_caverna_smoke_from_site` (`26/58`), `CT:ct_b_apps_smoke_from_van` (`2/5`), `CT:ct_a_caverna_molotov_from_underpalace` (`0/2`), `TR:tr_a_ct_smoke_from_ramp_staging` (`6/20`), `TR:tr_b_market_smoke_from_apps` (`0/4` — afetado pelo colapso de `B_EXECUTE`!).
- **Segurança de flashes e física:** `flash_safety_policy`: `3` avaliações, `0` aprovadas, `3` bloqueadas (`FLASH_SELF_BLIND_RISK = 2`, `FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE = 1`), **`false_negatives_total = 0`**, **`allies_blinded_in_match = 0`**, **`max_ally_blind_duration = 0.00s`**, `stuck_replay_detected_count = 0`, `physical_inconsistency_count = 0`, `max_origin_drift_units = 0.03u`.
- **Áudio defensivo CT (`ct_audio_defense_audit_20261229_133150.json`):** `123` avaliações (`ForceFirearmSurvival=96`, `PreserveKeepWeapon=14`, `HoldAngleAlert=8`, `ContainSingleUtility=3`, `PreserveForRetake=2`), `15` `grenade_audio_records` (`NO_GRENADE_IN_RANGE=10`, `OCCLUDED=2`, `OVERRIDDEN_BY_OTHER_CUE=2`, `VALID_GRENADE_AUDIO=1`), `hidden_enemy_coordinates_exposed = false`.
- **Classificações:** `UTL-01 = PARTIALLY_VALIDATED` (`0` flashes orgânicas aprovadas + `7/7` `TR:molotov` `PHYSICAL_MISS`); `UTL-02 = ORGANIC_VALIDATED` (smokes/HE/áudio) e `PARTIALLY_VALIDATED` (`incgrenade`/flash); `UTL-03 = ORGANIC_VALIDATED` (`371` filtros pré-plano + `12` cancelamentos).

---

## 8. `TR-04` — Freeze Time e C4 (**PRIORIDADE ALTA — `CONFIRMED_DEFECT` P1**)

> [!CAUTION]
> **Observação humana 100% confirmada com causa-raiz exata em runtime real.** **NÃO é `POSITION_TELEPORT` (`teleport_has_pos = 0/12.104`).** Trata-se de **`VELOCITY_ONLY_TELEPORT` + `EARLY_MOVEMENT`** em **`21/23` rounds oficiais**!

- **Reconstrução causal exata (`freeze_time_c4_audit_match_20261229_130123.jsonl`, `16.905` linhas, `0` inválidas, sem BOM):**
  - **Eventos:** `PAWN_TELEPORT_CALL = 12.104` (`INSUFFICIENT_EVIDENCE = 7.861` fora do freeze/sem contexto, `VELOCITY_ONLY_TELEPORT = 4.243` **durante freeze time**), `FREEZE_MOVEMENT_SAMPLE = 4.144`, `PLAYER_SPAWN = 259`, `FIRST_PHYSICAL_MOVEMENT = 180`, `FIRST_NAV_ORDER = 98`, `C4_DISCIPLINE_OBSERVED = 46`, `ROUND_START = 25`, `ROUND_FREEZE_SUMMARY = 25`, `ROUND_FREEZE_END = 24`.
  - **Único caller de `pawn.Teleport` durante freeze time (`4.243/4.243 = 100.00%`):**
    - **`MovementAuthorityIsolation.ApplyCorridorSteer`** com `(has_pos=false, has_ang=false, has_vel=true)`: **`4.213` chamadas com `has_c4=true`** e `30` com `has_c4=false`.
  - **Gatilho imediato (`FIRST_NAV_ORDER` no mesmo tick de `ROUND_START`):**
    - `movement_intent = "NavigateNavMesh:C4Carrier_AdvanceToSite_A"` ou `"C4Carrier_AdvanceToSite_B"`, **`winning_writer = "BombObjective"`**, `lease_owner = "NONE"`.
  - **Deslocamento físico medido estritamente ANTES de `ROUND_FREEZE_END`:**
    - **`21/23` rounds oficiais (`R02..R07`, `R09..R23`)** deslocaram o portador da C4 entre **`66.40u` (`R03`) e `377.52u` (`R09`)**, atingindo **`235 u/s`** (`119`–`128` ticks antes do `FreezeEnd`, exatamente `2.0s` de janela de freeze!).
    - **`R13` (halftime):** `tp_cnt = 862`, `max_disp = 835.96u` (`first_mv_delta = 535` ticks antes do `ROUND_FREEZE_END`).
    - **`R01`:** também apresentou `FIRST_NAV_ORDER` (`t=330`) e `FIRST_PHYSICAL_MOVEMENT` (`t=339`, `disp=2.89u`) antes do `ROUND_FREEZE_END` de `t=1705`.
    - **Controle natural perfeito (`R08`):** `FIRST_NAV_ORDER` foi `HoldStop:SpotHold_PASSIVE_HOLD` (`TacticalNavigation`), gerando **`tp_cnt = 0`**, **`max_disp = 0.00u`** e `NORMAL_FREEZE_RELEASE` no exato tick `36853`.
  - **Descarte de `EconomyManager.EnforceC4Discipline`:** observado ~`95` ticks **após** o início do movimento (`R02`: movimento em `9522`, `EnforceC4Discipline` em `9608`), portanto **não** é a causa.

| Classificação `TR-04` | Ocorrências |
|---|---|
| `POSITION_TELEPORT` | **`0`** |
| `VELOCITY_ONLY_TELEPORT` | **`4.243`** (`4.213` C4 + `30` não-C4) |
| `ANGLE_ONLY_TELEPORT` | **`0`** |
| `EARLY_MOVEMENT` | **`21/23` rounds** (sumário `c4_carrier_classification`: `20` `EARLY_MOVEMENT`, `3` `NORMAL_FREEZE_RELEASE`, `2` `INSUFFICIENT_EVIDENCE` sobre `25` summaries incluindo warmup/transição) |
| `VISUAL_ARTIFACT` | **`0`** |

*(Nenhuma correção foi implementada nesta missão, em estrita conformidade com o modo somente leitura.)*

---

## 9. `OBS-01` — Auditoria Causal

- **Classificação:** **`PARTIALLY_VALIDATED`**
- **Integridade:** `decision_trace_audit_match_20261229_130123.jsonl` (`2.949.018` B, **`6.955` linhas**, `bad_lines = 0`, sem BOM).
- **Cadeia reconstruída (`stage:subsystem`):**
  - `DECISION:IGL` = `48` (`48` `correlation_id` únicos, `0` duplicados)
  - `DECISION:UTILITY` = `103` (`87` `Lineup:smoke`, `7` `Contextual:molotov`, `5` `Contextual:hegrenade`, `2` `Contextual:smoke`, `2` `Lineup:molotov`)
  - `AUTHORITY:MOVEMENT_ARBITRATOR` = `6.653` (`MicroMove=3114`, `TacticalNavigation=1531`, `EmergencyFallback=769`, `CounterStrafe=375`, `BombObjective=371`, `Unstuck=266`, `TradeSpacing=184`, `RoundLifecycle=43`)
  - `PHYSICAL_ACTION:UTILITY` = `48` (`36` smoke, `7` molotov, `5` hegrenade — todas `THROWN_CONFIRMED`)
  - `RESULT:UTILITY` = `103` (`53` smoke cancel, `36` smoke complete, `7` molotov complete, `5` hegrenade complete, `2` molotov cancel)
- **Lacuna registrada honestamente:** `stage == "INTENT"` dedicado = **`0`** emissões (a intenção trafega no campo `intent_source` dos eventos emitidos).

---

## 10. Performance e Comparativo com Baselines MR12

| Métrica | Onda 5 (`20` rds, `1629s`) | Pós-Onda 5 (`17` rds, `1300s`) | **MR12 Integrada (`23` rds, `1818s`)** |
|---|---|---|---|
| `effective_tickrate_hz` | `63.83 Hz` | `63.78 Hz` | **`63.82 Hz`** |
| `tick_wall_delta_ms` (`P50 / P95 / P99`) | — | — | `15.5289 / 17.9824 / 19.3756 ms` |
| `OnTick_Total P99` | `8.7223 ms` | `8.9723 ms` | **`8.1052 ms`** (`mean 4.0164`, `p50 3.5221`) |
| `MovementArbitrator_ResolveAndApply P99` | `1.8843 ms` | `1.9729 ms` | **`1.7804 ms`** (`mean 0.9489`, `p50 1.0021`) |
| `PositioningV4_TR P99` | — | — | `0.6359 ms` (`n=111.353`) |
| `PositioningV4_CT P99` | — | — | `0.9978 ms` (`n=111.353`) |
| `BotLocomotionDriver_Total P99` | — | — | `6.6674 ms` (`mean 2.7749`) |
| `MicroMoveEngine_OnTick P99` | — | — | `3.6937 ms` (`mean 0.8716`) |
| `UtilityTaskCoordinator_OnTick P99` | — | — | `0.0945 ms` |
| `RadarTelemetryService P99` | — | — | `1.2808 ms` |
| `PerceptionAndIntelService` | — | — | `N/A` (`0` amostras instrumentadas) |
| `MLMOVE ONNX` (`16 Hz`) | `25.682` (`p99 3.324ms`) | `20.411` | **`29.016/29.016`** (`p50 2.737 / p95 2.887 / p99 3.041ms`, `0 NaN/Inf`, `0 >10ms`) |
| `GC` (`gen0 / gen1 / gen2`) | — | — | `6367 / 731 / 20` (`54.85 GC0/1k ticks`), heap `41.65 / 64.56 MB` |
| CPU (`cores` / `% host`) | — | — | `0.815` cores (`4.07%` de `20` lógicos) |

*(Overhead médio do profiler: `0.591 us/tick`. Os novos loggers assíncronos `OBS-01` e `TR-04` não causaram regressão mensurável em `OnTick P99` ou `MovementArbitrator P99`.)*

---

## 11. Regressões e Integridade Global

- **Exceções `stdout` / `stderr`:** `0` / `0` *(1 linha contendo `"crash"` em `stderr` é a mensagem padrão `"Using breakpad crash handler"` da inicialização CS2)*.
- **Autoridade e memória:** `dual_owner_ticks_total = 0`, `ownership_gap_ticks_total = 0`, `concurrent_authority_ticks = 0` (CT e TR), `active_leases_remaining = 0`, `cleanup_failures = 0`, `trace_overflow_count = 0`, `trace_write_errors = 0`.
- **Autoridade de arma:** `read_only_queries_total = 104.266`, `write_attempts_authorized = 2.783`, `write_attempts_suppressed = 1` (`slot 10`, `BOT_LOCOMOTION_THROW_GRENADE`, `V4_WEAPON_AUTHORITY_LEASE`), `combat_emergencies_authorized = 2`.
- **Percepção:** `2.358.603` amostras `spotted_by_mask`, **`0` mismatches**, `18.644` oclusões por smoke, `0` coordenadas ocultas expostas.
- **Economia:** `46` rounds gravados, `172` smokes / `162` flashes / `73` molotovs / `61` HEs pós-compra (`$140.300`), `1` downgrade pós-compra, `enemy_economy_audit` `31/48` acertos exatos de buy-state (`mean_abs_err = 2008.5`).
- **Física e replays:** `stuck_replay_detected_count = 0`, `physical_inconsistency_count = 0`, `max_origin_drift_units = 0.03u`.

---

## 12. Matriz de Evidências (Natureza `REAL`, Caminhos Relativos)

| Artefato | Bytes | SHA-256 |
|---|---|---|
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/preflight_manifest.json` | `1647859` | `9cc7446d16f5c72ffa1f9d5f932fcbb6122167a80b0d99eec5bcd0488a50dd96` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/runner_termination_report.json` | `1446` | `3a360dc6fd4335d7d0ec0952f097d462e8799a08a0bf14ac64d0629c67b0f65d` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/artifacts_manifest.json` | `7191` | `fa810de34b4c443f3faba6eccba43a6f2f5b084aa0b5e3ef2e406f5c20252572` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/obs_tr04_artifacts_manifest.json` | `68528` | `55725cc8776fbf1b9c9d6a655fd1538bcb0050cf31b8463aca6a91b9174e6eb6` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/match_completed.flag` | `251` | `528bd0ed36f86dbc43895df22c287d998729baf218a5f8acb4a8de1623caa0a6` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/debug_match_20261229_100129.md` | `1398214` | `36e7e49146caa9930566ecde1ce89c1580bb842a8539bc6195fe45eab1f71835` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/integrated_mr12_audit.json` | `1251008` | `860d2c9b732d030bf9fef2cee6d6418afff221432d5c0cda34a17c27dff374f2` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/positioning_v4_full_route_summary.json` | `2821` | `b2d450b96a0eab6141daf3c5918ab813d72c49e7bcee8861297db15c97c40004` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/positioning_v4_full_route_events_match_20261229_130123.jsonl` | `60851` | `d849da11ac2a316ded627eb9e212cdb8a59921c0256c00420837c5decdf3062e` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/positioning_v4_tick_trace_match_20261229_130123.jsonl` | `5558226` | `c71a60d4b0adb42fd18303a6045061059bb19ecd710b4cca12715c52468fdd15` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/positioning_v4_ct_full_team_summary.json` | `2669` | `6044f20fd685f83f1eb4a8e3b2baa9d6a19ccfa527d667ffdab31f5882ae9232` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/positioning_v4_ct_full_team_events_match_20261229_130123.jsonl` | `57226` | `bc348d5fe07667e1cc0fb9fabe9fde63914d28bd4c570b2bc2a135ed14d2f936` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/positioning_v4_ct_tick_trace_match_20261229_130123.jsonl` | `7786357` | `278c4b4119119b35eb27260bba771dc6982116983c8264aeaecf1598a5050271` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/positioning_v4_authority_audit_20261229_133150.json` | `942807` | `4da5c2d47314c8ec8c57790fdb2e3a75e641714a25d537dca8b1c361a5db2772` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/utility_task_audit_20261229_133150.json` | `554707` | `2bbe14dd3c0e7506323d4d200cc8adeafc660b654cc12b2cbcdd4347d33e9e0a` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/utility_throw_audit_20261229_133150.json` | `103368` | `de3c8c1fd24c4665d3a170ed22924f23ee2f37d0ef78157991abf195256c6e35` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/utility_lifecycle_audit_20261229_133150.json` | `289` | `99ff531f2b462f0efd0fbafe4353bf6d00f9b1564dc89540b35c9973fb8f7c83` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/flash_safety_contextual_audit.json` | `2540` | `454b54f16cf4295ad685897a8ae19d31200521517e19f3e81714874fde4239e8` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/ct_audio_defense_audit_20261229_133150.json` | `106218` | `4f5af5de4b47ddd679e5212a9952335114f4e519724f2583608af84510685400` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/decision_trace_audit_match_20261229_130123.jsonl` | `2949018` | `a614947003c3223d9c770311a1a04a6b60958e01380e82dd68aa8c1efc0ae2bd` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/freeze_time_c4_audit_match_20261229_130123.jsonl` | `14169214` | `ce92fa0ac81c26680d95bfdb8df4bbac16d9df5c8d78bfb4777bf8c6495232c1` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/freeze_time_c4_summary_match_20261229_130123.json` | `136230` | `c0c95d5bd89223a9a0d310f4840674dcca82fc7e59e6f71337d33e01ff653ecd` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/server_tick_latency_audit.json` | `30508` | `eb22b95c0731879d1fe1b8885c9beda87ddc847a7a74f36af29102836ddba42f` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/csbot_component_latency_audit.json` | `5990` | `7df0db59fd7d4d83a36990c46cbf0df43a47dbcb12c00646d15f7ef2273340d9` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/mlmove_latency_audit.json` | `1259` | `fd9c0ef680870d0dada904629b7786504dfa3e98948c43caf4bc7eb263d4643c` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/mlmove_audit_on_20261229_133150.json` | `4982` | `600fe817f7df2fc5a08eaef9c6d4aa1a57a902f0b846b8826b559ca5add828cd` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/weapon_authority_audit_20261229_133150.json` | `888` | `2e1046e9f91802d7ce6deb9e695b4695dff63d32a8f79295a6549c78f4f3b82b` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/perception_audit_20261229_133150.json` | `517` | `4523f66a1913aa7ff0049fdd8b73d5a4c9752b07b01ce0bc18d925ef1a77ef1c` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/economy_audit_20261229_133150.json` | `83990` | `4aea72e9fc581f7ae5d779ffea80b64d5444a79cc9753d583c46048a0b6e32a6` |
| `reports/melhorias_pro/melhoria_pro_v3/final_integrated_mr12/duel_telemetry_20261229_133150.json` | `497727` | `0c562f69376e8d572408d69a9f7f5e32f815660764834f22fdad90aeb34ac8ec` |

---

## 13. Defeitos Confirmados

1. **`TR-04` (`P1` — `CONFIRMED_DEFECT`):** `21/23` rounds oficiais apresentam deslocamento físico do portador da C4 **antes do `ROUND_FREEZE_END`** (`66.40u–377.52u`; `835.96u` em `R13`) causado por `BombObjective:C4Carrier_AdvanceToSite_*` + `MovementAuthorityIsolation.ApplyCorridorSteer` executando `pawn.Teleport(null, null, vel)` (`4.213x` em C4, `30x` em não-C4, `has_pos = 0`).
2. **`MOV-01` (`P1` — `CONFIRMED_DEFECT` em `722->724`):** `10/23` `V4_RECOVERY_BUDGET_EXHAUSTED`, com **`7/10` exatamente em `[1232.1, 138.6, -166.6]`** sem disparar `recovery_attempt` antes de `CANCEL_FAIL_CLOSED`, cancelando `10/11` `B_EXECUTE`. Outros 3 pontos: `747->709`, `723->722` (`R12 s5`) e `205->230`.

---

## 14. Limitações

- Partida única (`n=1` MR12, `23` rounds): portais `510->573` e `1468->1496` tiveram `0` exposições (`NOT_EXERCISED`), `1139->1219` teve `1` exposição sem cruzamento (`INSUFFICIENT_EVIDENCE`), e `CT rotation_events = 0` (`NOT_EXERCISED`).
- `PerceptionAndIntelService` teve `0` amostras no profiler de componente (`N/A`).
- `DecisionTraceStage.INTENT` ainda não possui emissor dedicado em produção (`0` emissões).
- `server_tick_latency_audit.json` armazena janela móvel de `16.384` amostras para percentis (`P50/P95/P99`).

---

## 15. Tracker Atualizado

`CsBot_Master_Issues_Tracker.md` atualizado de forma estritamente preservativa em `2026-12-29`, preservando todos os `19` Pontos Mestres e histórico completo, atualizando os status orgânicos de `MOV-01`, `TR-02`, `CT-01`, `UTL-01..03`, `OBS-01` e `TR-04`, e registrando **`ARC-02`** (nomenclatura histórica de classes, métodos e arquivos — `RESIDUAL_OPEN`).

---

## 16. Recomendações Priorizadas (Aguardando Autorização)

1. **`P1` — Corrigir `TR-04`:** adicionar guarda explícita de `isFreezeTime` impedindo `BombObjective` de publicar `C4Carrier_AdvanceToSite_*` e impedindo `MovementAuthorityIsolation.ApplyCorridorSteer` de aplicar `pawn.Teleport(null, null, vel)` durante freeze time.
2. **`P1` — Corrigir `MOV-01` (`722->724`):** inspecionar geometria/colisão em `[1232.1, 138.6, -166.6]` e entender por que `recovery_attempt` permanece `false` durante toda a desaceleração monotônica até `CANCEL_FAIL_CLOSED` (e auditar `747->709`, `723->722`, `205->230`).
3. **`P2` — `UTL-01` (`TR:molotov`):** investigar por que `7/7` `TR:molotov` contextuais concluíram em `PHYSICAL_MISS` e ampliar oportunidade segura de flash orgânica.
4. **`P2` — `CT-01` (`WINDOW_CONTROL`):** auditar por que `facing_sector = 0/18` e `held = 0/18` mesmo com `18/20` chegadas na Seção 13.
5. **`P3` — `OBS-01` e `ARC-02`:** adicionar emissor `INTENT` opcional e planejar padronização de nomenclatura histórica apenas pós-homologação.

---

## 17. Veredito Final

- **Veredito Canônico:** **`INTEGRATED_VALIDATION_PARTIAL`**
- **Rótulo de Revisão:** `AGENT_REVIEWED`
- **`APPROVED_BY_USER`:** `FALSE`
- **`HUMAN_HOMOLOGATED`:** `NENHUM`
- **Próximo passo (Regra `08`):** parada obrigatória aguardando revisão humana sobre os dois defeitos P1 confirmados (`TR-04` e `MOV-01 722->724`) antes de qualquer nova correção ou homologação final.
