# CsBot — Relatório Canônico de Governança, Contratos e Especialização de Agentes

- **Data:** `2026-12-28`
- **Modo de execução:** `AUDITORIA ARQUITETURAL + DOCUMENTAÇÃO` (**SEM ALTERAÇÕES FUNCIONAIS** em `src/`, `tests/`, `MapProfiles/*.json`, `*.onnx` ou binários)
- **Tier de Risco:** `Tier 1` (`default_subagents = 0`; validado deterministicamente por script local — Regras `07`, `10` e `13`)
- **Rótulo de revisão:** `AGENT_REVIEWED`
- **Chancela humana:** `APPROVED_BY_USER = FALSE` | `HUMAN_HOMOLOGATED = NENHUM`
- **Veredito canônico:** `GOVERNANCE_READY`
- **Baseline de runtime preservado intacto:**
  - `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5541888` bytes, SHA-256 `6185197512eb117b802300e12c8342edd5f4a64a4e7dc4be056d4f2ff1472c36` (`DEPLOY_PARITY = True`)
  - Artefatos protegidos: `20/20` intactos; servidores dedicados em execução: `0`; subagentes ativos: `0`.

---

## 1. Estrutura Criada e Atualizada

A estrutura foi desenhada em conformidade nativa com o mecanismo de descoberta do Google Antigravity (`AGENTS.md` carregado automaticamente como `always_on`; regras `.agents/rules/01..16*.md`, hooks `.agents/hooks/*` e skills `.agents/skills/*` preservados sem duplicação; documentação arquitetural e de especialização carregada sob demanda sob `docs/`):

| Artefato (Caminho Relativo) | Ação | Função na Governança |
|---|---|---|
| `AGENTS.md` | Atualizado (`v1.3.0-architecture-governance`) | Regras globais permanentes + seção `00-csbot-engineering-invariants` + ponteiros sob demanda, preservando 100% das 16 regras lean (`01..16`). |
| `docs/architecture/CONTRACTS.md` | Criado | Contratos reais (`CURRENT_CONTRACT`) vs desejados (`PROPOSED_CONTRACT`) dos 11 subsistemas críticos do CsBot. |
| `docs/architecture/SYSTEM_MAP.md` | Criado | Mapa de componentes, responsabilidades, dependências, acoplamentos de alto blast radius e os 5 fluxos críticos em Mermaid. |
| `docs/quality/VALIDATION_GATES.md` | Criado | Gates obrigatórios `A..G`, regra anti-ilusão (com contraprovas reais) e matriz de testes por classe de comportamento (`C1..C5`). |
| `docs/quality/CHECKPOINT_PROTOCOL.md` | Criado | Separação de contexto em 4 camadas, 9 campos obrigatórios de checkpoint e schema `csbot_checkpoint_v1`. |
| `docs/agents/CENTRAL_INTEGRATOR.md` | Criado | Definição do papel do Integrador Central, investigação paralela *read-only*, proibição de edições concorrentes e bloqueio de auto-aprovação. |
| `docs/agents/NAVIGATION.md` | Criado | Manual do especialista de Navegação (`NavMesh`, `Steering`, `PortalTraversal`, `Recovery`, `MLMOVE`, `MovementArbitrator`). |
| `docs/agents/TACTICS.md` | Criado | Manual do especialista de Tática (`IGL`, `PositioningV4` CT/TR, `Continuity`, `Pacing`, `Pivot`, Humano, `C4`). |
| `docs/agents/COMBAT.md` | Criado | Manual do especialista de Combate (`CombatAdapter`, `ProDuelAndPreAimController`, `PerceptionAndIntelService`, `BotWeaponAuthorityGate`). |
| `docs/agents/UTILITIES.md` | Criado | Manual do especialista de Utilitárias (`UtilityLineupTaskCoordinator`, `DeterministicUtilityThrowCoordinator`, `FlashSafetyPolicy`). |
| `CsBot_Master_Issues_Tracker.md` | Atualizado (preservativo) | Consolidação dos 13 resíduos ativos (`TR-01..03`, `MOV-01`, `OBS-01`, `QA-01..03`, `CT-01`, `UTL-01..03`, `ARC-01`) mantendo 100% do histórico anterior. |
| `CsBot_Governanca_Agentes_Arquitetura.md` | Criado | Relatório canônico único desta missão (`10` seções obrigatórias + propostas das próximas 2 investigações). |

