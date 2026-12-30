# CsBot — Gates Obrigatórios de Validação (`VALIDATION_GATES.md`)

- **Versão:** `1.0.0`
- **Rótulo de revisão:** `AGENT_REVIEWED` (`APPROVED_BY_USER = FALSE`).
- **Finalidade:** Estabelecer critérios objetivos, reproduzíveis e anti-ilusão para aprovar qualquer correção funcional ou arquitetural no CsBot, evitando o ciclo recorrente de "melhorar um indicador local enquanto outro indicador crítico degrada ou falha semelhante reaparece em outro local".

---

## 1. Regra Anti-Ilusão (Proibição de Aprovação por Métrica Isolada)

**É estritamente proibido aprovar uma correção apenas porque a métrica que motivou a tarefa melhorou.**

### Contraprovas Reais Registradas no Projeto
1. **Continuidade Tática TR (Fechamento Pós-Onda 5, `match_20261228_023743`):**
   - A métrica-alvo original melhorou drasticamente: `ENEMY_VISIBLE_INTERRUPTION` caiu de `9/20` (`45.00%`) para `0/17` (`0.00%`), e `DAMAGE_INTERRUPTION` caiu de `1/20` para `0/17`, com `3` retomadas reais pós-combate.
   - **Porém**, `PLAN_COMPLETED` caiu de `6/20` (`30.00%`) para **`0/17` (`0.00%`)**, com `6/17` encerrando em `TEAM_HOLD_TIMEOUT` e `6/17` em `V4_RECOVERY_BUDGET_EXHAUSTED`.
   - **Lição obrigatória:** Eliminar o cancelamento imediato sem comprovar conversão efetiva até a conclusão do plano (`PLAN_COMPLETED` / execução real de objetivo) é **parcial (`PARTIAL`)**, nunca `PASS`.
2. **Navegação TR V4 / Portais (`MOV-01`, Ondas 4.2 → 4.3 → 4.4 → Pós-Onda 5):**
   - Corrigir portais específicos zerou recorrências nesses IDs exatos (`611->693`: `6/6`; `743->783`: `13/13`; `783->789`, `757->981`, `960->962`, `1468->1496`: `0` recorrências na MR12 Pós-Onda 5).
   - **Porém**, o mesmo padrão estrutural de falha emergiu em outros portais (`723->722` `5/6`, `722->724` `1/6`, `1139->1219` `1`).
   - **Lição obrigatória:** Corrigir um portal individual não comprova correção geral do mecanismo de steering/recovery. A validação exige testes por **CLASSE DE COMPORTAMENTO**, não apenas replay do caso único observado.

---

## 2. Definição dos 7 Gates Obrigatórios (`GATE A` .. `GATE G`)

| Gate | Nome | Pergunta que Responde | Evidência Mínima Obrigatória | Critério de Bloqueio (`FAIL`) |
|---|---|---|---|---|
| **GATE A** | **CAUSA-RAIZ** | O mecanismo causal foi reconstruído em código e telemetria antes da edição? | Cadeia causal documentada (tick/evento → decisão → writer → efeito físico), distinguindo sintoma de causa-raiz e identificando a **classe geral de falha**. | Patch por tentativa e erro, ajuste arbitrário de timeout/threshold, ou correção baseada apenas em hipótese não verificada. |
| **GATE B** | **CONTRATO** | A alteração preserva todos os contratos em `docs/architecture/CONTRACTS.md`? | Checagem explícita de: `MovementArbitrator` (1..9), `BotWeaponAuthorityGate`, `SlotOwnershipLeaseView`, `UnsafeCcsBotMemoryBridge`, `FlashSafetyPolicy`, `PerceptionAndIntelService` (zero info oculta), budgets congelados (`1/2/38/64`), zero hardcodes Mirage globais. | Qualquer novo controlador paralelo, escrita direta fora do árbitro, relaxamento de segurança/budget ou violação de isolamento multi-mapa. |
| **GATE C** | **EQUIVALÊNCIA** | O comportamento saudável fora do escopo da correção permaneceu funcionalmente equivalente? | Comparação explícita antes vs depois em: performance (`OnTick P99`, `MovementArbitrator P99`, `MLMOVE 16 Hz`, `0 NaN/Inf`), autoridade (`dual_owner=0`, `weap_sup=0`, `active_leases=0`), e sistemas vizinhos. | Regressão de latência de cauda sem justificativa, degradação de outro subsistema ou remoção silenciosa de inteligência anterior. |
| **GATE D** | **TESTES (POR CLASSE)** | A correção passa em testes unitários e cenários controlados cobrindo a **classe de comportamento**? | Build Release limpo (`0` erros), testes xUnit direcionados (incluindo casos de borda/negativos e generalização geométrica/tática) + suítes controladas CS2 pertinentes (`FUNCTIONAL_GAPS 24/24` + suíte da classe). | Testar apenas o ID/coordenada única que falhou originalmente; ignorar cenários negativos ou regressivos. |
| **GATE E** | **PARTIDA REAL (ORGÂNICA)** | O comportamento melhora de fato em partida competitiva MR12 não-scriptada? | Partida MR12 real com encerramento natural (`MATCH_COMPLETED_FLAG`), auditoria de métricas **primárias e secundárias** (ex.: tanto interrupções quanto `PLAN_COMPLETED`, tanto portais antigos quanto novos portais), `EXC=0`, `MLMOVE` íntegro. | Confundir `CONTROLLED_VALIDATED` com `ORGANIC_VALIDATED`; aprovar se a métrica principal melhora mas a métrica de conversão/resultado piora. |
| **GATE F** | **REGRESSÃO** | Todos os sistemas previamente aprovados (Ondas 1–5 e MelhoriasPro V1–V3) continuam íntegros? | Matriz de regressão cobrindo: CT V4, TR V4, C4 Plant/Defuse, Utilitárias/FlashSafety (`0` aliados cegados acima do limite, `0` dano HE amigo), `TAC-05` (`0` IDs duplicados), `MLMOVE`, `20/20` artefatos protegidos intactos e paridade SHA-256 local/servidor. | Qualquer quebra em sistema saudável anterior, mutação não autorizada de artefato protegido (Regra 06) ou `running_dedicated > 0` ao final. |
| **GATE G** | **TRACKER E CHECKPOINT** | O histórico, os resíduos e o checkpoint refletem honestamente o que foi provado e o que ficou aberto? | Atualização preservativa de `CsBot_Master_Issues_Tracker.md`, checkpoint persistente (`docs/quality/CHECKPOINT_PROTOCOL.md`), relatório único canônico com SHA-256 completo (64 hex), fórmulas `(N/D)`, `AGENT_REVIEWED` e `APPROVED_BY_USER = FALSE`. | Apagar histórico, promover item parcial para resolvido, omitir novos resíduos descobertos ou avançar de fase automaticamente (Regra 08). |

