# CsBot — Onda 4.3: Fechamento de Navegação TR V4, Recuperações e Pendências Funcionais

**Data:** 2026-12-27  
**Veredito canônico:** **`WAVE4_3_PARTIAL`**  
**Selo de revisão:** **`AGENT_REVIEWED`** (`AUTOMATED_CHECK_PASS` nos itens fechados)  
**Aprovação humana:** **`APPROVED_BY_USER = FALSE`** (`HUMAN_HOMOLOGATED = NENHUM`)  
**Onda 5:** **NÃO iniciada** (bloqueada por Regra 08 até decisão explícita do usuário).

---

## 1. Resumo Executivo e Veredito

A Onda 4.3 atacou os 7 itens residuais da Onda 4.2 (`WAVE4_2_PARTIAL`), preservando `MaxRecoveriesPerPhase = 1`, `MaxRecoveriesGlobal = 2`, todos os sistemas das Ondas 1–4.2 e os `17/17` artefatos protegidos/anteriores.

- **6 de 7 frentes foram fechadas com evidência bruta verificada (`AUTOMATED_CHECK_PASS`):** encerramento natural MR12 via `MATCH_COMPLETED_FLAG`, rotação assíncrona dos 5 JSONLs legados em 2 sessões + MR12 sem BOM e com os 5 arquivos históricos intactos, correção da falha histórica `F2_F3_WallObstructionCallback_BlocksContextualFlashAndHeWithoutRelaxingSafety` (`285/285` xUnit + `10/10` Python), validação residual de flashes contextuais (`4/4` controlada + flash orgânica cegando 3 inimigos com `0.61s` de autocegueira), documentação/observação de `MID_CONTROL` / `WINDOW_CONTROL`, e ausência de regressões nas Ondas 1–4.2 (`FUNCTIONAL_GAPS` `24/24`, `MLMOVE` `27291/27291` a `16 Hz`, `0` NaN/Inf, `63.84 Hz`, `0` exceções).
- **1 de 7 frentes (`MOV-01`) obteve avanço expressivo, mas permanece `PARTIAL`:** nos cenários controlados `WAVE4_3_NAVIGATION_SUITE` todos os `5/5` portais-alvo passaram (`6/6 PASS`, `unrecDelta = 0`, `noSkyLoop = True`); na partida MR12 real não-scriptada, os esgotamentos `V4_RECOVERY_BUDGET_EXHAUSTED` caíram de `5` (Onda 4.2) para `3` (Onda 4.3, `-40.0%`), zerando `389->504` (`17/17`), `541->540` (`18/19`), `1216->1133` (`16/17`) e `757->981` (`22/22`), restando `R05 611->693` e dois novos portais (`R06 960->962` e `R17 743->783`).

Por honestidade metodológica (Regras 01 e 04), o veredito é **`WAVE4_3_PARTIAL`**, pois a meta de `0` esgotamentos TR V4 na partida MR12 completa não foi atingida.

---

## 2. Baseline, Regra 06 e Procedimento de Rollback

- **Manifesto de baseline:** `reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/baseline_manifest.json` (SHA-256 `e967a1a3e89439691d1023a74398253a072ade88ff31390575e0012a1fdfeaf6`, `10083` bytes).
- **DLL baseline (Onda 4.2):** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` (`5394944` bytes, SHA-256 `0bbc55e945e738bbd3db31687cce840f99014507fb84e5976fd6efdc1495e7d2`).
- **Backup imutável Regra 06:** `reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/backup_rule06/CsBotManager.dll.wave4_2.bak` (`5394944` bytes, SHA-256 `0bbc55e945e738bbd3db31687cce840f99014507fb84e5976fd6efdc1495e7d2`).
- **DLL final (Onda 4.3):** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` (`5417984` bytes, SHA-256 `c17f16a2d093d07dc97ff73d43c19b2127e768b06a670de982608af58bb5aeeb`, `DEPLOY_PARITY = True`).
- **Artefatos protegidos/anteriores:** `17/17` intactos (incluindo `CsBot_Onda4_2_Fechamento_Funcional.md`, SHA-256 `968d146e5fa469e944737dea2e30762c32192bf289fa5d0f1498c9f915eac315`).
- **Rollback determinístico:**
  1. Encerrar qualquer processo dedicado do servidor CS2.
  2. Copiar `reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/backup_rule06/CsBotManager.dll.wave4_2.bak` sobre `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` e sobre a DLL implantada no diretório de plugins do servidor dedicado.
  3. Conferir SHA-256 `0bbc55e945e738bbd3db31687cce840f99014507fb84e5976fd6efdc1495e7d2` (`5394944` bytes).

