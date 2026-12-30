# CsBot — Diagnóstico Causal Final (`X7` + `B4_05`/`B4_08` + `MOV-01`)

> **Veredito canônico:** **`FINAL_CAUSAL_PARTIAL`** (`CONTROLLED_SERVER_SCENARIO` + `UNIT_TEST`, **sem** partida MR12 nesta missão).  
> **Rótulo de revisão (Regra `05`):** **`AGENT_REVIEWED`** | `APPROVED_BY_USER = FALSE` | `HUMAN_HOMOLOGATED = NENHUM`.  
> **Parada obrigatória (Regra `08`):** nenhuma MR12 ou etapa subsequente foi iniciada automaticamente; aguardando autorização explícita do usuário humano.

---

## 1. Resumo Executivo e Veredito

- **Baseline recebida:** DLL `eb0b6cd644290b7260a47d22a6b09608440a31c49171e693cd2c69e3ed01ade9` (`5931008` bytes), preservada em backup imutável `reports/melhorias_pro/melhoria_pro_v3/final_causal_closure/backup_rule06/CsBotManager.dll.pre_causal_baseline.bak` (`eb0b6cd644290b7260a47d22a6b09608440a31c49171e693cd2c69e3ed01ade9`).
- **DLL final única compilada, implantada e testada:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` (`5932032` bytes, SHA-256 `0f7ef41c62e9253d77d5740b836ab5d871dca2895d7289d1c921c96855c189e2`, `DEPLOY_PARITY = True`, `20/20` artefatos protegidos intactos, `0` processos CS2 dedicados ativos, `0` subagentes ativos).
- **Build, Testes Unitários e Revisão Independente (Regras `07`/`09`):**
  - Release build: `0` erros (`13` avisos pré-existentes nos testes).
  - xUnit (`17` classes, `--no-build`): **`165/165 PASS`** (`2 s`), incluindo `X7_CombatInterruptionDuringNavigating_RestoresBestFirearmWithoutThrowActive` cobrindo `ActiveDef = 45 / null / 7`.
  - Python (`tests/test_perf10_latency_correlator.py`): **`8/8 PASS`** (`0.001 s`).
  - Revisor independente read-only (`Final Causal Production Reviewer`): Rodada 1 `CHANGES_REQUESTED` (`2 P1, 3 P2, 3 P3`) → todos `2 P1 + 3 P2` corrigidos → Rodada 2 **`APPROVED`** (`0 P0/P1/P2`), subagente encerrado.
- **Matriz CS2 controlada (`38` execuções isoladas, `1994.8s`, `0` exceções):**
  - **Todas as `8/8` suítes completas de regressão:** **`63/63 PASS` (`100.00%`)** na primeira tentativa — incluindo `BLOCK4_UTILITY_SUITE 8/8` e `BLOCK1_MOV01_SUITE 5/5`.
  - **`B4_05` isolado:** **`10/10 PASS` (`100.00%`)** + `PASS` em `BLOCK4_UTILITY_SUITE` (`11/11`).
  - **`X7` isolado (assert estrito `IsFirearmWeapon`):** **`9/10 PASS` (`90.00%`)** + `PASS` em `FUNCTIONAL_GAPS` (`10/11`), evoluindo de `6/10` → **`9/10`** (`1` falha residual: `x7_rep_03` com `activeWep=""` por `500 ms`).
  - **`B4_08` isolado:** **`6/10 PASS` (`60.00%`)** + `PASS` em `BLOCK4_UTILITY_SUITE` (`7/11`), evoluindo de `3/10` → **`6/10`** (`3` `MOL(threw=False,det=False)` e `1` `HE_ALLY_SPLASH_RISK`).
- **Motivo do veredito `FINAL_CAUSAL_PARTIAL` (fail-closed, sem repetição para mascarar):** embora `63/63` (`100%`) das suítes completas tenham passado, `X7` (`9/10`) e `B4_08` (`6/10`) ainda apresentaram falhas isoladas reproduzidas nesta matriz e honestamente registradas.

---

## 2. Causas-Raiz e Classificação (Fase A)

| Problema | Classificação | Causa-raiz comprovada | Status pós-correção |
|---|---|---|---|
| **`X7` (`activeWep=""` por `500 ms`)** | **Produção (Principal)** | `BotLocomotionDriver.CheckGrenadeHurtWatchdog` e `CheckGrenadeEquipWatchdog` chamavam `activeWeapon?.Remove()`, destruindo a entidade `ActiveWeapon` em Source 2 (zerando `WeaponServices.ActiveWeapon.Value`). Além disso, `CancelTaskInternal` não chamava `RestoreBestFirearm` quando `!coordinatorActive && COMBAT_INTERRUPTION`, e `RestoringAndContinuing` tratava `ActiveWeapon == null` como `WeaponRestored = true`. | Reduzido de `3/10` para **`1/10`** (`x7_rep_03` residual `PlayerHurtDuringThrow` `activeWep=""` por `500 ms`) |
| **`B4_05` (encadeado)** | **Harness** | (a) `cts[0]` mantinha `Bot.IsEnemyVisible == true` residual durante os `0.25s` iniciais pós-teleporte após `B4_04`; (b) quando `okMol` retornava `false`, o harness pulava o teleporte de `heBot` de CT Spawn `(-1590, -2220.5, -251)` para `(-632.7, -2183.1, -180.0)`, disparando a HE de dentro da parede (`HE_EARLY_WALL_BOUNCE_RISK`). | **Resolvido (`10/10` isolado + `PASS` encadeado em `BLOCK4 8/8`)** |
| **`B4_08` (`3/10`)** | **Harness (Principal)** | `HE_ALLY_SPLASH_RISK` verifica `minD <= 360.0u` inclusive para auto-splash; o spawn anterior `(-539.0, -1782.5, -179.9)` ficava a `338.9u <= 360.0u` de `escada_a` (`-540.6, -1443.6, -73.9`). Movido para `(-539.0, -1930.0, -180.0)` (`486.4u`). | Melhorou de `3/10` para **`6/10`** + `PASS` em `BLOCK4 8/8` (`3` `MOL` canceladas em `3.7s` e `1` `HE_ALLY_SPLASH_RISK` residuais) |
| **`MOV-01` `B1_M1_M2_PORTAL_723_722`** | **Harness** | `botB` era teleportado para `(887.3, 576.1, -189.5)` (`54u` no ar sobre a junção entre `area 637` `Z=-243.3` e `area 635` `Z=-234.0`, cuja única saída `635 -> 574` `Z=-210` é um `STEP_UP` de `+24u` legitimamente bloqueado por `PositioningV4GlobalRouteCertifier`). | **Resolvido (`BLOCK1 5/5 PASS`, `CROSSING_CONFIRMED`, `moved=41.2u`, `curArea=722`)** |

---

## 3. Correções Aplicadas (Produção vs Harness)

### 3.1 Produção (revisada independentemente — R2 **`APPROVED`**, `0 P0/P1/P2`)

| Arquivo | Alteração cirúrgica | Tamanho (B) | SHA-256 |
|---|---|---:|---|
| `src/CsBotManager/BotLocomotionDriver.cs` | Removido `activeWeapon?.Remove()` em `CheckGrenadeEquipWatchdog` e `CheckGrenadeHurtWatchdog`; adicionada recuperação de `string.IsNullOrEmpty(wName)` (autorizada via `WeaponAuthorityGate.TryAuthorizeWrite`, respeitando `!pawn.IsDefusing`); eliminadas chamadas duplicadas de `ForceEquipBestFirearm` (`cancelledTask`/`cancelledThrow`); fallback `slot1`/`slot2` em `ForceEquipBestFirearm` **apenas** quando `ActiveWeapon.Value == null`. | `239274` | `12200d9aaf8b7a58124f2a9a39ab8362bc45f59619f770b85f46eaa5c3cf7ca9` |
| `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs` | `Cs2UtilityTaskRuntimeAdapter.RestoreBestFirearm` autorizado via `WeaponAuthorityGate.TryAuthorizeWrite("UTILITY_TASK_RESTORE_FIREARM", isCombatEmergency: true)`; `RestoringAndContinuing` não marca `WeaponRestored = true` quando `ActiveWeapon == null`; `CancelTaskInternal` restaura arma condicionalmente (`COMBAT_INTERRUPTION && !IsSlotObjectiveOrLeaseLocked && (null || MatchUtility || 42 || 59)`). | `200351` | `769d13565218cf8bae30b3bfd2cc1f6822dcf007e2c54512519e2e08952efdfb` |

### 3.2 Harness e Testes Unitários (zero relaxamento de segurança)

| Arquivo | Alteração cirúrgica | Tamanho (B) | SHA-256 |
|---|---|---:|---|
| `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.Block4Utility.cs` | `minWait=0.50f` em `B4_05`; extraído `PrepareB4_05Phase1HeThrower` (executado também quando `!okMol`); `elig` em `B4_08` movido para `(-539.0, -1930.0, -180.0)` yaw `90°` (`486.4u` de `escada_a`) com `eligPos` no log de falha. Todos os bloqueios `HE_ALLY_SPLASH_RISK`, `HE_EARLY_WALL_BOUNCE_RISK`, `EnemyVisibleBeforeThrow` e `OBJECTIVE_LOCK` preservados. | `53289` | `8d07fa77ade16f0533ff81fc03fe834c64232f93cee41d751e0e59d0fa7dc163` |
| `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.Block1Mov01.cs` | `botB` aterrado em `(1216.0, -211.0, -164.0)` (mesma âncora de `B1_C6`); `botA` mantido nas âncoras exatas (`723->722`, `722->724`, `1139->1219`). Zero alteração em `PositioningV4GlobalRouteCertifier` e zero hardcodes de Mirage em produção. | `19079` | `41fad0738d84fe1a410cec7de4c940e321e89637c027d0bbbeb7037115bf1494` |
| `tests/CsBotManager.Tests/PreHomologationResidualClosureTests.cs` | Adicionado `X7_CombatInterruptionDuringNavigating_RestoresBestFirearmWithoutThrowActive` validando `ActiveDef = 45` (restaura 1×), `ActiveDef = null` (restaura 1×) e `ActiveDef = 7` (não duplica troca). | `16108` | `b6d6176eb3fa74137c96c28b1268b267ffd28a2135b828963fbf55b14dc47ee7` |

---

## 4. Repetições Controladas (`30` Boots Isolados, `0` Exceções)

Fonte bruta: `reports/melhorias_pro/melhoria_pro_v3/final_causal_closure/final_causal_matrix_summary.json` (`52049` bytes, SHA-256 `e495bda7103c69c3c3e1a8bb657567c8129d89cf2e309e76728309c543f317f8`).

### 4.1 `X7` — **`9/10 PASS`** (evolução: `6/10` → `9/10`)
- **`PASS` (`9/10`, todos `activeWep=weapon_ak47`, `settleMs=0`, `replaying=False`):**
  - `x7_rep_01, 02, 06, 08, 09` (`5`): `COMBAT_INTERRUPTION:PlayerHurtDuringThrow`
  - `x7_rep_04, 05, 10` (`3`): `COMBAT_INTERRUPTION:EnemyVisibleBeforeThrow`
  - `x7_rep_07` (`1`): `COMBAT_INTERRUPTION:CancelledByEnemyVisible`
- **`FAIL` (`1/10`):**
  - `x7_rep_03`: `tick 1559` (`ENQUEUED`) → `tick 1588` (`CtRevealed`) → `tick 1675` (`TaskCancelled_AwaitingWeaponSettle`, `wepAtCancel=""`) → `tick 1707` (`settleMs=500`, `wepSettled=""`, `is_valid_firearm=False`, `replaying=False`).

### 4.2 `B4_05` — **`10/10 PASS`**
- `b405_rep_01..10`: todos `1/1 PASS` (`47.0s`, `exc=0`), `smokeSec=bombsite_a smokeFilter=True MOL(stage=Completed,threw=True,det=True,cat=:) | HE(stage=Completed,threw=True,det=True,cat=:)`.

### 4.3 `B4_08` — **`6/10 PASS`** (evolução: `3/10` → `6/10`)
- **`PASS` (`6/10`):** `b408_rep_02, 03, 04, 07, 08, 09` — todos `c4Slot` bloqueado por `OBJECTIVE_LOCK:BombObjective:C4Carrier` e `eligSlot` concluindo `HE(threw=True,det=True,stage=Completed)` + `MOL(threw=True,det=True)`.
- **`FAIL` (`4/10`):**
  - `b408_rep_01, 05, 10` (`3`): `HE(threw=True,det=True,stage=Completed) MOL(threw=False,det=False)` (`server_time=27.953`, `3.70s` de cenário — `MOL` encerrada sem arremesso).
  - `b408_rep_06` (`1`): `HE_REJ(OTHER:HE_ALLY_SPLASH_RISK) eligPos=(-530.4,-1910.4,-180.0)`.

---

## 5. Regressões Completas na DLL Final (`0f7ef41c...`) — **`63/63 PASS` (`100.00%`)**

| Suíte | Resultado (`N/D`) | Exceções | Artefato | SHA-256 |
|---|---|---:|---|---|
| `BLOCK4_UTILITY_SUITE` | **`8/8`** | 0 | `reports/melhorias_pro/melhoria_pro_v3/final_causal_closure/block4_utility_suite_report.json` | `fe42c54a905828c3282ae0b2e05fed3900efb28437ab95ac2aa878c24a002172` |
| `BLOCK1_MOV01_SUITE` | **`5/5`** | 0 | `reports/melhorias_pro/melhoria_pro_v3/final_causal_closure/block1_mov01_suite_report.json` | `5cf268a7953741e57d3ba07741380a485d8c5ae1b2be866953c11f67369a5270` |
| `P1_TR04_MOV01_SUITE` | **`6/6`** | 0 | `reports/melhorias_pro/melhoria_pro_v3/final_causal_closure/p1_tr04_mov01_suite_report.json` | `afc14acf1687619c7c5df7f936efdbf24031b0598e5fe5d311f683a33f1adb38` |
| `FUNCTIONAL_GAPS` | **`24/24`** | 0 | `reports/melhorias_pro/melhoria_pro_v3/final_causal_closure/functional_gaps_report.json` | `7efeea9a727407bad0266792f6ef2ffde5211cd894cab5f8b48bed437c7cf69a` |
| `PREHOMOLOGATION_RESIDUAL_SUITE` | **`6/6`** | 0 | `reports/melhorias_pro/melhoria_pro_v3/final_causal_closure/prehomologation_residual_suite_report.json` | `62d59c85a6190b6fe29f300962619c45c6dfaffdd8984cbe02037f5e831c236a` |
| `BLOCK2_TR02_SUITE` | **`5/5`** | 0 | `reports/melhorias_pro/melhoria_pro_v3/final_causal_closure/block2_tr02_suite_report.json` | `df740bc4ad8e028e2fa93e2bad98323ce7884eeee5640d6cdd9c0abfb44d5783` |
| `BLOCK3_CT01_SUITE` | **`5/5`** | 0 | `reports/melhorias_pro/melhoria_pro_v3/final_causal_closure/block3_ct01_suite_report.json` | `79e4874c592c27e48b9c0f964efc747b17f871a685866ea3a06bdb52dc335f40` |
| `WAVE4_FLASH_SUITE` | **`4/4`** | 0 | `reports/melhorias_pro/melhoria_pro_v3/final_causal_closure/wave4_flash_suite_report.json` | `49fd9a56c97f1e4aaa66c3299b6d09336e32d1e5f96701aac9a42a27a555a19b` |
| **Total regressões (`8` suítes)** | **`63/63` (`100.00%`)** | **0** | — | — |

---

## 6. Integridade, Hash Final e Pendências Preservadas

- **DLL final:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5932032` bytes, SHA-256 `0f7ef41c62e9253d77d5740b836ab5d871dca2895d7289d1c921c96855c189e2` (`DEPLOY_PARITY = True`).
- **Backup baseline:** `reports/melhorias_pro/melhoria_pro_v3/final_causal_closure/backup_rule06/CsBotManager.dll.pre_causal_baseline.bak` (`eb0b6cd644290b7260a47d22a6b09608440a31c49171e693cd2c69e3ed01ade9`).
- **Artefatos protegidos:** **`20/20` intactos**. Budgets `1/2/38/64` e `FlashSafetyPolicy = 0.75f` intactos. Processos CS2 dedicados ativos: `0`. Subagentes ativos: `0`.
- **Pendências residuais preservadas (mais backlog `P3` não bloqueante da revisão):**
  1. **`x7_rep_03` (`1/10`):** `activeWep=""` por `500 ms` após `PlayerHurtDuringThrow` mesmo sem `activeWeapon?.Remove()`.
  2. **`b408_rep_01, 05, 10` e `b408_rep_06` (`4/10`):** registrar `CancelOrRejectCategory`/`Detail` de `trMol` na falha de `B4_08` e investigar o deslocamento `eligPos=(-530.4,-1910.4,-180.0)` que gerou `HE_ALLY_SPLASH_RISK`.
  3. **Notas `P3` não bloqueantes do revisor:** `isCombatEmergency: true` em restauração normal pós-arremesso (`UtilityLineupTaskCoordinator.cs:327`), `CheckGrenadeHurtWatchdog` fora de `!isSameTeamFriendly` (`CsBotManagerPlugin.cs:3549`), `Cs2ThrowCoordinatorRuntimeAdapter.RestoreBestFirearm` sem `WeaponAuthorityGate` (`DeterministicUtilityThrowCoordinator.cs:257-264`), `AttributeManager.Item.ItemDefinitionIndex` sem `try/catch` (`BotLocomotionDriver.cs:4671,4676`).
  4. **Validação orgânica MR12 final:** pendente para `TR-04`, `MOV-01`, `UTL-01/02`, `CT-01`, `OBS-01`, `PERF-10` (captura cliente), `TR-02` e os 19 Pontos Mestres.

---

## 7. Veredito e Próximo Passo (Regra `08`)

- **Veredito:** **`FINAL_CAUSAL_PARTIAL`**
- **Chancela:** `AGENT_REVIEWED` | `APPROVED_BY_USER = FALSE` | `HUMAN_HOMOLOGATED = NENHUM`.
- **Nenhuma MR12 executada.** Com **`63/63` (`100%`)** nas `8` suítes de regressão, **`B4_05 10/10`**, **`BLOCK1 5/5`**, **`BLOCK4 8/8`**, **`X7 9/10`** e **`B4_08 6/10`**, aguardo autorização explícita do usuário humano para:
  1. Executar a **MR12 orgânica final** sobre a DLL `0f7ef41c...` (`mr12_final_launch_config.json`); **ou**
  2. Investigar apenas os dois residuais isolados restantes (`x7_rep_03` e `MOL`/`HE_ALLY_SPLASH_RISK` em `B4_08`).
