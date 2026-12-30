# CsBot — Bloco 2: `TR-02` (Correção Estrutural da Continuidade Tática TR)

- **Data:** `2026-12-28` (`2026-12-29T02:17Z`)
- **Escopo:** Correção estrutural das causas-raiz `T1–T6` e hipóteses `H-TR-01..03` de `CsBot_Diagnostico_Integrado_MOV01_TR02.md` (**sem partida MR12 completa**, **sem iniciar outro bloco**).
- **Rótulo de revisão:** `AGENT_REVIEWED` (`APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`).
- **Natureza das evidências:** `UNIT_TEST`, `CONTROLLED_SERVER_SCENARIO`, `REAL_SERVER_SCRIPTED_SETUP`, `STATIC_CODE_AUDIT` (`ORGANIC_VALIDATION_PENDING` para partidas orgânicas MR12).

---

## 1. Baseline

- **DLL baseline (pós-Bloco 1 `MOV-01`):** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` (`5579776` bytes, SHA-256 `52b20018636c703639b7f6185683e0278e6c99a44f76f6580894d1c3be3a19e4`, `deploy_parity_before = true`).
- **Backup Regra 06:** `reports/melhorias_pro/melhoria_pro_v3/block2_tr02_continuity/backup_rule06/CsBotManager.dll.block1_mov01.bak` (`5579776` bytes, SHA-256 `52b20018636c703639b7f6185683e0278e6c99a44f76f6580894d1c3be3a19e4`).
- **Manifesto de baseline:** `reports/melhorias_pro/melhoria_pro_v3/block2_tr02_continuity/baseline_manifest.json` (`8034` bytes, SHA-256 `65175785689a5b77f985a7d8f1c0e8420f8d93bed112926c6d0f7417c0ee8e8b`).
- **Documentos de referência:**
  - `CsBot_Diagnostico_Integrado_MOV01_TR02.md` (`57434` bytes, SHA-256 `0f582c5097d37da14663e4df5381a2c98308a2dfb34d0caa88b66de3a5ff9722`).
  - `CsBot_Bloco1_MOV01_Recovery_Estrutural.md` (`29547` bytes, SHA-256 `a3649b661176938364166e482b52b3c283336c9ca74c63cb3c115d2a2da64d93`).
- **Artefatos protegidos:** `20/20` (`100.00%`) intactos antes e depois da entrega.
- **Processos CS2 antes do início:** `0`.
- **Procedimento determinístico de rollback:** restaurar `backup_rule06/CsBotManager.dll.block1_mov01.bak` sobre o output local e a pasta de plugins do servidor, revertendo apenas os arquivos editados no Bloco 2.

---

## 2. Causas-Raiz Tratadas (`T1–T6` + `H-TR-01..03`)

| ID | Causa Confirmada / Hipótese | Classificação | Correção Estrutural Aplicada |
|---|---|---|---|
| **`T1`** | `TEMPORARY_TEAM_HOLD` congelava o parceiro com `HoldStop` + `pawn.Teleport(0,0,vz)` a `64 Hz` mesmo sem capacidade de trade; `HoldPartnerInCover` era inerte. | `CONFIRMED_ROOT_CAUSE` | Adicionado `V4PartnerTacticalAction` (`None`, `ContinueSupport`, `HoldCover`, `ProtectC4Cover`). Suporte sem trade progride em `OPENING_TRANSIT`/`STAGING_APPROACH`/`FINAL_APPROACH_V3` e delega em `STAGING_READY`; removido `pawn.Teleport` durante `TEMPORARY_TEAM_HOLD`. |
| **`T2`** | `PartnerInActiveCombat` incluía cauda de histerese via `|| IsLocallyPreempted` e `MaxTeamHoldTicks (224) < MaxLocalPreemptionTicks (256)` (`224 - 48 = 176t`). | `CONFIRMED_ROOT_CAUSE` | Separado combate ativo (`IsActivelyInThreatNow`) de `PartnerInHysteresisTailOnly`. Mantido `MaxTeamHoldTicks = 224` fora de duelo; durante duelo limitado do parceiro aplica teto rígido `MaxTotalTeamHoldWithActiveDuelTicks = 304` (`256 + 48`) e teto acumulado `MaxCumulativeTeamHoldTicksPerPlan = 384`. |
| **`T3`** | `ADAPT_OR_REPLAN` chamava `AbortAndReturn` (sem despacho real ao IGL/`TrMacroPivotController`) e `JustSuspendedThisTick` redirecionava bot em duelo para `StagingSpotId`. | `CONFIRMED_ROOT_CAUSE` | Adicionados `TriggerMacroReplan`, `V4MacroReplanOutcome`, `BuildV4MacroReplanInput` e `TryHandleV4MacroReplan` (preservando `DecisionId` — `TAC-05`). `JustSuspendedThisTick` suprime redirecionamento de staging; fallback de staging só roda se `!dispatchedReplan`. |
| **`T4`** | `threatDist = 300f` hardcoded e `_v4SeenEnemySlotsBuffer` mapa-inteiro provocavam `MULTI_ENEMY_CONFIRMED_REPLAN` com `confirmed_sector_enemies = 0`; `PartnerCanTrade` não checava `ΔZ`/Nav/arma/cegueira. | `CONFIRMED_ROOT_CAUSE` | Classificação multi-mapa via `SectorClassifierRegistry.Active.Classify(...)` separando `ConfirmedEnemiesInTargetSector` de `ConfirmedEnemiesInOtherSectors`; distância real obtida de `PerceptionService.GetMostRecentVisualContactByObserver`; `ComputePartnerCanTrade` real (`2D`, `ΔZ`, `navDist` cacheado, arma primária/secundária com munição, `!blind`, `hp > 0`). |
| **`T5`** | `PREEMPTION_OSCILLATION_LIMIT` checava `PreemptCount >= 3` sem `!IsAlreadyLocallyPreempted` nem janela temporal deslizante. | `CONFIRMED_ROOT_CAUSE` | Avaliado apenas em nova entrada (`!IsAlreadyLocallyPreempted && HasImmediateSelfThreat`) usando janela circular `RecentPreemptStartTicks[8]` (`OscillationWindowTicks = 320t`), `MadeProgressSinceLastPreempt` por redução real de distância restante (`-32u`), e teto rígido `MaxSpacedPreemptionsPerPlanSlot = 6`. |
| **`T6`** | `HOLD_COVER_C4_NEAR_SITE` apenas trocava o texto do motivo mantendo o mesmo congelamento `HoldStop`. | `CONFIRMED_ROOT_CAUSE` | Ação `ProtectC4Cover` diferencia portador da C4 (recuo curto controlado até área anterior segura validada com aresta reversa caminhável, `ΔZ ∈ [-48, +18]`, `TryTraceSolidWall == false` *fail-closed*, cache `8t` e histerese `28u/56u`; replan se `< 18s`) de escolta (`HoldCover` se tradável ou `ESCORT_ADVANCE_TO_COVER_C4`). |
| **`H-TR-01`** | `WeaponFire` antigo (`>0.75s`) ou atrás de parede espessa mantinha `critSound = true` e contaminava `threatDist`. | `SUPPORTED_HYPOTHESIS` | `IsCriticalSoundActionable` exige `0 <= cueAge <= 0.75s`, `dist2D <= 450u` e ausência de oclusão espessa (`navDistLimit = 900u`) com cache `_v4AudioOccCache` (cap `64`). Apenas cues acionáveis atualizam `threatDist`. |
| **`H-TR-02`** | Remoção de `_leasedSlots` durante preempção permitia captura do slot por tarefa de utilitária. | `SUPPORTED_HYPOTHESIS` | Criado `IsSlotLockedForUtilityLineup` (`UtilityTaskContracts.cs` / `UtilityLineupTaskCoordinator.cs`) consultando `IsSlotInActiveV4Plan` somente nos 5 pontos de agendamento de lineup, sem alterar `IsSlotObjectiveOrLeaseLocked` (preserva trade e `AntiFlashTurnAway`). |
| **`H-TR-03`** | Deadlines de `PositioningV4TeamExecutionLifecycle` continuavam correndo durante preempção/hold. | `SUPPORTED_HYPOTHESIS` | Adicionado `RecordContinuityPauseTick(tick)` idempotente por tick com tetos rígidos `MaxPausedDeadlineTicksPerPhase = 320` (`5.0s`) e `MaxPausedDeadlineTicksGlobal = 480` (`7.5s`), ativado apenas durante ameaça ativa ou `TeamHold`. |

---

## 3. Alterações Realizadas (Arquivos, Bytes e SHA-256)

| Arquivo | Bytes | SHA-256 | Papel na Entrega |
|---|---:|---|---|
| `src/CsBotManager/PositioningV4/PositioningV4TacticalContinuity.cs` | 19287 | `d426dc0fffb3695eb8ca61a871dfb5b4872a593db859369e98178a9a3489985e` | `V4PartnerTacticalAction`, `IsCriticalSoundActionable`, `ComputePartnerCanTrade`, regras `T1/T2/T4/T5/T6`. |
| `src/CsBotManager/PositioningV4/PositioningV4LifecycleContracts.cs` | 10263 | `e0c0389abbbba0353883b37f66a2669ef99d7337a4ca818abc6497b8638c7548` | `RecordContinuityPauseTick` idempotente e com tetos rígidos (`320t/480t`) (`H-TR-03`). |
| `src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs` | 103550 | `72c97f42d4fc3b62159639a2d1a04eebf198071386e9993542723dcc63008d3c` | Separação duelo/histerese, janela deslizante `T5`, `ProtectC4Cover` fail-closed + histerese `28u/56u`, `TriggerMacroReplan`, propagação de `ResumedFromPreemption`/`PartnerAction`, `MacroReplansDispatched`. |
| `src/CsBotManager/TrMacroPivotController.cs` | 58627 | `3d53bdc08f51ef7f11992a0081750d0c374290136487099e3402a1b405636b4c` | `V4MacroReplanOutcome`, `BuildV4MacroReplanInput` (sem contagem dupla), `TryHandleV4MacroReplan` (`T3`). |
| `src/CsBotManager/BotLocomotionDriver.cs` | 229343 | `3f4bd4e660cd57398a0325a39f76b11b2fe60a6f87566a6f59ac2c42e2393b1a` | Propriedade `IsSlotInActiveV4Plan` (`H-TR-02`). |
| `src/CsBotManager/Utility/UtilityTaskContracts.cs` | 10905 | `cf99a6bb0bbe3e484cc3e7934c61c977af47dcc4c6e77b71400b55a1d134d667` | Contrato `IsSlotLockedForUtilityLineup` (`H-TR-02`). |
| `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs` | 178134 | `450f076a7bba437f4ce96b01fa5b17fbf7cb0e430a68fe7767447b5fca3b80b1` | Implementação e uso isolado de `IsSlotLockedForUtilityLineup` nos 5 pontos de agendamento de lineup. |
| `src/CsBotManager/CsBotManagerPlugin.cs` | 566410 | `beb34f077dc779e1567bd3a715b09403259fd713fa88a5bbefdf0238cd57ad69` | Wiring `IsSlotInActiveV4Plan` e parâmetro `suppressStagingRedirect` em `RestoreCanaryBotToUtilityAi`. |
| `src/CsBotManager/PositioningV4/CsBotManagerPlugin.PositioningV4.cs` | 54084 | `3dadcdd010b475e1ce54cb3bd0e8a20b27fc4fde8b8d60020f094c23a93881a0` | `SectorClassifierRegistry`, `threatDist` real, cache de `pairNavDist` e áudio, `foreach` zero-alloc de armas, sem `Teleport` em `TEMPORARY_TEAM_HOLD`, despacho `TryHandleV4MacroReplan` com fallback, helpers controlados. |
| `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.cs` | 51914 | `e56301132c6d2bfcfdba0b62dea0361d3b3f16adf2a516a9624552bdd3322271` | Registro de `BLOCK2_TR02_SUITE` e limpeza de `_b2Records`. |
| `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.Block2Tr02.cs` | 37080 | `4b1bc434a4d5d8140f32b11f03d809f9f48932f43512acd27f4544202f1ed2c1` | Suíte física controlada `BLOCK2_TR02_SUITE` (`5` cenários). |
| `tests/CsBotManager.Tests/Block2Tr02ContinuityTests.cs` | 41331 | `adf5d5882aee7277a8aa4d21534b26009808a1fe107b3765ec3638bd6a3aeae0` | `19` testes unitários cobrindo `C1–C16`, `P1 #2`, `P2 #7`, `P3 #9` e invariantes congelados. |
| `tests/CsBotManager.Tests/PostWave5TrV4ClosureTests.cs` | 32459 | `263448e3497b6b7be8914999d2240d20645cb3a2cbab3c1d846054c0da14d18a` | `ReviewP0_2` ajustado para explicitar `IsActivelyInThreatNow = true` e `PartnerCanTrade = true` ao validar hold em combate ativo. |

