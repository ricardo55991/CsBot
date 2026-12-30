# CsBot — Auditoria Técnica, Arquitetural e Funcional Profunda

- **Data:** 2026-12-30
- **Escopo:** Auditoria read-only de TODO o CsBot (arquitetura, código e evidências), sem alterações de código, sem execução de partidas e sem implementação de correções.
- **Referências mandatórias utilizadas:** `AGENTS.md`, `docs/architecture/CONTRACTS.md`, `docs/architecture/SYSTEM_MAP.md`, `docs/quality/VALIDATION_GATES.md`, `CsBot_Master_Issues_Tracker.md` e artefatos canônicos apontados pelo tracker.

---

## 1) Método de auditoria e critérios de classificação

### 1.1 Critério de evidência
Classificação dos achados:
- **CONFIRMADO:** defeito demonstrável por evidência direta em código e/ou por evidência runtime já registrada no tracker/artefatos canônicos.
- **HIPÓTESE:** indício técnico forte, porém sem prova runtime conclusiva no material disponível.
- **LIMITAÇÃO DE OBSERVABILIDADE:** risco real de diagnóstico incompleto por lacuna de instrumentação/captura.

### 1.2 Escala de severidade
- **P0:** crítico imediato (quebra catastrófica, corrupção grave de autoridade/integridade, risco operacional severo).
- **P1:** alto impacto funcional/arquitetural com efeito real no gameplay.
- **P2:** impacto moderado/relevante, com degradadores de consistência, rastreabilidade ou generalização.
- **P3:** baixo impacto (higiene arquitetural/organizacional), mas com dívida técnica acumulativa.

### 1.3 Invariantes de governança usados como régua
- Autoridade única de movimento/olhar e arma (`AGENTS.md:12`).
- Proibição de hardcodes globais de Mirage (`AGENTS.md:16`).
- Budgets congelados de recovery e anti-máscara de defeito (`AGENTS.md:15`).

---

## 2) Resumo executivo (priorizado por risco)

## P0
**Nenhum defeito P0 confirmado** no material auditado.

## P1 (confirmados)
1. **AUTH-LOOK-001** — Escritas diretas de `LookAtSpot` fora do `MovementArbitrator` (violação de autoridade de olhar).
2. **AUTH-WEAPON-002** — Troca de arma por `ForceEquipBestFirearm` sem gate explícito `BotWeaponAuthorityGate` (bypass potencial de `AUTH-03`).
3. **MAP-GLOBAL-003** — Acoplamento estrutural ainda forte a `de_mirage` e paths absolutos em componentes de produção (violação parcial de `MAP-01..07`).
4. **TR-CONTINUITY-004** — Residual orgânico de continuidade TR (`TR-02`) permanece parcial no último checkpoint pré-homologação.
5. **MOV-CLASS-005** — `MOV-01` permanece parcialmente resolvido em classe geral (fechamentos locais + resíduos em outros portais).

## P2 (confirmados / observabilidade)
6. **UTIL-SAFETY-006** — `StandSpotSafetyEvaluator` aprova em fail-open quando checker de oclusão está indisponível.
7. **OBS-PERF10-007** — Lacuna de observabilidade em `PERF-10` (`CLIENT_CAPTURE_UNAVAILABLE`) impede fechamento causal completo.
8. **CT-WINDOW-008** — CT com ressalva orgânica: `WINDOW_CONTROL` sem sustentação/facing consistente no ciclo integrado.
9. **ECON-009** — Economia ainda parcial (`post_buy_downgrades_count = 1`) no último relatório orgânico.
10. **OBS-INTENT-010** — Lacuna de trilha semântica (`stage == INTENT` dedicado) permanece parcial em trilhas de decisão.

## P2 (hipóteses técnicas)
11. **CONC-FREEZE-011** — Risco de inconsistência temporal por gating global `IsFreezeTimeActive` entre fluxos heterogêneos.
12. **AUTH-STOP-012** — Escritas distribuídas de `IsStopping` fora de um único ponto de autoridade aumentam risco de disputa de estado.

## P3
13. **ARC-NAMING-013** — Residual arquitetural/cosmético (`ARC-02`) confirmado como dívida organizacional.

