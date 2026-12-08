# MARCO 2B.10.17.8 — Briefing do Implementer (C#)

Repositório: `c:\Users\ricar\OneDrive\Documentos\Dev\CsBot` (Windows, PowerShell, .NET 10, xUnit).
Papel: **Implementer**. O orquestrador faz auditoria independente, replay e capturas canônicas no CS2.

## Objetivo único
Eliminar o gate vermelho `zero_self_spot_occupied_false_positive`: o bot neural é contado como ocupante do próprio destino e sofre `AUTHORITY_FALLBACK: SPOT_OCCUPIED`.

## Evidência canônica (não reabrir)
`training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_mid_entry_and_reservation_v1/raw_short3/`
Fallback inválido do round 1: slot 3, `SPOT_OCCUPIED`, a 106 u do próprio destino `b_short_pillar_hold_apps`; aliado mais próximo a 604 u; nenhum outro CT dentro de 180 u; a reserva do spot pertence ao próprio slot 3. Resultado correto: `SELF_OCCUPANCY_IGNORED`.

## Proibido alterar
MID, `PositioningV3GrantEntryCertification.cs`, `PositioningV3CtAdmissionPolicy.cs`, `PositioningV3CandidateRouteCatalog.cs`, `PositioningV3PreparedNeuralRoute.cs`, thresholds, timeouts, dwell, tolerâncias, ONNX, datasets, `src/CsBotManager/MapProfiles/**`, `training_runs/**`, `tools/**`, `.agents/**`. Sem CS2, sem Python runners, sem git commit/checkout/reset/stash.

## Diagnóstico de partida (confirme no código)
`src/CsBotManager/CsBotManagerPlugin.cs`:
- `~2424-2434` monta `alivePositionsByTeam` com `p.Slot` de todos os vivos.
- `~2465-2500` preenche `occBySpot[]` por raio de 180 u, ignorando só `mate.Slot == bot.Slot`.
- `~2654` `CtCycleBatchCandidate` carrega `OccBySpot` (snapshot pré-grant).
- `~2715-2719` `frozenSpotIdx = Array.FindIndex(PositioningSpotSemanticContract.CanonicalSpotIds, ...)` e `frozenOccNow = item.OccBySpot[frozenSpotIdx]` → caminho suspeito (snapshot pré-grant + espaço de índice).
- `~2773` `FrozenSpotOccupiedNow = frozenOccNow` e `~2804` `spotOccupied: frozenOccNow` → `PositioningV3RouteExecutionDiagnostics.cs:291-296` emite `SPOT_OCCUPIED`.
- `PositioningV3SpotOccupancyTracker.Observe(...)` já ignora o slot dono, mas não é usado nesse caminho.
- `PositioningV3NeuralSpotReservationRegistry` já tem `Snapshot(round)`, `IsReservedByOther(round, spotId, slot)`, `Release`, `ReleaseAllForRound`.

## Implementação

### 1. Novo arquivo `src/CsBotManager/PositioningV3OccupancyOwnership.cs`

```csharp
public enum SpotOccupancyDecision
{
    NO_OCCUPANT,
    SELF_OCCUPANCY_IGNORED,
    EXTERNAL_TRANSIENT_OCCUPANCY,
    EXTERNAL_PERSISTENT_OCCUPANCY,
    EXTERNAL_RESERVED_CONFLICT,
    OCCUPANT_IDENTITY_UNKNOWN
}
```

Records: `OccupancyOwnerIdentity` (RunId, RuntimeRoundInstanceId, BotSlot, TransactionId, ReservationId, SpotId, SpotIndex), `OccupantIdentity` (Slot, ControllerId, TargetSpotId, ReservationSpotId, RoundInstanceId, IsIdentityResolved, X, Y, Z, DistanceUnits, RadialVelocity, FirstSeenTick, CurrentTick, PersistenceTicks), `SpotOccupancyDecisionResult` (Decision, SpotId, OwnerSlot, OccupantSlot, PersistenceTicks, Reason, Nature="REAL").

