# CsBot — Hardening de Observabilidade e Contratos (não intrusivo)

**Status:** `IMPLEMENTED_UNVALIDATED`  
**Data:** 2026-12-30  
**Escopo:** hardening de telemetria/diagnóstico sem alterar gameplay, decisões táticas, budgets, autoridade efetiva, FlashSafetyPolicy, MLMOVE ou PositioningV4.

---

## 1) Baseline e diff pré-edição

Baseline registrado em:
- `reports/hardening_observabilidade_baseline_20261230.txt`

Conteúdo registrado no baseline:
- `git status --short` (pré-edição)
- `git diff --stat` (pré-edição)

---

## 2) Blocos implementados

## Bloco 1 — Pré-esgotamento de recovery (diagnóstico causal)

### Evidência motivadora
- Resíduos reais MOV-01 com `RECOVERY_EXHAUSTED` e `CANCEL_FAIL_CLOSED` nos portais `611->693`, `524->611`, `718->719` (forense MR12).

### Implementação
- `src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs`
  - Novo contador agregado `fail_closed_by_reason` no summary TR V4.
  - Novo evento estruturado `V4_RECOVERY_FAILCLOSED_DIAGNOSTIC` no ponto de cancelamento fail-closed, incluindo:
    - fase, motivo, classificação,
    - progresso nav físico/topológico,
    - distância/velocidade de teammate,
    - contexto de recovery ativo,
    - ownership de arma/safetime,
    - portal/topo reason,
    - ticks de contato em parede.

### Impacto esperado
- Reconstrução causal do *pré-esgotamento* por evento, sem relaxar budgets nem steering.

### Riscos
- Aumento moderado de volume de evento apenas em falhas fail-closed (caminho raro).

---

## Bloco 2 — Telemetria CT de facing/hold (WINDOW_CONTROL)

### Evidência motivadora
- Em MR12, `facing_sector_count=0` e `held_count=0` apesar de `plans_completed=16/16` no CT V4.

### Implementação
- `src/CsBotManager/PositioningV4/CtFullTeam/CsBotManagerPlugin.PositioningV4CtFullTeam.cs`
  - Fallback de referência de watch para `WatchIntent.ExpectedWatchYaw` quando spot não disponível.
  - Cálculo explícito de facing por erro de yaw para papel `WINDOW_CONTROL`.
  - Incremento de contadores de telemetria CT para `WINDOW_CONTROL`:
    - `WindowControlTicksObserved`
    - `WindowControlFacingTicks`
    - `WindowControlHoldTicks` (quando hold real em fase defensiva).
- `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtFullTeamContracts.cs`
  - Adição dos campos acima no logger CT e no `positioning_v4_ct_full_team_summary.json`.
- `src/CsBotManager/PositioningV4/PositioningV4AuthorityAuditLogger.cs`
  - Novos agregados no JSON de autoridade:
    - `window_control_arrivals_count`
    - `window_control_facing_count`
    - `window_control_held_count`
    - `window_control_hold_time_p50_s`

### Impacto esperado
- Visibilidade objetiva de orientação/hold do `WINDOW_CONTROL` no runtime atual.

### Riscos
- Sem impacto de decisão; risco limitado a overhead leve de contadores por tick do slot WINDOW.

---

## Bloco 3 — PERF-10 (freeze, delta RoundStart, transição, separação nativo/plugin)

### Evidência motivadora
- Spike relevante fora da janela curta de transição (`+63 ticks`) e lacuna explícita de serialização no consolidado anterior.

### Implementação
- `src/CsBotManager/Diagnostics/LatencyAlertCorrelationBuffer.cs`
  - Enriquecimento da amostra por tick com:
    - `IsFreezeTime`
    - `DeltaFromRoundStartTick`
    - `IsRoundStartTransition`
  - Serialização desses campos no JSONL de janelas PERF-10 (`frz`, `d_rstart`, `rst`).
- `src/CsBotManager/CsBotManagerPlugin.cs`
  - Passagem para `RecordTick(...)` de:
    - `isFreezeTime: _isFreezeTime`
    - `deltaFromRoundStartTick`
- `tools/correlate_perf10_latency.py`
  - Novas métricas por janela:
    - `freeze_samples`
    - `round_start_transition_samples`
    - `round_start_transition_spike_samples`
    - `delta_from_round_start_tick_min/max`
    - `server_component_peak_ms`
  - Resumo de saída com:
    - `by_classification`
    - `round_start_transition_spikes`
    - `freeze_phase_windows`

