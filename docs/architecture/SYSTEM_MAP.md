# CsBot — Mapa Arquitetural do Sistema (`SYSTEM_MAP.md`)

- **Versão:** `1.0.0`
- **Rótulo de revisão:** `AGENT_REVIEWED` (`APPROVED_BY_USER = FALSE`).
- **Fonte de verdade:** Código-fonte atual em `src/CsBotManager/` (pós-Ondas 1–5 e Blocos 1–5).
- **Nota sobre `graphify-out/`:** Grafo atualizado em `2026-12-29` (Bloco 5 — `OBS-01`) via extração AST determinística (`graphify` `v0.9.131`) sobre `5.761` arquivos de código (`24.085` nós, `65.304` arestas, `600` comunidades), contendo `PositioningV4TacticalContinuity`, `StandSpotSafetyEvaluator`, `BotWeaponAuthorityGate`, `SlotOwnershipLeaseView`, `UnsafeCcsBotMemoryBridge`, `DecisionTraceAuditLogger`, `FreezeTimeC4AuditLogger` e `run_consolidated_regression`.

---

## 1. Mapa de Componentes, Responsabilidades e Dependências

| Domínio | Componente Principal | Arquivo(s) Fonte | Responsabilidade Central | Dependências Diretas | Pontos de Integração |
|---|---|---|---|---|---|
| **Orquestração** | `CsBotManagerPlugin` (+ partials) | `src/CsBotManager/CsBotManagerPlugin.cs`, `Plugin/CsBotManagerPlugin.ChatCommands.cs`, `Plugin/CsBotManagerPlugin.V3AuthorityBridge.cs` | Ciclo de vida CS2 (`OnTick`, eventos de round/bomba/morte/dano), ordem fixa de execução e telemetria | Todos os coordenadores, `MapProfileManager`, `PerceptionAndIntelService`, `LiveRadarTelemetryService` | Entrada única da engine CS2 (`CounterStrikeSharp`) |
| **Planejamento IGL** | `TacticalUtilityIglEngine`, `TeamPlanStore`, `FormationSeatAllocator` | `src/CsBotManager/TacticalUtilityIglEngine.cs`, `Domain/TeamPlanStore.cs`, `Tactics/FormationSeatAllocator.cs` | Escolha de tática por round (`TAC-05`), isolamento CT/TR, alocação ótima de assentos com humano (`T1`/`T2`), overlay `[CHEESE]` | `MapProfileManager`, `MapTacticalCatalogRegistry`, `EconomyManager` | Alimenta `PositioningV4` CT/TR, `PacingAndFallbackController`, `CtDefenseController` |
| **PositioningV4 TR** | `PositioningV4TeamPlannerAndCoordinator`, `PositioningV4TacticalContinuity` | `src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs`, `PositioningV4TacticalContinuity.cs`, `PositioningV4/CsBotManagerPlugin.PositioningV4.cs` | Execução coordenada de rotas TR em equipe, preempção local de combate, `TemporaryTeamHold`, retomada e handoff V4→V3 | `NavMeshGraph`, `PositioningV4StuckAndRecoveryController`, `PositioningV4CertifiedPortalTraversalController`, `MovementAuthorityIsolation` | Publica comandos isolados; consulta `PerceptionAndIntelService`; interage com `BotWeaponAuthorityGate` |
| **PositioningV4 CT** | `PositioningV4CtFullTeamPlannerAndCoordinator` | `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtFullTeamPlannerAndCoordinator.cs`, `CsBotManagerPlugin.PositioningV4CtFullTeam.cs` | Abertura e fixação defensiva CT por papel (`WINDOW`, `A_ANCHOR`, `B_ANCHOR`, `CONNECTOR`, `FLEX`, `MID_CONTROL`), rotações autorizadas e deferência ao IGL | `NavMeshGraph`, `de_mirage_ct_v4_traversal_profiles.json`, `MovementAuthorityIsolation`, `CombatThreatDetector` | Libera slots por pressão exclusiva confirmada ou `OnBombPlanted` |
| **Navegação & Recovery** | `NavMeshGraph`, `PositioningV4CorridorSteeringController`, `PositioningV4CertifiedPortalTraversalController`, `PositioningV4StuckAndRecoveryController` | `src/CsBotManager/NavMeshGraph.cs`, `src/CsBotManager/PositioningV4/PositioningV4*Controller.cs` | A* com arestas cacheadas (`PERF-02`), navegação de corredor, travessia certificada de portais e detecção/recuperação de stuck/oscilação/body-block | `NavGraphFileLocator`, `MapProfileManager`, `MovementAuthorityIsolation` | Fornece caminhos e sub-alvos para TR V4, CT V4 e `BotLocomotionDriver` |
| **MLMOVE** | `MicroMoveEngine` | `src/CsBotManager/MicroMoveEngine.cs`, `mlmove_de_mirage.onnx` | Refinamento local de movimentação via rede ONNX a `16 Hz` (interpolado a `64 Hz`), 18 features × 10 players × 97 ações | `MapProfileManager`, `RoleManager`, `BotLocomotionDriver` | Publica `MovementIntentSource.MicroMove (8)` no `MovementArbitrator` |
| **Autoridade & Aplicação** | `MovementArbitrator`, `MovementAuthorityIsolation`, `UnsafeCcsBotMemoryBridge`, `BotWeaponAuthorityGate`, `SlotOwnershipLeaseView` | `src/CsBotManager/MovementArbitrator.cs`, `MovementAuthorityIsolation.cs`, `Native/INativeBotMemoryBridge.cs`, `BotWeaponAuthorityGate.cs`, `SlotOwnershipLeaseView.cs` | Arbitragem única de movimento/olhar/botões, isolamento de memória `unsafe` (`AUTH-04`), gate de armas (`AUTH-03`) e projeção de ownership (`AUTH-05`) | `BotController v0.7.1`, `NativeLocomotionSlotStateStore` | Ponto único de aplicação física no `CCSBot` / `Usercmd` |
| **Combate & Percepção** | `CombatAdapter`, `ProDuelAndPreAimController`, `PerceptionAndIntelService` | `src/CsBotManager/CombatAdapter.cs`, `Combat/ProDuelAndPreAimController.cs`, `Perception/PerceptionAndIntelService.cs`, `BotAimImprover.dll` | Detecção legítima de ameaças (visão + áudio filtrado por smoke/oclusão), counter-strafe (`M1`), pré-mira contextual (`M2`), recuo de sniper (`M3`) | `BotWeaponAuthorityGate`, `MovementArbitrator` | Dispara `isCombatEmergency`, publica `CounterStrafe (4)` e alimenta `PositioningV4` |
| **Utilitárias** | `UtilityLineupTaskCoordinator`, `DeterministicUtilityThrowCoordinator`, `FlashSafetyPolicy` | `src/CsBotManager/Utility/*.cs` | Agendamento tático de smokes/flashes/molotovs/HEs, validação de segurança de aliados (`FlashSafetyPolicy`) e execução física determinística de arremesso | `UtilityLineupCatalog`, `MapUtilityTargetRegistry`, `MovementArbitrator` (`AntiFlashLookOverride`), `BotController v0.7.1` | Bloqueia escritas externas de arma durante frenagem/arremesso (`UTILITY_THROW_OR_BRAKE_LOCKED`) |
| **Objetivos / C4 / Macro** | `BotLocomotionDriver`, `SiteClearAndPlantController`, `CtRetakeAndDefuseBrain`, `PacingAndFallbackController`, `TrMacroPivotController`, `CtDefenseController`, `BuddyEntryAndTradeCoordinator` | `src/CsBotManager/BotLocomotionDriver.cs`, `Locomotion/BotLocomotionDriver.BombAndDefuse.cs`, `SiteClearAndPlantController.cs`, `CtRetakeAndDefuseBrain.cs`, `Tactics/BuddyEntryAndTradeCoordinator.cs` | Coordenação de ritmo/execute, pivot macro TR, plant (`InBombZone`), retake/defuse (`IN_USE`), trade humano/bot e fallback fora de V4 | `MapProfileManager`, `SectorClassifierRegistry`, `MovementArbitrator` | Publica `BombObjective (2)`, `TradeSpacing (6)`, `TacticalNavigation (9)` |
| **Dados de Mapa** | `MapProfileManager`, `SectorClassifierRegistry`, `MapTacticalCatalogRegistry`, `MapUtilityTargetRegistry`, `NavGraphFileLocator` | `src/CsBotManager/MapProfileManager.cs`, `src/CsBotManager/MapProfiles/*.json` | Desacoplamento multi-mapa (`MAP-01..07`): bombsites, setores, lineups, perfis CT V4 e nav graphs | Arquivos JSON em `MapProfiles/` | Consumido em leitura imutável (`ProfileIndexSnapshot` — `PERF-05`) |

