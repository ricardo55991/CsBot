# CsBot — Validação Orgânica Final MR12 (`match_20261230_001509`)

- **Veredito Canônico:** **`FINAL_ORGANIC_MR12_PARTIAL`**
- **Natureza do dado:** `REAL` (partida competitiva completa, não-scriptada, servidor CS2 dedicado local `64 Hz`, economia real)
- **Rótulo de revisão:** `AGENT_REVIEWED` (`HUMAN_HOMOLOGATED = NENHUM` | pendente de chancela do usuário)
- **Parada obrigatória (Regra `08`):** nenhuma correção de código foi feita e nenhuma segunda partida foi iniciada; **aguardando avaliação e autorização explícita do usuário**.
- **Data UTC de geração:** `2026-12-30T00:53:47.468766+00:00`

---

## 1. Integridade, Baseline e Configuração Executada

| Item | Valor | Evidência / SHA-256 |
|---|---|---|
| DLL local e servidor (`DEPLOY_PARITY = True`) | `5932032` bytes | `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` (`0f7ef41c62e9253d77d5740b836ab5d871dca2895d7289d1c921c96855c189e2`) |
| Artefatos protegidos (pré e pós-partida) | `20/20` intactos | `reports/melhorias_pro/melhoria_pro_v3/final_organic_mr12/pre_match_preflight.json` (`5dec6cee94d0bc6741bd99d3ea6430d8b17c212b3ca17b88381d9d3fd1aa2591`) |
| Configuração de lançamento | `de_mirage`, `MR12`, `10` bots, `64 Hz`, `ai_competitive.cfg` | `reports/melhorias_pro/melhoria_pro_v3/prehomologation_final_closure/mr12_final_launch_config.json` (`a4f941987cbee1b29a37164602431407ce3e8e2ef2e22e9d85e710866e150aa9`) |
| Comando reproduzível | `python tools/run_mr12_match.py --out-dir reports/melhorias_pro/melhoria_pro_v3/final_organic_mr12 --cfg ai_competitive.cfg --max-wait-sec 2700` | `reports/melhorias_pro/melhoria_pro_v3/final_organic_mr12/runner_termination_report.json` (`b9d7a08b6bee75e640ebffcd5e0c660c959e9bed4c9560a15d82f4df0a0b14e2`) |
| Placar e encerramento natural | **CT `13 × 10` TR**, `23` rounds oficiais, `WIN_PANEL_MATCH` (`MATCH_COMPLETED_FLAG`), `1994.74 s` | `second_match_started = false`, `running_dedicated_after_stop = 0` |
| Estabilidade do servidor | `0` linhas de exceção no stdout | `reports/melhorias_pro/melhoria_pro_v3/final_organic_mr12/server_stdout.log` |
| Alterações de código/configuração | **Nenhuma** (código e `ai_competitive.cfg` preservados) | `git_head` preservado (`b629cdc5f2eceb617a481a8fe2e6f1971cacab14`) |

- **Natureza das métricas desta entrega:** todas as métricas abaixo são `REAL`, calculadas deterministicamente sobre os artefatos brutos de `match_20261230_001509` em `reports/melhorias_pro/melhoria_pro_v3/final_organic_mr12/forensic_audit_report.json` (`2fceed3c47062da02a6f87da6ac6018b4caee8436811842190af132ab1609650`). Classes com `support = 0` são reportadas como **`N/A`** (Regra `03`).

---

## 2. Matriz de Classificação por Domínio (Tracker)

