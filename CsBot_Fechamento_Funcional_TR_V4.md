# CsBot — Fechamento Funcional Pós-Onda 5 (Continuidade Tática TR + Navegação PositioningV4)

**Selo de Revisão:** `AGENT_REVIEWED`  
**`APPROVED_BY_USER`:** `FALSE`  
**`HUMAN_HOMOLOGATED`:** `NENHUM`  
**Veredito Canônico:** **`FUNCTIONAL_TR_V4_PARTIAL`**  
**Data da Sessão (UTC):** `2026-12-28`  
**Natureza dos Dados:** `REAL` (partida MR12 `match_20261228_023743`), `CONTROLLED_SERVER_SCENARIO` (suítes físicas no servidor CS2) e `UNIT_DETERMINISTIC` (xUnit).

---

## 1. Baseline e Hashes (Regra 01 e Regra 06)

- **DLL baseline (Onda 5, preservada em backup reversível):**
  - Caminho backup: `reports/melhorias_pro/melhoria_pro_v3/post_wave5_tr_v4_closure/backup_rule06/CsBotManager.dll.wave5.bak`
  - Tamanho: `5480960` bytes
  - SHA-256: `1dac4814493ff85ea20f582d43f72ac5a73915bfe6d22eaa9c3cc0ee1571e2d9`
- **DLL Release final compilada e implantada:**
  - Caminho local: `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll`
  - Tamanho: `5541888` bytes
  - SHA-256: `6185197512eb117b802300e12c8342edd5f4a64a4e7dc4be056d4f2ff1472c36`
  - Paridade local/servidor: `DEPLOY_PARITY = True`
- **Artefatos protegidos e relatórios anteriores:** `20/20` (`100.00%`) intactos (`reports/melhorias_pro/melhoria_pro_v3/post_wave5_tr_v4_closure/baseline_manifest.json`, `6292` bytes, SHA-256 `e2f00da3f55100886b7fb1ab8289d7ac29987506a316cfbb4656304aeb6afda4`).
- **Orçamentos de recuperação congelados (preservados literalmente):** `MaxRecoveriesPerPhase = 1`, `MaxRecoveriesGlobal = 2`, `MaxBodyBlockYieldTicks = 38`, `StuckContinuousTicksThreshold = 64`.
- **Artefatos gerados e verificados nesta missão:**