---

## 3) Achados detalhados (P1 → P3)

## [P1][CONFIRMADO] AUTH-LOOK-001 — Bypass de autoridade de olhar

- **Arquivos / métodos / linhas**
  - `src/CsBotManager/CsBotManagerPlugin.cs:1477`–`1483` (`OnContextualFlashWarning` escreve `mb.LookAtSpot*`).
  - `src/CsBotManager/MovementAuthorityIsolation.cs:1023`–`1029` (escreve `bot.LookAtSpot*` diretamente).
  - `src/CsBotManager/PositioningV4/CtFullTeam/CsBotManagerPlugin.PositioningV4CtFullTeam.cs:626`–`631` (escreve `pawn.Bot.LookAtSpot*`).
  - Contrato violado: `docs/architecture/CONTRACTS.md:97`–`103` e invariante `AGENTS.md:12`.

- **Evidência concreta**
  - Existem múltiplos writers diretos de `LookAtSpot` fora do `MovementArbitrator`, apesar de o contrato exigir canal único de autoridade para olhar.

- **Causa-raiz**
  - Evolução incremental de subsistemas (CT V4, utility, isolamento nativo) que manteve “writes de conveniência” locais para reação rápida.

- **Impacto real no gameplay**
  - Risco de competição entre orientações de mira/olhar no mesmo tick, comportamento não determinístico de foco e redução da rastreabilidade causal.

- **Relação com outros defeitos**
  - Amplifica `TR-CONTINUITY-004` e `CT-WINDOW-008` ao introduzir interferência entre intenção tática e reação local.

- **Correção recomendada**
  - Encapsular toda escrita de olhar em intents arbitradas (`MovementArbitrator`), removendo writes diretos em Plugin/V4/Isolation.

- **Testes necessários**
  - Unitário: garantir “single-writer look authority” por tick.
  - Integração: cenários com anti-flash + pre-aim + hold defensivo simultâneos, verificando decisão única de `LookAtSpot`.
  - Regressão: validar `AUTH-02` em suíte controlada e MR12 orgânico.

---

## [P1][CONFIRMADO] AUTH-WEAPON-002 — Bypass potencial do gate de arma por `ForceEquipBestFirearm`

- **Arquivos / métodos / linhas**
  - `src/CsBotManager/BotLocomotionDriver.cs:4669`–`4712` (`ForceEquipBestFirearm` troca arma via `SwitchBotWeapon/slot1/slot2` sem `TryAuthorizeWrite`).
  - Chamadas distribuídas sem evidência local de gate prévio obrigatório, por exemplo:
    - `src/CsBotManager/CsBotManagerPlugin.cs:9373`, `:10722`
    - `src/CsBotManager/EconomyManager.cs:2242`, `:2300`
  - Contrato de gate: `src/CsBotManager/BotWeaponAuthorityGate.cs:64`–`121`; regra de autoridade: `AGENTS.md:12`.

- **Evidência concreta**
  - Método de equip não chama `BotWeaponAuthorityGate.TryAuthorizeWrite` internamente e é invocado por vários subsistemas.

- **Causa-raiz**
  - Dependência implícita de que “quem chama já autorizou”, sem contrato forte (hard guard) no próprio método crítico.

- **Impacto real no gameplay**
  - Risco de troca de arma concorrente em janelas sensíveis (V4 lease, utility brake/throw, objetivo/C4), gerando regressão intermitente difícil de reproduzir.

- **Relação com outros defeitos**
  - Conecta com `AUTH-LOOK-001` e `AUTH-STOP-012`: múltiplos writers distribuídos fora de ponto único de autoridade.

- **Correção recomendada**
  - Tornar `ForceEquipBestFirearm` seguro por contrato: exigir explicitamente autorização gate no método (ou receber token de autorização validável).

- **Testes necessários**
  - Unitário: falhar equip sem autorização explícita.
  - Integração: V4 + UtilityThrow lock + CombatEmergency simultâneos.
  - Regressão orgânica: auditoria `weap_sup`, `weap_auth`, `combat_emergencies_authorized` sem aumento de suppressions indevidas.

---

