# CsBot — Segunda Auditoria Causal Direcionada (MR12)

**Data:** 2026-12-30  
**Escopo:** diagnóstico causal profundo orientado pelos defeitos reais da última MR12, sem alteração de código e sem execução de partidas.  
**Natureza dos dados:** `REAL` (artefatos forenses de runtime) + evidência de código-fonte atual (`src/`) + relatórios consolidados.

---

## 0) Fontes auditadas (estado atual)

### 0.1 Runtime/forense (MR12 final pré-homologação)
- `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/forensic_audit_report.json`
- `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/positioning_v4_full_route_summary.json`
- `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/positioning_v4_ct_full_team_summary.json`
- `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/economy_audit_20261230_132238.json`
- `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/weapon_authority_audit_20261230_132238.json`
- `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/runtime_events_audit_20261230_125805.json`
- `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/artifacts_manifest.json`
- `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/perf10_correlation_report.json`

### 0.2 Relatório consolidado de execução
- `CsBot_MR12_Final_PreHomologacao.md` (tabela dos 11 cancelamentos, spike `+63` ticks, reconciliações de requisito)

### 0.3 Código-fonte e contratos
- `src/CsBotManager/PositioningV4/PositioningV4StuckAndRecoveryController.cs`
- `src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs`
- `src/CsBotManager/PositioningV4/CtFullTeam/CsBotManagerPlugin.PositioningV4CtFullTeam.cs`
- `src/CsBotManager/BotWeaponAuthorityGate.cs`
- `src/CsBotManager/BotLocomotionDriver.cs`
- `src/CsBotManager/MovementArbitrator.cs`
- `src/CsBotManager/MovementAuthorityIsolation.cs`
- `src/CsBotManager/Utility/StandSpotSafetyEvaluator.cs`
- `src/CsBotManager/Utility/FlashSafetyPolicy.cs`
- `src/CsBotManager/Diagnostics/LatencyAlertCorrelationBuffer.cs`
- `src/CsBotManager/CsBotManagerPlugin.cs`
- `src/CsBotManager/EconomyManager.cs`
- `docs/architecture/CONTRACTS.md`

---

## 1) Sumário executivo (8 frentes)

| Frente | Veredito causal | Síntese |
|---|---|---|
| MOV-01 | `PARTIAL_ORGANIC` + causa técnica confirmada | 3 esgotamentos reais (`611->693`, `524->611`, `718->719`) por `V4_RECOVERY_BUDGET_EXHAUSTED` com cancelamento fail-closed. |
| TR-02 | `PARTIAL_ORGANIC` | 11 cancelamentos: 5 legítimos por morte/invalid, 3 técnicos por budget, 2 táticos por replan, 1 limiar de preempção local. |
| AUTH | dívida arquitetural confirmada, regressão orgânica não comprovada | Persistem writers diretos de `LookAtSpot`/`IsStopping` fora do árbitro; `ForceEquipBestFirearm` não se auto-gateia. Em runtime MR12 não houve supressões/conflitos observados. |
| CT-01 | comportamento orgânico preservado + lacuna de observabilidade | `16/16` planos concluídos, `0` cancelamentos; porém `facing_sector_count=0` e `held_count=0` indicam telemetria incompleta para WINDOW_CONTROL. |
| UTL-01/02 | bloqueio conservador dominante, não falha cega confirmada | `0` flashes detonadas; `1/13` aprovada e bloqueada por obstrução; cancelamentos majoritariamente por ameaça/segurança. |
| PERF-10 | evidência insuficiente para culpa do plugin | Predomínio `SERVER_TICK_SPIKE` (`16/18`); `PLUGIN_COMPONENT_SPIKE` `2/18`; captura cliente indisponível. Spike `+63` ticks no freeze reportado no consolidado. |
| ECON | causa localizada e confirmada | Único downgrade pós-compra em `R14 TR`: `FULL_ECO -> LIGHT_BUY` com readiness `NON_FULL_BUY` e zero util/primária. |
| OBS | alegação histórica de ausência refutada no estado atual | `INTENT` presente em `134760/137556` eventos (100% não-vazio em `obs01.intent_nonempty`). |

