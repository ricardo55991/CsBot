# CsBot — Contratos Arquiteturais do Sistema (`CONTRACTS.md`)

- **Versão:** `1.0.0`
- **Natureza:** Auditoria arquitetural baseada diretamente no código-fonte atual (`src/CsBotManager/`).
- **Rótulo de revisão:** `AGENT_REVIEWED` (`APPROVED_BY_USER = FALSE`).
- **Regra de integridade:** Este documento distingue estritamente **`CURRENT_CONTRACT`** (comportamento efetivamente implementado e verificável no código atual) de **`PROPOSED_CONTRACT`** (evolução recomendada ainda **não** implementada). Nunca tratar um `PROPOSED_CONTRACT` como se já estivesse ativo em produção.

---

## 1. Mapa Resumido de Precedência e Autoridade (`CURRENT_CONTRACT`)

| Camada | Mecanismo Canônico | Ordem de Precedência Atual (Maior → Menor) | Arquivo Fonte |
|---|---|---|---|
| **Ownership de Slot (Projeção)** | `SlotOwnershipLeaseView` (`SlotOwnerKind`) | `BombObjective (1)` > `UtilityThrow (2)` > `PositioningV4Tr (3)` / `PositioningV4Ct (4)` > `OpeningCanary (5)` > `UtilityTask (6)` > `LegacyNav (7)` | `src/CsBotManager/SlotOwnershipLeaseView.cs` |
| **Intenção de Movimento (64 Hz)** | `MovementArbitrator` (`MovementIntentSource`) | `RoundLifecycle (1)` > `BombObjective (2)` > `Unstuck (3)` > `CounterStrafe (4)` > `EmergencyFallback (5)` > `TradeSpacing (6)` > `TeamDeparturePassiveHold (7)` > `MicroMove (8)` > `TacticalNavigation (9)` | `src/CsBotManager/Locomotion/MovementArbitratorContracts.cs` |
| **Escrita de Arma** | `BotWeaponAuthorityGate` | `isCombatEmergency == true` > `IsUtilityThrowOrBrakeLocked` (bloqueia externos) > Leases V4 (`TR` e `CT` devem autorizar) | `src/CsBotManager/BotWeaponAuthorityGate.cs` |
| **Ordem de Execução `OnTick`** | `CsBotManagerPlugin.OnTick` | `BeginTick` → `PositioningV4Tr` → `PositioningV4Ct` → `OpeningRouteCanary` → `UtilityTaskCoordinator.TrySchedule` → `GrenadeEquipWatchdog` → `MobilityController` → `CombatAdapter` → `PacingController` → `BotLocomotionDriver.UpdateTick` (`UtilityTask.OnTick` → `MicroMoveEngine` → `MovementArbitrator.ResolveAndApply`) | `src/CsBotManager/CsBotManagerPlugin.cs` |

---

## 2. Contrato 1 — PositioningV4 TR e CT

### `CURRENT_CONTRACT`
- **Arquivos:**
  - TR: `src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs`, `src/CsBotManager/PositioningV4/PositioningV4TacticalContinuity.cs`, `src/CsBotManager/PositioningV4/PositioningV4LifecycleContracts.cs`, `src/CsBotManager/PositioningV4/CsBotManagerPlugin.PositioningV4.cs`.
  - CT: `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtFullTeamPlannerAndCoordinator.cs`, `src/CsBotManager/PositioningV4/CtFullTeam/CsBotManagerPlugin.PositioningV4CtFullTeam.cs`.
- **Produtores:** `CsBotManagerPlugin` (início no `OnRoundFreezeEnd` via `TryStartPositioningV4FullRouteOnFreezeEnd` e `TryStartPositioningV4CtFullTeamOnFreezeEnd`; alimentação de sensores e `tickPlayersCached` a cada tick).
- **Consumidores:** `MovementAuthorityIsolation` (aplicação de movimento isolado/NavMesh), `BotWeaponAuthorityGate` (consultas de autorização de arma), `SlotOwnershipLeaseView` (projeção de ownership), `BotLocomotionDriver` / `MicroMoveEngine` (supressão ou handoff V4→V3).
- **Ownership:**
  - Exclusivo por slot enquanto o slot está em `_leasedSlots` e fora de `_tombstonedSlots` / suspensão local.
  - Verificação cruzada `externalOwnerCheck` impede que TR V4, CT V4 e `OpeningCanary` detenham o mesmo slot simultaneamente (`HasDoubleOwnership == false`).
