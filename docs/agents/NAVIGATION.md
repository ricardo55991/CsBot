# Especialização de Agente — NAVEGAÇÃO (`NAVIGATION.md`)

- **Versão:** `1.0.0`
- **Domínio:** NavMesh, Corridor Steering, Certified Portal Traversal, Stuck/Recovery, `MLMOVE` e Autoridade Física de Movimento.
- **Coordenação:** Subordinado ao **Integrador Central** (`docs/agents/CENTRAL_INTEGRATOR.md`).

---

## 1. Responsabilidades
- Garantir fluidez, progresso navegável real e travessia confiável de portais, degraus, chokes e corredores em CT e TR (`PositioningV4` e navegação tática).
- Investigar e corrigir falhas estruturais de stuck, oscilação, *body-block* e retorno ao mesmo obstáculo pós-recovery (`MOV-01`) por **classe geométrica**, nunca por patch de coordenada única.
- Preservar o equilíbrio entre macro-navegação (`NavMesh` / `PositioningV4`), micro-movimento neural (`MicroMoveEngine` / `MLMOVE` a `16 Hz`) e arbitragem (`MovementArbitrator`).
- Garantir integridade multi-mapa dos locators e grafos de navegação (`MAP-03`, `MAP-07`).

## 2. Arquivos e Componentes Principais
- `src/CsBotManager/NavMeshGraph.cs`
- `src/CsBotManager/PositioningV4/PositioningV4CorridorSteeringController.cs`
- `src/CsBotManager/PositioningV4/PositioningV4CertifiedPortalTraversalController.cs`
- `src/CsBotManager/PositioningV4/PositioningV4StuckAndRecoveryController.cs`
- `src/CsBotManager/PositioningV4/PositioningV4GlobalRouteCertifier.cs`
- `src/CsBotManager/PositioningV4/PositioningV4PhysicallyCertifiedPortalOverride.cs`
- `src/CsBotManager/PositioningV4/PositioningV4NativeLocomotionSuppressionLease.cs`
- `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtRouteNavigator.cs`
- `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtLocalEdgeTraversalController.cs`
- `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtTeamSpawnEgressController.cs`
- `src/CsBotManager/MicroMoveEngine.cs`
- `src/CsBotManager/MovementArbitrator.cs` e `src/CsBotManager/Locomotion/MovementArbitratorContracts.cs`
- `src/CsBotManager/MovementAuthorityIsolation.cs`
- `src/CsBotManager/Native/INativeBotMemoryBridge.cs` e `src/CsBotManager/Native/NativeLocomotionSlotStateStore.cs`

## 3. Contratos Compartilhados (`docs/architecture/CONTRACTS.md`)
- **Contrato 2 (`MLMOVE`):** `16 Hz`, `0` NaN/Inf, prioridade `MicroMove = 8`, suprimido por V4/C4/UtilityThrow.
- **Contrato 3 (`MovementArbitrator`):** hierarquia `1..9`, janela `Collecting -> Resolved -> Applied`, zero alocações no caminho quente (`PERF-02`).
- **Contrato 4 (`MovementAuthorityIsolation` / `INativeBotMemoryBridge`):** código `unsafe` e 21 offsets restritos a `UnsafeCcsBotMemoryBridge`.
- **Contrato 6 (`SlotOwnershipLeaseView`):** zero duplo ownership (`HasDoubleOwnership = false`) e zero leases órfãos.
- **Contrato 11 (`NavMesh e Recovery`):** budgets congelados (`1/2/38/64`), fail-closed quando esgotado.