| Artefato (relativo ao repositório) | Bytes | SHA-256 completo |
|---|---:|---|
| `reports/melhorias_pro/melhoria_pro_v3/post_wave5_tr_v4_closure/baseline_manifest.json` | `6292` | `e2f00da3f55100886b7fb1ab8289d7ac29987506a316cfbb4656304aeb6afda4` |
| `reports/melhorias_pro/melhoria_pro_v3/post_wave5_tr_v4_closure/backup_rule06/CsBotManager.dll.wave5.bak` | `5480960` | `1dac4814493ff85ea20f582d43f72ac5a73915bfe6d22eaa9c3cc0ee1571e2d9` |
| `reports/melhorias_pro/melhoria_pro_v3/post_wave5_tr_v4_closure/post_wave5_tr_v4_suite_report.json` | `12328` | `4d4f1de2fb9179d1de27c50ac4760c9d5b087ba8f9ba5e9ac90ebdca2433bf7f` |
| `reports/melhorias_pro/melhoria_pro_v3/post_wave5_tr_v4_closure/wave4_4_portal_suite_report.json` | `7662` | `4878bd8419ba0409f50d938a3d5e2b6e35eb1ec3de03a7e9fdbc539007ac81a2` |
| `reports/melhorias_pro/melhoria_pro_v3/post_wave5_tr_v4_closure/wave4_3_navigation_suite_report.json` | `11707` | `fa5fc1c65f6bf1c596739d44bac947992c9a67a7bf02f38783505fea7865766b` |
| `reports/melhorias_pro/melhoria_pro_v3/post_wave5_tr_v4_closure/functional_gaps_report.json` | `73051` | `a338516d05e2de9c109e93125583fc729ffab1e905eb9b19bb1564560a1ce9ee` |
| `reports/melhorias_pro/melhoria_pro_v3/post_wave5_tr_v4_closure/wave4_flash_suite_report.json` | `13736` | `dd6caea4392e1a55f4da3da39fc0644041db55d6da22146ad030b4545e299ea4` |
| `reports/melhorias_pro/melhoria_pro_v3/post_wave5_tr_v4_closure/mr12_match/positioning_v4_full_route_summary.json` | `2509` | `5035d9a4342e10672d50fa0c573de9e0b9116cb767200c65c127eaa82ec9bf71` |
| `reports/melhorias_pro/melhoria_pro_v3/post_wave5_tr_v4_closure/mr12_match/positioning_v4_full_route_events_match_20261228_023743.jsonl` | `47179` | `5f0b123a119d958834c2bf8cc9b1e6d97b0025f7737ec642407765501fd031e1` |
| `reports/melhorias_pro/melhoria_pro_v3/post_wave5_tr_v4_closure/mr12_match/positioning_v4_tick_trace_match_20261228_023743.jsonl` | `4509915` | `3d561652e71aeb2f019c0ec7d8e507e32597dfb1f11f6090ed2221249582b127` |
| `reports/melhorias_pro/melhoria_pro_v3/post_wave5_tr_v4_closure/mr12_match/positioning_v4_ct_full_team_summary.json` | `2749` | `82e9bc06218a7d49bedf0eedab19f1d136777d682b175c9ed72e58142931667c` |
| `reports/melhorias_pro/melhoria_pro_v3/post_wave5_tr_v4_closure/mr12_match/mlmove_audit_on_20261228_025911.json` | `5028` | `e93365d41bba1339587d7a7020c5bc51b5dd25ee349d605613efc2f679a5bee0` |
| `reports/melhorias_pro/melhoria_pro_v3/post_wave5_tr_v4_closure/mr12_match/server_tick_latency_audit.json` | `30566` | `95bbf2cf14ed8728ab314a65b25b8ed4925abd366565afe06152a5b30c974280` |
| `reports/melhorias_pro/melhoria_pro_v3/post_wave5_tr_v4_closure/mr12_match/csbot_component_latency_audit.json` | `5972` | `d234e264dd29ac081c7287bbc50aaf09ccd135149a2aac0252de31f1cf588b49` |
| `reports/melhorias_pro/melhoria_pro_v3/post_wave5_tr_v4_closure/mr12_match/debug_match_20261227_233749.md` | `946018` | `646228c67043bd8cf3728e8c74d3e33ca04a6f88cd005bfe746be0a3a7e810cc` |
| `reports/melhorias_pro/melhoria_pro_v3/post_wave5_tr_v4_closure/mr12_match/match_completed.flag` | `250` | `5835d2e011f45ca95d71bfea396904df12459d81a84ad39f408ae5c5c15e358e` |

- **Rollback determinístico:** restaurar `reports/melhorias_pro/melhoria_pro_v3/post_wave5_tr_v4_closure/backup_rule06/CsBotManager.dll.wave5.bak` sobre a DLL implantada e validar SHA-256 `1dac4814493ff85ea20f582d43f72ac5a73915bfe6d22eaa9c3cc0ee1571e2d9`.

---

## 2. Diagnóstico Causal

1. **Cancelamento coletivo excessivo dos planos TR V4:**
   - Na Onda 5 (`match_20261228_003410`), `PositioningV4TeamPlannerAndCoordinator.EvaluateBotTick` invocava `AbortAndReturn` incondicionalmente diante de `enemyVisible`, `hasContact`, `tookDamage` ou `criticalSound`, destruindo o plano inteiro para ambos os bots (`9` `ENEMY_VISIBLE_INTERRUPTION`, `1` `DAMAGE_INTERRUPTION`).
   - Adicionalmente, `_v4HurtSlotsThisRound` permanecia verdadeiro pelo round inteiro após qualquer dano (inclusive fogo amigo/autodano), sem janela temporal de decaimento.