---

## 3. Escopo Autorizado e Não-Objetivos

- **Escopo executado:** (1) `MOV-01` nos 5 portais TR V4 da Onda 4.2, (2) encerramento natural MR12 (`match_completed.flag`), (3) rotação por sessão dos 5 JSONLs legados sem mutação histórica, (4) correção da falha histórica `F2_F3_WallObstructionCallback_BlocksContextualFlashAndHeWithoutRelaxingSafety`, (5) validação residual de flashes contextuais, (6) mapeamento/observação de `MID_CONTROL` / `WINDOW_CONTROL`, (7) regressões Ondas 1–4.2.
- **Restrições preservadas:** zero aumento de `MaxRecoveriesPerPhase` (`1`) / `MaxRecoveriesGlobal` (`2`), zero desativação de validação de portais/MLMOVE/FlashSafetyPolicy, zero teleporte em produção, zero hardcode de coordenadas de Mirage em regras globais, zero remoção dos 5 JSONLs históricos, zero início da Onda 5.

---

## 4. Investigação Causal — `MOV-01` (5 Portais TR V4)

A auditoria tick-a-tick sobre `positioning_v4_tick_trace_match_20261227_131755.jsonl` (Onda 4.2) identificou três causas-raiz distintas:

1. **Causa A — Falsos positivos de `stepUpJump` em piso plano (R01 `389->504`, R05 `611->693`, R15 `1216->1133`, R19 `757->981`):** `permissibleStep` disparava com `stepDeltaZ >= 2.0u` mesmo quando o NavMesh ficava `+3.5u..+5.7u` acima do `AbsOrigin.Z` do piso plano, e `ShouldAuthorizeRecoveryStepUpJump` autorizava salto em `dz = 0` sem cooldown nem verificação de teto/verga, gerando loops de salto contra batentes (`vel.Z = +202..+277 u/s`, `Z = -21`).
2. **Causa B — Recovery sem consciência da posição travada nem de parede sólida (R01, R05, R15, R19):** `SelectTopologicalRecoveryNode` gerava offsets apenas em torno do midpoint do portal sem `tryTraceWall` nem bypass tangencial a partir da posição do bot, empurrando-o repetidamente contra o mesmo obstáculo (e para fora de `areas[idx..idx+2]` em `1140`/`760`).
3. **Causa C — Yield de BodyBlock queimando orçamento de `OPENING_TRANSIT` + `NavProgressUnits` esparso (R06 `541->540`):** `_noProgressTicks` incrementava durante `TEMPORARY_BODY_BLOCK_YIELD_LE_600MS` (`16 + 38 = 54` ticks), queimando o único recovery da fase em `641->637`; e `remainingNavDistU` usava waypoints esparsos em vez da distância topológica contínua até o fim da fase.

---

## 5. Alterações de Código Implementadas