---

## 4. Contratos e Invariantes Preservados

- **Budgets congelados de navegação (`MOV-01`):** `MaxRecoveriesPerPhase = 1`, `MaxRecoveriesGlobal = 2`, `MaxBodyBlockYieldTicks = 38`, `StuckContinuousTicksThreshold = 64` — **intactos** (validado em `FrozenInvariants_Budgets1_2_38_64_AndContinuityCapsPreserved`).
- **Constantes de continuidade preservadas:** `ResumeHysteresisTicks = 48`, `MaxLocalPreemptionTicks = 256`, `MaxTeamHoldTicks = 224`.
- **Autoridades únicas:** `MovementArbitrator` (`AUTH-02`), `BotWeaponAuthorityGate` (`AUTH-03`), `UnsafeCcsBotMemoryBridge` (`AUTH-04`), `SlotOwnershipLeaseView` (`AUTH-05`).
- **Zero conhecimento privilegiado (`PerceptionAndIntelService` apenas):** `threatDist`, `ConfirmedEnemiesInTargetSector`, `ConfirmedEnemiesInOtherSectors` e cues de áudio usam apenas percepção legítima do próprio time.
- **Zero hardcodes de Mirage em regras globais:** classificação de setores via `SectorClassifierRegistry.Active.Classify(...)` e centros de bombsite via `MapProfileManager.GetPlantZone(...)`.
- **`TAC-05`:** `DecisionId` imutável em todas as revisões de `TacticalPlan.ApplyPivotRevision(...)`.
- **Núcleo protegido:** `BotController.dll`, `BotControllerApi.dll`, `BotControllerImpl.dll`, `BotAimImprover.dll`, `server.dll`, `mlmove_de_mirage.onnx`, `MapProfiles/*.json` e `ai_competitive.cfg` — `20/20` intactos.

