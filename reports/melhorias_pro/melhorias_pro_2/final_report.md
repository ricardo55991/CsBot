# Relatório Final — CsBot MelhoriasPro2 (Blocos 1–5)

**Schema:** `csbot.melhorias_pro_2.deliverable_evidence.v1`  
**Selos:** `AGENT_REVIEWED` · `SCRIPT_CAPTURED` · `AUTOMATED_CHECK_PASS` (`human_approval_verified = false`)  
**DLL Baseline:** `1c9b955d1511e026fb86a4038207983e36e38664607ad50ce784095bc880fe13`  
**DLL Candidata:** `1aea19a3921bca5de9503c6ada253965ec253d774b529d620f02203eb244277e`  
**Partida Oficial Não-Scriptada (`de_mirage`):** `11` rounds completos (`CT 4 x 7 TR`, `2` transições `GameCommencing` excluídas)  
**Veredito Final:** **`MELHORIASPRO2_PARTIALLY_PROVEN`**

> [!NOTE]
> Este relatório foi gerado deterministicamente por `tools/render_melhorias_pro_2_docs.py` diretamente a partir de `reports/melhorias_pro/melhorias_pro_2/deliverable_evidence.json` e `reports/melhorias_pro/melhorias_pro_2/comparison_vs_baseline.json`. Nenhuma homologação humana é reivindicada (`AGENT_REVIEWED` / `AUTOMATED_CHECK_PASS` / `SCRIPT_CAPTURED`).

---

## 1. Matriz dos 22 Itens

| ID | Prioridade | Status Final | Evidência Principal |
| :--- | :---: | :---: | :--- |
| `R01` | P0 | `RUNTIME_PROVEN` | Partida 11 rounds: tracks mov=77/77, arrived=57, facing=56, held=52. |
| `M01` | P0 | `RUNTIME_PROVEN` | Partida 11 rounds: 1143 tiros, 411 únicos com dano (35.96%), 6 perfurações duplas, 0 ambíguos, 27 sem tiro atribuído. |
| `V01` | P0 | `RUNTIME_PROVEN` | Partida 11 rounds: {'MOVEMENT_OBSERVED': 13, 'AUTHORITY_CONFLICT': 1, 'GEOMETRY_BLOCK': 1, 'LEGITIMATE_HOLD': 3} (NO_MOVEMENT_UNEXPECTED=0). |
| `A02` | P0 | `RUNTIME_PROVEN` | Validado em 11 rounds sem classificação cruzada A/B. |
| `A05` | P0 | `CONTROLLED_SCENARIO_PROVEN` | Partida 11 rounds: 22 snapshots, UtilityValue=$50600, 1 downgrade(s); cenário A05 bloqueou duplicata com 1 único débito. |
| `A06` | P0 | `CONTROLLED_SCENARIO_PROVEN` | Cenário controlado A06: saveMust=True, decided=SaveInstead, blocksUse=True, stickPossible=True. |
| `T01` | P0 | `RUNTIME_PROVEN` | Partida 11 rounds: 2 detonações corretamente classificadas como UNATTRIBUTED (OwnerMismatchOrNoPendingTaskForOwner); 0 falsas atribuições cruzadas. |
| `M02` | P1 | `RUNTIME_PROVEN` | Cenário M02: delta=0.00000 targetZ=-112.0. Partida 11 rounds: 31 amostras pré-contato (erro médio=19.77°, horiz=18.19°, altura=6.14°, velAng p50=10.6°/s, p95=179.5°/s). |
| `M03` | P1 | `RUNTIME_PROVEN` | Partida 11 rounds: {'NoShot': 84, 'AlreadyStable': 171, 'BrakedBeforeShot': 18, 'ShotWhileMoving': 2, 'InterruptedByObjective': 0} (18/20 = 90.0% frearam antes do tiro). |
| `M04` | P1 | `RUNTIME_PROVEN` | Partida 11 rounds: target_switches_total=32, hysteresis_prevented=3, spotted_mismatches=0. |
| `V02` | P1 | `IMPLEMENTED` | Operacional durante os 11 rounds (MLMOVE 13.955/13.955 válidas, 0 NaN/Inf, sem saltos em BuddyBlock). |
| `V03` | P1 | `IMPLEMENTED` | Ativo durante os 11 rounds sem crash ou travamento. |
| `P01` | P1 | `RUNTIME_PROVEN` | Partida 11 rounds: CT plans=12/1 conc=0; TR plans=12/5 conc=0; leases finais=0+0. |
| `P02` | P1 | `IMPLEMENTED` | Ativo na materialização CT durante os 11 rounds. |
| `A01` | P0 | `CONTROLLED_SCENARIO_PROVEN` | Cenário A01: flash com humano simulado exposto recusada com FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE (exposed=1). |
| `A03` | P1 | `CONTROLLED_SCENARIO_PROVEN` | Cenário A03: covered=Covered, noRay=UnknownCoverage, back=Unsafe. |
| `A04` | P1 | `CONTROLLED_SCENARIO_PROVEN` | Cenário A04: followX=-240.0, tradeOpen=True, farRejected=True. |
| `T02` | P0 | `CONFIRMED_DEFECT` | Controlado Left: delta=[14.32, -0.2, -3.97], vel=[0, 0, 0], land=[-2096.7, -632.3, -166], detail=withinRadius=False(err2D=321u/280u,dz=2u), blocksSightline=False(segDist=256u). Real utask_5_32: delta=[-13.72, -4.13, -3.97], vel=[0, 0, 0], land=[-1886.6, -689.6, -166], eff=True. |
| `T03` | P1 | `RUNTIME_PROVEN` | Partida 11 rounds: post_plant_molotov_decisions={'PRESERVED': 94, 'HONEST_FALLBACK_NO_VALID_RANGE(dist2D=135u)': 2, 'ENQUEUED_POST_PLANT_MOLOTOV': 2, 'COOLDOWN_ACTIVE': 12} (94 PRESERVED, 2 ENQUEUED_POST_PLANT_MOLOTOV, 2 fallback honesto de distância). |
| `T04` | P1 | `RUNTIME_PROVEN` | Partida 11 rounds: reassignments_succeeded/triggered = 2/26. FG X5: primary=2 -> reassigned=3 (REASSIGN_ENQUEUED). |
| `T05` | P1 | `RUNTIME_PROVEN` | Partida 11 rounds: 122 avaliações, hidden_exposed=False, stages={'Applied': 24, 'Requested': 23, 'Rejected': 5}, classifications={'DECISION_OBSERVED': 77, 'ACTION_APPLIED': 40, 'BLOCKED': 5}. |
| `T06` | P2 | `IMPLEMENTED` | Integrado no motor IGL durante todos os 11 rounds sem exceções. |

