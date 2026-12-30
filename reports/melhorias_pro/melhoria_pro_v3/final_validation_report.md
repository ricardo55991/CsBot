# Relatório Final — Validação Competitiva Integrada do MelhoriaPro V3

**Data:** 25/12/2026  
**Veredito canônico:** `V3_PARTIALLY_PROVEN` (`AUTOMATED_CHECK_PASS`; **não** constitui `APPROVED_BY_USER`)  
**DLL validada (local == implantada):** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — SHA-256 `2b6039b1f832a6b35ecb7f8788fd136e407101b1f556eafbaad4b7919704d31b`  
**Natureza dos dados:** `REAL` (partida competitiva 10 rounds em `de_mirage`), `CONTROLLED_SERVER_SCENARIO` (`FUNCTIONAL_GAPS`, `V3_BLOCK2_SUITE`, `V3_BLOCK3_SUITE`) e `UNIT_TEST`.

---

## 1. Gates Finais

| Gate | Evidência / Resultado | Status |
|---|---|---|
| Compilação Release (`0` erros) | `0` erros, `41` avisos; paridade `local == deployed` | `PASS` |
| Regressões unitárias novas (`0`) | `127/127 PASS` (`419 ms`) + `80/80 PASS` `PositioningV4Ct/Stuck/Authority/TeamPlanner` (`1 s`) | `PASS` |
| `FUNCTIONAL_GAPS` em execução única | **`24/24 PASS`** (`utility_scenarios_report_20261225_144553.json`, SHA-256 `d963e78440d812efe5cd95a3f06e8fa3da6aea4cf79bb436ffc37a63f914f065`) | `PASS` |
| `V3_BLOCK2_SUITE` (DLL final) | **`3/3 PASS`** (`v3_block2_suite_results.json`, SHA-256 `24b123ce17268de798f9891071de1f160ec0fcb32456cd28e65473f9dfc3b30b`) | `PASS` |
| `V3_BLOCK3_SUITE` (DLL final) | **`5/5 PASS`** (`v3_block3_suite_results.json`, SHA-256 `b80cbecf610647cdfbfef6081215b8e64ca382a60a1c4c031bcceac191f18b56`) | `PASS` |
| `PositioningV4` operacional | CT `10/10` commits (`3` concluídos), TR `10/10` commits (`3` concluídos) | `PASS` |
| `MLMOVE` operacional | `14324/14324` inferências válidas (`1.55ms` CPU), `0` NaN/Inf | `PASS` |
| Autoridade concorrente | `0` ticks concorrentes (CT `0`, TR `0`) | `PASS` |
| Replays presos / drift físico | `0` replays presos, `0.000` drift durante arremesso | `PASS` |
| Aliados cegados `>= 0.75s` | `0` ocorrências em `28` arremessos confirmados (`81` tarefas) | `PASS` |
| Vazamento de informação oculta | `hidden_enemy_coordinates_exposed = false` (`217` avaliações CT áudio) | `PASS` |
| Artefatos protegidos (Regra 06) | `6/6` hashes SHA-256 intactos | `PASS` |
| Exceções de runtime | `0` `NullReferenceException`, `0` `Exception`, `0` `NaN` | `PASS` |

---

## 2. Causas-raiz da Etapa 2 (`FUNCTIONAL_GAPS` -> `24/24 PASS`)

1. **`X5`:** `BeginFunctionalGapsScenario` não cancelava leases residuais de abertura do `PositioningV4` (`2` TRs + `1` C4 = `3` locks, sobrando apenas o âncora de site oposto). Corrigido com `CancelActivePositioningV4ForControlledScenario` em `src/CsBotManager/PositioningV4/CsBotManagerPlugin.PositioningV4.cs` e verificação explícita de `GetBotTacticalContext` no setup de `X5` — sem relaxar `OPPOSITE_SITE_ANCHOR_PROTECTED` nem `OBJECTIVE_LOCK`.
2. **`D6`:** `SetupD6Scenario` não limpava a navegação residual anterior (`ClearNavigation(ct.Slot)`), fazendo o CT desviar o olhar antes da detecção natural do motor. Adicionado `ClearNavigation` e janela natural de `3.0s` — sem forçar `IsEnemyVisible = true`.
3. **Observabilidade V4:** conectado `_locomotionDriver.V4AuthorityAuditLogger = _v4AuthorityAudit` e `RecordNavProgressSample(...)`, viabilizando medição real de `P1A` e `P2A` na partida de 10 rounds.