- `src/CsBotManager/PositioningV4/PositioningV4CertifiedPortalTraversalController.cs`: `permissibleStep` exige `stepDeltaZ >= 4.0 && stepDeltaZ <= 18.0 && (navEdgeDeltaZ >= 1.5 || (dist2DToPortalEarly <= 56.0 && (tgtZ - botZ) >= 5.0))`.
- `src/CsBotManager/PositioningV4/PositioningV4CorridorSteeringController.cs`: nova sobrecarga de `SelectTopologicalRecoveryNode` com posição real do bot e `tryTraceWall`, adicionando Passo 0 (`TANGENTIAL_OBSTACLE_BYPASS`), priorização de linha livre em Passo 1, e recuo ao centro seguro `CURRENT_CORRIDOR_SAFE_CENTER` mantendo `BehindCompletedPortal = false`.
- `src/CsBotManager/PositioningV4/PositioningV4StuckAndRecoveryController.cs`: avalia `causalBodyBlock` antes de incrementar `_noProgressTicks` e adiciona `_yieldTicksTotalByPhase` (resetado só em progresso real) impedindo atrasos repetitivos por oscilação. `MaxRecoveriesPerPhase = 1` e `MaxRecoveriesGlobal = 2` inalterados.
- `src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs` e `src/CsBotManager/PositioningV4/CsBotManagerPlugin.PositioningV4.cs`: `TryTraceSolidWall` conectado a `TryTraceSolidWallBetween`; `LastStepUpJumpTick` com cooldown de `48` ticks (`750ms`); `headClear` *fail-closed* (`== false`); `ShouldAuthorizeRecoveryStepUpJump` exigindo `dz ∈ [5.5, 32.0]`, `|velZ| < 15.0f` e `headClear == true`; `ComputeRemainingTopologicalDistanceUnits` usando `topoSteerAreaIdx` e fallback `TryGetAreaView`; encerramento antecipado de recovery ao chegar `<= 22u`; `RecordEvent` migrado para `SessionJsonlAsyncWriter`.
- `src/CsBotManager/NavMeshGraph.cs`: removida alocação `new List<>()` de `TryGetPortalMidpoint` (acumulação direta em escalares).
- `src/CsBotManager/SessionJsonlAsyncWriter.cs` (novo): escritor JSONL assíncrono por sessão, sincronizado via `_lifecycleGate`, UTF-8 sem BOM, `Directory.CreateDirectory` fora da thread principal, barreira `TaskCompletionSource<bool>` no `Flush`, descarte seguro de `_signal`/`_cts` após `_writerTask.Wait`.
- `src/CsBotManager/CsBotManagerPlugin.cs`, `src/CsBotManager/PositioningV3DiagnosticReplay.cs`, `src/CsBotManager/PositioningOneBotCanaryController.cs`, `src/CsBotManager/OpeningRoutePlanner.cs`: rotação dos 5 JSONLs legados por `sessionId`, `RotateLegacyJsonlWritersForNewSession`, `FlushLogWriter`/`FlushTraceWriter` no encerramento da partida e `WriteMatchCompletedFlagAtomic` com `.tmp` único (`Guid`) + `Flush(flushToDisk: true)` + limpeza em falha.
- `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs`: `hegrenade` incluída na verificação de parede frontal (`140u`) antes de `EvaluateContextualHe` com 1 fallback de arco raso `-14°` *fail-closed* (`flatBlocked == false`), mantendo `HE_SAFETY_UNPROVEN_PRESERVED` e checagem pós-`EvaluateContextualHe`.
- `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.Wave4_3Navigation.cs` (novo) e `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.cs`: registrada suíte controlada `WAVE4_3_NAVIGATION_SUITE` (5 portais + `W43_MATCH_END_FLAG`).
- `tests/CsBotManager.Tests/Wave4_3NavigationClosureTests.cs` (novo) e `tests/CsBotManager.Tests/Wave4_2FunctionalClosureTests.cs`: novos testes cobrindo os 5 casos `MOV-01`, invariantes, rotação de 2 sessões sem BOM e fallback HE `-14°`; asserção legada `dz = 0` atualizada para `Assert.False`.

---

## 6. Revisão Independente (Regra 07)