## [P1][CONFIRMADO] MAP-GLOBAL-003 — Acoplamento multi-mapa ainda incompleto

- **Arquivos / métodos / linhas (amostra representativa)**
  - `src/CsBotManager/CsBotManagerPlugin.cs:4769`–`4786` (pipeline condicionado a `de_mirage`, path absoluto `E:\CS2_AI_Server\...`).
  - `src/CsBotManager/SpotTestRunner.cs:647`–`660` (paths absolutos hardcoded).
  - `src/CsBotManager/MapProfileManager.cs:166` (fallback default `de_mirage`).
  - `src/CsBotManager/Domain/Maps/ISectorClassifier.cs:277`–`279`, `:301`–`307` (Mirage como default/fallback).
  - `src/CsBotManager/Domain/Maps/IMapUtilityTargetResolver.cs:117`–`119`, `:141`–`147` (Mirage como default/fallback).
  - Regra: `AGENTS.md:16`.

- **Evidência concreta**
  - Há avanços de modularização, mas persistem pontos de fallback global e caminhos absolutos ligados a Mirage.

- **Causa-raiz**
  - Estrangulamento arquitetural: migração parcial de legado Mirage-first para registries multi-mapa.

- **Impacto real no gameplay**
  - Risco de comportamento incorreto/silencioso fora de Mirage, com degradação de tática, utilitárias e classificação setorial.

- **Relação com outros defeitos**
  - Afeta `TR-CONTINUITY-004`, `MOV-CLASS-005`, `UTIL-SAFETY-006` quando expandir para novos mapas.

- **Correção recomendada**
  - Completar eliminação de defaults Mirage em regras globais; manter Mirage apenas onde explicitamente certificado e isolado por escopo.

- **Testes necessários**
  - Matriz multi-mapa por classe (`C1..C5`) com smoke tests de carga de perfil, setor, util target e nav graph.
  - Testes de fallback fail-closed em mapas sem resolver específico.

---

## [P1][CONFIRMADO] TR-CONTINUITY-004 — Continuidade TR ainda parcial no último orgânico

- **Evidência runtime (tracker mestre)**
  - `CsBot_Master_Issues_Tracker.md:727`: `TR-02` parcial (`7/18` concluídos; `11/18` cancelados).
  - `CsBot_Master_Issues_Tracker.md:266`: melhora estrutural vs histórico, mas ainda bloqueada por resíduos de navegação em cenários integrados.

- **Causa-raiz**
  - Dependência forte entre continuidade tática e robustez de navegação/recuperação em choke/portal.

- **Impacto real no gameplay**
  - Conversão ofensiva TR inconsistente (planos não chegam a conclusão com estabilidade).

- **Relação com outros defeitos**
  - Fortemente acoplado a `MOV-CLASS-005` e a disputas de autoridade (`AUTH-LOOK-001`, `AUTH-WEAPON-002`).

- **Correção recomendada**
  - Fechar classe de comportamento de retomada pós-preempção com critérios de conclusão por plano, não só por supressão de interrupções.

- **Testes necessários**
  - Classe C2 completa (preempção local, hold, replan, handoff, conclusão).
  - MR12 orgânico com métrica dupla: interrupções + `PLAN_COMPLETED`.

---

## [P1][CONFIRMADO] MOV-CLASS-005 — `MOV-01` parcial em classe geral (não totalmente generalizado)

- **Evidência runtime (tracker mestre)**
  - `CsBot_Master_Issues_Tracker.md:726`: `MOV-01` geral parcial (`3` `V4_RECOVERY_BUDGET_EXHAUSTED` no último pré-homologação).
  - `CsBot_Master_Issues_Tracker.md:725`: alguns alvos específicos passaram (`723->722/722->724`, `1139->1219`), mas classe global ainda não zerada.

- **Causa-raiz**
  - Correções por subclasse/localidade reduziram recorrências, mas ainda há transições geométricas onde o mecanismo geral de recuperação não garante progressão sustentável.

- **Impacto real no gameplay**
  - Abortos de plano e perda de conversão tática quando recovery esgota orçamento congelado.

- **Relação com outros defeitos**
  - Alimenta `TR-CONTINUITY-004` e distorce avaliação de utilidade ofensiva (tempo de janela tática).