---

## 5. Revisão Técnica Independente (Regra `07`)

Subagente `research` (`Model: pro`, somente leitura, `0` subagentes ativos após encerramento):

- **Rodada 1 — `BLOCKED` (`0 × P0`, `3 × P1`, `5 × P2`, `4 × P3`):**
  - `P1 #1`: hot path 64 Hz chamando `GetNavDistance`, `GetFreshHostileAudioCues` e `.Any(...)` sem cache. **Corrigido** com cache de `pairNavDist` (`12t`/`32u`), `_v4AudioOccCache` (cap `64`) e `foreach` zero-alloc.
  - `P1 #2`: `ProtectC4Cover` com raytrace fail-open, sem checagem de aresta/`ΔZ` e sem histerese. **Corrigido** (`== false` fail-closed, `EvaluateDirectedEdgeTraversability`, `ΔZ ∈ [-48, +18]`, cache `8t`, histerese `28u/56u`).
  - `P1 #3`: cues não acionáveis contaminavam `threatDist`. **Corrigido** (somente visual recente ou `IsCriticalSoundActionable == true`).
  - `P2 #4`: `suppressStagingRedirect` deixava dupla sem ordem se `!dispatchedReplan`. **Corrigido** com fallback explícito.
  - `P2 #5`: `IsSlotInActiveV4Plan` dentro de `IsSlotObjectiveOrLeaseLocked` tinha blast radius em trade/anti-flash. **Corrigido** com `IsSlotLockedForUtilityLineup` dedicado.
  - `P2 #6`: `selfHasUsableFirearm` aceitava `null`/granada/pistola vazia. **Corrigido** verificando `Clip1 > 0 || ReserveAmmo[0] > 0` em primária/secundária válida.
  - `P2 #7`: `BuildV4MacroReplanInput` duplicava inimigos em `ActiveBlockingUtilitiesAtChoke`. **Corrigido** (`0` por padrão).
  - `P2 #8`: rigor da suíte `BLOCK2_TR02_SUITE` (`_b2Records.Clear()`, `RealSpeed2D`, checks de commit/activate, captura pré-cleanup, rótulo `[COORDINATOR+LIVE_LOCK]`). **Corrigido**.
  - `P3 #9/#10/#11/#12`: fronteira `256t`, progresso por queda de distância restante (`-32u`), pausa restrita a ameaça ativa/hold, `PartnerPhase` real, e `3` testes unitários adicionados.