---

## 2) MOV-01 — análise causal dos 3 portais residuais

### 2.1 Evidência runtime (confirmada)
Fonte: `forensic_audit_report.json` (`mov01_tr02.exhausted_rows`):
- `R03` `tick=12182`, `slot=8`, `portal=611->693`, `stk=RECOVERY_EXHAUSTED`, `rec_node=CANCEL_FAIL_CLOSED`, fase `STAGING_APPROACH`.
- `R13` `tick=62113`, `slot=2`, `portal=524->611`, `stk=RECOVERY_EXHAUSTED`, `rec_node=CANCEL_FAIL_CLOSED`, fase `STAGING_APPROACH`.
- `R17` `tick=85204`, `slot=7`, `portal=718->719`, `stk=RECOVERY_EXHAUSTED`, `rec_node=CANCEL_FAIL_CLOSED`, fase `OPENING_TRANSIT`.

Consistência agregada:
- `positioning_v4_full_route_summary.json:11-16` → `plans_cancelled=11`, com `V4_RECOVERY_BUDGET_EXHAUSTED=3`.
- `positioning_v4_full_route_summary.json:25` → `unrecovered_stuck_count=3`.

### 2.2 Evidência de código (causa-raiz)
1. Budgets rígidos de recovery:
   - `MaxRecoveriesPerPhase=1` e `MaxRecoveriesGlobal=2` em `PositioningV4StuckAndRecoveryController.cs:246-247`.
2. Ao atingir budget, retorna cancelamento fail-closed:
   - `V4_RECOVERY_BUDGET_EXHAUSTED` em `PositioningV4StuckAndRecoveryController.cs:408-411`.
3. Coordenador consome decisão e aborta plano:
   - `stDec.MustCancelFailClosed` -> `AbortAndReturn(...)` em `PositioningV4TeamPlannerAndCoordinator.cs:1651-1659`.
4. Abort desencadeia cancelamento coletivo + restauração de utilitária:
   - `CancelAndRestoreUtilityAi` em `PositioningV4TeamPlannerAndCoordinator.cs:2065-2084`.

### 2.3 Cadeia causal
`stall topológico/físico` -> `detector stuck` -> `budget (1 por fase / 2 global) já consumido` -> `RECOVERY_EXHAUSTED` -> `MustCancelFailClosed=true` -> `AbortAndReturn` -> `V4_PLAN_CANCELLED_UTILITY_RESTORED`.

### 2.4 Individualização dos 3 portais
- **611->693 (R03):** houve tentativa de recuperação nesse corredor (`portal_recovery_attempts_top` inclui `611->693:2`), mas o evento final foi esgotamento.
- **524->611 (R13):** 1 tentativa no topo (`524->611:1`) e término em esgotamento.
- **718->719 (R17):** evento final de esgotamento no portal; no agregado de `target_portal_stats`, a recuperação local aparece como `0`, sugerindo esgotamento sem novo recovery útil naquele instante.

### 2.5 Classificação
- **CONFIRMADO:** esgotamento de budget como gatilho final do cancelamento (`3/3`).
- **HIPÓTESE:** contribuição relativa de bloqueios geométricos específicos por portal no tick crítico (limitada sem os JSONL detalhados presentes em disco).
- **DESCARTADO:** regressão por conflito de autoridade simultânea (telemetria aponta `concurrent_authority_ticks=0`).

### 2.6 Correção mínima segura
- Manter budgets congelados (invariante), mas instrumentar **motivo pré-esgotamento por portal** (último `recNode` rejeitado + estado de blockers) para tornar a causa rastreável sem relaxar segurança.

### 2.7 Risco de regressão
- Relaxar budgets/thresholds para “passar” cancela fail-closed e pode mascarar travamento real (alto risco arquitetural).

### 2.8 Testes necessários
- Replay determinístico focado em `611->693`, `524->611`, `718->719` com asserts de evento:
  - `RECOVERY_EXHAUSTED` com snapshot causal completo;
  - ausência de teleporte/atalhos;
  - invariantes `1/2/38/64` preservados.

