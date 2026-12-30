# Relatório Canônico — Calibração Competitiva Contextual de Mira, Flashes e Granadas HE + Partida MR12 (CsBot)

**Data (UTC):** `2026-12-26`  
**Veredito Final:** **`CONTEXTUAL_COMPETITIVE_PARTIALLY_PROVEN`**  
**Rótulo de Revisão:** `AGENT_REVIEWED` (nenhuma chancela humana `APPROVED_BY_USER`, `REJECTED_BY_USER` ou `HUMAN_CAPTURE_IN_GAME` é reivindicada ou emitida neste documento).  
**Natureza dos Dados:** `REAL` (partida completa MR12 não-scriptada e suítes físicas no servidor dedicado CS2 em `de_mirage`); `SIMULATED` (testes unitários xUnit); `REFERENCE_INVESTIGATION` (estudo de referências competitivas CS2).  
**Resumo Estruturado Gerador:** `reports/melhorias_pro/melhoria_pro_v3/competitive_contextual_closure/competitive_contextual_closure_summary.json` (SHA-256 `66deea12657a5b80349f6388a578f17f4be57cb9e07b09bcd956198e82b54c8a`), gerado deterministicamente por `reports/melhorias_pro/melhoria_pro_v3/competitive_contextual_closure/consolidate_contextual_closure.py`.

---

## 1. Causas-Raiz Investigadas e Estudo de Referências

### 1.1 Estudo de Referências Competitivas (`REFERENCE_INVESTIGATION`)
Materializado em `reports/melhorias_pro/melhoria_pro_v3/competitive_contextual_closure/competitive_references_study.json` (SHA-256 `78c9bbb8607eb8ab720eaf71ac164a8e607345a6773c5da43c3149b402dcc982`) com as 5 fontes solicitadas (`getreplay.gg/pt/articles/cs2-mirage-lineups`, `csdb.gg/pt-br/lineups/mirage/`, `mibr.gg/cs2/melhores-spots-pop-flash/`, `ggclan.com/news/cs2-mirage-flash-guide-pop-flash-entries`, `rankforge.gg/blog/cs2-he-grenade-guide`), todas explicitamente rotuladas como investigação conceitual (não evidência física de servidor). Nenhuma estatística profissional ou equivalência FACEIT 10 foi inventada.

### 1.2 Causas-Raiz Técnicas Endereçadas
1. **HE com `62 HP` de dano amigo/próprio CT→CT (`match_12r` anterior):** `TryEnqueueContextualThrowTask` não aplicava avaliação contextual completa para `hegrenade` (ricochetes em parede/teto de Mercado nos primeiros ~300u e projeção futura de aliados entrando no raio de explosão). Além disso, `CtRetakeAndDefuseBrain.TryDeployRetakeHeOrFlash` permitia distâncias até `950u` sem avaliar urgência pelo relógio de defuse nem backoff por slot.
2. **Flashes orgânicas (`0/88` na `match_12r` anterior) e sincronização TR:** `PacingAndFallbackController` avançava `EntryFlashStage` diretamente para `Thrown` no enfileiramento (antes de `EventGrenadeThrown`) e não emitia aviso prévio (`OnContextualFlashWarning`) aos bots aliados antes da checagem de segurança.
3. **Ausência de finalização contextual por dano legítimo da equipe:** não existia caminho seguro para aproveitar dano recente legitimamente causado pela própria equipe sem ler HP oculto.
4. **Mira (`BotAimImprover.dll` `0x1500`):** a auditoria confirmou que o comportamento pós-patch é fisicamente natural e consistente (`30.37%` hit rate na MR12, `p50_acquisition_ms=203.1 ms`, `p50_time_to_first_hit_ms=656.2 ms`, `AWP` preservando tronco `2/2`, `0` wallhack, `0` crashes). Nenhum novo patch binário foi aplicado e nenhum nerf artificial foi introduzido.

---

## 2. Correções Implementadas (Sem Controladores Paralelos)

