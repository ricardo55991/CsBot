# CsBot — Estabilização Final do Harness Pré-MR12

> **Veredito canônico:** **`HARNESS_PARTIAL`** (`CONTROLLED_SERVER_SCENARIO` + `UNIT_TEST`, **sem** partida MR12 nesta missão).  
> **Rótulo de revisão (Regra `05`):** **`AGENT_REVIEWED`** | `APPROVED_BY_USER = FALSE` | `HUMAN_HOMOLOGATED = NENHUM`.  
> **Parada obrigatória (Regra `08`):** nenhuma MR12 ou etapa subsequente foi iniciada automaticamente; aguardando autorização explícita do usuário humano.

---

## 1. Resumo Executivo e Veredito

- **Baseline recebida:** DLL `fdb97ce45310989e9648ad1f87831c306bc0cd050a262e32e7ebe17dde370e61` (`5928448` bytes), preservada em backup imutável `reports/melhorias_pro/melhoria_pro_v3/harness_final_stabilization/backup_rule06/CsBotManager.dll.pre_harness_baseline.bak` (`fdb97ce45310989e9648ad1f87831c306bc0cd050a262e32e7ebe17dde370e61`).
- **DLL final compilada, implantada e testada:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` (`5931008` bytes, SHA-256 `eb0b6cd644290b7260a47d22a6b09608440a31c49171e693cd2c69e3ed01ade9`, `DEPLOY_PARITY = True`, `20/20` artefatos protegidos intactos, `0` processos CS2 dedicados ativos ao término).
- **Zero alterações na lógica de segurança/produção:** `MLMOVE`, `PositioningV4`, `MovementArbitrator`, `HE_ALLY_SPLASH_RISK`, `HE_EARLY_WALL_BOUNCE_RISK`, `EnemyVisibleBeforeThrow`, `OBJECTIVE_LOCK`, `FlashSafetyPolicy (0.75f)` e budgets (`1/2/38/64`) preservados integralmente.
- **Build & Unitários:** Release `0` erros (`13` avisos nos testes), xUnit **`164/164 PASS`** (`17` classes), Python `test_perf10_latency_correlator.py` **`8/8 PASS`**.
- **Matriz CS2 controlada (`48` execuções isoladas, `2421.8s`, `0` exceções):**
  - **`B4_05` isolado:** **`10/10 PASS`** (`100%` — estabilizado pelo isolamento `_parkedScenarioSlots`).
  - **`B4_07` isolado:** **`10/10 PASS`** (`7/10` `native+perc` com `enemy` estacionado; `3/10` `enemyVis=False` após `actor` destravado subir na borda `Z=-119` e girar para `aYaw=4.7°/13.0°`, bloqueados por `FLASH_THROWER_EXPOSED_OPEN_LOS`).
  - **`B4_08` isolado:** **`3/10 PASS`** (`3` `HE_REJ:HE_ALLY_SPLASH_RISK`, `4` `MOL_REJ:CONTEXTUAL_THROW_WALL_OBSTRUCTION`).
  - **`X7` isolado (sem aceitar `activeWep=""`):** **`6/10 PASS`** (`3` falhas reais `activeWep=""` persistente por `500 ms` após `PlayerHurtDuringThrow`; `1` `CtAdvanceCancelTimeout`).
  - **Regressões (`8` suítes):** **`60/63`** (`95.24%`): `FUNCTIONAL_GAPS 24/24`, `P1_TR04_MOV01_SUITE 6/6`, `PREHOMOLOGATION_RESIDUAL_SUITE 6/6`, `BLOCK2_TR02_SUITE 5/5`, `BLOCK3_CT01_SUITE 5/5`, `WAVE4_FLASH_SUITE 4/4`, **`BLOCK4_UTILITY_SUITE 6/8`**, **`BLOCK1_MOV01_SUITE 4/5`**.
- **Veredito `HARNESS_PARTIAL`:** ao remover atalhos e manter a segurança intacta, `B4_05` estabilizou `10/10` isolado e `B4_07` `10/10` isolado, porém `B4_08` (`3/10`), `X7` (`6/10`), `BLOCK4` (`6/8`) e `BLOCK1` (`4/5`) ainda apresentam falhas reproduzíveis e honestamente divulgadas.

---

## 2. Diagnóstico Causal

1. **Interferência de bots estacionados em `BLOCK4_UTILITY_SUITE` (`B4_05`, `B4_07`, `B4_08`):**
   - `ParkTeamFarAway` acionava apenas `BotApi.Lock(p.Slot, LockKind.All)`, que não suprime `MLMOVE` (`MicroMoveEngine`), `TradeSpacing_Repulsion`, `WorldBlock:LocalRepath` ou `NavigateImmediate` em `BotLocomotionDriver.UpdateTick`.
   - Confirmado em `decision_trace_audit_*.jsonl` da baseline (`match_20261229_200134`): bots supostamente estacionados e travados recebiam comandos ativos de movimento durante `B4_05` e `B4_07` (inclusive `enemy` caminhando `+112u` a `+240u` em `b407_rep_08`/`09`).
2. **`activeWep=""` em `X7`:**
   - O assert anterior `!BotLocomotionDriver.IsGrenadeWeapon("")` avaliava `true` falsamente para string vazia.
   - Com a janela estrita de assentamento (`0.50s`, exigindo `ProDuelAndPreAimController.IsFirearmWeapon(activeWep)` dentro dos `7.0s` existentes), **`x7_rep_04`, `x7_rep_07` e `x7_rep_08` permaneceram com `activeWep=""` por todos os `500 ms` (`32` ticks)** após `PlayerHurtDuringThrow` — não era transição de `1` tick, e sim um estado real de arma nula/não restaurada pela engine/fluxo após dano durante arremesso.
3. **Variação de yaw e `Z` em `B4_07`:**
   - Em `b407_rep_02`, `09` e `10`, `actor` (mantido destravado) deslocou-se `~29u` do ponto `(-668, -1625, -168)` até `(-691, -1642.9, -119)` (borda elevada `+49u` em `Z`), perdendo linha de visão direta (`native=False, perc=False`, `aYaw=4.7°/13.0°`). Com `enemy` estacionado via `_parkedScenarioSlots`, `enemy` não caminhou mais `+240u` (`eYaw=112°` constante em `10/10`).
4. **Falhas residuais em `B4_08` (`3/10`) e `B4_05` encadeado (`6/8`):**
   - `B4_08` isolado: `elig` (`(-539.0, -1782.5, -179.9)`) sofreu `3` rejeições `HE_ALLY_SPLASH_RISK` e `4` rejeições `MOL_REJ:CONTEXTUAL_THROW_WALL_OBSTRUCTION` mesmo com todos os demais bots estacionados em TR Spawn.
   - `B4_05` encadeado (`BLOCK4_UTILITY_SUITE`): `thrower` após `B4_04` ainda recebeu `MOL_REJ:EnemyVisibleBeforeThrow | HE_REJ:HE_EARLY_WALL_BOUNCE_RISK` no fluxo encadeado (diferente do `10/10` isolado).
   - `BLOCK1_MOV01_SUITE` (`4/5`): `B1_M1_M2_PORTAL_723_722` retornou `StartTrV4Failed:RouteNotCertified(A=True:,B=False:NO_CERTIFIED_PATH)` — suíte não modificada por esta tarefa.

---

## 3. Alterações Aplicadas (Somente Harness)

| Arquivo | Alteração | Tamanho (B) | SHA-256 |
|---|---|---:|---|
| `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.cs` | `_parkedScenarioSlots` + `PublishParkedScenarioHolds(now)` via `MovementIntentSource.RoundLifecycle` (`HoldStop`, prioridade `1`, somente com `IsActive == true`) e limpeza em `FinishAndExport()`. | `59702` | `81b4a11c618c5c3af19d0dd443ba37937eb448df4523fcf30e11d5bedc2fc6c1` |
| `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.Wave4ContextualFlash.cs` | Parâmetro opcional `bool trackParkedForHold = false` em `ParkTeamFarAway(...)` (sem efeito em `WAVE4_FLASH_SUITE`). | `27430` | `643421dc57e6bff331c463f848cd48116c4afda942f8026f8cdbaa47d0f56847` |
| `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.Block4Utility.cs` | `trackParkedForHold: true` em `BeginBlock4UtilityScenario`; remoção explícita dos atores ativos (`support`, `actor`, `tr`, `thrower`, `heBot` na fase 1, `elig`) e manutenção de secundários/travados no conjunto (`enemy` em `B4_07`, `molBot` na fase 1 de `B4_05`, `c4Bot` e secundários em `B4_08`). Zero alteração em asserts de segurança. | `52623` | `d5241df38b4ba1006da432add7f970a6d6b8069b3cf6a78fdaccea867f1c3b8d` |
| `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.FunctionalGaps.cs` | `X7`: remoção do aceite de `activeWep=""`, exigindo `CsBotManager.Combat.ProDuelAndPreAimController.IsFirearmWeapon(activeWep)` após janela curta de assentamento (`<= 0.50s` dentro dos `7.0s` originais) e log de `wepAtCancel`/`wepSettled`/`settleMs`. | `84796` | `948d3f3ae7baa63b4ac6d2f7457d7bf948973b1e2802e4d069f88b9e23e2544b` |

---

## 4. Repetições Controladas (`40` Boots Isolados, `0` Exceções)

Fonte bruta: `reports/melhorias_pro/melhoria_pro_v3/harness_final_stabilization/harness_final_matrix_summary.json` (`76514` bytes, SHA-256 `d9c3b5dc6cb94a0c153ab56213d533ec23c318481ed05ed60eaf35c2772b9964`).

### 4.1 `B4_05` — **`10/10 PASS`**
- `b405_rep_01..10`: todos `1/1 PASS` (`47.0–50.0s`, `exc=0`), `smokeSec=bombsite_a smokeFilter=True MOL(stage=Completed,threw=True,det=True,cat=:) | HE(stage=Completed,threw=True,det=True,cat=:)`.

### 4.2 `B4_08` — **`3/10 PASS`**
| Run | Status | Resumo |
|---|---|---|
| `b408_rep_01..03` | `FAIL` (`3`) | `HE_REJ:HE_ALLY_SPLASH_RISK` |
| `b408_rep_04` | `PASS` | `c4Slot=5 ok=False(OBJECTIVE_LOCK:BombObjective:C4Carrier) \| eligSlot=2 HE(threw=True,det=True,stage=Completed) MOL(threw=True,det=True)` |
| `b408_rep_05` | `FAIL` | `MOL_REJ:CONTEXTUAL_THROW_WALL_OBSTRUCTION` |
| `b408_rep_06` | `PASS` | `c4Slot=5 ok=False(OBJECTIVE_LOCK:BombObjective:C4Carrier) \| eligSlot=1 HE(threw=True,det=True,stage=Completed) MOL(threw=True,det=True)` |
| `b408_rep_07` | `FAIL` | `MOL_REJ:CONTEXTUAL_THROW_WALL_OBSTRUCTION` |
| `b408_rep_08` | `PASS` | `c4Slot=9 ok=False(OBJECTIVE_LOCK:BombObjective:C4Carrier) \| eligSlot=1 HE(threw=True,det=True,stage=Completed) MOL(threw=True,det=True)` |
| `b408_rep_09..10` | `FAIL` (`2`) | `MOL_REJ:CONTEXTUAL_THROW_WALL_OBSTRUCTION` |

### 4.3 `X7` — **`6/10 PASS`**
| Run | Status | Resumo |
|---|---|---|
| `x7_rep_01, 02, 03, 05` | `PASS` (`4`) | `COMBAT_INTERRUPTION:PlayerHurtDuringThrow activeWep=weapon_ak47 settleMs=0 replaying=False` |
| `x7_rep_06` | `PASS` | **`COMBAT_INTERRUPTION:CancelledByEnemyVisible activeWep=weapon_ak47 settleMs=0 replaying=False`** |
| `x7_rep_10` | `PASS` | **`COMBAT_INTERRUPTION:EnemyVisibleBeforeThrow activeWep=weapon_ak47 settleMs=0 replaying=False`** |
| `x7_rep_04, 07, 08` | **`FAIL` (`3`)** | `COMBAT_INTERRUPTION:PlayerHurtDuringThrow activeWep= wepAtCancel= settleMs=500 replaying=False` |
| `x7_rep_09` | **`FAIL` (`1`)** | `CtAdvanceCancelTimeout(stage=Completed,trSees=False,trPerc=False,ctSees=False,dist=477u,occ=False,wep=)` |

### 4.4 `B4_07` — **`10/10 PASS`**
- `7/10` (`rep_01, 03, 04, 05, 06, 07, 08`): `enemyVis=True(native=True,perc=True,dist=163..172u,occ=False,eAlive=True,elapsed=0.66s)` + `COMBAT_INTERRUPTION:EnemyVisibleBeforeThrow`.
- `3/10` (`rep_02, 09, 10`): `enemyVis=False(native=False,perc=False,dist=162u,occ=False,eAlive=True,aYaw=4.7°/13.0°,elapsed=2.50s,actor_z=-119)` + `OTHER:FLASH_THROWER_EXPOSED_OPEN_LOS`.
- Em `10/10`: `exposed=ExposedPreEntryRejected:STANDSPOT_EXPOSED_KNOWN_THREAT`, `protected=ProtectedCover`.

---

## 5. Regressões Completas na DLL Final (`eb0b6cd6...`)

| Suíte | Resultado (`N/D`) | Exceções | Artefato | SHA-256 |
|---|---|---:|---|---|
| `BLOCK4_UTILITY_SUITE` | **`6/8`** (`B4_05`, `B4_08`) | 0 | `reports/melhorias_pro/melhoria_pro_v3/harness_final_stabilization/block4_utility_suite_report.json` | `0b925e666dd1b5c2c03195cb833c52e80840447357eac05df674093bb590d655` |
| `FUNCTIONAL_GAPS` | **`24/24`** | 0 | `reports/melhorias_pro/melhoria_pro_v3/harness_final_stabilization/functional_gaps_report.json` | `24ec8916953db5bf57df0f1ac179115053504eb7cb147158d08c2599d82d6a21` |
| `P1_TR04_MOV01_SUITE` | **`6/6`** | 0 | `reports/melhorias_pro/melhoria_pro_v3/harness_final_stabilization/p1_tr04_mov01_suite_report.json` | `9c7f2b97fb703353fc308cc76c103c337db6a1c04a77407b6b1f32e655e338be` |
| `PREHOMOLOGATION_RESIDUAL_SUITE` | **`6/6`** | 0 | `reports/melhorias_pro/melhoria_pro_v3/harness_final_stabilization/prehomologation_residual_suite_report.json` | `21ec35a1f5182fd28b954f3966c6b3d6efd23212c7f60d1eae387c84789ad932` |
| `BLOCK1_MOV01_SUITE` | **`4/5`** (`B1_M1_M2_PORTAL_723_722`) | 0 | `reports/melhorias_pro/melhoria_pro_v3/harness_final_stabilization/block1_mov01_suite_report.json` | `57ebcf68510ab796c196148b9cc4cc2aace283ff6c2b0410b66e762a0101b13a` |
| `BLOCK2_TR02_SUITE` | **`5/5`** | 0 | `reports/melhorias_pro/melhoria_pro_v3/harness_final_stabilization/block2_tr02_suite_report.json` | `813cf81b815444ab37e0ba910cbcd4ae97e93efd70e7f50ae092d81f74ea56e6` |
| `BLOCK3_CT01_SUITE` | **`5/5`** | 0 | `reports/melhorias_pro/melhoria_pro_v3/harness_final_stabilization/block3_ct01_suite_report.json` | `88f0a0951d0fdb7f2360d0edff6f64b920f69372d55916655f90b1d257af1eab` |
| `WAVE4_FLASH_SUITE` | **`4/4`** | 0 | `reports/melhorias_pro/melhoria_pro_v3/harness_final_stabilization/wave4_flash_suite_report.json` | `afbe51050b7d9f1cfd889abecdf2ec67b472d2d08efa185bde3ad3c2e8c2d7cc` |
| **Total regressões (`8` suítes)** | **`60/63` (`95.24%`)** | **0** | — | — |

---

## 6. Integridade, Hash Final e Tracker

- **DLL final:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5931008` bytes, SHA-256 `eb0b6cd644290b7260a47d22a6b09608440a31c49171e693cd2c69e3ed01ade9` (`DEPLOY_PARITY = True`).
- **Backup baseline pré-harness:** `reports/melhorias_pro/melhoria_pro_v3/harness_final_stabilization/backup_rule06/CsBotManager.dll.pre_harness_baseline.bak` (`fdb97ce45310989e9648ad1f87831c306bc0cd050a262e32e7ebe17dde370e61`).
- **Artefatos protegidos:** **`20/20` intactos**. Budgets `1/2/38/64` e `FlashSafetyPolicy = 0.75f` intactos. Processos `cs2.exe -dedicated`: `0`.
- **Tracker:** atualizado preservativamente em `CsBot_Master_Issues_Tracker.md` mantendo os 19 requisitos originais e todas as pendências de validação orgânica.

---

## 7. Veredito e Próximo Passo (Regra `08`)

- **Veredito:** **`HARNESS_PARTIAL`**
- **Chancela:** `AGENT_REVIEWED` | `APPROVED_BY_USER = FALSE` | `HUMAN_HOMOLOGATED = NENHUM`.
- **Pendências objetivas antes de eventual `HARNESS_STABLE_PASS` (ou MR12 direta, se autorizado pelo usuário):**
  1. Investigar `activeWep=""` persistente por `500 ms` após `PlayerHurtDuringThrow` em `X7` (`x7_rep_04, 07, 08`).
  2. Investigar `HE_ALLY_SPLASH_RISK` (`3/10`) e `CONTEXTUAL_THROW_WALL_OBSTRUCTION` (`4/10`) em `B4_08` e a falha encadeada de `B4_05` em `BLOCK4_UTILITY_SUITE`.
  3. Investigar `StartTrV4Failed:RouteNotCertified(B=NO_CERTIFIED_PATH)` intermitente em `B1_M1_M2_PORTAL_723_722`.
  4. Executar a **MR12 orgânica final** somente mediante autorização explícita do usuário humano.