---

## 3) TR-02 — reconstrução dos 11 cancelamentos

### 3.1 Evidência runtime
- `positioning_v4_full_route_summary.json:8-16`:
  - `plans_committed=18`
  - `plans_cancelled=11` (`61.11% = 11/18`)
  - `cancellations_by_reason`:
    - `BOT_DEATH_OR_INVALID=5`
    - `V4_RECOVERY_BUDGET_EXHAUSTED=3`
    - `MULTI_ENEMY_CONFIRMED_REPLAN=2`
    - `LOCAL_PREEMPTION_TIMEOUT=1`

### 3.2 Reconstrução (round/tick/plano/motivo)
Fonte consolidada: `CsBot_MR12_Final_PreHomologacao.md:87-97`:
1. R02 t7717 `v4_r2_A_EXECUTE_s8_10` -> `BOT_DEATH_OR_INVALID`
2. R03 t12182 `v4_r3_B_EXECUTE_s8_10` -> `V4_RECOVERY_BUDGET_EXHAUSTED`
3. R04 t16440 `v4_r4_A_EXECUTE_s8_10` -> `MULTI_ENEMY_CONFIRMED_REPLAN`
4. R05 t19239 `v4_r5_A_EXECUTE_s8_10` -> `BOT_DEATH_OR_INVALID`
5. R08 t33345 `v4_r8_A_EXECUTE_s5_10` -> `BOT_DEATH_OR_INVALID`
6. R09 t37609 `v4_r9_A_EXECUTE_s1_8` -> `BOT_DEATH_OR_INVALID`
7. R12 t56903 `v4_r12_A_EXECUTE_s8_10` -> `LOCAL_PREEMPTION_TIMEOUT`
8. R13 t62113 `v4_r13_B_EXECUTE_s2_7` -> `V4_RECOVERY_BUDGET_EXHAUSTED`
9. R15 t74948 `v4_r15_A_EXECUTE_s6_9` -> `MULTI_ENEMY_CONFIRMED_REPLAN`
10. R16 t79077 `v4_r16_A_EXECUTE_s6_9` -> `BOT_DEATH_OR_INVALID`
11. R17 t85204 `v4_r17_B_EXECUTE_s6_7` -> `V4_RECOVERY_BUDGET_EXHAUSTED`

### 3.3 Falha técnica vs decisão legítima
- **Técnico (4/11):** `3x V4_RECOVERY_BUDGET_EXHAUSTED` + `1x LOCAL_PREEMPTION_TIMEOUT`.
- **Legítimo tático/partida (7/11):** `5x BOT_DEATH_OR_INVALID` + `2x MULTI_ENEMY_CONFIRMED_REPLAN`.

### 3.4 Evidência de código
- Timeout/histerese de preempção local em `PositioningV4TeamPlannerAndCoordinator.cs:852-856` e decisão de continuidade em `:858-906`.
- Cancelamento centralizado via `CancelAndRestoreUtilityAi` em `:2065-2084`.

### 3.5 Classificação
- **CONFIRMADO:** distribuição causal dos 11 cancelamentos.
- **HIPÓTESE:** 1 caso `LOCAL_PREEMPTION_TIMEOUT` sensível a limiar (256 ticks) sem evidência de bug adicional.
- **DESCARTADO:** `OFF_ROUTE_UNRECOVERABLE` como causa principal nesta partida (`0` no resumo).

### 3.6 Correção mínima segura
- Não alterar sem necessidade os limites de continuidade; primeiro adicionar telemetria de “razão de não-retomada” no exato tick de timeout.

### 3.7 Risco de regressão
- Aumentar indiscriminadamente timeout pode atrasar reações táticas e degradar convergência de plano.

### 3.8 Testes necessários
- Cenários controlados de preempção local com assert de retomada no limiar e sem falso timeout.

---

## 4) AUTH — LookAtSpot / ForceEquipBestFirearm / IsStopping

