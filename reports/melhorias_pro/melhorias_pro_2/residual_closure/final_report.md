# Relatório Técnico Consolidado — Fechamento dos Dois Bloqueios Residuais (MelhoriasPro2)

**Schema:** `csbot.melhorias_pro_2.residual_closure.v1`  
**Selos:** `AGENT_REVIEWED` · `SCRIPT_CAPTURED` · `AUTOMATED_CHECK_PASS` (`human_approval_verified = false`)  
**DLL Baseline:** `1aea19a3921bca5de9503c6ada253965ec253d774b529d620f02203eb244277e`  
**DLL Final:** `7e91ab0a0311ed4c89f654af10c60038c951363b631d1d193108b46cfa98242f`  
**Lineups Baseline:** `ed6ed3e2588f0760fb05bc0d0bd139ea4a75ca8e944fb344c92e5bba84216b7f`  
**Lineups Final:** `36304c43fcb11d972b6492d552235f219698c3dab7b88f1427379cd16bc9cd52`  
**Partida Competitiva Oficial (`de_mirage`):** `10` rounds completos (`CT 2 x 8 TR`, `2` transições `GameCommencing` excluídas)  
**Veredito Final:** **`MELHORIASPRO2_READY_FOR_INTEGRATION`**

> Gerado deterministicamente por `tools/reconcile_residual_closure.py` a partir dos artefatos brutos de `reports/melhorias_pro/melhorias_pro_2/residual_closure/`. Nenhuma homologação humana é reivindicada.

---

## 1. Status das Duas Receitas

| Receita | Veredito Final | Justificativa Objetiva |
| :--- | :---: | :--- |
| `tr_a_entry_flash_over_ramp` | **`DISABLED_WITH_HONEST_FALLBACK`** | Partida anterior: `utask_3_15` cegou `1` aliado por `1.60s` (`>= 0.75s`). Todos os `6/6` candidatos voltados para Oeste (`F1–F3`) no probe físico foram legitimamente bloqueados por `FlashSafetyPolicy` (`FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE` sem RayTrace). Mantida desativada (`enabled=false`). |
| `tr_b_market_smoke_from_apps` | **`REAL_VALIDATED`** | Stand-spot deslocado `-24u X` para `(-2104, -544, -164)` (`origin_tolerance_units: 120.0`, mais estrito que `160.0`), criando margem de `22u` a oeste do cliff (`-2066`). Gate A `2/2 PASS` (`153u/155u`), Gate B probe `2/2 PASS` (`120.4u/148.6u`) e `MELHORIASPRO2_SCENARIOS` `Left/Right` `2/2 PASS` (`109u/95u`, `segDist=28u/27u`, mesmo com `delta X=+14.2u`!). |

---

## 2. Resultados Gate A / Gate B

### Bloco 2 — Smoke TR B (`tr_b_market_smoke_from_apps`, Candidato `S2`)

| Cenário | Status | Release Delta `[x,y,z]` | Landing `[x,y,z]` | Efeito Tático |
| :--- | :---: | :--- | :--- | :--- |
| `RC_S2_Minus24X_A1` | `PASS` | `[4.65, -13.23, -3.97]` | `[-1911.4, -693.8, -95.9]` | `withinRadius=True(err2D=153u/280u,dz=72u), blocksSightline=True(segDist=80u)` |
| `RC_S2_Minus24X_A2` | `PASS` | `[7.42, -12.1, -3.97]` | `[-1915.1, -691, -108.9]` | `withinRadius=True(err2D=155u/280u,dz=59u), blocksSightline=True(segDist=83u)` |
| `RC_S2_GateB_East` | `PASS` | `[13.93, 1.07, -3.97]` | `[-1883.3, -677.2, -166]` | `withinRadius=True(err2D=120u/280u,dz=2u), blocksSightline=True(segDist=50u)` |
| `RC_S2_GateB_WithAlly` | `PASS` | `[-14.03, -3.31, -3.97]` | `[-1908.7, -689.3, -121.8]` | `withinRadius=True(err2D=149u/280u,dz=46u), blocksSightline=True(segDist=77u)` |
| `T02_MarketSmoke_Front` | `FAIL` | `None` | `None` | `` |
| `T02_MarketSmoke_Left` | `PASS` | `[14.2, -0.88, -3.97]` | `[-1859.1, -692.4, -148.9]` | `withinRadius=True(err2D=109u/280u,dz=19u), blocksSightline=True(segDist=28u)` |
| `T02_MarketSmoke_Right` | `PASS` | `[-12.77, -5.77, -3.97]` | `[-1861.7, -664, -166]` | `withinRadius=True(err2D=95u/280u,dz=2u), blocksSightline=True(segDist=27u)` |