2. **Causas compartilhadas dos 4 travamentos TR V4 da Onda 5 (`MOV-01`):**
   - **MOV-RC1 — Avanço prematuro de portal dentro da `srcArea` (`R07 s9 783->789` e `R08 s2 757->981`):** `PORTAL_PLANE_CROSSED_FORWARD` avançava `current_portal` mesmo com `currentNavAreaId == srcArea` (ex.: `743` em `tk=35149` e `760` em `tk=42941`), direcionando o bot contra a parede diagonal da área anterior em vez de cruzar o portal atual. Também não bloqueava `currentNavAreaId <= 0` nem recuo para `areas[idx - 1]`.
   - **MOV-RC2 — `ExplicitSpecialTransition` (`STEP_UP +56u`) aceita no certifier e em fallback de recovery (`R16 s7 1468->1496` e `510->573`):** `NavMeshGraph.IsTraversableDirectedEdge(..., allowExplicitSpecialTransition: false)` retornava `true` para arestas especiais pré-registradas (`1468->1496`, `+56u` vertical). Quando faltava midpoint 2D, o steering caía no centroide da próxima área em vez da borda real (pé da escada) e `SelectTopologicalRecoveryNode` aceitava cliff ascendente como drop-down.
   - **MOV-RC3 — Sanduíche quina + aliado sem avaliação de hull nem escape angular (`R12 s8 960->962`):** Em `(750.1, -1146.8, -258.2)`, o recovery não diferenciava folga lateral do hull (`±14u`) nem tinha escape angular em corredor quando todos os candidatos tangenciais falhavam por combinação de parede + aliado atrás.

---

## 3. Continuidade Tática TR (`FIXED_PARTIALLY_VALIDATED`)

- **Arquitetura adotada:** `src/CsBotManager/PositioningV4/PositioningV4TacticalContinuity.cs` integrado diretamente ao contrato existente de `PositioningV4TeamPlannerAndCoordinator` (nenhuma máquina de estados paralela redundante).
- **Decisões contextuais:** `CONTINUE_PLAN`, `LOCAL_COMBAT_PREEMPTION`, `TEMPORARY_TEAM_HOLD`, `ADAPT_OR_REPLAN`, `COLLECTIVE_ABORT`.
- **Restrições preservadas:**
  - Apenas sinais legítimos (`PerceptionService.GetMostRecentVisualContactByObserver`, `GetFreshHostileAudioCues`, aliados vivos, C4 aliada, tempo de round e inventário TR) — zero coordenadas ocultas de inimigos.
  - Dano recente hostil apenas (`_v4RecentDamageBySlot` dentro de `!isSameTeamFriendly`, janela `1.25s`).
  - Suspensão exclusivamente na borda de entrada (`JustSuspendedThisTick`), liberando leases e corridor token apenas do slot em combate sem chamar `ClearNavigation` 64×/s durante a luta.
  - Proteção de exclusividade via `IsSlotInActiveV4Plan` (impede `CANARY`/`V4_CT` de roubar slot suspenso).
  - Handoff `STAGING_READY -> FINAL_APPROACH_V3` bloqueado enquanto qualquer parceiro estiver `IsLocallyPreempted`.
  - Retomada segura com histerese de `48` ticks (`0.75s`), reset limpo de `WeaponReadinessFsm`, `NavProgress` e contadores transitórios de `StuckController` (preservando recovery budgets `1/2/38/64`), e sem ressuscitar `NativeSuppressionLease` em `>= FINAL_APPROACH_V3`.
  - `C4NearTargetSite` resolvido de forma agnóstica ao mapa via `MapProfileManager.GetPlantZone` / `GetPlantSpotsForSite` (zero hardcodes de Mirage).
- **Por que `FIXED_PARTIALLY_VALIDATED`:** eliminou `100%` dos cancelamentos cegos (`ENEMY_VISIBLE_INTERRUPTION: 9 -> 0`, `DAMAGE_INTERRUPTION: 1 -> 0`) e comprovou `3` retomadas reais em partida MR12 sem conflito de autoridade, mas `plans_completed = 0/17` (`6` encerrados por `TEAM_HOLD_TIMEOUT` e `6` por `V4_RECOVERY_BUDGET_EXHAUSTED` na nova aresta `723->722`/`722->724`).

---

## 4. Navegação `MOV-01` (`FIXED_PARTIALLY_VALIDATED`)