### 4.1 Contrato esperado
- Autoridade de movimento/olhar central no árbitro (`docs/architecture/CONTRACTS.md:15`, `:79-103`).
- Escrita de arma via `BotWeaponAuthorityGate` (`docs/architecture/CONTRACTS.md:16`, `:130-136`).

### 4.2 Evidência de código

#### A) `LookAtSpot`
- Escritas diretas fora do `MovementArbitrator`:
  - `CsBotManagerPlugin.cs:1477-1483` (anti-flash callback escreve direto em bot).
  - `CsBotManagerPlugin.PositioningV4CtFullTeam.cs:626-631` (look direto no fluxo CT).
  - `MovementAuthorityIsolation.cs:1023-1029` (pre-aim direto).
- Em paralelo, há trilhas que **respeitam** árbitro:
  - `BotLocomotionDriver.cs:4333-4359` (comentário AUTH-02 + `PublishIntent`).
  - `MovementArbitrator.cs:2113-2206` (aplicação sanitizada central).

#### B) `ForceEquipBestFirearm`
- Método não realiza auto-autorização de gate internamente (`BotLocomotionDriver.cs:4669-4713`).
- Alguns callsites fazem gate antes (`BotLocomotionDriver.cs:4562-4613`), outros chamam direto (ex.: `CsBotManagerPlugin.PositioningV4CtFullTeam.cs:655-663`, `EconomyManager.cs` múltiplos callsites).

#### C) `IsStopping`
- Escritas diretas existem em múltiplos módulos (incluindo CT V4 em `CsBotManagerPlugin.PositioningV4CtFullTeam.cs:617`, `:687`, `:707`), embora parte do fluxo use arbitragem.

### 4.3 Evidência runtime
- `weapon_authority_audit_20261230_132238.json`:
  - `write_attempts_suppressed=0`
  - `write_attempts_authorized=2336`
  - `recent_suppressions=[]`
- `positioning_v4_full_route_summary.json:17` e `positioning_v4_ct_full_team_summary.json:18`:
  - `concurrent_authority_ticks=0`.

### 4.4 Cadeia causal
Há **centralização parcial efetiva em runtime**, mas com **desvios de escrita direta em código** que reduzem garantias formais de autoridade única.

### 4.5 Classificação
- **CONFIRMADO:** há paths de escrita direta de `LookAtSpot`/`IsStopping` fora do árbitro e `ForceEquipBestFirearm` sem gate interno obrigatório.
- **HIPÓTESE:** efeito negativo orgânico nesta MR12 específica (não observado nos contadores de conflito).
- **DESCARTADO:** “conflito simultâneo ativo dominante” nesta captura (`0` ticks concorrentes observados).

### 4.6 Correção mínima segura
- Criar wrappers únicos para `LookAtSpot`/`IsStopping` e troca de arma, com telemetria de origem e enforcement opcional por flag de hardening (sem mudar comportamento inicial).

### 4.7 Risco de regressão
- Migração abrupta para bloqueio rígido pode quebrar exceções legítimas (anti-flash e respostas imediatas CT).

### 4.8 Testes necessários
- Testes de concorrência de writer por slot:
  - árbitro vs CT V4 vs utility;
  - asserts de ausência de overwrite silencioso;
  - contadores de supressão/collision por tick.

---

## 5) CT-01 — reconciliação WINDOW_CONTROL

### 5.1 Evidência runtime
- `positioning_v4_ct_full_team_summary.json`:
  - `plans_committed=16`, `plans_completed=16`, `plans_cancelled=0`, `concurrent_authority_ticks=0`, `egress_failures=0`.
- `forensic_audit_report.json -> regressions.ct01_authority`:
  - `bot_tracks_count=116`, `bot_tracks_with_movement_observed=116`, `arrivals_count=94`, `facing_sector_count=0`, `held_count=0`.

### 5.2 Cadeia causal
Comportamento de deslocamento/chegada está presente, mas os contadores de “facing/hold” não evoluem no agregado desta coleta, indicando lacuna de instrumentação para o subcritério WINDOW_CONTROL.

### 5.3 Evidência de código relevante
- Fluxo CT aplica `HoldStop`/movimento em `CsBotManagerPlugin.PositioningV4CtFullTeam.cs:681-717`, e escreve look em `:613-633`.

