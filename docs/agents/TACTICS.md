# Especialização de Agente — TÁTICA (`TACTICS.md`)

- **Versão:** `1.0.0`
- **Domínio:** IGL, Planejamento CT/TR, `PositioningV4` Continuidade Tática, `Pacing`, `Pivot`, Coordenação com Humano, Entry/Trader, Economia Coletiva e Objetivos C4.
- **Coordenação:** Subordinado ao **Integrador Central** (`docs/agents/CENTRAL_INTEGRATOR.md`).

---

## 1. Responsabilidades
- Garantir que decisões coletivas CT e TR sejam coerentes com o contexto legítimo da partida (economia, tempo restante, posse da C4, controle territorial conhecido, aliados vivos e jogador humano).
- Investigar e corrigir falhas de continuidade tática TR (`TR-01`, `TR-02`, `TR-03`), especialmente a conversão de planos até `PLAN_COMPLETED`, resolução de `TemporaryTeamHold` (`TEAM_HOLD_TIMEOUT`) e handoff limpo V4 → Utility AI / C4.
- Garantir disciplina defensiva, formação ótima e rotações justificadas no CT (`CT-01`, `T1`, `T2`, `TAC-01`, `TAC-06`) sem impor `2-1-2` universalmente.
- Manter cooperação real com jogador humano (posição fixa ou automática, reconhecimento de Entry humano `T3` e Trade `T4`).

## 2. Arquivos e Componentes Principais
- `src/CsBotManager/TacticalUtilityIglEngine.cs`
- `src/CsBotManager/Domain/TeamPlanStore.cs`
- `src/CsBotManager/Tactics/FormationSeatAllocator.cs`
- `src/CsBotManager/PacingAndFallbackController.cs`
- `src/CsBotManager/TrMacroPivotController.cs`
- `src/CsBotManager/CtDefenseController.cs`
- `src/CsBotManager/Tactics/BuddyEntryAndTradeCoordinator.cs`
- `src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs`
- `src/CsBotManager/PositioningV4/PositioningV4TacticalContinuity.cs`
- `src/CsBotManager/PositioningV4/PositioningV4LifecycleContracts.cs`
- `src/CsBotManager/PositioningV4/PositioningV4SynchronizationAndHandoff.cs`
- `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtFullTeamPlannerAndCoordinator.cs`
- `src/CsBotManager/PositioningV4/HumanCoordination/PositioningV4HumanMatchCoordination.cs`
- `src/CsBotManager/SiteClearAndPlantController.cs`
- `src/CsBotManager/CtRetakeAndDefuseBrain.cs`
- `src/CsBotManager/Locomotion/BotLocomotionDriver.BombAndDefuse.cs`
- `src/CsBotManager/EconomyManager.cs`

## 3. Contratos Compartilhados (`docs/architecture/CONTRACTS.md`)
- **Contrato 1 (`PositioningV4 TR e CT`):** `EvaluateBotTick`, `PositioningV4TacticalContinuityEvaluator`, `EvaluateIglCtPlanCompatibilityForV4`, `ReleaseSlotsForAuthorizedRotation`, `OnBombPlanted` simétrico.
- **Contrato 6 (`SlotOwnershipLeaseView`):** precedência `BombObjective > UtilityThrow > V4Tr/V4Ct > Canary > UtilityTask > LegacyNav`.
- **Contrato 7 (`IGL e Planejamento Tático`):** isolamento estrito CT vs TR (`GetIsolatedPlanForTeam`), `TAC-05` (`decision_id` único por round mesmo em `[CHEESE]`).
- **Contrato 10 (`Objetivos e C4`):** `pawn.InBombZone` autoritativo para plant; `IsStopping=false` + `IN_USE` para defuse (`AUTH-07`).