| Domínio | Status Orgânico | Numerador / Denominador `(N/D)` e Principais Evidências | Evidência Bruta (SHA-256) |
|---|---|---|---|
| **`TR-04` (Freeze Time & C4)** | **`PASS_ORGANIC_OBSERVED`** | `23/23` (`100.00%`) rounds oficiais `NORMAL_FREEZE_RELEASE` (`2` registros pré-oficiais `R1` `INSUFFICIENT_EVIDENCE`); `0/7947` teleports com `is_freeze_time=true`; `0/241` slots com `max_freeze_disp_2d > 0.5u` (`max_disp=0.0`, `max_speed=0.0`) | `freeze_time_c4_summary_match_20261230_001509.json` (`b96ff13ec7feeb0d18908dd0dddefb626ee908ef305736a657ed6a28b1631d20`) |
| **`OBS-01` (Rastreabilidade)** | **`PASS_ORGANIC_OBSERVED`** | `162158/162158` (`100.00%`) eventos com `intent_source` preenchido; cadeia completa observada: `DECISION=131`, `INTENT=158819`, `AUTHORITY=3081`, `PHYSICAL_ACTION=44`, `RESULT=83` | `decision_trace_audit_match_20261230_001509.jsonl` (`35f8e79a93dc81b87f6d980245218ecaafc7a159dbc60c2c0eb883fe76a16fc7`) |
| **`CT-01` (PositioningV4 CT)** | **`PASS_ORGANIC_OBSERVED`** | `19/19` (`100.00%`) planos CT concluídos (`13/19` `ACTIVE_FULL_TEAM_5_OF_5` + `6/19` degradados); `19/19` handoffs V4→V3; `12` preempções de combate; `141/141` (`100.00%`) `bot_tracks` com movimento observado; `136` avaliações `ct_audio_defense` (`hidden_enemy_coordinates_exposed=false`) | `positioning_v4_ct_full_team_summary.json` (`612cff0b0a74fe192b3b94533acf6faddd03564561f683272b74f65c46ce2348`) |
| **`MOV-01` (Navegação TR V4)** | **`FAIL_ORGANIC_RESIDUAL`** | **`8` `OFF_ROUTE_UNRECOVERABLE`** no portal `1139->1219` (`area=1204`, `pos=[-1416.4, 694.8, -12.3]`, `phase=FINAL_APPROACH_V3`) + **`5` `V4_RECOVERY_BUDGET_EXHAUSTED`** (`723->722` / `722->724` / `574->541` / `718->719`) + **`1` `RESUME_OFF_CORRIDOR_REPLAN`** (`R11`) | `positioning_v4_full_route_summary.json` (`a6b687a00cba8c5af90ec1711203756bf3594e47f3b0d0d0aed85eaf36c0f39c`) |
| **`TR-02` (Continuidade TR V4)** | **`FAIL_ORGANIC_RESIDUAL`** | **`0/23` (`0.00%`) planos TR V4 concluídos** (`23/23` cancelados: `8` `OFF_ROUTE_UNRECOVERABLE`, `7` `BOT_DEATH_OR_INVALID`, `5` `V4_RECOVERY_BUDGET_EXHAUSTED`, `1` `MULTI_ENEMY_CONFIRMED_REPLAN`, `1` `RESUME_OFF_CORRIDOR_REPLAN`, `1` `BOMB_PLANTED`); `9/23` handoffs aprovados; `24` decisões de continuidade (`17` `LOCAL_ENEMY_VISIBLE_TRADER`, `5` `LOCAL_DAMAGE_NO_VISION`, `1` `HOLD_COVER_C4_NEAR_SITE`, `1` `MULTI_ENEMY_CONFIRMED_REPLAN`); `0` `concurrent_authority_ticks` | `positioning_v4_full_route_events_match_20261230_001509.jsonl` (`b2e7f7afb9787c5f8cb5fcceb8ed766805bc296db60d933144a63f5f77ebc888`) |
| **`X7` (Recuperação de Arma)** | **`PARTIAL_ORGANIC`** | `44/44` (`100.00%`) tarefas lançadas com `WeaponRestored=True`, `AuthorityRestored=True`, `ContinuityResumed=True`; `46/46` (`100.00%`) tentativas de throw com `InconsistencyReason=NONE`, `0/46` `IsReplayingAfterStop`; `6418/6418` (`100.00%`) escritas autorizadas via `WeaponAuthorityGate` (`0` suprimidas). **Ressalva:** `39` tarefas canceladas antes do throw permanecem `ContinuityStatus=PENDING` e `WeaponRestored=False` em `utility_task_audit.tasks[]` (incluindo `2` `PlayerHurtDuringThrow`: `R6` smoke e `R10` HE) — falta telemetria tick-a-tick de `ActiveWeapon` em cancelamento pré-throw | `utility_throw_audit_20261230_004810.json` (`8af6b9271f18ab25393b484d87d1e5f463d6b2dc9322dc7e22bf42b43728ba29`) |
| **`B4_08` (HE → Molotov & Segurança)** | **`PASS_ORGANIC_PARTIAL`** | **2 pares orgânicos HE + Molotov no mesmo round:** `R3` TR (`Saurak` HE `eff=True` + `Mordecai` molotov `eff=True` + `Twitch` molotov pós-plant `7.3u`, `eff=True`) e `R23` TR (`Vex` HE `eff=True` + `Kragor` molotov `eff=False`, `err2D=509u, dz=89u`). Bloqueios legítimos preservados: `HE_ALLY_SPLASH_RISK=1`, `HE_EARLY_WALL_BOUNCE_RISK=1`, `HE_TRAJECTORY_OBSTRUCTED_PRESERVED=1`, `OUT_OF_BALLISTIC_RANGE=1 (+1 cancel)`, `OBJECTIVE_LOCK=13710 (+5 cancel)`, `COMBAT_INTERRUPTION=1539 (+31 rejeições)` | `utility_task_audit_20261230_004810.json` (`9daec02e852d5f62efa887baaa95a769d1006c97a7e1df63fb0fd7db29b7ba38`) |
| **`UTL-01/02` (Utilitárias e Flashes)** | **`PARTIAL_ORGANIC`** | `105` planejadas → `83` aceitas → `46` iniciadas → **`44/46` (`95.65%`) lançadas** (`EventGrenadeThrown=44`): `33` smokes, `5` HE (`1` dano verificado `6 HP`), `5` molotov + `1` incendiary (`6` `EventInfernoStartburn`). `43/44` detonações atribuídas (`1` smoke não atribuída em `R21`, `EntityId=179`), `39/43` efeitos táticos verificados. **Flashes lançadas:** `0` (`N/A` para efetividade/cegueira; `FlashSafetyPolicy`: `0/3` aprovadas, `3/3` bloqueadas — `1` `FLASH_SELF_BLIND_RISK`, `2` `FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE`, `0` falsos negativos) | `flash_safety_contextual_audit.json` (`e5c23a9e7f259bb266e52522a61d23b543eefce62e807beff1b30c166284f054`) |
| **`PERF-10` (Latência e Correlação)** | **`INSTRUMENTED_AWAITING_CLIENT_CAPTURE`** | `32` janelas do servidor (**somente `R1..R4`**: `R1=12, R2=10, R3=6, R4=4`), **`0` amostras de cliente**, `detects_client_hud_color=false`: `22/32` (`68.75%`) `PLUGIN_COMPONENT_SPIKE`, `10/32` (`31.25%`) `SERVER_TICK_SPIKE`. Full-match: `125621` ticks, `63.71 Hz` efetivo, **`56786/125621` (`45.20%`) ticks > `15.625 ms`**, `p95=27.14 ms`, `p99=31.86 ms`, `max=638.76 ms` (`R1` freeze-end) | `perf10_correlation_report.json` (`c82b5e9ed521f069d3f98fdd6cfc266f9cf250750fb4afd45fd057d8186e9972`) |
| **`MLMOVE` (`16 Hz` ONNX)** | **`PASS_ORGANIC_OBSERVED`** | `30077` inferências válidas (`15.36 Hz` observado), `input_nan_or_inf_count=0`, `output_nan_or_inf_count=0`, latência `mean=3.124 ms`, `p95=3.657 ms`, `p99=3.948 ms`, `max=4.964 ms` | `mlmove_audit_on_20261230_004810.json` (`5b1cbc06caf8d1ab5015147d1cf2008879e985e19db42838377075d5360b0570`) |
| **Percepção & Autoridade** | **`PASS_ORGANIC_OBSERVED`** | `0/2622339` mismatches `spotted_mask`, `24338` confirmações visuais, `0` `blind_blocked`; `6418/6418` escritas autorizadas em `WeaponAuthorityGate` (`0` suprimidas, `494` emergências) | `perception_audit_20261230_004810.json` (`e92ce54fb9c688396b38f6d5c703b81b36bc3a278cd9e597e3b341cab708bcd4`) |
| **C4, Combate e Economia** | **`PASS_ORGANIC_OBSERVED`** | `13` `Beginplant` → `11` `Planted` (`2` aborted) → `7` `Exploded`, `2` `Begindefuse` → `1` `Defused` (`1` aborted); `ControlledBot`: `186` duelos (`108W/78L`), `140` kills de arma de fogo (`111/140` HS = `79.29%`), `2` FF kills excluídas; `46` registros econômicos (`123700` valor em utilitárias, `1` downgrade pós-compra) | `runtime_events_audit_20261230_001518.json` (`365a5a16bdb6f31c9ee94a0be5f50e1e161bfbdb0ba9c74f8b960643c7687e97`) |
| **`ARC-02` e Notas `P3` de revisão** | **`OPEN_PRESERVED`** | Backlog histórico e notas `P3` preservados sem alteração de código | `CsBot_Master_Issues_Tracker.md` |