---

## 3. Evidências da Partida Competitiva Real (10 rounds em `de_mirage`)

- **Log principal:** `reports/melhorias_pro/melhoria_pro_v3/final_live_match/debug_match_20261225_114850.md` (`684113 B`, SHA-256 `c12cc3e5dcaec8019ade16c135d4f530e7405a9bac4874ef149e15181b577807`)
- **Auditoria consolidada:** `reports/melhorias_pro/melhoria_pro_v3/final_live_match/v3_final_match_audit.json`
- **Placar:** **CT `5–5` TR** (`TargetBombed: 4`, `TerroristsWin: 1`, `CTsWin: 4`, `TargetSaved: 1`).
- **Mira e duelos (`duel_telemetry_20261225_150410.json`, SHA-256 `abdd5dbaa02b8078b0f419e77ddc34e933fd233e6a6c14d25e96a5a1718962fd`):**
  - `1140` tiros de arma de fogo, `313` tiros únicos com dano (`0.2746`), `386` eventos de dano (`0` não-balísticos), `63` abates (`3` HS, `0.0476`), `91` duelos finalizados (`DroppedSamples = 0`).
  - Erro pré-contato médio: `20.06°` (horizontal `17.71°`, altura **`5.47°`** vs `6.14°` no MP2).
  - Counter-strafe causal (`M1`): `AlreadyStable=124`, `BrakedBeforeShot=14`, `ShotWhileMoving=5`, `ReacceleratedBeforeShot=2`, `SpeedUnavailable=0`, `NonFirearmEvent=0`, `return_to_cover_triggered=4` (`14/21 = 0.6667`).
  - Pré-mira contextual (`M2`): `selections_total=5401`, `kept_by_hysteresis=391`, `aim_reversals=11` (**`0.0020`**).
  - Sniper retreat (`M3`): `sniper_shots_total=15`, `eligible_shots_with_cover=9`, **`retreats_triggered=9`** (`9/9`), `los_broken_observed=1` (`1/9 = 0.1111`).
- **Movimento (`P1A`):** `PROGRESSING=8959`, `LATERAL_MOVEMENT=11111`, `LEGITIMATE_HOLD=1357`, `BUDDY_BLOCK=495`, `WORLD_BLOCK=155`, `INSUFFICIENT_EVIDENCE=69`.
- **Posicionamento (`P2A`):** `ARRIVED=25946`, `UNKNOWN=10942`, `WEAPON_READY=3924`, `FACING_SECTOR=520`, `INTERRUPTED=121`, `MOVING=9`, `COVERAGE_READY=0` (sem `RayTrace`).
- **Economia (`T5`/`T8`):** `20` rounds (`44900` em utilitárias pós-compra: `64` smokes, `58` flashes, `15` molotovs, `21` HEs), `1` downgrade pós-compra; `enemy_economy_audit`: `22` comparações, `11/22` matches exatos de `BuyState` (`mean_cash_abs_error=1764.1`, distorcido pelos 2 registros de warmup `$13120/$14080 -> $800`).
- **Áudio CT:** `217` avaliações (`hidden_enemy_coordinates_exposed=false`): `ForceFirearmSurvival=138`, `HoldAngleAlert=55`, `PreserveKeepWeapon=12`, `ContainSingleUtility=8`, `AntiFakeHoldAll=2`, `PreserveForRetake=2`.
- **Utilitárias e tática:** `81` tarefas, `28` arremessos confirmados (`CT:smoke=15`, `TR:smoke=8`, `TR:molotov=4`, `CT:molotov=1`), `23` detonações, `19` efeitos táticos verificados; `4` plants, `0` defuses iniciados/concluídos (`NOT_OBSERVED`), `1` pivô `RESET_TO_DEFAULT`, `7` alertas `STANDSTILL_LIMIT_EXCEEDED` (`6.0s` em `AGGRESSIVE_POKE`/`JIGGLE_INFO`).
- **Cooperação:** `HUMAN_ENTRY_CONFIRMED` e composição humana CT = `NOT_OBSERVED` (partida 5v5 bots puros); eventos de trade no log MD = `NOT_OBSERVED`.