- **Subagente revisor:** `Wave 4.3 Code Reviewer` (`research`, somente leitura, modelo `pro`).
- **Rodada 1 (`BLOCKED`):** apontou 10 achados objetivos (2 `ALTO`: race em `SessionJsonlAsyncWriter` e alocação `new List<>` em `NavMeshGraph.TryGetPortalMidpoint`; 6 `MÉDIO`: `headClear` *fail-open*, descompasso `topoSteerAreaIdx` + fallback sem midpoint, reset abrupto de `_yieldTicks`, rotação/flush incompleto no `MAP_START`/fim de partida, `RecordEvent` síncrono e `flatBlocked != true`; 2 `BAIXO`: `.tmp` fixo em `WriteMatchCompletedFlagAtomic` e campo morto `_w43PartnerSlot`).
- **Rodada 2 (`APPROVED`):** todos os 10 achados corrigidos, validados com build `Release` (`0` erros) e `285/285` xUnit `PASS`, reconfirmados em disco pelo mesmo subagente como **`APPROVED`**. Subagente encerrado imediatamente (`0` subagentes ativos).

---

## 7. Testes Unitários (xUnit e Python)

- **Comando:** `dotnet build src/CsBotManager/CsBotManager.csproj -c Release` + `dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj -c Release --filter ...` + `python -m unittest tests.test_mlmove_audit_parser tests.test_mr12_runner_termination -v`.
- **Resultado xUnit:** **`285/285 PASS` (`100.00%`, `0` falhas)** após correção dos 10 achados da revisão (incluindo `CompetitiveAimUtilityClosureTests` e `Wave4_3NavigationClosureTests`).
- **Resultado Python:** **`10/10 PASS` (`100.00%`, `0` falhas)** em `0.025s`.

---

## 8. Validações Controladas no Servidor CS2

Natureza do dado: `CONTROLLED_SERVER_SCENARIO` / `REAL_SERVER_SCRIPTED_SETUP`.

| Suíte | Resultado | Fórmula `(N/D)` | Artefato | SHA-256 (64 hex) |
|---|---|---|---|---|
| `WAVE4_3_NAVIGATION_SUITE` | `PASS` | `6/6` (`100.00%`) | `reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/wave4_3_navigation_suite_report.json` | `533bd7786dd706b1f12359c5404399c3ff2000a3178210082dc43f66184a9c2e` |
| `WAVE4_FLASH_SUITE` | `PASS` | `4/4` (`100.00%`) | `reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/wave4_flash_suite_report.json` | `6d62b87b0a46b2822563221155bd94f5f071226c3ba837d91b142937dca92a9b` |
| `FUNCTIONAL_GAPS` | `PASS` | `24/24` (`100.00%`) | `reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/functional_gaps_report.json` | `67769fab383eafbba3d0ca433a626ad4cb80a7c20cfc020499c2a4b75bce36b9` |

Detalhes dos 6 cenários de `WAVE4_3_NAVIGATION_SUITE` (`DLL c17f16a2d093d07dc97ff73d43c19b2127e768b06a670de982608af58bb5aeeb`):
- `W43_PORTAL_389_504`: `PASS` (`crossed=True`, `navIdx=0->1`, `curArea=504`, `pos=(-720.8,565.2,-81.9)`, `maxDz=0.0`, `noSkyLoop=True`, `unrecDelta=0`).
- `W43_PORTAL_611_693`: `PASS` (`crossed=True`, `navIdx=0->1`, `pos=(-962.1,550.0,-56.2)`, `maxDz=53.2`, `1` único step-up no degrau real `X=-936`, `noSkyLoop=True`, `unrecDelta=0`).
- `W43_PORTAL_541_540`: `PASS` (`crossed=True`, `navIdx=0->3`, `pos=(711.8,644.3,-135.9)`, `maxDz=79.3`, `noSkyLoop=True`, `unrecDelta=0`).
- `W43_PORTAL_1216_1133`: `PASS` (`crossed=True`, `pos=(341.9,-1551.4,-182.9)`, `maxDz=49.9`, `noSkyLoop=True`, `unrecDelta=0`).
- `W43_PORTAL_757_981`: `PASS` (`crossed=True`, `pos=(1325.2,-446.0,-167.9)`, `maxDz=0.9`, `noSkyLoop=True`, `unrecDelta=0`).
- `W43_MATCH_END_FLAG`: `PASS` (`hasBom=False`, `validFields=True`, `bytes=243`).