---

## 3. Matriz de Testes por Classe de Comportamento (Obrigatório no `GATE D`)

Ao corrigir um defeito, o conjunto de testes **deve** cobrir a classe inteira de comportamento, nunca apenas a ocorrência única:

| Classe de Comportamento | Exemplos de Ocorrências | Casos Mínimos Obrigatórios da Classe |
|---|---|---|
| **C1 — Geometria / Quina / Recuo e Realinhamento (`MOV-01`)** | `960->962`, `723->722`, `722->724`, `1139->1219` | (1) Quina simples; (2) Quina + aliado atrás (*sandwich*); (3) Degrau/mudança de Z; (4) Choke estreito com desvio lateral e verificação de que o tick pós-recovery **não** retorna ao mesmo obstáculo; (5) Portal saudável sem falso positivo de recovery. |
| **C2 — Continuidade Tática TR (`TR-01`, `TR-02`, `TR-03`)** | Contato isolado, `TeamHold`, multi-inimigo, morte de entry | (1) Preempção local + retomada limpa até `PLAN_COMPLETED`; (2) `TeamHold` resolvido sem expirar inutilmente em `TEAM_HOLD_TIMEOUT`; (3) Multi-inimigo confirmado → `AdaptOrReplan` com handoff útil para objetivo/C4; (4) Limite de oscilação sem loop infinito; (5) Inimigo fora da visão/áudio legítimo não dispara interrupção. |
| **C3 — Disciplina e Rotação CT (`CT-01`)** | `WINDOW`, `MID_CONTROL`, `B_ANCHOR`, `Eco Stack`, bomba plantada | (1) Chegada e permanência nos spots (`<=72u`); (2) Deferência ao IGL em `Eco Stack`/`1-3-1`/`Cheese`; (3) Rotação autorizada por pressão exclusiva (`>=1` vivo mantido); (4) Preempção imediata em `OnBombPlanted`; (5) Time com jogador humano em A/Mid/B (`T1`/`T2`). |
| **C4 — Utilitárias Seguras e Orgânicas (`UTL-01..03`)** | Pop-flash, `AntiFlashTurnAway`, HE contextual, `StandSpot` exposto | (1) Aliado na frente → bloqueio `FlashSafetyPolicy`; (2) Lançador exposto em LOS aberta → bloqueio `FLASH_THROWER_EXPOSED_OPEN_LOS`; (3) Lançamento seguro → giro `AntiFlashTurnAway` eficaz sem cegar aliados; (4) Parede frontal em HE → fallback `-14°` ou bloqueio *fail-closed*; (5) Contato inimigo durante preparo → cancelamento imediato + arma primária. |
| **C5 — Autoridade, Combate e Objetivos (`AUTH-*`, C4)** | Defuse sob pressão, plant `InBombZone`, escrita de arma concorrente | (1) Fora de `InBombZone` a `<120u` não cai em `HoldStop`; (2) Defuse mantém `IN_USE` e `IsStopping=false`; (3) Emergência de combate preempta lease V4 via `BotWeaponAuthorityGate`; (4) `0` dual-ownership e `0` leases órfãos após morte/bomba/fim de round. |

---

## 4. Tabela de Vereditos Canônicos

- **`PASS` (ou `<FASE>_AUTOMATED_PASS`):** Gates `A..G` 100% atendidos, inclusive melhora comprovada em partida real (`GATE E`) sem regressão cruzada (`GATE F`). **Ainda requer revisão humana para `APPROVED_BY_USER`.**
- **`PARTIAL` / `CONDITIONAL`:** Implementação correta e testes controlados passam, mas conversão orgânica (`GATE E`) é incompleta ou surgiram novos resíduos mensuráveis (ex.: `FUNCTIONAL_TR_V4_PARTIAL`).
- **`FAIL` / `BLOCKED`:** Violação de qualquer invariante (`GATE B`), regressão funcional/performance (`GATE C`/`F`), falha de integridade de evidência ou aprovação sem prova causal.

> **Regra de Parada (`08-no-automatic-phase-advance`):** Todo veredito encerra a fase atual e exige aprovação explícita do usuário humano antes de iniciar a fase seguinte.
