# Relatório Canônico — Fechamento Competitivo de Mira e Utilitárias (CsBot)

**Data (UTC):** `2026-12-26`  
**Veredito Canônico:** **`COMPETITIVE_AIM_UTILITY_PARTIALLY_PROVEN`**  
**Rótulo de Revisão:** `AGENT_REVIEWED` (nenhuma chancela humana `APPROVED_BY_USER`, `REJECTED_BY_USER` ou `HUMAN_CAPTURE_IN_GAME` é reivindicada ou emitida neste documento).  
**Natureza dos Dados:** `REAL` para telemetria da partida competitiva de 12 rounds oficiais e execuções no servidor dedicado CS2 (`de_mirage`); `SIMULATED` / unitária para testes xUnit (`CsBotManager.Tests`).  
**Resumo Estruturado Gerador:** `reports/melhorias_pro/melhoria_pro_v3/competitive_aim_utility/competitive_aim_utility_summary.json` (SHA-256 `9e80a11d8d308a3202295270acc8473539af84b3599f9f7d9226525dd6c89e49`), produzido deterministicamente por `reports/melhorias_pro/melhoria_pro_v3/competitive_aim_utility/consolidate_summary.py`.

---

## 1. Resumo Executivo e Veredito Canônico

A missão fechou com evidência física e determinística as causas-raiz de mira (`BotAimImprover.dll`) e avançou de forma comprovada a segurança e execução de utilitárias (RayTrace nativo via `CounterStrikeSharp.API.Modules.Utils.Trace.TraceEndShape`, guarda balística parabólica de 3 segmentos, guarda anti-auto-ricochete no primeiro terço do voo, extensão de `AntiFlashTurnAway` e correção de lock de aproximação em retake).

Justificativa exata para **`COMPETITIVE_AIM_UTILITY_PARTIALLY_PROVEN`** (em vez de `PASS`):
- **Comprovado (`PASS` técnico):**
  - **Frente 1 (`BotAimImprover.dll` `0x1518 -> 0x1500`):** patch cirúrgico de 1 byte ativou os overrides nativos (`Active: first override`), eliminando o viés de estômago (`72.43% (310/428)` → `6.37% (13/204)`), elevando acertos na cabeça de `1.64% (7/428)` para `42.65% (87/204)`, `Headshot Kills` de `6.33% (5/79)` para `80.56% (58/72)` e reduzindo o erro vertical médio assinado contra a cabeça de `+2.15°` para `+0.12°`.
  - **Segurança de Flashes (`FlashSafetyPolicy`):** passou de `0` para `207` avaliações orgânicas reais (`4` aprovadas, `203` bloqueadas), com **`0` aliados cegados (`0/0` → `N/A` de duração máxima)** e **`0` falsos negativos** na partida de 12 rounds.
  - **Regressão e Integridade Global:** build Release com `0` erros, **`31/31` testes unitários direcionados PASS**, **`FUNCTIONAL_GAPS` `24/24 PASS`** na DLL final, **`6/6` artefatos protegidos íntegros**, **`DLL_PARITY=True`**, `12/12` rounds oficiais concluídos (`CT 11-1 TR`), `19/19` utilitárias confirmadas e detonadas (`0` não atribuídas), `0` inconsistências físicas, `0` replays presos, `0` drift de origem, `STALL=0` e `0` exceptions/NullRef em `62.033` linhas de stdout.
- **Lacunas honestas que impedem `PASS` integral:**
  - **Conversão orgânica de Flashbangs:** `0/88` flashes compradas confirmaram arremesso orgânico na partida real (`4` tarefas aceitas de `CtRetakeFlash` foram legitimamente canceladas: `2` por `FLASH_ALLY_EXPOSED_PREVENTED`, `1` por `FLASH_SELF_BLIND_RISK`, `1` por `COMBAT_INTERRUPTION`).
  - **Eficácia ofensiva de HEs orgânicas:** HEs subiram de `0` para `3/3` arremessadas e detonadas (`HE_DETONATED`), mas os `4` eventos de dano de HE registrados em `duel_telemetry` (`62 HP` total) foram **100% dano amigo/próprio CT→CT (`FriendlyFireExcluded`)**, com **`0` dano inimigo verificado (`N/A` taxa de dano inimigo)** na partida real.
  - **Ressalva de naturalidade da mira:** `80.56% (58/72)` de `Headshot Kills` em modo `bot_aim head` está acima da faixa humana profissional típica (~45–60%).
  - **Suíte controlada `UTILITY_AND_CATWALK_SUITE`:** última rodada registrada antes do guard anti-auto-ricochete (`earlyFlightWallHit`) concluiu `8/20 PASS` com desvios de harness documentados em `F4_CatwalkToMid`.

