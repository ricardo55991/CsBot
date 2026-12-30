# CsBot — Fechamento QA Pré-MR12 (`X7` e `B4_07`)

> **Veredito canônico:** **`QA_PREMR12_PARTIAL`** (`CONTROLLED_SERVER_SCENARIO` + `UNIT_TEST`, **sem** partida MR12 nesta missão).  
> **Rótulo de revisão (Regra `05`):** **`AGENT_REVIEWED`** | `APPROVED_BY_USER = FALSE` | `HUMAN_HOMOLOGATED = NENHUM`.  
> **Parada obrigatória (Regra `08`):** nenhuma partida MR12 ou etapa subsequente foi iniciada automaticamente; aguardando autorização explícita do usuário humano.

---

## 1. Resumo Executivo e Veredito

- **Baseline recebida:** DLL `60466d45d86b3c9ebe6e88a5211afe62f71a6aa9b27ce95a9d60306d26a07984` (`5922304` bytes), preservada em backup imutável `reports/melhorias_pro/melhoria_pro_v3/qa_pre_mr12_closure/backup_rule06/CsBotManager.dll.pre_qa_baseline.bak` (`60466d45d86b3c9ebe6e88a5211afe62f71a6aa9b27ce95a9d60306d26a07984`).
- **DLL final compilada, implantada e validada:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` (`5928448` bytes, SHA-256 `fdb97ce45310989e9648ad1f87831c306bc0cd050a262e32e7ebe17dde370e61`, `DEPLOY_PARITY = True`, `20/20` artefatos protegidos intactos, `0` processos CS2 dedicados ativos ao término).
- **Build & Testes Unitários:** Release `0` erros (`13` avisos nos testes, `0` erros), xUnit **`164/164 PASS`** (`17` classes), Python `test_perf10_latency_correlator.py` **`8/8 PASS`**.
- **Validação CS2 controlada (`28` execuções isoladas, `1409.1s`, `0` exceções):**
  - **`X7_CtAdvanceDuringPrep_CancelsUtilityAndEquipsWeapon`:** **`10/10 PASS`** isolado + **`1/1 PASS`** em `FUNCTIONAL_GAPS` (`24/24`).
  - **`B4_07_EnemyVisibleDuringEquip_And_StandSpotSafety`:** **`10/10 PASS`** isolado + **`1/1 PASS`** em `BLOCK4_UTILITY_SUITE`.
  - **Regressões (`8` suítes):** **`61/63`** (`96.83%`): `FUNCTIONAL_GAPS 24/24`, `P1_TR04_MOV01_SUITE 6/6`, `PREHOMOLOGATION_RESIDUAL_SUITE 6/6`, `WAVE4_FLASH_SUITE 4/4`, `BLOCK1_MOV01_SUITE 5/5`, `BLOCK2_TR02_SUITE 5/5`, `BLOCK3_CT01_SUITE 5/5`, e **`BLOCK4_UTILITY_SUITE 6/8`**.
- **Por que o veredito é `QA_PREMR12_PARTIAL` (fail-closed, sem mascaramento):**
  1. `BLOCK4_UTILITY_SUITE` fechou em **`6/8`**: `B4_05` falhou por `MOL_REJ(COMBAT_INTERRUPTION:EnemyVisibleBeforeThrow) | HE_REJ(OTHER:HE_EARLY_WALL_BOUNCE_RISK)` e `B4_08` falhou por `HE_REJ:HE_ALLY_SPLASH_RISK` — ambos bloqueios legítimos de segurança disparados por bots destravados que se deslocaram para LOS/parede/raio de splash durante a suíte encadeada.
  2. Em **`X7` (`10/10`)**, `9/10` cancelaram via `PlayerHurtDuringThrow` (e apenas `1/10`, `x7_rep_06`, via `CancelledByEnemyVisible`), com `3/10` exibindo `activeWep=` vazio no tick imediato da troca de arma (`!IsGrenadeWeapon("")` avaliou `true`).
  3. Em **`B4_07` (`10/10`)**, `2/10` (`b407_rep_02` e `b407_rep_10`) tiveram `enemyVis=False` após o bot destravado girar (`aYaw=13.0°` e `4.7°`), sendo bloqueados pela segurança de `FLASH_THROWER_EXPOSED_OPEN_LOS`.
  4. **Aviso metodológico obrigatório:** `10/10` em repetições isoladas **não** comprova ausência absoluta de flakiness (`n=10`).

---

## 2. Causas-Raiz Investigadas (`GATE A`)

### 2.1 `X7` — Defeito real de percepção nas utilitárias (comprovado cronologicamente)
Reconstrução tick a tick sobre os logs da baseline `60466d45...` (`decision_trace_audit_*.jsonl` de `functional_gaps_run1..3_report.json`):
- **`run1` (`PASS`):** `tick 1941` (`ENQUEUED` `utask_1_5`) → `tick 1970` (`CtRevealedInFrontOfTr`, CT a `140u`) → `tick 1993` (`CANCELLED`, `COMBAT_INTERRUPTION:PlayerHurtDuringThrow`). Aprovado por dano recebido, não por detecção visual.
- **`run2` (`FAIL`):** `tick 1941` (`ENQUEUED` `utask_1_5`) → `tick 1970` (CT a `140u`, `occ=False`) → `tick 2075` (`UtilityStandSpotTransit`) → `tick 2138` (`HoldStop:UtilityTaskStabilizeBrake`) → **`tick 2252`** (`Throw:smoke` + `Complete:smoke COMPLETED`) → **no mesmo tick `2252`:** `NavigateNavMesh:ImmediateThreatLookOnly` → **`tick 2253` (1 tick depois):** `HoldStop:FirstShotStabilityHold(Rifle:0u/s)`.
- **`run3` (`FAIL`):** sequência idêntica nos ticks `1941 → 2075 → 2138 → 2252 (Complete + ImmediateThreatLookOnly) → 2253 (FirstShotStabilityHold)`.
- **Causa-raiz no código de produção:**
  - `BotLocomotionDriver.cs` (`L2762`) suprime `CombatThreatDetector.FindImmediateThreat` enquanto `isUtilityTaskSlot == true`.
  - `UtilityLineupTaskCoordinator.IsSlotAlive` (`L49`) e `DeterministicUtilityThrowCoordinator.IsBotValidAndAlive` (`L145`) verificavam **exclusivamente** `pawn.Bot?.IsEnemyVisible ?? false`, ignorando confirmação visual legítima via `PerceptionAndIntelService` (`SpottedByMask`, `!blind`, `!smokeOccluded`, `absYawDiff <= VisualFovHalfAngleDeg`, `dist3D <= 3200u`).
  - Assim, enquanto o `CCSBot::IsEnemyVisible` nativo ainda não havia atualizado, o bot concluía a smoke mesmo com ameaça legítima aberta — e reagia com `ImmediateThreatLookOnly` no exato tick em que liberava a tarefa.

### 2.2 `B4_07` — Higiene de setup no harness + mesma lacuna de percepção
- Em `UtilityCoordinationScenarioRunner.Block4Utility.cs` (`L360-375`), o setup de `B4_07` teleportava `actor` e `enemy` com `Unlock(actor.Slot)` **sem** chamar `ClearNavigation` e **sem** definir `IsStopping = true` (ao contrário de `B4_01`/`B4_03`/`B4_04`/`B4_06`), permitindo que navegação residual de cenários anteriores desviasse o olhar/posição durante os `0.65s..2.5s` de espera.
- Além disso, o resumo não registrava `nativeVis`, `percVis`, `dist`, `occ`, `eAlive` e `aYaw`.
- Na validação `10×`, `b407_rep_09` confirmou o impacto real da correção de percepção em runtime: **`native=False, perc=True`** (`dist=140u`, `occ=False`, `aYaw=92.4°`, `elapsed=1.20s`), bloqueado corretamente por `COMBAT_INTERRUPTION:EnemyVisibleBeforeThrow`!

---

## 3. Correções Cirúrgicas Aplicadas (`GATE B`)

Zero aumento de timeouts, zero `IsEnemyVisible` forçado, zero relaxamento de asserts de segurança, zero info privilegiada, zero hardcodes de `de_mirage`:

| Arquivo | Alteração cirúrgica | Tamanho (B) | SHA-256 |
|---|---|---:|---|
| `src/CsBotManager/Perception/PerceptionAndIntelService.cs` | Adicionado `HasConfirmedVisualEnemyThreatPure(...)`: puro, zero-alocação, sem mutar contadores/histórico/histerese; exige `SpottedByMask` (`slot` ou `Index - 1`), `!IsObserverBlind`, `!IsSegmentOccludedByAnySmoke`, `absYawDiff <= 55°` e `dist3D <= 3200u`. | `40271` | `0e5acab1a36c760fe8332b74360872dd95176000e4417262a45360b1d73bbb67` |
| `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs` | `Cs2UtilityTaskRuntimeAdapter.IsSlotAlive`: se `pawn.Bot?.IsEnemyVisible` for `false`, consulta `HasConfirmedVisualEnemyThreatPure(...)`. | `199645` | `c51eeccb0dbcdc2e98abffdb728eafda4a0ac7f0c77a52b254e2870c3a332e09` |
| `src/CsBotManager/Utility/DeterministicUtilityThrowCoordinator.cs` | `Cs2ThrowCoordinatorRuntimeAdapter.IsBotValidAndAlive`: mesma consulta pura `HasConfirmedVisualEnemyThreatPure(...)` (protege início e janela `ExecutingReplay`). | `42491` | `82b46c0062f200fda09acae9c1528c147f35815f9a6fa70e579e047d7404eeeb` |
| `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.Block4Utility.cs` | Higiene de setup em `B4_07` (`ClearNavigation` + `IsStopping = true` em `actor`/`enemy`, mantendo `actor` destravado) e diagnósticos completos (`native`, `perc`, `dist`, `occ`, `eAlive`, `aYaw`). Todos os asserts de segurança preservados. | `51830` | `773090dc98daee09bd9a27201c6244b70dc2fee572e7ce1139d4f9d3081aa983` |
| `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.FunctionalGaps.cs` | Adicionado `trPerc` (`HasConfirmedVisualEnemyThreatPure`) no diagnóstico de timeout de `X7` (setup, timeout e asserts intocados). | `83543` | `0d9d9180075573b878419110bddd8d3c843609af31024adc0dfc68600f4d9c9f` |
| `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.cs` | Filtro opcional `:ONLY=<ScenarioId>` na flag de requisição para permitir `10` boots isolados de `X7` e `10` de `B4_07` sem alterar lógica dos cenários. | `58323` | `a6b56b95e121633c0d20133ab82ecb2c28d4d2d0b4fd530d0f7b3f50bed9339c` |

---

## 4. Repetições Controladas — `X7` (`10/10`) e `B4_07` (`10/10`)

Resumo completo em `reports/melhorias_pro/melhoria_pro_v3/qa_pre_mr12_closure/qa_pre_mr12_matrix_summary.json` (`80270` bytes, SHA-256 `cca038a61876be108d685ad5a562293e6a05780c3e80728f9853104bd96a803d`).

### 4.1 `X7_CtAdvanceDuringPrep_CancelsUtilityAndEquipsWeapon` (`10/10 PASS`, `0` exceções)

| Execução | Resultado | Duração | Resumo bruto |
|---|---|---:|---|
| `x7_rep_01` | `PASS` | `41.1s` | `cancel=COMBAT_INTERRUPTION:PlayerHurtDuringThrow activeWep=weapon_ak47 replaying=False` |
| `x7_rep_02` | `PASS` | `41.1s` | `cancel=COMBAT_INTERRUPTION:PlayerHurtDuringThrow activeWep=weapon_ak47 replaying=False` |
| `x7_rep_03` | `PASS` | `44.1s` | `cancel=COMBAT_INTERRUPTION:PlayerHurtDuringThrow activeWep=weapon_ak47 replaying=False` |
| `x7_rep_04` | `PASS` | `41.1s` | `cancel=COMBAT_INTERRUPTION:PlayerHurtDuringThrow activeWep=weapon_ak47 replaying=False` |
| `x7_rep_05` | `PASS` | `44.1s` | `cancel=COMBAT_INTERRUPTION:PlayerHurtDuringThrow activeWep= replaying=False` *(tick intermediário de troca)* |
| `x7_rep_06` | `PASS` | `44.1s` | **`cancel=COMBAT_INTERRUPTION:CancelledByEnemyVisible activeWep=weapon_ak47 replaying=False`** |
| `x7_rep_07` | `PASS` | `41.1s` | `cancel=COMBAT_INTERRUPTION:PlayerHurtDuringThrow activeWep= replaying=False` *(tick intermediário de troca)* |
| `x7_rep_08` | `PASS` | `41.1s` | `cancel=COMBAT_INTERRUPTION:PlayerHurtDuringThrow activeWep=weapon_ak47 replaying=False` |
| `x7_rep_09` | `PASS` | `41.1s` | `cancel=COMBAT_INTERRUPTION:PlayerHurtDuringThrow activeWep= replaying=False` *(tick intermediário de troca)* |
| `x7_rep_10` | `PASS` | `41.1s` | `cancel=COMBAT_INTERRUPTION:PlayerHurtDuringThrow activeWep=weapon_ak47 replaying=False` |

### 4.2 `B4_07_EnemyVisibleDuringEquip_And_StandSpotSafety` (`10/10 PASS`, `0` exceções)

| Execução | Resultado | Duração | `enemyVis` (`native`/`perc`) | `dist` / `occ` / `aYaw` / `elapsed` | Motivo de bloqueio |
|---|---|---:|---|---|---|
| `b407_rep_01` | `PASS` | `41.1s` | `True` (`True`/`True`) | `173u` / `False` / `-53.0°` / `0.66s` | `COMBAT_INTERRUPTION:EnemyVisibleBeforeThrow` |
| `b407_rep_02` | `PASS` | `42.6s` | **`False` (`False`/`False`)** | `162u` / `False` / `13.0°` / `2.50s` | `OTHER:FLASH_THROWER_EXPOSED_OPEN_LOS` |
| `b407_rep_03` | `PASS` | `41.1s` | `True` (`True`/`True`) | `169u` / `False` / `-59.5°` / `0.66s` | `COMBAT_INTERRUPTION:EnemyVisibleBeforeThrow` |
| `b407_rep_04` | `PASS` | `41.1s` | `True` (`True`/`True`) | `166u` / `False` / `-52.8°` / `0.66s` | `COMBAT_INTERRUPTION:EnemyVisibleBeforeThrow` |
| `b407_rep_05` | `PASS` | `41.1s` | `True` (`True`/`True`) | `165u` / `False` / `-50.7°` / `0.66s` | `COMBAT_INTERRUPTION:EnemyVisibleBeforeThrow` |
| `b407_rep_06` | `PASS` | `41.1s` | `True` (`True`/`True`) | `169u` / `False` / `-59.0°` / `0.66s` | `COMBAT_INTERRUPTION:EnemyVisibleBeforeThrow` |
| `b407_rep_07` | `PASS` | `41.1s` | `True` (`True`/`True`) | `165u` / `False` / `-55.5°` / `0.66s` | `COMBAT_INTERRUPTION:EnemyVisibleBeforeThrow` |
| `b407_rep_08` | `PASS` | `41.1s` | `True` (`True`/`True`) | `113u` / `False` / `-29.1°` / `0.66s` | `COMBAT_INTERRUPTION:EnemyVisibleBeforeThrow` |
| `b407_rep_09` | `PASS` | `41.1s` | **`True` (`False`/`True`)** | `140u` / `False` / `92.4°` / `1.20s` | `COMBAT_INTERRUPTION:EnemyVisibleBeforeThrow` |
| `b407_rep_10` | `PASS` | `42.6s` | **`False` (`False`/`False`)** | `162u` / `False` / `4.7°` / `2.50s` | `OTHER:FLASH_THROWER_EXPOSED_OPEN_LOS` |

*(Em `10/10`, `wep=weapon_m4a1`, `exposed=ExposedPreEntryRejected:STANDSPOT_EXPOSED_KNOWN_THREAT` e `protected=ProtectedCover`.)*

---

## 5. Regressões Completas na DLL Final (`fdb97ce4...`)

| Suíte | Resultado (`N/D`) | Exceções | Duração | Artefato | SHA-256 |
|---|---|---:|---:|---|---|
| `FUNCTIONAL_GAPS` | **`24/24`** | 0 | `54.9s` | `reports/melhorias_pro/melhoria_pro_v3/qa_pre_mr12_closure/functional_gaps_report.json` | `8d9e281645887f21f68e1e02d8bb8b76d3d826e94ee16618cadef71eddfbe1a1` |
| `BLOCK4_UTILITY_SUITE` | **`6/8`** (`B4_05`, `B4_08`) | 0 | `58.9s` | `reports/melhorias_pro/melhoria_pro_v3/qa_pre_mr12_closure/block4_utility_suite_report.json` | `18c1c037c6f37588ec3e37a0b3525d352b355fb3423832aee60d2f90154a1b45` |
| `P1_TR04_MOV01_SUITE` | **`6/6`** | 0 | `52.9s` | `reports/melhorias_pro/melhoria_pro_v3/qa_pre_mr12_closure/p1_tr04_mov01_suite_report.json` | `b0a87ee8f1c5609cf45ce3a8c43ec41b94f6afecb333875bbf3c8986b287fa42` |
| `PREHOMOLOGATION_RESIDUAL_SUITE` | **`6/6`** | 0 | `52.9s` | `reports/melhorias_pro/melhoria_pro_v3/qa_pre_mr12_closure/prehomologation_residual_suite_report.json` | `9729b83eb8ab85fbef2a948c12dd50229067bec6195134a3a19b01ea3bbceff7` |
| `WAVE4_FLASH_SUITE` | **`4/4`** | 0 | `46.9s` | `reports/melhorias_pro/melhoria_pro_v3/qa_pre_mr12_closure/wave4_flash_suite_report.json` | `0b5ac60d7749994a4c871533260ed2a3c2ffe135ba99550306189aae00a2699d` |
| `BLOCK1_MOV01_SUITE` | **`5/5`** | 0 | `46.9s` | `reports/melhorias_pro/melhoria_pro_v3/qa_pre_mr12_closure/block1_mov01_suite_report.json` | `285f849c065948fd26d258dad58eb66d059b7b81bffcd2800fccdf5f6e22a4fc` |
| `BLOCK2_TR02_SUITE` | **`5/5`** | 0 | `50.9s` | `reports/melhorias_pro/melhoria_pro_v3/qa_pre_mr12_closure/block2_tr02_suite_report.json` | `2027ce0c97c2197621fcb007896cd2a0c2821d1518ebdaafe4759d77a738528b` |
| `BLOCK3_CT01_SUITE` | **`5/5`** | 0 | `76.9s` | `reports/melhorias_pro/melhoria_pro_v3/qa_pre_mr12_closure/block3_ct01_suite_report.json` | `ab23f9d71d2b472e8b7544d284b9ae249fe8653316f71952a44f67118e7319a1` |
| **Total regressões (`8` suítes)** | **`61/63` (`96.83%`)** | **0** | **`441.2s`** | — | — |

### Detalhe honesto das 2 falhas em `BLOCK4_UTILITY_SUITE` (`6/8`)
- **`B4_05_CtDefensiveHeAndMolotov_UnderActiveSmoke`:** `smokeSec=bombsite_a smokeFilter=True MOL_REJ(COMBAT_INTERRUPTION:EnemyVisibleBeforeThrow) | HE_REJ(OTHER:HE_EARLY_WALL_BOUNCE_RISK)` — ambos bloqueios de segurança reais (bot em LOS inimiga e risco de quique precoce em parede).
- **`B4_08_W4F4_C4CarrierBlocked_And_EligibleThrowerExecutes`:** `HE_REJ:HE_ALLY_SPLASH_RISK` — aliado destravado entrou no raio de dano da HE (bloqueio legítimo preservado).
- **`B4_07` dentro de `BLOCK4_UTILITY_SUITE`:** **`PASS`** (`enemyVis=True(native=True,perc=False,dist=793u,occ=False,eAlive=True,aYaw=-3.3,elapsed=0.66s)` — `actor` destravado girou/afastou-se entre `B4_06` e `B4_07`, mas o bloqueio de combate e as checagens de `StandSpotSafetyEvaluator` passaram).

---

## 6. Integridade, Hash Final e Pendências Preservadas

- **DLL final:** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — `5928448` bytes, SHA-256 `fdb97ce45310989e9648ad1f87831c306bc0cd050a262e32e7ebe17dde370e61` (`DEPLOY_PARITY = True`).
- **Backup baseline pré-QA:** `reports/melhorias_pro/melhoria_pro_v3/qa_pre_mr12_closure/backup_rule06/CsBotManager.dll.pre_qa_baseline.bak` (`60466d45d86b3c9ebe6e88a5211afe62f71a6aa9b27ce95a9d60306d26a07984`).
- **Artefatos protegidos (Regra `06`):** **`20/20` intactos**.
- **Invariantes preservados:** `MLMOVE`, `PositioningV4`, `MovementArbitrator`, `TR-04`, `MOV-01`, `UTL-01/02`, `CT-01`, `OBS-01`, `PERF-10`, `ARC-02`, `C4`, `FlashSafetyPolicy (0.75f)`, budgets (`1/2/38/64`).
- **Pendências abertas:**
  1. **`B4_05` e `B4_08` em `BLOCK4_UTILITY_SUITE` (`6/8`):** estabilizar higiene de posicionamento de bots secundários no harness sem relaxar `HE_ALLY_SPLASH_RISK`, `HE_EARLY_WALL_BOUNCE_RISK` ou `EnemyVisibleBeforeThrow`.
  2. **`X7` (`activeWep=` vazio em `3/10`):** verificar em `X7` um curto wait de assentamento pós-troca (ou assert explícito de `weapon_ak47` em vez de aceitar string vazia).
  3. **`B4_07` (`2/10` com `enemyVis=False` por giro do bot):** bots secundários/ator destravados ainda variam yaw entre `0.00s` e `0.66s`.
  4. **Validação orgânica MR12 final:** pendente (`TR-04`, `MOV-01`, `UTL-01`, `UTL-02`, `CT-01`, `OBS-01`, `PERF-10` com captura cliente, `TR-02` e 19 Pontos Mestres).

---

## 7. Veredito e Próximo Passo (Regra `08`)

- **Veredito:** **`QA_PREMR12_PARTIAL`**
- **Chancela:** `AGENT_REVIEWED` | `APPROVED_BY_USER = FALSE` | `HUMAN_HOMOLOGATED = NENHUM`.
- **Nenhuma MR12 executada.** Aguardando autorização explícita do usuário humano para:
  1. Executar a MR12 orgânica final sobre a DLL `fdb97ce4...` (`mr12_final_launch_config.json`), **ou**
  2. Higienizar primeiro `B4_05`/`B4_08` (harness) e o assert de `activeWep` em `X7` antes da MR12 final.