- **Preempções:**
  - **Bomba plantada (`OnBombPlanted`):** preempta simetricamente CT V4 e TR V4 (`AUTH-01` + `AUTH-05`).
  - **Morte do bot (`OnPlayerDeath`):** liberação imediata do slot sem duplo restore (`AUTH-05`).
  - **Continuidade tática TR (`PositioningV4TacticalContinuityEvaluator`):** substituiu o aborto coletivo instantâneo por decisão contextual (`ContinuePlan`, `LocalCombatPreemption`, `TemporaryTeamHold`, `AdaptOrReplan`, `CollectiveAbort`) com constantes reais:
    - `ResumeHysteresisTicks = 48`
    - `MaxLocalPreemptionTicks = 256`
    - `MaxTeamHoldTicks = 224`
    - `MaxPreemptionsPerPlanSlot = 3`
    - `RecentDamageWindowSeconds = 1.25f`
    - `CriticalSoundThreatDistUnits = 450.0f`
    - `MultiEnemyReplanRangeUnits = 900.0f`
    - `PartnerCombatFarOpenDistUnits = 500.0f`
  - **Compatibilidade IGL CT (`EvaluateIglCtPlanCompatibilityForV4`):** difere planos `Eco Stack`, `1-3-1` e `Cheese` ao IGL em vez de forçar V4 CT; rotações autorizadas usam `TryGetExclusivePressureSite` (janela `5s`) e `ReleaseSlotsForAuthorizedRotation` preservando mínimo de 1 bot vivo por lado sem inflar `MemberLosses`.
- **Transições de Ciclo de Vida (`PositioningV4TeamExecutionLifecycle`):**
  - `GlobalTacticalDeadlineMs = 38000.0`, `FrozenV3RouteTimeoutMs = 18000.0`, `OpeningPhaseDeadlineMs = 14000.0`, `StagingApproachDeadlineMs = 18000.0`, `StagingReadyHoldDeadlineMs = 3000.0`, `ReadyDwellMs = 2500.0`, `MaxOneTickQuantizationMs = 16.0`.
  - No `JustSuspendedThisTick` (preempção local TR), o slot solta autoridade naquele mesmo tick para combate/Utility AI imediato.
- **Invariantes:**
  - `0` dual-ownership (`TR V4` vs `CT V4` vs `Canary`).
  - `0` leases ativos após `OnRoundEnd`, `OnMapStart`, `Unload` ou morte.
  - Decisões usam exclusivamente percepção legítima (`PerceptionAndIntelService` / `CombatThreatDetector` overload de 8 args).

### `PROPOSED_CONTRACT` *(NÃO IMPLEMENTADO)*
- Contrato explícito de **resolução de `TemporaryTeamHold` → retomada ou progressão coordenada** (evitando expiração em `TEAM_HOLD_TIMEOUT` que contribuiu para `0/17` planos TR concluídos no Fechamento Pós-Onda 5 — ver `TR-02`).
- Handoff formal e mensurável de `AdaptOrReplan` para `TrMacroPivotController` / Utility AI preservando intenção de site, portador de C4 e cobertura complementar sem "vazio tático" entre planos.

---

## 3. Contrato 2 — MLMOVE (`MicroMoveEngine`)

### `CURRENT_CONTRACT`
- **Arquivos:** `src/CsBotManager/MicroMoveEngine.cs`, modelo ONNX protegido `mlmove_de_mirage.onnx`.
- **Produtores:** `BotLocomotionDriver.UpdateTick` (Etapa A, invoca `MicroMoveEngine.UpdateTick` a 64 Hz com inferência ONNX a `16 Hz` e interpolação nos ticks intermediários).
- **Consumidores:** `MovementArbitrator` (publica intenção com `MovementIntentSource.MicroMove = 8` e `MovementScope.LocalMicroMove`).
- **Dimensões e Invariantes do Modelo:**
  - `MaxPlayers = 10`, `FeatureDim = 18`, `HorizonsCount = 3`, `ActionSpaceSize = 97`.
  - Inferência estritamente livre de `NaN`/`Inf` (`0` falhas toleradas).