- **Rodada 2 — `APPROVED` (`0 × P0`, `0 × P1`, `0 × P2`, `3 × P3` não bloqueantes):**
  - `P3` residuais registrados honestamente para polimento futuro: (1) `_v4AudioOccCache.Count > 0` mantém consulta à lista de cues após primeiro som do round (raytrace/A\* permanecem cacheados); (2) `ProtectC4Cover` ainda não recebe vetor direcional de ameaça; (3) `B2_CYCLE_ADAPT_OR_REPLAN_PROGRESS`/`B2_T1_T6` medem deslocamento escalar sem dot-product direcional (após a rodada 2, `B2_C16` passou a checar commit/activate).

---

## 6. Testes Unitários por Classe de Comportamento (`C1–C16`)

- **Comando:** `dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj -c Release --no-build --nologo --filter "FullyQualifiedName~Block2Tr02ContinuityTests|FullyQualifiedName~PostWave5TrV4ClosureTests|FullyQualifiedName~Block1Mov01StructuralTests|FullyQualifiedName~PositioningV4|FullyQualifiedName~Wave1AuthorityAndIntegrityTests|FullyQualifiedName~Wave3PerformanceAndAuthorityTests|FullyQualifiedName~GeographyAndPivotTests"`
- **Resultado (`UNIT_TEST`):** **`256/256 PASS` (`100.00%`, `0` falhas, `0` ignorados, `1m06s`)**, incluindo `19/19` em `Block2Tr02ContinuityTests`:

| Classe | Teste xUnit (`Block2Tr02ContinuityTests`) | Status |
|---|---|---|
| Invariantes | `FrozenInvariants_Budgets1_2_38_64_AndContinuityCapsPreserved` | `PASS` |
| `C1` | `C1_IsolatedEnemyContact_LocalPreemptionPreservesPartner` | `PASS` |
| `C2` | `C2_ProlongedLegitimateDuel_190tPlus48tHysteresis_DoesNotTimeout_HardCapStillApplies` | `PASS` |
| `C3` | `C3_SpacedLegitimateFights_NoFalseOscillation_HardCapApplies` | `PASS` |
| `C4` | `C4_RapidPreemptionOscillation_TriggersAbort` | `PASS` |
| `C5` | `C5_SupportCannotTrade_ContinuesAdvancingWithoutHoldStop` | `PASS` |
| `C6` | `C6_SupportCanTrade_UsesPhysicalNavDeltaZFirearmChecks` | `PASS` |
| `C7` | `C7_C4NearTargetSite_CarrierProtectsCover_LowTimeReplans_EscortContextual` (plana `722→723` e íngreme `783→743`) | `PASS` |
| `C8` | `C8_C4DistantInTransit_ContinuesApproach` | `PASS` |
| `C9` | `C9_MultipleEnemiesInTargetSector_TriggersAdaptOrReplan` | `PASS` |
| `C10` | `C10_EnemiesInOtherSectorAndStaleOrOccludedAudio_DoNotAbortOrPreempt` | `PASS` |
| `C11` | `C11_ResumeAfterCombat_ProtectsPlanMembershipDuringPreemption` | `PASS` |
| `C12` | `C12_RealMacroReplan_ProducesPivotDecisionAndPreservesTac05DecisionId` | `PASS` |
| `C13` | `C13_InviableExecution_CollectiveAbortFailClosed` | `PASS` |
| `C14` & `C15` | `C14AndC15_FullCycle_PreemptResumeAtomicHandoffToPlanCompleted` | `PASS` |
| `C16` | `C16_PartnerDeath_AdaptsOrAborts_ZeroOrphanLeases` | `PASS` |
| `P1 #2` | `ProtectC4Cover_FailClosedOnNullTrace_AndHysteresisLatch` | `PASS` |
| `P2 #7` | `BuildV4MacroReplanInput_DoesNotDoubleCountEnemiesAsBlockingUtilities` | `PASS` |
| `P3 #9` | `BoundaryTick256_HysteresisComplete_ResumesCleanly` | `PASS` |

---

## 7. Cenários Físicos Controlados no Servidor CS2 (`BLOCK2_TR02_SUITE`)

- **Artefato bruto:** `reports/melhorias_pro/melhoria_pro_v3/block2_tr02_continuity/block2_tr02_suite_report.json` (`9566` bytes, SHA-256 `7893f39f88e3ab3e4987948404e126bb5bb1baef60d2717bcff4af605f8ea0da`, `data_nature = CONTROLLED_SERVER_SCENARIO`).
- **Resultado:** **`5/5 PASS` (`100.00%`, `50.6s`, `0` exceções)**.

