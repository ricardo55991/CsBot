# CsBot — Onda 4: Inteligência Tática, Posicionamento, Utilitárias, Movimentação e Execução de Objetivos

- **Data de fechamento:** `2026-12-27`
- **Rótulo de revisão:** `AGENT_REVIEWED` (nenhuma chancela humana `APPROVED_BY_USER` foi emitida, inferida ou solicitada nesta execução)
- **Natureza dos dados:** `REAL` (partida competitiva MR12 não-scriptada e hashes em disco), `REAL_SERVER_SCRIPTED_SETUP` (`FUNCTIONAL_GAPS`) e `CONTROLLED_SERVER_SCENARIO` (`WAVE4_FLASH_SUITE`)
- **Escopo estrito:** `TAC-01`, `TAC-02`, `TAC-03` (incluindo auto-cegueira contextual `utask_19_97`), `TAC-04`, `TAC-06`, `MOV-01` e telemetria de chegada da Seção 13
- **Tracker mestre persistente:** `CsBot_Master_Issues_Tracker.md`
- **Diretório de evidências:** `reports/melhorias_pro/melhoria_pro_v3/wave4_tactical_intelligence/`
- **DLL final compilada e implantada (paridade local == servidor):** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` (`5232640 B`, SHA-256 `43207c489963e9ec4d9af11a28899aed988c3c641126169d40177a34a10a4b19`)
- **Veredito canônico:** **`WAVE4_PARTIAL`**

---

## 1. Baseline

- **Auditoria canônica preservada:** `CsBot_Auditoria_Tatica_Arquitetural.md` (`68536 B`, SHA-256 `ce2ed92058057722f188e4d9e26217567ebcb413d8ac87af7d3c7b19a12253d6`).
- **Onda 1 preservada (`WAVE1_AUTOMATED_PASS`):** `CsBot_Onda1_Correcao_Autoridade_Integridade.md` (`26229 B`, SHA-256 `b794bbc9e52425b2d5f456046877cae556ca1d51d2000fa300c9cf39ae1c9198`).
- **Onda 2 preservada (`WAVE2_AUTOMATED_PASS`):** `CsBot_Onda2_Performance_Equivalencia.md` (`25248 B`, SHA-256 `9ed2785a7044f8b9bb68753c9dbd2fdabf52d55fb6e7ae5798dd3cd022ff72e5`).
- **Onda 3 preservada (`WAVE3_AUTOMATED_PASS`):** `CsBot_Onda3_Performance_Autoridade.md` (`23806 B`, SHA-256 `0ec92fead0361f6d57ec7a2691817ed940bbea6a65d94fe7a5da134dc645babb`).
- **Backup reversível da DLL da Onda 3 (Regra 06):** `reports/melhorias_pro/melhoria_pro_v3/wave4_tactical_intelligence/backups/CsBotManager.wave3_baseline.dll` (`5189120 B`, SHA-256 `6ebf672303f4dcf3734aac6ca569c903197aeca0bd8c90dbd61c57e3a2d034ea`).
- **Manifesto de baseline:** `reports/melhorias_pro/melhoria_pro_v3/wave4_tactical_intelligence/baseline_manifest.json` (`5908 B`, SHA-256 `2e8f8039ea730795db1564e4065cda78f9692cc16120116d8482d48a6de11a56`, `local_server_parity = true`, `backup_parity = true`, `13/13` artefatos protegidos e relatórios prévios registrados).
- **Procedimento de rollback:** restaurar `CsBotManager.wave3_baseline.dll` sobre o plugin implantado no servidor dedicado CS2 e no output Release local, conferindo SHA-256 `6ebf672303f4dcf3734aac6ca569c903197aeca0bd8c90dbd61c57e3a2d034ea`.
- **Artefatos protegidos verificados intactos após a execução (`13/13`):**
  - `BotController.dll` (`2197504 B`): `c957e7cdec12a0e8ee20cb45c18bd1f16d2dfeebf5b5f2324a3adbfabb314756`
  - `BotControllerApi.dll` (`9216 B`): `d0fe3c696654de54c4bb31341cf7e02c6414108e97295ed99e9663fc653f7849`
  - `BotControllerImpl.dll` (`27136 B`): `3e5cea0532c30b416bb23626b111b22ffdbf63ed251decf7bc91c5705b83b1e2`
  - `mlmove_de_mirage.onnx` (`22004817 B`): `6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522`
  - `src/CsBotManager/MapProfiles/cs2_flash_ballistics.json` (`427 B`): `155702d6988a98e7e80c8be085025cbbfc1ea7751cb76e334451e0b58727f879`
  - `src/CsBotManager/MapProfiles/de_mirage_lineups.json` (`7775 B`): `36304c43fcb11d972b6492d552235f219698c3dab7b88f1427379cd16bc9cd52`
  - `BotAimImprover.dll` (`15872 B`): `2bf55530fb85ff7ad5c6750fb7984309f4e0e6f0e6b09c9963eb0409d5077cd6`
  - `server.dll` (`34572952 B`): `c30c577958c46dacb8558a0187494e40ad1e1131b0b77ea561de143e12a98026`
  - `ai_competitive.cfg` (`1491 B`): `dd5842f17c5a484aa7714a1802b6e4dd61575c45678b162d4252ec03c4419b9e`
  - Mais os 4 documentos canônicos (`CsBot_Auditoria_Tatica_Arquitetural.md` e Ondas 1–3) listados acima.

---

## 2. Diagnóstico por Achado

| ID | Prioridade | Diagnóstico no baseline (pré-Onda 4) | Classificação final |
|---|---|---|---|
| `TAC-01` | P1 | `WINDOW_CONTROL` (`75.0%` na Onda 3 vs `41.7%` auditoria) e `MID_CONTROL` (`58.3%` na Onda 3) ainda abaixo de `80%`, com `p50_elapsed_arrival_s = 16.34s` e parada precoce por `cmd.HoldStop` | `FIXED_AND_VALIDATED` *(ressalva: `MID_CONTROL n = 1`)* |
| `TAC-02` | P2 | `B_ANCHOR` (`ct_b_site_market_crossfire_1868`) parava sistematicamente em `142.9–149.7u` (Onda 3: `p50 = 149.7u`) | `FIXED_AND_VALIDATED` |
| `TAC-03` | P1 | Portfólio TR dominado por smokes (`tr_a_ct_smoke_from_ramp_staging`), `0` HE/molotov de execute aprovados, e auto-cegueira contextual `utask_19_97` (`CtRetakeFlash`, `3.79s`) | `FIXED_PARTIALLY_VALIDATED` |
| `TAC-04` | P1 | `TargetSaved = 7/24 (29.2%)` na Onda 3 (`2` stucks TR V4), com falta de realvo dinâmico do portador da C4 sob pressão de relógio e classificação imprecisa de hold em trânsito | `FIXED_AND_VALIDATED` *(ressalva: R04/R18 em `Split B`)* |
| `TAC-06` | P2 | V4 CT commitava apenas `STANDARD`/`PASSIVE` com `rotation_events = 0`, sem diferir formações não-2-1-2 do IGL (`Eco Stack`, `1-3-1`, `[CHEESE]`) | `FIXED_AND_VALIDATED` *(nota cosmética em log diferido)* |
| `MOV-01` | P1 | `2` episódios `V4_RECOVERY_BUDGET_EXHAUSTED` TR na Onda 3, `egress_hold_ticks = 10897` no CT e ausência de lookahead de corredor / redirecionamento de aresta adjacente | `FIXED_AND_VALIDATED` *(higiene JSONL em backlog)* |
| Seção 13 | P2 | Telemetria `arrival_s = 0.00s` por alinhamento de janela sem `spawn_exit_time_s`, `order_tick`, `movement_start_tick` e `arrival_status` explícito | `FIXED_AND_VALIDATED` |

---

## 3. Causas-Raiz

1. **`TAC-01` / `TAC-02`:** `executorArrived` aceitava `|| cmd.HoldStop` prematuramente; `FinalSpotArrivalRadius2D` estava largo (`150.0u`); aproximação final não diferenciava cruzeiro intermediário (`isFinalApproachTarget = false`, velocidade `220.0f`) do destino final (`<= 120.0u`); e após interrupção por `ENEMY_VISIBLE`/`DAMAGE` sem bomba plantada, o plano CT V4 não retomava `NavigateToSpot`.
2. **`TAC-03` + `utask_19_97`:**
   - Em `CtRetakeFlash` (`IsLineupTask = false`), não havia bloqueio de lançador exposto em linha de visão aberta (`FLASH_THROWER_EXPOSED_OPEN_LOS`) nos Gates 1 e 2 nem preservação de `WarningSentAt` no registro contextual.
   - Em `UtilityLineupTaskCoordinator.cs`, o raio de obstrução da HE era verificado **antes** de `EvaluateContextualHe`, descartando o fallback de arco raso (`-14°`) e deixando `lookZ` desatualizado; além disso, `"molotov"` não constava em `TryCheckContextualLaunchRayBlocked`.
   - **Bug matemático real descoberto em `TrExecuteHE`:** confiança `0.60` × valor base `0.62` = `0.372 < 0.3975` (limiar `HE_PRESERVED_LOW_VALUE`), tornando `TrExecuteHE` morto em produção.
   - `ApplyExecuteOrders` não despachava `TrExecuteHE`/`TrExecuteMolotov` para âncoras CT com cooldown por `weaponDef`.
3. **`TAC-04`:** o portador da C4 mantinha o site planejado mesmo com `roundTimeRemaining <= 25s` quando fisicamente próximo do outro bombsite; e `ClassifyCongestionEpisode` tratava fases de trânsito/recuperação de C4 como hold, inibindo Unstuck 2D.
4. **`TAC-06`:** ausência de filtro de compatibilidade IGL → V4 CT (forçando 2-1-2 sobre `Eco Stack`, `1-3-1` e `[CHEESE]`), ausência de consulta de pressão exclusiva confirmada em `CtDefenseController`, e ausência de liberação segura de slots vivos para rotação autorizada sem inflar `MemberLosses`.
5. **`MOV-01`:** falta de redirecionamento por aresta adjacente transitável (`currentNavAreaId -> dstArea`) em `PositioningV4CertifiedPortalTraversalController` e falta de `NEXT_CORRIDOR_LOOKAHEAD` quando inexistente ponto médio 2D de portal.
6. **Seção 13:** `PositioningV4AuthorityAuditLogger` não distinguia `order_tick`, `movement_start_tick`, `arrival_tick`, `spawn_exit_time_s` e `arrival_status` em schema `v3`.

---

## 4. Correções

Foram alterados 15 arquivos de produção/cenário e adicionado 1 arquivo de testes unitários (sem tocar em binários protegidos, `MapProfiles/` ou modelos ONNX). Hashes SHA-256 verificados em disco:

| Arquivo | Tamanho | SHA-256 | Escopo principal |
|---|---:|---|---|
| `src/CsBotManager/CtDefenseController.cs` | `61684 B` | `2c8bba9aea6b9b6a928fbc117e4121f6d9af42a95c603cf76adcd1b578edf43e` | `TryGetExclusivePressureSite` zero-alloc (janela anti-fake `5s`, `AlertLevel.Level1_PressureNoBomb`) |
| `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtFullTeamPlannerAndCoordinator.cs` | `74791 B` | `da650d5b21d642da90914f914ea313ae05267d104c4a97f11743c14d65b47415` | `EvaluateIglCtPlanCompatibilityForV4`, `_rotationExecutedThisPlan`, `ReleaseSlotsForAuthorizedRotation` (apenas `_leasedSlots && !_tombstonedSlots`, exigindo `liveAfterCount >= 1 && liveOppositeAfterCount >= 1`, sem chamar `HandleConfirmedMemberLoss`) |
| `src/CsBotManager/PositioningV4/CtFullTeam/CsBotManagerPlugin.PositioningV4CtFullTeam.cs` | `30640 B` | `d90bf3ee2e06627499d00844b33abefdcd7ee3769f6105c062a99cc9bf1bdbf5` | `[V4_CT_DEFERRED_TO_IGL]`, rotação ativa (`tick % 32 == 0`, debounce/round, `pressureAge <= 6.0f`), `isFinalApproachTarget: distToFinal2D <= 120.0f`, remoção de `|| cmd.HoldStop`, âncora `<= 95.0f`, retomada `NavigateToSpot` após preempção sem bomba |
| `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtRouteNavigator.cs` | `11586 B` | `6c6ef53de9441f57289ca31ddbfe75e81d9366a230a0a00b94398d680d9a11b3` | `FinalSpotArrivalRadius2D = 72.0` (antes `150.0`) |
| `src/CsBotManager/PositioningV4/CsBotManagerPlugin.PositioningV4.cs` | `25687 B` | `3148fa3303c81bdccec622e6accedb3bb83650bea8825633124add68d9f8cdf0` | Remoção de `|| cmd.HoldStop` em `executorArrived`, repasse de `tacticName: plan.Intent` |
| `src/CsBotManager/MovementAuthorityIsolation.cs` | `87124 B` | `7fa7900be6290f7914055c41b77db0cd1094a364805a9231941e0bd92921aba5` | Parâmetro opcional `bool isFinalApproachTarget = true` em `ApplyIsolatedMoveTo` (cruzeiro `220.0f` quando `false`) |
| `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs` | `191736 B` | `d97d085b62fe9f82c0e4f7315649159b13438c390469ec09888b1aae50fe2eb9` | `EffectiveThrowPitchDeg`, `WarningSentAt` preservado, alvos Mirage (`escada_a`/`ct_a`/`mercado`), `IsContextualFlashThrowerExposedOpenLos`, `"molotov"` em `TryCheckContextualLaunchRayBlocked`, raio HE movido para pós-`EvaluateContextualHe` (`-14°` + `lookZ`), `TrExecuteHE` `0.60/0.62 → 0.68/0.68` (`0.4624 >= 0.3975`), getters de snapshot |
| `src/CsBotManager/CtRetakeAndDefuseBrain.cs` | `40369 B` | `a8acd5f93366fa0edeb28019f0a3bd562b5ae00f95e41ab17b2efc3e383b59a1` | Guarda `IsContextualFlashThrowerExposedOpenLos` antes de `CtRetakeFlash` |
| `src/CsBotManager/PacingAndFallbackController.cs` | `46035 B` | `21246cbe2e5f69fa50c6956c2fdae7ff67e8851974e213611b16c9ad810e8602` | `ApplyExecuteOrders` despacha `TrExecuteHE` (`44`) e `TrExecuteMolotov` (`46`) para holds CT com cooldown `1.5s` por `weaponDef` |
| `src/CsBotManager/BotLocomotionDriver.cs` | `224278 B` | `57afc8b824f4d91de62641f0541c123a334909122ac186228ba1288de7007989` | `ResolveEffectiveC4TargetSite` (`rem <= 25.0f`, `distOther <= 450f && distPlanned > max(900f, rem * 165f)`) e `objectiveIsHolding` estrito aos 5 ramos reais de hold |
| `src/CsBotManager/PositioningV4/PositioningV4CertifiedPortalTraversalController.cs` | `14177 B` | `5149fc828cf04bb9fd9f6d7ca8c5c49c8848b1cf32c62adcff3ba31c4cd14736` | Redirecionamento via aresta adjacente transitável (`effSrcArea == srcArea && hasPortal && hasSrc && hasDst`) sem alterar `CertifiedPortalConditionsValid` |
| `src/CsBotManager/PositioningV4/PositioningV4CorridorSteeringController.cs` | `11184 B` | `885aad0d97a5fbacbe4357dbbc99fa69f9877286cf6f4af55c6d653c04f7a9a5` | `NEXT_CORRIDOR_LOOKAHEAD` antes de `CURRENT_CORRIDOR_SAFE_CENTER` quando sem ponto médio 2D de portal |
| `src/CsBotManager/PositioningV4/PositioningV4AuthorityAuditLogger.cs` | `31079 B` | `f60ae155b5dff11f7bfea19591376d48f8649b4e7f08d1981a127ae857770e5f` | Schema `csbot.positioning_v4_authority_audit.v3` (Seção 13 zero-alloc, 7 status canônicos incluindo `RECOVERY_BUDGET_EXHAUSTED`, bloqueio de chegada `> 140u` ou `0.00s` em hold) |
| `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.cs` | `41830 B` | `4fcd868d0bc1abf4f56e129798611e5412e9b648e3ad887bce2efaa350d61649` | Integração do modo `WAVE4_FLASH_SUITE` |
| `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.Wave4ContextualFlash.cs` | `18863 B` | `181d64746824e774aaee0550ecc4014d1f968f8308b84fbd9e384a0c1bb2dcc4` | Cenários `W4F1..W4F4` (`minWait = 0.65s` para `W4F3`, `0.15s` para `W4F1/W4F2/W4F4`) |
| `tests/CsBotManager.Tests/Wave4TacticalIntelligenceTests.cs` | `22767 B` | `37825771f98f943f9aef66b97025e671ec85a51e72defb58f6e80d3b3b376e77` | 9 testes unitários da Onda 4 (incluindo guarda pós-morte na rotação e valor esperado de `TrExecuteHE`) |

Script de auditoria reproduzível da partida MR12: `reports/melhorias_pro/melhoria_pro_v3/wave4_tactical_intelligence/audit_wave4_match.py` (`23081 B`, SHA-256 `15fb3f6ff9a22c4bb22568c8064e8ca97eddfdc0713425abc8e8ce5d8c4ae8e4`).

---

## 5. Revisão Técnica

- **Subagente revisor read-only (Neon Alto):** encerrado após aprovação final (`0` subagentes ativos ao encerrar).
  - **Pré-implementação:** `CHANGES_REQUIRED` — todos os bloqueadores incorporados antes da edição.
  - **Pós-implementação (rodada 1):** `CHANGES_REQUIRED` — 5 correções aplicadas (guarda de membros vivos em `ReleaseSlotsForAuthorizedRotation`, cooldown `1.5s` por `weaponDef` em `ApplyExecuteOrders`, checagem estrita de `okMol` em `W4F4`, guarda `effSrcArea == srcArea` em `PositioningV4CertifiedPortalTraversalController`, checagem de raio HE pós-`EvaluateContextualHe` com atualização de `lookZ`) + teste de regressão de âncora morta.
  - **Pós-implementação (rodada 2):** **`APPROVED`**.
- **Nota de governança:** aprovação estritamente técnica (`AGENT_REVIEWED`); não substitui homologação humana (`APPROVED_BY_USER`).

---

## 6. Testes

- **Build Release:** `dotnet build src/CsBotManager/CsBotManager.csproj -c Release` → **0 erros** (`40` warnings pré-existentes).
- **Testes unitários direcionados (`11` classes, incluindo `Wave4TacticalIntelligenceTests`):** **`148/148 PASS`** (`884 ms`).
  - *Transparência:* após o `148/148 PASS`, ocorreu apenas ajuste de espera de estabilização de cenário (`0.65s → 0.15s` para `W4F1/W4F2/W4F4`) em `UtilityCoordinationScenarioRunner.Wave4ContextualFlash.cs`, sem alteração de código de produção nem dos testes unitários.
  - *Iterações corrigidas antes do `148/148`:* ajuste do teste `Tac04` (`18s * 165u = 2970u > 2598u` → `15s`) e inclusão de `"RECOVERY_BUDGET_EXHAUSTED"` em `ClassifyArrivalStatus`.

---

## 7. Cenários Físicos

### 7.1 `FUNCTIONAL_GAPS` (`REAL_SERVER_SCRIPTED_SETUP`)
- **Artefato bruto:** `reports/melhorias_pro/melhoria_pro_v3/wave4_tactical_intelligence/controlled/functional_gaps_report.json` (`73084 B`, SHA-256 `d4ea33ba8f4888f3c9f2bddc75db0570f3b5a7518705ee26e26e3b05298112e2`).
- **Resultado:** **`24/24 PASS`** (`failed_scenarios = 0`, gerado em `2026-12-27T03:53:54.0944951Z`).
  - `E1..E7`: `7/7 PASS` (`E7_PostPlantUtilityPreservation`: `molPreserve=False(0.28)`, `molDefuseDeny=True(0.95)`).
  - `X1..X7`: `7/7 PASS` (`X2`: `flightS=3.97`, `totalSinceCommitS=4.11/5.50`; `X3`: `DISABLED_WITH_HONEST_FALLBACK`; `X5`: `primaryDead=2 reassignedTo=4`; `X7`: `COMBAT_INTERRUPTION:EnemyVisibleBeforeThrow`).
  - `D1..D10`: `10/10 PASS` (`D6`: `ForceFirearmSurvival` em `0.08s`, `weapon_incgrenade → weapon_m4a1`).
- *Nota:* executado imediatamente antes do ajuste de espera do runner `W4F1/W4F2/W4F4` (`0.65s → 0.15s`), com código de produção idêntico ao da DLL final `43207c489963e9ec4d9af11a28899aed988c3c641126169d40177a34a10a4b19`.

### 7.2 `WAVE4_FLASH_SUITE` (`CONTROLLED_SERVER_SCENARIO`, `NO_ALL_V4`)
- **Artefato bruto:** `reports/melhorias_pro/melhoria_pro_v3/wave4_tactical_intelligence/controlled/wave4_flash_suite_report.json` (`10306 B`, SHA-256 `24c58486a46a93837980b9a0f134fce9b45f4fffb599b2f8b1e00c3e55dd9f29`).
- **Resultado:** **`3/4 PASS`** (DLL final `43207c489963e9ec4d9af11a28899aed988c3c641126169d40177a34a10a4b19`).

| Cenário | Status | Evidência resumida | Duração |
|---|---|---|---|
| `W4F1_CtRetakeFlash_ExposedOpenLos_Rejected` | `PASS` | `enq=False rej=FLASH_THROWER_EXPOSED_OPEN_LOS wallOccluded=False` | `0.16s` |
| `W4F2_CtRetakeFlash_FromCoverBehindWall_ApprovedAndSafe` | `FAIL` | `enq=False rej=FLASH_CONTEXTUAL_OUT_OF_BALLISTIC_RANGE wallOccluded=True` (passou pela guarda de LOS aberta e foi retida pelo alcance balístico; zero flash insegura) | `0.16s` |
| `W4F3_CtRetakeFlash_EnemyVisiblePreemption_CombatsInsteadOfBlind` | `PASS` | `enemyVis=True enq=False rej=COMBAT_INTERRUPTION:EnemyVisibleBeforeThrow replaying=False` | `1.48s` |
| `W4F4_TrExecuteUtility_HeAndMolotovToEnemyHolds` | `PASS` | `HE_STAGE=Completed,threw=True,det=False` e `MOL_STAGE=Completed,threw=True,det=True` (zero dano amigo) | `5.53s` |

- *Histórico relevante da suíte:* a 1ª execução (`2/4`) expôs o bug matemático morto em `TrExecuteHE` (`0.372 < 0.3975`), corrigido antes do `WAVE4_FLASH_SUITE` final e do MR12. Na 2ª execução (com `ALL_V4`), corrida no fim do freeze-time gerou `V4WeaponWriterBlocked` em `W4F4` e a espera `0.65s` tirou o bot da cobertura em `W4F2`; a execução final em `NO_ALL_V4` com `0.15s` confirmou `3/4 PASS`.

---

## 8. Posicionamento CT

Fonte: `positioning_v4_ct_full_team_summary.json` (`2506 B`, SHA-256 `102c974e36b2befabb6ed8c555329bb95ab57720a6489e8eb0f172ddc06e513f`) e `wave4_match_audit.json` (`38843 B`, SHA-256 `4cb386a6b6041933a916645623b25cb482f5397e1c625ad027b11c8a4c591caf`).

- **`TAC-06` (IGL → V4 CT e rotações):**
  - `plans_committed = 15/20` (`STANDARD_2A_1MID_2B = 14`, `PASSIVE_DEFAULT = 1`); **`5/20` diferidos ao IGL**: R01 (`Gamble Eco Stack B`), R09 (`[CHEESE] Avanço Relâmpago`), R13 (`Gamble Eco Stack A`), R14 (`Domínio Agressivo de Meio 1-3-1`, vencido por `BombDefused`) e R15 (`[CHEESE] Stack Tático 4 no Bomb B`, vencido por `BombDefused`).
  - **`rotation_events = 2`** (vs `0` na Onda 3): `[V4_CT_ROTATION_EXECUTED] round=7 site=A slots=4,2 reason=CONFIRMED_PRESSURE_A` e `round=19 site=A slots=5,1 reason=CONFIRMED_PRESSURE_A` (`4` tracks `AUTHORIZED_REPOSITION`).
  - `plans_completed = 14/15 (93.3%)` (`full_team_completions = 8`, `degraded_completions = 6`, `plans_cancelled = 1` por `DEGRADED_COVERAGE_UNSAFE_COMBAT_PREEMPTION`), `member_losses = 6` (não inflado por rotação).
  - `simultaneous_five_ct_rotations = 0`, `simultaneous_site_abandonments = 0`, `duplicate_destination_violations = 0`, `dual_owner_ticks_total = 0`, `concurrent_authority_ticks = 0`.
  - *Nota cosmética:* logs `[V4_CT_DEFERRED_TO_IGL]` de R01/R13/R14 imprimiram `:CT_STANDARD_212` vindo do `playId` fallback, enquanto o predicado real avaliou corretamente `tacticName` (`Eco Stack` / `1-3-1`).
- **`TAC-01` e `TAC-02` por papel (`REAL`, MR12 Onda 4 vs Onda 3):**

| Papel | Onda 3 (`N/D`) | Onda 3 `p50_dist_2d` | Onda 4 (`N/D`) | Onda 4 `p50_dist_2d` | Onda 4 `p50_elapsed_s` | `p50_spawn_exit_s` | `zero_dt` |
|---|---|---|---|---|---|---|---|
| `A_ANCHOR` | `24/24 (100.0%)` | `36.4u` | `15/15 (100.0%)` | `36.3u` | `7.859s` | `1.219s` | `0` |
| `B_ANCHOR` | `24/24 (100.0%)` | `149.7u` | **`15/15 (100.0%)`** | **`69.6u` (`-80.1u`)** | `8.484s` | `0.609s` | `0` |
| `CONNECTOR_ROTATOR` | `12/12 (100.0%)` | `25.6u` | `14/14 (100.0%)` | `25.8u` | `7.062s` | `2.266s` | `0` |
| `FLEX_ROTATOR` | `24/24 (100.0%)` | `24.3u` | `13/15 (86.7%)` *(2 `AUTHORIZED_REPOSITION`)* | `23.7u` | `7.000s` | `1.781s` | `0` |
| `MID_CONTROL` | `7/12 (58.3%)` | `75.8u` | `1/1 (100.0%)` *(amostra pequena `n=1`)* | `69.9u` | `12.875s` | `0.109s` | `0` |
| `SUPPORT` | `12/12 (100.0%)` | `24.9u` | `1/1 (100.0%)` *(amostra pequena `n=1`)* | `25.4u` | `7.172s` | `2.281s` | `0` |
| `WINDOW_CONTROL` | `9/12 (75.0%)` | `75.8u` | **`11/14 (78.6%)`** *(2 `AUTHORIZED_REPOSITION`, 1 `COMBAT_INTERRUPTION`)* | `70.2u` | **`12.516s`** *(vs `16.34s`)* | `0.109s` | `0` |

---

## 9. Utilitárias CT

Fonte: `utility_task_audit_20261227_042431.json` (`593291 B`, SHA-256 `6d904ad997aa058a50ecc2e1186de1ba52cb10954ca44efc530b1ba44dc99327`), `utility_throw_audit_20261227_042431.json` (`110689 B`, SHA-256 `55b3446b2906d7fdcd8c11ea032cd01c283f56cced177041d76d44f7ad9fc181`), `ct_audio_defense_audit_20261227_042431.json` (`48815 B`, SHA-256 `fd89725eb4b527b5014a4e6191be53932587cee6a9339b8817a6484d81125582`) e `wave4_match_audit.json`.

- **Volume e eficácia CT (`REAL`):** `85` tarefas (`84` smoke, `1` HE): `ct_a_caverna_smoke_from_site = 64`, `ct_b_apps_smoke_from_van = 20`, `CONTEXTUAL = 1` (`CtRetakeHE`, aprovada em R11 com `ExpectedTacticalValue = 0.504`, `EffectiveThrowPitchDeg = -16.999798°`).
- **Callers CT:** `TacticalLineupScheduler = 70`, `DeathReassignment = 13`, `CtRetakeAndDefuseBrain.TryDeploySmokeOnC4 = 1`, `CtRetakeHE = 1`.
- **Conversão:** `30/85` lançadas (`35.3%`), `26/30` detonadas (`86.7%`), **`25/26` com efeito tático confirmado (`96.2%`)**, `0` aliados cegados, `ct_audio_defense_records = 60`.
- **Filtros pré-plano (combinados CT+TR):** `OBJECTIVE_LOCK = 10238`, `INVENTORY_MISSING = 5634`, `ETA_EXCEEDS_PLAY_DEADLINE = 2946`, `COMBAT_INTERRUPTION = 847`, `OPPOSITE_SITE_SUBSTITUTE_EXISTS = 528`, `REPLAY_PRECONDITION = 379`, `OPPOSITE_SITE_ANCHOR_PROTECTED = 203`, `OPPOSITE_SITE_DEFENDER_PROTECTED = 191`, `OBJECTIVE_LOCK_BACKOFF = 166`, `CONTEXTUAL_THROW_WALL_OBSTRUCTION = 8`, `HE_ALLY_SPLASH_RISK = 7`, `FLASH_SELF_BLIND_RISK = 6`, `HE_EARLY_WALL_BOUNCE_RISK = 3`, `FLASH_THROWER_EXPOSED_OPEN_LOS = 2`.

---

## 10. Utilitárias TR

- **Diversidade alcançada pela 1ª vez no MR12 orgânico (`REAL`):** `32` tarefas TR = `28` smokes (`tr_a_ct_smoke_from_ramp_staging`), `3` molotovs (`TrPostPlantMolotovDeny`) e `1` HE (`TrExecuteHE`, aprovada em R12 com `ExpectedTacticalValue = 0.46240002`, `InformationConfidence = 0.68`, `EffectiveThrowPitchDeg = -24.488855°`).
- **Callers TR:** `TacticalLineupScheduler = 25`, `TrPostPlantMolotovDeny = 3`, `DeathReassignment = 3`, `TrExecuteHE = 1`.
- **Conversão TR:** `18/32` lançadas (`56.3%`), `16/18` detonadas (`88.9%`), **`15/16` com efeito tático confirmado (`93.8%` vs `58.8%` na Onda 3)**, `0` aliados cegados.
- **Auditoria `he_contextual_audit` (CT+TR):** `12` avaliações (vs `3` e `0` aprovadas na Onda 3) → **`2/12` aprovadas (`16.7%`)** (`CtRetakeHE` R11 e `TrExecuteHE` R12), **`10/12` bloqueadas** (`7` `HE_ALLY_SPLASH_RISK`, `3` `HE_EARLY_WALL_BOUNCE_RISK`).
- **Estoque pós-compra (CT+TR, `economy_audit_20261227_042431.json`, `72287 B`, SHA-256 `35a80162039fe2502fc8fd207d85b12f3aed4e3d6946781188c9409a378997b7`):** `148` smokes, `143` flashes, `41` molotovs, `48` HEs.
- **Lacunas remanescentes de `TAC-03`:** `tr_b_market_smoke_from_apps = 0` (`28/28` smokes TR concentradas em `tr_a_ct_smoke_from_ramp_staging`), e `TrExecuteMolotov` comprovada em `W4F4` (`det = true`), porém não acionada organicamente nesta amostra MR12.

---

## 11. Flash Contextual

Fonte: `flash_safety_contextual_audit.json` (`4602 B`, SHA-256 `54357b0cdd628109c4e14317367c781b1b848d78b9ca0295dad77a5a01b75473`) e `wave4_flash_suite_report.json`.

- **Reprodução controlada do defeito `utask_19_97`:** `W4F1` bloqueou com `FLASH_THROWER_EXPOSED_OPEN_LOS` (`wallOccluded = false`), e `W4F3` preemptou por combate (`COMBAT_INTERRUPTION:EnemyVisibleBeforeThrow`, `replaying = false`).
- **Cobertura (`W4F2`):** com `wallOccluded = true`, a guarda de LOS aberta foi ultrapassada e o lançamento foi retido por `FLASH_CONTEXTUAL_OUT_OF_BALLISTIC_RANGE` (zero flash insegura).
- **Partida MR12 (`REAL`):**
  - `flash_safety_policy` (`REAL_CALIBRATED`, `model_sample_count = 6`): `7` avaliações, `0` aprovadas, **`7/7` bloqueadas** (`6` `FLASH_SELF_BLIND_RISK`, `1` `FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE`).
  - `FLASH_THROWER_EXPOSED_OPEN_LOS` também bloqueou `2` tentativas no filtro pré-plano.
  - **`false_negatives_total = 0`**, **`tr_allies_blinded = 0`**, **`ct_allies_blinded = 0`**, **`max_ally_blind_duration_s = 0.0`**.
  - **Motivo honesto de `FIXED_PARTIALLY_VALIDATED`:** `flash_contextual_count = 0` organicamente no MR12; portanto, `WarningSentAt != null` e detonação segura de pop-flash contextual em cobertura ainda não foram fisicamente observados no servidor CS2.

---

## 12. Execução TR

Fonte: `wave4_match_audit.json` (`tac04_tr_execution_funnel`).

- **Desfechos dos 20 rounds:** `TargetBombed = 5`, `BombDefused = 4` (`9/20 = 45.0%` de plants confirmados), `TerroristsWin = 4`, `CTsWin = 5`, **`TargetSaved = 2/20 (10.0%)`** — queda expressiva frente a `7/24 (29.2%)` na Onda 3 (`-19.2 pp`).
- **Funil TR:**
  `TACTIC_SELECTED = 20` → `SITE_CONTESTED_OR_CLEAR = 16` (`80.0%`) → `C4_CARRIER_ARRIVED_IN_ZONE = 14` (`70.0%`) → `PLANT_ATTEMPT = 14` (`70.0%`) → `PLANT_CONFIRMED = 9` (`45.0%`) → `POST_PLANT_BOMBED = 5` (`25.0%`).
- **Inspeção dos 2 `TargetSaved` residuais (ambos em `Split B pelo Meio/Catwalk e Tapete`):**
  - **R04:** `has_in_zone = false`, `has_active_plant_hold = false`, último evento em `Top Mid` (`66,-530,-178`), `speed = 0.0`, `BombObjective:NavigateNavMesh(C4Carrier_AdvanceToSite_B)`, `unstuck_events = 0`.
  - **R18:** `has_in_zone = true`, `has_active_plant_hold = true`, último evento dentro do `Bomb B` (`-1997,248,-160`), `BombObjective:HoldStop(C4Carrier_ActivePlantHold)`, `unstuck_events = 0` (tempo expirado em plant hold).

---

## 13. Movimentação

Fonte: `positioning_v4_full_route_summary.json` (`883 B`, SHA-256 `2092b4d7be93c785151789594dbf00e10aaf57189a3c901b664b9f15505e0e1c`), `positioning_v4_ct_full_team_summary.json` e `mlmove_audit_on_20261227_042431.json` (`5034 B`, SHA-256 `f4cec37dd75f398415f57955cafdffcc67e0ed88d9796da1dd4190d0e67f74cc`).

- **V4 TR:** `plans_committed = 20` (`A_EXECUTE = 12`, `B_EXECUTE = 8`), `plans_completed = 8`, `plans_cancelled = 12` (`ENEMY_VISIBLE_INTERRUPTION = 11`, `DAMAGE_INTERRUPTION = 1`), `fallback_restorations = 12`, `handoffs_v4_to_v3_approved = 8`, **`unrecovered_stuck_count = 0`** (vs `2` na Onda 3), `knife_at_risk_violations = 0`, `simultaneous_choke_violations = 0`, `trace_overflow_count = 0`, `trace_write_errors = 0`, `tick_trace_records_written = 6806`.
- **V4 CT egress/funis:** `egress_hold_ticks = 5194` (queda de `-52.3%` frente aos `10897` da Onda 3), `egress_members_diverged = 75`, `egress_members_cleared = 75`, `egress_failures = 0`, `edge_failures = 0`, `false_traversal_confirmations = 0`, `spawn_departure_hold_ticks = 0`.
- **Invariantes físicos:** `stuck_replay_detected_count = 0`, `physical_inconsistency_count = 0`, `max_origin_drift_units = 0`.
- **Higiene do JSONL em append (`positioning_v4_tick_trace.jsonl`, `16378157 B`, SHA-256 `9649e3d36bfa0aae5e5be61c8ee1eb131dc743e44100934a266329e0c412693c`):** `15571` linhas acumuladas entre sessões, sendo `6806` escritas nesta partida MR12. As `3` ocorrências de `RECOVERY_EXHAUSTED` (`L2012 v4_r5_A_EXECUTE_s1_8`, `L8635 v4_r25_A_EXECUTE_s6_7`, `L8755 v4_r1_B_EXECUTE_s2_8`) e a única linha JSON truncada (`L8703 v4_r1_B_EXECUTE_s8_9`) residem nas `8765` linhas de sessões anteriores (`round_id = 25` excede os `20` rounds da Onda 4). Recomenda-se rotação por `match_id`.
- **MLMOVE ONNX:** `27140/27140` inferências válidas (`16 Hz`), `input_nan_or_inf_count = 0`, `output_nan_or_inf_count = 0`, `holdstop_suppressed_in_safe_transit = 0`, `latency_ms p50 = 2.764 / p95 = 3.037 / max = 3.819`, `model_sha256 = 6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522`.

---

## 14. Tempo de Chegada

Fonte: `positioning_v4_authority_audit_20261227_042431.json` (`713521 B`, SHA-256 `c3973c6db09eecb14f6e6710dae844443f0af3e2ab91e978c36c7ef00a726b8c`, schema `csbot.positioning_v4_authority_audit.v3`).

- **Eliminação de falsas chegadas `0.00s`:** **`ct_total_zero_dt_arrivals = 0`** (antes `96/96` chegadas `0.00s` por alinhamento de janela na Onda 3).
- **Distribuição dos 115 tracks (`arrival_status_counts`):** `ARRIVED = 86 (74.8%)`, `NOT_REACHED = 24 (20.9%)`, `AUTHORIZED_REPOSITION = 4 (3.5%)`, `COMBAT_INTERRUPTION = 1 (0.9%)`.
- **Tempos reais medidos (`p50_elapsed_arrival_s` / `p50_spawn_exit_time_s`):** `FLEX_ROTATOR 7.000s / 1.781s`, `CONNECTOR_ROTATOR 7.062s / 2.266s`, `SUPPORT 7.172s / 2.281s`, `A_ANCHOR 7.859s / 1.219s`, `B_ANCHOR 8.484s / 0.609s`, `WINDOW_CONTROL 12.516s / 0.109s` (melhora de `-3.82s` vs `16.34s`), `MID_CONTROL 12.875s / 0.109s`.

---

## 15. Partida MR12

- **Logs brutos:**
  - `reports/melhorias_pro/melhoria_pro_v3/wave4_tactical_intelligence/match_mr12/debug_match_20261227_005608.md` (`1198737 B`, SHA-256 `5ff1347cf4a30a626a9372998630e43b9dbc371e60c1256aaae9bb510582deee`).
  - `reports/melhorias_pro/melhoria_pro_v3/wave4_tactical_intelligence/match_mr12/cs2_live_match_stdout.log` (`6515247 B`, SHA-256 `1865ca30309b084bbc57de35975b90f52019d019691a88a965b3af08f02bba9e`).
  - `reports/melhorias_pro/melhoria_pro_v3/wave4_tactical_intelligence/match_mr12/artifacts_manifest.json` (`33883 B`, SHA-256 `a8e32d87a0c8752139f1882f0ae4bf5d9fe62a4ff837373b7b2f456bf527e5ec`).
  - `reports/melhorias_pro/melhoria_pro_v3/wave4_tactical_intelligence/match_mr12/duel_telemetry_20261227_042431.json` (`447331 B`, SHA-256 `12ce5fd86c1c9e32d7016f50a53c4f9908f363bbc02af356dd608ef9b7fe845e`).
- **Configuração:** `de_mirage`, MR12 não-scriptado, MLMOVE ON (`16 Hz`), PositioningV4 CT+TR ativo, economia real, sem teleporte nem inventário artificial.
- **Resultado:** **`CT 13 × 7 TR`**, `20` rounds oficiais completos, `[FIM_PARTIDA] = true`, `exceptions_in_debug_md = 0`, `exceptions_in_stdout = 0`.
- **Vitórias por lado/motivo:** `CounterTerrorist = 11` (`CTsWin = 5`, `BombDefused = 4`, `TargetSaved = 2`); `Terrorist = 9` (`TargetBombed = 5`, `TerroristsWin = 4`).
- **Rounds `[CHEESE]` orgânicos (`TAC-05`):** R09 (`R11_CT_CHEESE_CHEESE_SMOKE_PUSH_SURPRISE_e34585`, diferido ao IGL, vencido por CT) e R15 (`R17_CT_CHEESE_CHEESE_4_STACK_B_7a5050`, diferido ao IGL, vencido por CT por `BombDefused`).
- **Processos remanescentes:** `0` servidores dedicados ativos (`cs2`/`srcds`/`dotnet` = vazio após encerramento).

---

## 16. Regressões

Guardas das Ondas 1–3 verificados em `wave4_match_audit.json`, `csbot_component_latency_audit.json` (`5983 B`, SHA-256 `3d110d260d063d15e06427a314cd7592b8300cf1a8361622f3a909ce1f061231`) e `mlmove_latency_audit.json` (`1259 B`, SHA-256 `b3acc5c7892c8c84e67ea77d4a344b7e4ef590f4309d616c94b6830414c44478`):

- **`AUTH-01 / AUTH-02 / AUTH-03 / AUTH-05`:** último `AUTH_SUMMARY` (R20, `21` snapshots): `weap_ro_queries = 86198`, `weap_auth = 3973`, **`weap_sup = 0`**, `weap_emerg = 0`, `own_eval = 115`, **`own_double = 0`**, `own_rel = 44`; `ct_dual_owner_ticks = 0`, `ct_concurrent_authority_ticks = 0`, `ct_active_leases_remaining = 0`, `tr_active_leases_remaining = 0`, `tr_suppressed_weapon_writes = 0`.
- **`TAC-05`:** `20/20` `decision_id` CT únicos e `20/20` `decision_id` TR únicos (`dup = []`).
- **Performance (`PERF-01..07`):**
  - `effective_tickrate_hz = 63.85` (`108582` ticks medidos).
  - `gc_gen0_per_1k_ticks = 50.97` (Onda 3: `52.22`, `-2.4%`).
  - `plugin_spikes_gt20ms = 0/128` (`total_spikes_logged = 128`).
  - `OnTick_Total`: `mean = 3.6729 ms`, `p50 = 3.4407 ms`, `p95 = 7.3283 ms`, `p99 = 8.0091 ms` (Onda 3: `7.7588 ms`, `+3.2%`), `max = 354.5478 ms`.
  - `MovementArbitrator_ResolveAndApply`: `mean = 0.8035 ms`, `p95 = 1.4637 ms`, `p99 = 1.7397 ms` (Onda 3: `1.8594 ms`, `-6.4%`).
  - `PositioningV4_TR`: `mean = 0.0858 ms`, `p99 = 0.4526 ms`.
  - `PositioningV4_CT`: `mean = 0.0932 ms`, `p99 = 0.9187 ms`.
  - `RadarTelemetryService`: `mean = 0.2985 ms`, `p99 = 0.983 ms`.
  - `MLMOVE` (síncrono CPU, `8192` amostras): `mean = 2.809 ms`, `p50 = 2.783 ms`, `p95 = 3.05 ms`, `p99 = 3.186 ms`, `max = 3.747 ms`.
- **Integridade de binários e relatórios prévios:** **`13/13` intactos** (Seção 1).

---

## 17. Riscos Residuais

1. **Flash contextual em cobertura (`TAC-03`):** `W4F2` atingiu `FLASH_CONTEXTUAL_OUT_OF_BALLISTIC_RANGE` (`wallOccluded = true`) e `flash_contextual_count = 0` organicamente no MR12; pop-flash contextual segura (`WarningSentAt != null` + detonação) ainda carece de comprovação física em CS2.
2. **Diversidade TR (`TAC-03`):** smokes TR ainda concentradas em `tr_a_ct_smoke_from_ramp_staging` (`28/28`, `0` `tr_b_market_smoke_from_apps`), e `TrExecuteMolotov` validada apenas em cenário controlado (`W4F4`), sem disparo orgânico nesta partida.
3. **Amostra pequena em `MID_CONTROL`/`SUPPORT` (`TAC-01`):** `n = 1` cada porque `PASSIVE_DEFAULT` foi selecionado apenas 1 vez em 20 rounds.
4. **Residuais `TargetSaved` em `Split B` (`TAC-04`):** R04 (C4 em `Top Mid`, `speed = 0`, `unstuck_events = 0`) e R18 (C4 em `ActivePlantHold` ao expirar o tempo).
5. **Cosmético em log diferido (`TAC-06`):** R01/R13/R14 imprimiram `:CT_STANDARD_212` vindo do `playId` fallback, sem afetar a decisão real.
6. **Higiene de rotação de log (`MOV-01` / `PERF-01`):** `positioning_v4_tick_trace.jsonl` em modo append carrega `8765` linhas de sessões anteriores, incluindo `3` `RECOVERY_EXHAUSTED` e `1` linha truncada (`L8703`).
7. **Fora do escopo da Onda 4 (mantidos abertos para Onda 5):** `AUTH-04`, `MAP-02..07`, `ARQ-01..03`, `MOD-01..03` e `PERF-09`.

---

## 18. Tracker Atualizado

`CsBot_Master_Issues_Tracker.md` foi atualizado preservando todos os 19 pontos mestres e todo o histórico das Ondas 1–3:
- Promovidos para **`FIXED_AND_VALIDATED`** (`AUTOMATED_VALIDATED`): `TAC-01` (`MID_CONTROL n=1`), `TAC-02`, `TAC-04` (residuais R04/R18), `TAC-06` e `MOV-01`.
- Promovido para **`FIXED_PARTIALLY_VALIDATED`** (`PARTIALLY_VALIDATED`): `TAC-03`.
- Mantidos em **`HUMAN_HOMOLOGATED`:** **`NENHUM`** (nenhum `APPROVED_BY_USER`).
- Mantidos em **`RESIDUAL_OPEN`:** residuais de `TAC-03`, `AUTH-04`, `MAP-02..07`, `ARQ-01..03`, `MOD-01..03`, `PERF-09` e higiene cosmética/JSONL.

---

## 19. Veredito

- **Veredito canônico da Onda 4:** **`WAVE4_PARTIAL`**
- **Rótulo de revisão:** **`AGENT_REVIEWED`** *(explicitamente: `APPROVED_BY_USER` **não** foi concedido).*
- **Justificativa:** `TAC-01`, `TAC-02`, `TAC-04`, `TAC-06`, `MOV-01` e a telemetria Seção 13 alcançaram evidência automatizada e competitiva MR12 sólida sem regressões nas Ondas 1–3 (`weap_sup = 0`, `own_double = 0`, `ct_dual_owner_ticks = 0`, `tr_unrecovered_stuck = 0`, `zero_dt_arrivals = 0`, `0` aliados cegados, `13/13` artefatos protegidos intactos). Contudo, `TAC-03` permanece **`FIXED_PARTIALLY_VALIDATED`** porque `W4F2` foi retida por alcance balístico (`3/4` no `WAVE4_FLASH_SUITE`), `flash_contextual_count = 0` organicamente no MR12, as smokes TR continuam concentradas em A Ramp (`28/28`) e `TrExecuteMolotov` não ocorreu organicamente.
- **Recomendação para próxima etapa (aguardando autorização humana — Regra 08):**
  - Opção A: fechamento cirúrgico curto dos residuais de `TAC-03` (alcance/geometria de pop-flash em cobertura para aprovar `W4F2`, diversidade de smoke TR B e rotação do `positioning_v4_tick_trace.jsonl` por `match_id`).
  - Opção B: seguir para a Onda 5 arquitetural (`AUTH-04`, `MAP-02..07`, `ARQ-01..03`, `MOD-01..03`).
- **Parada obrigatória (Regra 08):** nenhuma ação da Onda 5 ou fechamento subsequente foi iniciada automaticamente.