- **Preempções:**
  - Suprimido quando `IsUtilityTaskActive(slot)` / `IsUtilityTaskBrakingOrThrowing(slot)` está ativo, ou quando o slot possui lease exclusivo de `PositioningV4` / `BombObjective` / `UtilityThrow`, ou quando fontes de prioridade `1..7` vencem no `MovementArbitrator`.
- **Invariantes:**
  - Nunca substitui macro-navegação autoritativa (`NavMesh` / `PositioningV4`); opera como refinamento local (`LocalMicroMove`).
  - Nunca pode ter sua frequência de `16 Hz` reduzida silenciosamente ou seu arquivo `.onnx` modificado sem protocolo Regra 06.

### `PROPOSED_CONTRACT` *(NÃO IMPLEMENTADO)*
- Exposição de contrato de confiança/desacordo entre vetor `MLMOVE` e corredor `NavMesh` para telemetria diagnóstica (sem substituir o modelo ou criar controlador paralelo).

---

## 4. Contrato 3 — MovementArbitrator

### `CURRENT_CONTRACT`
- **Arquivos:** `src/CsBotManager/MovementArbitrator.cs`, `src/CsBotManager/Locomotion/MovementArbitratorContracts.cs`.
- **Produtores:** Todos os subsistemas de movimento e olhar (`BotLocomotionDriver`, `MicroMoveEngine`, `CombatAdapter`, `ProDuelAndPreAimController`, `UtilityLineupTaskCoordinator`, `PositioningV4`, `PacingAndFallbackController`).
- **Consumidores:** Engine física / `BotController v0.7.1` / `CCSBot` (aplicação única no final da janela em `ResolveAndApply`).
- **Ciclo de Janela (`ArbitrationWindowPhase`):** `NotStarted` → `Collecting` (`BeginTick`) → `Resolved` → `Applied` → `Closed`.
  - Intenções publicadas após resolução são rejeitadas ou enfileiradas para o próximo tick conforme `IntentPublishChannel` (`ExpectedBetweenTicks` vs `UnexpectedAfterResolution`).
- **Prioridades de Movimento (`MovementIntentSource`, menor = maior prioridade):**
  1. `RoundLifecycle = 1`
  2. `BombObjective = 2`
  3. `Unstuck = 3`
  4. `CounterStrafe = 4`
  5. `EmergencyFallback = 5`
  6. `TradeSpacing = 6`
  7. `TeamDeparturePassiveHold = 7`
  8. `MicroMove = 8`
  9. `TacticalNavigation = 9`
- **Autoridade de Olhar e Anti-Flash (`AUTH-02`):**
  - `AntiFlashLookOverride` gerenciado por slot (`SetAntiFlashLookOverride`, `ApplyStandaloneAntiFlashLookIfEligible`, `ComputeSmoothAntiFlashStepAngles`), inclusive para bots fora de `_botStates` (`CopySlotsWithCollectingIntentsOrAntiFlashInto`).
  - `ImmediateThreatLookOnly` (`LocalMicroMove`) realiza merge com `CounterStrafe` sem sobrescrever `bot.LookAtSpot` por writers externos concorrentes.
- **Invariantes:**
  - Resolução determinística sem alocações por tick em caminho quente (`StableInsertionSort`, buffers reutilizados — `PERF-02`).
  - Uma única decisão vencedora aplicada por bot por tick.
  - Nenhum controlador externo pode escrever `bot.LookAtSpot` / `IsStopping` diretamente ignorando o árbitro (`AUTH-02`).

### `PROPOSED_CONTRACT` *(NÃO IMPLEMENTADO)*
- Registro estruturado de "conflito de direção" (quando `Unstuck` ou `Recovery` publica vetor quase oposto ao próximo tick de `TacticalNavigation`, contribuindo para retorno ao mesmo obstáculo — investigação `MOV-01`).