---

## 2. Inventário de Binários, Regra 06 e Integridade dos 6 Artefatos Protegidos

| Artefato | Caminho Relativo | SHA-256 Completo (64 hex) | Status |
|---|---|---|---|
| `CsBotManager.dll` (local) | `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` | `ed94943d1c7ed78059f87bae1491677c47508bd2a9d0c2a5bf186f46b1c041f9` | `DLL_PARITY=True` |
| `CsBotManager.dll` (servidor) | `server_runtime/addons/counterstrikesharp/plugins/CsBotManager/CsBotManager.dll` | `ed94943d1c7ed78059f87bae1491677c47508bd2a9d0c2a5bf186f46b1c041f9` | `DLL_PARITY=True` |
| `BotAimImprover.dll` (original/backup) | `reports/melhorias_pro/melhoria_pro_v3/competitive_aim_utility/backups/BotAimImprover.dll.bak` | `d11a2e2d67f8fba62afb22ce958926b63ff34b74022e9c0d192d1c61e318b77a` | Backup Regra 06 |
| `BotAimImprover.dll` (patched) | `server_runtime/addons/counterstrikesharp/plugins/BotAimImprover/BotAimImprover.dll` | `2bf55530fb85ff7ad5c6750fb7984309f4e0e6f0e6b09c9963eb0409d5077cd6` | Patch `0x0D17: 0x18 -> 0x00` |
| `server.dll` | `server_runtime/game/csgo/bin/win64/server.dll` | `c30c577958c46dacb8558a0187494e40ad1e1131b0b77ea561de143e12a98026` | Referência intacta |
| `BotController.dll` | `server_runtime/addons/BotController/bin/win64/BotController.dll` | `c957e7cdec12a0e8ee20cb45c18bd1f16d2dfeebf5b5f2324a3adbfabb314756` | Protegido (1/6 OK) |
| `BotControllerApi.dll` | `server_runtime/addons/counterstrikesharp/shared/BotControllerApi/BotControllerApi.dll` | `d0fe3c696654de54c4bb31341cf7e02c6414108e97295ed99e9663fc653f7849` | Protegido (2/6 OK) |
| `BotControllerImpl.dll` | `server_runtime/addons/counterstrikesharp/plugins/BotControllerImpl/BotControllerImpl.dll` | `3e5cea0532c30b416bb23626b111b22ffdbf63ed251decf7bc91c5705b83b1e2` | Protegido (3/6 OK) |
| `mlmove_de_mirage.onnx` | `server_runtime/models/mlmove_de_mirage.onnx` | `6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522` | Protegido (4/6 OK) |
| `cs2_flash_ballistics.json` | `src/CsBotManager/MapProfiles/cs2_flash_ballistics.json` | `155702d6988a98e7e80c8be085025cbbfc1ea7751cb76e334451e0b58727f879` | Protegido (5/6 OK) |
| `de_mirage_lineups.json` | `src/CsBotManager/MapProfiles/de_mirage_lineups.json` | `36304c43fcb11d972b6492d552235f219698c3dab7b88f1427379cd16bc9cd52` | Protegido (6/6 OK) |

**Autorização e Rollback Regra 06:** manifesto em `reports/melhorias_pro/melhoria_pro_v3/competitive_aim_utility/baseline_manifest.json`. Para reverter `BotAimImprover.dll`, copiar `reports/melhorias_pro/melhoria_pro_v3/competitive_aim_utility/backups/BotAimImprover.dll.bak` sobre `server_runtime/addons/counterstrikesharp/plugins/BotAimImprover/BotAimImprover.dll` e confirmar SHA-256 `d11a2e2d67f8fba62afb22ce958926b63ff34b74022e9c0d192d1c61e318b77a`.

---

## 3. Frente 1 — Mira Nativa e `BotAimImprover.dll`