### Impacto esperado
- Diagnóstico de fase de freeze e posição relativa ao RoundStart sem inferência manual.
- Melhor separação de sinal de spike de componente plugin vs tick do servidor.

### Riscos
- Sem impacto em gameplay; aumento discreto de payload de telemetria PERF-10.

---

## Bloco 4 — Writers de LookAtSpot / IsStopping / ForceEquipBestFirearm

### Evidência motivadora
- Auditoria causal indicou múltiplos pontos de escrita distribuída, com necessidade de rastrear origem/autorização/sobrescrita.

### Implementação
- **Novo arquivo** `src/CsBotManager/Telemetry/MovementWriteAudit.cs`
  - Snapshot agregado com:
    - contagem total por tipo de escrita,
    - contagem por writer + flag de autorização,
    - transições de sobrescrita (`prev=>next`) por slot,
    - contagem de ForceEquip sem hint de autorização.
- `src/CsBotManager/BotLocomotionDriver.cs`
  - `ForceEquipBestFirearm(...)` passou a registrar writer/authorization hint.
  - Assinatura estendida (retrocompatível por defaults):
    - `ForceEquipBestFirearm(CCSPlayerController bot, string writerId = "UNKNOWN_WRITER", bool authorizationChecked = false)`
- Instrumentação de writers em pontos críticos:
  - `src/CsBotManager/MovementArbitrator.cs`
  - `src/CsBotManager/MovementAuthorityIsolation.cs`
  - `src/CsBotManager/CsBotManagerPlugin.cs`
  - `src/CsBotManager/PositioningV4/CtFullTeam/CsBotManagerPlugin.PositioningV4CtFullTeam.cs`
- Callsites de `ForceEquipBestFirearm` anotados com writer funcional em:
  - `CsBotManagerPlugin.cs`
  - `CtDefenseController.cs`
  - `EconomyManager.cs`
  - `PositioningV4/CsBotManagerPlugin.PositioningV4.cs`
  - `PositioningV4/CtFullTeam/CsBotManagerPlugin.PositioningV4CtFullTeam.cs`
  - `Utility/DeterministicUtilityThrowCoordinator.cs`
  - `Utility/UtilityLineupTaskCoordinator.cs`
- Export consolidado:
  - `src/CsBotManager/CsBotManagerPlugin.cs`
  - `weapon_authority_audit_*.json` agora inclui `movement_write_audit`.

### Impacto esperado
- Rastreabilidade prática de origem/autorizações/sobrescritas de writers sensíveis, sem bloquear fluxos.

### Riscos
- Risco funcional baixo; overhead de contadores concorrentes em hot paths (sem I/O síncrono).

---

## Bloco 5 — Diagnóstico econômico FULL_ECO/LIGHT_BUY (sem mudar política)

### Evidência motivadora
- Caso MR12 com `FULL_ECO -> LIGHT_BUY` exigindo contexto causal mais explícito no audit.

### Implementação
- `src/CsBotManager/EconomyManager.cs`
  - `EconomyRoundAuditRecord` enriquecido com campos diagnósticos:
    - `BuyStateTransition`
    - `FullEcoToLightBuyTransition`
    - `TacticalReadiness`
    - `ZeroUtilityPostBuy`
    - `ZeroPrimaryWeaponsPostBuy`
  - Preenchimento desses campos em `RecordRoundEconomyAudit(...)`.

### Impacto esperado
- Diagnóstico objetivo dos downgrades sem alterar decisão de compra.

### Riscos
- Sem risco de gameplay; apenas expansão de payload do audit econômico.

---

## Bloco 6 — Completude semântica OBS-01 (sem duplicação)

### Evidência motivadora
- Necessidade de verificar completude por estágio (DECISION/INTENT/AUTHORITY/PHYSICAL_ACTION/RESULT) sem emitir eventos duplicados.

### Implementação
- `src/CsBotManager/Telemetry/DecisionTraceAuditLogger.cs`
  - Contadores agregados por `Stage` e por `Stage:Subsystem` (após dedup).
  - Novo snapshot `DecisionTraceSemanticSnapshot`.
  - Método `GetSemanticSnapshot()`.
