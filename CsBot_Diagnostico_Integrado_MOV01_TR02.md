# CsBot — Diagnóstico Integrado Forense: MOV-01 + TR-02

- **Data:** `2026-12-28`
- **Modo de execução:** `SOMENTE LEITURA — DIAGNÓSTICO CAUSAL` (**nenhuma correção implementada, nenhum deploy, nenhuma partida iniciada**)
- **Coordenação:** Integrador Central (`docs/agents/CENTRAL_INTEGRATOR.md`) consolidando investigação paralela *read-only* de **`NAVIGATION`** (`docs/agents/NAVIGATION.md`) e **`TACTICS + COMBAT`** (`docs/agents/TACTICS.md`, `docs/agents/COMBAT.md`)
- **Selo de revisão:** `AGENT_REVIEWED`
- **`APPROVED_BY_USER`:** `FALSE`
- **`HUMAN_HOMOLOGATED`:** `NENHUM`
- **Veredito canônico:** **`DIAGNOSIS_READY_FOR_IMPLEMENTATION`**

### Baseline Preservado Sem Mutação (Regra `01` e Regra `06`)

- **DLL implantada e local (paridade intacta):** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5541888` bytes, SHA-256 `6185197512eb117b802300e12c8342edd5f4a64a4e7dc4be056d4f2ff1472c36` (`DEPLOY_PARITY = True`, `20/20` artefatos protegidos intactos).
- **Orçamentos congelados preservados literalmente:** `MaxRecoveriesPerPhase = 1`, `MaxRecoveriesGlobal = 2`, `MaxBodyBlockYieldTicks = 38`, `StuckContinuousTicksThreshold = 64` (tetos de execução de recovery: `48`/`40` ticks).
- **Natureza dos dados:** `REAL` (partida MR12 não-scriptada `match_20261228_023743`, `de_mirage`, `17` rounds oficiais, placar final `CT 13 x 4 TR` após troca de lados entre R12 `CT 3 x 9 TR` e R13 `CT 9 x 3 TR`), além de leitura estática do código-fonte atual e comparação histórica com `960->962` (`Onda 5 R12 s8`).

### Artefatos Brutos Auditados (`REAL`)

| Artefato (caminho relativo ao repositório) | Bytes | SHA-256 completo |
|---|---:|---|
| `reports/melhorias_pro/melhoria_pro_v3/post_wave5_tr_v4_closure/mr12_match/positioning_v4_full_route_summary.json` | `2509` | `5035d9a4342e10672d50fa0c573de9e0b9116cb767200c65c127eaa82ec9bf71` |
| `reports/melhorias_pro/melhoria_pro_v3/post_wave5_tr_v4_closure/mr12_match/positioning_v4_full_route_events_match_20261228_023743.jsonl` | `47179` | `5f0b123a119d958834c2bf8cc9b1e6d97b0025f7737ec642407765501fd031e1` |
| `reports/melhorias_pro/melhoria_pro_v3/post_wave5_tr_v4_closure/mr12_match/positioning_v4_tick_trace_match_20261228_023743.jsonl` | `4509915` | `3d561652e71aeb2f019c0ec7d8e507e32597dfb1f11f6090ed2221249582b127` |
| `reports/melhorias_pro/melhoria_pro_v3/post_wave5_tr_v4_closure/mr12_match/debug_match_20261227_233749.md` | `946018` | `646228c67043bd8cf3728e8c74d3e33ca04a6f88cd005bfe746be0a3a7e810cc` |
| `reports/melhorias_pro/melhoria_pro_v3/post_wave5_tr_v4_closure/mr12_match/mlmove_audit_on_20261228_025911.json` | `5028` | `e93365d41bba1339587d7a7020c5bc51b5dd25ee349d605613efc2f679a5bee0` |
| `reports/melhorias_pro/melhoria_pro_v3/post_wave5_tr_v4_closure/mr12_match/duel_telemetry_20261228_025911.json` | `427441` | `487d7febb1be200f0d0a9814e84dc874f13ffa872be9e1d6717b91316039a4a6` |
| `src/CsBotManager/MapProfiles/de_mirage_nav_graph.json` | `544501` | `25f7d22beaf5fb85f9ff14f3f6f675786c2aaf3303e7325af22023d8cc062c13` |
| `CsBot_Fechamento_Funcional_TR_V4.md` | `21816` | `0a320eb65308691a94eec64e09765e654c62242cc8f36396b05e1479e144fb2d` |
| `CsBot_Auditoria_Funcional_Unificada.txt` | `1630628` | `6238d77e9106ac78ecad37345efe9ae1c0cfafe087b0cb6c0fa7a3239c657c11` |
| `CsBot_Master_Issues_Tracker.md` | `61542` | `8db7705574ab212165f1550f04c37fa9d0616e27a901a041bef91727140a3305` |

---

## 1. Resumo Executivo

A decomposição dos **`17` planos TR V4** da última MR12 (`match_20261228_023743`, `0/17` `PLAN_COMPLETED`, `2/17` `V4_TO_V3_HANDOFF_APPROVED`) revelou uma **separação estrutural quase perfeita** entre os dois domínios investigados:

| Grupo | Intent / Planos (`N/D`) | Motivo de encerramento (`N/D`) | Resultado competitivo do lado TR no round (`N/D`) | Domínio causal |
|---|---|---|---|---|
| **Navegação / Recovery** | **`B_EXECUTE`: `7/7` (`100.00%`)** (R01, R06, R09, R12, R13\*, R15, R17) | `V4_RECOVERY_BUDGET_EXHAUSTED` (`6/17`, `35.29%`) em `T-Spawn` entre `3.94s` e `7.95s`; `STUCK_INSIDE_NARROW_CHOKE_CANCEL_FAIL_CLOSED` (`1/17`, `5.88%`) em `R13` pós-handoff | **Derrota TR em `6/7` (`85.71%`)**: R01 `TargetSaved`, R09/R15/R17 `BombDefused`, R12/R13 `CTsWin`; vitória TR apenas em R06 (`1/7`, `14.29%`) | **`MOV-01` (`NAVIGATION`)** |
| **Continuidade Tática / Combate** | **`A_EXECUTE`: `10/10` (`100.00%`)** (R02, R03, R04, R05, R07, R08, R10, R11, R14, R16\*) | `TEAM_HOLD_TIMEOUT` (`6/17`, `35.29%`); `MULTI_ENEMY_CONFIRMED_REPLAN` (`2/17`, `11.76%`); `PREEMPTION_OSCILLATION_LIMIT` (`1/17`, `5.88%`); `BOT_DEATH_OR_INVALID` (`1/17`, `5.88%`, legítimo em R11) | **Vitória TR em `9/10` (`90.00%`)** (derrota apenas em R14 `CTsWin`, `1/10`, `10.00%`), porém **`0/10` concluídos** como plano V4 | **`TR-02` (`TACTICS` + `COMBAT`)** |

*\* Apenas `2/17` (`11.76%`) planos atingiram `V4_TO_V3_HANDOFF_APPROVED` (`R13` `B_EXECUTE` e `R16` `A_EXECUTE`).*

**Conclusão central:** Os `0/17` (`0.00%`) `PLAN_COMPLETED` **não** decorrem de uma única causa nem de regressão do `MLMOVE` (comprovadamente suprimido durante leases TR V4). Existem **duas cadeias causais primárias independentes em sua origem**:
1. **`MOV-01` (`7/7 B_EXECUTE`):** falha compartilhada de comunicação entre recovery, steering e detecção de stuck (`ClearActiveRecovery` apaga tudo; steering é *stateless* e realinha para o mesmo `pull28`; `StuckController.Evaluate` pré-queima `_noProgressTicks` durante o próprio recuo do recovery, resultando em `t_exhausted - t_recovery_start == 64` ticks em `5/5` esgotamentos `723->722`; e overshoot *off-route* em fatia minúscula de choke gera oscilação `180.0°` em `1139->1219 -> 1227`).
2. **`TR-02` (`9/10 A_EXECUTE` anômalos):** `TEMPORARY_TEAM_HOLD` congela o parceiro em `HoldStop` + `pawn.Teleport(vel=0,0,vz)` a `64 Hz` (`HoldPartnerInCover` é campo morto), bloqueia transições de fase (`STAGING_READY`/`FINAL_APPROACH_V3`), usa uma armadilha aritmética **`MaxTeamHoldTicks (224) < MaxLocalPreemptionTicks (256)`** acoplada à cauda de histerese de `48` ticks (qualquer duelo `> 176` ticks mata o plano!), executa `ADAPT_OR_REPLAN` como alias cosmético de `COLLECTIVE_ABORT` (`TriggerMacroReplan` morto), dispara `MULTI_ENEMY_CONFIRMED_REPLAN` com `confirmed_sector_enemies == 0` (`threatDist = 300f` hardcoded + agregação mapa-inteiro) e aciona `PREEMPTION_OSCILLATION_LIMIT` `1` tick após entrar na 3ª preempção espaçada.

---

## 2. Diagnóstico MOV-01 (Frente A — Especialização `NAVIGATION`)

**Resposta à pergunta central:** **Sim**, existe uma falha estrutural compartilhada na comunicação entre `PositioningV4StuckAndRecoveryController`, `PositioningV4CorridorSteeringController`, `PositioningV4CertifiedPortalTraversalController` e `PositioningV4TeamPlannerAndCoordinator` — composta por 4 defeitos confirmados (`M1..M4`), 1 defeito latente (`M5`) e 1 hipótese suportada (`H-MOV-01`).

### 2.1 Cadeia Causal Confirmada no Código-Fonte

- **`M1` (`CONFIRMED_ROOT_CAUSE`) — Steering *stateless* pós-recovery + `P0` sem direção falhada:**
  - `src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs` (`EvaluateBotTick` L978, L1311–1313, L1359–1364, L1419–1421, `ClearActiveRecovery` L1498–1508) passa apenas `(nav, phaseRoute, st.NavAreaIndex, x, y, z, currentNavAreaId)` para `CorridorSteering.EvaluateStep`. Ao sair do recovery (por `topoProgressed`, `canEarlyCancel` ou expiração), `ClearActiveRecovery(st)` zera `ActiveRecoveryUntilTick=-1`, `ActiveRecoveryStartTick=-1`, `ActiveRecoveryStrategy="NONE"`, `ActiveRecoveryStalledTicks=0`, `ActiveRecoverySubProbe=0`, `ActiveRecoveryOrigDirX/Y=NaN` e `ActiveRecoveryBestDistToTarget=double.MaxValue`.
  - No tick seguinte, `src/CsBotManager/PositioningV4/PositioningV4CorridorSteeringController.cs` (`EvaluateStep` L70–182) e `src/CsBotManager/PositioningV4/PositioningV4CertifiedPortalTraversalController.cs` (`EvaluateTraversal` L59–344) não sabem que houve recovery e recalculam exatamente o mesmo `tgt + normal * 28.0` (L322–335). Em `723->722` (`width=172.51u`, `mid=[1193.8, 128.0, -163.0]`, `pull28=[1167.8, 138.6, -162.0]`), `P0` (`TANGENTIAL_OBSTACLE_BYPASS`) empurra `(0.03, 1.00)` no mesmo bloqueio em `Y=120.0`, `P1` (`CURRENT_CORRIDOR_SAFE_CENTER_P1:area_723`) recua com sucesso `+32u` até `(1222.5, 115.8, -163.9)` (`spd=140.0 u/s`), e **`8` ticks após sair do recovery** `rec=NONE` comanda `dir=(-0.94, 0.35)` (`spd=176.4..176.9 u/s`) — vetor direto de `(1220.4, 118.8)` para `pull28=[1167.8, 138.6]` — devolvendo o bot ao mesmo ponto `(1190.9, 119.9, -163.9)` (`ang=174.2°`).
- **`M2` (`CONFIRMED_ROOT_CAUSE`) — Sobreposição da janela do `StuckController` com recovery ativo:**
  - `StuckController.Evaluate` (`PositioningV4TeamPlannerAndCoordinator.cs:L1269`) executa **mesmo com `inActiveRecovery == true`** (`L1423`). Como o recuo intencional de `CURRENT_CORRIDOR_SAFE_CENTER` produz `NavProgressUnits <= 0` (`stalled == true`), os ticks da própria manobra de recovery pré-queimam `_noProgressTicks` da janela congelada de `64` ticks seguinte.
  - **Prova empírica exata (`5/5`, `100.00%` dos esgotamentos `723->722`):** `t_exhausted - t_recovery_start == 64` ticks em todos os 5 casos (`R01: 2215-2151=64`, `R09: 41101-41037=64`, `R12: 55649-55585=64`, `R15: 68683-68619=64`, `R17: 76054-75990=64`), sobrando apenas ~`34` ticks (`0.53s`) pós-recovery antes de `V4_RECOVERY_BUDGET_EXHAUSTED`.
- **`M3` (`CONFIRMED_ROOT_CAUSE`) — Overshoot *off-route* em fatia minúscula (`1139->1219` → `1227`) + `inNarrowChoke` baseado só na aresta:**
  - Em `src/CsBotManager/PositioningV4/PositioningV4PhysicallyCertifiedPortalOverride.cs` (L70–78, L156–164), `1139->1219` possui `NavMeshErodedWidthUnits=5.99` (`MeasuredWallToWallUnits=143.93`), e `area 1219` é um triângulo minúsculo (`13.5 x 6.0u`, `Y=698.01..704`, `mid=[-1408.0, 701.0, -68.0]`, `pull28=[-1433.8, 690.1, -64.7]`).
  - Em `R13 s1` (`FINAL_APPROACH_V3`, `sup=False`), o bot saltou em `1138->1139` (`tk=61894`), atravessou `1173 -> 1203 -> 1227` (`X=-1436.2, Y=689.7, Z=-48.0`, já além do plano `X=-1408` com `signedDist ~ +28u`). O guard `MOV-RC1` (`!currentAreaOnCertifiedRoute` em `PositioningV4CertifiedPortalTraversalController.cs:L211-215,L267`) impediu `PORTAL_PLANE_CROSSED_FORWARD` e manteve `PORTAL_CROSSING` mirando em `pull28=[-1433.8, 690.1]`. O bot oscilou `180.0°` entre `X=-1429.6` e `X=-1438.0` (`spd=90.0..91.6 u/s`) dentro de `a=1227` até `inNarrowChoke` (`PositioningV4TeamPlannerAndCoordinator.cs:L1010`, que olha apenas `IsChokeEdge(areas[idx], areas[idx+1])`, não a área física `1227`) cancelar como `STUCK_INSIDE_NARROW_CHOKE_CANCEL_FAIL_CLOSED` (`tk=61997`).
- **`M4` (`CONFIRMED_ROOT_CAUSE`) — `IsSegmentClear` / `IsHullSegmentClear` invisíveis a obstáculos baixos (`<= 24u`):**
  - `PositioningV4CorridorSteeringController.cs:L238-246` e `src/CsBotManager/Plugin/CsBotManagerPlugin.V3AuthorityBridge.cs:L330-346` disparam `Trace.TraceEndShape` fino na altura `z + 24.0f`. Em `positioning_v4_full_route_summary.json`, **`21/21` (`100.00%`)** das chaves relevantes em `steering_recovery_reject_reasons` reportaram **`wall=0, hull=0`** (`TANGENTIAL_OBSTACLE_BYPASS|wall=0,hull=0,blocker=0,nav=17,diverse=0`, `P1:CURRENT_CORRIDOR_SAFE_CENTER|wall=0,hull=0,blocker=0,nav=13,diverse=14`, etc.).
- **`M5` (`CONFIRMED_ROOT_CAUSE` latente / `INSUFFICIENT_EVIDENCE` nos 7 eventos atuais):**
  - `DisableInternalNavSteerFallback` (`PositioningV4TeamPlannerAndCoordinator.cs:L1460-1461`) fica `false` em `OPENING_TRANSIT` e durante `inActiveRecovery`, permitindo que `src/CsBotManager/MovementAuthorityIsolation.cs:L631-632` invoque `NavMeshGraph.TryGetNextSteerTargetAlongPath` (A\* não filtrado) quando `rawDist2D > 120.0f`. Nos `7` eventos atuais `rawDist2D < 120u`, portanto não é a causa primária deles, mas permanece risco latente.
- **`H-MOV-01` (`SUPPORTED_HYPOTHESIS`) — `R06 s7` (`722->724`):**
  - Após consumir `MaxRecoveriesPerPhase=1` em `723->722` (`tk=25854..25895`) e entrar em `a=722` por `X=1232.1` (`tk=25904`), o bot tentou seguir `-X` (`dir=(-1.00, 0.01)`), caiu em `a=798` (`X=1232.1, Y=141.3, Z=-166.7`) com `permissibleStep=false` (`navEdgeDeltaZ=1.33u < 1.5u`, `dist=85u > 56u`) e sem budget restante na fase, esgotando em `tk=25968` (`spd=0.0`). Em contraste, `R13 s8` passou pelo mesmo `X=1232.1` (`a=819`), mas ainda tinha budget livre e superou o desnível via `UNCROSSED_PORTAL_MIDPOINT:area_724` com `vz=215.0` (`tk=60464..60472`).

### 2.2 Comparativo com `960->962` (Onda 5 `R12 s8`) e Descarte Formal de `MLMOVE`

- **Diferença estrutural `960->962` vs `723->722`:**
  - `960->962` (`CsBot_Auditoria_Funcional_Unificada.txt`, `Onda 5 R12 s8`, `tk=61750..61937`): `width=87.59u`, `mid=[736.2, -1147.8]`, `pull28=[723.8, -1172.8]`; o bot travava com **`spd=0.0`** em `(750.1, -1146.8, -258.2)` durante todo o `TANGENTIAL_OBSTACLE_BYPASS:area_962` (sanduíche quina + aliado atrás). Após `MOV-RC3`, `960->962` teve **`0` recorrências** na MR12 Pós-Onda 5.
  - `723->722` (`width=172.51u`, larga e caminhável em `7/12` tentativas reais): o recovery **`P1` efetivamente desengata o bot (`+32u`, `spd=140`)**, porém a falta de memória pós-recovery (`M1`) somada à janela sobreposta (`M2`) devolve o bot diretamente ao mesmo ponto de bloqueio `(1190.9, 119.9, -163.9)`.
- **Descarte formal de `MLMOVE` (`L-MOV-01` — `LEGITIMATE_BEHAVIOR`):**
  - `src/CsBotManager/CsBotManagerPlugin.cs:L1177-1183` inclui `IsSlotControlledByV4` em `IsOpeningCanaryActiveSlot`; `src/CsBotManager/BotLocomotionDriver.cs:L258` conecta essa guarda a `_microMoveEngine.IsSlotProtectedFromOverride`, além de bloquear `_botStates` e `ResolveAndApply` em `L949, L1094, L1238, L1554, L1574, L3933`. No trace real TR V4, `enemy_visible=false` e `took_damage=false` em `4294/4294` linhas (`0/4294`). Fora de V4, `MLMOVE` permaneceu íntegro (`20411/20411` inferências válidas, `0` NaN/Inf, `16 Hz`). *(Nota menor latente: `BotLocomotionDriver.cs:L258` não lista `IsV4ControlledSlot` diretamente e `MicroMoveEngine.cs:L1275,L1725` testa `&& !IsEnemyVisible`.)*

### 2.3 Avaliação Crítica: Memória Pós-Recovery vs Folga de Hull vs Replanejamento Topológico

| Abordagem | Veredito Técnico | Prós | Contras / Riscos |
|---|---|---|---|
| **(a) Memória temporária leve de ponto/direção falhada por `portalDigest` + `failedDir` no `P0` + separação da janela `_noProgressTicks` durante recovery** | **Núcleo mínimo necessário** | Resolve diretamente `M1` e `M2`; agnóstica a mapa; zero custo A\*; preserva `1/2/38/64/48`; só nasce após stuck real e expira em `topoProgressed`/troca de fase. | Sozinha não detecta obstáculos `<24u` no `P0` (mitigado por passar `failedDir` pré-recovery) nem resolve overshoot *off-route* (`M3`). |
| **(b) Folga de hull (`±14u`) já no steering normal** | **Insuficiente isolada** | Poderia centralizar passagem em portas estreitas. | Com `TraceEndShape` atual em `z+24u`, `wall=0, hull=0` em `100.00%` da MR12 — não enxerga o bloqueio real; traces extras a `64 Hz` arriscam regressão em `OnTick P99` (`8.9723 ms`). |
| **(c) Replanejamento/desvio topológico de portal (A\*)** | **Sobredimensionada para `723->722`; aplicável apenas a overshoot *off-route* (`M3`)** | Trata casos em que o bot cai fora da rota certificada (ex.: `a=1227` após `1139->1219`). | `723->722` é transponível (`7/12` cruzamentos na MR12); banir a aresta via A\* eleva blast radius (`DetourRatio`, `B_APPS` override, CPU). |

---

## 3. Diagnóstico TR-02 (Frente B — Especialização `TACTICS` + Revisão `COMBAT` e `NAVIGATION`)

**Resposta à pergunta central:** **Não.** No estado atual, `TEMPORARY_TEAM_HOLD` **não** possui condições adequadas para produzir retomada produtiva, adaptação real ou cancelamento legítimo.

### 3.1 Cadeia Causal Confirmada no Código-Fonte

- **`T1` (`CONFIRMED_ROOT_CAUSE`) — Congelamento incondicional em `HoldStop` + `Teleport(0,0,vz)` a `64 Hz` + bloqueio de transições:**
  - `src/CsBotManager/PositioningV4/PositioningV4TacticalContinuity.cs:L191-218` dispara `TEMPORARY_TEAM_HOLD` se `ctx.PartnerCanTrade || ctx.SelfPhase >= STAGING_APPROACH || ctx.C4NearTargetSite`. Assim, em `STAGING_APPROACH`, `STAGING_READY`, `FINAL_APPROACH_V3` e `READY_ON_SPOT`, o hold é **incondicional** — mesmo quando o parceiro está longe sem capacidade real de trade (ex.: `R02/R04/R05/R10/R16`).
  - `PositioningV4TeamPlannerAndCoordinator.cs:L918-947` executa e dá `return` no Passo 1 (antes das transições de fase `L1143-1245`), travando `STAGING_READY` (`R03`, `R08`) e `FINAL_APPROACH_V3` (`R16`).
  - `src/CsBotManager/PositioningV4/CsBotManagerPlugin.PositioningV4.cs:L615-624` traduz `HoldStop: true` em `pawn.Bot.IsStopping = true` + **`pawn.Teleport(null, null, new Vector(0f, 0f, pawn.AbsVelocity?.Z ?? 0f))` a `64 Hz`**. `HoldPartnerInCover: true` é **campo morto nunca lido**. Resultado real no `tick_trace`: `0.0u` de deslocamento horizontal em **`R03 s7`**, **`R04 s9`**, **`R05 s7`** e **`R16 s10`** (em `R02/R10` apenas queda residual em Z).
- **`T2` (`CONFIRMED_ROOT_CAUSE`) — Armadilha matemática `MaxTeamHoldTicks (224) < MaxLocalPreemptionTicks (256)` acoplada à histerese:**
  - `PositioningV4TeamPlannerAndCoordinator.cs:L745` força `PartnerInActiveCombat = rawCtx.PartnerInActiveCombat || partnerSt.IsLocallyPreempted`.
  - `st.TeamHoldStartedTick = -1` (`L949`) só ocorre depois que o parceiro encerra o combate **e** completa todos os `ResumeHysteresisTicks = 48` (`0.75s`). Como `224 - 48 = 176` ticks (`2.75s`), **qualquer combate `> 176` ticks garante `TEAM_HOLD_TIMEOUT`**, matando o plano `32` ticks antes do limite individual (`256`).
  - **Prova empírica:** todos os **`6/6` timeouts** (`R02`, `R03`, `R04`, `R05`, `R10`, `R16`) duraram **exatamente `224` ticks** (`3.50s`). Em **`R10 tk=46717`**, `partner_enemy_visible = False` no tick do timeout — o hold matou o plano ainda durante a cauda de histerese!
- **`T3` (`CONFIRMED_ROOT_CAUSE`) — `ADAPT_OR_REPLAN` é alias cosmético de `COLLECTIVE_ABORT`:**
  - `TriggerMacroReplan: true` (`PositioningV4TacticalContinuity.cs:L222-223`) é **código morto**. `PositioningV4TeamPlannerAndCoordinator.cs:L799-804` chama o mesmo `AbortAndReturn` usado por `COLLECTIVE_ABORT`.
  - `RestoreV4PairToUtilityAi` e `RestoreSingleV4BotToUtilityAi` (`CsBotManagerPlugin.PositioningV4.cs:L578,L582,L659-684`) invocam `RestoreCanaryBotToUtilityAi` (`src/CsBotManager/CsBotManagerPlugin.cs:L9005-9040`), que limpa navegação e manda os bots de volta ao `StagingSpotId` original (`hurry: false, Medium_Tactical`) — **zero chamada** a `TrMacroPivotController` ou `PacingAndFallbackController` (`8/17` `ADAPT_OR_REPLAN`, `0` replans efetivos).
- **`T4` (`CONFIRMED_ROOT_CAUSE`) — `MULTI_ENEMY_CONFIRMED_REPLAN` disparado com `confirmed_sector_enemies == 0`:**
  - `CsBotManagerPlugin.PositioningV4.cs:L464` hardcoda **`threatDist = enemyVisible ? 300f : 9999f`**, garantindo `300f <= MultiEnemyReplanRangeUnits (900f)` sempre que o bot vê qualquer inimigo.
  - `CsBotManagerPlugin.PositioningV4.cs:L354-358` agrega `_v4SeenEnemySlotsBuffer` sobre **todos os `5` TRs no mapa inteiro** (janela `3.0s`), e `SectorId.Contains("A"/"B")` falha quando vazio. Resultado: **`R07`** (`tk=33491 -> 33492`, `1` tick!) e **`R14`** (`tk=65883`) abortaram com **`confirmed_sector_enemies = 0`**.
- **`T5` (`CONFIRMED_ROOT_CAUSE`) — `PREEMPTION_OSCILLATION_LIMIT` dispara `1` tick após entrada legítima na 3ª preempção espaçada:**
  - `PositioningV4TacticalContinuity.cs:L142-143` testa `currentPreemptCount >= 3 && HasImmediateSelfThreat(in ctx)` **sem exigir `!st.IsLocallyPreempted`** e **sem janela deslizante**.
  - Em **`R08`**, `s2` (`Kragor`, AWP) teve 2 engajamentos reais espaçados com **2 retomadas produtivas** (`tk=37641..37790` = `149t` / `2.33s`, gap `59t` até `37849`; `tk=37849..37950` = `101t` / `1.58s`, gap `89t` até `38039`). Na 3ª entrada (`tk=38039`, `PreemptCount=3`), o tick seguinte (`tk=38040`, `16ms`) abortou coletivamente o plano com `5` TRs vivos, `94.5s` restantes, `s9` em `STAGING_READY` e `c4_near_site=true` (e `Kragor` abateu `Kaelen` com AWP logo após em `[01:32]`).
- **`T6` (`CONFIRMED_ROOT_CAUSE`) — `HOLD_COVER_C4_NEAR_SITE` apenas renomeia o congelamento `HoldStop`:**
  - `PositioningV4TacticalContinuity.cs:L216` alterna somente a string de razão (`HOLD_COVER_C4_NEAR_SITE` vs `HOLD_FOR_PARTNER_COMBAT`). Ocorreu em `R02/R03/R05/R08/R11` (em `R03/R05/R08/R11` a C4 sequer pertencia à dupla V4!), resultando em `TEAM_HOLD_TIMEOUT` em `R02/R03/R05` em vez de cobertura real ou handoff de plant.
- **`H-TR-01` (`SUPPORTED_HYPOTHESIS`) — `WeaponFire` com `ttlSeconds = 3.5f` (`224` ticks) e sem oclusão acústica:**
  - `src/CsBotManager/TacticalCalloutSystem.cs:L536` e `CsBotManagerPlugin.PositioningV4.cs:L465-473` mantêm `critSound = true` por `224` ticks (`+ 48` histerese = `272` ticks > `256` e > `224`), sem aplicar `IsThickWallAcousticOcclusion` (que existe apenas para granadas em `CsBotManagerPlugin.cs:L3909`). Explica diretamente **`R16`** (`tk=74821` `LOCAL_CRITICAL_SOUND_PREEMPT` com `sV=False, pV=False, dmg=False`, `164` ticks até `sV=True` em `tk=74985`, timeout em `tk=75045`).
- **`H-TR-02` (`SUPPORTED_HYPOTHESIS`) — Risco de captura por `UtilityTaskCoordinator` durante `LOCAL_COMBAT_PREEMPTION`:**
  - `_leasedSlots.Remove(botSlot)` (`PositioningV4TeamPlannerAndCoordinator.cs:L823`) desativa `IsSlotControlledByV4`; assim `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs:L119` (`IsSlotObjectiveOrLeaseLocked`) pode retornar `false` e `CsBotManagerPlugin.PositioningV4.cs:L440-441` pular `EvaluateBotTick`, congelando `IsLocallyPreempted = true` até o timeout do parceiro.
- **`H-TR-03` (`SUPPORTED_HYPOTHESIS`) — Deadlines `Lifecycle` contínuos durante hold/preempção:**
  - `src/CsBotManager/PositioningV4/PositioningV4LifecycleContracts.cs:L77-83,L119-120` não pausam `GlobalTacticalDeadlineMs (38000)`, `OpeningPhaseDeadlineMs (14000)`, `StagingApproachDeadlineMs (18000)` ou `StagingReadyHoldDeadlineMs (3000)` durante preempção/hold. Houve `0/17` hits neste MR12 porque `224` ticks matou antes, mas é risco secundário certo após corrigir `T1/T2`.

### 3.2 Avaliação das 9 Dimensões Táticas no Código Atual

| Dimensão | Avaliação Real (`src/CsBotManager/`) |
|---|---|
| 1. Aliados vivos e funções | **Frágil:** `PartnerCanTrade` verifica apenas `pairDistU <= 480.0` (Euclidiana 2D, sem Nav/ΔZ/LOS/arma/flash); `SelfIsEntry` é sempre `false` para papéis `SUPPORT`/`LURK`. |
| 2. Inimigos legitimamente conhecidos | **Defeituosa:** `threatDist = 300f` hardcoded (`L464`); `_v4SeenEnemySlotsBuffer` mapa-inteiro em `3.0s` (`L354`); `WeaponFire` TTL `3.5s` sem oclusão de parede. |
| 3. Tempo restante | **Desconectada:** `remEtaSec` é estático (`0.5 * TotalP95Ms`); `MaxTeamHoldTicks = 224` ignora `89.5s–101.5s` restantes no round; deadlines `Lifecycle` não pausam. |
| 4. Localização e posse da C4 | **Cosmética:** `HOLD_COVER_C4_NEAR_SITE` só renomeia o congelamento `HoldStop`; em `14/17` rounds a C4 nem estava na dupla V4. |
| 5. Progresso da execução | **Linear/rígida:** `TraveledDistanceU / TotalNavLengthUnits` não é topológico; `SelfPhase >= STAGING_APPROACH` congela até `STAGING_READY` e `FINAL_APPROACH_V3`. |
| 6. Cobertura e capacidade de trade | **Inerte:** `HoldPartnerInCover` é campo morto; `Teleport(0,0,vz)` `64 Hz` paralisa o parceiro onde estiver, sem buscar cobertura nem executar *swing* de trade. |
| 7. Estado do bombsite | **Sub-instrumentado:** `SectorId.Contains("A"/"B")` retorna `0` quando vazio; não considera smokes/molotovs/controle real do site. |
| 8. Risco de continuar | **Campos mortos:** `SelfRecentDamageHp`, `HasPrimaryFirearm` e `ActiveStrategyIntent` não participam de `Evaluate`. |
| 9. Alternativas táticas | **Ausentes:** `TriggerMacroReplan` é morto; `ADAPT_OR_REPLAN` == `COLLECTIVE_ABORT` (devolve para `StagingSpotId`, sem `TrMacroPivotController`). |

---

## 4. Evidências por Evento (`REAL` — `match_20261228_023743`)

### 4.1 Todos os `7` Eventos `MOV-01` + Comparativo `723->722` (`13` tentativas) e `960->962`

| Round / Slot | Portal / Área | Ticks chave (início → recovery → pós → cancelamento) | Posição / Velocidade / Direção | Causa & Δticks (`t_exh - t_rec`) |
|---|---|---|---|---|
| **R01 s2** | `723->722` (`a=723`) | `tk=1973` entra `723`; `tk=2151` `TANGENTIAL_OBSTACLE_BYPASS:area_722`; `tk=2167..2175` `CURRENT_CORRIDOR_SAFE_CENTER_P1:area_723`; `tk=2183` `rec=NONE`; `tk=2215` `CANCEL_FAIL_CLOSED` | `(1190.3,119.9,-163.9)` `spd=69.2` `dir=(0.03,1.00)` → recua a `(1222.5,115.8)` `spd=140.0` → volta `dir=(-0.94,0.35)` `spd=176.9` → `(1190.9,120.0)` `ang=174.2°` | `M1` + `M2` (`2215-2151 = 64t`) |
| **R06 s7** | `722->724` (`a=722→798`) | `tk=25854` `TANGENTIAL_OBSTACLE_BYPASS:area_724`; `tk=25879` `SAFE_CENTER_P1:area_723`; `tk=25904` entra `a=722`; `tk=25944` `a=798`; `tk=25968` `CANCEL_FAIL_CLOSED` | `(1189.6,120.0)` → `(1232.1,128.6,-166.7)` `dir=(-0.99,0.12)` → `(1232.0,141.3,-166.6)` `spd=0.0` | `H-MOV-01` (budget `1/phase` já gasto em `723->722` + `permissibleStep=false`) |
| **R09 s2** | `723->722` (`a=723`) | `tk=40952` entra `723`; `tk=41037` `TANGENTIAL_OBSTACLE_BYPASS:area_722`; `tk=41053..41061` `SAFE_CENTER_P1:area_723`; `tk=41069` `rec=NONE`; `tk=41101` `CANCEL_FAIL_CLOSED` | `(1190.3,119.9)` `spd=69.2` → `(1222.5,115.8)` `spd=140.0` → `dir=(-0.94,0.35)` `spd=176.8` → `(1190.0,119.9)` `spd=0.0` | `M1` + `M2` (`41101-41037 = 64t`) |
| **R12 s9** | `723->722` (`a=723`) | `tk=55500` entra `723`; `tk=55585` `TANGENTIAL_OBSTACLE_BYPASS:area_722`; `tk=55601..55609` `SAFE_CENTER_P1:area_723`; `tk=55617` `rec=NONE`; `tk=55649` `CANCEL_FAIL_CLOSED` | `(1190.0,119.9)` `spd=72.4` → `(1222.3,115.8)` `spd=140.1` → `dir=(-0.94,0.35)` `spd=176.4` → `(1190.9,119.9)` `ang=174.2°` | `M1` + `M2` (`55649-55585 = 64t`) |
| **R13 s1** | `1139->1219` (`a=1227`) | `tk=61756` handoff V4→V3 (`a=853`); `tk=61894` `1138->1139`; `tk=61902` `1139->1219`; `tk=61910..61926` `1173→1203`; `tk=61934..61997` `a=1227` | `(-1436.2,689.7,-42.3)` → oscila `180.0°` entre `X=-1429.6` e `X=-1438.0` (`spd=90.0..91.6`) → `tk=61997` `(-1436.5,689.7,-48.0)` `STUCK_INSIDE_NARROW_CHOKE_CANCEL_FAIL_CLOSED` | `M3` (overshoot *off-route* + `pull28` fixo + `inNarrowChoke` só por aresta) |
| **R15 s10** | `723->722` (`a=723`) | `tk=68534` entra `723`; `tk=68619` `TANGENTIAL_OBSTACLE_BYPASS:area_722`; `tk=68635..68643` `SAFE_CENTER_P1:area_723`; `tk=68651` `rec=NONE`; `tk=68683` `CANCEL_FAIL_CLOSED` | `(1190.3,120.0)` `spd=69.2` → `(1222.5,115.8)` `spd=140.0` → `dir=(-0.94,0.35)` `spd=176.8` → `(1190.9,119.9)` `ang=174.2°` | `M1` + `M2` (`68683-68619 = 64t`) |
| **R17 s10** | `723->722` (`a=723`) | `tk=75905` entra `723`; `tk=75990` `TANGENTIAL_OBSTACLE_BYPASS:area_722`; `tk=76006..76014` `SAFE_CENTER_P1:area_723`; `tk=76022` `rec=NONE`; `tk=76054` `CANCEL_FAIL_CLOSED` | `(1190.0,119.9)` `spd=72.5` → `(1222.3,115.8)` `spd=140.0` → `dir=(-0.94,0.35)` `spd=176.4` → `(1190.9,119.9)` `ang=174.2°` | `M1` + `M2` (`76054-75990 = 64t`) |

**Resumo das `13` tentativas em `723->722` na MR12 (`7/13` cruzaram, `6/13` não cruzaram):**
- **Cruzaram (`7/13`, `53.85%`):** `R01 s9` (via `CORRIDOR_ANGULAR_ESCAPE_P1:area_725` em `X=1162.4`), `R06 s2` (limpo, `X=1180.1`), `R06 s7` (`X=1232.1`, travando depois em `722->724`), `R12 s5` (limpo, `X=1193.2`), `R13 s1` (via `CORRIDOR_ANGULAR_ESCAPE_P2:area_723`, `X=1177.4`), `R13 s8` (limpo, `X=1232.1` — venceu `722->724` via `UNCROSSED_PORTAL_MIDPOINT:area_724`, `vz=215.0`), `R15 s8` (limpo, `X=1177.3`).
- **Não cruzaram (`6/13`, `46.15%`):** `5` esgotamentos idênticos (`R01 s2`, `R09 s2`, `R12 s9`, `R15 s10`, `R17 s10` — todos caíram em `CURRENT_CORRIDOR_SAFE_CENTER_P1:area_723` e voltaram ao mesmo ponto) + `1` interrompido pelo cancelamento do parceiro (`R09 s7`, `1` tick).

**Geometria NavMesh verificada (`de_mirage_nav_graph.json`):** `723->722` (`width=172.51u`, `dz=1.33u`), `722->724` (`width=82.65u`, `dz=1.33u`), `960->962` (`width=87.59u`, `dz=-1.17u`), `1139->1219` (`width=5.99u` erodida / `143.93u` wall-to-wall, `1219` `13.5x6.0u`, `dz=7.33u`).

### 4.2 Reconstrução Completa dos `17` Planos TR V4 (`R01..R17`)

| R | Intent / Plano | C4 (`in_v4`) | Duração (`ticks`) | Contato / Interrupção / Suspensão | Hold físico / Retomada / Replan | Handoff / Resumes | Fim V4 | Resultado Real (`[FIM_ROUND]`) |
|---|---|---|---|---|---|---|---|---|
| **R01** | `B_EXECUTE` `s2_9` | `s5` (`False`) | `7.95s` (`1706→2215`) | Sem contato; `s2` preso em `723->722` (`P0/P1`) | Sem hold; cancelamento coletivo `M1+M2` | `HO=0`, `RES=0` | `V4_RECOVERY_BUDGET_EXHAUSTED` | CT (`TargetSaved`) |
| **R02** | `A_EXECUTE` `s2_7` | `s7` (`True`) | `17.58s` (`9642→10767`) | `tk=10543`: `s2` `LOCAL_ENEMY_VISIBLE_TRADER` (re-emitido `10747`); `s7` `HOLD_FOR_PARTNER_COMBAT`→`HOLD_COVER_C4_NEAR_SITE` (`10571`) | `s7` parado em `HoldStop`/`Teleport` (`32.6u` só início/queda Z, `224t` até `10767`) → `ADAPT_OR_REPLAN` == aborto | `HO=0`, `RES=0` | `TEAM_HOLD_TIMEOUT` | TR (`TerroristsWin`) |
| **R03** | `A_EXECUTE` `s2_7` | `s5` (`False`) | `19.88s` (`12195→13467`) | `tk=13243`: `s2` (`STAGING_APPROACH`) `LOCAL_ENEMY_VISIBLE_TRADER`; `s7` (`STAGING_READY`) `HOLD_COVER_C4_NEAR_SITE` | `s7` congelado **`0.0u`** XY em `(672,-1423)` por `224t`; bloqueou `STAGING_READY` → `ADAPT_OR_REPLAN` == aborto | `HO=0`, `RES=0` | `TEAM_HOLD_TIMEOUT` | TR (`TerroristsWin`) |
| **R04** | `A_EXECUTE` `s5_9` | `s4` (`False`) | `20.06s` (`16643→17927`) | `tk=17703`: `s5` `LOCAL_ENEMY_VISIBLE_TRADER`; `s9` `HOLD_FOR_PARTNER_COMBAT` (`c4T=True, c4N=False`) | `s9` congelado (`18.5u` iniciais, `spd=0.0` depois, `224t`) → `ADAPT_OR_REPLAN` == aborto | `HO=0`, `RES=0` | `TEAM_HOLD_TIMEOUT` | TR (`TerroristsWin`) |
| **R05** | `A_EXECUTE` `s5_7` | `s2` (`False`) | `16.62s` (`19831→20895`) | `tk=20671`: `s5` `LOCAL_ENEMY_VISIBLE_TRADER` (re `20704`); `s7` `HOLD_COVER_C4_NEAR_SITE`→`HOLD_FOR_PARTNER_COMBAT` (`20829`) | `s7` congelado em `(961,-1702)` por `224t` (`tr=5→4` em `20895`) → `ADAPT_OR_REPLAN` == aborto | `HO=0`, `RES=0` | `TEAM_HOLD_TIMEOUT` | TR (`TerroristsWin`) |
| **R06** | `B_EXECUTE` `s2_7` | `s9` (`False`) | `6.48s` (`25553→25968`) | Sem contato; `s7` gastou budget em `723->722` e travou em `722->724` (`a=798`) | Sem hold; cancelamento coletivo `H-MOV-01` | `HO=0`, `RES=0` | `V4_RECOVERY_BUDGET_EXHAUSTED` | TR (`TerroristsWin`) |
| **R07** | `A_EXECUTE` `s7_9` | `s7` (`True`) | `14.52s` (`32563→33492`) | `tk=33491`: `s9` `LOCAL_ENEMY_VISIBLE_TRADER`; `s7` `HOLD_FOR_PARTNER_COMBAT` | **`1` tick depois (`tk=33492`)**: `MULTI_ENEMY_CONFIRMED_REPLAN` com `confEn=0` (`T4`) → aborto | `HO=0`, `RES=0` | `MULTI_ENEMY_CONFIRMED_REPLAN` | TR (`TerroristsWin`) |
| **R08** | `A_EXECUTE` `s2_9` | `s5` (`False`) | `20.67s` (`36717→38040`) | `s2` (`Kragor`): duelo #1 (`37641→37790`), duelo #2 (`37849→37950`), duelo #3 (`38039`); `s9` chegou em `STAGING_READY` | `2` retomadas reais (`a=1216`, `a=1133`); **`1` tick após #3 (`38040`)**, aborto coletivo `T5` (`rem=94.5s, tr=5`) | `HO=0`, `RES=2` | `PREEMPTION_OSCILLATION_LIMIT` | TR (`TerroristsWin`) |
| **R09** | `B_EXECUTE` `s2_7` | `s4` (`False`) | `3.94s` (`40849→41101`) | Sem contato; `s2` preso em `723->722` (`P0/P1`) | Sem hold; cancelamento coletivo `M1+M2` | `HO=0`, `RES=0` | `V4_RECOVERY_BUDGET_EXHAUSTED` | CT (`BombDefused`) |
| **R10** | `A_EXECUTE` `s5_9` | `s2` (`False`) | `20.58s` (`45400→46717`) | `tk=46493`: `s5` `LOCAL_ENEMY_VISIBLE_TRADER`; `s9` `HOLD_FOR_PARTNER_COMBAT` | Em **`tk=46717` (`+224t`)**, `partner_enemy_visible=False`, mas `IsLocallyPreempted` matou o plano (`T2`) | `HO=0`, `RES=0` | `TEAM_HOLD_TIMEOUT` | TR (`TerroristsWin`) |
| **R11** | `A_EXECUTE` `s2_7` | `s9` (`False`) | `17.56s` (`51811→52935`) | `tk=52691`: `s2` duelo #1 → retomou `tk=52805` (`a=1112`); `tk=52853`: duelo #2; `s2` (`Kragor`) morto por `Braum` | Suspensão individual legítima + `1` retomada real → morte de `s2` encerra (`L-TR-02`) | `HO=0`, `RES=1` | `BOT_DEATH_OR_INVALID` | TR (`TerroristsWin`) |
| **R12** | `B_EXECUTE` `s5_9` | `s7` (`False`) | `5.62s` (`55289→55649`) | Sem contato; `s9` preso em `723->722` (`P0/P1`) | Sem hold; cancelamento coletivo `M1+M2` | `HO=0`, `RES=0` | `V4_RECOVERY_BUDGET_EXHAUSTED` | CT (`CTsWin`) |
| **R13** | `B_EXECUTE` `s1_8` | `s6` (`False`) | `27.97s` (`60207→61997`) | Sem contato; handoff `tk=61756`; `s1` saltou em `1138->1139` e caiu *off-route* em `a=1227` | Oscilação `180.0°` em `a=1227` até `STUCK_INSIDE_NARROW_CHOKE_CANCEL_FAIL_CLOSED` (`M3`) | `HO=1`, `RES=0` | `STUCK_INSIDE_NARROW_CHOKE_CANCEL_FAIL_CLOSED` | CT (`CTsWin`) |
| **R14** | `A_EXECUTE` `s1_8` | `s10` (`False`) | `16.06s` (`64855→65883`) | `tk=65817`: `s1` `LOCAL_DAMAGE_NO_VISION` → `tk=65825` `LOCAL_ENEMY_VISIBLE_TRADER`; `s8` `HOLD_FOR_PARTNER_COMBAT` | `tk=65883`: `MULTI_ENEMY_CONFIRMED_REPLAN` com `confEn=0` (`T4`) → aborto | `HO=0`, `RES=0` | `MULTI_ENEMY_CONFIRMED_REPLAN` | CT (`CTsWin`) |
| **R15** | `B_EXECUTE` `s8_10` | `s3` (`False`) | `6.03s` (`68297→68683`) | Sem contato; `s10` preso em `723->722` (`P0/P1`) | Sem hold; cancelamento coletivo `M1+M2` | `HO=0`, `RES=0` | `V4_RECOVERY_BUDGET_EXHAUSTED` | CT (`BombDefused`) |
| **R16** | `A_EXECUTE` `s6_10` | `s1` (`False`) | `25.72s` (`73399→75045`) | Handoff `tk=74552`; `tk=74821` (`FINAL_APPROACH_V3`): `s6` `LOCAL_CRITICAL_SOUND_PREEMPT` (`sV=False, pV=False, dmg=False`); `s10` hold; `tk=74985` `s6` `sV=True` | `s10` congelado em `(61,-2265,-40)` por `224t` sem concluir `ReadyDwellMs=2500ms` (`T1+T2+H-TR-01`) | `HO=1`, `RES=0` | `TEAM_HOLD_TIMEOUT` | TR (`TerroristsWin`) |
| **R17** | `B_EXECUTE` `s8_10` | `s8` (`True`) | `4.52s` (`75765→76054`) | Sem contato; `s10` preso em `723->722` (`P0/P1`) | Sem hold; cancelamento coletivo `M1+M2` | `HO=0`, `RES=0` | `V4_RECOVERY_BUDGET_EXHAUSTED` | CT (`BombDefused`) |

*Nota de transparência documental: `debug_match_20261227_233749.md` registra `CT 3 x 9 TR` ao fim de `R12` e `CT 9 x 3 TR` no início de `R13` (inversão de lados no intervalo); o placar final consolidado do servidor é `CT 13 x 4 TR`.*

---

## 5. Causas Confirmadas e Hipóteses

| ID | Domínio | Classificação | Síntese |
|---|---|---|---|
| **`M1`** | `NAVIGATION` | **`CONFIRMED_ROOT_CAUSE`** | `ClearActiveRecovery` apaga tudo; steering é *stateless* e realinha para o mesmo `pull28`; `P0` não recebe direção falhada (`5/5` em `723->722`). |
| **`M2`** | `NAVIGATION` | **`CONFIRMED_ROOT_CAUSE`** | `StuckController.Evaluate` roda durante `inActiveRecovery` e pré-queima `_noProgressTicks` (`t_exh - t_rec == 64` em `5/5` casos). |
| **`M3`** | `NAVIGATION` | **`CONFIRMED_ROOT_CAUSE`** | Overshoot *off-route* em fatia minúscula (`1139->1219 → 1227`) + `pull28` fixo atrás + `inNarrowChoke` sem checar área física geram oscilação `180.0°` (`R13 s1`). |
| **`M4`** | `NAVIGATION` | **`CONFIRMED_ROOT_CAUSE`** | `TraceEndShape` fino em `z+24.0f` ignora obstáculos `<=24u` (`wall=0, hull=0` em `21/21` chaves). |
| **`M5`** | `NAVIGATION` | **`CONFIRMED_ROOT_CAUSE`** *(latente)* | `DisableInternalNavSteerFallback=false` em `OPENING_TRANSIT`/recovery permite A\* não filtrado se `rawDist2D > 120u` (não disparou nos `7` casos atuais). |
| **`T1`** | `TACTICS` | **`CONFIRMED_ROOT_CAUSE`** | `TEMPORARY_TEAM_HOLD` incondicional em `>= STAGING_APPROACH`, `HoldStop` + `Teleport(0,0,vz)` `64 Hz`, `HoldPartnerInCover` morto e bloqueio de transições de fase (`R03`, `R16`). |
| **`T2`** | `TACTICS` | **`CONFIRMED_ROOT_CAUSE`** | `PartnerInActiveCombat` forçado por `|| IsLocallyPreempted` + `MaxTeamHoldTicks (224) < MaxLocalPreemptionTicks (256)` (`224 - 48 = 176t`; `R10 tk=46717` com `pV=False`). |
| **`T3`** | `TACTICS` | **`CONFIRMED_ROOT_CAUSE`** | `ADAPT_OR_REPLAN` chama `AbortAndReturn` (`TriggerMacroReplan` morto) e `RestoreSingleV4BotToUtilityAi` manda bot em duelo para `StagingSpotId`. |
| **`T4`** | `COMBAT` / `TACTICS` | **`CONFIRMED_ROOT_CAUSE`** | `threatDist=300f` hardcoded + `_v4SeenEnemySlotsBuffer` mapa-inteiro disparam `MULTI_ENEMY_CONFIRMED_REPLAN` com `confirmed_sector_enemies=0` (`R07`, `R14`). |
| **`T5`** | `TACTICS` | **`CONFIRMED_ROOT_CAUSE`** | `PREEMPTION_OSCILLATION_LIMIT` checa `currentPreemptCount >= 3` sem `!IsLocallyPreempted` nem janela temporal (`R08 tk=38039->38040`). |
| **`T6`** | `TACTICS` | **`CONFIRMED_ROOT_CAUSE`** | `HOLD_COVER_C4_NEAR_SITE` só altera o texto do motivo, mantendo o mesmo congelamento `HoldStop` (`R02`, `R03`, `R05`). |
| **`H-MOV-01`** | `NAVIGATION` | **`SUPPORTED_HYPOTHESIS`** | Em `R06 s7` (`722->724`), budget `1/phase` já gasto em `723->722` + `permissibleStep=false` impediram superar desnível em `X=1232.1` (contrastado com `R13 s8`). |
| **`H-TR-01`** | `COMBAT` | **`SUPPORTED_HYPOTHESIS`** | `WeaponFire` com `ttlSeconds=3.5f` (`224t`) sem oclusão de parede mantém `critSound=true` até estourar `224`/`256t` (fortemente apoiado por `R16 tk=74821`). |
| **`H-TR-02`** | `UTILITIES` / `TACTICS` | **`SUPPORTED_HYPOTHESIS`** | Remoção de `_leasedSlots` durante preempção permite `UtilityTaskCoordinator` capturar o slot e deixar `IsLocallyPreempted=true` até timeout. |
| **`H-TR-03`** | `TACTICS` | **`SUPPORTED_HYPOTHESIS`** | Deadlines de `PositioningV4LifecycleContracts` não pausam durante hold/preempção (latente após corrigir `T1/T2`). |
| **`I-MOV-01`** | `NAVIGATION` | **`INSUFFICIENT_EVIDENCE`** | Identidade geométrica exata do prop/borda física em `Y=120.0` (`723->722`, requer trace vertical baixo `z<24u` em cenário CS2). |
| **`I-TR-01`** | `TACTICS` / `COMBAT` | **`INSUFFICIENT_EVIDENCE`** | Impacto direcional exato do `StagingSpotId` sobre o recuo de `s2` em `R08` (`1216->1133`) e causa granular do duelo fatal de `s2` em `R11`. |
| **`L-MOV-01`** | `NAVIGATION` | **`LEGITIMATE_BEHAVIOR`** | `MLMOVE` está suprimido em slots TR V4 (`0/4294` linhas com combate no trace V4; `20411/20411` válidas fora de V4). |
| **`L-MOV-02`** | `NAVIGATION` | **`LEGITIMATE_BEHAVIOR`** | Guard `MOV-RC1` em `CertifiedPortalTraversalController` evita avanço virtual falso atrás do plano (apenas expôs `M1..M4`). |
| **`L-TR-01`** | `TACTICS` / `COMBAT` | **`LEGITIMATE_BEHAVIOR`** | Preempção imediata (`LOCAL_COMBAT_PREEMPTION` + `JustSuspendedThisTick` + suspensão de leases) preservou `0` facas em risco e `0` dual-owner. |
| **`L-TR-02`** | `TACTICS` | **`LEGITIMATE_BEHAVIOR`** | Cancelamento de `R11` por morte real de `s2` (`Kragor`) em combate (`BOT_DEATH_OR_INVALID`). |

---

## 6. Dependências entre Navegação e Tática (Consolidação do Integrador Central)

| Questão Integrada | Resposta Fundamentada |
|---|---|
| **1. Problemas independentes** | `7/7` falhas `B_EXECUTE` (`R01`, `R06`, `R09`, `R12`, `R13`, `R15`, `R17`) nasceram exclusivamente em **`MOV-01`**. `9/10` falhas anômalas `A_EXECUTE` nasceram exclusivamente em **`TR-02`** (zero `V4_RECOVERY_BUDGET_EXHAUSTED` em `A_EXECUTE`). |
| **2. Causas compartilhadas / fronteiras** | Ambos alteram `PositioningV4TeamPlannerAndCoordinator.cs` e `CsBotManagerPlugin.PositioningV4.cs`, e ambos convergem no funil **`STAGING_READY -> FINAL_APPROACH_V3 -> PLAN_COMPLETED`** (visto em `R13` por `MOV-01` e em `R16` por `TR-02`). |
| **3. Falhas de navegação que bloqueiam conclusão tática** | **`7/17` (`41.18%`)** planos — **`100.00%` dos `B_EXECUTE`** — morrem por `MOV-01` (`6` ainda em `T-Spawn` em `3.94s–7.95s` antes de qualquer contato, `1` em `R13` pós-handoff), coincidindo com **`6/7` (`85.71%`)** derrotas TR em B. |
| **4. Problemas de continuidade que persistiriam mesmo com navegação perfeita** | **`9/10` (`90.00%`)** cancelamentos anômalos de `A_EXECUTE` (`6` `TEAM_HOLD_TIMEOUT`, `2` `MULTI_ENEMY_CONFIRMED_REPLAN`, `1` `PREEMPTION_OSCILLATION_LIMIT`). Mesmo com navegação impecável, `PLAN_COMPLETED` em A permaneceria próximo de `0`. |
| **5. Contratos a preservar (`docs/architecture/CONTRACTS.md`)** | Contratos `1` (`PositioningV4`), `2` (`MLMOVE 16 Hz`), `3` (`MovementArbitrator 1..9`), `4` (`UnsafeCcsBotMemoryBridge`), `5` (`BotWeaponAuthorityGate`), `6` (`SlotOwnershipLeaseView`), `7` (`IGL` / `TAC-05`), `8` (`FlashSafetyPolicy`), `9` (`PerceptionAndIntelService` zero wallhack), `10` (`C4 InBombZone` + `IN_USE`) e `11` (budgets `1/2/38/64`). |
| **6. Ordem mais segura** | **1º `MOV-01`** (`M1+M2+M3+M5` + `QA-02`) → gate MR12 intermediário → **2º `TR-02`** (`T1..T6` + `H-TR-01..03`). Detalhes na Seção 10. |

---

## 7. Propostas Cirúrgicas *(Plano Proposto — NÃO Implementado)*

### 7.1 Bloco A — `MOV-01` (`NAVIGATION`)

| Campo | `M1` — Memória pós-recovery + `failedDir` em `P0` | `M2` — Janela `_noProgressTicks` durante recovery | `M3` — Overshoot *off-route* em choke | `M5` / `H-MOV-01` — Fallback interno & degrau |
|---|---|---|---|---|
| **ID** | `MOV-01 / M1` | `MOV-01 / M2` | `MOV-01 / M3` | `MOV-01 / M5 + H-MOV-01` |
| **Arquivos e métodos** | `PositioningV4TeamPlannerAndCoordinator.cs` (`PositioningV4BotRuntimeState`, `EvaluateBotTick:L978,L1311-1313,L1498-1508`); `PositioningV4CorridorSteeringController.cs` (`EvaluateStep:L70-182`, `SelectTopologicalRecoveryNode:L190-653`); `PositioningV4CertifiedPortalTraversalController.cs` (`EvaluateTraversal:L59-344`) | `PositioningV4TeamPlannerAndCoordinator.cs` (`EvaluateBotTick:L1269,L1423`); `PositioningV4StuckAndRecoveryController.cs` (`Evaluate:L328-400`) | `PositioningV4CertifiedPortalTraversalController.cs` (`EvaluateTraversal:L211-215,L267,L322-335`); `PositioningV4TeamPlannerAndCoordinator.cs` (`inNarrowChoke:L1010`) | `PositioningV4TeamPlannerAndCoordinator.cs` (`L1460-1461`); `BotLocomotionDriver.cs` (`L258`); `PositioningV4CertifiedPortalTraversalController.cs` (`L204-209`) |
| **Evidência original** | `5/5` `723->722` (`R01/R09/R12/R15/R17`) voltam a `(1190.9,119.9)` 8t pós-`P1` | `5/5` `723->722` com `t_exh - t_rec == 64` ticks exatos | `R13 s1`: oscilação `180.0°` em `a=1227` (`-1429.6 <-> -1438.0`) | `R06 s7` (`722->724` `a=798`) vs `R13 s8`; `DisableInternalNavSteerFallback=false` em recovery |
| **Classificação** | `CONFIRMED_ROOT_CAUSE` | `CONFIRMED_ROOT_CAUSE` | `CONFIRMED_ROOT_CAUSE` | `CONFIRMED_ROOT_CAUSE` (latente) / `SUPPORTED_HYPOTHESIS` (`R06 s7`) |
| **Correção mínima** | Guardar âncora/direção falhada por `portalDigest` ao sair sem `topoProgressed` (expira em `topoProgressed`/troca de fase/portal) e deslocar alvo lateralmente **dentro** de `[p0+14u, p1-14u]` quando `portalWidth > 28u`; passar `failedDir` pré-recovery já em `P0` | Não acumular `_noProgressTicks` enquanto `inActiveRecovery==true` (governado pelo teto congelado `40/48t`); manter reset único na saída e budgets `1/2/38/64` intactos | Se `currentNavAreaId>0`, `!onRoute`, `signedDist>=minU` e houver aresta caminhável sem `ExplicitSpecialTransition` para `areas[idx+2..idx+3]`, reancorar; senão cancelar como `OFF_ROUTE_OVERSHOOT` (e `inNarrowChoke` checar área física) | Definir `DisableInternalNavSteerFallback=true` também durante `inActiveRecovery`; explicitar `IsV4ControlledSlot` em `BotLocomotionDriver.cs:L258`; investigar `M4` (probe baixo `<24u`) apenas se restar resíduo após `M1..M3` |
| **Contratos afetados** | Contratos `1` e `11` | Contrato `11` (sem relaxar `1/2/38/64`) | Contratos `1` e `11` | Contratos `2`, `4` e `11` |
| **Risco de regressão** | Re-mira lateral errar quina estreita (mitigar com `portalWidth > 28u` + `ProjectPoint`) | Atraso de cancelamento em recovery travado (mitigado por teto `40/48t`) | Pular choke real não cruzado (mitigar exigindo `signedDist` e conectividade real) | Baixo; validar `MLMOVE` e `OnTick P99` |
| **Testes unitários** | Classe `C1`: aresta larga com obstáculo baixo + `failedDir` em `P0` | Classe `C1`: recuo de `30t` não reduz janela pós-recovery de `64t` | Classe `C1`: overshoot em fatia minúscula sem oscilação `180°` | `Wave3PerformanceAndAuthorityTests` + invariantes `1/2/38/64` |
| **Cenários físicos** | `WAVE4_3 (6/6)`, `WAVE4_4 (3/3)`, `PW5_NAV_960_962_SANDWICH` (`>=36u`, `QA-02`) | `WAVE4_3/4_4` + novo cenário classe `C1` obstáculo baixo | `PW5_NAV_1468_1496_NO_STEPUP` + overshoot choke | `FUNCTIONAL_GAPS (24/24)` + cenário `R06 s7`/`R13 s8` |
| **Métricas antes → depois** | `723->722` falhas: `5/12 -> 0` (sem migrar a novos portais) | `t_exh - t_rec == 64t`: `5/5 -> 0` | `180°` off-route choke: `1 -> 0` | `B_EXECUTE` `MOV-01`: `7/7 -> <= 1` (alvo `0`) |
| **Critério de aprovação** | Queda **global** de `V4_RECOVERY_BUDGET_EXHAUSTED` em MR12 sem migração a outros portais, `MLMOVE 100%`, `OnTick P99 <= +5%`, `dual_owner=0` | Idem, preservando `1/2/38/64/48` | Idem + `0` falsos positivos em portais saudáveis | Idem + `GATE A..G` |

### 7.2 Bloco B — `TR-02` (`TACTICS` + `COMBAT`)

| Campo | `T1 + T2 + T6` — `TEMPORARY_TEAM_HOLD` resolutivo | `T3` — Handoff real de `ADAPT_OR_REPLAN` | `T4 + H-TR-01` — Integridade de percepção | `T5 + H-TR-02` — Oscilação & lock de utilitária |
|---|---|---|---|---|
| **ID** | `TR-02 / T1, T2, T6 (+ H-TR-03)` | `TR-02 / T3` | `TR-02 / T4 (+ H-TR-01)` | `TR-02 / T5 (+ H-TR-02)` |
| **Arquivos e métodos** | `PositioningV4TacticalContinuity.cs` (`Evaluate:L191-218`); `PositioningV4TeamPlannerAndCoordinator.cs` (`L745,L918-947,L1143-1245`); `CsBotManagerPlugin.PositioningV4.cs` (`L615-624`); `PositioningV4LifecycleContracts.cs` (`L77-83,L119-120`) | `PositioningV4TeamPlannerAndCoordinator.cs` (`L799-804`); `CsBotManagerPlugin.PositioningV4.cs` (`L578,L582,L659-684`); `CsBotManagerPlugin.cs` (`L9005-9040`) | `CsBotManagerPlugin.PositioningV4.cs` (`L354-358,L464-474`); `TacticalCalloutSystem.cs` (`L536`) | `PositioningV4TacticalContinuity.cs` (`L142-143`); `UtilityLineupTaskCoordinator.cs` (`L119`); `CsBotManagerPlugin.PositioningV4.cs` (`L440-441`) |
| **Evidência original** | `6/17` `TEAM_HOLD_TIMEOUT` (todos `224t`, `0.0u` XY em R03/R04/R05/R16; R10 com `pV=False`) | `8/17` `ADAPT_OR_REPLAN` == aborto; `0` chamadas a `TrMacroPivotController` | `R07` (`1t`) e `R14` com `confEn=0`; `R16` `LOCAL_CRITICAL_SOUND_PREEMPT` (`sV=pV=dmg=False`) | `R08 tk=38039->38040` (`1t` após #3); `_leasedSlots.Remove` libera slot p/ utilitária |
| **Classificação** | `CONFIRMED_ROOT_CAUSE` (`H-TR-03` latente) | `CONFIRMED_ROOT_CAUSE` | `CONFIRMED_ROOT_CAUSE` / `SUPPORTED_HYPOTHESIS` | `CONFIRMED_ROOT_CAUSE` / `SUPPORTED_HYPOTHESIS` |
| **Correção mínima** | Separar combate ativo do parceiro da cauda de histerese em `L745`; eliminar `Teleport(0,0,vz)` `64 Hz` em aberto (usar `IsStopping`/cobertura); `PartnerCanTrade` real (Nav/ΔZ/arma/flash); permitir progressão/dwell/handoff de cobertura em `STAGING_READY`/`FINAL_APPROACH_V3`/`HOLD_COVER_C4_NEAR_SITE` quando `PartnerCanTrade=false`; contabilizar `pausedHoldTicks` com teto rígido (**sem** aumentar `3.5s` cegamente) | Na borda `JustSuspendedThisTick`, liberar rota V4 **sem** forçar `NavigateToSpot(StagingSpotId)` sobre o bot em duelo; quando `TriggerMacroReplan==true`, despachar para `TrMacroPivotController`/`PacingAndFallbackController` preservando site/C4/aliados; alimentar `SelfRecentDamageHp`, `HasPrimaryFirearm` e `RemainingRouteEtaSeconds` | Substituir `threatDist=300f` pela distância real do contato visual legítimo (`PerceptionService`) ou cue mais próximo; filtrar `TotalRecentlyConfirmedEnemies` por proximidade/setor relevante (via `SectorClassifierRegistry`, multi-mapa); para `critSound`, exigir idade curta (`<=0.75s`) e checar oclusão acústica (`IsThickWallAcousticOcclusion`) | Avaliar `PREEMPTION_OSCILLATION_LIMIT` apenas em **nova** transição (`!isLocallyPreempted`) com janela deslizante de re-engajamento rápido; estender `IsSlotObjectiveOrLeaseLocked` com `IsSlotInActiveV4Plan` (impedindo captura por utilitária durante preempção) |
| **Contratos afetados** | Contratos `1` e `10` | Contratos `1`, `5`, `6` e `7` | Contratos `7` e `9` (zero wallhack) | Contratos `1`, `6` e `8` |
| **Risco de regressão** | Avançar parceiro sob ameaça frontal (mitigar com `SelfEnemyVisible`/áudio fresco); hold infinito (mitigar com teto rígido em `pausedHoldTicks`) | Loop de re-entrada V4 (mitigar com one-shot no round); interferência em `TAC-05` | Atrasar reação a som real próximo (mitigar mantendo `0.75s` aberto sem parede) | Bloquear utilitária legítima pós-cancelamento (garantir liberação em aborto) |
| **Testes unitários** | Classe `C2`: duelo `190t + 48t` retoma e completa; `PartnerCanTrade=false` em `STAGING_READY`/`FINAL_APPROACH_V3` progride | Classe `C2`: `ADAPT_OR_REPLAN` aciona pivô/pacing sem `StagingSpotId` e preserva `TAC-05` | Classe `C2`: `WeaponFire` antigo/ocluído não preempta; `2` inimigos longe/`>900u` não abortam | Classe `C2`: 3 duelos espaçados vs flapping rápido; utilitária não captura slot preemptado |
| **Cenários físicos** | `PW5_TR_LOCAL_PREEMPT_AND_RESUME` (até `PLAN_COMPLETED`) + hold com C4 próxima | `PW5_TR_MULTI_ENEMY_ADAPT_OR_ABORT` (comprovar pivô/handoff real) | Cenário de som através de parede + inimigos em outro setor | Cenário de múltiplos re-engajamentos legítimos |
| **Métricas antes → depois** | `TEAM_HOLD_TIMEOUT`: `6/17 -> <= 1`; `PLAN_COMPLETED`: `0/17 -> > 0` | `ADAPT_OR_REPLAN` efetivos: `0/8 -> 100%` dos disparados | Falsos `MULTI_ENEMY` (`confEn=0`): `2/2 -> 0` | Falsos `OSCILLATION` em duelos espaçados: `1 -> 0` |
| **Critério de aprovação** | **Simultâneo (`GATE E`):** interrupções legítimas preservadas + retomadas produtivas + `PLAN_COMPLETED > 0` + handoffs/objetivos preservados + `dual_owner=0` + `hidden_enemy_coords_exposed=false` | Idem | Idem | Idem |

---

## 8. Testes por Classe de Comportamento (`GATE D` e `GATE E`)

| Classe | Casos Obrigatórios (Parametrizados — Sem Hardcodes de Mirage) | Evidência Requerida |
|---|---|---|
| **`C1` — Geometria, Recovery e Steering (`MOV-01`)** | (1) Aresta larga (`>100u`) com obstáculo baixo (`<24u`): `P0` recebe `failedDir`, pós-recovery desloca alvo lateralmente dentro de `[p0+hull, p1-hull]` e `_noProgressTicks` não é pré-queimado; (2) Quina + aliado atrás (*sandwich* com distância inicial **`>= 36u`**, corrigindo `QA-02`); (3) Degrau/ΔZ com e sem `navEdgeDeltaZ >= 1.5u` (`R06 s7` vs `R13 s8`, sem pulo em piso plano); (4) Overshoot *off-route* sobre fatia minúscula de choke (`signedDist >= 28u`) sem oscilação `180°`; (5) Portal saudável sem falso positivo nem mudança de trajetória. | xUnit `C1` + `WAVE4_3 (6/6)` + `WAVE4_4 (3/3)` + `PW5_NAV_960_962_SANDWICH` + MR12 com queda **global** de `V4_RECOVERY_BUDGET_EXHAUSTED`. |
| **`C2` — Continuidade Tática TR (`TR-02`)** | (1) Duelo de `190t` + `48t` histerese → retomada limpa até `PLAN_COMPLETED`; (2) `PartnerCanTrade=false` em `STAGING_APPROACH`/`STAGING_READY`/`FINAL_APPROACH_V3` progride/conclui sem `Teleport(0,0,vz)` `64 Hz`; (3) `WeaponFire` antigo (`>0.75s`) ou ocluído atrás de parede não dispara/mantém `LOCAL_CRITICAL_SOUND_PREEMPT`; (4) `2` inimigos fora do setor ou `>900u` real não disparam `MULTI_ENEMY_CONFIRMED_REPLAN`; (5) `3` duelos espaçados não acionam `PREEMPTION_OSCILLATION_LIMIT`, flapping rápido aciona; (6) `ADAPT_OR_REPLAN` invoca `TrMacroPivotController`/`Pacing` mantendo `TAC-05`; (7) `UtilityTaskCoordinator` não rouba slot em `LOCAL_COMBAT_PREEMPTION`. | xUnit `C2` + `PW5_TR_*` (ampliados até conclusão/handoff) + MR12 real. |
| **`C5` — Integração, Autoridade e Anti-Ilusão** | Validação cruzada em MR12 real exigindo **simultaneamente**: (a) interrupções legítimas de combate preservadas (`0` atraso/faca em risco); (b) retomadas produtivas; (c) **`PLAN_COMPLETED > 0`** (em A e B); (d) handoffs V4→V3 limpos; (e) plants/objetivos preservados ou melhores; (f) `dual_owner=0`, `weap_sup=0`, `active_leases=0`, `MLMOVE 100%` (`0` NaN/Inf, `16 Hz`), `OnTick P99` sem regressão, `hidden_enemy_coords_exposed=false`. | `FUNCTIONAL_GAPS (24/24)` + auditoria completa da MR12 (`GATE E/F/G`). |

---

## 9. Riscos e Invariantes

### Invariantes Invioláveis (Regra `00` e `CONTRACTS.md`)
- **Budgets congelados:** `MaxRecoveriesPerPhase = 1`, `MaxRecoveriesGlobal = 2`, `MaxBodyBlockYieldTicks = 38`, `StuckContinuousTicksThreshold = 64` (tetos de recovery `48`/`40` ticks) — proibida qualquer elevação.
- **Núcleo preservado:** `BotController v0.7.1`, `MLMOVE` (`16 Hz`, `mlmove_de_mirage.onnx`), `PositioningV4` CT/TR, `MovementArbitrator` (`1..9`), `FlashSafetyPolicy` (`0.75s`) e `20/20` artefatos protegidos (Regra `06`).
- **Autoridade e segurança:** `MovementArbitrator` (`AUTH-02`), `BotWeaponAuthorityGate` (`AUTH-03`), `UnsafeCcsBotMemoryBridge` (`AUTH-04`), `SlotOwnershipLeaseView` (`AUTH-05`), zero conhecimento privilegiado (`PerceptionAndIntelService` / overload 8 args), zero teleporte em gameplay e zero hardcodes de `de_mirage` em regras globais.
- **Sem FSM paralela:** evoluir apenas `PositioningV4TacticalContinuity`, `PositioningV4TeamPlannerAndCoordinator`, `CorridorSteering`/`CertifiedPortalTraversal` e coordenadores existentes.
- **Não remover preempção de combate:** `JustSuspendedThisTick` + `isCombatEmergency` permanecem prioritários.

### Principais Riscos de Regressão e Mitigações
1. **Atraso em `STUCK` / loop de recovery:** mitigado mantendo teto rígido `40/48t` e reset único de `_noProgressTicks` na saída do recovery.
2. **Desvio lateral para fora da geometria do portal:** mitigado exigindo `portalWidth > 2 * 14u`, margem `>= 14u` nas pontas e `ProjectPoint`.
3. **Hold infinito via `pausedHoldTicks`:** mitigado com teto explícito por fase e por round.
4. **Custo de CPU a `64 Hz` (`OnTick P99` baseline `8.9723 ms`):** evitar novos raytraces globais no tick normal (`M4` fica condicional ao resultado de `M1..M3`).
5. **Conflito de edição / atribuição causal turva:** ambos os blocos tocam `PositioningV4TeamPlannerAndCoordinator.cs` e `CsBotManagerPlugin.PositioningV4.cs` — vedada mistura no mesmo PR/deploy sem gate intermediário.

---

## 10. Ordem Recomendada de Implementação

1. **Bloco 1 — `MOV-01` (`M1` + `M2` + `M3` + `M5` + `QA-02`):**
   - *Por quê primeiro:* menor acoplamento com IGL/percepção/pivô; ataca diretamente **`7/7` planos `B_EXECUTE` (`41.18%` da amostra e `6/7` derrotas TR em B)**; cria piso limpo de navegação para medir a conversão real de `TR-02`.
   - *Observação:* `M4` (probe baixo `<24u`) entra **somente** se restar resíduo comprovado após `M1..M3` em MR12 real, evitando custo extra de trace a `64 Hz`.
   - *Gate de saída:* `GATE A..G` completo (xUnit Classe `C1` + suítes controladas + MR12 real antes de iniciar o Bloco 2).
2. **Bloco 2 — `TR-02` (`T1` + `T2` + `T3` + `T4` + `T5` + `T6` + `H-TR-01/02/03`):**
   - *Por quê segundo:* sobre navegação validada, corrige percepção (`T4`, `H-TR-01`), transição de oscilação e lock de utilitária (`T5`, `H-TR-02`), hold resolutivo (`T1`, `T2`, `T6`, `H-TR-03`) e handoff real de `ADAPT_OR_REPLAN` (`T3`), permitindo atribuição causal limpa de ganhos em `PLAN_COMPLETED`, `plants`, `TargetSaved` e `OnTick P99`.
   - *Gate de saída:* `GATE A..G` com critério simultâneo anti-ilusão (Seção 8, Classe `C5`).

---

## 11. Pendências Preservadas

Nenhum item foi encerrado ou removido nesta missão *read-only*. Permanecem integralmente preservados em `CsBot_Master_Issues_Tracker.md`:
- **19 requisitos originais** e todo o histórico das Ondas 1–5 e Fechamento Funcional Pós-Onda 5.
- **Todos os `13` resíduos ativos:**
  - `MOV-01` *(diagnosticado — Bloco 1 proposto)*
  - `TR-02` *(diagnosticado — Bloco 2 proposto)*
  - `TR-01` *(continuidade/adaptação macro pós-interrupção — vinculado ao Bloco 2)*
  - `TR-03` *(conversão em objetivo/plant pós-handoff — acompanhar após Blocos 1 e 2)*
  - `QA-02` *(espaçamento `>=36u` em `PW5_NAV_960_962_SANDWICH` — incluído no Bloco 1)*
  - `QA-03` *(matriz de testes por classe `C1..C5` — aplicada nos Blocos 1 e 2)*
  - `OBS-01` *(defasagem `graphify-out/` em `b629cdc5` + telemetria pós-recovery/hold)*
  - `QA-01` *(harness `W4F4` selecionando portador da C4)*
  - `CT-01` *(posicionamento, permanência e disciplina de rotação CT)*
  - `UTL-01`, `UTL-02`, `UTL-03` *(flashes coordenadas TR, utilitárias defensivas CT e segurança de `StandSpot`)*
  - `ARC-01` *(modularização parcial remanescente da Onda 5 / `ARQ-02`)*

---

## 12. Veredito

- **Veredito canônico:** **`DIAGNOSIS_READY_FOR_IMPLEMENTATION`**
- **Justificativa:** As causas-raiz estruturais tanto de `MOV-01` (`M1..M5`) quanto de `TR-02` (`T1..T6`) foram integralmente comprovadas em código-fonte e em telemetria bruta `REAL` tick a tick, separadas rigorosamente de hipóteses (`H-MOV-01`, `H-TR-01..03`), lacunas de evidência (`I-MOV-01`, `I-TR-01`) e comportamentos legítimos (`L-MOV-01..02`, `L-TR-01..02`), com plano cirúrgico em 2 blocos isolados e matriz de validação por classe (`C1`, `C2`, `C5`).
- **Revisão:** `AGENT_REVIEWED` | **`APPROVED_BY_USER = FALSE`** | **`HUMAN_HOMOLOGATED = NENHUM`**
- **Parada obrigatória (`08-no-automatic-phase-advance`):** Nenhuma alteração de código foi realizada. Aguardando revisão humana e autorização explícita para iniciar o **Bloco 1 (`MOV-01`)**.