---

## 3. Detalhamento dos Achados Críticos (Sem Correção — Somente Diagnóstico)

### 3.1 `MOV-01` + `TR-02` — Gargalo Recorrente em `1139->1219` e `723->722`/`722->724`
- **`8x OFF_ROUTE_UNRECOVERABLE` (`8/8 = 100.00%` dos `B_EXECUTE` que chegaram a `FINAL_APPROACH_V3`):**
  - Todos os 8 episódios (`R1, R2, R6, R10, R13, R14, R19, R22`) terminaram no **exato mesmo ponto**: `area=1204`, `portal=1139->1219`, `pos=[-1416.4, 694.8, -12.3]`, `stuck=OFF_ROUTE_UNRECOVERABLE`, `rec=False`.
- **`5x V4_RECOVERY_BUDGET_EXHAUSTED` (todos em `OPENING_TRANSIT`):**
  - `R5` (`722->724`, `s=2`, `[1232.3, 132.1, -166.7]`; parceiro `723->722`), `R9` (`723->722`, `s=6`, `[1188.7, 120, -163.9]`), `R16` (`722->724`, `s=5`, `[1232.5, 137.8, -166.8]`), `R20` (`723->722`, `s=8`, `[1183.9, 128, -164]`), `R23` (`723->722`, `s=1`, `[1187.1, 119.9, -163.9]`).
  - Contagem total de `recovery_attempt=true` no tick trace TR: `723->722` (`18`), `696->718` (`2`), `520->524` (`1`), `722->724` (`1`), `1114->1113` (`1`).