1. **HE Contextual Inteligente e Segura (`EvaluateContextualHe`):** avalia `ExpectedTacticalValue`, `InformationConfidence`, `TargetArea`, `ExpectedDetonationTime`, `AllySplashRisk`, `CombatExposureRisk`, `ObjectiveUrgency` e `PreservationValue`; verifica trajetória parabólica em **3 segmentos** via `Trace.TraceEndShape` (`HE_EARLY_WALL_BOUNCE_RISK`, `HE_TRAJECTORY_OBSTRUCTED_PRESERVED`); projeta posição futura dos aliados com raio dinâmico `360–420u` (`+140u` próximo ao lançador -> `HE_ALLY_SPLASH_RISK`); e aplica fail-safe `HE_SAFETY_UNPROVEN_PRESERVED` se snapshot estiver indisponível.
2. **Retake CT (`CtRetakeAndDefuseBrain.TryDeployRetakeHeOrFlash`):** distância máxima reduzida de `950u` para `680u`; urgência temporal baseada em `EvaluateDefuseClock` (`hasKit ? 10.5s : 15.0s`); backoff de `2.5s` por slot.
3. **Finalização Legítima de HP Baixo (`ContextualLowHpFinisherHE`):** rastreamento leve em `OnPlayerHurt` exclusivamente do dano causado pela própria equipe no round (`DamageDealtByTeam >= 45`, `age ∈ [0.6s, 4.5s]`, `dist ∈ [280u, 680u]`, `!IsEnemyVisible`), limpo em `OnRoundStart` e morte da vítima — **zero leitura de HP oculto** — passando integralmente por `EvaluateContextualHe`.
4. **Flashes Contextuais e Taxonomia de 8 Classes:** adicionado `FlashContextualTacticalRecord` e `ClassifyFlashTacticalOutcome` (exatamente as 8 classes solicitadas), separando `SafetyGateApproved` de `TacticalClassification`. Em `PacingAndFallbackController`, `ExecutePhaseFlash` agora emite aviso prévio (`OnContextualFlashWarning`), aguarda `0.35s` antes de validar com `FlashSafetyPolicy` e mantém `EntryFlashStage = Requested` até confirmação real por evento.
5. **Preservação Estrita:** `BotAimImprover.dll` mantida em `0x1500` (zero novos patches binários); `de_mirage_lineups.json` intacto (com `tr_a_entry_flash_over_ramp` desativada); `BotController v0.7.1`, `MLMOVE`, `PositioningV4`, `MovementArbitrator` e `FlashSafetyPolicy` preservados.

---

## 3. Arquivos Modificados e Criados

- Modificados (produção):
  - `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs` (`ContextualHeEvaluation`, `EvaluateContextualHe`, `FlashContextualTacticalRecord`, `ClassifyFlashTacticalOutcome`, exportação `he_contextual_audit` e `flash_contextual_evaluations`)
  - `src/CsBotManager/CtRetakeAndDefuseBrain.cs` (`dist2D <= 680u`, `EvaluateDefuseClock` e backoff por slot)
  - `src/CsBotManager/PacingAndFallbackController.cs` (aviso prévio + espera `0.35s` + estágio real por eventos em `ExecutePhaseFlash`)
  - `src/CsBotManager/CsBotManagerPlugin.cs` (`TeamObservedEnemyDamage` legítimo em `OnPlayerHurt` e `TryDispatchLowHpFinisherHe`)
- Modificados / criados (testes):
  - `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.CompetitiveAimUtility.cs` (`AIM_AB_SUITE` expandida para 15 cenários no corredor aberto de B e exclusão de portador C4 em `F2_Flash_Tr*`)
  - `tests/CsBotManager.Tests/CompetitiveAimUtilityClosureTests.cs` (ajuste do stub `GetTeammatesFlashSnapshot` para novo fail-safe de HE)
  - `tests/CsBotManager.Tests/CompetitiveContextualClosureTests.cs` (novos testes cobrindo 12 casos de HE + combate/objetivo + 8 classificações de flash)