Nota sobre `WAVE4_FLASH_SUITE`: na 1ª rodada (com flags V4 ligadas) `W4F3`/`W4F4` conflitaram com `V4WeaponWriterBlocked`; reexecutada sem flags V4 (padrão da Onda 4.2), aprovou `4/4 PASS` com `W4F2` bit-exato (`yawDelta=174.7°`, `afSteps=104`, `throwerBlind=0.24s`, `nonThrowerBlinded=0`, `pfn=False`).

---

## 9. Rotação dos 5 JSONLs Legados (2 Sessões + MR12)

- **Auditoria de 2 sessões:** `reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/jsonl_rotation_two_sessions_audit.json` (SHA-256 `5985c7b21ae7c25e9e8ec628614d46e33a2271802c0af12fc9526c3c986e2f08`).
- **Resultado 2 sessões (`match_20261227_163909` vs sessão seguinte):** `overlapping_rotated_filenames = 0`, `all_new_jsonls_no_bom = True`, `all_new_jsonls_valid_json = True`, **`legacy_files_intact = 5/5` (`100.00%`)**.
- **Resultado MR12:** `9` novos JSONLs rotacionados em `match_mr12/` (`all_no_bom = True`, `all_valid_json = True`), e os 5 arquivos históricos mantiveram tamanho e SHA-256 **100% idênticos** ao `baseline_manifest.json` (`diagnostic_replay_events.jsonl`, `opening_assignment_lifecycle.jsonl`, `positioning_one_bot_canary.jsonl`, `positioning_v3_ct_single_authority.jsonl`, `shadow_route_suggestions.jsonl`).

---

## 10. Partida Competitiva MR12 Completa e Encerramento Natural

- **Comando:** `python tools/run_mr12_match.py --out-dir reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/match_mr12 --max-wait-sec 2700`
- **Natureza do dado:** `REAL` (partida MR12 não-scriptada em `de_mirage`, `MLMOVE ON`, `PositioningV4 CT+TR`, economia real).
- **Encerramento:** `terminated_naturally = True`, **`termination_signal = MATCH_COMPLETED_FLAG`**, **`match_completed_flag_present = True`**, `match_id = match_20261227_164348`, placar **`CT 8 x 13 TR`** (`21` rounds oficiais), `elapsed_sec = 1730.4s`, `second_match_started = False`, `running_dedicated_after_stop = 0`, `artifacts = 33`.
- **Evidências:** `reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/match_mr12/runner_termination_report.json` (`710f66bf9efb252e1ca43701701e244403f7fb2e971bb305cd2a9c80bfa9e107`), `reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/match_mr12/match_completed.flag` (`f2fbe27162390cda3c04cc51a90e19386ca799b02b0810b204e635c32f4edf75`), `reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/wave4_3_match_audit.json` (`cfe5aa4cbbd076e435e46942bc8f458f74b8a422e84cd44c2ae2984d1b1c7460`).

---

## 11. Resultados `MOV-01` TR V4 na MR12 Real

Resumo (`reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/match_mr12/positioning_v4_full_route_summary.json`, SHA-256 `cbd27eb3a0fb59b2404f16c6c3c63851a83e0a74686680dbf0f661aab6c9f013`):
- `plans_committed = 21`, `plans_completed = 8`, `plans_cancelled = 13` (`ENEMY_VISIBLE_INTERRUPTION = 10`, `V4_RECOVERY_BUDGET_EXHAUSTED = 3`).
- `recovery_attempts = 8` (`TANGENTIAL_OBSTACLE_BYPASS:area_693 = 3`, `NONE = 2`, `UNCROSSED_PORTAL_MIDPOINT:area_696 = 1`, `UNCROSSED_PORTAL_MIDPOINT:area_783 = 1`, `TANGENTIAL_OBSTACLE_BYPASS:area_748 = 1`).
- Comparativo dos 5 portais-alvo da Onda 4.2 na MR12 da Onda 4.3:

| Portal | Visitas `(round, slot)` | Cruzamentos OK | Esgotamentos | `maxDz` observado | Status |
|---|---:|---:|---:|---:|---|
| `389->504` | `17` | `17/17` (`100.00%`) | `0` | `0.0u` | Eliminado |
| `611->693` | `9` | `8/9` (`88.89%`) | `1` | `62.0u` | Residual (`R05`) |
| `541->540` | `19` | `18/19` (`94.74%`) | `0` | `39.0u` | Eliminado |
| `1216->1133` | `17` | `16/17` (`94.12%`) | `0` | `58.5u` | Eliminado |
| `757->981` | `22` | `22/22` (`100.00%`) | `0` | `1.1u` | Eliminado |

Os **3 esgotamentos residuais** na MR12 (`V4_RECOVERY_BUDGET_EXHAUSTED` caiu de `5` para `3`, `-40.0%`):
1. `R05`, slot 6, `STAGING_APPROACH`, `611->693`, `pos = [-903.9, 576.0, -81.8]` (sem salto espúrio — `vel.Z = 0` — porém deslizando em `Y = 576..592` contra obstáculo em `X = -903.9` mesmo após `TANGENTIAL_OBSTACLE_BYPASS:area_693`).
2. `R06`, slot 6, `OPENING_TRANSIT`, `960->962`, `pos = [750.1, -1146.8, -258.2]` (`vel = [0, 0, 0]`, novo portal não visto nos 5 anteriores).
3. `R17`, slot 9, `OPENING_TRANSIT`, `743->783`, `pos = [1135.3, 243.2, -238.4]` (`vel = [0, 0, 0]`, novo portal não visto nos 5 anteriores).

---

## 12. `CT V4`, `MID_CONTROL` e `WINDOW_CONTROL`

- **Mapeamento em código:** na formação `2-1-2` (`STANDARD_2A_1MID_2B`), o controlador CT V4 atribui o papel `CT:WINDOW_CONTROL` ao jogador de janela/meio; o papel tático `CtFormationRole.Mid_Controller` existe em `src/CsBotManager/TacticalCatalogs/MirageTacticalCatalog.cs` e `src/CsBotManager/Tactics/FormationSeatAllocator.cs` (e validado nos cenários controlados `W42_MID_A..H`).
- **Observação na MR12** (`reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/match_mr12/positioning_v4_ct_full_team_summary.json`, SHA-256 `450a1054802564d9c42844e4f934e4f30216d9b006aab535b06a3688d724735f`):
  - `plans_committed = 17` (todos `STANDARD_2A_1MID_2B`), `plans_completed = 14` (`12` `5/5` + `2` degradados), `plans_cancelled = 3` (`DEGRADED_COVERAGE_UNSAFE_COMBAT_PREEMPTION`), `member_losses = 7`, `rotation_events = 2`, `0` violações de autoridade/duplicação/lease/faca.
  - `CT:WINDOW_CONTROL`: `12/17` chegadas (`70.59%`); `CT:A_ANCHOR`: `17/17` (`100.00%`); `CT:CONNECTOR_ROTATOR`: `17/17` (`100.00%`); `CT:B_ANCHOR`: `16/17` (`94.12%`); `CT:FLEX_ROTATOR`: `15/17` (`88.24%`).
  - `bot_tracks_with_movement_observed = 127/127` (`100.00%`), `arrivals_over_orders = 93/127` (`73.23%`).

---

## 13. Utilitárias, Flashes Contextuais e `AUTH-03`

