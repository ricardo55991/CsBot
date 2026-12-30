# CsBot — Matriz de Regressão por Classe de Comportamento (`QA-03`)

- **Versão:** `1.0.0` (Bloco 5 — `2026-12-29`)
- **Runner consolidado:** `tools/run_consolidated_regression.py`
- **Princípio:** cobertura por **classe de comportamento** sem duplicação de cenários entre suítes; `flakiness` (`FLAKY_PASS_ON_RETRY`) é contabilizada separadamente de `FUNCTIONAL_DEFECT`.

---

## 1. Navegação (`MOV-01` — 6 classes)

| ID | Classe de Comportamento | Suíte CS2 Canônica | Cenário CS2 Principal | Cobertura xUnit |
|---|---|---|---|---|
| `NAV-01` | Recovery após obstáculo | `BLOCK1_MOV01_SUITE` | `B1_M1_M2_PORTAL_723_722` | `NavigationRecoveryStructuralTests` |
| `NAV-02` | Overshoot e rejoin de rota | `BLOCK1_MOV01_SUITE` | `B1_M3_OVERSHOOT_1139_1219` | `NavigationRecoveryStructuralTests` |
| `NAV-03` | Portal estreito e degrau baixo | `BLOCK1_MOV01_SUITE` | `B1_M4_LOW_OBSTACLE_HULL_PROBE` | `NavigationRecoveryStructuralTests` |
| `NAV-04` | BodyBlock e liberação de leases | `BLOCK1_MOV01_SUITE` | `B1_C6_ALLY_BLOCK_AND_C10_FAILCLOSED` | `NavigationRecoveryStructuralTests` |
| `NAV-05` | Falha sem progresso (fail-closed) | `BLOCK1_MOV01_SUITE` | `B1_C6_ALLY_BLOCK_AND_C10_FAILCLOSED` | `MovementArbitrationAndStuckTests` |
| `NAV-06` | Recuperação bem-sucedida em desnível | `BLOCK1_MOV01_SUITE` | `B1_M1_PORTAL_722_724` | `NavigationRecoveryStructuralTests` |

## 2. Continuidade TR (`TR-02` — 6 classes)

| ID | Classe de Comportamento | Suíte CS2 Canônica | Cenário CS2 Principal | Cobertura xUnit |
|---|---|---|---|---|
| `TR-C1` | Contato isolado sem cancelar plano | `BLOCK2_TR02_SUITE` | `B2_T4_T5_OTHER_SECTOR_AND_SPACED_FIGHTS` | `TrTacticalContinuityTests` |
| `TR-C2` | Combate prolongado e preempção local | `BLOCK2_TR02_SUITE` | `B2_CYCLE_PREEMPT_RESUME_COMPLETE` | `TrTacticalContinuityTests` |
| `TR-C3` | Retomada pós-histerese limpa | `BLOCK2_TR02_SUITE` | `B2_CYCLE_PREEMPT_RESUME_COMPLETE` | `TrTacticalContinuityTests` |
| `TR-C4` | Replanejamento macro (`PIVOT_OTHER_SITE`) | `BLOCK2_TR02_SUITE` | `B2_CYCLE_ADAPT_OR_REPLAN_PROGRESS` | `TrTacticalContinuityTests` |
| `TR-C5` | Proteção do portador da C4 e cobertura | `BLOCK2_TR02_SUITE` | `B2_T1_T6_SUPPORT_AND_C4_COVER` | `TrTacticalContinuityTests` |
| `TR-C6` | Conclusão / aborto limpo pós-morte | `BLOCK2_TR02_SUITE` | `B2_C16_PARTNER_DEATH_AND_INVIABLE_ABORT` | `TrTacticalContinuityTests` |

## 3. Disciplina CT (`CT-01` — 6 classes)