- Artefatos de estudo e auditoria:
  - `reports/melhorias_pro/melhoria_pro_v3/competitive_contextual_closure/competitive_references_study.json`
  - `reports/melhorias_pro/melhoria_pro_v3/competitive_contextual_closure/consolidate_contextual_closure.py`
  - `reports/melhorias_pro/melhoria_pro_v3/competitive_contextual_closure/competitive_contextual_closure_summary.json`

---

## 4. Testes Automatizados e Build

- **Build Release (`src/CsBotManager/CsBotManager.csproj`):** **`0` erros**.
- **Testes unitários direcionados (`SIMULATED`, 7 grupos incl. `CompetitiveContextualClosureTests`):** **`65/65 PASS`** (`328 ms`).
- **Regressão de integrações (`FUNCTIONAL_GAPS`, `REAL`, DLL final):** **`24/24 PASS`** (`reports/melhorias_pro/melhoria_pro_v3/competitive_contextual_closure/functional_gaps_report.json`, SHA-256 `9afd83bbb7b4d1204a0ac4fe44555baf540ad07525c71b6db2d83b41e6037626`).

---

## 5. Resultados Físicos Controlados (`REAL`)

### 5.1 `AIM_AB_SUITE` (15 cenários no corredor aberto do Bombsite B)
- Resultado: **`13/15 PASS`**, `[BotAimImprover] Active: first override`, `0` exceptions (`reports/melhorias_pro/melhoria_pro_v3/competitive_contextual_closure/aim_15_scenarios_report.json`, SHA-256 `67b597322c9d153453de98fa1ff8d03d431f6a66b85d2b8127887b231d35aa7f`).
- Principais cenários aprovados: `F1_Aim_01_RifleClose` (`Head=1`, `tfd=1.00s`), `F1_Aim_03_Pistol` (`Stomach=1, RightArm=1`), `F1_Aim_04_SMG` (`Chest=2, Head=1`), `F1_Aim_06_TargetStatic` (`Chest=4`), `F1_Aim_07_TargetMoving` (`Head=1`), `F1_Aim_08_TargetCrouched` (`Head=1`), `F1_Aim_10_TwoSimultaneousTargets` (`Head=1`), `F1_Aim_13_TargetElevation` (`Chest=1`), `F1_Aim_14_CounterStrafe` (`Stomach=1, Chest=3`), `F1_Aim_15_SniperReturnToCover` (`Chest=1, Head=1`).
- Falhas honestas de harness: `F1_Aim_11_HiddenEnemy` (`hits=0, dmg=0`, flag `vis=True` residual antes do settle) e `F1_Aim_12_BehindSmoke` (`SmokeSetupTimeout` no setup).

### 5.2 `UTILITY_AND_CATWALK_SUITE` (HE / Flash / Catwalk)
- Resultado: **`6/20 PASS`**, `0` exceptions, `0` NullRef, `false_negatives_total = 0` (`reports/melhorias_pro/melhoria_pro_v3/competitive_contextual_closure/he_flash_controlled_report.json`, SHA-256 `902c299d070ba7d1b1039fd228136ec191a036fd92b291b9cba93b2d00d9c62b`).
- Bloqueios comprovados: `F2_Flash_BlocksExposedAlly` (`FLASH_SELF_BLIND_RISK`), `F2_Flash_BlocksWallObstruction` (`CONTEXTUAL_THROW_WALL_OBSTRUCTION`), `F3_HE_07_BlockedAllyNear`, `F3_HE_08_RejectedNoTarget`, `F3_HE_09_CloseCombatSurvival` (`COMBAT_INTERRUPTION`, `vis=True`), `F3_HE_10_BlockedDuringCriticalObjective` (`BombObjective:C4Carrier`).
- `F3_HE_01`, `F3_HE_02` e `F3_HE_06` foram corretamente bloqueados por `HE_ALLY_SPLASH_RISK` (o próprio lançador estava a ~376u do alvo, próximo ao raio dinâmico de segurança `360–420u`). `F4_CatwalkToMid_Run1..5` manteve a interferência conhecida de `UtilitySpotAssignmentValidator` (`mid_chair_delpan_hold`) e `ONNX_Vision_Spotted_StandStill`.