- **`1x RESUME_OFF_CORRIDOR_REPLAN`:** `R11` (`A_EXECUTE`, `area=2205` / `1122->1270`).
- **Nota positiva:** `0` `concurrent_authority_ticks`, `0` `knife_at_risk_violations`, `0` `simultaneous_choke_violations`, e a continuidade tática (`TR-02`) evitou cancelamentos imediatos por contato único (`24` decisões contextuais).

### 3.2 `X7` — Recuperação Física de Arma
- `44/44` (`100.00%`) tarefas que executaram throw reportaram `WeaponRestored=True`, `AuthorityRestored=True`, `ContinuityResumed=True` (`26` `MOVEMENT_OBSERVED`, `18` `LEGITIMATE_HOLD`).
- `46/46` tentativas de throw tiveram `InconsistencyReason=NONE`, `OriginDriftUnits=0`, `IsReplayingAfterStop=False`.
- As `2` interrupções `PlayerHurtDuringThrow` (`R6 Max util_6_16` smoke e `R10 Gunter util_10_41` HE) encerraram legitimamente (`ThrowLatencyMs=-1`), sem replay preso.
- **Lacuna de observabilidade:** nas `39` tarefas canceladas antes do throw, `utility_task_audit.tasks[]` manteve `WeaponRestored=False`/`ContinuityStatus=PENDING` (os `39` cancelamentos constam apenas em `OBS-01` `decision_trace_audit` e em `utility_throw_audit.recent_rejections`). Sem snapshot de `ActiveWeapon` no tick pós-cancelamento pré-throw, `X7` permanece **`PARTIAL_ORGANIC`**.

### 3.3 `B4_08` & `UTL-01/02` — Utilitárias e Segurança
- **`R3` (TR):** `Saurak` `hegrenade` (`throw=True, det=True, eff=True`, `err2D=161u`) + `Mordecai` `molotov` (`throw=True, det=True, eff=True`, `floorFireInChokepoint=True`) + `Twitch` `molotov` pós-plant (`7.3u/165u`, `eff=True`).
- **`R23` (TR):** `Vex` `hegrenade` (`throw=True, det=True, eff=True`, `err2D=183u`) + `Kragor` `molotov` (`throw=True, det=True, eff=False`, `err2D=509u, dz=89u`).
- **`R10` (CT):** `Kaelen` `hegrenade` (`HE_DAMAGE_VERIFIED`, `heDamage=6`); `Gunter` `hegrenade` cancelada por dano.
- **Post-plant molotov decisions (`133`):** `101` `PRESERVED`, `11` `COOLDOWN_ACTIVE`, `4` `ENQUEUED_POST_PLANT_MOLOTOV`, `1` `BLOCKED_SLOT_BUSY_OR_LOCKED`, `16` `HONEST_FALLBACK_NO_VALID_RANGE`.
- **Flashes (`N/A` para efetividade em partida):** `0` flashes lançadas organicamente (`flash_contextual_evaluations=0`); `lineups` de flash desabilitados por segurança (`DISABLED_UNSAFE_FLASH_BLINDS_ALLY`), e `FlashSafetyPolicy` bloqueou `3/3` avaliações contextuais (`0` falsos negativos).