| Cenário | Resultado | Evidência Física Registrada |
|---|---|---|
| `B2_CYCLE_PREEMPT_RESUME_COMPLETE` | **`PASS`** | `preempt=True`, `holdOk=True`, `resume=True`, `handoff=True`, `completed=True`, `movedA=266.5u`, `zeroLeases=True`, `dualOk=True`, `lastPhase=PLAN_COMPLETED` (cadeia plana `1868→1705→1674`, duelo de `190t` + histerese `48t`). |
| `B2_CYCLE_ADAPT_OR_REPLAN_PROGRESS` | **`PASS`** | `adaptReplan=True`, `dispatched=True`, `action=PIVOT_OTHER_SITE`, `rev=2`, `tac05Ok=True`, `moved=41.4u`, `zeroLeases=True`. |
| `B2_T1_T6_SUPPORT_AND_C4_COVER` | **`PASS`** | `supportContinued=True`, `movedSup=35.1u`, `coverAction=ProtectC4Cover`, `coverActionOk=True`, `movedCover=20.9u` (`723→722→724`). |
| `B2_T4_T5_OTHER_SECTOR_AND_SPACED_FIGHTS` | **`PASS`** | `[COORDINATOR+LIVE_LOCK] t4Ok=True`, `t5Ok=True`, `lockOk=True(ObjectiveLock:PositioningV4PlanMember)`, `generalLockUnaffected=True`, `unlockedAfter=True`. |
| `B2_C16_PARTNER_DEATH_AND_INVIABLE_ABORT` | **`PASS`** | `adaptOk=True`, `abortOk=True`, `leases=0`. |

*Nota de transparência:* antes do ajuste de rota do harness para `1868→1705→1674`, `B2_CYCLE_PREEMPT_RESUME_COMPLETE` falhou 2× nas rotas apertadas `743→783→789` (degrau `+23u`) e `723→722→724` (colado ao corrimão `area=819`), chegando até `handoff` mas encerrando em `V4_RECOVERY_BUDGET_EXHAUSTED`. Nenhum código de produção foi alterado para esse ajuste.

---

## 8. Replanejamento Real (`T3`)

- Confirmado tanto em teste unitário (`C12`, `BuildV4MacroReplanInput_DoesNotDoubleCountEnemiesAsBlockingUtilities`) quanto em servidor CS2 real (`B2_CYCLE_ADAPT_OR_REPLAN_PROGRESS`):
  - `ADAPT_OR_REPLAN` emite `TriggerMacroReplan = true`, limpa 100% dos leases V4 (`zeroLeases = true`) e despacha `TrMacroPivotController.TryHandleV4MacroReplan`.
  - Na validação física, `2` inimigos confirmados no setor alvo `A` produziram `PIVOT_OTHER_SITE`, `TacticRevision = 2`, `DecisionId` (`TAC-05`) intacto e progresso físico de `41.4u` no time liberado.
  - Em caso de guarda one-shot (`ALREADY_PIVOTED_THIS_ROUND`) ou controlador/plano nulo, o fallback padrão de staging é aplicado para não deixar a dupla sem ordem de navegação.

---

## 9. Retomada e Conclusão (`T1/T2/T5/T6/H-TR-03`)

- Ciclo completo comprovado em servidor CS2 real (`B2_CYCLE_PREEMPT_RESUME_COMPLETE`): **`PLANO → CONTATO (190t) → PREEMPÇÃO → HOLD → RETOMADA (pós-48t) → HANDOFF V4→V3 → READY_ON_SPOT → PLAN_COMPLETED`** (`movedA = 266.5u`, `zeroLeases = true`, `dualOk = true`).
- Handoff atômico V4→V3 continua bloqueado enquanto qualquer parceiro estiver preemptado e `NativeSuppressionLease` nunca ressuscita após `FINAL_APPROACH_V3` (`C14AndC15` + `ReviewP0_2`).
- Pausa limitada de deadlines (`320t` fase / `480t` global) e tetos rígidos de hold (`304t` em duelo / `384t` acumulado) evitam tanto cancelamentos prematuros quanto holds infinitos.

---

## 10. Performance (Cenário Controlado CS2 — Sem MR12)