### 3.1 Causa-Raiz Comprovada
A assinatura Windows de `BotAimImprover.dll` v2.1.6 corresponde `1/1` em `server.dll` (`foff=0x2DB3A0`), mantendo válidos os offsets `TargetSpot=0x5994`, `Enemy=0x5A00` e `IsVisible=0x5A04`. O defeito exato estava em `WindowsOffsets.PBot` (offset de arquivo `0x0D17`): estava compilado como `0x1518` (`m_unCurrentEquipmentValue`), enquanto o schema real `CCSPlayerPawn::m_pBot` em `server.dll` está em `0x1500` (deslocamento `+0x18`). Por isso `ResolveBotController` retornava `null` e nenhum override ocorria. A alteração estrita de 1 byte (`0x0D17: 0x18 -> 0x00`) restaurou integralmente a interceptação.

### 3.2 A/B Controlado (`AIM_AB_SUITE`, 12 cenários, `REAL`)
- **Antes (`0x1518`):** `11/12 PASS`, `0` overrides, `25` impactos totais (`Stomach=15 (60.00% (15/25))`, `Head=0 (0.00% (0/25))`, `Chest=1 (4.00% (1/25))`). Em `F1_Aim_10_BehindSmoke` houve `10` hits antes do bloom completo da smoke.
- **Depois (`0x1500`):** **`12/12 PASS`**, `[BotAimImprover] Active: first override (weapon=weapon_hkp2000 point=HEAD).`, `9` impactos totais (`Head=1 (11.11% (1/9))`, `Chest=4 (44.44% (4/9))`, `LeftArm=2`, `RightArm=2`, `Stomach=0 (0.00% (0/9))`), `BehindSmoke` (`vis=False, hits=0`), `HiddenEnemy` (`vis=False, hits=0`), `0` exceptions.

### 3.3 Partida Competitiva Real (12 rounds, 100% `ControlledBot`, `REAL`)
- Log de inicialização: `[BotAimImprover] Loaded (Windows). PickNewAimSpot=0x000002BDAC567D60`, `aim mode -> HEAD (always head-first)` e `Active: first override (weapon=weapon_hkp2000 point=GUT).`
- **Distribuição de hitgroups (`firearm_hits_total`):**
  - `Head`: `1.64% (7/428)` → **`42.65% (87/204)`** (+41,01 p.p.)
  - `Chest`: `8.64% (37/428)` → **`40.20% (82/204)`** (+31,56 p.p.)
  - `Stomach`: `72.43% (310/428)` → **`6.37% (13/204)`** (-66,06 p.p.)
  - `LeftArm`: `1.17% (5/428)` → `3.43% (7/204)`
  - `RightArm`: `1.64% (7/428)` → `5.88% (12/204)`
  - `LeftLeg`: `6.54% (28/428)` → `0.00% (0/204)`
  - `RightLeg`: `7.94% (34/428)` → `0.49% (1/204)`
  - `Other_8`: `0.00% (0/428)` → `0.98% (2/204)`
- **Headshot Kills (`kills_firearm`):** `6.33% (5/79)` → **`80.56% (58/72)`** (+74,23 p.p.; `FirearmHeadshot=57`, `FirearmBody=12`, `FirearmWallbang=3`).
- **Erro vertical médio assinado vs cabeça (`4.096` amostras):** `+2.15°` → **`+0.12°`** (-94,4%); `native_stomach_aim_bias_detected`: `true` → **`false`**.
- **Breakdown por classe de arma (DEPOIS `0x1500`):**
  - `Rifle`: `Head Hits 44.78% (60/134)`, `Stomach 5.97% (8/134)`, `HS Kills 84.31% (43/51)` (antes: `0.88% (2/228)` / `2.04% (1/49)`).
  - `SMG`: `Head Hits 41.46% (17/41)`, `Stomach 4.88% (2/41)`, `HS Kills 80.00% (8/10)` (antes: `1.54% (2/130)` / `5.88% (1/17)`).
  - `Pistol`: `Head Hits 37.04% (10/27)`, `Stomach 7.41% (2/27)`, `HS Kills 77.78% (7/9)` (antes: `4.41% (3/68)` / `27.27% (3/11)`).
  - `Sniper` (`AWP`): `Head Hits 0.00% (0/2)`, `Stomach 50.00% (1/2)`, `HS Kills 0.00% (0/2)` (prioridade `_priorityTrunk` preservada).
- **Breakdown por distância / postura / elevação (DEPOIS `0x1500`):**
  - `Close_<400u`: `Head Hits 40.00% (8/20)`, `HS Kills 87.50% (7/8)`.
  - `Mid_400_900u`: `Head Hits 42.06% (45/107)`, `HS Kills 80.00% (32/40)`.
  - `Long_>900u`: `Head Hits 44.16% (34/77)`, `HS Kills 79.17% (19/24)`.
  - `Standing`: `Head Hits 43.32% (81/187)`; `Crouching`: `Head Hits 35.29% (6/17)`.
  - `SameLevel`: `Head Hits 43.02% (77/179)`; `TargetHigher`: `30.00% (6/20)` (antes `0.00% (0/36)`); `TargetLower`: `80.00% (4/5)` (antes `12.00% (3/25)`).