### Bloco 1 — Flash TR A (`tr_a_entry_flash_over_ramp`, Avaliação `FlashSafetyPolicy`)

| Cenário | Status | Resultado |
| :--- | :---: | :--- |
| `RC_F0_Original_Diag` | `FAIL` | `stage=Cancelled thrown=False det=False eff=False blind=0(0.00s) detail=` |
| `RC_F1_West_A1` | `FAIL` | `PolicyRejected:FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE` |
| `RC_F1_West_A2` | `FAIL` | `PolicyRejected:FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE` |
| `RC_F2_West_A1` | `FAIL` | `PolicyRejected:FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE` |
| `RC_F2_West_A2` | `FAIL` | `PolicyRejected:FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE` |
| `RC_F3_West_A1` | `FAIL` | `PolicyRejected:FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE` |
| `RC_F3_West_A2` | `FAIL` | `PolicyRejected:FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE` |

---

## 3. Testes Unitários e Cenários Controlados

- **Build Release (`src/CsBotManager/CsBotManager.csproj`):** `0` erros.
- **Testes Unitários Direcionados** (`MelhoriasPro2Block*`, `DeterministicUtilityThrowTests`, `PostPlantMolotovAndBackoffTests`, `FlashSafety*`, `UtilityLineup*`): **`55/55 PASS`** (`0` falhas).
- **Suíte Global (referência baseline inalterada fora de `UtilityCoordinationScenarioRunner`):** `2158/2168 PASS` (`0` regressões novas).
- **`FUNCTIONAL_GAPS` (`REAL_SERVER_SCRIPTED_SETUP`):** **`24/24` PASS** (`X3` validou `DISABLED_WITH_HONEST_FALLBACK`: recusa limpa da flash desativada, `0` aliados cegados, `TrExecuteSyncEvaluator` liberando Entry/Trader sem bloqueio indefinido).
- **`MELHORIASPRO2_SCENARIOS` (`CONTROLLED_SERVER_SCENARIO`):** **`12/13` PASS** (`T02_MarketSmoke_Left` e `T02_MarketSmoke_Right` aprovados com `segDist=28u/27u`; `T02_MarketSmoke_Front` sofreu `NavigationTimeout(dist2D=114u)` a partir de `(-2104, -430)` sem bounce nem colisão).

---

## 4. Evidências da Partida Competitiva Real (`10` Rounds · `REAL`)

- **Placar Oficial:** `CT 2 x 8 TR`.
- **Arremessos por Tipo/Lado:** `{'TR:smoke': 12, 'TR:molotov': 5, 'CT:smoke': 6}` (total `23/24`, detonações `21`, `UNATTRIBUTED=1`, efeitos táticos `19`).
- **Arremessos por Lineup:** `{'tr_a_ct_smoke_from_ramp_staging': 8, 'tr_b_market_smoke_from_apps': 4, 'contextual': 6, 'ct_a_caverna_smoke_from_site': 4, 'ct_b_apps_smoke_from_van': 1}`.
- **Execuções de `tr_a_entry_flash_over_ramp` (desativada):** **`0`** (comprovando ausência de execução orgânica).
- **Segurança de Flash / Física:** `allies_blinded = 0`, `max_ally_blind = 0.00s` (`< 0.75s` ✅), `stuck_replays = 0`, `physical_inconsistencies = 0`, `max_origin_drift = 0.0`.
- **Continuidade Pós-Arremesso:** `{'INSUFFICIENT_OBSERVATION': 1, 'MOVEMENT_OBSERVED': 15, 'GEOMETRY_BLOCK': 2, 'LEGITIMATE_HOLD': 5}`.
- **PositioningV4:** CT `10` committed / `3` completed / `0` concurrent; TR `10` committed / `4` completed / `0` concurrent; Tracks `mov=70/70`, `arr=52`, `face=49`, `held=45`.
- **MLMOVE ONNX:** `14799/14799` inferências válidas (`0` NaN/Inf).
- **Economia, Duelos, Reatribuições e Áudio CT:** `20` snapshots / `$45400` utilitárias / `1` downgrades; `102` duelos (`765` tiros, `322` únicos com dano, counter-strafe `13/21`); reatribuições `2/24`; defesa auditiva CT `69` avaliações (`hidden=False`, stages `{'Applied': 5, 'Accepted': 1, 'Rejected': 4}`).

---

## 5. Critérios de Aprovação

| Critério | Status |
| :--- | :---: |
| `zero_allies_blinded_ge_075s` | `PASS` |
| `zero_stuck_replays` | `PASS` |
| `zero_physical_inconsistencies` | `PASS` |
| `zero_origin_drift` | `PASS` |
| `immutable_protected_5_of_5` | `PASS` |
| `dll_and_lineups_parity` | `PASS` |
| `zero_new_unit_regressions` | `PASS` |
| `functional_gaps_24_of_24` | `PASS` |
| `positioning_v4_operational` | `PASS` |
| `mlmove_operational_no_nan` | `PASS` |
| `disabled_flash_zero_executions` | `PASS` |
| `official_rounds_ge_8` | `PASS` |