### 3.4 `PERF-10` — Correlação de Latência e Perfil de Ticks
- **Top 5 janelas severas capturadas (`R1..R4`, cap de `32` janelas no buffer):**
  1. `auto_srv_1702` (`R1`, freeze-end): `tick=638.763 ms`, `ontick=264.499 ms`, `v4tr=212.671 ms`, `loc=31.666 ms` (`PLUGIN_COMPONENT_SPIKE`).
  2. `auto_srv_72` (`R1`, início): `tick=551.002 ms`, `ontick=546.442 ms`, `loc=393.203 ms`, `arb=176.590 ms`, `ml=87.687 ms`, `gc2=1` (`PLUGIN_COMPONENT_SPIKE`).
  3. `auto_srv_10509` (`R2`): `tick=518.209 ms`, `ontick=35.503 ms`, `v4ct=28.422 ms` (`PLUGIN_COMPONENT_SPIKE`).
  4. `auto_srv_17729` (`R3`): `tick=321.931 ms`, `ontick=15.095 ms`, `loc=12.289 ms` (`PLUGIN_COMPONENT_SPIKE`).
  5. `auto_srv_9875` (`R1`): `tick=289.938 ms`, `ontick=31.782 ms`, `loc=30.510 ms`, `arb=26.840 ms` (`PLUGIN_COMPONENT_SPIKE`).
- **Médias full-match (`125622` ticks):** `OnTick_Total` `mean=4.9727 ms`, `p95=9.5653 ms`, `p99=10.6702 ms`; `BotLocomotionDriver_Total` `mean=3.2662 ms`, `p95=7.6742 ms`; `MovementArbitrator_ResolveAndApply` `mean=1.1513 ms`, `p95=2.0635 ms`; `MicroMoveEngine_OnTick` `mean=1.0023 ms`, `p95=4.1020 ms`; `PositioningV4_TR` `mean=0.1517 ms`, `p95=0.6662 ms`; `PositioningV4_CT` `mean=0.1398 ms`, `p95=1.0139 ms`.
- **`PerceptionAndIntelService`:** `0` chamadas instrumentadas no profiler (`N/A`).
- **Limitação explícita `PERF-10`:** sem captura simultânea do cliente (`client_samples=0`), permanece **`INSTRUMENTED_AWAITING_CLIENT_CAPTURE`**; além disso, o buffer de `32` janelas saturou em `R4` e não registrou janelas de `R5..R23`.

---

## 4. Resíduos Preservados e Pendências para Avaliação do Usuário

1. **`MOV-01` + `TR-02` (P1 orgânico confirmado):** investigar por que `1139->1219` (`area=1204`, `[-1416.4, 694.8, -12.3]`) gera `8/8` `OFF_ROUTE_UNRECOVERABLE` em `B_EXECUTE` e por que `723->722`/`722->724` ainda acumulam `5` `V4_RECOVERY_BUDGET_EXHAUSTED`.
2. **`PERF-10` + Overruns `64 Hz`:** investigar os `45.20%` (`56786/125621`) de ticks acima de `15.625 ms` (especialmente picos de `R1` e `OnTick` em `auto_srv_1702`/`auto_srv_72`), rotação/expansão das janelas além de `R4`, e futura captura cliente+servidor.
3. **`X7` + `UTL-01/02`:** instrumentar `ActiveWeapon` em cancelamento pré-throw (`39` tarefas `PENDING` em `utility_task_audit`), investigar `1` detonação smoke não atribuída (`R21`), e avaliar segurança de flashes ofensivas (`0` lançadas organicamente).
4. **Resíduos históricos preservados:** `x7_rep_03` (`500 ms` em cenário controlado), `B4_08` (`3` `MOL` não lançadas e `1` `HE_ALLY_SPLASH_RISK` em `10×` isolado), `ARC-02`, notas `P3` da revisão independente anterior e `19` Pontos Mestres.
5. **Chancela do usuário:** pendente (`HUMAN_HOMOLOGATED = NENHUM`). Aguardando decisão explícita do usuário sobre o próximo passo (**Regra `08`**).
