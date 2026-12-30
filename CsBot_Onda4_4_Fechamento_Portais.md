# CsBot — Onda 4.4: Fechamento Cirúrgico dos Três Portais Residuais do PositioningV4 TR

**Veredito canônico:** **`WAVE4_4_PARTIAL`**  
**Selo de revisão:** `AGENT_REVIEWED` (`APPROVED_BY_USER = FALSE`, `HUMAN_HOMOLOGATED = NENHUM`)  
**Data:** `27/12/2026`  
**Escopo estrito:** `MOV-01` — fechamento dos três portais residuais da Onda 4.3 (`611->693`, `960->962`, `743->783`) sem iniciar Onda 4.5 nem Onda 5.

---

## 1. Resumo Executivo

A Onda 4.4 atacou exclusivamente os três episódios residuais de `V4_RECOVERY_BUDGET_EXHAUSTED` registrados na partida MR12 da Onda 4.3 (`611->693`, `960->962` e `743->783`), preservando integralmente os limites `MaxRecoveriesPerPhase = 1`, `MaxRecoveriesGlobal = 2`, `MaxBodyBlockYieldTicks = 38`, `StuckContinuousTicksThreshold = 64` e o teto único de 48 ticks inclusivos (`tick + 47`) para `TANGENTIAL_OBSTACLE_BYPASS`.

Resultados verificados na build Release implantada (`CsBotManager.dll`, `5438976` bytes, SHA-256 `72ad5806addd5eeb70dcd89705569b7985bdb8c92441b015258d09840d41c10f`):

- **Suíte controlada `WAVE4_4_PORTAL_SUITE` (R5):** **`3/3 PASS`** (`100.00%`, todos `CROSSING_CONFIRMED`, `unrecDelta = 0`, `noSkyLoop = True`).
- **Suíte de regressão `WAVE4_3_NAVIGATION_SUITE` (R2):** **`6/6 PASS`** (`100.00%`).
- **Suíte `FUNCTIONAL_GAPS` (R2):** **`24/24 PASS`** (`100.00%`, incluindo `D6`).
- **Suíte `WAVE4_FLASH_SUITE` (R2 e R3):** **`3/4 PASS`** (`75.00%`); `W4F1`, `W4F2` (`yawDelta = 174.1°`, `throwerBlind = 0.24s`) e `W4F3` aprovados; `W4F4` falhou exclusivamente por `OBJECTIVE_LOCK:BombObjective:C4Carrier` ao selecionar `trs[0]` no harness (`UtilityCoordinationScenarioRunner.Wave4ContextualFlash.cs`).
- **Partida MR12 real não-scriptada (`match_20261227_201658`, `CT 6 x 13 TR`, `19` rounds oficiais):**
  - `611->693`: **`6/6`** (`100.00%`) cruzamentos concluídos (`1` recuperado, **`0` esgotados**).
  - `743->783`: **`13/13`** (`100.00%`) cruzamentos concluídos (**`0` esgotados**).
  - `960->962`: **`20/24`** (`83.33%`) cruzamentos concluídos (`2` recuperados via `_P1` em `R06 s8` e `R14 s2`; **`2` esgotados** em `R07 s1` e `R12 s1` na mesma quina `(750.1, -1146.8, -258.2)`).
  - Residuais totais de `V4_RECOVERY_BUDGET_EXHAUSTED` na partida: **`4`** (`R07 s1 960->962`, `R12 s1 960->962`, `R08 s10 389->504` em `FINAL_APPROACH_V3`, e `R13 s7 510->573`).
- **Estabilidade e integridade:** `MATCH_COMPLETED_FLAG` nativo (`flag = True`, `second_match_started = False`, `running_dedicated_after_stop = 0`), `MLMOVE 22762/22762` (`0` NaN/Inf, `16 Hz`), `9` JSONLs rotacionados sem BOM e válidos, `legacy_intact = 5/5`, `0` exceções de runtime, `18/18` artefatos protegidos intactos.

Como `960->962` ainda registrou `2` esgotamentos em partida real (junto a `1` em `389->504` e `1` em `510->573`) e `WAVE4_FLASH_SUITE` fechou `3/4` por seleção de C4 carrier no harness, o veredito honesto é **`WAVE4_4_PARTIAL`**.

---

## 2. Baseline, Backup Regra 06 e Artefatos Protegidos