---

## 2. Regras Globais (`AGENTS.md`)

O arquivo `AGENTS.md` foi mantido enxuto e compatível com o carregamento automático `always_on` do Antigravity, sem duplicar `.agents/rules/01..16*.md`. A nova seção `00-csbot-engineering-invariants` codifica de forma permanente todas as regras de engenharia do CsBot:
- Preservação de `BotController v0.7.1`, `MLMOVE` (`16 Hz`), `PositioningV4` (CT/TR), `MovementArbitrator` e `FlashSafetyPolicy`, sem controladores paralelos.
- Respeito estrito às autoridades de movimento/olhar (`MovementArbitrator`), arma (`BotWeaponAuthorityGate`), memória nativa `unsafe` (`UnsafeCcsBotMemoryBridge`) e ownership (`SlotOwnershipLeaseView`).
- Proibição absoluta de conhecimento privilegiado sobre inimigos (`PerceptionAndIntelService` / overload 8-args).
- Proteção de binários nativos (`BotController*.dll`, `BotAimImprover.dll`, `server.dll`, `mlmove_de_mirage.onnx` — Regra `06`).
- Proibição de mascarar defeitos aumentando thresholds ou recovery budgets (`1/2/38/64`), usando teleporte ou relaxando segurança.
- Proibição de hardcodes de `de_mirage` em regras globais (`MAP-01..07`).
- Exigência de causa-raiz, equivalência, regressão por classe de comportamento, separação entre teste controlado e validação orgânica, preservação de resíduos e proibição de homologação humana automática (`05` e `08`).

---

## 3. Contratos Documentados (`docs/architecture/CONTRACTS.md`)