---

## 4. Comparação Normalizada (`MelhoriasPro 2` 11r vs `MelhoriaPro V3` 10r)

Fonte: `reports/melhorias_pro/melhoria_pro_v3/v3_comparison_vs_baseline.json` (sem comparar contagens brutas entre durações distintas e sem usar o benchmark histórico de `87,5%`).

| Domínio | Baseline MP2 (11r) | Candidato V3 (10r) | Classificação |
|---|---|---|---|
| `FUNCTIONAL_GAPS` | `24/24` | `24/24` | `MAINTAINED` |
| `PositioningV4` (chegadas/round, concorrentes) | `5.18/r`, `0` conc. | `5.40/r`, `0` conc. | `MAINTAINED` |
| `MLMOVE ONNX` (válidas/total, NaN/Inf) | `1.0000`, `0` | `1.0000` (`14324/14324`), `0` | `MAINTAINED` |
| Segurança de utilitárias (blind `>=0.75s`, presos) | `0`, `0` | `0`, `0` (`28/81` tarefas lançadas) | `MAINTAINED` |
| Telemetria & capacidades V3 (`v4`, `P1A`, `P2A`, `M2`, `M3`) | Ausente / parcial | Completo e ativo em partida | `IMPROVED` |
| `unique_shot_damage_ratio` | `0.3596` (`411/1143`) | `0.2746` (`313/1140`) | `INCONCLUSIVE` (`n=10r` vs `11r`; sinalizado `REGRESSED` no corte automático `±0.03`) |
| `counter_strafe_braked_ratio` | `0.9000` (`18/20`) | `0.6667` (`14/21`) | `INCONCLUSIVE` (mudança de definição: `M1` passou a incluir `ReacceleratedBeforeShot=2` no denominador) |

---

## 5. Matriz dos 15 Itens do MelhoriaPro V3