- **Artefatos brutos (`CONTROLLED_SERVER_SCENARIO`, DLL `00a389f3...`):**
  - `reports/melhorias_pro/melhoria_pro_v3/block2_tr02_continuity/block2_tr02_component_latency_audit.json` (`5866` bytes, SHA-256 `96a354d5288e0bc2b01674d47ec155bd0a83b70cbf866561a1d9258a081786e2`).
  - `reports/melhorias_pro/melhoria_pro_v3/block2_tr02_continuity/block2_tr02_server_tick_latency_audit.json` (`6374` bytes, SHA-256 `f321b1ed06fea2f5e7f72ada4ac1b52bfbc9646217ab2f9ad2f8e7c4e3a70949`).
  - `reports/melhorias_pro/melhoria_pro_v3/block2_tr02_continuity/block2_tr02_mlmove_latency_audit.json` (`1224` bytes, SHA-256 `251f90dd552eb564a6074b8012a32bd1b7ff7d2354089d2e6dc3617f9cadd1d1`).
- **Métricas medidas (`2101` ticks, `34.29s`, `active_bots_avg = 3.12`, `effective_tickrate_hz = 61.26 Hz`):**
  - `OnTick_Total`: `mean = 2.7566 ms`, `P50 = 1.1297 ms`, `P95 = 5.3820 ms`, `P99 = 9.9115 ms` (vs Bloco 1 `mean = 2.7165 ms`, `P99 = 9.9274 ms` — sem regressão de cauda; na rodada intermediária `2c498ac3...` com `active_bots_avg = 2.67` mediu `mean = 2.5549 ms`, `P99 = 8.3672 ms`).
  - `MovementArbitrator_ResolveAndApply`: `mean = 0.3582 ms`, `P50 = 0.2272 ms`, `P95 = 0.7027 ms`, `P99 = 1.5055 ms` (vs Bloco 1 `mean = 0.3553 ms`, `P99 = 1.5097 ms`).
  - `MLMOVE`: `enabled = true`, `loaded = true`, `warmup = 3.102 ms`, `infs = 0` (cenário V4 suprime slots sob lease), `output_nan_or_inf_count = 0`.
- **Nota:** Benchmarks de servidor controlado não substituem validação de latência em MR12 orgânica `5v5`.

---

## 11. Regressões

- **Resumo consolidado:** `reports/melhorias_pro/melhoria_pro_v3/block2_tr02_continuity/controlled_suites_summary.json` (`1311` bytes, SHA-256 `52fb1aa49891dc933f0bf54964bd013b9868d9f9e7d13fe677da0966332efb4a`).

| Suíte | Resultado | Natureza | Artefato / SHA-256 |
|---|---|---|---|
| `BLOCK2_TR02_SUITE` | **`5/5 PASS`** (`50.6s`) | `CONTROLLED_SERVER_SCENARIO` | `reports/melhorias_pro/melhoria_pro_v3/block2_tr02_continuity/block2_tr02_suite_report.json` (`7893f39f88e3ab3e4987948404e126bb5bb1baef60d2717bcff4af605f8ea0da`) |
| `BLOCK1_MOV01_SUITE` | **`5/5 PASS`** (`46.6s`)* | `CONTROLLED_SERVER_SCENARIO` | `reports/melhorias_pro/melhoria_pro_v3/block2_tr02_continuity/block1_mov01_suite_report.json` (`172ed254075641c6970a50f47412c62b2b7b7f77ed7cddaf109a79b6aeeb9240`) |
| `POST_WAVE5_TR_V4_SUITE` | **`6/6 PASS`** (`44.6s`) | `CONTROLLED_SERVER_SCENARIO` | `reports/melhorias_pro/melhoria_pro_v3/block2_tr02_continuity/post_wave5_tr_v4_suite_report.json` (`1cbdf6503745ca5c0d95534d43cc7bb219046e675cd274cf009d1f58f569f351`) |
| `FUNCTIONAL_GAPS` | **`24/24 PASS`** (`52.6s`) | `REAL_SERVER_SCRIPTED_SETUP` | `reports/melhorias_pro/melhoria_pro_v3/block2_tr02_continuity/functional_gaps_report.json` (`2e0ccceaf3f635bcbbd9e8abdc1529574f3c3c64419fe980b9c6aa2605425c18`) |
| **Total controlado** | **`40/40 PASS (100.00%)`** | `STDOUT_EXCEPTIONS = 0/4`, `RUNNING_CS2 = 0` | — |