---

## 5. Contrato 4 — MovementAuthorityIsolation e INativeBotMemoryBridge

### `CURRENT_CONTRACT`
- **Arquivos:** `src/CsBotManager/MovementAuthorityIsolation.cs`, `src/CsBotManager/Native/INativeBotMemoryBridge.cs` (`UnsafeCcsBotMemoryBridge`), `src/CsBotManager/Native/NativeLocomotionSlotStateStore.cs`, `src/CsBotManager/PositioningV4/PositioningV4NativeLocomotionSuppressionLease.cs`.
- **Produtores:** `PositioningV4` (TR e CT), `OpeningRouteCanary`, `BotLocomotionDriver`.
- **Consumidores:** Memória nativa de `CCSBot` (`server.dll`) exclusivamente via `INativeBotMemoryBridge` (`UnsafeCcsBotMemoryBridge.Instance`).
- **Encapsulamento `unsafe` (`AUTH-04` / Onda 5):**
  - Todo código `unsafe` e os `21` offsets verificados (`OffsetIdleState = 0x218` até `OffsetPathIndex = 0x4f00`) residem exclusivamente em `UnsafeCcsBotMemoryBridge`.
  - Estado por slot (10 dicionários) isolado em `NativeLocomotionSlotStateStore`.
  - `TryVerifyServerDllSha256` provê checagem determinística de integridade de `server.dll`.
- **Invariantes:**
  - Proibido adicionar código `unsafe` ou offsets literais fora de `UnsafeCcsBotMemoryBridge`.
  - Todo lease de supressão nativa deve ser restaurado (`FallbackRestored`) no encerramento, morte, preempção por bomba ou cancelamento.
  - Nunca usar teleporte em gameplay para contornar falha de navegação.

### `PROPOSED_CONTRACT` *(NÃO IMPLEMENTADO)*
- Verificação automática de `TryVerifyServerDllSha256` no boot do plugin em modo fail-closed (desativando escritas diretas de offset se `server.dll` mudar após atualização da Valve).

---

## 6. Contrato 5 — BotWeaponAuthorityGate

### `CURRENT_CONTRACT`
- **Arquivos:** `src/CsBotManager/BotWeaponAuthorityGate.cs`, `src/CsBotManager/PositioningV4/PositioningV4WeaponAuthority.cs`, `src/CsBotManager/PositioningV4/PositioningV4WeaponPolicyController.cs`.
- **Produtores / Chamadores:** `CombatAdapter`, `EconomyManager`, `BotLocomotionDriver`, `UtilityLineupTaskCoordinator`, `PositioningV4` (TR e CT).
- **Consumidores:** Coordenadores V4 (`CanTrV4ExternalWrite`, `CanCtV4ExternalWrite`, `TryAuthorizeV4ExternalWrite`) e estado de utilitária (`IsUtilityThrowOrBrakeLocked`).
- **Separação Obrigatória (`AUTH-03`):**
  - `CanExternalWriterModify(slot, writerId, isCombatEmergency)`: consulta **pura read-only**; nunca incrementa contadores de supressão nem altera leases.
  - `TryAuthorizeWrite(slot, writerId, isCombatEmergency, tick, detail)`: tentativa real imediatamente antes do comando de troca de arma; registra `WriteAttemptsAuthorized` ou `WriteAttemptsSuppressed` + histórico circular (`MaxRecentSuppressionEvents = 64`).
- **Precedência:**
  1. `isCombatEmergency == true` → sempre autorizado, notificando V4 para preempção imediata.
  2. `IsUtilityThrowOrBrakeLocked(slot) == true` → suprimido (`UTILITY_THROW_OR_BRAKE_LOCKED`).
  3. Leases V4 TR e CT → ambos devem permitir (`trOk && ctOk`), senão suprimido (`V4_WEAPON_AUTHORITY_LEASE`).
- **Invariantes:**
  - Nenhum writer de arma pode chamar `Equip`/`slot*` pulando `TryAuthorizeWrite`.
  - Consultas especulativas não podem poluir `WriteAttemptsSuppressed`.