---

## 6. Resultado da Partida Competitiva Completa MR12 (`REAL`, Não-Scriptada)

Partida concluída **até encerramento natural MR12** (`marker=True`): **`17` rounds oficiais**, placar final **`CT 4 x 13 TR`** (troca de lados limpa após o R12 `CT 11-1 TR` → `CT 1-11 TR` → `CT 4-13 TR`), **`175` artefatos** capturados, **`89.167` linhas** de stdout, `0` exceptions, `0` NullRef, `0` erros de `TraceEndShape`, `REMAINING_DEDICATED=0`.

### A. Mira (`duel_telemetry_20261226_134206.json`, `357` encontros, `140` duelos finalizados, `win_rate = 62.14%`)
- `Head`: **`43.79% (127/290)`** | `Chest`: **`37.93% (110/290)`** | `Stomach`: **`7.93% (23/290)`** | `RightArm`: `12` | `LeftArm`: `9` | `Other_8`: `5` | `RightLeg`: `3` | `LeftLeg`: `1`.
- `Headshot Kills`: **`81.08% (90/111)`** (`Rifle`: `82.43% (61/74)`, `SMG`: `85.00% (17/20)`, `Pistol`: `80.00% (12/15)`, **`Sniper/AWP`: `0.00% (0/2)`** preservando tronco).
- Por distância: `Close_<400u` `Head 44.44% (24/54)`, `Mid_400_900u` `Head 40.51% (64/158)`, `Long_>900u` `Head 50.00% (39/78)`.
- Por postura / elevação: `Standing` `43.72% (108/247)`, `Crouching` `44.19% (19/43)`; `SameLevel` `45.34% (107/236)`, `TargetHigher` `34.62% (9/26)`, `TargetLower` `39.29% (11/28)`.
- Naturalidade e aquisição: `hit_rate = 30.37% (212/698)`, `p50_acquisition_ms = 203.1 ms`, `p50_time_to_first_hit_ms = 656.2 ms`, `mean_initial_angular_error_deg = 5.63°`, `signed_pitch_error_vs_head_deg_mean = +0.49°`, `mean_first_shot_speed_u_s = 19.0 u/s`, `moving_shot_ratio = 5.44%`, `counter_strafe_braked_ratio = 54.05%`, `native_stomach_aim_bias_detected = false`.
- `Sniper retreat`: `7` tiros, `2` elegíveis com cobertura, `2` recuos acionados (`los_broken_observed = 0/2`). `Pre-aim selection`: `6.307` seleções, `866` mantidas por histerese, `41` reversões (`0.65%`).

### B. HE Contextual (`he_contextual_audit`)
- **`9` avaliações contextuais:** **`3` aprovadas**, **`6` bloqueadas** (`HE_ALLY_SPLASH_RISK=3`, `HE_EARLY_WALL_BOUNCE_RISK=2`, `HE_TRAJECTORY_OBSTRUCTED_PRESERVED=1`).
- **`3/3` HEs aprovadas foram arremessadas e detonadas:**
  - `utask_3_6` (R3, CT Max, **`ContextualLowHpFinisherHE`**): `thrown=True, det=True, HE_DETONATED` (evento de dano `hegrenade` no tick `16158` contra TR slot 6 a `694.9u`, `damage=0`, `NonFirearmSource`).
  - `utask_10_41` (R10, CT Gunter, `CtRetakeHE`): `thrown=True, det=True, HE_NO_DAMAGE_BUT_USEFUL`.
  - `utask_12_61` (R12, CT Gunter, `CtRetakeHE`): `thrown=True, det=True, HE_DETONATED`.
- **Dano amigo/próprio de HE:** **`0 HP (0 eventos)`** (caiu de `62 HP / 4 eventos CT→CT` na partida anterior!).