- **Correção recomendada**
  - Consolidar correção por classe geométrica (não por portal ID) com validação orgânica cruzada.

- **Testes necessários**
  - Classe C1 completa (quinas, degrau/ΔZ, choke com aliado atrás, portal saudável sem falso positivo).
  - MR12 com distribuição de falhas por classe e não por ID isolado.

---

## [P2][CONFIRMADO] UTIL-SAFETY-006 — `StandSpotSafetyEvaluator` fail-open com checker indisponível

- **Arquivos / métodos / linhas**
  - `src/CsBotManager/Utility/StandSpotSafetyEvaluator.cs:56`–`65`.

- **Evidência concreta**
  - Se `KnownThreats` vazio **ou** `wallOcclusionChecker == null`, retorna `Approved = true` (`APPROVED_SAFE`).

- **Causa-raiz**
  - Política de degradação “permissiva” para não travar utilitárias quando sensores/checadores faltam.

- **Impacto real no gameplay**
  - Possível aprovação indevida de origem de lançamento sem prova de cobertura/oclusão.

- **Relação com outros defeitos**
  - Aumenta risco operacional de `UTL-01/02` em mapas/cenários com instrumentação parcial.

- **Correção recomendada**
  - Em contexto externo (não post-plant/retake/emergency), adotar fail-closed quando checker crítico indisponível.

- **Testes necessários**
  - Casos com checker nulo e ameaça conhecida: exigir `NOT_APPROVED` fora de contexto interno.
  - Regressão de `UTL-03` para preservar casos legítimos de `AllowedInternalContext`.

---

## [P2][LIMITAÇÃO DE OBSERVABILIDADE] OBS-PERF10-007 — Evidência insuficiente para causalidade final de `PERF-10`

- **Evidência runtime**
  - `CsBot_Master_Issues_Tracker.md:731`: `CLIENT_CAPTURE_UNAVAILABLE`, spike freeze `+63t`.

- **Causa-raiz**
  - Ausência de captura cliente+servidor sincronizada para a janela de transição.

- **Impacto real no gameplay**
  - Impede separar definitivamente origem de jitter (plugin vs engine vs cliente).

- **Relação com outros defeitos**
  - Pode mascarar/acentuar percepção de regressão em `TR-02`, `CT-01` e utilitárias.

- **Correção recomendada**
  - Completar coleta pareada (cliente/servidor), serializar `RoundStartTransitionSpikes` com correlação temporal.

- **Testes necessários**
  - Cenários repetidos de round-start com marcador temporal e janelas [-5s,+5s].

---

## [P2][CONFIRMADO] CT-WINDOW-008 — Ressalva em `WINDOW_CONTROL` (facing/hold)

- **Evidência runtime**
  - `CsBot_Master_Issues_Tracker.md:273`: CT validado organicamente, porém `WINDOW_CONTROL` com `facing_sector=0/18` e `held=0/18` em rodada integrada de referência.

- **Causa-raiz**
  - Pós-chegada/ancoragem sem sustentação de orientação esperada no setor de janela em parte das situações.

- **Impacto real no gameplay**
  - Reduz qualidade de negação de espaço e janela de resposta defensiva CT.

- **Relação com outros defeitos**
  - Pode ser agravado por disputas de `LookAtSpot` (`AUTH-LOOK-001`).

- **Correção recomendada**
  - Fortalecer contrato de watch-yaw/setor após chegada em `WINDOW_CONTROL` com checagem explícita por fase.

- **Testes necessários**
  - Casos controlados de chegada + hold + preempção + retorno com verificação de facing e dwell mínimo.

---

## [P2][CONFIRMADO] ECON-009 — Residual econômico orgânico

- **Evidência runtime**
  - `CsBot_Master_Issues_Tracker.md:730`: `post_buy_downgrades_count = 1`.

- **Causa-raiz**
  - Heurística coletiva de compra ainda admite ao menos um downgrade pós-buy no cenário final pré-homologação.

- **Impacto real no gameplay**
  - Potencial perda pontual de poder de fogo/utilidade na janela de execução.

- **Relação com outros defeitos**
  - Pode contribuir para menor conversão em `TR-02`.