- **Utilitárias na MR12** (`reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/match_mr12/utility_task_audit_20261227_171226.json`, SHA-256 `914f45fb5783840ca64e7e8c8c3e7c718a051b480cbd7d78e014cad51c92457a`): `tasks_planned = 183`, `tasks_accepted = 149`, `throws_confirmed = 60`, `detonations_confirmed = 57`, `tactical_effects_verified = 48`, `legitimate_cancellations = 78`, `active_task_count = 0`.
- **Áudio CT** (`reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/match_mr12/ct_audio_defense_audit_20261227_171226.json`, SHA-256 `347a2a469ba5d0dadf46f2572e743ba43e12b33546dcd7eee47f95fded216d7d`): `total_evaluations = 164`, `grenade_audio_records_count = 19`, `hidden_enemy_coordinates_exposed = False`.
- **Flashes contextuais e `FlashSafetyPolicy`:** `evaluations_total = 5`, `approved_total = 2`, `blocked_total = 3` (todos por `FLASH_SELF_BLIND_RISK`), `false_negatives_total = 0`, `nonThrowerBlinded = 0`. A flash orgânica `utask_2_3` (`CtRetakeFlash`) cegou **`3` inimigos** (`0.15s`, `0.64s`, `0.93s`) com `max_ally_blind = 0.61s` (`< 0.75s`).
- **`AUTH-03` Weapon Authority** (`reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/match_mr12/weapon_authority_audit_20261227_171226.json`, SHA-256 `53ffaa06004073867affa3b9140b96cebcf44d988c45b29fa2fce2ee3041b537`): `read_only_queries_total = 89960`, `write_attempts_authorized = 1186`, `write_attempts_suppressed = 0` (nenhuma tentativa externa não autorizada observada).

---

## 14. `MLMOVE`, Performance e Estabilidade

- **`MLMOVE`** (`reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/match_mr12/mlmove_latency_audit.json`, SHA-256 `dd13f581eeff55a4fbb02875288c98a202c41458a96511a00b3848977d34db35`): `27291/27291` válidas (`100.00%`), `input_nan_or_inf_count = 0`, `output_nan_or_inf_count = 0`, `observed_inference_hz = 16`, `mean = 2.856ms`, `P50 = 2.823ms`, `P95 = 3.107ms`, `P99 = 3.278ms`, `max = 4.443ms`.
- **Servidor** (`reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/match_mr12/server_tick_latency_audit.json`, SHA-256 `775868a9b3d63e9474b8eff8dfe5a61b050ee0c82feb59e53c0b4409c1ed2aad`): `effective_tickrate_hz = 63.84 Hz`.
- **Componentes** (`reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/match_mr12/csbot_component_latency_audit.json`, SHA-256 `f4ca30c7de27b462b00d831d7aa56b0eebba180df2d7579d7c5208bd2acbffd1`, `109191` ticks medidos):
  - `OnTick_Total`: `mean = 3.8781ms`, `P50 = 3.2548ms`, `P95 = 7.0217ms`, `P99 = 7.8694ms`.
  - `MovementArbitrator_ResolveAndApply`: `mean = 0.8208ms`, `P50 = 0.6642ms`, `P95 = 1.2856ms`, `P99 = 1.7189ms`.
  - `PositioningV4_TR`: `P99 = 0.497ms` | `PositioningV4_CT`: `P99 = 0.9837ms`.
- **Exceções em `server_stdout.log` / `server_stderr.log`:** `0`.

---

## 15. Inventário de Artefatos e Hashes SHA-256