- **Naturalidade e ressalva:** `mean_initial_angular_error_deg = 3.77°` (antes `5.02°`), `p50_acquisition_ms = 156.2 ms` (antes `171.9 ms`), `mean_first_shot_speed_u_s = 20.3 u/s` (antes `19.3 u/s`), `counter_strafe_braked_ratio = 60.87% (14/23)` (antes `71.43% (25/35)`). **Ressalva honesta:** `80.56% (58/72)` de HS kills excede o perfil humano profissional (~45–60% HS) devido a `bot_aim head`; caso o usuário deseje menor letalidade/maior naturalidade em partidas futuras, recomenda-se calibrar a política de alvo do plugin (sem alterar os offsets agora).

---

## 4. Frente 2 — Flashes Coordenadas e `FlashSafetyPolicy`

**Alterações aplicadas e preservadas:**
1. **RayTrace nativo real (`src/CsBotManager/CsBotManagerPlugin.cs`):** integração via `CounterStrikeSharp.API.Modules.Utils.Trace.TraceEndShape` (`InteractsWith = (Contents)0x3001UL`) conectada a `FlashSafety.TryCheckReliableWallOcclusion` (`minClearFraction = 0.985f`) e `TryCheckContextualLaunchRayBlocked` (`minClearFraction = 0.95f`), sem tocar em `BotController v0.7.1`.
2. **Guarda balística de 3 segmentos (`src/CsBotManager/Utility/FlashSafetyPolicy.cs`):** `wallOccluded == true` só é aceito quando os 3 segmentos parabólicos (`0 -> 0.333t -> 0.667t -> 1.0t`) estão livres de paredes sólidas; se houver ricochete antes do estouro previsto, aplica fail-safe (`null` → bloqueia).
3. **Guarda anti-auto-ricochete (`earlyFlightWallHit`):** se `s1 == true` (parede no primeiro terço do voo contextual), bloqueia como risco ao próprio lançador mesmo sem aliados próximos.
4. **Extensão de `AntiFlashTurnAway` (`src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs`):** duração elevada de `1.40s` para `1.75s` (`ExpiresAtTime = now + 1.80f`) para cobrir integralmente o fusível real de `1.625s`, preservando cancelamento em detonação e `enemyVisible == true`, e sem nunca girar jogadores humanos.
5. **Alvos/locks e exceção de retake:** `PacingAndFallbackController.cs` passou a resolver `a_site_popflash`/`b_site_popflash` e filtrar slots com lock/writer V4; `UtilityLineupTaskCoordinator.cs:2164` (`OnTick`) passou a propagar `allowRetakeApproachCriticalNav` para `CtRetakeHE`/`CtRetakeFlash` (mantendo `Defusing`, `Planting` e `C4Carrier` bloqueados); `checkLen = 140.0f` com `wallPitchRad = Clamp(throwPitch, -16°, 35°)`.
6. **Lineups protegidos:** todos os `3` lineups de flash em `src/CsBotManager/MapProfiles/de_mirage_lineups.json` (incluindo `tr_a_entry_flash_over_ramp`) permanecem `enabled: false`.

**Evidência na partida real (`match_12r`, `REAL`):**
- Compradas: `88` flashes (antes `82`).
- `FlashSafetyPolicy`: `207` avaliações (antes `0`), `4` aprovadas (`1.93% (4/207)`), `203` bloqueadas (`98.07% (203/207)`):
  - `FLASH_SELF_BLIND_RISK`: `167`
  - `FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE`: `34`
  - `FLASH_ALLY_EXPOSED_PREVENTED`: `2`
- **`allies_blinded_in_match = 0`**, **`max_ally_blind_duration_in_match = 0`**, **`false_negatives_total = 0`**.
- Tarefas orgânicas aceitas: `4` (`CtRetakeFlash`), **`0/88` lançadas/detonadas**: `utask_4_13` (`FLASH_SELF_BLIND_RISK`), `utask_4_15` (`FLASH_ALLY_EXPOSED_PREVENTED`), `utask_11_50` (`COMBAT_INTERRUPTION:EnemyVisibleBeforeThrow`), `utask_11_51` (`FLASH_ALLY_EXPOSED_PREVENTED`).