### 5.4 Classificação
- **CONFIRMADO:** execução CT V4 completou `16/16` planos.
- **CONFIRMADO:** lacuna de observabilidade de `facing_sector_count`/`held_count` no resumo forense.
- **DESCARTADO:** regressão global de autoridade CT (não suportada por `concurrent_authority_ticks=0`).

### 5.5 Correção mínima segura
- Completar instrumentação de WINDOW_CONTROL no caminho CT V4 (emissão explícita de eventos de “facing maintained” e “hold sustained”).

### 5.6 Risco de regressão
- Baixo (telemetria). Sem mudança de decisão tática.

### 5.7 Testes necessários
- Cenário CT controlado com asserts de incrementos >0 em `facing_sector_count` e `held_count` quando `HoldStop` é aplicado.

---

## 6) UTL-01/02 — flashes orgânicas, oportunidades seguras, StandSpot fail-open

### 6.1 Evidência runtime
`forensic_audit_report.json -> x7_utilities`:
- `pre_throw_cancel_total=60`
- `status_counts`: `CANCELLED_FIREARM_CONFIRMED=53`, `CANCELLED_BOT_DEAD=5`, `CANCELLED_ROUND_END_RESET=2`
- `reason_counts` (principais):
  - `EnemyVisibleBeforeThrow=22`
  - `STANDSPOT_EXPOSED_KNOWN_THREAT=11`
  - `PlayerHurtDuringThrow=11`
  - `CONTEXTUAL_THROW_WALL_OBSTRUCTION=3`
- `throw_summary`: `total_requested=178`, `total_started=33`, `confirmed_by_event=28`.
- `flash_safety`: `evaluations_total=13`, `approved_total=1`, `blocked_total=12`, `false_negatives_total=0`, `observed_detonation_samples=0`.

`runtime_events_audit_20261230_125805.json:88-170`:
- `EventGrenadeThrown=28`, `EventSmokegrenadeDetonate=17`, `EventHegrenadeDetonate=5`, `EventInfernoStartburn=6`.

### 6.2 Evidência de código
- Política de flash conservadora:
  - `MaxSafeAllyBlindDurationSeconds=0.75f` em `FlashSafetyPolicy.cs:139`.
  - fail-safe sem prova de oclusão confiável em `FlashSafetyPolicy.cs:160-164` e invariantes `:129-136`.
- StandSpot:
  - se `KnownThreats` vazio **ou** `wallOcclusionChecker == null` retorna aprovado (`APPROVED_SAFE`) em `StandSpotSafetyEvaluator.cs:56-64`.

### 6.3 Cadeia causal
Alta taxa de interrupção por ameaça/segurança + política conservadora de oclusão + obstrução física de lançamento => baixa janela de flash viável => `0` detonações observadas.

### 6.4 Classificação
- **CONFIRMADO:** ausência de flashes detonadas nesta partida.
- **CONFIRMADO:** bloqueios ocorreram por razões legítimas de segurança/combate.
- **CONFIRMADO (código):** existe caminho fail-open no StandSpot quando não há ameaça conhecida ou checker indisponível.
- **HIPÓTESE:** impacto prático do fail-open nessa MR12 específica (não há evidência direta de dano decorrente desse path).

### 6.5 Correção mínima segura
- Em pré-entrada, separar “sem ameaça conhecida” de “checker indisponível” e registrar estado de confiabilidade (não necessariamente bloquear tudo, mas marcar risco operacional).

### 6.6 Risco de regressão
- Endurecimento excessivo pode reduzir ainda mais throughput de utilitárias ofensivas.

### 6.7 Testes necessários
- Bateria de cenários de utilitárias:
  - checker disponível vs indisponível;
  - ameaça conhecida próxima vs ocluída;
  - métricas de aprovação sem elevar `false_negatives_total`.

---

## 7) PERF-10 — spike RoundStart +63 sem presumir culpa do plugin