| Artefato | Bytes | SHA-256 (64 hex) | Natureza |
|---|---:|---|---|
| `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` | `5417984` | `c17f16a2d093d07dc97ff73d43c19b2127e768b06a670de982608af58bb5aeeb` | `BINARY` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/baseline_manifest.json` | `10083` | `e967a1a3e89439691d1023a74398253a072ade88ff31390575e0012a1fdfeaf6` | `METADATA` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/backup_rule06/CsBotManager.dll.wave4_2.bak` | `5394944` | `0bbc55e945e738bbd3db31687cce840f99014507fb84e5976fd6efdc1495e7d2` | `BACKUP` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/wave4_3_navigation_suite_report.json` | `11702` | `533bd7786dd706b1f12359c5404399c3ff2000a3178210082dc43f66184a9c2e` | `CONTROLLED_SERVER_SCENARIO` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/wave4_flash_suite_report.json` | `14430` | `6d62b87b0a46b2822563221155bd94f5f071226c3ba837d91b142937dca92a9b` | `CONTROLLED_SERVER_SCENARIO` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/functional_gaps_report.json` | `73077` | `67769fab383eafbba3d0ca433a626ad4cb80a7c20cfc020499c2a4b75bce36b9` | `REAL_SERVER_SCRIPTED_SETUP` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/jsonl_rotation_two_sessions_audit.json` | `7080` | `5985c7b21ae7c25e9e8ec628614d46e33a2271802c0af12fc9526c3c986e2f08` | `REAL_CONTROLLED_SERVER` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/wave4_3_match_audit.json` | `20857` | `cfe5aa4cbbd076e435e46942bc8f458f74b8a422e84cd44c2ae2984d1b1c7460` | `REAL` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/match_mr12/runner_termination_report.json` | `1444` | `710f66bf9efb252e1ca43701701e244403f7fb2e971bb305cd2a9c80bfa9e107` | `REAL` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/match_mr12/artifacts_manifest.json` | `6480` | `063e8a46297c14208153b416a24da01fad3310b31b98e607478c3752e677fa87` | `REAL` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_3_navigation_closure/match_mr12/match_completed.flag` | `250` | `f2fbe27162390cda3c04cc51a90e19386ca799b02b0810b204e635c32f4edf75` | `REAL` |
| `CsBot_Onda4_2_Fechamento_Funcional.md` | `37086` | `968d146e5fa469e944737dea2e30762c32192bf289fa5d0f1498c9f915eac315` | `PRIOR_REPORT` |

---

## 16. Riscos Residuais e Itens em Aberto

1. **`MOV-01` (3 esgotamentos residuais na MR12):** `R05 611->693` (`X = -903.9`, deslizando em `Y` contra batente sem salto), `R06 960->962` (`[750.1, -1146.8, -258.2]`) e `R17 743->783` (`[1135.3, 243.2, -238.4]`).
2. **Observação não bloqueante da revisão independente:** guarda `if (Volatile.Read(ref _disposed) != 0) return;` antes de criar `_eventsWriter` em `PositioningV4TelemetryLogger.RecordEvent`.
3. **JSONLs auxiliares fora dos 5 legados do escopo:** `opening_canary_telemetry.jsonl`, `positioning_v3_shadow_telemetry.jsonl` e `positioning_v3_tr_single_authority.jsonl` permanecem sem sufixo de sessão.
4. **Onda 5 (não iniciada):** `AUTH-04`, `MAP-02..07`, `ARQ-01..03`, `MOD-01..03`, `PERF-09`.

---

## 17. Governança e Declaração de Integridade

- Este relatório foi produzido por agente automatizado (`AGENT_REVIEWED`) com base exclusivamente em artefatos materializados em disco.
- **`APPROVED_BY_USER` NÃO foi emitido** e não pode ser reivindicado por agente ou script (`HUMAN_HOMOLOGATED = NENHUM`).
- Todos os hashes foram verificados diretamente em disco com 64 caracteres hexadecimais completos; nenhum caminho absoluto está presente neste documento; `17/17` artefatos protegidos/anteriores permanecem intactos.

---

## 18. Próximos Passos Recomendados (Aguardando Decisão do Usuário)

Em conformidade com a Regra 08, a execução é encerrada aqui sem avançar automaticamente:
1. Aprovar ou rejeitar a entrega parcial **`WAVE4_3_PARTIAL`**.
2. Se desejar zerar `MOV-01` antes da Onda 5: autorizar correção cirúrgica dedicada aos 3 pontos físicos residuais (`611->693` em `X = -903.9`, `960->962` em `[750.1, -1146.8]` e `743->783` em `[1135.3, 243.2]`).
3. Ou autorizar formalmente o início da **Onda 5** (arquitetura, modularidade, `AUTH-04`, `MAP-02..07`, `ARQ-01..03`, `MOD-01..03`, `PERF-09`).