---

## 5. Frente 3 — Granadas HE Contextuais

**Alterações aplicadas:** cooldown independente por bombsite para follow-up pós-molotov em `src/CsBotManager/CtDefenseController.cs` (`_lastHeContainmentBySite`, `CanDispatchHeFollowUpAfterMolotov`), exceção de aproximação retake `CtRetakeHE` em `src/CsBotManager/CtRetakeAndDefuseBrain.cs` e `UtilityLineupTaskCoordinator.cs` (`Gate1` + `OnTick`), checagem física `CONTEXTUAL_THROW_WALL_OBSTRUCTION` (`481` rejeições reais na partida) e classificação de desfecho (`HeOutcomeClassification`, `RecordHeDamageObserved`).

- **Evidência controlada (`UTILITY_AND_CATWALK_SUITE`, `REAL`):** em rodadas anteriores e na última rodada foram comprovados `F3_HE_03_MultiEnemyPressure` (`HE_DAMAGE_VERIFIED`, `18 HP`), `F3_HE_01` (`err=50.9u`), `F3_HE_04_CtRetake`, `F3_HE_05`, `F3_HE_06` (`err=73.8u`), `F3_HE_07_BlockedAllyNear`, `F3_HE_08_RejectedNoTarget`, `F3_HE_09_CloseCombatSurvival` (`COMBAT_INTERRUPTION`, `vis=True`) e `F3_HE_10_BlockedDuringCriticalObjective` (`OBJECTIVE_LOCK:BombObjective:C4Carrier`).
- **Evidência na partida real (`match_12r`, `REAL`):**
  - Compradas: `33` HEs (antes `17`).
  - Tarefas orgânicas: **`3/3` aceitas, arremessadas e detonadas (`HE_DETONATED`)** — `utask_4_12` (R4, CT Braum, slot 2), `utask_4_14` (R4, CT Max, slot 9), `utask_11_49` (R11, CT Max, slot 9) — contra `0` antes.
  - **Achado forense honesto sobre dano:** `HeDamageObserved` no trace foi `0`. Em `duel_telemetry`, os `4` eventos de dano de `hegrenade` (`62 HP` somados) envolveram **exclusivamente jogadores CT (`slot 2 Braum`, `slot 6 Gunter`, `slot 7 Kaelen`, `slot 9 Max`)**, classificados como `FriendlyFireExcluded`: `2→7` (`16 HP`), `2→2` (`1 HP`), `9→6` (`43 HP`), `9→9` (`2 HP`). **Dano inimigo verificado por HE na partida real: `0 HP` (`N/A (0/0)` de taxa ofensiva com suporte zero).**

---

## 6. Frente 4 — Variância `Catwalk → Meio` e Integridade Global

- **Causa-raiz comprovada de `F4_CatwalkToMid`:**
  1. Quando o ator era `teamBots[0]` carregando a C4, `BombObjective:NavigateNavMesh:C4Carrier_AdvanceToSite_B` desviava legitimamente o bot rumo à B em `5/5` execuções (percorrendo até `1267u`).
  2. Sem C4, `UtilitySpotAssignmentValidator` dentro de `BotLocomotionDriver.NavigateToSpot` substituía destinos não registrados ou inelegíveis por `mid_chair_delpan_hold` (a oeste de Catwalk), gerando `navProg = 0..62u`, além de preempções `ONNX_Vision_Spotted_StandStill`. Em execuções sem bloqueio, o percurso avançou `191–192u` em `0.84–0.97s`.
- **Integridade global na partida real (`match_12r`, 12/12 rounds oficiais, `CT 11-1 TR`, `REAL`):**
  - Utilitárias globais: `738` planejadas, `53` aceitas, `19` arremessos confirmados, `19` detonações confirmadas, **`0` não atribuídas** (antes `1`), `15` efeitos táticos verificados, `0` replays presos, `0` inconsistências físicas, `0` drift máximo de origem.
  - `MLMOVE`: `enabled_effectively = True`, **`14.959` inferências ONNX válidas**, `0` NaN/Inf (entrada e saída), latência `p50=1.624 ms`, `p95=1.753 ms`, `max=43.303 ms`; `21.549` intenções publicadas (`CombatHold=5105`, `AuthorizedHold=1223`, `GeometryBlock=1502`, `Airborne=250`).
  - `PositioningV4`: `CT` `12/12` planos comprometidos (`5` concluídos), `TR` `12/12` planos comprometidos (`6` concluídos), **`84/84` bot tracks com movimento observado**, `68` chegadas.
  - `CT Audio Defense`: `hidden_enemy_coordinates_exposed = False`, `48` avaliações (`DECISION_OBSERVED=32`, `BLOCKED=16`; `IsolatedStep=10`, `VisualConfirmedContact=35`, `SustainedActivity=3`).
  - Economia pós-compra (`24` registros time-round): `97` smokes, `88` flashes, `45` molotovs, `33` HEs, `1` downgrade pós-compra.
  - Log `debug_match_20261226_090502.md`: `STALL=0`, `BombDefused=2`; stdout (`62.033` linhas): `exception_lines=0`, `nullref_lines=0`, `trace_end_shape_errors=0`.