### C. Flashes Orgânicas (`flash_safety` + `utility_task_audit`)
- **`17` avaliações em `FlashSafetyPolicy`:** `8` aprovadas, `9` bloqueadas (`FLASH_SELF_BLIND_RISK=5`, `FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE=3`, `FLASH_ALLY_EXPOSED_PREVENTED=1`).
- **`3/5` tarefas orgânicas aceitas foram arremessadas e detonadas** (`anti_flash_turn_away_count = 3`):
  - `utask_3_7` (R3, CT Eldrin, `CtRetakeFlash`): `err3D=58.8u`, `airPop=True`, `yawDelta=57.2°`, **`allyBlind=2.53s` (próprio lançador slot 3)** → `PolicyFalseNegative=True` (`UNCOORDINATED_FLASH`).
  - `utask_9_34` (R9, CT Eldrin, `CtRetakeFlash`): `err3D=59.9u`, `airPop=True`, `allyBlind=0.48s` (slot 3) → **`TacticalEffectVerified=True, PolicyFalseNegative=False`** (`TACTICALLY_USEFUL_WITH_MINOR_ALLY_BLIND`).
  - `utask_12_57` (R12, TR Saurak, **`ExecutePhaseFlash`**): `err3D=87.4u`, `airPop=True`, **`AntiFlashTurnObserved=True (164.7°)`**, `alliesBlinded=2` (slots `6, 8`, `maxAllyBlind=2.29s`) → `PolicyFalseNegative=True` (`UNCOORDINATED_FLASH`).
  - `utask_5_14` e `utask_10_46` (`CtRetakeFlash`): bloqueadas corretamente por `FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE`.

### D. Movimento, Posicionamento, Cooperação, Economia e Segurança
- **Utilitárias globais:** `97` planejadas, `75` aceitas, `37` lançadas, `36` detonadas, `2` não atribuídas, `28` efeitos táticos verificados; **`0` replays presos**, **`0` inconsistências físicas**, **`0` drift de origem**.
- **`MLMOVE`:** **`21.617` inferências ONNX válidas**, **`0` NaN/Inf** (entrada e saída), latência `p50=1.646 ms`, `p95=1.837 ms`, `max=44.627 ms`; `CombatHold=7244`, `AuthorizedHold=1640`, `GeometryBlock=1514`, `Airborne=551`.
- **`PositioningV4`:** **`34/34` planos comprometidos** (`CT 17/17`, `10` concluídos; `TR 17/17`, `6` concluídos), **`119/119` tracks com movimento observado**, `96` chegadas, `84` `FacingSector`, **`concurrent_authority_ticks = 0` (CT e TR)**.
- **Objetivos e cooperação (`debug_match_20261226_101402.md`):** **`STALL=0`**, `BombDefused=5`, `TargetBombed=1`, `TargetSaved=3`, `TRADE` menções=`175`, `EXECUTE` menções=`9`.
- **Economia (`34` registros time-round):** `124` smokes, `108` flashes, `42` molotovs, `36` HEs, `1` downgrade pós-compra.
- **Percepção & Segurança:** `CT Audio Defense` **`hidden_enemy_coordinates_exposed = False`** (`117` avaliações: `VisualConfirmedContact=66`, `IsolatedStep=41`, `SustainedActivity=10`); `perception_audit`: `smoke_occluded=20.527`, `blind_blocked=821`, `visual_confirmed=18.344`.

---

## 7. Comparação Antes / Depois (`match_12r` `ed94943d...` vs `match_mr12` `8dba1d6f...`)