Todos os 11 subsistemas exigidos foram auditados diretamente no código-fonte (`src/CsBotManager/`) e documentados com **produtores, consumidores, prioridades, ownership, preempções, transições e invariantes**, separando explicitamente **`CURRENT_CONTRACT`** (ativo hoje em C#) de **`PROPOSED_CONTRACT`** (lacunas ainda não implementadas):
1. `PositioningV4 TR e CT` (`PositioningV4TacticalContinuityEvaluator` + constantes reais `48/256/224/3/1.25f/450f/900f/500f`; `PositioningV4TeamExecutionLifecycle`; `EvaluateIglCtPlanCompatibilityForV4`).
2. `MLMOVE` (`MicroMoveEngine`: `10` players, `18` features, `3` horizons, `97` ações, `16 Hz`, prioridade `MicroMove = 8`).
3. `MovementArbitrator` (9 níveis `RoundLifecycle=1 .. TacticalNavigation=9`, janela `Collecting -> Resolved -> Applied`, `AntiFlashLookOverride`, merge `ImmediateThreatLookOnly` + `CounterStrafe`).
4. `MovementAuthorityIsolation` e `INativeBotMemoryBridge` (`UnsafeCcsBotMemoryBridge` isolando 21 offsets `0x218..0x4f00` e `NativeLocomotionSlotStateStore`).
5. `BotWeaponAuthorityGate` (separação `CanExternalWriterModify` read-only vs `TryAuthorizeWrite`, `isCombatEmergency > IsUtilityThrowOrBrakeLocked > V4 TR/CT`).
6. `SlotOwnershipLeaseView` (projeção `BombObjective > UtilityThrow > PositioningV4Tr/Ct > OpeningCanary > UtilityTask > LegacyNav`, sem segundo gerenciador paralelo).
7. `IGL e Planejamento Tático` (`TacticalUtilityIglEngine`, `TeamPlanStore`, `FormationSeatAllocator`, `TAC-05`, isolamento estrito CT vs TR).
8. `Utility AI` (`UtilityLineupTaskCoordinator`, `DeterministicUtilityThrowCoordinator`, `FlashSafetyPolicy` `0.75s`, `FLASH_THROWER_EXPOSED_OPEN_LOS`, HE wall check `140u`/`-14°`).
9. `CombatAdapter` (`CombatThreatDetector` 8-args, `ProDuelAndPreAimController` `M1..M4`, `PerceptionAndIntelService`, `BotAimImprover.dll`).
10. `Objetivos / C4` (`SiteClearAndPlantController`, `CtRetakeAndDefuseBrain`, `pawn.InBombZone`, `IsStopping=false`, `IN_USE`).
11. `NavMesh e Recovery` (`NavMeshGraph` `6.381` arestas cacheadas, `NavGraphFileLocator`, budgets congelados `1/2/38/64`, comportamento fail-closed).

---

## 4. Especializações de Agentes (`docs/agents/*.md`)

Foram criados 4 manuais operacionais especializados, cada um com exatamente as 9 seções obrigatórias (responsabilidades, arquivos/componentes, contratos compartilhados, invariantes, escopo de investigação, fronteiras de edição proibida isoladamente, testes obrigatórios por classe, evidências exigidas e critérios de conclusão):
- **`docs/agents/NAVIGATION.md`** — `NavMesh`, `CorridorSteering`, `PortalTraversal`, `StuckAndRecovery`, `MLMOVE`, `MovementArbitrator` e ponte nativa (`MOV-01`, classe `C1`).
- **`docs/agents/TACTICS.md`** — `IGL`, `PositioningV4` CT/TR, `Continuity`, `Pacing`, `Pivot`, coordenação humana e objetivos `C4` (`TR-01..03`, `CT-01`, classes `C2/C3/C5`).
- **`docs/agents/COMBAT.md`** — `CombatAdapter`, `ProDuelAndPreAimController`, `PerceptionAndIntelService`, `BotWeaponAuthorityGate` e integridade de `BotAimImprover.dll` (classe `C5` + combate).
- **`docs/agents/UTILITIES.md`** — `UtilityLineupTaskCoordinator`, `DeterministicUtilityThrowCoordinator`, `FlashSafetyPolicy`, lineups/balística (`UTL-01..03`, `QA-01`, classe `C4`).

---

## 5. Integrador Central (`docs/agents/CENTRAL_INTEGRATOR.md`)

- Exercido nativamente pelo **agente principal** (depth `0`), sem criar agentes permanentes desnecessários e respeitando `07-independent-validation`, `09-subagent-role-isolation`, `10-single-agent-first` e `11-no-nested-subagents`.
- Permite investigações paralelas **estritamente *read-only*** quando um defeito cruza domínios (ex.: `TR-02`).
- Proíbe edições concorrentes sobre o mesmo arquivo e exige revisão integrada centralizada para todos os arquivos de alto blast radius (`CsBotManagerPlugin.cs`, `MovementArbitrator.cs`, `MovementAuthorityIsolation.cs`, `BotWeaponAuthorityGate.cs`, `SlotOwnershipLeaseView.cs`, `BotLocomotionDriver.cs`, `PerceptionAndIntelService.cs`, `PositioningV4*PlannerAndCoordinator.cs`).
- Impede qualquer especialista de declarar sucesso local ignorando regressões cruzadas ou conversão real em partida MR12.

---

## 6. Gates de Validação (`docs/quality/VALIDATION_GATES.md`)

Foram formalizados os 7 gates obrigatórios: **`GATE A — CAUSA-RAIZ`**, **`GATE B — CONTRATO`**, **`GATE C — EQUIVALÊNCIA`**, **`GATE D — TESTES (POR CLASSE)`**, **`GATE E — PARTIDA REAL (ORGÂNICA)`**, **`GATE F — REGRESSÃO`** e **`GATE G — TRACKER E CHECKPOINT`**.
- **Regra Anti-Ilusão explícita:** Proibido aprovar uma correção apenas porque a métrica principal melhorou, citando diretamente as duas contraprovas empíricas do projeto:
  1. `ENEMY_VISIBLE_INTERRUPTION` caiu `9/20 -> 0/17`, mas `PLAN_COMPLETED` caiu `6/20 -> 0/17` (`6` `TEAM_HOLD_TIMEOUT`, `6` `V4_RECOVERY_BUDGET_EXHAUSTED`).
  2. Zerar portais específicos (`611->693`, `743->783`, `783->789`, `757->981`, `960->962`, `1468->1496`) não impediu `6` novos esgotamentos em `723->722` (`5/6`) e `722->724` (`1/6`).
- **Matriz por Classe de Comportamento (`C1..C5`):** Exige cobertura de cenários generalizados e negativos no `GATE D`.

---

## 7. Estratégia de Checkpoints (`docs/quality/CHECKPOINT_PROTOCOL.md`)

Estabelecida a separação rigorosa em 4 camadas de contexto (`REGRAS PERMANENTES`, `CONTRATOS ARQUITETURAIS`, `ESTADO ATUAL DA EXECUÇÃO` e `HISTÓRICO DE PROBLEMAS`) com protocolo anti-bloat para retomadas de sessão e schema padronizado (`csbot_checkpoint_v1`) exigindo todos os 9 campos obrigatórios (`baseline_and_hashes`, `mission_objective`, `changes_made`, `architectural_decisions`, `tests_executed`, `evidence`, `problems_found`, `pending_items`, `next_action`).

---

## 8. Problemas e Riscos Encontrados na Auditoria

1. **`OBS-01` — `graphify-out/` defasado (`2026-12-22`, commit `b629cdc5`):** O grafo de conhecimento atual não contém os artefatos introduzidos nas Ondas 1–5 e no Fechamento Pós-Onda 5 (`PositioningV4TacticalContinuity.cs`, `UnsafeCcsBotMemoryBridge`, `BotWeaponAuthorityGate`, `SlotOwnershipLeaseView`, `Domain/Models/*`). Toda a documentação desta missão foi ancorada diretamente no código-fonte vigente, e a defasagem ficou registrada em `SYSTEM_MAP.md` e em `OBS-01` no tracker.
2. **Desconexão entre métrica local e conclusão real (`TR-02`):** A continuidade tática TR eliminou o aborto coletivo imediato, mas `TemporaryTeamHold` (`MaxTeamHoldTicks=224`) combinado com recuperações esgotadas levou `PLAN_COMPLETED` a `0/17` na MR12 real.
3. **Ciclo de retorno ao obstáculo pós-recovery (`MOV-01`):** Correções por portal individual não atacam o acoplamento entre a saída do recovery e o próximo tick do `CorridorSteering`/`PortalTraversal`, permitindo recorrência do mesmo mecanismo em outros portais (`723->722`, `722->724`).
4. **Dívida de harnesses (`QA-01`, `QA-02`, `QA-03`):** `W4F4` seleciona o portador da C4 e `PW5_NAV_960_962_SANDWICH` instancia entidades a `29.5u < 32.0u`; além disso, falta institucionalizar testes por classe (`C1..C5`).
5. **Classes de alto blast radius remanescentes (`ARC-01` / `ARQ-02`):** `CsBotManagerPlugin.cs` (`10.568` LOC), `BotLocomotionDriver.cs` (`4.643` LOC) e `UtilityLineupTaskCoordinator.cs` (`3.688` LOC) continuam sendo pontos de alto acoplamento e exigem passagem obrigatória pelo Integrador Central.

---

## 9. Tracker Atualizado (`CsBot_Master_Issues_Tracker.md`)

- **100% do histórico anterior preservado:** Os 19 Pontos Mestres, a tabela completa da Auditoria (`AUTH-*`, `MAP-*`, `TAC-*`, `MOV-01`, `PERF-*`, `LAT-01`, `ARQ-*`, `MOD-*`), e todas as atualizações das Ondas 1–5 e Pós-Onda 5 permaneceram intactos.
- **13 resíduos ativos consolidados com status honesto:** `TR-01`, `TR-02`, `TR-03`, `MOV-01`, `OBS-01`, `QA-01`, `QA-02`, `QA-03`, `CT-01`, `UTL-01`, `UTL-02`, `UTL-03`, `ARC-01`. Nenhum item funcional foi promovido a resolvido por mera existência de implementação.

---

## 10. Próximas Investigações Recomendadas *(Propostas — NÃO Implementadas Nesta Missão)*

Conforme `08-no-automatic-phase-advance`, nenhuma alteração funcional foi iniciada. Recomenda-se autorização do usuário para atacar sequencialmente (ou investigar em paralelo *read-only* sob o Integrador Central) os dois bloqueadores funcionais mais relevantes:

### Proposta A — Investigação `MOV-01`: Recovery e Steering Retornando ao Mesmo Obstáculo
- **Especialista líder:** `NAVIGATION` (`docs/agents/NAVIGATION.md`) sob revisão do **Integrador Central**.
- **Hipótese causal a verificar (`GATE A`):** Reconstruir tick a tick os 6 eventos de `V4_RECOVERY_BUDGET_EXHAUSTED` (`5/6` em `723->722` `[1190.9, 119.9, -163.9]` e `1/6` em `722->724` `[1232, 141.3, -166.6]`) e o `STUCK_INSIDE_NARROW_CHOKE_CANCEL_FAIL_CLOSED` (`1139->1219`), verificando exatamente o que `PositioningV4CorridorSteeringController` e `PositioningV4CertifiedPortalTraversalController` publicam nos `1..16` ticks imediatamente após a conclusão de um recovery `_P1`/desvio lateral.
- **Objetivo arquitetural (`PROPOSED_CONTRACT`):** Introduzir persistência/memória temporária de sub-alvo desviado após recovery (por classe geométrica geral — quina, choke estreito, *sandwich* — sem hardcodes de Mirage e preservando rigorosamente `MaxRecoveriesPerPhase=1`, `MaxRecoveriesGlobal=2`, `MaxBodyBlockYieldTicks=38`, `StuckContinuousTicksThreshold=64`).
- **Escopo QA associado:** Corrigir espaçamento do harness `PW5_NAV_960_962_SANDWICH` (`QA-02`) e criar suíte da Classe `C1` (`GATE D`).
- **Critério de saída (`GATE E`):** Redução comprovada de `V4_RECOVERY_BUDGET_EXHAUSTED` global em MR12 real sem transferência para novos portais e sem regressão de `MLMOVE`/`OnTick P99`.

### Proposta B — Investigação `TR-02`: Continuidade Tática Implementada, mas Planos V4 `0/17` Concluídos
- **Especialistas em investigação paralela *read-only*:** `TACTICS` (líder) + `COMBAT` (sinais de percepção/oscilação) + `NAVIGATION` (interseção com `V4_RECOVERY_BUDGET_EXHAUSTED`), consolidados pelo **Integrador Central**.
- **Hipótese causal a verificar (`GATE A`):** Auditar os 17 planos TR V4 da MR12 `match_20261228_023743` distinguindo: (i) os `6/17` que expiraram em `TEAM_HOLD_TIMEOUT` (`MaxTeamHoldTicks=224`) — por que a equipe não retomou nem adaptou antes do timeout; (ii) os `6/17` cancelados por `V4_RECOVERY_BUDGET_EXHAUSTED` (acoplamento com `MOV-01`); (iii) os `3` que retomaram pós-combate mas não atingiram `PLAN_COMPLETED`; e (iv) a qualidade do handoff V4→V3 em `MULTI_ENEMY_CONFIRMED_REPLAN` (`2/17`) e `PREEMPTION_OSCILLATION_LIMIT` (`1/17`).
- **Objetivo arquitetural (`PROPOSED_CONTRACT`):** Definir transição ativa de saída de `TemporaryTeamHold` (retomada coordenada, avanço com trade ou `AdaptOrReplan` produtivo) sem criar máquina de estados paralela e sem prejudicar a preempção imediata de combate (`JustSuspendedThisTick`).
- **Critério de saída (`GATE E`):** Melhora **simultânea** em MR12 real: manter `ENEMY_VISIBLE_INTERRUPTION` baixo **e** recuperar conversão efetiva (`PLAN_COMPLETED > 0`, redução de `TEAM_HOLD_TIMEOUT` e manutenção/melhora de plants e `TargetSaved`).

---

## Veredito Final da Missão

- **Veredito:** **`GOVERNANCE_READY`** *(auditoria determinística aprovada: `12/12` entregáveis presentes com tamanho > 0, `0` links quebrados nos novos documentos, `ABS_PATH_HITS = 0`, `RECENT_CODE_MUTATIONS = 0`, `DLL_PARITY = True` [`6185197512eb117b802300e12c8342edd5f4a64a4e7dc4be056d4f2ff1472c36`], `PROTECTED_INTACT = 20/20`, `RUNNING_CS2 = 0`, `0` subagentes ativos)*
- **Revisão:** `AGENT_REVIEWED`
- **Aprovação humana:** `APPROVED_BY_USER = FALSE` | `HUMAN_HOMOLOGATED = NENHUM`
- **Parada obrigatória (`08-no-automatic-phase-advance`):** Aguardando revisão e autorização expressa do usuário antes de iniciar a **Proposta A (`MOV-01`)** ou a **Proposta B (`TR-02`)**.