- **`MOV-RC1` (`PositioningV4CertifiedPortalTraversalController.cs`):** bloqueado `PORTAL_PLANE_CROSSED_FORWARD` em `physicallyStillInSrcArea || effSrcArea != srcArea || currentNavAreaId <= 0 || !currentAreaOnCertifiedRoute`; redirecionamento de recuo para `areas[idx - 1]`; redirect MOV-01 exige `edge.Traversable && edge.Status != ExplicitSpecialTransition`.
- **`MOV-RC2` (`NavMeshGraph.cs`, `PositioningV4GlobalRouteCertifier.cs`, `PositioningV4CorridorSteeringController.cs`):** adicionado `TryGetClosestBoundaryBridgePoint` (`510->573` → `(861.5, 567.5, -230)`, pé real da escada); certifier V4 rejeita `ExplicitSpecialTransition` e compara `DetourRatio` apenas contra rotas realmente caminháveis (`bannedUntraversableOrSpecial`); fallback sem midpoint rejeita cliff ascendente (`> botZ + 18.0f`). Confirmado em `de_mirage_nav_graph.json` que `10/11` spots TR autoritativos permanecem certificáveis (incluindo `a_palace_deep_room` via escadas puras sem `ExplicitSpecialTransition`, `detourRatio = 1.126`).
- **`MOV-RC3` (`PositioningV4CorridorSteeringController.cs`):** adicionado `IsHullSegmentClear` (`±14u`) com prioridade `blockerClear > clearToPortal > hullClear > dGoal`; adicionado `CORRIDOR_ANGULAR_ESCAPE` (`±90°`, `±135°`, `±45°`, `180°`, `minEscapeLook = idx`, `IsBlockerPathAllowed`, `Status != ExplicitSpecialTransition`, `escPw < 0.0 || escPw >= MinPortalWidthUnits`); telemetria assíncrona `steering_recovery_reject_reasons`.
- **Por que `FIXED_PARTIALLY_VALIDATED`:** os `4` travamentos da Onda 5 (`783->789`, `757->981`, `960->962`, `1468->1496`) tiveram **`0` ocorrências** na MR12 real, mas a eliminação do avanço prematuro em `723` expôs um novo ponto de travamento em **`723->722`** (`5/6` esgotamentos em `[1190.9, 119.9, -163.9]`, onde `CURRENT_CORRIDOR_SAFE_CENTER_P1:area_723` recuava até `[1222.5, 115.8]` e ao encerrar o recovery o steering voltava para o mesmo canto em `Y=120.0`), mais `1/6` em `722->724` e `1` `STUCK_INSIDE_NARROW_CHOKE_CANCEL_FAIL_CLOSED` em `1139->1219`.

---

## 5. Correções Implementadas (Arquivos Tocados)

- `src/CsBotManager/PositioningV4/PositioningV4TacticalContinuity.cs` (novo)
- `src/CsBotManager/PositioningV4/PositioningV4NativeLocomotionSuppressionLease.cs`
- `src/CsBotManager/PositioningV4/PositioningV4WeaponAuthority.cs`
- `src/CsBotManager/PositioningV4/PositioningV4StuckAndRecoveryController.cs`
- `src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs`
- `src/CsBotManager/PositioningV4/CsBotManagerPlugin.PositioningV4.cs`
- `src/CsBotManager/CsBotManagerPlugin.cs`
- `src/CsBotManager/NavMeshGraph.cs`
- `src/CsBotManager/PositioningV4/PositioningV4GlobalRouteCertifier.cs`
- `src/CsBotManager/PositioningV4/PositioningV4CertifiedPortalTraversalController.cs`
- `src/CsBotManager/PositioningV4/PositioningV4CorridorSteeringController.cs`
- `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.PostWave5TrV4.cs` (novo)
- `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.cs`
- `tests/CsBotManager.Tests/PostWave5TrV4ClosureTests.cs` (novo)

---

## 6. Revisão Técnica Independente (Regra 07)

- **Revisor:** `Independent Code Reviewer` (`research`, `pro`, somente-leitura, `AGENT_REVIEWED`).
- **Rodada 1:** **`BLOCKED`** — identificou `3` P0 (`RestoreSingleV4BotToUtilityAi` a 64 Hz, handoff/ressurreição de `NativeSuppressionLease`/posse externa em suspensão, hardcode `"b_default_plant"` inexistente em Mirage) e `4` P1 (reset incompleto na retomada, `PORTAL_PLANE_CROSSED_FORWARD` em recuo/off-nav e redirect especial, dano amigo + `TEMPORARY_TEAM_HOLD` sem deadline/trace/throttle, filtros faltantes em `CORRIDOR_ANGULAR_ESCAPE`).
- **Rodada 2:** **`APPROVED`** — todos os `7` bloqueadores P0/P1 confirmados corrigidos no código-fonte (`0` bloqueadores remanescentes). Subagente encerrado após aprovação (`0` ativos).

---

## 7. Testes Controlados (xUnit)