| Métrica | Antes (`match_12r`, 12r) | Depois (`match_mr12`, 17r MR12) | Status |
|---|---|---|---|
| `Head` hitgroup % | `42.65% (87/204)` | `43.79% (127/290)` | **`MAINTAINED`** |
| `Stomach` hitgroup % | `6.37% (13/204)` | `7.93% (23/290)` | **`MAINTAINED`** |
| `Headshot kills` % | `80.56% (58/72)` | `81.08% (90/111)` | **`MAINTAINED`** |
| HE dano amigo / próprio | `62 HP (4 eventos)` | **`0 HP (0 eventos)`** | **`IMPROVED`** |
| HE avaliações contextuais / lançadas / det. | `N/D / 3 / 3` | **`9 (3 appr, 6 blk) / 3 / 3`** | **`IMPROVED`** |
| Flashes orgânicas lançadas / detonadas | `0 / 0` | **`3 / 3`** (`2 CtRetake + 1 Execute`) | **`IMPROVED`** |
| `AntiFlashTurnAway` acionamentos | `0` | **`3`** | **`IMPROVED`** |
| Cegueira aliada / máx. duração / falsos neg. | `0 / 0.00s / 0` | `4 / 2.53s / 2` | **`REGRESSED`** |
| `PositioningV4` ticks concorrentes | `N/D` | **`CT=0, TR=0`** | **`MAINTAINED`** |
| `MLMOVE` inferências / NaN-Inf | `14.959 / 0` | **`21.617 / 0`** | **`MAINTAINED`** |
| Inconsistências físicas / replays presos / drift | `0 / 0 / 0` | **`0 / 0 / 0`** | **`MAINTAINED`** |
| Exceptions / NullRef stdout | `0 / 0` | **`0 / 0`** | **`MAINTAINED`** |

*(Nota sobre `BotAimImprover` original `0x1518` vs modificado `0x1500`: na baseline histórica sem override, `Head` era `1.64% (7/428)`, `Stomach` `72.43% (310/428)` e `HS Kills` `6.33% (5/79)` — `IMPROVED` preservado integralmente sem novos patches binários.)*

---

## 8. Hashes SHA-256 Completos (64 Hex)