---

## 2. Causas-Raiz Comprovadas

1. **T02 — Cliff Geométrico de 28u no Eixo X (`tr_b_market_smoke_from_apps`)**: Com velocidade zero (`[0, 0, 0]`) em ambos os lançamentos, `T02_MarketSmoke_Left` (`release_delta = [14.32, -0.2, -3.97]`) rebateu em quina/pilar caindo em `[-2096.7, -632.3, -166]` (`err2D=321u/280u`, `blocksSightline=False`), enquanto na partida real `utask_5_32` (`release_delta = [-13.72, -4.13, -3.97]`) acertou `[-1886.6, -689.6, -166]` (`err2D=129u/280u`, `blocksSightline=True`, `segDist=55u`).
2. **Flash Orgânica TR (`tr_a_entry_flash_over_ramp`) — Bloqueador Real em Gate 2**: Em partida real de 11 rounds, os 3 arremessos da receita poparam muito longe/alto (`err2D=518–521u`, `z=464`), cegando aliados TR mesmo com `AntiFlashTurnAway` (`148.5°–159.1°`):
- `utask_3_15` (`tr_a_entry_flash_over_ramp`): detonated=True, allies_blinded=1, max_blind=1.60s, anti_flash_turn=True, yaw_delta=148.5°, detail=`airPop=True(z=464 vs floor=-168), inArea=False(err2D=518u), safeFromThrower=True(dist=514u), allySafe=False(alliesBlinded=1,maxAllyBlind=1.60s)`
- `utask_8_51` (`tr_a_entry_flash_over_ramp`): detonated=True, allies_blinded=2, max_blind=0.72s, anti_flash_turn=True, yaw_delta=157.4°, detail=`airPop=True(z=464 vs floor=-168), inArea=False(err2D=521u), safeFromThrower=True(dist=516u), allySafe=True(alliesBlinded=2,maxAllyBlind=0.72s)`
- `utask_9_58` (`tr_a_entry_flash_over_ramp`): detonated=True, allies_blinded=2, max_blind=0.72s, anti_flash_turn=True, yaw_delta=159.1°, detail=`airPop=True(z=464 vs floor=-168), inArea=False(err2D=518u), safeFromThrower=True(dist=514u), allySafe=True(alliesBlinded=2,maxAllyBlind=0.72s)`
3. **T03 — Clamp Impossibilitando `OUTCOME_TOO_LATE_CONTEST_FIREARM` + Leitura Global de Kit**: O modelo anterior de tempo-até-fogo saturava em `4.15s < 4.50s` e `MidRoundAdapter.HandleBombBeginDefuse` lia `@event.Haskit` sem gate audível.
4. **T04 / X5 — Reatribuição Ignorava Lease V4**: Em `CsBotManagerPlugin.OnPlayerDeath`, `canWriteWeapon` estava fixado como `true` em vez de consultar `TryAuthorizeExternalWeaponWriterForV4`.
5. **T01 — Reserva Contextual Sem Bucket Espacial e Fallback Cruzado**: Chave de reserva sem bucket de 220u colidia entre dois bots lançando utilitárias contextuais em áreas diferentes; as `2` detonações `UNATTRIBUTED` da partida real (`OwnerMismatchOrNoPendingTaskForOwner`) confirmaram `0` falsas atribuições cruzadas.
6. **V01 — Falta de Snapshot do Intent Vencedor**: `NO_MOVEMENT_UNEXPECTED` caiu de `3` (baseline 8 rounds) para **`0`** (candidato 11 rounds).