### `PROPOSED_CONTRACT` *(NÃO IMPLEMENTADO)*
- Nenhuma lacuna estrutural crítica aberta no gate; apenas manter cobertura de regressão e corrigir seleção de bot não-C4 no harness `W4F4` (`QA-01`).

---

## 7. Contrato 6 — SlotOwnershipLeaseView

### `CURRENT_CONTRACT`
- **Arquivo:** `src/CsBotManager/SlotOwnershipLeaseView.cs`.
- **Produtores:** `CsBotManagerPlugin` (consulta os estados reais dos coordenadores existentes e registra eventos de liberação: `RecordLifecycleRelease`, `RecordDeathImmediateRelease`, `RecordBombPlantedTrRelease`, `RecordBombInteractRelease`).
- **Consumidores:** Auditoria de autoridade (`AUTH_SUMMARY`), diagnóstico de duplo ownership e testes de regressão `AUTH-05`.
- **Precedência de Projeção:**
  `BombObjective (1)` > `UtilityThrow (2)` > `PositioningV4Tr (3)` > `PositioningV4Ct (4)` > `OpeningCanary (5)` > `UtilityTask (6)` > `LegacyNav (7)`.
- **Detecção de Conflito:**
  `exclusiveCount = (isV4TrOwned ? 1 : 0) + (isV4CtOwned ? 1 : 0) + (isOpeningCanaryOwned ? 1 : 0)`; se `exclusiveCount > 1`, incrementa `DoubleOwnershipConflictsDetected`.
- **Invariantes:**
  - É uma **projeção determinística** sobre os coordenadores reais — **não** pode se tornar um segundo gerenciador de leases paralelo.
  - `DoubleOwnershipConflictsDetected` deve permanecer `0` em partidas reais e cenários controlados.

### `PROPOSED_CONTRACT` *(NÃO IMPLEMENTADO)*
- Estender a projeção para também auditar sobreposição transitória entre `LocalCombatPreemption` (TR V4 suspenso) e `UtilityTask` / `BombObjective` no mesmo tick (rastreabilidade de `TR-02`).

---

## 8. Contrato 7 — IGL e Planejamento Tático

### `CURRENT_CONTRACT`
- **Arquivos:** `src/CsBotManager/TacticalUtilityIglEngine.cs`, `src/CsBotManager/Domain/TeamPlanStore.cs`, `src/CsBotManager/PacingAndFallbackController.cs`, `src/CsBotManager/TrMacroPivotController.cs`, `src/CsBotManager/CtDefenseController.cs`, `src/CsBotManager/Tactics/BuddyEntryAndTradeCoordinator.cs`, `src/CsBotManager/Tactics/FormationSeatAllocator.cs`, `src/CsBotManager/MapProfileManager.cs`.
- **Produtores:** `CsBotManagerPlugin` no início de round (`DecideRoundPlans`, `ValidateOrDowngradeTrPlanPostBuy`, `ApplyCheesePlayOverlayToTeamPlan` — `TAC-05`), eventos de combate/percepção (`PerceptionAndIntelService`), comandos do jogador humano (chat/radar).
- **Consumidores:** `PositioningV4` (TR e CT), `BotLocomotionDriver`, `UtilityLineupTaskCoordinator`, `PacingAndFallbackController`, `LiveRadarTelemetryService`.
- **Regras Implementadas:**
  - `TAC-05`: `DecideRoundPlans` é sempre chamado a cada round (mesmo em `IsCheesePlay`), gerando `decision_id` único para CT e TR.
  - `T1`/`T2`: `FormationSeatAllocator` otimiza distribuição de assentos considerando humano CT (sem impor `2-1-2` universalmente e sem podar bônus negativos de AWP).
  - `MAP-01`..`MAP-07`: resolução de bombsites, setores (`SectorClassifierRegistry`), alvos de utilitária (`MapUtilityTargetRegistry`) e catálogo tático (`MapTacticalCatalogRegistry`) desacoplados de hardcodes diretos de Mirage.
  - `T3`/`T4`: `BuddyEntryAndTradeCoordinator` reconhece entrada humana contextual e coordena trader elegível.