---

## 2. Os 5 Fluxos Críticos do Sistema

### Fluxo 1 — Planejamento TR → Execução → Combate → Retomada / Handoff

```mermaid
flowchart LR
    IGL["TacticalUtilityIglEngine\nDecideRoundPlans (TAC-05)"] --> V4TR["PositioningV4 TR\nStart + Leases por Slot"]
    V4TR --> NAV["NavMesh + Steering +\nPortalTraversal"]
    NAV --> ISO["MovementAuthorityIsolation\n(UnsafeCcsBotMemoryBridge)"]
    V4TR --> CONT{"PositioningV4TacticalContinuity\nEvaluateBotTick"}
    CONT -->|"Sem ameaça"| NAV
    CONT -->|"Ameaça local"| PREEMPT["LocalCombatPreemption\n(JustSuspendedThisTick)\nLibera só o slot"]
    CONT -->|"Ameaça em corredor"| HOLD["TemporaryTeamHold\n(MaxTeamHoldTicks=224)"]
    CONT -->|"Multi-inimigo / crítico"| ADAPT["AdaptOrReplan / CollectiveAbort\nHandoff V4 -> Utility AI"]
    PREEMPT --> COMBAT["CombatAdapter +\nProDuelAndPreAimController"]
    COMBAT -->|"Histerese 48t limpa"| V4TR
    HOLD -->|"Timeout 224t (Risco TR-02)"| ADAPT
    ADAPT --> MACRO["PacingController +\nTrMacroPivot + C4 Plant"]
```