---

## 3. Correções Realizadas

- **Bloco 1 (`R01, M01, V01, A02, A05, A06, T01`)**: Auditoria V4 v2 (`Started->Progressing->Arrived->FacingSector->Held`), correlação causal de tiros v3, `AppliedIntentSnapshot`, centralização em `MapSiteResolver` (8 arquivos), `WeaponDropTransactionCoordinator` idempotente, bloqueio de `IN_USE` em `SaveInstead`, identidade causal `Reservation->Task->Throw->EntityId` + bucket 220u.
- **Bloco 2 (`M02, M03, M04, V02, V03, P01, P02`)**: `ContextualPreAimPlanner` ancorado ao piso (`+56u`/`+42u`), `CounterStrafeOutcome` causal, histerese de alvo (`140u` + janela urgente `0.60s`), `ClassifyCongestionEpisode` + ciclo de 5 estágios de salto físico, `CornerEngagementTracker`, `CancellationsByReason`/`ConcurrentAuthorityTicks` V4, `ComplementaryCoverageScorer`.
- **Bloco 3 (`A01, A03, A04`)**: `TryScheduleValidatedSupportFlash` unificado (CT/TR, inclui humanos, anúncio na detonação), `EvaluateAngularPlantCoverage` (cone `35°`, `140–900u`, `Clip1>0`), integração completa de `BuddyEntryAndTradeCoordinator` (`RegisterPair`, `TradeSpacing`, janela legítima em `OnPlayerDeath`).
- **Bloco 4 (`T02, T03, T04, T05, T06`)**: Telemetria vetorial de soltura, correção física de `EstimatePostPlantMolotovTimeToFireSeconds` (`near=2.45s`, `far=7.02s`), gate audível `<= 950u` sem `Haskit`, `NotifyMissingCoverage` deduplicado, `canWriteWeapon` real em `OnPlayerDeath`, deduplicação auditiva multi-ouvinte (`0.35s`) + `CtAudioCausalAction` por `CueId`, `MatchTacticalMemory` (janela 3 rounds) wired no IGL.
- **Bloco 5 (Testes/Isolamento)**: `UtilityCoordinationScenarioRunner.MelhoriasPro2.cs` (13 cenários), ordenação de `trBots` respeitando lease V4 em `FUNCTIONAL_GAPS` e `MELHORIASPRO2_SCENARIOS`, filtro `LIFE_ALIVE && Health > 0` em X7.

---

## 4. Testes Unitários