- **`PostWave5TrV4ClosureTests`:** `23/23 PASS` (`100.00%`) cobrindo os `14` cenários táticos obrigatórios, invariantes dos recovery budgets (`1/2/38/64`), `MOV-RC1/RC2/RC3`, certificabilidade dos spots TR (`10/11`), e regressões dos `7` bloqueadores da revisão independente.
- **Suíte direcionada pós-ajustes finais (`-p:SkipCsBotDeploy=true`):** **`221/221 PASS`** (`100.00%`) em `PostWave5TrV4ClosureTests`, `Wave4_4PortalClosureTests`, `Wave4_3NavigationClosureTests` e `PositioningV4*`.
- **Observação:** em varredura ampla anterior, `ARampStepDown2B1024GTests.CtSingleAndApprovedTrRoutesDoNotRegress` falhou por chave pré-existente `CT:ct_b_site_market_crossfire_1868` ausente no snapshot histórico desse teste (não relacionada a esta missão).

---

## 8. Resultados Físicos no Servidor CS2 (DLL `6185197512eb117b802300e12c8342edd5f4a64a4e7dc4be056d4f2ff1472c36`)

| Suíte controlada | Resultado `(N/D)` | Percentual | Detalhes principais |
|---|---:|---:|---|
| `WAVE4_4_PORTAL_SUITE` | `3/3` | `100.00%` | `611->693` `PASS`, `960->962` `PASS`, `743->783` `PASS` |
| `WAVE4_3_NAVIGATION_SUITE` | `6/6` | `100.00%` | `389->504`, `611->693`, `541->540`, `1216->1133`, `757->981`, `W43_MATCH_END_FLAG` todos `PASS` |
| `FUNCTIONAL_GAPS` | `24/24` | `100.00%` | `E1..E7`, `X1..X7`, `D1..D10` todos `PASS` (`D6` `enemyVisible=True elapsed=0.03s`) |
| `POST_WAVE5_TR_V4_SUITE` | `5/6` | `83.33%` | `PW5_NAV_783_789`, `PW5_NAV_757_981`, `PW5_NAV_1468_1496_NO_STEPUP`, `PW5_TR_LOCAL_PREEMPT_AND_RESUME`, `PW5_TR_MULTI_ENEMY_ADAPT_OR_ABORT` `PASS`; `PW5_NAV_960_962_SANDWICH` `FAIL` (artefato do harness: `blocker` congelado a `29.5u < 32.0u` da soma dos hulls de jogador, gerando interpenetração em `vel=(0,0,0)`) |
| `WAVE4_FLASH_SUITE` | `3/4` | `75.00%` | `W4F1/W4F2/W4F3` `PASS`; `W4F4` `FAIL` (`OBJECTIVE_LOCK:V4WeaponWriterBlocked`, residual conhecido fora de escopo) |

---

## 9. Partida MR12 Não-Scriptada (`match_20261228_023743`)

- **Mapa / formato:** `de_mirage`, `10` bots, `64 Hz`, MLMOVE ON, PositioningV4 CT+TR ON, economia real, sem teleporte, configuração original.
- **Resultado:** `CT 13 x 4 TR`, `17` rounds oficiais, duração `1299.98s`, encerramento natural (`MATCH_COMPLETED_FLAG flag=True`, `second_match_started=False`, `running_dedicated=0`).
- **Objetivos reais:** `11` plants, `6` defuses, `0` explosões.
- **Continuidade Tática TR V4:**
  - `17` planos (`10` `A_EXECUTE`, `7` `B_EXECUTE`), `43` eventos `V4_TACTICAL_CONTINUITY_DECISION`, `44` `CONTINUE_PLAN`.
  - `17` `LOCAL_COMBAT_PREEMPTION` (`13` episódios: `15` `LOCAL_ENEMY_VISIBLE_TRADER`, `1` `LOCAL_DAMAGE_NO_VISION`, `1` `LOCAL_CRITICAL_SOUND_PREEMPT`).
  - `17` `TEMPORARY_TEAM_HOLD` (`10` `HOLD_FOR_PARTNER_COMBAT`, `7` `HOLD_COVER_C4_NEAR_SITE`).
  - `3` retomadas reais pós-combate (`R08 s2` x2, `R11 s2` x1).
  - `8` `ADAPT_OR_REPLAN` (`6` `TEAM_HOLD_TIMEOUT`, `2` `MULTI_ENEMY_CONFIRMED_REPLAN`).
  - `1` `COLLECTIVE_ABORT` (`PREEMPTION_OSCILLATION_LIMIT`).
  - `2` handoffs V4→V3 aprovados; `0` `ENEMY_VISIBLE_INTERRUPTION`; `0` `DAMAGE_INTERRUPTION`.