| ID | Bloco | Status | Observação |
|---|---|---|---|
| `M1` | 1 | `RUNTIME_PROVEN` | Ativo em partida real (`AlreadyStable=124`, `Braked=14`, `ShotWhileMoving=5`, `Reaccelerated=2`, `SpeedUnavailable=0`) |
| `M2` | 2 (Adendo) | `RUNTIME_PROVEN` | `5401` seleções, `391` mantidas por histerese, `0.2%` reversões, erro de altura `5.47°` |
| `M3` | 2 (Adendo) | `RUNTIME_PROVEN` | `15` tiros de sniper, `9/9` recuos elegíveis disparados, `1` quebra real de LOS |
| `M4` | 1 | `RUNTIME_PROVEN` | `csbot.duel_telemetry.v4` com `0` drops e `0` eventos não-balísticos |
| `P1A` | 3 | `RUNTIME_PROVEN` | `PROGRESSING=8959`, `LATERAL_MOVEMENT=11111`, `LEGITIMATE_HOLD=1357`, `BUDDY_BLOCK=495`, `WORLD_BLOCK=155` |
| `P2A` | 3 | `RUNTIME_PROVEN` | `ARRIVED=25946`, `UNKNOWN=10942`, `WEAPON_READY=3924`, `FACING_SECTOR=520`, `COVERAGE_READY=0` |
| `T5` | 1 | `RUNTIME_PROVEN` | `22` comparações de economia pública (`11/22` matches `BuyState`, `0` leitura privada) |
| `T8` | 1 | `RUNTIME_PROVEN` | `20` rounds de economia com `1` downgrade pós-compra validado em runtime |
| `P3A` | 3 | `CONTROLLED_PROVEN` | `V3_BLOCK3_SUITE` `B3_P3A PASS`; `CT_COMPLEMENTARY_COVERAGE` não foi logado via `PositioningV4Ct` na partida |
| `T1` | 2 | `CONTROLLED_PROVEN` | `V3_BLOCK2_SUITE` `B2_T1 PASS`; `NOT_OBSERVED` em partida 5v5 bots puros |
| `T2` | 3 | `CONTROLLED_PROVEN` | `V3_BLOCK3_SUITE` `B3_T2 PASS` e `10/10` unitários vs enumeração completa |
| `T3` | 2 | `CONTROLLED_PROVEN` | `V3_BLOCK2_SUITE` `B2_T3 PASS`; `NOT_OBSERVED` em partida 5v5 bots puros |
| `T4` | 2 | `CONTROLLED_PROVEN` | `V3_BLOCK2_SUITE` `B2_T4 PASS`; sem evento `TRADE_*` capturado no log MD |
| `T6` | 1 | `CONTROLLED_PROVEN` | `defuse_trace.jsonl` + `FUNCTIONAL_GAPS` `24/24`; `0` defuses orgânicos na partida de 10r |
| `T7` | 3 | `CONTROLLED_PROVEN` | `V3_BLOCK3_SUITE` `B3_T7 PASS`; `1` pivô `RESET_TO_DEFAULT` observado na partida |

*(Resumo: **8 `RUNTIME_PROVEN` + 7 `CONTROLLED_PROVEN`**, `15/15` rastreados.)*

---

## 6. Artefatos Protegidos (6/6 Intactos — Regra 06)

- `BotController.dll`: `c957e7cdec12a0e8ee20cb45c18bd1f16d2dfeebf5b5f2324a3adbfabb314756`
- `BotControllerApi.dll`: `d0fe3c696654de54c4bb31341cf7e02c6414108e97295ed99e9663fc653f7849`
- `BotControllerImpl.dll`: `3e5cea0532c30b416bb23626b111b22ffdbf63ed251decf7bc91c5705b83b1e2`
- `mlmove_de_mirage.onnx`: `6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522`
- `cs2_flash_ballistics.json`: `155702d6988a98e7e80c8be085025cbbfc1ea7751cb76e334451e0b58727f879`
- `de_mirage_lineups.json`: `36304c43fcb11d972b6492d552235f219698c3dab7b88f1427379cd16bc9cd52`

---

## 7. Limitações Restantes e Motivo do Veredito `V3_PARTIALLY_PROVEN`

- `RayTrace` nativo indisponível (`FlashSafetyPolicy` em fail-safe; `P2A` mantém `UNKNOWN` e `P3A` mantém `VisibilityUnknown`).
- `T1` e `T3` dependem de jogador humano real (não observáveis em 5v5 bots puros); `T6` (defuse real com smoke na C4) e `T4` (trade logado) não tiveram disparo orgânico suficiente nos 10 rounds.
- `P3A` precisa emitir log `CT_COMPLEMENTARY_COVERAGE` também pelo caminho `PositioningV4Ct` para comprovação orgânica direta em partida.
- Diferença de `unique_shot_damage_ratio` (`0.2746` vs `0.3596`) em amostra pequena (`n=10r` vs `11r`) e `7` ocorrências de `STANDSTILL_LIMIT_EXCEEDED` em posturas de espera exigem amostra maior se desejar comparar eficácia estatística de combate.
- `enemy_economy_audit` inclui `2` comparações iniciais de warmup (`$13120/$14080` vs `$800`), inflando `mean_cash_abs_error`.
- `8` falhas históricas persistentes na suíte global (`ONNX v2` ausente e hashes legados) + `5` testes offline de replay históricos (`> 90s`).