- **Correção recomendada**
  - Auditoria causal do round/slot do downgrade para ajustar política de gasto por função e timing.

- **Testes necessários**
  - Replays controlados do mesmo estado econômico e validação MR12 com distribuição por role.

---

## [P2][CONFIRMADO] OBS-INTENT-010 — Lacuna de rastreio semântico em decisões

- **Evidência runtime**
  - `CsBot_Master_Issues_Tracker.md:269`: `DecisionTraceAuditLogger` funcional, porém estágio dedicado `INTENT` ainda parcial/ausente em parte da trilha histórica.

- **Causa-raiz**
  - Evolução gradual da instrumentação com cobertura desigual entre subsistemas.

- **Impacto real no gameplay**
  - Não impacta diretamente mecânica, mas reduz capacidade de prova causal em auditorias complexas.

- **Relação com outros defeitos**
  - Dificulta fechamento definitivo de `TR-02`, `MOV-01`, `PERF-10`.

- **Correção recomendada**
  - Padronizar emissão de `INTENT` em todos os caminhos críticos de decisão/autoridade.

- **Testes necessários**
  - Teste estrutural de schema e cobertura por subsistema (IGL, V4 TR/CT, utilitárias, combate, arbitrador).

---

## [P2][HIPÓTESE] CONC-FREEZE-011 — Risco de inconsistência temporal no gating de freeze

- **Arquivos / linhas**
  - `src/CsBotManager/MovementAuthorityIsolation.cs:563` (flag global `IsFreezeTimeActive`).
  - `src/CsBotManager/CsBotManagerPlugin.cs:2037`–`2039`, `:1988`–`2004` (set/re-set da flag em caminhos distintos de tick).

- **Evidência concreta**
  - Uso de flag global volátil para coordenar múltiplos caminhos de execução por tick.

- **Hipótese causal**
  - Em transições/ramos especiais (scenario runner, freeze toggles), pode existir janela curta de descompasso entre estado de freeze efetivo e aplicação de movimento.

- **Impacto potencial**
  - Comportamento intermitente de movimento em bordas de round.

- **Relação com outros defeitos**
  - Relacionável historicamente a `TR-04` (já observado como PASS orgânico no último prehomologation, mas merece vigilância).

- **Correção recomendada**
  - Consolidar fonte de verdade de freeze por tick e endurecer ordem de aplicação/limpeza.

- **Testes necessários**
  - Testes determinísticos de transição `RoundStart`/`FreezeEnd` com assert de zero aplicação de velocidade em freeze.

---

## [P2][HIPÓTESE] AUTH-STOP-012 — `IsStopping` com múltiplos writers distribuídos

- **Evidência de código**
  - Escritas diretas amplamente distribuídas em múltiplos arquivos (`Grep` com dezenas de ocorrências), inclusive plugin, V4, utilitárias e runners.

- **Hipótese causal**
  - Sem um único ponto de autoridade para `IsStopping`, há risco de overwrite semânticamente conflitante no mesmo tick.

- **Impacto potencial**
  - Oscilação de comportamento de hold/move e dificuldade de depuração causal.

- **Relação com outros defeitos**
  - Coevolui com `AUTH-LOOK-001` e `AUTH-WEAPON-002` (padrão de autoridade distribuída).

- **Correção recomendada**
  - Definir canal único de decisão para `IsStopping` (intenção arbitrada + merge explícito).

- **Testes necessários**
  - Simulações multi-writer no mesmo tick com assert de vencedor determinístico.

---

## [P3][CONFIRMADO] ARC-NAMING-013 — Residual de nomenclatura/legado

- **Evidência runtime/documental**
  - `CsBot_Master_Issues_Tracker.md:279` (`ARC-02` residual aberto).

- **Impacto**
  - Sem impacto funcional imediato, mas aumenta custo cognitivo e risco de erro humano em manutenção.

- **Correção recomendada**
  - Tratar em janela arquitetural dedicada pós-homologação, sem misturar com fixes funcionais críticos.

---

## 4) Resíduos conhecidos do tracker (cobertura explícita)