- **Autoridade e integridade:** `concurrent_authority_ticks = 0`, `active_leases_remaining = 0`, `active_corridor_tokens_remaining = 0`, `knife_at_risk_violations = 0`, `simultaneous_choke_violations = 0`, `suppressed_weapon_writes_count = 0`, `trace_overflow_count = 0`, `trace_write_errors = 0`, `STDOUT_EXCEPTIONS = 0`.
- **Telemetria de rejeição de recovery (`steering_recovery_reject_reasons`):** `TANGENTIAL_OBSTACLE_BYPASS|wall=0,hull=0,blocker=0,nav=17,diverse=0` (`5`), `P1:CURRENT_CORRIDOR_SAFE_CENTER|wall=0,hull=0,blocker=0,nav=13,diverse=14` (`5`), `NEXT_CORRIDOR_LOOKAHEAD|...` (`3`), entre outros (`0` I/O síncrono por tick).

---

## 10. Comparação Antes / Depois (Onda 5 vs Pós-Onda 5)

| Métrica | Onda 5 (`match_20261228_003410`) | Pós-Onda 5 (`match_20261228_023743`) | Delta |
|---|---:|---:|---|
| Rounds oficiais / placar | `20` (`CT 13 x 7 TR`) | `17` (`CT 13 x 4 TR`) | — |
| Planos TR V4 comprometidos | `20` (`12 A`, `8 B`) | `17` (`10 A`, `7 B`) | — |
| `ENEMY_VISIBLE_INTERRUPTION` (aborto cego) | `9/20` (`45.00%`) | **`0/17` (`0.00%`)** | **`-100.00%`** |
| `DAMAGE_INTERRUPTION` (sticky round todo) | `1/20` (`5.00%`) | **`0/17` (`0.00%`)** | **`-100.00%`** |
| Retomadas reais pós-combate | `0` | **`3`** | **`+3`** |
| Planos TR V4 concluídos (`PLAN_COMPLETED`) | `6/20` (`30.00%`) | `0/17` (`0.00%`) | Regressão parcial (ver Seção 12) |
| Handoffs V4→V3 aprovados | `8` | `2` | `-6` |
| `V4_RECOVERY_BUDGET_EXHAUSTED` (4 portais W5: `783->789`, `757->981`, `960->962`, `1468->1496`) | `4/20` (`20.00%`) | **`0/17` (`0.00%`)** | **`-100.00%`** |
| `V4_RECOVERY_BUDGET_EXHAUSTED` (novos portais: `723->722` x5, `722->724` x1) | `0` | `6/17` (`35.29%`) | Novo resíduo exposto pelo `MOV-RC1` |
| `CT V4` concluídos / comprometidos | `13/15` (`86.67%`) | `10/13` (`76.92%`) | `-9.75 pp` |
| `MLMOVE` inferências válidas | `25682/25682` (`100.00%`, `0` NaN/Inf) | `20411/20411` (`100.00%`, `0` NaN/Inf) | Estável (`16 Hz`) |
| `effective_tickrate_hz` | `63.83 Hz` | `63.78 Hz` | `-0.05 Hz` |
| `OnTick_Total` mean / P99 | `3.8094` / `8.7223 ms` | `3.8569` / `8.9723 ms` | `+1.25%` / `+2.87%` |
| `MovementArbitrator_ResolveAndApply` P95 / P99 | `1.5652` / `1.8843 ms` | `1.5917` / `1.9729 ms` | `+1.69%` / `+4.70%` |
| `PositioningV4_TR` mean / P99 | `0.0876` / `0.5128 ms` | `0.0972` / `0.5756 ms` | `+0.0096` / `+0.0628 ms` |
| `STDOUT_EXCEPTIONS` / leases residuais | `0` / `0` | `0` / `0` | Inalterado (`0`) |

---

## 11. Regressões