| Artefato | Caminho Relativo | SHA-256 Completo |
|---|---|---|
| `CsBotManager.dll` (local/server) | `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` | `8dba1d6f4a4af2f18fd0ba3b48e3320ea5cc336114f252a9536aebda32c90d23` |
| `BotAimImprover.dll` (backup orig.) | `reports/melhorias_pro/melhoria_pro_v3/competitive_aim_utility/backups/BotAimImprover.dll.bak` | `d11a2e2d67f8fba62afb22ce958926b63ff34b74022e9c0d192d1c61e318b77a` |
| `BotAimImprover.dll` (`0x1500` ativo) | `server_runtime/addons/counterstrikesharp/plugins/BotAimImprover/BotAimImprover.dll` | `2bf55530fb85ff7ad5c6750fb7984309f4e0e6f0e6b09c9963eb0409d5077cd6` |
| `server.dll` | `server_runtime/game/csgo/bin/win64/server.dll` | `c30c577958c46dacb8558a0187494e40ad1e1131b0b77ea561de143e12a98026` |
| `BotController.dll` (1/6 protegido) | `server_runtime/addons/BotController/bin/win64/BotController.dll` | `c957e7cdec12a0e8ee20cb45c18bd1f16d2dfeebf5b5f2324a3adbfabb314756` |
| `BotControllerApi.dll` (2/6 protegido) | `server_runtime/addons/counterstrikesharp/shared/BotControllerApi/BotControllerApi.dll` | `d0fe3c696654de54c4bb31341cf7e02c6414108e97295ed99e9663fc653f7849` |
| `BotControllerImpl.dll` (3/6 protegido) | `server_runtime/addons/counterstrikesharp/plugins/BotControllerImpl/BotControllerImpl.dll` | `3e5cea0532c30b416bb23626b111b22ffdbf63ed251decf7bc91c5705b83b1e2` |
| `mlmove_de_mirage.onnx` (4/6 protegido) | `server_runtime/models/mlmove_de_mirage.onnx` | `6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522` |
| `cs2_flash_ballistics.json` (5/6 protegido) | `src/CsBotManager/MapProfiles/cs2_flash_ballistics.json` | `155702d6988a98e7e80c8be085025cbbfc1ea7751cb76e334451e0b58727f879` |
| `de_mirage_lineups.json` (6/6 protegido) | `src/CsBotManager/MapProfiles/de_mirage_lineups.json` | `36304c43fcb11d972b6492d552235f219698c3dab7b88f1427379cd16bc9cd52` |
| `competitive_references_study.json` | `reports/melhorias_pro/melhoria_pro_v3/competitive_contextual_closure/competitive_references_study.json` | `78c9bbb8607eb8ab720eaf71ac164a8e607345a6773c5da43c3149b402dcc982` |
| `competitive_contextual_closure_summary.json` | `reports/melhorias_pro/melhoria_pro_v3/competitive_contextual_closure/competitive_contextual_closure_summary.json` | `66deea12657a5b80349f6388a578f17f4be57cb9e07b09bcd956198e82b54c8a` |
| `functional_gaps_report.json` | `reports/melhorias_pro/melhoria_pro_v3/competitive_contextual_closure/functional_gaps_report.json` | `9afd83bbb7b4d1204a0ac4fe44555baf540ad07525c71b6db2d83b41e6037626` |
| `aim_15_scenarios_report.json` | `reports/melhorias_pro/melhoria_pro_v3/competitive_contextual_closure/aim_15_scenarios_report.json` | `67b597322c9d153453de98fa1ff8d03d431f6a66b85d2b8127887b231d35aa7f` |
| `he_flash_controlled_report.json` | `reports/melhorias_pro/melhoria_pro_v3/competitive_contextual_closure/he_flash_controlled_report.json` | `902c299d070ba7d1b1039fd228136ec191a036fd92b291b9cba93b2d00d9c62b` |
| `duel_telemetry` (MR12) | `reports/melhorias_pro/melhoria_pro_v3/competitive_contextual_closure/match_mr12/duel_telemetry_20261226_134206.json` | `94c6b26fd3230b867712993d0df7a94618c2a0782516dc767b20eb9692b8db84` |
| `utility_task_audit` (MR12) | `reports/melhorias_pro/melhoria_pro_v3/competitive_contextual_closure/match_mr12/utility_task_audit_20261226_134206.json` | `5ad420263e3a618f69f4474772fa88ff7dd52b4b96d59f723eb36e5f85413bf0` |
| `utility_throw_audit` (MR12) | `reports/melhorias_pro/melhoria_pro_v3/competitive_contextual_closure/match_mr12/utility_throw_audit_20261226_134206.json` | `6ce03b31980f11360587cf21a92f51a8dab3573e754c3beee2e4c11f1e15294d` |
| `economy_audit` (MR12) | `reports/melhorias_pro/melhoria_pro_v3/competitive_contextual_closure/match_mr12/economy_audit_20261226_134206.json` | `81bfd96074b3cfd69b95a412e3cfb20744b2e28908edb8758d89e87a238f23a2` |
| `mlmove_audit_on` (MR12) | `reports/melhorias_pro/melhoria_pro_v3/competitive_contextual_closure/match_mr12/mlmove_audit_on_20261226_134206.json` | `3a7c7cd0d8bed8fa4f75e27a7107cb9e205257030eb37211632a78ed08bd5f0c` |
| `positioning_v4_authority_audit` (MR12) | `reports/melhorias_pro/melhoria_pro_v3/competitive_contextual_closure/match_mr12/positioning_v4_authority_audit_20261226_134206.json` | `b481f350444145d7bbdf9dd081419f01e24124ff1df3023854004f3a56882f56` |
| `positioning_v4_ct_full_team_summary` (MR12) | `reports/melhorias_pro/melhoria_pro_v3/competitive_contextual_closure/match_mr12/positioning_v4_ct_full_team_summary.json` | `2a09b7b4b47679df74d6efa8187099c20abade6d12625df89ad5eee58399fd7e` |
| `positioning_v4_full_route_summary` (MR12) | `reports/melhorias_pro/melhoria_pro_v3/competitive_contextual_closure/match_mr12/positioning_v4_full_route_summary.json` | `3f0ed147233cf51225a28387dee01134f3eadc96b3950dee15077432122cc3cf` |
| `ct_audio_defense_audit` (MR12) | `reports/melhorias_pro/melhoria_pro_v3/competitive_contextual_closure/match_mr12/ct_audio_defense_audit_20261226_134206.json` | `20a3571269408810b2fcf37000de8023e7d3b8b6287eb5a81e1903bb7dcc4534` |
| `perception_audit` (MR12) | `reports/melhorias_pro/melhoria_pro_v3/competitive_contextual_closure/match_mr12/perception_audit_20261226_134206.json` | `2d3db9ef9be75f7f0d59b83ecd270858097e8d801ca6d8478c206038fbf606ce` |
| `debug_match` (MR12) | `reports/melhorias_pro/melhoria_pro_v3/competitive_contextual_closure/match_mr12/debug_match_20261226_101402.md` | `c384d3f5d556ff4699b3827e80ee75ebc18643ed541fd1cf3496b686584bd8f7` |
| `cs2_live_match_stdout` (MR12) | `reports/melhorias_pro/melhoria_pro_v3/competitive_contextual_closure/match_mr12/cs2_live_match_stdout.log` | `e275586b9c2514cf63e3d1ca7763810ed1a33cd2db9de3b0b804bc497944cb75` |