---

## 6. Hashes SHA-256 (64 hex)

| Artefato | Local | Bytes | SHA-256 |
| :--- | :---: | ---: | :--- |
| `BotController.dll` | `server` | 2197504 | `c957e7cdec12a0e8ee20cb45c18bd1f16d2dfeebf5b5f2324a3adbfabb314756` |
| `BotControllerApi.dll` | `server` | 9216 | `d0fe3c696654de54c4bb31341cf7e02c6414108e97295ed99e9663fc653f7849` |
| `BotControllerImpl.dll` | `server` | 27136 | `3e5cea0532c30b416bb23626b111b22ffdbf63ed251decf7bc91c5705b83b1e2` |
| `mlmove_de_mirage.onnx` | `server` | 22004817 | `6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522` |
| `de_mirage_lineups.json` | `server` | 7775 | `36304c43fcb11d972b6492d552235f219698c3dab7b88f1427379cd16bc9cd52` |
| `cs2_flash_ballistics.json` | `server` | 427 | `155702d6988a98e7e80c8be085025cbbfc1ea7751cb76e334451e0b58727f879` |
| `de_mirage_lineups.json` | `server` | 7775 | `36304c43fcb11d972b6492d552235f219698c3dab7b88f1427379cd16bc9cd52` |
| `CsBotManager.dll` | `server` | 4491264 | `7e91ab0a0311ed4c89f654af10c60038c951363b631d1d193108b46cfa98242f` |
| `CsBotManager.dll` | `workspace-release` | 4491264 | `7e91ab0a0311ed4c89f654af10c60038c951363b631d1d193108b46cfa98242f` |

---

## 7. Artefatos Brutos Reconciliados