### 4.1 Resíduos ativos mantidos no tracker (último ciclo pré-homologação)
- `TR-01`, `TR-02`, `TR-03` (continuidade/conversão TR)
- `MOV-01` (classe geral)
- `UTL-01`, `UTL-02` (flash/conversão utilitária)
- `PERF-10` (observabilidade)
- `ECON` (downgrade residual)
- `ARC-02` (organizacional)

Referências centrais:
- Catálogo consolidado dos 13 resíduos: `CsBot_Master_Issues_Tracker.md:261`–`279`.
- Última validação orgânica pré-homologação: `CsBot_Master_Issues_Tracker.md:714`–`733`.

### 4.2 Itens classificados como já observados com PASS orgânico no último marco
- `TR-04`, `CT-01` (com ressalvas pontuais), `OBS-01` (base funcional), `MLMOVE`, `AUTH-03`, percepção, C4.
- Referência: `CsBot_Master_Issues_Tracker.md:728`.

---

## 5) Relações causais cruzadas (cadeias de defeito)

1. **Autoridade distribuída (look/stop/weapon) → não determinismo local por tick → degrada consistência de execução tática**
   - `AUTH-LOOK-001` + `AUTH-WEAPON-002` + `AUTH-STOP-012` → influencia `TR-CONTINUITY-004` e `CT-WINDOW-008`.

2. **Resíduo de navegação de classe (`MOV-01`) → abortos de plano TR → queda de conversão (`TR-02`)**
   - Confirmado pelos números do tracker (`:726`, `:727`).

3. **Lacuna de observabilidade (`PERF-10`, `OBS-INTENT`) → risco de patch superficial**
   - Dificulta separar causa-raiz de efeito colateral entre subsistemas.

4. **Acoplamento Mirage-first residual → risco de regressão silenciosa em expansão multi-mapa**
   - `MAP-GLOBAL-003` ameaça generalização de navegação, setor, utilidade e tática.

---

## 6) Recomendações de correção por ordem de execução (pré-ciclo de implementação)

1. **Fechar autoridade única (P1):**
   - Corrigir `AUTH-LOOK-001` e `AUTH-WEAPON-002` antes de qualquer ajuste fino tático.

2. **Fechar classe de navegação/tr continuidade (P1):**
   - Tratar `MOV-CLASS-005` + `TR-CONTINUITY-004` como frente conjunta, com métricas duplas de sucesso (não só interrupção).

3. **Endurecer segurança e observabilidade (P2):**
   - `UTIL-SAFETY-006`, `OBS-PERF10-007`, `OBS-INTENT-010`.

4. **Completar higiene multi-mapa (P1/P2):**
   - Eliminar hardcodes e paths absolutos fora de escopos explicitamente certificados/localizados.

5. **Só depois atacar P3 organizacional (`ARC-02`).**

---

## 7) Testes mínimos de comprovação para o próximo ciclo (gate-oriented)

- **Gate A/B (causa-raiz/contrato):**
  - Provas de remoção de bypasses de autoridade (`LookAtSpot`, arma, `IsStopping`).

- **Gate D (classe de comportamento):**
  - C1 completo para navegação;
  - C2 completo para continuidade TR;
  - C4/C5 para utilitária/autoridade/objetivos.

- **Gate E (orgânico MR12):**
  - KPIs primários e secundários simultâneos (ex.: `PLAN_COMPLETED` + `V4_RECOVERY_BUDGET_EXHAUSTED` + qualidade utilitária + sem regressão de autoridade).

- **Gate F/G (regressão e integridade):**
  - Matriz consolidada + checkpoint + tracker atualizado sem “promover parcial para resolvido”.

---

## 8) Conclusão

A auditoria identifica **defeitos confirmados de arquitetura de autoridade** (look/arma) e **resíduos funcionais orgânicos relevantes** (`MOV-01`, `TR-02`, `UTL-01/02`, `PERF-10`, `ECON`), além de **lacunas de observabilidade** que explicam por que correções locais anteriores evoluíram para novos resíduos em outros pontos.

A principal recomendação estratégica é: **iniciar o ciclo de correções por contratos de autoridade e causalidade transversal**, não por patches locais isolados, para evitar repetir o padrão de “corrige caso A, reaparece em caso B”.