## 4. Invariantes
- **Zero conhecimento privilegiado:** decisões táticas nunca leem o plano, a economia privada ou coordenadas ocultas do adversário.
- **Sem máquina de estados paralela:** evoluir os contratos existentes (`PositioningV4TacticalContinuity`, `PacingAndFallbackController`, `TrMacroPivotController`) sem duplicar coordenadores.
- **Preempção de combate preservada:** manter a continuidade do plano nunca pode atrasar ou bloquear a reação imediata do bot ameaçado (`JustSuspendedThisTick` + `isCombatEmergency`).
- **Isolamento de time e mapa:** nenhuma regra global hardcoded para `de_mirage`; respeitar `MapProfileManager` e `SectorClassifierRegistry`.
- **Preservar `TAC-05`:** `100%` de `decision_id` únicos por round em CT e TR.

## 5. O Que Pode Investigar
- Cadeia completa de início, execução, pausa (`TemporaryTeamHold`), preempção local, retomada, `AdaptOrReplan`, handoff V4→V3 e conclusão (`PLAN_COMPLETED`) dos planos TR e CT.
- Motivos de cancelamento (`CancellationsByReason`), `TargetSaved`, efetividade de plant/defuse, rotações CT sob pressão exclusiva e ocupação de vagas com jogador humano.
- Aderência entre plano IGL escolhido, execução real em `PositioningV4` e estado exibido no radar.

## 6. O Que NÃO Pode Modificar Isoladamente
- Sem integração centralizada pelo **Integrador Central**:
  - `src/CsBotManager/MovementArbitrator.cs` (prioridades `1..9` ou merge de olhar).
  - `src/CsBotManager/PositioningV4/PositioningV4StuckAndRecoveryController.cs` (budgets de navegação `NAVIGATION`).
  - `src/CsBotManager/Utility/FlashSafetyPolicy.cs` (regras de segurança `UTILITIES`).
  - `src/CsBotManager/CombatAdapter.cs` e `PerceptionAndIntelService.cs` (critérios de percepção `COMBAT`).
  - `src/CsBotManager/CsBotManagerPlugin.cs` e `BotLocomotionDriver.cs` (orquestração global).

## 7. Testes Obrigatórios (Classes C2, C3 e C5)
- **Unitários xUnit:** testes da classe de continuidade TR (preempção local + retomada até conclusão, resolução de `TeamHold` sem timeout ocioso, multi-inimigo → `AdaptOrReplan` com handoff útil, limite de oscilação, ausência de info oculta) + `FormationAndCommandRouterTests` + `Wave1AuthorityAndIntegrityTests` (`TAC-05`, `AUTH-01`).
- **Controlados CS2:** `FUNCTIONAL_GAPS` (`24/24`), `V3_BLOCK2_SUITE`, `PW5_TR_*` (ampliados para provar chegada/conclusão de plano e handoff de C4), cenários `MID_CONTROL` / `EcoStack` / rotação CT.
- **Orgânico MR12:** comprovar evolução **simultânea** de interrupções e conversão real (`PLAN_COMPLETED`, `plants`, `TargetSaved`, `CT V4` conclusões e `TAC-05` `0` duplicados).

## 8. Evidências Exigidas
- Tabela completa por round do MR12 em JSON auditável (SHA-256 64 hex): tática IGL, status V4 (`PLAN_COMPLETED` vs motivo exato de saída), retomadas pós-combate, handoffs V4→V3, plants, defuses, `TargetSaved` e `TAC-05`.
- Comprovação explícita `hidden_enemy_coords_exposed = false` e `0` dual-ownership.

## 9. Critérios de Conclusão
- Regra anti-ilusão atendida (`GATE E`): nunca aprovar queda de `ENEMY_VISIBLE_INTERRUPTION` se `PLAN_COMPLETED` continuar colapsado ou se `TargetSaved` degradar.
- Gates `A..G` atendidos com revisão independente e validação integrada pelo **Integrador Central** (`APPROVED_BY_USER = FALSE`).