### 7.1 Evidência runtime
- `forensic_audit_report.json -> perf10`:
  - `status=INSTRUMENTED_AWAITING_CLIENT_CAPTURE`
  - `client_capture_status=CLIENT_CAPTURE_UNAVAILABLE`
  - `by_classification`: `SERVER_TICK_SPIKE=16`, `PLUGIN_COMPONENT_SPIKE=2`.
- `CsBot_MR12_Final_PreHomologacao.md:133`:
  - spike em `R04` a `delta_from_rstart=63` ticks (~1.0s dentro freeze), fora janela de 8 ticks.

### 7.2 Evidência de código
- Janela de transição RoundStart limitada a 8 ticks:
  - `isRoundStartTransition <= 8u` em `CsBotManagerPlugin.cs:2235`.
- Buffer contabiliza spikes na transição, mas não dispara auto-captura para eles:
  - `LatencyAlertCorrelationBuffer.cs:211-217`.

### 7.3 Cadeia causal
Spike ocorre em janela tardia do freeze (`+63`), não coberta pelo classificador “transição inicial” (`<=8`), e sem captura cliente pareada, impedindo atribuição causal definitiva a plugin.

### 7.4 Classificação
- **CONFIRMADO:** predominância de `SERVER_TICK_SPIKE` no conjunto observado.
- **CONFIRMADO:** ausência de captura cliente inviabiliza fechamento causal completo.
- **DESCARTADO:** imputação automática de culpa ao plugin nesta MR12.

### 7.5 Correção mínima segura
- Serializar no JSON final os contadores de `RoundStartTransitionSpikes` e incluir `delta_from_round_start_ticks` por janela no resumo consolidado.

### 7.6 Risco de regressão
- Baixo (telemetria). Nenhuma alteração de lógica de jogo.

### 7.7 Testes necessários
- Reexecução com captura cliente ativa + marcação de janelas para confirmar correlação server/client no mesmo intervalo.

---

## 8) ECON — causa do downgrade pós-compra

### 8.1 Evidência runtime
`economy_audit_20261230_132238.json`:
- `post_buy_downgrades_count=1`.
- Registro com downgrade:
  - `RoundNumber=14`, `Team=TR`
  - `PreBuyIntent=FULL_ECO`
  - `FinalBuyState=LIGHT_BUY`
  - `PrimaryWeaponCount=0`
  - utilitárias (`Smoke/Flash/Molotov/HE`) = `0/0/0/0`
  - `UtilityValue=0`
  - `PostBuyDowngradeReason=PostBuyDowngrade(smokes=0/2,flashes=0/1,weapons=0/3,readiness=NON_FULL_BUY)`
  - `OriginalTacticId=TR_SPLIT_A_MID_TO_CONNECTOR` -> `PostBuyTacticId=TR_EXEC_B_APARTMENTS_RUSH`.

### 8.2 Evidência de código
- Classificação de readiness não-full-buy quando utilitário/armas insuficientes:
  - `EconomyManager.cs:1345-1350` (`NON_FULL_BUY`).
- Regras de classificação de buy-state pós-compra em `EconomyManager.cs:1353-1440`.

### 8.3 Cadeia causal
Intenção pré-buy `FULL_ECO` + snapshot pós-freeze sem compra efetiva (armas/util=0) => readiness `NON_FULL_BUY` => recálculo de estado final para `LIGHT_BUY` e downgrade de plano.

### 8.4 Classificação
- **CONFIRMADO:** causa e round do único downgrade.
- **DESCARTADO:** fenômeno recorrente (foi `1/36` snapshots de round-side).

### 8.5 Correção mínima segura
- Logar explicitamente “por que não comprou” no tick final de buytime (dinheiro, disponibilidade, bloqueio, morte, zona, etc.) para diferenciar “eco intencional” de “eco por falha operacional”.

### 8.6 Risco de regressão
- Baixo para telemetria; médio se alterar heurística de classificação sem baseline.

### 8.7 Testes necessários
- Cenários TR com `FULL_ECO` intencional e com compra parcial; validar classificação e transição de tática esperada.

---

## 9) OBS — reconciliação da telemetria INTENT