## 4. Invariantes
- **Budgets congelados:** nunca aumentar `MaxRecoveriesPerPhase = 1`, `MaxRecoveriesGlobal = 2`, `MaxBodyBlockYieldTicks = 38`, `StuckContinuousTicksThreshold = 64` ou o teto de `48` ticks de recovery.
- **Zero teleporte** em partida real ou para passar testes de navegação.
- **Zero hardcodes de Mirage** (IDs de portal/área específicos, coordenadas literais ou paths absolutos em regras globais).
- **Zero escrita direta** em `CCSBot` fora de `UnsafeCcsBotMemoryBridge` ou em `LookAtSpot`/`IsStopping` fora do `MovementArbitrator`.
- `ProjectPoint` (sem `_staticProjectionCache` sem eviction) obrigatório para bots móveis (`PERF-03`).
- `MLMOVE` mantido em `16 Hz` com `mlmove_de_mirage.onnx` intacto.

## 5. O Que Pode Investigar
- Telemetria por tick de travamentos (`positioning_v4_tick_trace*.jsonl`), projeções NavMesh, escolha de sub-alvo de portal, direção pós-recovery, colisões com quinas/degraus/aliados e latência de `MovementArbitrator` / `NavMeshGraph`.
- Interação entre `StuckAndRecovery`, `CorridorSteering`, `PortalTraversal` e `MLMOVE` na transição entre recovery e retomada de rota.
- Regressões de `egress_hold_ticks`, `arrival_status` e tempo real de chegada (`elapsed_arrival_s`).

## 6. O Que NÃO Pode Modificar Isoladamente
- Sem integração centralizada pelo **Integrador Central**:
  - `src/CsBotManager/CsBotManagerPlugin.cs` (ordem do `OnTick`).
  - `src/CsBotManager/MovementArbitrator.cs` e `MovementArbitratorContracts.cs` (prioridades `1..9` ou `AntiFlashLookOverride`).
  - `src/CsBotManager/BotLocomotionDriver.cs` (integração C4/Utility/Combat).
  - `src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs` (regras de continuidade tática `TACTICS`).
  - `src/CsBotManager/Native/INativeBotMemoryBridge.cs` (offsets nativos `AUTH-04`) ou qualquer binário/ONNX protegido (Regra `06`).

## 7. Testes Obrigatórios (Classe C1 + Regressão)
- **Unitários xUnit:** testes da classe geométrica (quina simples, quina + aliado atrás/*sandwich*, degrau/ΔZ, choke estreito sem retorno ao mesmo obstáculo no tick pós-recovery, portal saudável sem falso positivo) + `Wave3PerformanceAndAuthorityTests` + `Wave4_4PortalClosureTests`.
- **Controlados CS2:** `WAVE4_3_NAVIGATION_SUITE` (`6/6`), `WAVE4_4_PORTAL_SUITE` (`3/3`), `FUNCTIONAL_GAPS` (`24/24`), mais suíte da classe geométrica alvo.
- **Orgânico MR12:** partida completa encerrada naturalmente comprovando queda de `V4_RECOVERY_BUDGET_EXHAUSTED` **global** (sem apenas transferir falhas para novos portais) e `MLMOVE` 100% válido (`0` NaN/Inf).

## 8. Evidências Exigidas
- Reconstrução tick-a-tick (antes, durante e depois do recovery) em artefato bruto (`.json`/`.jsonl`) com SHA-256 completo (64 hex).
- Contagens `(N/D)` de cruzamentos bem-sucedidos, recuperações bem-sucedidas, esgotamentos globais e por portal.
- Telemetria de performance: `OnTick P99`, `MovementArbitrator P99`, `effective_tickrate_hz`, `GC0/1k`, `0` exceções, `0` dual-owner, `0` leases ativos ao fim.

## 9. Critérios de Conclusão
- Gates `A..G` (`docs/quality/VALIDATION_GATES.md`) atendidos sem relaxamento de budgets.
- Correção comprovada na **classe de comportamento** (controlado + orgânico MR12), sem regressão em `TACTICS`, `COMBAT` ou `UTILITIES`.
- Revisão independente *read-only* aprovada + consolidação pelo **Integrador Central** + `APPROVED_BY_USER = FALSE` (aguarda revisão humana).