- **Ponto de atenção real (`TR-02`):** A transição `LocalCombatPreemption` → retomada já funciona (`3` retomadas reais na MR12 Pós-Onda 5, `ENEMY_VISIBLE_INTERRUPTION 9 -> 0`), mas `TemporaryTeamHold` expirando em `TEAM_HOLD_TIMEOUT` (`6/17`) e recuperações esgotadas (`6/17`) impediram a conversão até `PLAN_COMPLETED` (`0/17`).

---

### Fluxo 2 — Planejamento CT → Posicionamento → Hold → Rotação / Retake

```mermaid
flowchart LR
    IGL["TacticalUtilityIglEngine +\nFormationSeatAllocator (T1/T2)"] --> COMPAT{"EvaluateIglCtPlanCompatibilityForV4\n(EcoStack / 1-3-1 / Cheese?)"}
    COMPAT -->|"Diferido ao IGL"| LEG["CtDefenseController +\nBotLocomotionDriver"]
    COMPAT -->|"Compatível"| V4CT["PositioningV4 CT\n(WINDOW/MID/A/B/CONN/FLEX)"]
    V4CT --> HOLD["Chegada FinalSpot<=72u\nÂncora / Hold"]
    HOLD -->|"Pressão exclusiva 5s"| ROT["ReleaseSlotsForAuthorizedRotation\n(>=1 vivo por site)"]
    HOLD -->|"OnBombPlanted (AUTH-01)"| RETAKE["Cancelamento CT V4\nCtRetakeAndDefuseBrain"]
    HOLD -->|"Ameaça imediata\n(AUTH-06 8-args)"| COMBAT["CombatAdapter"]
    ROT --> LEG
    RETAKE --> DEFUSE["BotLocomotionDriver.BombAndDefuse\n(IsStopping=false + IN_USE)"]
```

- **Ponto de atenção real (`CT-01`):** A abertura CT V4 conclui de forma estável (`10/13` no Pós-Onda 5; `0` dual-owner), mas disciplina pós-abertura, cobertura contínua de `MID_CONTROL` e disciplina sob pressão assimétrica seguem monitoradas em `CT-01`.

---

### Fluxo 3 — NavMesh → Steering → MLMOVE → Recovery

```mermaid
flowchart LR
    GRAPH["NavMeshGraph\nCachedDirectedEdge (PERF-02)\nNavGraphFileLocator (MAP-03)"] --> STEER["CorridorSteering +\nCertifiedPortalTraversal"]
    STEER -->|"Macro / Portal"| ARB["MovementArbitrator\n(9 prioridades, 64 Hz)"]
    ML["MicroMoveEngine\nONNX 16 Hz -> interp 64 Hz\n(LocalMicroMove = 8)"] --> ARB
    STEER --> MON["PositioningV4StuckAndRecovery\nStuck=64t | Osc=128t | Yield=38t"]
    MON -->|"Detectado dentro do budget\n(PerPhase=1, Global=2)"| REC["Recovery Sub-Probe / Yield\n(Teto 48t)"]
    REC -->|"Retorno ao steering\n(Risco MOV-01!)"| STEER
    MON -->|"Budget esgotado"| FAIL["Fail-Closed Cancel\nV4_RECOVERY_BUDGET_EXHAUSTED\nRestaura Utility AI"]
```