- **Invariantes:**
  - Planos CT e TR são estritamente isolados (`GetIsolatedPlanForTeam`): nenhum time consulta o plano do adversário.
  - Proibido usar informações ocultas dos inimigos (posições, economia privada, tática adversária) para decidir plano ou pivot.

### `PROPOSED_CONTRACT` *(NÃO IMPLEMENTADO)*
- Contrato unificado de **re-entrada de objetivo** após `AdaptOrReplan` / `TEAM_HOLD_TIMEOUT` entre `PositioningV4 TR`, `PacingAndFallbackController` e `TrMacroPivotController` (endereçando `TR-01`, `TR-02`, `TR-03`).
- Governança de diversidade de setups e rotações CT sob pressão assimétrica sem colapsar `WINDOW_CONTROL` / `MID_CONTROL` (`CT-01`).

---

## 9. Contrato 8 — Utility AI e Utilitárias

### `CURRENT_CONTRACT`
- **Arquivos:** `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs`, `src/CsBotManager/Utility/DeterministicUtilityThrowCoordinator.cs`, `src/CsBotManager/Utility/FlashSafetyPolicy.cs`, `src/CsBotManager/Utility/UtilityLineupCatalog.cs`, `src/CsBotManager/Utility/UtilityLineupTacticalEvaluator.cs`.
- **Produtores:** `CsBotManagerPlugin.OnTick` (`TryScheduleTeamLineupTasks`), `PacingAndFallbackController.UpdateExecuteSupportUtilityTick`, `TryDispatchLowHpFinisherHe`, gatilhos de áudio CT (`TryResolveAudioSectorAt` + `IsThickWallAcousticOcclusion`).
- **Consumidores:** `BotLocomotionDriver` (aproximação ao `StandSpot`), `DeterministicUtilityThrowCoordinator` (frenagem, mira balística e lançamento via `BotController v0.7.1`), `MovementArbitrator` (`SetAntiFlashLookOverride`).
- **Regras de Segurança (`FlashSafetyPolicy` + Guards Físicos):**
  - `MaxSafeAllyBlindDurationSeconds = 0.75f`, `BlindMaxCheckDistanceUnits = 1650.0f`, `HardCloseProximityUnits = 300.0f`, `ExposedForwardDotThreshold = -0.08f`.
  - Guard `FLASH_THROWER_EXPOSED_OPEN_LOS` bloqueia auto-cegueira em linha de visão aberta.
  - `AntiFlashTurnAway` aplica giro suave via `MovementArbitrator` antes da detonação.
  - `hegrenade` executa checagem de obstrução frontal (`140u`) com fallback de arco raso `-14°` *fail-closed* (`HE_SAFETY_UNPROVEN_PRESERVED`).
- **Preempções:**
  - `IsSlotObjectiveOrLeaseLocked` impede agendamento que roube bot em C4/defuse/lease crítico.
  - Contato inimigo imediato cancela preparo de utilitária e restaura arma primária via `BotWeaponAuthorityGate`.
- **Invariantes:**
  - `0` inconsistências físicas não explicadas (`FL_ONGROUND`, `OriginDriftUnits`).
  - `0` replays presos (`stuck_replay = 0`).
  - Nunca relaxar `FlashSafetyPolicy` ou forçar `IsEnemyVisible` para aumentar taxa de lançamento.

### `PROPOSED_CONTRACT` *(NÃO IMPLEMENTADO)*
- Validação formal de **segurança da origem de lançamento** (`StandSpot` exposto a linha de fogo conhecida ou sem cobertura de aliado) antes de agendar/manter lineup (`UTL-03`).
- Melhoria da taxa orgânica de flashes coordenadas TR e utilitárias defensivas CT sem relaxar `MaxSafeAllyBlindDurationSeconds` (`UTL-01`, `UTL-02`).

---

## 10. Contrato 9 — CombatAdapter, Percepção e Mira