`public static class PositioningV3OccupancyOwnership` com:
- `Evaluate(OccupancyOwnerIdentity owner, IReadOnlyList<OccupantIdentity> occupants, IReadOnlyList<NeuralSpotReservation> roundReservations, double radiusUnits, int persistenceTicks)` — puro e determinístico.
- `IsConflict(SpotOccupancyDecision d)` → true apenas para `EXTERNAL_PERSISTENT_OCCUPANCY`, `EXTERNAL_RESERVED_CONFLICT`, `OCCUPANT_IDENTITY_UNKNOWN`.

Precedência exata:
1. Remover da lista os ocupantes com `Slot == owner.BotSlot` **e** `RoundInstanceId == owner.RuntimeRoundInstanceId` (nunca conflitam, nunca incrementam persistência).
2. Sem externos: havia auto-ocupante dentro do raio (distância <= radius) → `SELF_OCCUPANCY_IGNORED`; senão → `NO_OCCUPANT`.
3. Com externos, nesta ordem: reserva de outro slot no mesmo round e mesmo spot → `EXTERNAL_RESERVED_CONFLICT`; `IsIdentityResolved == false` (slot < 0, round divergente ou <= 0, controller vazio) → `OCCUPANT_IDENTITY_UNKNOWN`; `PersistenceTicks < persistenceTicks` → `EXTERNAL_TRANSIENT_OCCUPANCY`; senão → `EXTERNAL_PERSISTENT_OCCUPANCY`.
4. Externo persistente vence externo transitório.

`SELF_OCCUPANCY_IGNORED` só quando o auto-ocupante é o único agente no raio.

### 2. Fonte única de ocupação durante grant ativo
Em `CsBotManagerPlugin.cs`:
- Adicionar a `CtCycleBatchCandidate` o snapshot pós-grant do tick: `IReadOnlyList<(int Slot, float X, float Y, float Z, string TargetSpotId)> MatesSnapshot`, vindo de `alivePositionsByTeam`.
- Em `EvaluateActiveV3GrantForBot`, substituir `frozenOccNow = item.OccBySpot[frozenSpotIdx]` por:
  a) posição do spot por **id** (`_mapProfileManager.GetSpotById(activeGrant.FrozenNeuralSpot)`), nunca por índice;
  b) `reservations = _positioningV3AuthorityCoordinator.SpotReservations.Snapshot(rInstId)`;
  c) `OccupantIdentity` por slot de `item.MatesSnapshot`, com `IsIdentityResolved=false` quando slot < 0, round <= 0 ou posição inválida;
  d) `PositioningV3OccupancyOwnership.Evaluate(...)` com `PositioningV3SpotOccupancyTracker.RadiusUnits` e `PersistenceTicks`;
  e) manter o tracker alimentado com `ownerSlot: activeGrant.BotSlot` só como reforço de persistência;
  f) `frozenOccNow = PositioningV3OccupancyOwnership.IsConflict(decision)`.
- Propagar `decision`, `occupantSlot`, `persistenceTicks`, `reason` para `PostGrantTriggerObservation` (campos novos opcionais com default seguro).
- Emitir `NEURAL_SELF_OCCUPANCY_IGNORED` e `NEURAL_OCCUPANCY_IDENTITY_UNKNOWN` pelo mecanismo `Emit(...)` já existente. **Não renomeie** esses dois eventos.
- Proibido reutilizar `item.OccBySpot` no caminho de grant ativo; o array continua só para ranking de candidatos.

### 3. Conflito externo
`SPOT_OCCUPIED` só com outro slot (mesmo round), distância < 180 u e persistência >= 15 ticks; ou outro bot com reserva/destino conflitante no mesmo spot. Transitório (< 15 ticks) não aborta.