---

## 7. Suítes de Regressão e Validação Controlada

| Suíte | DLL Avaliada | Resultado | SHA-256 do Artefato |
|---|---|---|---|
| Build `CsBotManager.csproj -c Release` | Final (`ed94943d...`) | `0` erros | `ed94943d1c7ed78059f87bae1491677c47508bd2a9d0c2a5bf186f46b1c041f9` |
| Testes unitários direcionados (4 classes, `SIMULATED`) | Final (`ed94943d...`) | **`31/31 PASS`** (`362 ms`) | — |
| `FUNCTIONAL_GAPS` (`REAL`) | Final (`ed94943d...`) | **`24/24 PASS`** | `f159c0a6cc5cedce535b5ee845b7296fdf8c6ab1e38301a645327040ea1f4bfd` |
| `AIM_AB_SUITE` ANTES (`0x1518`, `REAL`) | Intermediária | `11/12 PASS` | `f56ac11b5b263d33698a82865093655d8bb0b05d0acf45635ba6d0593fd981d2` |
| `AIM_AB_SUITE` DEPOIS (`0x1500`, `REAL`) | Intermediária | **`12/12 PASS`** | `1f55e6c8577ab3d842a2d06c6e0aa8b8881e7444063fdb4abb63da0e75d444b7` |
| `UTILITY_AND_CATWALK_SUITE` (pré-guard `s1`, `REAL`) | `e60d6536...` | `8/20 PASS` | `fa05d586e8170f34445bda1fd6e105d6fbe7fb2576bc20e36eab60d8cabb3473` |

*(Nota metodológica: `UTILITY_AND_CATWALK_SUITE` foi executada na DLL imediatamente anterior ao guard de 4 linhas `earlyFlightWallHit`; a DLL final `ed94943d...` foi revalidada por build Release, `31/31` testes unitários incluindo `FlashSafety_BlocksContextualSelfBounce_WhenEarlyFlightHitsWallEvenWithoutOtherAllies`, `FUNCTIONAL_GAPS 24/24` e partida real completa de 12 rounds.)*

---

## 8. Tabela Comparativa Consolidada (`match_12r` Antes vs Depois)

| Indicador | Antes (`targeted_post_loop_closure/match_12r`, `0x1518`) | Depois (`competitive_aim_utility/match_12r`, `0x1500`) |
|---|---|---|
| `BotAimImprover` overrides ativos | `False` (`0`) | **`True`** (`weapon_hkp2000`) |
| `Head` hits (`firearm_hits_total`) | `1.64% (7/428)` | **`42.65% (87/204)`** |
| `Chest` hits (`firearm_hits_total`) | `8.64% (37/428)` | **`40.20% (82/204)`** |
| `Stomach` hits (`firearm_hits_total`) | `72.43% (310/428)` | **`6.37% (13/204)`** |
| `Headshot Kills` (`kills_firearm`) | `6.33% (5/79)` | **`80.56% (58/72)`** |
| Erro vertical médio vs cabeça (`4.096` amostras) | `+2.15°` | **`+0.12°`** |
| `native_stomach_aim_bias_detected` | `true` | **`false`** |
| `FlashSafetyPolicy` avaliações / bloqueios | `0 / 0` (`N/A (0/0)`) | **`207 / 203`** (`98.07% (203/207)`) |
| Aliados cegados / falsos negativos | `0 / 0` | **`0 / 0`** |
| Flashes compradas / lançadas orgânicas | `82 / 0` (`0.00% (0/82)`) | `88 / 0` (`0.00% (0/88)`) |
| HEs compradas / lançadas e detonadas | `17 / 0` (`0.00% (0/17)`) | **`33 / 3`** (`9.09% (3/33)`) |
| Dano de HE inimigo / amigo (`FriendlyFireExcluded`) | `0 HP / 0 HP` (`N/A (0/0)`) | `0 HP / 62 HP (4 eventos CT→CT)` |
| `CONTEXTUAL_THROW_WALL_OBSTRUCTION` | `N/D` (inativo antes) | **`481`** |
| Arremessos / detonações / não atribuídas | `26 / 25 / 1` | **`19 / 19 / 0`** |
| Inconsistências físicas / replays presos / drift | `0 / 0 / 0` | **`0 / 0 / 0`** |
| `MLMOVE` inferências válidas / NaN-Inf | `17.499 / 0` | **`14.959 / 0`** |
| `PositioningV4` planos CT / TR comprometidos | `12 / 12` (`3` / `3` concluídos) | **`12 / 12` (`5` / `6` concluídos)** |
| `PositioningV4` tracks com movimento observado | `84/84` (`100.00%`) | **`84/84` (`100.00%`)** |
| `CT Audio Defense` vazamento de coordenada oculta | `False` | **`False`** |
| Exceptions / NullRef no stdout | `N/D` | **`0 / 0`** |