### `CURRENT_CONTRACT`
- **Arquivos:** `src/CsBotManager/CombatAdapter.cs`, `src/CsBotManager/Combat/ProDuelAndPreAimController.cs`, `src/CsBotManager/Perception/PerceptionAndIntelService.cs`, binário nativo `BotAimImprover.dll` (gerenciado com checksum em manifesto).
- **Produtores:** `CsBotManagerPlugin.OnTick` (passa `freeAliveBots` e `tickPlayersCached`), eventos do jogo (`weapon_fire`, `player_hurt`, `player_footstep`, `grenade_detonate`, `smokegrenade_detonate`).
- **Consumidores:** `MovementArbitrator` (`CounterStrafe = 4`, `ImmediateThreatLookOnly`), `BotWeaponAuthorityGate` (`isCombatEmergency = true`), `PositioningV4` (sinais de `enemyVisible`, `hasContact`, `tookDamage`, `criticalSound`), `TrMacroPivotController` / `CtDefenseController`.
- **Regras Implementadas:**
  - `CombatThreatDetector.FindImmediateThreat` (overload canônico de 8 args) consulta `PerceptionAndIntelService` respeitando smokes (`IsSegmentOccludedByAnySmoke`) e filtrando `AudioInvestigation` (`AUTH-06`).
  - `ProDuelAndPreAimController`: pré-mira contextual (`M2`), counter-strafe com verificação de velocidade real (`M1`, velocidade indisponível não vira zero), recuo de sniper pós-disparo (`M3`) e telemetria sem contaminação não-balística (`M4`).
- **Invariantes:**
  - **Zero conhecimento privilegiado:** nenhuma decisão de combate, mira ou rotação pode ler coordenadas de inimigos não vistos/não ouvidos legitimamente (`hidden_enemy_coords_exposed == false`).
  - `BotAimImprover.dll` não pode ser substituído ou patcheado sem autorização explícita e Regra 06.

### `PROPOSED_CONTRACT` *(NÃO IMPLEMENTADO)*
- Exposição de contrato explícito de "risco de re-engajamento imediato" para alimentar a transição `LocalCombatPreemption` → `Resume` no TR V4 (reduzindo oscilação `PREEMPTION_OSCILLATION_LIMIT` em `TR-02`).

---

## 11. Contrato 10 — Objetivos e C4 (Plant, Retake e Defuse)

### `CURRENT_CONTRACT`
- **Arquivos:** `src/CsBotManager/SiteClearAndPlantController.cs`, `src/CsBotManager/CtRetakeAndDefuseBrain.cs`, `src/CsBotManager/BotLocomotionDriver.cs`, `src/CsBotManager/Locomotion/BotLocomotionDriver.BombAndDefuse.cs`, `src/CsBotManager/Diagnostics/DefuseTraceWriter.cs`.
- **Produtores:** `BotLocomotionDriver.UpdateTick`, eventos `OnBombPlanted`, `OnBombBegindefuse`, `OnBombAbortdefuse`, `OnBombDefused`, `OnBombDropped`, `OnBombPickup`.
- **Consumidores:** `MovementArbitrator` (`MovementIntentSource.BombObjective = 2`), `SlotOwnershipLeaseView` (`SlotOwnerKind.BombObjective = 1`), `BotController v0.7.1` (`InjectUsercmd` para `IN_USE`).
- **Regras Físicas Verificadas:**
  - **Plant:** elegibilidade espacial autoritativa é `pawn.InBombZone == true` (nunca apenas distância geométrica `<= 120u`). `ResolveEffectiveC4TargetSite` evita perda por tempo (`TargetSaved`) quando o portador está próximo do outro bombsite sem tempo hábil para cruzar o mapa (`TAC-04`).
  - **Defuse (`AUTH-07`):** preserva `IsStopping = false` durante aproximação/interação com a C4 e mantém `IN_USE` via `BotController v0.7.1` sem interrupção espúria por troca de arma.
- **Preempções:**
  - `BombObjective` (prioridade `2`) prevalece sobre `Unstuck`, `CounterStrafe`, `MicroMove` e `TacticalNavigation`, sendo superado apenas por `RoundLifecycle = 1`.
  - Ao plantar a C4, `OnBombPlanted` libera imediatamente leases TR V4 e CT V4 (`AUTH-01`/`AUTH-05`).