### 4. Testes
Criar `tests/CsBotManager.Tests/PositioningV3SelfOccupancy2B1017_8Tests.cs`, classe `PositioningV3SelfOccupancy2B1017_8Tests`, namespace `CsBotManager.Tests`, com exatamente estes 18 testes:
NeuralOwnerInsideRadiusIsNotConflict, NeuralOwnerAtDestinationIsNotConflict, NeuralOwnerDuringDwellIsNotConflict, NeuralOwnerReservationConfirmsOwnership, SameSlotDifferentRoundDoesNotMatchOwner, DifferentSlotInsideRadiusStartsPersistence, ExternalOccupancyBelowFifteenTicksIsTransient, ExternalOccupancyAtFifteenTicksTriggersConflict, ExternalReservationConflictTriggersFallback, OwnReservationNeverTriggersFallback, PreGrantOccupancySnapshotCannotTriggerPostGrantFallback, UnknownOccupantIdentityFailsClosedAndIsAudited, SelfOccupancyProducesExplicitIgnoredEvent, PersistentConflictStillRestoresUtility, ReservationReleasedOnDestination, ReservationReleasedOnFallback, ReservationLeakIsZero, HistoricalArtifactsRemainUnchanged.

Exercitar classes reais (sem mocks de comportamento). O teste 18 só verifica existência dos diretórios `training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_*_v1`, no padrão de `PositioningV3MidEntryReservation2B1017_7Tests.HistoricalArtifactsRemainUnchanged`. Incluir, em `DifferentSlotInsideRadiusStartsPersistence` ou `ExternalOccupancyAtFifteenTicksTriggersConflict`, o caso auto-ocupante + externo persistente → `EXTERNAL_PERSISTENT_OCCUPANCY`.

### 5. Preservação
Não alterar `PositioningV3GrantEntryCertification.cs`, `PositioningV3MidEntryReservation2B1017_7Tests.cs`, `PositioningV3AdmissionToCanary2B1017_6Tests.cs`. Campos novos em `PostGrantTriggerObservation` com default que preserve o comportamento legado (`SpotOccupancy == None`).

## Verificação obrigatória
```
dotnet build src/CsBotManager/CsBotManager.csproj -c Release --nologo -v q
dotnet build tests/CsBotManager.Tests/CsBotManager.Tests.csproj -c Release --nologo -v q
dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~PositioningV3SelfOccupancy2B1017_8Tests" --logger "trx;LogFileName=self_occupancy_2b1017_8.trx" --nologo -v q
dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~CandidateRouteWidePortal2B1017_4Tests|FullyQualifiedName~DiagnosticReplayInstrumentation2B1017_4Tests|FullyQualifiedName~NavigatorPortalSteer2B1017_4Tests|FullyQualifiedName~PositioningTransformerV3Adapter2B1015Tests|FullyQualifiedName~PositioningV3AdmissionToCanary2B1017_6Tests|FullyQualifiedName~PositioningV3CanonicalSectorFix2B1017_2Tests|FullyQualifiedName~PositioningV3AuthorityRouteBinding2B1017_5Tests|FullyQualifiedName~PositioningV3CtSingleAuthority2B1017Tests|FullyQualifiedName~PositioningV3DiagnosticReplay2B1017_4Tests|FullyQualifiedName~PositioningV3GeometryToCanary2B1017_4Tests|FullyQualifiedName~PositioningV3LocalRecovery2B1017_3Tests|FullyQualifiedName~PositioningV3RestrictedCanary2B1016Tests|FullyQualifiedName~PositioningV3RouteExecutionDiagnostic2B1017_1Tests|FullyQualifiedName~PositioningContextualV2Tests|FullyQualifiedName~PositioningV3MidEntryReservation2B1017_7Tests" --logger "trx;LogFileName=regressions_2b1017_8.trx" --nologo -v q
```
Baseline: nova suíte >= 18 passed / 0 failed; regressões >= 366 passed / 0 failed.

## Relatório final (texto, sem criar arquivos de relatório)
1. ROOT_CAUSE com `arquivo:linha` antes/depois.
2. CHANGES: arquivos criados/modificados, 1 linha cada.
3. TESTS: contagens exatas das 3 execuções + caminhos dos `.trx`.
4. RISKS: comportamento legado que possa mudar e por que é seguro.
5. NOTES: o que não foi feito.

Se algo exigir violar as proibições, pare e responda `BLOCKED: <motivo>`.