### 9.1 Evidência runtime
`forensic_audit_report.json -> regressions.obs01`:
- `total=137556`
- `intent_nonempty=137556` (100% = `137556/137556`)
- `by_stage`:
  - `DECISION=126`
  - `INTENT=134760`
  - `AUTHORITY=2554`
  - `PHYSICAL_ACTION=28`
  - `RESULT=88`

### 9.2 Evidência de código
- Hooks de gravação de trilha:
  - INTENT em `CsBotManagerPlugin.cs:1204-1216`
  - AUTHORITY em `CsBotManagerPlugin.cs:1229-1240`
  - Utility stage mapping em `CsBotManagerPlugin.cs:1242-1258`.

### 9.3 Cadeia causal
Pipeline de rastreabilidade está ativo e emitindo INTENT/AUTHORITY/RESULT no estado atual.

### 9.4 Classificação
- **CONFIRMADO:** alegação histórica de “ausência de INTENT” não se sustenta no estado atual MR12.
- **DESCARTADO:** hipótese de telemetria INTENT desativada nesta execução.

### 9.5 Correção mínima segura
- Padronizar KPI de completude por estágio no relatório canônico para evitar retorno de narrativa histórica desatualizada.

### 9.6 Risco de regressão
- Baixo (relato/telemetria).

### 9.7 Testes necessários
- Check automatizado de completude mínima por estágio (`INTENT`, `AUTHORITY`, `RESULT`) por round.

---

## 10) Causas compartilhadas (transversais)

1. **Fail-closed conservador em segurança/continuidade** (bom para integridade, caro para taxa de sucesso):
   - aparece em MOV-01/TR-02/UTL.
2. **Observabilidade agregada incompleta em pontos críticos**:
   - CT WINDOW_CONTROL (`facing/held=0`), PERF com captura cliente ausente.
3. **Centralização de autoridade parcialmente aderida**:
   - contrato existe e funciona em boa parte, mas há writers diretos residuais (AUTH).
4. **Dependência de relatórios consolidados quando JSONL bruto não está presente localmente**:
   - `artifacts_manifest.json` lista artefatos JSONL (com hash), mas vários não constam fisicamente na pasta local auditada, limitando reprocessamento de grão fino nesta sessão.

---

## 11) Limitações de observabilidade (declaradas)

- `artifacts_manifest.json` lista, por exemplo, `positioning_v4_tick_trace_match_20261230_125757.jsonl` e `positioning_v4_full_route_events_match_20261230_125757.jsonl`, mas esses arquivos não estavam presentes no diretório local auditado nesta sessão (somente os resumos/forense consolidados).
- Consequência: reconstrução de cadeia causal por tick foi feita com base em resumos forenses + relatório consolidado, não com reprocessamento completo dos JSONL originais.

---

## 12) Veredito final

O diagnóstico é **suficientemente preciso para correção seletiva** sem patch especulativo:
- **Corrigir primeiro**: observabilidade (CT window/perf), hardening de autoridade (wrappers centrais), e telemetria causal pré-esgotamento MOV.
- **Não fazer**: relaxar budgets/thresholds para “passar” métricas, pois isso mascara causa-raiz e viola invariantes de segurança.

**Status por frente:**
- `MOV-01`: **CONFIRMADO** (causa final = budget exhausted) com detalhe local limitado sem JSONL bruto.
- `TR-02`: **CONFIRMADO** (11 cancelamentos reconstruídos; 4 técnicos, 7 legítimos).
- `AUTH`: **CONFIRMADO** (desvios de autoridade no código), sem conflito orgânico dominante nesta MR12.
- `CT-01`: **CONFIRMADO** (execução CT ok) + **lacuna de métricas WINDOW_CONTROL**.
- `UTL-01/02`: **CONFIRMADO** (bloqueio conservador predominante; 0 detonações de flash).
- `PERF-10`: **INSUFFICIENT_EVIDENCE** para atribuição final sem captura cliente.
- `ECON`: **CONFIRMADO** (único downgrade localizado e explicado).
- `OBS`: **CONFIRMADO** (INTENT presente em escala massiva no estado atual).