| ID | Caminho Relativo | Bytes | Natureza | Fórmula / Resumo | SHA-256 |
| :--- | :--- | ---: | :---: | :--- | :--- |
| `EV-RULE06` | `reports/melhorias_pro/melhorias_pro_2/residual_closure/rule06_authorization_lineups.json` | 1979 | `REAL` | `autorizacao formal Regra 06 com backups e SHA-256 anterior` | `94646b571e21a023977b8487c7dfad5e6fa312f35e89dd728650cd34c5af1922` |
| `EV-PROBE` | `reports/melhorias_pro/melhorias_pro_2/residual_closure/calibration/residual_closure_probe_result.json` | 56872 | `SIMULATED` | `passed/total = 10/21 (S2 Gate A 2/2 + Gate B 2/2; F1-F3 6/6 PolicyRejected)` | `1345f18f3bd4aa3545db2d9392250b499c7325d9f046cd3861bb3a48cc8541ed` |
| `EV-FG` | `reports/melhorias_pro/melhorias_pro_2/residual_closure/scenarios/functional_gaps_residual.json` | 73142 | `SIMULATED` | `passed/total = 24/24` | `1cfd2b5bfe2aa1f80389582135e0f07376f4b4bca2483bef0fba8ce4dc4dd7af` |
| `EV-MP2` | `reports/melhorias_pro/melhorias_pro_2/residual_closure/scenarios/melhoriaspro2_scenarios_residual.json` | 25468 | `SIMULATED` | `passed/total = 12/13 (T02 Left/Right PASS err=109u/95u)` | `3ebb8a8ac444c06e74a8bdeb97526fbe712bf247c60ae96a70d259a07b636c9a` |
| `EV-MATCH` | `reports/melhorias_pro/melhorias_pro_2/residual_closure/live_match/debug_match_20261220_124005.md` | 667552 | `REAL` | `rounds_oficiais_sem_warmup = 10/10 (CT 2 x 8 TR)` | `6425649d6b430020a46483281c620683b3c59c15f5032cc86eef7bf11b24c75a` |
| `EV-TASK` | `reports/melhorias_pro/melhorias_pro_2/residual_closure/live_match/utility_task_audit_20261220_155551.json` | 484704 | `REAL` | `throws=23/24, blind=0, max_blind=0.00s, disabled_flash_exec=0` | `3647c4a5e4f6df8264fe2db827831b3af151fb0af33c83ea3e9d12e731c4b381` |
| `EV-THROW` | `reports/melhorias_pro/melhorias_pro_2/residual_closure/live_match/utility_throw_audit_20261220_155551.json` | 60477 | `REAL` | `stuck=0, incons=0, drift=0.0` | `69d9a3a9a15cd26f9aa2522790731c3045021971e89bdc75d06b4db680139b51` |
| `EV-V4-AUTH` | `reports/melhorias_pro/melhorias_pro_2/residual_closure/live_match/positioning_v4_authority_audit_20261220_155551.json` | 402170 | `REAL` | `mov=70/70, arr=52, face=49, held=45` | `4acac3a8f7bdaae68447b5b26495f87ea6006683fbf01357b844959b32d1da74` |
| `EV-V4-CT` | `reports/melhorias_pro/melhorias_pro_2/residual_closure/live_match/positioning_v4_ct_full_team_summary.json` | 2503 | `REAL` | `ct_plans_committed=10, conc=0` | `3d75393a9111c6b07505912e1a06cbffbf89233e01e0babc02a172eabcf9da6d` |
| `EV-V4-TR` | `reports/melhorias_pro/melhorias_pro_2/residual_closure/live_match/positioning_v4_full_route_summary.json` | 794 | `REAL` | `tr_plans_committed=10, conc=0` | `329d8d82843e4b5d089edef400b2b56de5e35bd240f5973c0b30749427843675` |
| `EV-MLMOVE` | `reports/melhorias_pro/melhorias_pro_2/residual_closure/live_match/mlmove_audit_on_20261220_155551.json` | 4745 | `REAL` | `valid=14799/14799, nan_inf=0` | `a8aa11f2df5841cfe88d929d12b0fd022b17e2bed98032b96fc23c1796e73681` |
| `EV-ECO` | `reports/melhorias_pro/melhorias_pro_2/residual_closure/live_match/economy_audit_20261220_155551.json` | 27498 | `REAL` | `rounds=20, utilVal=$45400` | `de79f40083927fefa820b833dfb8711ec9cfc54cb5ae658f5d59dbab8a4f4407` |
| `EV-CT-AUDIO` | `reports/melhorias_pro/melhorias_pro_2/residual_closure/live_match/ct_audio_defense_audit_20261220_155551.json` | 57205 | `REAL` | `evals=69, hidden=False` | `e257b700b0ce8da3abe4c6a1aea3f5dedd0f895d3a3e085ebf057c527de70127` |
| `EV-DUEL` | `reports/melhorias_pro/melhorias_pro_2/residual_closure/live_match/duel_telemetry_20261220_155551.json` | 33353 | `REAL` | `finished_duels=102` | `6004bef4920851853627447647bb8e7ea8f4919c8755d3cdb8f010dad2ebfbca` |
| `EV-PERC` | `reports/melhorias_pro/melhorias_pro_2/residual_closure/live_match/perception_audit_20261220_155551.json` | 515 | `REAL` | `spotted_mismatches=0` | `0c05e36bcb1201853196ebbeb7d8da9e71eaecfecda6c205ec65c8d15dba0c60` |
| `EV-LIFECYCLE` | `reports/melhorias_pro/melhorias_pro_2/residual_closure/live_match/utility_lifecycle_audit_20261220_155551.json` | 288 | `REAL` | `released/reservations=23/86` | `b56f4b2693a0c6e7c7a8c708d7238b683fd4271a5c193faf538ec4c5f015a3dd` |
| `EV-EVENTS` | `reports/melhorias_pro/melhorias_pro_2/residual_closure/live_match/runtime_events_audit_20261220_154006.json` | 4008 | `REAL` | `eventos de runtime registrados na partida oficial` | `21d1ae4b52acad4713b7f3f5b75d0559ba6d3d9b5430243c70dc79ca1b412986` |
| `EV-HASHES` | `reports/melhorias_pro/melhorias_pro_2/residual_closure/live_match/protected_hashes_verified.json` | 2079 | `REAL` | `immutable=5/5, dll_parity=True, lineups_parity=True` | `0d54c52f6981eba57137e450ff39d7d6145e801868068c333d525b6fbd9be599` |

---

## 8. Limitações Restantes

1. `RayTrace` nativo indisponível no `BotController v0.7.1`; `FlashSafetyPolicy` permanece em fail-safe conservador e `tr_a_entry_flash_over_ramp` permanece desativada (`DISABLED_WITH_HONEST_FALLBACK`).
2. `T02_MarketSmoke_Front` (ponto inicial `(-2104, -430)`) sofreu timeout de navegação (`dist2D=114u`), embora `Gate B East`, `Gate B WithAlly`, `Left` e `Right` tenham convergido `4/4` sem colisão (`segDist=27–77u`).
3. Homologação humana presencial permanece pendente para a etapa final do roadmap mestre.

---

## 9. Veredito Final

**`MELHORIASPRO2_READY_FOR_INTEGRATION`** *(encerramento formal conforme Regra 08; nenhum avanço automático de fase).*