---

## 9. Limitações Residuais e Recomendações Futuras

1. **Naturalidade da mira em `bot_aim head`:** `80.56% (58/72)` de `Headshot Kills` é excessivamente letal frente a referência humana; avaliar opcionalmente alternância de prioridade `chest`/`head` no plugin externo se o usuário desejar dificuldade mais humana.
2. **Splash-guard em `CtRetakeHE`:** aplicar na seleção orgânica de `CtRetakeHE` o mesmo bloqueio de aliado próximo ao alvo (`<= 280u`) já verificado em `F3_HE_07_BlockedAllyNear`, eliminando os `4` eventos `FriendlyFireExcluded` (`62 HP` CT→CT).
3. **Conversão orgânica segura de Flashbangs:** apesar da segurança perfeita (`0` aliados cegados, `0` falsos negativos), `0/88` flashes foram lançadas na partida real devido à geometria rígida/conservadora (`167` `FLASH_SELF_BLIND_RISK`, `34` `FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE`). Futura calibração de pop-flashes seguros para TR/CT deve manter `0` relaxamento na `FlashSafetyPolicy`.
4. **Harness `F4_CatwalkToMid`:** usar API direta de navegação sem `UtilitySpotAssignmentValidator` (e isolar `ONNX_Vision_Spotted_StandStill`) caso se deseje revalidar `5/5` isolado sem preempção de IA ambiente.

---

## 10. Comandos Reproduzíveis e Manifesto de Artefatos Brutos

Comandos principais executados:
- `dotnet build src/CsBotManager/CsBotManager.csproj -c Release --nologo -v minimal`
- `dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj -c Release --no-restore --nologo --filter "FullyQualifiedName~CompetitiveAimUtilityClosureTests|FullyQualifiedName~PostLoopTargetedClosureTests|FullyQualifiedName~FlashSafetyPolicyTests|FullyQualifiedName~DeterministicUtilityThrowTests"`
- `python reports/melhorias_pro/melhoria_pro_v3/competitive_aim_utility/consolidate_summary.py`