- **Ponto de atenção real (`MOV-01`):** Mesmo após fechar portais específicos (`611->693`, `743->783`, `783->789`, `757->981`, `960->962`, `1468->1496`), novos portais exibem o mesmo padrão estrutural (`723->722` `5/6`, `722->724` `1/6`): após um recovery local, o steering realinha para a mesma obstrução/quina até esgotar o budget (`1/2`).

---

### Fluxo 4 — Seleção de Utilitária → Segurança → Lançamento

```mermaid
flowchart LR
    TRIG["Triggers: TryScheduleTeamLineupTasks |\nPacing Execute | LowHp HE | CT Audio"] --> LOCK{"IsSlotObjectiveOrLeaseLocked?\n(C4 / V4 crítico)"}
    LOCK -->|"Bloqueado"| SKIP["Rejeição segura"]
    LOCK -->|"Livre"| SAFE{"FlashSafetyPolicy (<=0.75s) +\nFLASH_THROWER_EXPOSED_OPEN_LOS +\nHE Wall Check 140u"}
    SAFE -->|"Inseguro"| BLOCK["Bloqueio fail-closed\n(Auditoria JSONL)"]
    SAFE -->|"Aprovado"| APPRO["Aproximação ao StandSpot\n(UtilityLineupTaskCoordinator)"]
    APPRO -->|"Contato inimigo"| CANCEL["Cancela task +\nRestaura arma"]
    APPRO -->|"Chegou no StandSpot"| THROW["DeterministicUtilityThrowCoordinator\nFrenagem + Mira + AntiFlashTurnAway\nBotController v0.7.1"]
```

- **Pontos de atenção reais (`UTL-01`, `UTL-02`, `UTL-03`):** Segurança está preservada (`0` aliados cegados acima do limite, `0` dano amigo de HE, `0` replays presos), mas a conversão orgânica de flashes coordenadas TR (`UTL-01`), diversidade defensiva CT (`UTL-02`) e avaliação de exposição do `StandSpot` (`UTL-03`) seguem abertas.

---

### Fluxo 5 — Autoridade → Aplicação Física (`OnTick` 64 Hz)

```mermaid
flowchart TD
    T0["1. Arbitrator.BeginTick (Collecting)"] --> T1["2. PositioningV4 TR + CT\n(EvaluateBotTick + Leases)"]
    T1 --> T2["3. OpeningCanary +\nUtilityTaskCoordinator.TrySchedule"]
    T2 --> T3["4. GrenadeWatchdog +\nMobilityController + CombatAdapter"]
    T3 --> T4["5. PacingController +\nLowHpFinisherHe"]
    T4 --> T5["6. BotLocomotionDriver.UpdateTick\nUtilityTask.OnTick -> MicroMoveEngine -> Bomb/Nav"]
    T5 --> T6["7. MovementArbitrator.ResolveAndApply\n(Prioridade 1..9 + AntiFlashLookOverride)"]
    T6 --> PHYS["8. Aplicação Física Única\nBotController v0.7.1 (Usercmd/Look/Buttons)\n+ UnsafeCcsBotMemoryBridge (CCSBot)"]
    PHYS --> AUD["9. SlotOwnershipLeaseView +\nBotWeaponAuthorityGate +\nTelemetria JSONL / Radar 21 Hz"]
```

---

## 3. Pontos de Acoplamento Sensíveis (Alto Blast Radius)

Qualquer alteração nos arquivos abaixo exige revisão integrada pelo **Integrador Central** (nunca modificação isolada por um único especialista):
1. `src/CsBotManager/CsBotManagerPlugin.cs` (`OnTick`, eventos de round/bomba/morte, inicialização de coordenadores).
2. `src/CsBotManager/MovementArbitrator.cs` e `src/CsBotManager/Locomotion/MovementArbitratorContracts.cs`.
3. `src/CsBotManager/MovementAuthorityIsolation.cs` e `src/CsBotManager/Native/INativeBotMemoryBridge.cs`.
4. `src/CsBotManager/BotWeaponAuthorityGate.cs` e `src/CsBotManager/SlotOwnershipLeaseView.cs`.
5. `src/CsBotManager/BotLocomotionDriver.cs` (coordenação entre `BombAndDefuse`, `UtilityTaskCoordinator`, `MicroMoveEngine` e `MovementArbitrator`).
6. `src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs` e `PositioningV4CtFullTeamPlannerAndCoordinator.cs`.
7. `src/CsBotManager/Perception/PerceptionAndIntelService.cs`.