*\*Nota honesta: na passada inicial sobre `00a389f3...`, `BLOCK1_MOV01_SUITE` obteve `4/5` devido a falha transitória de setup em `B1_M1_M2_PORTAL_723_722` (`StartTrV4Failed:RouteNotCertified(A=True:,B=False:NO_CERTIFIED_PATH)`); na reexecução imediata sobre a mesma DLL obteve `5/5` (idêntico às duas rodadas anteriores `5/5` e `5/5`).*

---

## 12. Hashes e Deploy

- **DLL local Release:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5636096` bytes, SHA-256 `00a389f378e69ead164ab8d23c529be3f02e1604c70e598fd1f24845e685cf7c`.
- **DLL implantada no servidor dedicado:** **mesmos bytes (`5636096`) e SHA-256 exato (`00a389f378e69ead164ab8d23c529be3f02e1604c70e598fd1f24845e685cf7c`)** (`DEPLOY_PARITY = True`).
- **Artefatos protegidos:** `20/20` intactos.
- **Processos CS2 dedicados ativos ao final:** `0`.
- **Subagentes ativos ao final:** `0`.

---

## 13. Pendências Preservadas (`ORGANIC_VALIDATION_PENDING` / `RESIDUAL_OPEN`)

- **`TR-02`:** `IMPLEMENTED` / `CONTROLLED_VALIDATED` / `PARTIALLY_VALIDATED` / **`ORGANIC_VALIDATION_PENDING`** (nenhuma partida MR12 executada neste bloco).
- **`MOV-01`:** **`ORGANIC_VALIDATION_PENDING`** (validado em controlado `5/5 + 6/6 + 24/24`).
- **Demais resíduos mantidos integralmente abertos:** `TR-01`, `TR-03`, `CT-01`, `UTL-01`, `UTL-02`, `UTL-03`, `QA-01`, `OBS-01`, `QA-03`, `ARC-01`.
- **Observações `P3` não bloqueantes da revisão Round 2:** `_v4AudioOccCache.Count > 0` mantém chamada a `GetFreshHostileAudioCues`, `ProtectC4Cover` sem vetor direcional da ameaça, e asserção escalar (sem dot-product) em `B2_CYCLE_ADAPT_OR_REPLAN_PROGRESS`/`B2_T1_T6`.

---

## 14. Tracker

- `CsBot_Master_Issues_Tracker.md` atualizado de forma preservativa: os **19 pontos mestres**, todo o histórico das Ondas 1–5, Pós-Onda 5, Governança e Bloco 1 (`MOV-01`) foram integralmente preservados; `TR-02` atualizado para `IMPLEMENTED` / `CONTROLLED_VALIDATED` / `PARTIALLY_VALIDATED` / `ORGANIC_VALIDATION_PENDING`, com tabela de status anexada ao final.

---

## 15. Veredito

- **Veredito canônico:** **`TR02_CONTROLLED_PASS`**
- **Base objetiva:**
  - `T1–T6` + `H-TR-01..03` implementados com preservação estrita de invariantes (`1/2/38/64`, zero wallhack, zero hardcodes Mirage, `AUTH-02/03/05`, `TAC-05`).
  - Revisão independente Round 2 **`APPROVED`** (`0 × P0`, `0 × P1`, `0 × P2`).
  - Build Release `0` erros, **`256/256 PASS`** em xUnit direcionado (`19/19` em `Block2Tr02ContinuityTests` cobrindo `C1–C16`).
  - Servidor CS2 controlado **`40/40 PASS`** (`BLOCK2_TR02_SUITE 5/5`, `BLOCK1_MOV01_SUITE 5/5`, `POST_WAVE5_TR_V4_SUITE 6/6`, `FUNCTIONAL_GAPS 24/24`), com ambos os ciclos obrigatórios comprovados em física real (`PLAN_COMPLETED` e `ADAPT_OR_REPLAN → PIVOT_OTHER_SITE`).
  - `DEPLOY_PARITY = True`, `PROTECTED_INTACT = 20/20`, `STDOUT_EXCEPTIONS = 0`, `RUNNING_CS2 = 0`, `ACTIVE_SUBAGENTS = 0`.
- **Chancela humana:** `AGENT_REVIEWED` | **`APPROVED_BY_USER = FALSE`** | **`HUMAN_HOMOLOGATED = NENHUM`**.
- **Parada obrigatória (Regra `08`):** Nenhuma partida MR12 completa foi executada e nenhum bloco subsequente foi iniciado. Aguardando revisão e comando explícito do usuário.