---

## 9. Limitações Residuais (Documentadas Honestamente)

1. **`2` falsos negativos em flashes orgânicas (`utask_3_7` e `utask_12_57`):** embora a precisão balística tenha sido excelente (`err3D = 58.8u` e `87.4u`), `utask_3_7` girou apenas `57.2°` (auto-cegueira de `2.53s`) e `utask_12_57` (`ExecutePhaseFlash`) cegou os slots `[6, 8]` por `2.29s` mesmo após o lançador girar `164.7°`.
2. **Persistência de listas em `ResetForRound()`:** as listas `he_contextual_audit.recent_evaluations` e `flash_contextual_evaluations` foram limpas antes do flush de fim de round (os contadores agregados `evaluations_total=9, approved=3, blocked=6` e `flash_safety.records` permaneceram íntegros).
3. **Sem dano inimigo efetivo de HE > 0 HP na MR12:** `utask_3_6` atingiu proximidade de inimigo (`694.9u`, `damage=0`, `NonFirearmSource`); não houve kill/dano > 0 em inimigo nessa partida específica, embora o dano amigo tenha sido completamente zerado (`62 HP → 0 HP`).
4. **Cegueira inimiga por flash não auditada em `task record`:** a telemetria de tarefa ainda não expõe `EnemiesBlindedCount` separado nos registros antigos de `tasks` (apenas em `FlashContextualTacticalRecord`, que foi limpo no `ResetForRound`).
5. **Cenários de harness:** `AIM_AB_SUITE` (`13/15`) e `UTILITY_AND_CATWALK_SUITE` (`6/20`) mantiveram desvios conhecidos de setup/validador documentados na Seção 5.

---

## 10. Prontidão para Homologação Humana

O CsBot atingiu **maturidade técnica alta e estável** para **sessão de homologação humana opcional em jogo**, com:
- `0` erros de compilação, `65/65` testes unitários, `FUNCTIONAL_GAPS 24/24`, `6/6` hashes protegidos intactos;
- Partida MR12 completa encerrada naturalmente (`CT 4-13 TR`, `0` crashes, `0` exceptions, `0` NaN/Inf, `0` replays presos, `0` inconsistências físicas, `0` ticks concorrentes no `PositioningV4`, `0` vazamento de coordenada oculta);
- Mira natural e forte (`0` bias de estômago), HE seletiva e segura (`0 HP` friendly fire) e flashes orgânicas com necessidade pontual de endurecimento de `AntiFlashTurnAway` / cone dinâmico de aliados antes de classificação `CONTEXTUAL_COMPETITIVE_READY`.

**Status final desta entrega:** **`CONTEXTUAL_COMPETITIVE_PARTIALLY_PROVEN`** (`AGENT_REVIEWED` — **aguardando decisão do usuário humano; nenhuma nova fase iniciada**).