- **Build Release (`src/CsBotManager/CsBotManager.csproj`)**: `0` erros.
- **Testes Direcionados MelhoriasPro2 (`MelhoriasPro2Block*`)**: `30/30 PASS` (`0` falhas).
- **Suíte Global (`global_suite.trx`)**: **`2158/2168` PASS** (`10` falhas; `+31` novos testes aprovados frente ao baseline `2127/2137`; **`0` regressões novas**).
- **Nota de Execução**: O flag `--blame-hang-timeout 25s` interrompeu 3 testes lentos de replay offline (`PositioningV4FreezeTimeOfflineReplayTests`, `PositioningV3R6OfflineAsyncAuditTests`, `GeometricTransitionPatchTests`).

---

## 5. Testes de Integração (`SIMULATED` / `CONTROLLED_SERVER_SCENARIO`)

- **`FUNCTIONAL_GAPS`** (`reports/melhorias_pro/melhorias_pro_2/scenarios/functional_gaps_melhoriaspro2.json`): **`24/24` PASS** (`0` falhas; X5 reatribuiu `2 -> 3` com diagnóstico explícito de candidatos).
- **`MELHORIASPRO2_SCENARIOS`** (`reports/melhorias_pro/melhorias_pro_2/scenarios/melhoriaspro2_scenarios_result.json`): **`10/13` PASS** (`10/10` cenários não-T02 aprovados: M02, A01, A03, A04, A05, A06, T01, T03, T04, T05; `T02_MarketSmoke_Left` executou arremesso real e isolou o rebote geométrico de `321u`).

---

## 6. Evidências Reais (Partida Competitiva 11 Rounds, `REAL`)

- **Score Oficial:** `CT 4 x 7 TR` (`11` rounds).
- **Gates Executivos:** `G1_Integrity=True`, `G2_Mechanics=False`, `G3_Tactics=True`, `G4_Integration=True`, `G5_Comparison=False`.
- **PositioningV4:** CT `12` committed / `1` completed / `0` concurrent ticks; TR `12` committed / `5` completed / `0` concurrent ticks; Tracks `77/77` movimento, `57` chegadas, `56` orientação, `52` hold.
- **MLMOVE ONNX:** `13955/13955` inferências válidas (`0+0` NaN/Inf).
- **Duelos & Mira:** `110` duelos; `1143` tiros, `411` únicos com dano (`35.96%`), `6` perfurações duplas, `0` ambíguos; counter-strafe `18/20` (`90.0%`) `BrakedBeforeShot`; histerese evitou `3` trocas.
- **Utilitárias & Segurança:** `18/21` arremessos confirmados (`{'CT:smoke': 5, 'TR:flashbang': 3, 'TR:smoke': 8, 'TR:molotov': 2}`), `15` detonações atribuídas, `2` `UNATTRIBUTED` auditáveis (`0` cross-owner), `11` efeitos táticos verificados; `stuck_replays=0`, `physical_inconsistencies=0`, `max_origin_drift=0`; **aliados cegados=`5`, max=`1.60s` (bloqueador real de Gate 2 em `utask_3_15`)**.
- **Continuidade Pós-Arremesso:** `{'MOVEMENT_OBSERVED': 13, 'AUTHORITY_CONFLICT': 1, 'GEOMETRY_BLOCK': 1, 'LEGITIMATE_HOLD': 3}` (`NO_MOVEMENT_UNEXPECTED = 0`).
- **Economia & Reatribuição:** `22` snapshots, `UtilityValue=$50600`, `1` downgrade; `DeathReassignment = 2/26`.
- **Molotov Pós-Plant TR:** `{'PRESERVED': 94, 'HONEST_FALLBACK_NO_VALID_RANGE(dist2D=135u)': 2, 'ENQUEUED_POST_PLANT_MOLOTOV': 2, 'COOLDOWN_ACTIVE': 12}`.
- **Defesa Auditiva CT:** `122` avaliações, `hidden_exposed=False`, stages `{'Applied': 24, 'Requested': 23, 'Rejected': 5}`, classificações `{'DECISION_OBSERVED': 77, 'ACTION_APPLIED': 40, 'BLOCKED': 5}`.

### Tabela de Artefatos Brutos Verificados