- `src/CsBotManager/CsBotManagerPlugin.cs`
  - Novo export `decision_trace_semantic_audit_*.json` via `ExportDecisionTraceSemanticAuditJson(...)`.

### Impacto esperado
- Leitura semântica de cobertura OBS-01 por estágio/subsistema sem alterar pipeline de eventos existente.

### Riscos
- Baixo; contadores em memória apenas.

---

## 3) Arquivos alterados

- `src/CsBotManager/Telemetry/MovementWriteAudit.cs` (novo)
- `src/CsBotManager/BotLocomotionDriver.cs`
- `src/CsBotManager/MovementArbitrator.cs`
- `src/CsBotManager/MovementAuthorityIsolation.cs`
- `src/CsBotManager/CsBotManagerPlugin.cs`
- `src/CsBotManager/CtDefenseController.cs`
- `src/CsBotManager/EconomyManager.cs`
- `src/CsBotManager/Diagnostics/LatencyAlertCorrelationBuffer.cs`
- `src/CsBotManager/Telemetry/DecisionTraceAuditLogger.cs`
- `src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs`
- `src/CsBotManager/PositioningV4/PositioningV4AuthorityAuditLogger.cs`
- `src/CsBotManager/PositioningV4/CsBotManagerPlugin.PositioningV4.cs`
- `src/CsBotManager/PositioningV4/CtFullTeam/CsBotManagerPlugin.PositioningV4CtFullTeam.cs`
- `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtFullTeamContracts.cs`
- `src/CsBotManager/Utility/DeterministicUtilityThrowCoordinator.cs`
- `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs`
- `tools/correlate_perf10_latency.py`
- `reports/hardening_observabilidade_baseline_20261230.txt` (novo)

---

## 4) Testes necessários (não executados nesta etapa)

1. **Build/runtime gate local**
   - Build do plugin no ambiente com dependências CS2/CounterStrikeSharp disponíveis.
2. **MOV-01 dirigido**
   - Verificar emissão de `V4_RECOVERY_FAILCLOSED_DIAGNOSTIC` para casos de esgotamento.
3. **CT-01 WINDOW_CONTROL**
   - Validar incremento de `window_control_*` em cenário com hold defensivo real.
4. **PERF-10**
   - Validar presença de `frz`, `d_rstart`, `rst` nas janelas JSONL.
   - Regerar `perf10_correlation_report.json` e conferir `by_classification`, `round_start_transition_spikes`, `freeze_phase_windows`.
5. **AUTH writer trail**
   - Conferir `movement_write_audit` embutido em `weapon_authority_audit_*.json` com writers esperados.
6. **OBS-01 semantic audit**
   - Validar export de `decision_trace_semantic_audit_*.json` e coerência de `stage_counts`.
7. **ECON audit**
   - Confirmar novos campos diagnósticos em `economy_audit_*.json` sem alterar classificação de buy.

---

## 5) Pendências

- Validação de compilação/execução em ambiente CS2 completo (as referências externas de CounterStrikeSharp/BotControllerApi não estão disponíveis neste ambiente de terminal).
- Execução dirigida de cenário para confirmação observacional dos novos campos em artefatos.
- Ajuste fino de cardinalidade dos eventos de writer, caso volume de telemetria fique elevado em produção.

---

## 6) Hashes disponíveis

- `reports/hardening_observabilidade_baseline_20261230.txt`  
  `SHA-256: 590d47985510a3ce47211d3e5df81367add8c5e471cf99f54191eb8bd4f3072f`
- `CsBot_Hardening_Observabilidade_Contratos.md`  
  `SHA-256: 16a4993f027ea8490e62797861c75e2fdaa4b1ffe41d5d98c3d8ed30d28cfb76`
- Hashes de artefatos MR12 anteriores permanecem no `reports/melhorias_pro/melhoria_pro_v3/final_prehomologation_mr12/artifacts_manifest.json`.

---

## 7) Observações finais

- Mudanças implementadas com foco em observabilidade, rastreabilidade de contrato e diagnóstico causal.
- Não houve alteração intencional de steering/recovery budgets, política de compra, tática, FlashSafetyPolicy, MLMOVE ou binários protegidos.
- Esta entrega permanece em **`IMPLEMENTED_UNVALIDATED`** aguardando validação posterior no ambiente com build + servidor CS2.