- **Manifesto de baseline:** `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/baseline_manifest.json` (SHA-256 `70e92a067426e70f63ac6e4a54a16143e8a7a2115b9ab8ce8b88445a016b697a`, `9086` bytes).
- **Backup imutável da DLL baseline (Onda 4.3):** `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/backup_rule06/CsBotManager.dll.wave4_3.bak` (SHA-256 `c17f16a2d093d07dc97ff73d43c19b2127e768b06a670de982608af58bb5aeeb`, `5417984` bytes).
- **DLL implantada (Onda 4.4):** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` (SHA-256 `72ad5806addd5eeb70dcd89705569b7985bdb8c92441b015258d09840d41c10f`, `5438976` bytes), `DEPLOY_PARITY = True` com a cópia na pasta de plugins do servidor dedicado.
- **Integridade dos artefatos protegidos e relatórios anteriores:** **`18/18` (`100.00%`) intactos** antes e após a execução.
- **Rollback determinístico:** parar `cs2.exe -dedicated`, restaurar `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/backup_rule06/CsBotManager.dll.wave4_3.bak` sobre `CsBotManager.dll` na pasta de plugins do servidor dedicado e confirmar SHA-256 `c17f16a2d093d07dc97ff73d43c19b2127e768b06a670de982608af58bb5aeeb`.

---

## 3. Escopo Autorizado e Invariantes Preservados

| Invariante | Valor Exigido | Valor Confirmado |
|---|---:|---:|
| `MaxRecoveriesPerPhase` | `1` | `1` |
| `MaxRecoveriesGlobal` | `2` | `2` |
| `MaxBodyBlockYieldTicks` | `38` | `38` |
| `StuckContinuousTicksThreshold` | `64` | `64` |
| Teto inclusivo `TANGENTIAL_OBSTACLE_BYPASS` | `48` ticks (`tick + 47`) | `48` ticks (`tick + 47`) |
| `TryTraceSolidWall` em recovery/teto | Fail-closed (`== false`) | Fail-closed (`== false`) |
| Hardcodes de coordenadas de Mirage em produção | `0` | `0` |
| Teleporte de bots em produção | `0` | `0` |

Escopo respeitado: nenhum arquivo nativo protegido foi alterado, nenhuma geração nova de navegação foi criada e Onda 4.5 / Onda 5 não foram iniciadas.

---

## 4. Causas-Raiz Investigadas nos Três Portais Residuais

1. **`611->693` (`R05`, slot 6, `(-903.9, 576.0, -81.8)`):**
   - Na Onda 4.3, `TANGENTIAL_OBSTACLE_BYPASS:area_693` empurrou o bot para norte até `Y = 592.3`, permanecendo preso em `X = -903.9` até esgotar o budget.
   - Na reprodução controlada R1–R4 da Onda 4.4 foram descobertas três causas independentes: (a) quando elevado sobre o batente (`Z = -25.9` vs `avC.Cz = -77.0`), `az + 24.0f` acertava a verga/teto (`recN = NONE`); (b) guarda incondicional `nearestTeammateDistU < 44.0` bloqueava o salto legítimo sobre o degrau em `X = -936.0` mesmo com o aliado ao lado/atrás, e o deslizamento lateral em `Y` (`velY = -87.1`, `fwdSpeed = -0.7`) falhava em `speed2D < 45.0`; (c) no harness `W44_PORTAL_611_693`, `if (elapsed < 0.25f) return;` permitia que o `blocker` andasse `32u` para oeste (`-936 -> -968`) tamponando a abertura de `55u` do portal `693`.
2. **`960->962` (`R06`, slot 6, `(750.1, -1146.8, -258.2)`):**
   - A recuperação inicial escolhia `dir = [-0.995, +0.102]` (ou `[-0.71, -0.704]`), empurrando continuamente para `-X` contra a mesma quina sólida durante os 48 ticks completos sem tentar direção alternativa ou recuo dentro da mesma janela de recovery.
3. **`743->783` (`R17`, slot 9, `(1135.3, 243.2, -238.4)`):**
   - O bypass tangencial empurrou o bot para oeste (`1135.7 -> 1118.3`, `17.4u` em 8 ticks), mas o cancelamento antecipado em `movedFromRecOrigin >= 18.0 && distToRec <= 18.0` encerrou a recovery antes de liberar a hitbox de `32u` do aliado parado em `(1142, 275)`, puxando o bot de volta para leste contra o bloqueador. Adicionalmente, o harness posicionava `botB` em `(1216, -160, -164)` diretamente atrás dos TRs estacionados em `(1185.5, -135.6)`.

---

## 5. Alterações Cirúrgicas Implementadas

- `src/CsBotManager/PositioningV4/PositioningV4CorridorSteeringController.cs` (`28093` bytes, SHA-256 `eae01550da4820c375c016f2a046cfc2f00ab91ad6cfebaf69305b46329802c2`):
  - `FwdShiftsBlocker`, `FwdShiftsSubProbe` e `RetreatDistances` estáticos zero-alloc.
  - Parâmetros opcionais `subProbe`, `failedDirX/Y` e `avoidDirX2/Y2` em `SelectTopologicalRecoveryNode` com `IsDiverseFromFailed` (`dot < 0.35`) aplicado em Passo 0 (`subProbe >= 1`), Passo 1, Passo 2 (`avC`, `pmx/pmy`, `avN`) e recuo de desengate (`subProbe >= 2`).
  - Ajuste de `traceAz = Math.Max(az + 4.0f, Math.Min(az + 12.0f, floorRefZ.Value + 32.0f))` quando `az > floorRefZ.Value + 20.0f`, sem jamais descer abaixo dos pés e mantendo `tryTraceWall(...) == false` estritamente fail-closed.
- `src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs` (`71051` bytes, SHA-256 `dd7d324abbbf7f63c5d519f832e912b2358c29900e5b08142615d78d7cd1cb1b`):
  - Helper único `ClearActiveRecovery(st)` chamado em `topoProgressed`, `OPENING_TRANSIT -> STAGING_APPROACH`, `STAGING_APPROACH -> STAGING_READY`, `BotA/BotB -> FINAL_APPROACH_V3`, early-cancel e expiração/`inNarrowChoke`.
  - Sub-probes intra-recovery (`0 -> 1 -> 2`) acionados após 10 ticks sem progresso (`stepDisp < 0.35` ou oscilação via `ActiveRecoveryBestDistToTarget`) preservando rigorosamente `ActiveRecoveryStartTick` e `ActiveRecoveryUntilTick`.
  - Early-cancel endurecido para `TANGENTIAL_OBSTACLE_BYPASS`: exige `!closeSlowBlocker && distToRec <= 12.0 && minDurationElapsed && movedFromRecOrigin >= 26.0`.
  - Guarda direcional `IsTeammateDirectlyAhead` (`dist < 38.0 && dot > 0.55`, fail-closed para `!double.IsFinite`) e `IsForwardBlockedOnStep` (`fwdSpeed <= 12.0`) com `blockedForwardOverride` opcional em `ShouldAuthorizeRecoveryStepUpJump` e `recStepRefZ`/`activeStepRefZ` usando `MathF.Max(tgtZ, topo.SteerZ)` apenas quando `topo?.PermissibleStepAhead == true`.
- `src/CsBotManager/PositioningV4/CsBotManagerPlugin.PositioningV4.cs` (`31626` bytes, SHA-256 `1b7bf6c7ee59b378d141ecb271a2909d6461d3fb2ff3cb14502c60306367fdbe`): captura e passagem de `nearestTeammateX/Y`.
- `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.cs` (`47642` bytes, SHA-256 `47ef74bee0a89c2be31c6ad982ee762b6c572ee8dbfb0c00cbdb8e90476e3065`): registro de `WAVE4_4_PORTAL_SUITE`.
- `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.Wave4_4Portals.cs` (`12687` bytes, SHA-256 `2801b57d5bf3ea6e6e63b3e2114baaca22ffedced0257cdccba0fa50ca2e9791`): `botB` de `W44_PORTAL_743_783` movido para `(887.3, 576.1, -189.5)`; `IsStopping = true` imediato no spawn do `blocker` e controle antes de `elapsed < 0.25f` em `W44_PORTAL_611_693` (liberando avanço para oeste após `1.35s`).
- `tests/CsBotManager.Tests/Wave4_4PortalClosureTests.cs` (`35373` bytes, SHA-256 `79d406b2d1eadad41e383b254f88c651d9d9d5a5b97e2686a58feac5db247e89`): `13` testes unitários (`Case1`–`Case9` + invariantes/fail-closed/cap 48 ticks).
- `tools/audit_wave4_4_match.py` (`15752` bytes, SHA-256 `03f65872021987680fb3600a3dee8f2bfb38419fbaf4347bd63c064bcc751690`): auditor determinístico da partida MR12.

---

## 6. Revisões Independentes (Regra 07)

| Rodada | Revisor | Veredito | Principais Achados / Ações |
|---|---|---|---|
| R1 | `Wave 4.4 Code Reviewer` (`research`, `pro`) | `BLOCKED` -> **`APPROVED`** | `7` achados (2 MEDIUM, 5 LOW) corrigidos e revalidados. |
| R2 | `Wave 4.4 Round 2 Reviewer` (`research`, `pro`) | `BLOCKED` -> **`APPROVED`** | `H1`, `M1`, `M2`, `M3`, `L1`–`L3` corrigidos (`ClearActiveRecovery`, `avoidDir2`, `traceAz >= az + 4.0f`, fallback `subProbe=2`, `tick > StartTick`, zero em holds). |
| R3 | `Wave 4.4 R3 Reviewer` (`research`, `pro`) | **`APPROVED`** | Validou `IsTeammateDirectlyAhead` e `ActiveRecoveryBestDistToTarget`; `0` bloqueadores. |
| R4 | `Wave 4.4 R4 Reviewer` (`research`, `pro`) | **`APPROVED`** | Validou `IsForwardBlockedOnStep`, `blockedForwardOverride` retrocompatível, `double.IsFinite` e `Case9`; `0` bloqueadores. |

Todos os subagentes foram encerrados (`0` subagentes ativos).

---

## 7. Build e Testes Unitários

- **Comando de build:** `dotnet build src/CsBotManager/CsBotManager.csproj -c Release --nologo -v minimal` -> **`0` erros**, `40` avisos pré-existentes.
- **Suíte xUnit direcionada (R4):** **`269/269 PASS`** (`100.00%`, `0` falhas, `0` ignorados).
- **`Wave4_4PortalClosureTests` (build final R5):** **`13/13 PASS`** (`100.00%`, duração `1s`).
- **Validação sintática Python:** `python -m py_compile tools/audit_wave4_4_match.py` -> `PY_COMPILE_OK`.
- **Nota honesta:** o diretório `tools/tests` referenciado inicialmente não existe no repositório; os scripts `test_*.py` estão distribuídos em subdiretórios específicos de `tools/` (MLMOVE/Phase2/Phase3A/retrain).

---

## 8. Evolução Controlada de `WAVE4_4_PORTAL_SUITE` (R1 -> R5)

Natureza do dado: `CONTROLLED_SERVER_SCENARIO`.

| Execução | DLL / Alteração | `611->693` | `960->962` | `743->783` | Total |
|---|---|---|---|---|---:|
| R1 (`wave4_4_portal_suite_report.json`) | Primeira rodada | `FAIL` (`recN=NONE` em `Z=-25.9`) | `FAIL` (travado em `(-0.995, 0.102)`) | `FAIL` (early-cancel `18u` + `botB` colidindo) | `0/3` |
| R2 (`wave4_4_portal_suite_r2_report.json`) | Sub-probes + `ClearActiveRecovery` + `botB` | `FAIL` (`maxDz=0.2`, bloqueio `< 44u`) | **`PASS`** (`CROSSING_CONFIRMED`) | **`PASS`** (`CROSSING_CONFIRMED`) | `2/3` |
| R3 (`wave4_4_portal_suite_r3_report.json`) | `IsTeammateDirectlyAhead` + `BestDistToTarget` | `FAIL` (`maxDz=0.2`, slide `velY=-87`) | **`PASS`** (`CROSSING_CONFIRMED`) | **`PASS`** (`CROSSING_CONFIRMED`) | `2/3` |
| R4 (`wave4_4_portal_suite_r4_report.json`) | `IsForwardBlockedOnStep` + `stepRefZ` | `FAIL` (`maxDz=53.2`, `blocker` em `-968`) | **`PASS`** (`CROSSING_CONFIRMED`) | **`PASS`** (`CROSSING_CONFIRMED`) | `2/3` |
| **R5 (`wave4_4_portal_suite_r5_report.json`)** | Fix do drift do `blocker` no harness | **`PASS`** (`moved=81.0u`, `maxDz=62.2`, `unrecDelta=0`) | **`PASS`** (`curArea=962`, `sawRec=True`, `unrecDelta=0`) | **`PASS`** (`moved=51.3u`, `sawRec=True`, `unrecDelta=0`) | **`3/3`** |

Detalhes finais R5:
- `W44_PORTAL_611_693`: `pos=(-962.1, 549.9, -57.9)`, `crossed=True`, `noSkyLoop=True`, `unrecDelta=0`.
- `W44_PORTAL_960_962`: `pos=(739.2, -1152.4, -257.6)`, `navIdx=0->1`, `curArea=962`, `maxDz=1.6`, `sawRec=True`, `unrecDelta=0`.
- `W44_PORTAL_743_783`: `pos=(1109.9, 252.3, -238.8)`, `navIdx=0->1`, `moved=51.3u`, `maxDz=0.0`, `sawRec=True`, `unrecDelta=0`.

---

## 9. Suítes de Regressão Controladas

| Suíte | Flags V4 | Resultado | Evidência Bruta |
|---|---|---:|---|
| `WAVE4_3_NAVIGATION_SUITE` (R2) | ON | **`6/6 PASS`** (`100.00%`) | `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/wave4_3_navigation_suite_r2_report.json` |
| `FUNCTIONAL_GAPS` (R2) | ON | **`24/24 PASS`** (`100.00%`, incl. `D6`) | `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/functional_gaps_r2_report.json` |
| `WAVE4_FLASH_SUITE` (R2) | OFF | `3/4 PASS` (`75.00%`) | `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/wave4_flash_suite_r2_report.json` |
| `WAVE4_FLASH_SUITE` (R3) | OFF | `3/4 PASS` (`75.00%`) | `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/wave4_flash_suite_r3_report.json` |

Detalhe `WAVE4_FLASH_SUITE` R3:
- `W4F1_CtRetakeFlash_ExposedOpenLos_Rejected`: **`PASS`** (`rej=FLASH_THROWER_EXPOSED_OPEN_LOS`).
- `W4F2_CtRetakeFlash_FromCoverBehindWall_ApprovedAndSafe`: **`PASS`** (`threw=True`, `det=True`, `yawDelta=174.1°`, `afSteps=104`, `throwerBlind=0.24s`, `nonThrowerBlinded=0`, `pfn=False`).
- `W4F3_CtRetakeFlash_EnemyVisiblePreemption_CombatsInsteadOfBlind`: **`PASS`** (`rej=COMBAT_INTERRUPTION:EnemyVisibleBeforeThrow`).
- `W4F4_TrExecuteUtility_HeAndMolotovToEnemyHolds`: **`FAIL` (setup do harness)** — `HE_REJECTED(OBJECTIVE_LOCK:BombObjective:C4Carrier) | MOL_REJECTED(OBJECTIVE_LOCK:BombObjective:C4Carrier)`. Causa comprovada em `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.Wave4ContextualFlash.cs`: `var actor = trs[0];` selecionou o portador da C4, que é corretamente protegido pelo lock de objetivo em produção. Não foi alterado nesta onda para manter o escopo estrito em `MOV-01`.

---

## 10. Partida Competitiva MR12 Real — Encerramento e Placar

Natureza do dado: `REAL` (partida não-scriptada, `de_mirage`, `10` bots, `64 Hz`, MLMOVE ON, PositioningV4 CT+TR ON, economia real).

- **Comando reproduzível:** `python tools/run_mr12_match.py --out-dir reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/match_mr12 --max-wait-sec 2700`
- **ID da sessão:** `match_20261227_201658`
- **Placar final:** **`CT 6 x 13 TR`** (`19` rounds oficiais reportados em `match_completed.flag` e `debug_match_20261227_171703.md`; nota: o runner exibiu progresso transiente `official_rounds=21` antes do flush final reconciliar `rounds=19` no flag autoritativo).
- **Encerramento:** `terminated_naturally = True`, `termination_signal = MATCH_COMPLETED_FLAG`, `match_completed_flag_present = True`, `elapsed_sec = 1446.82s`, `second_match_started = False`, `running_dedicated_after_stop = 0`.
- **Artefatos coletados:** `33` arquivos em `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/match_mr12/`.

---

## 11. Auditoria dos Portais na Partida MR12 Real (W4.4 e Regressão W4.3)

Fonte bruta: `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/wave4_4_match_audit.json` (gerado por `tools/audit_wave4_4_match.py`).

| Portal | Escopo | Visitas `(round,slot)` | Cruzamentos OK `(N/D)` | Recuperados OK | Esgotados | `maxDz` | Status Individual |
|---|---|---:|---:|---:|---:|---:|---|
| **`611->693`** | `W44_AND_W43` | `6` | **`6/6` (`100.00%`)** | `1` | **`0`** | `62.1` | **`CLOSED_IN_MR12`** |
| **`960->962`** | `W44` | `24` | `20/24` (`83.33%`) | `2` | **`2`** | `58.6` | **`PARTIAL_RESIDUAL`** |
| **`743->783`** | `W44` | `13` | **`13/13` (`100.00%`)** | `0` | **`0`** | `0.0` | **`CLOSED_IN_MR12`** |
| `389->504` | `W43` | `12` | `11/12` (`91.67%`) | `0` | **`1`** | `0.0` | `RESIDUAL_IN_FINAL_APPROACH_V3` |
| `541->540` | `W43` | `12` | `12/12` (`100.00%`) | `0` | `0` | `64.0` | `OK` |
| `1216->1133` | `W43` | `15` | `13/15` (`86.67%`) | `0` | `0` | `57.4` | `OK` |
| `757->981` | `W43` | `24` | `24/24` (`100.00%`) | `0` | `0` | `1.1` | `OK` |

Recuperações reais observadas com sub-probes (`sub_probe_observations_count = 12`):
- `R06 s8` (`960->962`): travado em `(750.1, -1146.8, -258.2)` -> `TANGENTIAL_OBSTACLE_BYPASS_P1:area_960` desengatou para `(743.9, -1135.7)` -> `(736.7, -1120.2)` -> cruzou `962->1068`.
- `R14 s2` (`960->962`): travado em `(750.0, -1146.8, -258.2)` -> `CURRENT_CORRIDOR_SAFE_CENTER_P1:area_960` desengatou para `(752.6, -1140.8)` -> `(756.8, -1129.0)` -> cruzou `962->1068`.

---

## 12. Análise Forense dos 4 Esgotamentos Residuais na MR12

| Round / Slot | Fase | Portal | Posição Final | Evidência no Trace |
|---|---|---|---|---|
| `R07 s1` | `OPENING_TRANSIT` | `960->962` | `(750.1, -1146.8, -258.2)` | `TANGENTIAL_OBSTACLE_BYPASS:area_962` empurrou `[-0.967, -0.255]` por 40 ticks sem progresso; `_P1` não foi selecionado neste caso. |
| `R12 s1` | `OPENING_TRANSIT` | `960->962` | `(750.1, -1146.8, -258.2)` | `TANGENTIAL_OBSTACLE_BYPASS:area_962` -> `CURRENT_CORRIDOR_SAFE_CENTER_P1:area_960` (`[0.378, 0.926]`) também permaneceu em `vel=[0,0,0]` (indício de bloqueio simultâneo atrás/lado). |
| `R08 s10` | `FINAL_APPROACH_V3` | `389->504` | `(-690.5, 546.1, -82.1)` | `TANGENTIAL_OBSTACLE_BYPASS:area_389` (`Y=579`) -> `_P1` (`Y=551.6`), preso em `X=-690.5`. |
| `R13 s7` | `OPENING_TRANSIT` | `510->573` | `(828.8, 551.9, -250.3)` | `NEXT_CORRIDOR_LOOKAHEAD:area_573` deslizou em `X` (`832.6 -> 811.4 -> 828.8`) mantendo `Y=551.9`. |

Resumo TR V4 (`positioning_v4_full_route_summary.json`): `plans_committed = 19`, `plans_completed = 5`, `plans_cancelled = 14` (`ENEMY_VISIBLE_INTERRUPTION = 10`, `V4_RECOVERY_BUDGET_EXHAUSTED = 4`), `concurrent_authority_ticks = 0`, `handoffs_v4_to_v3_approved = 6`, `knife_at_risk_violations = 0`, `simultaneous_choke_violations = 0`, `trace_overflow_count = 0`, `trace_write_errors = 0`, `active_leases_remaining = 0`, `active_corridor_tokens_remaining = 0`.

---

## 13. CT V4, Autoridade de Arma e Utilitárias na MR12

- **CT V4 (`positioning_v4_ct_full_team_summary.json`):** `initial_5_of_5_commits = 15`, `plans_committed = 15`, `plans_completed = 12` (`9` full-team + `3` degradados), `plans_cancelled = 3` (`DEGRADED_COVERAGE_UNSAFE_COMBAT_PREEMPTION = 2`, `DEGRADED_COVERAGE_UNSAFE_MEMBER_INVALID_PERSISTENT = 1`), `concurrent_authority_ticks = 0`, `ownership_gap_ticks_total = 0`, `dual_owner_ticks_total = 0`, `knife_at_risk_violations = 0`, `duplicate_destination_violations = 0`, `egress_failures = 0`, `active_leases_remaining = 0`.
- **Autoridade de arma (`weapon_authority_audit_20261227_204052.json`):** `read_only_queries_total = 75985`, `write_attempts_authorized = 3871`, `write_attempts_suppressed = 0`, `combat_emergencies_authorized = 0`.
- **Utilitárias e FlashSafety:**
  - `utility_throw_audit_20261227_204052.json`: `total_requested = 143`, `total_started = 49`, `total_rejected_precondition = 94`, `total_confirmed_by_event_grenade_thrown = 48`, `total_cancelled_by_damage = 1`, `stuck_replay_detected_count = 0`, `physical_inconsistency_count = 0`, `max_origin_drift_units = 0.06`, `active_slot_count = 0`.
  - `utility_lifecycle_audit_20261227_204052.json`: `total_reservations = 106`, `total_released = 48`, `total_detonated = 45`, `total_cancelled = 58`, `active_effects_count = 0`.
  - `FlashSafety`: `evaluations_total = 6`, `approved_total = 0`, `blocked_total = 6` (`FLASH_SELF_BLIND_RISK = 5`, `FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE = 1`), `false_negatives_total = 0`.
  - Observação de telemetria (`Regra 03`): `flash_contextual_records_count = 0` e `he_contextual_evaluations_count = 0` na chave consultada pelo auditor; `grenade_detonation_events` retornou `None` na chave legada.

---

## 14. MLMOVE ONNX e Latência de Servidor

- **MLMOVE (`mlmove_latency_audit.json` e `mlmove_audit_on_20261227_204052.json`):**
  - `total_onnx_inferences = 22762`, `valid_outputs_count = 22762` (`100.00%`), `input_nan_or_inf_count = 0`, `output_nan_or_inf_count = 0`, `observed_inference_hz = 16`, `spikes_over_10ms_total = 0`.
  - `mean = 2.840ms`, `P50 = 2.806ms`, `P95 = 3.073ms`, `P99 = 3.290ms`, `max = 4.376ms`.
  - Modelo protegido `mlmove_de_mirage.onnx` SHA-256 `6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522`.
- **Servidor dedicado (`server_tick_latency_audit.json`):**
  - `total_ticks_measured = 91076`, `observed_wall_session_s = 1427.08s`, `effective_tickrate_hz = 63.82 Hz`, `active_bots_avg = 6.89`.
  - `tick_wall_delta_ms`: `P50 = 15.6391ms`, `P95 = 18.1813ms`, `P99 = 20.2479ms`, `max = 547.0589ms`.
  - CPU: `cpu_cores_equivalent = 0.742`, `cpu_total_host_pct = 3.71%`; GC: `gen0 = 4808`, `gen1 = 561`, `gen2 = 17`, `managed_heap_avg_mb = 41.09`, `managed_heap_peak_mb = 63.11`.
- **Componentes (`csbot_component_latency_audit.json`):**
  - `OnTick_Total`: `P50 = 3.6253ms`, `P95 = 7.4998ms`, `P99 = 8.4893ms`.
  - `MovementArbitrator_ResolveAndApply`: `P50 = 0.9404ms`, `P95 = 1.6768ms`, `P99 = 2.1249ms`.
  - `PositioningV4_TR`: `P50 = 0.0004ms`, `P95 = 0.4174ms`, `P99 = 0.4893ms`.
  - `PositioningV4_CT`: `P50 = 0.0002ms`, `P95 = 0.8153ms`, `P99 = 0.9648ms`.
  - `MicroMoveEngine_OnTick`: `P50 = 0.0430ms`, `P95 = 3.5948ms`, `P99 = 3.8985ms`.
  - `BotLocomotionDriver_Total`: `P50 = 2.2638ms`, `P95 = 6.3314ms`, `P99 = 7.3712ms`.

---

## 15. Rotação JSONL e Saúde de Logs

- **JSONLs rotacionados da sessão `match_20261227_201658`:** `9` arquivos, `all_no_bom = True`, `all_valid_json = True` (`0` linhas JSON inválidas).
- **5 JSONLs legados preservados (`legacy_files_intact_count`):** **`5/5` (`100.00%`)** — `diagnostic_replay_events.jsonl`, `opening_assignment_lifecycle.jsonl`, `positioning_one_bot_canary.jsonl`, `positioning_v3_ct_single_authority.jsonl`, `shadow_route_suggestions.jsonl` idênticos em tamanho e SHA-256 ao baseline.
- **Exceções de runtime (`server_stdout.log` / `server_stderr.log`):** **`0`** ocorrências de exceções não tratadas ou crashes.

---

## 16. Tabela de Hashes SHA-256 Completos dos Artefatos

| Artefato (caminho relativo ao repositório) | Tamanho (bytes) | SHA-256 (64 hex) |
|---|---:|---|
| `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` | `5438976` | `72ad5806addd5eeb70dcd89705569b7985bdb8c92441b015258d09840d41c10f` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/backup_rule06/CsBotManager.dll.wave4_3.bak` | `5417984` | `c17f16a2d093d07dc97ff73d43c19b2127e768b06a670de982608af58bb5aeeb` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/baseline_manifest.json` | `9086` | `70e92a067426e70f63ac6e4a54a16143e8a7a2115b9ab8ce8b88445a016b697a` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/wave4_4_portal_suite_report.json` | `8038` | `7ed2f3fbc3b6b66bd10becf78af162b7d0660c994477eaf0c62bab9667222154` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/wave4_4_portal_suite_r2_report.json` | `7795` | `96dada7cfdecf1f10aff5e9da650a6b5baa1d734443a13653948e82bc1cd61bc` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/wave4_4_portal_suite_r3_report.json` | `7792` | `1118c6fef9ab364ac25a16e68179330770e9060d35099363dcbd3bc99f064419` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/wave4_4_portal_suite_r4_report.json` | `7809` | `4c20810774145f5f670a95f1f82240e6871e63e2ec9341bc7bb0daf0bcbd28bf` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/wave4_4_portal_suite_r5_report.json` | `7664` | `f50663aaa6e836db9fe170497e918805e26c9405c4e4c440d10f1c773155ea0f` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/wave4_3_navigation_suite_r2_report.json` | `11705` | `b7681a1d8b488949defed681cad17f125da9e6f473d8f485cfeae88a6437a3fd` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/wave4_flash_suite_r2_report.json` | `13748` | `3a9ebb9f926a9c86d0ea7010da62e3c1bc341f75745fe1b337894741aa722c37` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/wave4_flash_suite_r3_report.json` | `13754` | `a0e54fff29d00134638db50889ba743101aa471b052b23c58071dc7d7ec67f09` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/functional_gaps_report.json` | `73087` | `8834cfaae045b435f915038e8c33e8f4d9425365fae5d8a11f5eea355dfde10f` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/functional_gaps_r2_report.json` | `73063` | `8983fd8db57f91c2e1417aa9c92bce53c39065e5c2b8da615b5b774db590997e` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/wave4_4_match_audit.json` | `25618` | `6a80fabd0f0970402282580fb653b41a5ffb9300c503d53d3260380bc73f8b07` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/match_mr12/runner_termination_report.json` | `1445` | `252b92d263b327975c6c58dd77b62af1b1295982fcfe60b5b577b634f8cc3dbc` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/match_mr12/positioning_v4_full_route_summary.json` | `1090` | `8a1f0d72d3be9d3b608384f8cc01787aad10c5c7595a4a8561790c953f9c673d` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/match_mr12/positioning_v4_ct_full_team_summary.json` | `2811` | `c55d1966d9878a07b2b55f5416789be46e4202341caf46cf3aead1d560959e2c` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/match_mr12/positioning_v4_tick_trace_match_20261227_201658.jsonl` | `6200837` | `282115aecc8683d526616eec0005a4c8395a6d86b81976b1c28891d6f1ead94e` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/match_mr12/mlmove_audit_on_20261227_204052.json` | `4923` | `4de7081533a9b04c311b09a97dfcbc2703763ee798972f0cc324ba09ec7f87f1` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/match_mr12/server_tick_latency_audit.json` | `30445` | `d46698b51442778288788f8f199ea88ad1c37d6f8662aac2b47143f2583298e4` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/match_mr12/csbot_component_latency_audit.json` | `5972` | `71e94ab66d4c5172b31c747825031658a5527335650ce2359fa2bd5af8046ea3` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/match_mr12/mlmove_latency_audit.json` | `1258` | `804616657905f744f293db523822725534d994b565240e1b68e2e5965e7d2a81` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/match_mr12/debug_match_20261227_171703.md` | `1082343` | `dcdbc60e69e43a04a9d34f668efa2ae547924aed6f57d1a19ac2cc7175adeb69` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/match_mr12/utility_throw_audit_20261227_204052.json` | `103818` | `7df7d467cee79571a2cfc318039f0dd1224623231f31ca970a06744b27739bf8` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/match_mr12/utility_lifecycle_audit_20261227_204052.json` | `289` | `824a4af2dc9b99e7927e18645c4d90abc6a13de1ccabd215347e04a592b92790` |
| `reports/melhorias_pro/melhoria_pro_v3/wave4_4_portal_closure/match_mr12/weapon_authority_audit_20261227_204052.json` | `586` | `bf5ded302eb588ead9712c1692aae08f806aef720b1e8ee148516b0f27aaac0a` |
| `src/CsBotManager/PositioningV4/PositioningV4CorridorSteeringController.cs` | `28093` | `eae01550da4820c375c016f2a046cfc2f00ab91ad6cfebaf69305b46329802c2` |
| `src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs` | `71051` | `dd7d324abbbf7f63c5d519f832e912b2358c29900e5b08142615d78d7cd1cb1b` |
| `src/CsBotManager/PositioningV4/CsBotManagerPlugin.PositioningV4.cs` | `31626` | `1b7bf6c7ee59b378d141ecb271a2909d6461d3fb2ff3cb14502c60306367fdbe` |
| `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.cs` | `47642` | `47ef74bee0a89c2be31c6ad982ee762b6c572ee8dbfb0c00cbdb8e90476e3065` |
| `src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.Wave4_4Portals.cs` | `12687` | `2801b57d5bf3ea6e6e63b3e2114baaca22ffedced0257cdccba0fa50ca2e9791` |
| `tests/CsBotManager.Tests/Wave4_4PortalClosureTests.cs` | `35373` | `79d406b2d1eadad41e383b254f88c651d9d9d5a5b97e2686a58feac5db247e89` |
| `tools/audit_wave4_4_match.py` | `15752` | `03f65872021987680fb3600a3dee8f2bfb38419fbaf4347bd63c064bcc751690` |

---

## 17. Residuais e Backlog Preservado para Onda 5

- **Residuais `MOV-01` da Onda 4.4:**
  - `960->962` (`R07 s1` e `R12 s1` em `(750.1, -1146.8, -258.2)` — avaliar por que `R07 s1` não disparou `_P1` e como desengatar quando bloqueado simultaneamente por parede e aliado).
  - `389->504` (`R08 s10` em `FINAL_APPROACH_V3`, `(-690.5, 546.1, -82.1)`).
  - `510->573` (`R13 s7` em `OPENING_TRANSIT`, `(828.8, 551.9, -250.3)`).
- **Harness `WAVE4_FLASH_SUITE` (`W4F4`):** filtrar portador não-C4 (`!BotLocomotionDriver.HasC4(b)`) em `UtilityCoordinationScenarioRunner.Wave4ContextualFlash.cs`.
- **Backlog estrutural Onda 5 (não iniciado):** `AUTH-04`, `MAP-02`, `MAP-03`, `MAP-04`, `MAP-05`, `MAP-06`, `MAP-07`, `ARQ-01`, `ARQ-02`, `ARQ-03`, `MOD-01`, `MOD-02`, `MOD-03`, `PERF-09`.

---

## 18. Veredito Final e Bloqueio de Avanço Automático (Regra 08)

- **Veredito da Onda 4.4:** **`WAVE4_4_PARTIAL`**
- **Classificação de revisão:** **`AGENT_REVIEWED`**
- **Homologação humana:** **`APPROVED_BY_USER = FALSE`** (`HUMAN_HOMOLOGATED = NENHUM`)
- **Justificativa:** `611->693` (`6/6` MR12, `0` esgotados) e `743->783` (`13/13` MR12, `0` esgotados) foram fechados em cenário controlado e em partida MR12 real; `WAVE4_4_PORTAL_SUITE` fechou `3/3`, `WAVE4_3_NAVIGATION_SUITE` `6/6`, `FUNCTIONAL_GAPS` `24/24`, `Wave4_4PortalClosureTests` `13/13`, `MLMOVE 22762/22762` (`0` NaN/Inf), `0` exceções e `18/18` artefatos protegidos intactos. O veredito é mantido honestamente como `WAVE4_4_PARTIAL` pelos `4` esgotamentos residuais na MR12 (`2` em `960->962`, `1` em `389->504`, `1` em `510->573`) e pelo `W4F4` (`trs[0]` C4 carrier) no harness de `WAVE4_FLASH_SUITE`.
- **Regra 08:** Nenhuma fase adicional (Onda 4.5 ou Onda 5) será iniciada automaticamente. Aguarda autorização explícita do usuário humano.