| Artefato Bruto | Caminho Relativo | SHA-256 Completo (64 hex) |
|---|---|---|
| Summary consolidado | `reports/melhorias_pro/melhoria_pro_v3/competitive_aim_utility/competitive_aim_utility_summary.json` | `9e80a11d8d308a3202295270acc8473539af84b3599f9f7d9226525dd6c89e49` |
| `duel_telemetry` (depois) | `reports/melhorias_pro/melhoria_pro_v3/competitive_aim_utility/match_12r/duel_telemetry_20261226_122428.json` | `33617f8a83b7f15d92c2e1a1fd8c04f0853c2ef6e80d6d3ca6bc65bcced57d89` |
| `utility_task_audit` (depois) | `reports/melhorias_pro/melhoria_pro_v3/competitive_aim_utility/match_12r/utility_task_audit_20261226_122428.json` | `727044ab5145b8327cee070df6d928e8655b0f551aac456ce2eac7b99b0446da` |
| `utility_throw_audit` (depois) | `reports/melhorias_pro/melhoria_pro_v3/competitive_aim_utility/match_12r/utility_throw_audit_20261226_122428.json` | `b0d2ab01fc7d27384ed933e65bb3725cf5796895ea262bbce2c0ad47ff4a5095` |
| `economy_audit` (depois) | `reports/melhorias_pro/melhoria_pro_v3/competitive_aim_utility/match_12r/economy_audit_20261226_122428.json` | `1e8ea30053c74c91d4499b18e8aa01442306703beea11a94031587fe33bd288d` |
| `mlmove_audit_on` (depois) | `reports/melhorias_pro/melhoria_pro_v3/competitive_aim_utility/match_12r/mlmove_audit_on_20261226_122428.json` | `854b3266d1e150a80ddf7e65839d8bc1f70c1307db57209544d57da76d2ce2b4` |
| `positioning_v4_authority_audit` (depois) | `reports/melhorias_pro/melhoria_pro_v3/competitive_aim_utility/match_12r/positioning_v4_authority_audit_20261226_122428.json` | `3146b0746dacf5f3b92bc15accc0f4c168a0397d40fb1b843ce001fe2758aa9a` |
| `ct_audio_defense_audit` (depois) | `reports/melhorias_pro/melhoria_pro_v3/competitive_aim_utility/match_12r/ct_audio_defense_audit_20261226_122428.json` | `60930b1f15a48fcdad94b5bdc1904295111071f27ea56d012a71123025212637` |
| `perception_audit` (depois) | `reports/melhorias_pro/melhoria_pro_v3/competitive_aim_utility/match_12r/perception_audit_20261226_122428.json` | `3c41037474c825f7109c4fc8f1e2935b54f396d3e7a4cba5a2706e63fc901ff9` |
| `debug_match` (depois) | `reports/melhorias_pro/melhoria_pro_v3/competitive_aim_utility/match_12r/debug_match_20261226_090502.md` | `22821b38a93218894a0bd843f14e004bba22281207d005133be64d6fc689ab86` |
| `cs2_live_match_stdout` (depois) | `reports/melhorias_pro/melhoria_pro_v3/competitive_aim_utility/match_12r/cs2_live_match_stdout.log` | `eb1fcc0174e2f102a7e03691925d5677f349ff3902ead352f8e96776619220e3` |
| `duel_telemetry` (antes) | `reports/melhorias_pro/melhoria_pro_v3/targeted_post_loop_closure/match_12r/duel_telemetry_20261226_085617.json` | `0d1fc25a9c425dfa29a194a088c15055318eabe0c5d44366d5ceded742d83c7f` |
| `utility_task_audit` (antes) | `reports/melhorias_pro/melhoria_pro_v3/targeted_post_loop_closure/match_12r/utility_task_audit_20261226_085617.json` | `7a54c0d7a70d0a2a7b122c01bb584b6e0c4021323e9c1123508829c900fb0430` |
| `utility_throw_audit` (antes) | `reports/melhorias_pro/melhoria_pro_v3/targeted_post_loop_closure/match_12r/utility_throw_audit_20261226_085617.json` | `921443dfa2c341e45c952e7dc96e94269c5b6dd2901991f49fafaaa1d6221259` |
| `economy_audit` (antes) | `reports/melhorias_pro/melhoria_pro_v3/targeted_post_loop_closure/match_12r/economy_audit_20261226_085617.json` | `2905a45477be308e8a238485e5e71c0cdc72087a4b47d0702b886d50ea600e1f` |
| `mlmove_audit_on` (antes) | `reports/melhorias_pro/melhoria_pro_v3/targeted_post_loop_closure/match_12r/mlmove_audit_on_20261226_085617.json` | `e83e5ebf6432d65d8f2facdbfdda474612e87c46bae276400e02bf6b5d35895c` |
| `positioning_v4_authority_audit` (antes) | `reports/melhorias_pro/melhoria_pro_v3/targeted_post_loop_closure/match_12r/positioning_v4_authority_audit_20261226_085617.json` | `f375de4adb7fc4ed61be2771360ea4d5f6c2e7049148e4f87df840f5acda7ff7` |
| `ct_audio_defense_audit` (antes) | `reports/melhorias_pro/melhoria_pro_v3/targeted_post_loop_closure/match_12r/ct_audio_defense_audit_20261226_085617.json` | `17a3014e1efdbb71967a685511a9f63ea2012d89614dcd0c64459905c9b1b486` |
| `perception_audit` (antes) | `reports/melhorias_pro/melhoria_pro_v3/targeted_post_loop_closure/match_12r/perception_audit_20261226_085617.json` | `cc95c7f3802e7e5f0ea728c96ef3d74ab6c1c9099f296b3b896bb5a41776e38e` |