- **Invariantes:**
  - Portador de C4 não pode ficar travado em `HoldStop` fora de `InBombZone`.
  - Troca de portador ou queda da C4 deve atualizar autoridade no mesmo round sem deixar slot órfão.

### `PROPOSED_CONTRACT` *(NÃO IMPLEMENTADO)*
- Sincronização explícita de **cobertura de plant/defuse** com `PositioningV4` / `BuddyEntryAndTradeCoordinator` quando o portador entra no site após handoff V4→V3 (`TR-03`).

---

## 12. Contrato 11 — NavMesh e Recovery

### `CURRENT_CONTRACT`
- **Arquivos:** `src/CsBotManager/NavMeshGraph.cs`, `src/CsBotManager/PositioningV4/PositioningV4StuckAndRecoveryController.cs`, `src/CsBotManager/PositioningV4/PositioningV4CertifiedPortalTraversalController.cs`, `src/CsBotManager/PositioningV4/PositioningV4CorridorSteeringController.cs`, `src/CsBotManager/PositioningV4/PositioningV4GlobalRouteCertifier.cs`.
- **Produtores:** `PositioningV4` (TR e CT) e `BotLocomotionDriver` (consultas de rota e projeção).
- **Consumidores:** `MovementAuthorityIsolation` (alvo de movimento / portal), `PositioningV4TeamPlannerAndCoordinator` (decisão de cancelamento *fail-closed* quando o budget de recovery se esgota).
- **Constantes de Budget e Detecção (`CURRENT_CONTRACT` — CONGELADAS contra relaxamento artificial):**
  - `MaxRecoveriesPerPhase = 1`
  - `MaxRecoveriesGlobal = 2`
  - `BodyBlockDistanceThresholdUnits = 48.0`
  - `BodyBlockContinuousWindowTicks = 16`
  - `MaxBodyBlockYieldTicks = 38`
  - `StuckContinuousTicksThreshold = 64`
  - `OscillationNetRadiusUnits = 28.0`
  - `OscillationContinuousTicksThreshold = 128`
- **Otimização e Localização Multi-Mapa (`PERF-02` + `MAP-03`):**
  - `NavMeshGraph` usa `CachedDirectedEdge` (`6.381` arestas em `de_mirage`) e `NavGraphFileLocator` com `RegisterSearchDirectory(ModuleDirectory)` (zero paths absolutos hardcoded).
  - `ProjectPoint` (sem cache global ilimitado) é obrigatório para bots móveis (`PERF-03`).
- **Comportamento Fail-Closed Atual:**
  - Ao detectar stuck/oscilação/body-block além do limite, o controlador executa recovery (`_P1`, sub-probes, desvio lateral ou yield) dentro do teto de `48` ticks.
  - Se o bot exaurir `MaxRecoveriesPerPhase (1)` ou `MaxRecoveriesGlobal (2)`, o plano encerra *fail-closed* com `V4_RECOVERY_BUDGET_EXHAUSTED` (ou `STUCK_INSIDE_NARROW_CHOKE_CANCEL_FAIL_CLOSED`), restaurando a Utility AI.
- **Invariantes:**
  - **Proibido** aumentar `MaxRecoveriesPerPhase`, `MaxRecoveriesGlobal`, `MaxBodyBlockYieldTicks` ou `StuckContinuousTicksThreshold` para "esconder" falhas de navegação.
  - **Proibido** desabilitar validação de conectividade NavMesh ou usar teleporte em partida.

### `PROPOSED_CONTRACT` *(NÃO IMPLEMENTADO)*
- **Contrato de persistência pós-recovery entre `StuckAndRecovery` e `CorridorSteering` / `PortalTraversal`:** após um desvio lateral bem-sucedido de obstáculo/quina, o steering não deve realinhar imediatamente para o mesmo ponto bloqueado que originou o stuck (`MOV-01` — evidenciado por `723->722` `[5/6]`, `722->724` `[1/6]` e `1139->1219` `[1]` no Fechamento Pós-Onda 5).
- **Histerese de alternância de sub-alvo / memória temporária de quina bloqueada por portal** (mecanismo geral por classe geométrica, não patch específico de ID de portal de Mirage).