| ID | Caminho Relativo | Bytes | Natureza | Fórmula / Resumo | SHA-256 |
| :--- | :--- | ---: | :---: | :--- | :--- |
| `EV-MATCH` | `reports/melhorias_pro/melhorias_pro_2/live_match/debug_match_20261220_083756.md` | 764716 | `REAL` | `rounds_oficiais_sem_warmup = 11/11 (CT 4 x 7 TR)` | `3ef6e8709e1e00484baba5963b1cfbe3272cf5441c123da5550d5550f2106fec` |
| `EV-V4-AUTH` | `reports/melhorias_pro/melhorias_pro_2/live_match/positioning_v4_authority_audit_20261220_115257.json` | 439419 | `REAL` | `movement_observed/tracks = 77/77, arrivals=57, facing=56, held=52` | `04138c325a8d23c3e6310cde7d2c2a80890fabd875ec04d8e9c7fb339f3f9ecf` |
| `EV-V4-CT` | `reports/melhorias_pro/melhorias_pro_2/live_match/positioning_v4_ct_full_team_summary.json` | 2537 | `REAL` | `ct_plans_committed = 12, completed = 1, concurrent_ticks = 0` | `bb48681dcbcd103c55aff103583868b72f18828ac7a5c79b922f09bb517505ad` |
| `EV-V4-TR` | `reports/melhorias_pro/melhorias_pro_2/live_match/positioning_v4_full_route_summary.json` | 794 | `REAL` | `tr_plans_committed = 12, completed = 5, concurrent_ticks = 0` | `62a936d7f8ff966db876b9b103e150bdb169aa551a931d6940e5ec87e1103b9e` |
| `EV-ECO` | `reports/melhorias_pro/melhorias_pro_2/live_match/economy_audit_20261220_115257.json` | 30064 | `REAL` | `rounds_recorded = 22, UtilityValue = $50600` | `5fa328a3e856fcc1ec37d869fe55f88cb5c6b20ad81cc1cca9e7aee5fe7cb1fc` |
| `EV-TASK` | `reports/melhorias_pro/melhorias_pro_2/live_match/utility_task_audit_20261220_115257.json` | 496215 | `REAL` | `throws_confirmed/started = 18/21, unattributed = 2, blind = 5/18` | `d32171ad8d0ba41c98ee422875a7ddb99336a95dab23a1c89f3df79381249fb1` |
| `EV-THROW` | `reports/melhorias_pro/melhorias_pro_2/live_match/utility_throw_audit_20261220_115257.json` | 53871 | `REAL` | `confirmed/started = 18/21, stuck = 0, drift = 0` | `001be2dcf267bf4a84a8ae6e5bd0500101046d4b6e5833867c44ed1ed099e1b0` |
| `EV-CT-AUDIO` | `reports/melhorias_pro/melhorias_pro_2/live_match/ct_audio_defense_audit_20261220_115257.json` | 110003 | `REAL` | `evaluations = 122, hidden_exposed = False` | `ee979dd1a81e4a901f9cf32604f14da48f4f471acaaeadb56ed88a7e666e6f8c` |
| `EV-MLMOVE` | `reports/melhorias_pro/melhorias_pro_2/live_match/mlmove_audit_on_20261220_115257.json` | 4628 | `REAL` | `valid_outputs/inferences = 13955/13955, nan_inf = 0+0` | `027c1d26ce8993c47bd3cab5e746c828b6201f65822ca4dc813949d9f13ab294` |
| `EV-EVENTS` | `reports/melhorias_pro/melhorias_pro_2/live_match/runtime_events_audit_20261220_113757.json` | 4099 | `REAL` | `eventos de runtime registrados na partida oficial` | `537488cfb8049b8b228e9edc4443c0544dda5370b011aba6968a4eefb2d4d98a` |
| `EV-PERC` | `reports/melhorias_pro/melhorias_pro_2/live_match/perception_audit_20261220_115257.json` | 516 | `REAL` | `spotted_mismatches = 0, hysteresis_prevented = 3` | `bdc39caa764ec17f3d2a9d9584595d2e2e1161d10ea11051b8be3142b8c7681c` |
| `EV-LIFECYCLE` | `reports/melhorias_pro/melhorias_pro_2/live_match/utility_lifecycle_audit_20261220_115257.json` | 288 | `REAL` | `released/reservations = 18/74, detonated = 17` | `2919c66718b9b4d3a523d34607e968a56a30f21303d4a1c6506aaa53a566d546` |
| `EV-DUEL` | `reports/melhorias_pro/melhorias_pro_2/live_match/duel_telemetry_20261220_115257.json` | 33370 | `REAL` | `finished_duels = 110` | `de4136b370bd987f1984ab6a563adbb40efc7b8fa84d68aa3d0477aedfb8913e` |
| `EV-HASHES` | `reports/melhorias_pro/melhorias_pro_2/live_match/protected_hashes_verified.json` | 1842 | `REAL` | `protected_matched = 6/6, dll_parity = True` | `f925325a214dcf0e7b923983111880164955085778d6931f4f0b588b4afc2fe9` |
| `EV-FG` | `reports/melhorias_pro/melhorias_pro_2/scenarios/functional_gaps_melhoriaspro2.json` | 76097 | `SIMULATED` | `passed/total = 24/24` | `b7658ec7a6406b492f561e99fefba8a7fc8dd2523f7ce32071136d96a2eabfde` |
| `EV-MP2-SCEN` | `reports/melhorias_pro/melhorias_pro_2/scenarios/melhoriaspro2_scenarios_result.json` | 24145 | `SIMULATED` | `passed/total = 10/13 (T02 diagnostico fisico comprovou rebote)` | `7199f80b95e0e49f28b93314792fbb70415c4002d14923be0c9a67bde65dfe45` |
| `EV-GLOBAL-TESTS` | `reports/melhorias_pro/melhorias_pro_2/global_test_summary.json` | 3021 | `REAL` | `passed/total = 2158/2168, failed = 10 (mesmas 10 historicas)` | `4d47f1dc2959a9891dda3476a106d448bb51fd5c7594b657f52251e316adfbcd` |

