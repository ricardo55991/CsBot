# Revisão Estática — Hardening de Observabilidade (CsBot)

**Data:** 2026-12-30  
**Escopo:** revisão estática rigorosa das alterações de hardening de observabilidade, sem execução de partidas.

---

## 1) Base de comparação (baseline vs estado atual)

### Baseline pré-hardening
Arquivo: `reports/hardening_observabilidade_baseline_20261230.txt`
- `git status --short` na baseline: apenas dois arquivos não rastreados de auditoria (`CsBot_Auditoria_*`)
- `git diff --stat` na baseline: vazio

### Estado atual (diff do hardening)
`git diff --stat` atual:
- `16` arquivos rastreados modificados
- `278` inserções, `31` remoções
- novo arquivo de código: `src/CsBotManager/Telemetry/MovementWriteAudit.cs`

Conclusão de comparação: **o hardening introduziu efetivamente o conjunto de alterações previsto**, sem alterações de binários protegidos.

---

## 2) Verificação estática por eixo

## 2.1 Compilabilidade por inspeção (assinaturas/referências)

### Itens verificados
- Atualização de assinatura:
  - `ForceEquipBestFirearm(CCSPlayerController bot, string writerId = ..., bool authorizationChecked = ...)`
  - Compatibilidade preservada via parâmetros opcionais (callsites antigos seguem válidos).
- Atualização de assinatura:
  - `LatencyAlertCorrelationBuffer.RecordTick(...)` com novos parâmetros `isFreezeTime` e `deltaFromRoundStartTick`.
  - Callsite principal atualizado em `CsBotManagerPlugin.OnTick`.
- Novos exports em `CsBotManagerPlugin`:
  - `ExportDecisionTraceSemanticAuditJson(...)`
  - `ExportPerf10RuntimeBufferAuditJson(...)`

### Observação importante de ambiente
Houve tentativa de `dotnet build`, porém o ambiente local não possui referências externas obrigatórias (`CounterStrikeSharp.API`, `BotControllerApi`). Assim, **a validação final de compilação fica pendente para ambiente CS2 completo**.

---

## 2.2 Nullability e segurança de referência

### Verificação
- Revisado uso de `_positioningV4CtCoordinator?.Telemetry` no bloco CT WINDOW_CONTROL.

### Correção estática aplicada
- Refatorado para variável local `ctTel` (checada uma vez) antes de uso, reduzindo risco de deref inconsistente e ruído de análise de nulidade.

---

## 2.3 Concorrência e thread-safety

### Verificação
- `MovementWriteAudit` usa `ConcurrentDictionary` + `Interlocked` para counters.
- `DecisionTraceAuditLogger` mantém thread de escrita assíncrona, e novos contadores sem lock pesado por tick.
- `LatencyAlertCorrelationBuffer` mantém I/O no writer thread (sem I/O síncrono por tick).

### Resultado
- Não foram identificados data races óbvios de escrita não protegida nos novos contadores.

---

## 2.4 Alocações e overhead em hot paths

### Verificação
- Novas chamadas em caminhos quentes:
  - `MovementArbitrator.ApplyWinner` / anti-flash / hold
  - `MovementAuthorityIsolation`
  - CT tick loop (`PositioningV4CtFullTeam`)

### Risco identificado (não bloqueante, mas relevante)
- `MovementWriteAudit` gera chaves de string por chamada (`writer|auth|path...`), o que aumenta alocações e custo de dicionário em cenários de alto tickrate.
- Esse custo é de observabilidade (não de gameplay), mas pode elevar overhead de CPU/GC em sessões longas.

---

## 2.5 Compatibilidade de contratos

### Verificação
- `weapon_authority_audit_*.json` foi enriquecido com `movement_write_audit` sem remover campos existentes.
- `positioning_v4_full_route_summary.json` foi enriquecido com `fail_closed_by_reason`.
- `positioning_v4_ct_full_team_summary.json` foi enriquecido com `window_control_*`.
- `decision_trace_semantic_audit_*.json` é novo artefato, sem quebrar o `decision_trace_audit_*.jsonl` existente.

### Resultado
- Mudanças aditivas (compatibilidade retro preservada para consumidores tolerantes a campos extras JSON).

---

## 2.6 Risco de mudança involuntária de gameplay

### Revisão
- Não foram alterados thresholds/budgets de recovery/steering.
- Não houve alteração de política de compra/economia (somente campos diagnósticos).
- Não houve alteração de `FlashSafetyPolicy`.
- Alterações em `ForceEquipBestFirearm` são de instrumentação de origem (sem mudança de lógica de escolha/execução).
- Ajuste de watch fallback em CT foi aplicado apenas no cálculo de orientação para auditoria (não no comando de movimento em si).

### Resultado
- **Nenhuma mudança funcional de gameplay comprovada por inspeção estática.**

---

## 3) Erros estáticos comprovados encontrados e corrigidos

1. **Erro de compilação potencial em `DecisionTraceAuditLogger`**
   - Causa: uso de `Dictionary<,>` sem `using System.Collections.Generic;`
   - Correção: adicionado `using System.Collections.Generic;`

2. **Inconsistência de nulidade/estabilidade de referência no bloco CT WINDOW_CONTROL**
   - Causa: acesso repetido a `_positioningV4CtCoordinator.Telemetry` após null-check encadeado
   - Correção: captura local `ctTel` após check único

3. **Rotulagem de writer incorreta em path de hurt watchdog**
   - Causa: call de `ForceEquipBestFirearm` marcada como `GRENADE_WATCHDOG` no fluxo `HURT_WATCHDOG`
   - Correção: writerId corrigido para `BOT_LOCOMOTION_HURT_WATCHDOG`

4. **Formatação/indentação inconsistente em bloco de export assíncrono**
   - Causa: inserção automática de linhas fora do alinhamento do bloco
   - Correção: reindentação para manter estrutura legível e evitar risco de manutenção

---

## 4) Riscos de regressão identificados

1. **Overhead de telemetria em hot path**
   - Origem: `MovementWriteAudit` com chaves de string por chamada.
   - Impacto potencial: mais alocação/GC/contensão sob carga.

2. **Crescimento de volume de artefatos de auditoria**
   - Origem: novos eventos e campos (`failclosed_diagnostic`, `window_control_*`, snapshots semânticos OBS, runtime PERF).
   - Impacto potencial: maior custo de armazenamento/processamento offline.

3. **Dependência de consumidores externos tolerarem novos campos JSON**
   - Origem: enriquecimento dos payloads existentes.
   - Impacto potencial: parser estrito pode falhar se não ignorar campos extras.

---

## 5) Pendências de validação

1. **Compilação final em ambiente com dependências CS2/CounterStrikeSharp presentes**.
2. **Verificação de artefatos gerados em runtime**:
   - `weapon_authority_audit_*.json` com `movement_write_audit`
   - `decision_trace_semantic_audit_*.json`
   - `perf10_runtime_buffer_audit_*.json`
   - enriquecimentos em `positioning_v4_*_summary.json`
3. **Medição de overhead de CPU/GC** com telemetria habilitada em cenário real.

---

## 6) Veredito da revisão estática

- As alterações de hardening estão **coerentes com o objetivo de observabilidade/contrato** e, por inspeção, **não introduzem mudança intencional de gameplay**.
- Foram encontrados e corrigidos erros estáticos pontuais (itens da seção 3).
- A validação final permanece **pendente** do ambiente completo de build/runtime.

**Observação obrigatória:** este relatório **não declara testes aprovados**.