- **Build Release:** `0` erros, `0` avisos na compilação final.
- **xUnit:** `221/221 PASS` (`100.00%`) direcionados; `23/23 PASS` (`100.00%`) em `PostWave5TrV4ClosureTests`.
- **Autoridade CT/TR e armas:** `concurrent_authority_ticks = 0`, `active_leases_remaining = 0`, `write_attempts_suppressed = 0` (`64552` consultas read-only, `566` escritas autorizadas).
- **MLMOVE:** `20411/20411` (`100.00%`), `0` NaN/Inf, `16 Hz`.
- **Economia e C4:** `34` registros de economia, `11` plants, `6` defuses, `0` explosões, `2` downgrades pós-buy legítimos.
- **Performance:** dentro de `+5%` da Onda 5 em `OnTick_Total` P99 (`+2.87%`) e `MovementArbitrator_ResolveAndApply` P99 (`+4.70%`).

---

## 12. Pendências Residuais (Abertas para Avaliação Posterior)

1. **Novo ponto de travamento `MOV-01` em `T-Spawn` (`723->722` x5 e `722->724` x1):** exposto após `MOV-RC1` impedir o avanço prematuro dentro de `area=723`. Em `[1190.9, 119.9, -163.9]`, o recovery `CURRENT_CORRIDOR_SAFE_CENTER_P1:area_723` desengata para `[1222.5, 115.8]` mas o steering subsequente retorna direto ao mesmo canto em `Y=120.0`. Também `1` `STUCK_INSIDE_NARROW_CHOKE_CANCEL_FAIL_CLOSED` em `R13 s1` (`1139->1219`).
2. **Conversão final TR V4 (`plans_completed = 0/17`):** `6` planos encerrados por `TEAM_HOLD_TIMEOUT` (`3.5s`) e `6` por `V4_RECOVERY_BUDGET_EXHAUSTED` em `723->722`/`722->724`.
3. **Ajuste de espaçamento do harness `PW5_NAV_960_962_SANDWICH`:** aumentar distância inicial do `blocker` para `>= 36u` (acima de `16+16 = 32.0u` da soma dos hulls de jogador).
4. **Itens fora do escopo mantidos abertos conforme diretriz:**
   - Posicionamento e disciplina CT.
   - Utilitárias defensivas CT.
   - Flashes coordenadas TR.
   - Segurança das origens de lançamento.
   - `W4F4` (harness selecionando portador da C4 / `V4WeaponWriterBlocked`).
   - `ARQ-02` (modularização parcial).
   - Demais resíduos arquiteturais da Onda 5.

---

## 13. Tracker Atualizado

O histórico completo (19 requisitos originais + Ondas 1–5 + Fechamento Funcional Pós-Onda 5) foi atualizado em `CsBot_Master_Issues_Tracker.md`, preservando separadamente os status `IMPLEMENTED`, `CONTROLLED_VALIDATED`, `ORGANIC_VALIDATED`, `PARTIALLY_VALIDATED`, `RESIDUAL_OPEN` e `HUMAN_HOMOLOGATED`.

---

## 14. Classificação por Problema e Veredito

| Problema | Classificação | Justificativa objetiva |
|---|---|---|
| **1. Continuidade Tática TR** | **`FIXED_PARTIALLY_VALIDATED`** | `ENEMY_VISIBLE_INTERRUPTION` caiu de `9` para `0`, `DAMAGE_INTERRUPTION` de `1` para `0`, `3` retomadas reais pós-combate com `0` leases órfãos / `0` dual-owner e revisão independente `APPROVED`; porém `plans_completed = 0/17` (`6` `TEAM_HOLD_TIMEOUT` + `6` `V4_RECOVERY_BUDGET_EXHAUSTED` em `723->722`/`722->724`). |
| **2. Navegação TR V4 (`MOV-01`)** | **`FIXED_PARTIALLY_VALIDATED`** | `WAVE4_4 3/3`, `WAVE4_3 6/6`, `FUNCTIONAL_GAPS 24/24` e `0` recorrências dos 4 travamentos da Onda 5 (`783->789`, `757->981`, `960->962`, `1468->1496`) na MR12 real; porém `5` novos esgotamentos em `723->722`, `1` em `722->724` e `1` `STUCK_INSIDE_NARROW_CHOKE_CANCEL_FAIL_CLOSED` em `1139->1219`. |

**Veredito Canônico:** **`FUNCTIONAL_TR_V4_PARTIAL`**  
**Chancela:** `AGENT_REVIEWED` | `APPROVED_BY_USER = FALSE` | `HUMAN_HOMOLOGATED = NENHUM`.