---

## 7. Comparação com Baseline (`1c9b955d...` vs `1aea19a3...`)

| Dimensão | Baseline (8 rounds) | Candidato MP2 (11 rounds) | Avaliação |
| :--- | :--- | :--- | :--- |
| Testes Globais | `2127/2137` | `2158/2168` | `IMPROVED` (+31 PASS, 0 novas falhas) |
| `FUNCTIONAL_GAPS` | `24/24` | `24/24` | `MAINTAINED_PASS` |
| V4 CT Committed / Conc. | `8` / `N/A` | `12` / `0` | `TELEMETRY_ENRICHED_ACTIVE` |
| V4 TR Committed / Conc. | `8` / `N/A` | `12` / `0` | `TELEMETRY_ENRICHED_ACTIVE` |
| MLMOVE ONNX Válidas | `11256/11256` | `13955/13955` (`0` NaN/Inf) | `MAINTAINED_OPERATIONAL` |
| Economia `UtilityValue` | `$42900` (16 snaps) | `$50600` (22 snaps) | `RECONCILED_ACTIVE` |
| `NO_MOVEMENT_UNEXPECTED` | `3` (em 19 throws) | `0` (em 18 throws) | `IMPROVED` |
| `DeathReassignment` | `0/11` | `2/26` | `IMPROVED` |
| Aliados Cegados | `0` (0 flashes orgânicas) | `5` (max `1.60s`, 3 flashes orgânicas) | `REGRESSION_IN_LINEUP_SAFETY` (Gate 2 FAIL) |
| Defesa Auditiva CT | `94` evals | `122` evals (`hidden=False`) | `CAUSAL_STAGES_ACTIVE` |

> Comparações entre 8 e 11 rounds explicitam os denominadores reais. Estatísticas competitivas globais (win-rate, headshot ratio) são marcadas `INCONCLUSIVE` por tamanho amostral.

---

## 8. Hashes SHA-256

| Artefato | Local | Bytes | SHA-256 (64 hex) |
| :--- | :---: | ---: | :--- |
| `BotController.dll` | `server` | 2197504 | `c957e7cdec12a0e8ee20cb45c18bd1f16d2dfeebf5b5f2324a3adbfabb314756` |
| `BotControllerApi.dll` | `server` | 9216 | `d0fe3c696654de54c4bb31341cf7e02c6414108e97295ed99e9663fc653f7849` |
| `BotControllerImpl.dll` | `server` | 27136 | `3e5cea0532c30b416bb23626b111b22ffdbf63ed251decf7bc91c5705b83b1e2` |
| `mlmove_de_mirage.onnx` | `server` | 22004817 | `6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522` |
| `de_mirage_lineups.json` | `server` | 7494 | `ed6ed3e2588f0760fb05bc0d0bd139ea4a75ca8e944fb344c92e5bba84216b7f` |
| `cs2_flash_ballistics.json` | `server` | 427 | `155702d6988a98e7e80c8be085025cbbfc1ea7751cb76e334451e0b58727f879` |
| `CsBotManager.dll` | `server` | 4465664 | `1aea19a3921bca5de9503c6ada253965ec253d774b529d620f02203eb244277e` |
| `CsBotManager.dll` | `workspace-release` | 4465664 | `1aea19a3921bca5de9503c6ada253965ec253d774b529d620f02203eb244277e` |