| ID | Classe de Comportamento | Suíte CS2 Canônica | Cenário CS2 Principal | Cobertura xUnit |
|---|---|---|---|---|
| `CT-C1` | Chegada completa 5/5 com facing | `BLOCK3_CT01_SUITE` | `B3_C1_C2_C12_C13_FullTeamArrivalFacingAndHold` | `CtDefensiveDisciplineTests` |
| `CT-C2` | Hold sustentado sem drift anômalo | `BLOCK3_CT01_SUITE` | `B3_C1_C2_C12_C13_FullTeamArrivalFacingAndHold` | `CtDefensiveDisciplineTests` |
| `CT-C3` | Cobertura contra contato isolado e fake | `BLOCK3_CT01_SUITE` | `B3_C3_C5_C9_IsolatedContactFakeAndSimultaneousAB` | `CtAudioDefenseIntelligenceTests` |
| `CT-C4` | Combate e preempção sem `MoveTo` imediato | `BLOCK3_CT01_SUITE` | `B3_C7_C11_CombatPreemptionReturnAndExpiredOrder` | `CtDefensiveDisciplineTests` |
| `CT-C5` | Rotação autorizada por rush confirmado | `BLOCK3_CT01_SUITE` | `B3_C4_C8_ConfirmedRushAuthorizedRotation` | `CtDefensiveDisciplineTests` |
| `CT-C6` | Retorno, morte de aliado e retake | `BLOCK3_CT01_SUITE` | `B3_C6_C10_AllyDeathRedistributionAndBombPlantRetake` | `CtDefensiveDisciplineTests` |

## 4. Utilitárias e Segurança (`UTL-01..03`, `QA-01` — 6 classes)

| ID | Classe de Comportamento | Suíte CS2 Canônica | Cenário CS2 Principal | Cobertura xUnit |
|---|---|---|---|---|
| `UTL-C1` | Flash coordenada TR segura e efetiva | `BLOCK4_UTILITY_SUITE` | `B4_01_TrCoordinatedFlash_EntryTraderSafeAndEffective` | `UtilityCoordinationAndSafetyTests` |
| `UTL-C2` | Segurança de `StandSpot` (exposto vs coberto) | `BLOCK4_UTILITY_SUITE` | `B4_03_ProtectedOpeningSmoke_LineupVerified` | `UtilityCoordinationAndSafetyTests` |
| `UTL-C3` | HE e molotov/incendiária CT sob smoke ativa | `BLOCK4_UTILITY_SUITE` | `B4_05_CtDefensiveHeAndMolotov_UnderActiveSmoke` | `UtilityCoordinationAndSafetyTests` |
| `UTL-C4` | Utilitária interna pós-plant permitida | `BLOCK4_UTILITY_SUITE` | `B4_04_InternalContextualUtility_PostPlantAllowed` | `UtilityCoordinationAndSafetyTests` |
| `UTL-C5` | Bloqueio legítimo (`FlashSafetyPolicy` / LOS / combate) | `BLOCK4_UTILITY_SUITE` + `WAVE4_FLASH_SUITE` | `B4_02_FlashLegitimatelyBlocked_AllyExposedAndOpenLos`, `W4F1_CtRetakeFlash_ExposedOpenLos_Rejected` | `FlashSafetyPolicyTests` |
| `UTL-C6` | Proteção C4 (`OBJECTIVE_LOCK`) e seleção elegível | `BLOCK4_UTILITY_SUITE` + `WAVE4_FLASH_SUITE` | `B4_08_W4F4_C4CarrierBlocked_And_EligibleThrowerExecutes`, `W4F4_TrExecuteUtility_HeAndMolotovToEnemyHolds` | `UtilityCoordinationAndSafetyTests` |

## 5. Observabilidade, Economia e Integração Cross-Cutting

| ID | Classe | Suíte / Validação |
|---|---|---|
| `OBS-C1` | Cadeia `DECISION -> INTENT -> AUTHORITY -> PHYSICAL_ACTION -> RESULT` (`UTF-8` sem BOM) | `ObservabilityAndFreezeTimeTests` + `decision_trace_audit_*.jsonl` |
| `TR04-C1` | Classificação 7 estados de freeze time e C4 (`UTF-8` sem BOM) | `ObservabilityAndFreezeTimeTests` + `FreezeTimeAndPortalNavigationTests` + `freeze_time_c4_audit_*.jsonl` |
| `PERF10-C1` | Buffer circular `[-5s, +5s]` e correlacionador cliente <-> servidor | `PreHomologationResidualClosureTests` + `tests/test_perf10_latency_correlator.py` |
| `ECON-C1` | Economia coletiva, downgrade pós-compra e preservação pós-plant (`E1..E7`) | `FUNCTIONAL_GAPS` (`24` cenários) |
| `COORD-C1` | Sincronia smoke/entry/reassign/cancel/áudio CT (`X1..X7`, `D1..D10`) | `FUNCTIONAL_GAPS` (`24` cenários) |