---

## 9. Regressões

- **Unitárias:** `0` regressões novas. As `10` falhas abaixo são exatamente as mesmas falhas históricas do baseline:
- `CsBotManager.Tests.PositioningContractV2Tests.FirstRealBatchAfterWarmupWithinBudget`
- `CsBotManager.Tests.PositioningShadowIntegrationTests.CpuLatencyBenchmarkBatch1And5MeetsBudget`
- `CsBotManager.Tests.PositioningShadowIntegrationTests.BatchInferenceHandlesOneToTenBots`
- `CsBotManager.Tests.PositioningV3AdmissionToCanary2B1017_6Tests.HistoricalArtifactsRemainUnchanged`
- `CsBotManager.Tests.ARampStepDown2B1024GTests.CtSingleAndApprovedTrRoutesDoNotRegress`
- `CsBotManager.Tests.PositioningV3AuthorityRouteBinding2B1017_5Tests.HistoricalArtifactsRemainUnchanged`
- `CsBotManager.Tests.PositioningV3TrSameAreaFix2B1018_1Tests.HistoricalArtifactsRemainUnchanged`
- `CsBotManager.Tests.PositioningContextualV2Tests.WarmupCoversBatchOneThroughFive`
- `CsBotManager.Tests.PositioningTransformerV3Adapter2B1015Tests.Existing284TestsRemainGreen`
- `CsBotManager.Tests.ConfidenceClock2B102Tests.NoOnnxHashChanges`
- **Runtime / Segurança:** **1 regressão operacional real detectada em Gate 2** — `tr_a_entry_flash_over_ramp` (`utask_3_15`) cegou 1 aliado TR por `1.60s >= 0.75s` (e `utask_8_51` / `utask_9_58` cegaram 2 aliados por `0.72s`). Os artefatos protegidos (`6/6`), `stuck_replays=0`, `physical_inconsistencies=0`, `origin_drift=0`, `MLMOVE NaN/Inf=0` e `V4 concurrent_ticks=0` permaneceram íntegros.

---

## 10. Limitações

1. **RayTrace nativo indisponível** (`TryCheckReliableWallOcclusion` sem implementação segura vinculada ao `BotController v0.7.1`); `FlashSafetyPolicy` e `A03` permanecem corretamente em fail-safe (`UnknownCoverage` / bloqueio conservador).
2. **`tr_a_entry_flash_over_ramp` insegura em partida orgânica** (`err2D=518–521u`, `z=464`, `max_blind=1.60s`).
3. **`tr_b_market_smoke_from_apps` com sensibilidade de 28u no eixo X** (`+14.32u` rebate em quina/pilar; `-13.72u` acerta Mercado).
4. **Eventos orgânicos raros (`NOT_OBSERVED`):** `SaveInstead` orgânico, participação humana real (validada por humano simulado em cenários controlados) e ignição efetiva de molotov pós-plant sobre C4 (0/2 nesta partida).

---

## 11. Próximos Passos Realmente Necessários & Veredito Final

1. **Desativar ou recalibrar `tr_a_entry_flash_over_ramp`** (sob Regra 06 com backup e validação Gate A + Gate B sem teleporte) para zerar cegueiras aliadas `>= 0.75s`.
2. **Deslocar o stand-spot de `tr_b_market_smoke_from_apps` em ~`-14u` no eixo X** e reduzir `origin_tolerance_units` (sob Regra 06 + Gate A 2/2 + Gate B sem teleporte).
3. **Executar 1 partida competitiva de verificação (8–12 rounds)** após esses 2 ajustes pontuais de lineup para promover `Gate 2` e `Gate 5` para `True`.

**Veredito Final:** **`MELHORIASPRO2_PARTIALLY_PROVEN`** (execução encerrada conforme Regra 08; aguardando decisão humana para os 2 ajustes de lineup sob Regra 06).
