# Plano de Implementação — Stage 2-R1
## Positioning V4 CT Full-Team Runtime Resilience (`Member Loss Degradation + Certified Full-Route Navigation`)

**Fluxo:** `CANARY30 FORENSICS → OFFLINE REPLAY → PRE-CODE GATE (H) → CONDITIONAL PATCH (I) → TESTS & REGRESSION (J) → SHADOW5 → SMOKE5 → DIAGNOSTIC20 → CANARY30 → VALIDATION60 (K–L)`  
**Diretório Canônico Futuro:** `training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_r1_runtime_resilience_v1/`  
**Status:** Plano para Revisão e Aprovação Humana (nenhum arquivo de código ou artefato Stage 2-R1 modificado; `cs2.exe = 0`)  
**Governança:** `AGENTS.md` (`1.2.0-lean`) — `01-evidence-before-claims` a `16-surgical-terminal-output`

---

## 1. Objetivo, Escopo Estrito e Evidência de Entrada

Resolver exclusivamente os **dois bloqueadores** observados no `Canary30` do Stage 2 (`POSITIONING_V4_CT_FULL_TEAM_LIVE_BLOCKED`):

1. **`CT_BOT_INVALID_OR_DEAD` (`14` ocorrências):** o handler `UpdatePositioningV4CtFullTeamTick()` cancelava coletivamente todos os 5 CTs quando apenas um membro ficava morto ou inválido, em vez de tombstonar/liberar o membro e avaliar continuação defensiva degradada sob identidade derivada.
2. **`CT_GLOBAL_DEADLINE_EXCEEDED` (`2` ocorrências):** o executor CT chamava `ApplyIsolatedMoveTo` diretamente para a coordenada do spot final, em vez de seguir uma rota certificada waypoint-a-waypoint e portal-a-portal no `NavMeshGraph` (`MinPortalWidthUnits = 24.0u`).

### Evidência de Entrada Preservada (Não Reabrir)
- **Offline Stage 2:** `V4_CT_FULL_TEAM_IMPLEMENTATION_APPROVED` (`16/16` gates; `271` rounds CT reais; `18` spots CT certificados `A=7 / B=7 / Mid=4`; rotas `<= 18.0s` desde CT Spawn; `ONNX CT V3` compatível com 5 CTs; `UNKNOWN = 0`).
- **Testes Stage 2:** `125/125` C# + `16/16` CT pós-reparo + `54/54` Python 2B.14 (`NEW_REGRESSION = 0`).
- **Live Stage 2:** `Shadow5 = PASS`, `Smoke5 = PASS`, `Diagnostic20` pós-reparo = `PASS` (`19` commits, `5/5` handoffs, `5` completos, `0` resíduo, `0` `knife_at_risk`), `Canary30 = FAIL` (`30` commits 5/5, `5` completos, **`5/8 = 62,5%`** handoffs, `0` hard-block violations, `0` resíduo, `14` `CT_BOT_INVALID_OR_DEAD`, `2` `CT_GLOBAL_DEADLINE_EXCEEDED`).
- **Baseline de Rollback:** DLL R8 (`1bb4645085ce2f350e3b20214bbf442d6114e83133f6d313f9ab7e71f2b86626`) restaurada no repositório e servidor (`Repo DLL == Server DLL`), `9/9` backups íntegros, feature flags default `OFF`, `cs2.exe = 0`, Stage 1 (`POSITIONING_V4_TR_TWO_BOT_FULL_ROUTE_APPROVED`) preservado.

### Guardrails Absolutos
- **Não reabrir:** cobertura de dados, `ONNX CT V3`, catálogo de 18 spots, roles, intenções, atomic commit `5/5`, `watch intents`, política de rotação, Stage 1 `TR_TWO_BOT`, `B Apps`, `NavMesh`, `MapProfile`, `V3`, `TR_SINGLE`, `SafeTime`, guards `V3/V4`, transferência atômica `V4→V3`.
- **Proibido:** transformar silenciosamente `5/5` em `4/5` mantendo a mesma identidade; manter qualquer owner/lease/token/reservation de membro morto; realocar role sem evento e identidade derivada; abandonar simultaneamente `A` e `B`; aumentar o deadline congelado de `18.0s` ou recovery para mascarar rota defeituosa; usar destino final como steering target distante; teleportar/noclip; liberar retake/defuse/save; implementar mira; iniciar Stage 3, 2v2, 5v5, homologação humana ou `git commit`/`git tag`.

---

## 2. Pontos de Revisão Humana (Descobertas Read-Only Antes da Execução)

> [!IMPORTANT]
> **1. Cobertura Real do Log `Canary30` na Fase A (Honestidade Metodológica):**  
> A inspeção read-only de `live_canary30/` confirmou a existência de `positioning_v4_ct_full_team_events.jsonl` (`43.524` bytes), `positioning_v4_ct_full_team_summary.json` e `canary30_report.json` — **não** houve arquivo `positioning_v4_ct_tick_trace.jsonl` no Stage 2 original. Portanto, na Fase A, todos os campos presentes nos eventos (`round`, `CtTeamPlanId`, `CtTeamPlanHash`, `slots`, `roles`, `spots`, `remaining_v4_slots`, `cancellation tick`, `cleanup result`) e correlacionáveis por `RunId` em `opening_assignment_lifecycle.jsonl` serão extraídos como `REAL`, enquanto campos per-tick não gravados naquela captura (`observed velocity`, `current NavArea`, `current portal`, `waypoint index`) serão declarados explicitamente como `NOT_RECORDED_IN_STAGE2_V1` (nunca inferidos nem fabricados). Na Fase I, adicionaremos `positioning_v4_ct_tick_trace.jsonl` e `V4_CT_MEMBER_REMOVED` para observabilidade completa na Fase K.

> [!NOTE]
> **2. Preservação do 10º Backup (Candidato CT Stage 2 Pré-R1):**  
> Como o rollback ao final do Stage 2 restaurou a DLL R8 tanto no repositório quanto no servidor, antes de aplicar qualquer modificação da Fase I compilaremos o código atual do Stage 2 em pasta isolada com `/p:SkipCsBotDeploy=true` para materializar o 10º backup imutável (`backups/CsBotManager.dll.stage2_pre_r1_candidate.bak`), preservando intactos os `9/9` backups anteriores (inclusive `CsBotManager.dll.r8_approved.bak`) e mantendo a DLL R8 no servidor até o deploy autorizado da Fase J.

---

## 3. Fases Offline (Fases A–H — Execução Autônoma Read-Only)

*Nenhuma alteração em `src/CsBotManager`, DLL ou servidor ocorre durante as Fases A–H.*

### Fase A — Forense dos 16 Bloqueadores do `Canary30`
- Reconstruir a linha do tempo de cada um dos `14` `CT_BOT_INVALID_OR_DEAD` e `2` `CT_GLOBAL_DEADLINE_EXCEEDED` a partir de `live_canary30/positioning_v4_ct_full_team_events.jsonl`, `opening_assignment_lifecycle.jsonl` e `de_mirage_nav_graph.json`.
- Registrar os 26 atributos solicitados por ocorrência (marcando campos per-tick ausentes no log Stage 2 v1 como `NOT_RECORDED_IN_STAGE2_V1`) e classificar cada ocorrência com **`UNKNOWN = 0`** entre as 12 classes contratuais (`MEMBER_DEAD`, `MEMBER_INVALID_TRANSIENT`, `MEMBER_DISCONNECTED`, `PAWN_HANDLE_STALE`, `TEAM_CANCEL_POLICY_DEFECT`, `SUBGROUP_POLICY_DEFECT`, `DIRECT_FINAL_TARGET_STEERING`, `MISSING_PHASE_ROUTE`, `MISSING_PORTAL_PROGRESSION`, `WAYPOINT_ADVANCE_DEFECT`, `REAL_PHYSICAL_STUCK`, `DEADLINE_MODEL_DEFECT`).
- **Artefatos:** `canary30_member_loss_forensics.json`, `canary30_deadline_route_forensics.json`, `canary30_runtime_blocker_classification.json`.

### Fase B — Contrato de Membro Morto ou Inválido & Identidade Degradada
- Definir formalmente os 6 cenários: `MemberIneligibleBeforeCommit` (rollback integral all-or-nothing), `MemberLostAfterCommitBeforeHandoff`, `MemberLostAfterIndividualHandoff` (V3 trata o morto sem revogar leases V3 dos outros nem cancelar os 4 sobreviventes), `MemberInvalidTransient`, `MemberHandleStale` e `MemberDisconnected`.
- **Protocolo após commit e antes do handoff:**
  1. Tombstonar o slot perdido na identidade original (proibido emitir qualquer novo comando V4 ao slot);
  2. Liberar atomicamente todos os 10 recursos do membro (movement owner, weapon owner, SafeTime owner, V4 lease, corridor token, reservation, occupancy, watch intent, route state, stuck/recovery state);
  3. Emitir evento `V4_CT_MEMBER_REMOVED` com motivo específico (`MEMBER_DEAD`, `PAWN_HANDLE_STALE`, `MEMBER_INVALID_TRANSIENT`, `MEMBER_DISCONNECTED`), slot e contadores pós-liberação;
  4. Derivar nova identidade imutável (`CtDegradedExecutionId`, `ParentCtTeamPlanHash`, `ActiveMemberSetHash`, `LostMemberSetHash`, `CoverageStateHash`) — nunca continuar chamando o estado de `5/5`;
  5. Recalcular validade defensiva na Fase C.
- **Artefatos:** `ct_member_loss_contract.json`, `ct_degraded_execution_identity_contract.json`, `ct_member_resource_release_contract.json`.

### Fase C — Validade Defensiva e Quorum Após Perda
- Avaliar cumulativamente: `active_members`, cobertura `A/Mid/B`, anchors sobreviventes, rotator sobrevivente, `watch intents`, zero destino duplicado, corridor ownership, responsabilidade de bombsite, viabilidade de subgrupo, objetivo e frescor de informação.
- Decisões permitidas: `CONTINUE_DEGRADED_DEFENSE`, `CANCEL_MEMBER_ONLY`, `CANCEL_SUBGROUP`, `CANCEL_FULL_TEAM`, `FALLBACK_SURVIVORS_TO_UTILITY`.
- **Regras derivadas dos 271 rounds CT reais + replay (sem escolha arbitrária):**
  - Continuar (`CONTINUE_DEGRADED_DEFENSE`) apenas se `active_members >= 3` (quorum mínimo defensivo), **ambos** os sites `A` e `B` preservam ao menos 1 sobrevivente (ou se C4 já confirmada, site ativo coberto; proibido abandono simultâneo de `A` e `B`), zero owner/destino duplicado, reservas consistentes, rotas válidas, zero role `BLOCKED` e zero retake/defuse ativado;
  - Perda de `FLEX_ROTATOR`/`CONNECTOR_ROTATOR`/`SUPPORT` com `A>=1` e `B>=1` → `CONTINUE_DEGRADED_DEFENSE` (4 sobreviventes);
  - Perda do único `A_ANCHOR` ou único `B_ANCHOR` deixando um bombsite vazio (`count == 0`) → `CANCEL_SUBGROUP` ou `FALLBACK_SURVIVORS_TO_UTILITY` conforme cobertura remanescente;
  - Perda do único `MID_CONTROL` → nunca dispara rotação improvisada de todos os sobreviventes.
- **Artefatos:** `ct_defensive_quorum_analysis.json`, `ct_degraded_coverage_policy.json`, `ct_member_loss_decision_matrix.json`.

### Fase D — Preempção Individual e Eventos Externos
- Preservar integralmente `ENEMY_VISIBLE_INTERRUPTION`, `DAMAGE_INTERRUPTION` e `CONTACT_INTERRUPTION` distinguindo-as explicitamente de morte, handle inválido, pawn stale, disconnect e cancelamento coletivo.
- Cada preempção individual libera exclusivamente aquele slot (restaurando `Utility AI` com `IsStopping = false` e `ClearNavigation(slot)`), atualiza `CoverageStateHash` e invoca a avaliação defensiva da Fase C.
- **Artefatos:** `ct_individual_preemption_contract.json`, `ct_external_event_team_impact_matrix.json`.

### Fase E — Navegação Full-Route Waypoint-a-Waypoint CT
- Substituir integralmente no caminho CT qualquer condução direta (`current position → final spot`) por:
  `current NavArea → certified CT phase route → ordered NavAreas → portal midpoints/traversal → waypoint progression → defensive staging → final CT spot → V4→V3 handoff`.
- Reutilizar `NavMeshGraph`, `PositioningV3SegmentCertifier` (`MinPortalWidthUnits = 24.0u`), `PositioningV4CorridorSteeringController` e `NativeCcsBotLocomotionBridge.ApplyIsolatedMoveTo`, **sem** aplicar override/configuração `B Apps` exclusiva de TR.
- Cada membro CT recebe `CtCertifiedPhaseRoute`: `CtPhaseRouteHash`, `OrderedNavAreas[]`, `PortalSequence[]`, `Waypoints[]`, `DefensiveStagingWaypointIndex`, `FinalSpot`, `RouteDeadlineMs` e `ProgressState`.
- **Artefatos:** `ct_full_route_navigation_contract.json`, `ct_waypoint_progression_contract.json`, `ct_route_component_compatibility_matrix.json`.

### Fase F — Modelo de Timing e Deadlines CT Baseados em Rota (Sem Aumentar `18.0s`)
- Calcular para cada um dos 18 spots CT certificados: comprimento NavMesh, comprimento físico, número de portais/curvas/mudanças verticais, `P50`, `P90`, `P95`, máximo certificado e compatibilidade estrita com o limite congelado de `18.0s` (proibido aumentar o limite; qualquer rota acima do envelope congelado é rejeitada no planner).
- Classificar os 2 episódios `CT_GLOBAL_DEADLINE_EXCEEDED` com `UNKNOWN = 0` entre as 6 classes contratuais (`DEADLINE_CAUSED_BY_DIRECT_STEERING`, `DEADLINE_CAUSED_BY_ROUTE_LENGTH`, `DEADLINE_CAUSED_BY_STUCK`, `DEADLINE_CAUSED_BY_CHOKE_WAIT`, `DEADLINE_CAUSED_BY_WEAPON`, `DEADLINE_CAUSED_BY_INVALID_PROGRESS`).
- **Artefatos:** `ct_route_timing_model.json`, `ct_deadline_episode_replay.json`.

### Fase G — Replay Offline dos 30 Rounds do `Canary30`
- Clones independentes comparando `STAGE2_CANARY_BASELINE`, `MEMBER_ONLY_RELEASE`, `DEGRADED_DEFENSE_POLICY`, `WAYPOINT_FULL_ROUTE` e `COMBINED_STAGE2_R1`.
- Exigir: `14/14` `CT_BOT_INVALID_OR_DEAD` classificados, zero cancelamento coletivo automático por morte individual, `100%` liberação de recursos de membros perdidos (`0` stale owners, `0` orphan reservations, `0` duplicate destinations, `0` abandono duplo de sites), `2/2` deadlines resolvidos por rota certificada (ou spot rejeitado), handoff controlável projetado `>= 80.0%`, cleanup `100%` e zero nova violação.
- **Artefatos:** `ct_stage2_r1_canary_replay.json`, `ct_stage2_r1_impact_comparison.json`.

### Fase H — Decisão Pré-Código R1
- Emitir em `pre_code_stage2_r1_decision.json` **exatamente uma** das 8 decisões:
  `V4_CT_STAGE2_R1_IMPLEMENTATION_APPROVED` *(única que autoriza I–K)*, `V4_CT_MEMBER_LOSS_POLICY_INSUFFICIENT`, `V4_CT_DEGRADED_COVERAGE_UNSAFE`, `V4_CT_ROUTE_NAVIGATION_INSUFFICIENT`, `V4_CT_ROUTE_DEADLINE_INSUFFICIENT`, `V4_CT_CANARY_REPLAY_BELOW_GATE`, `V4_CT_STAGE2_R1_REGRESSION_RISK`, `V4_CT_STAGE2_R1_AUDIT_INCONCLUSIVE`.

---

## 4. Mudanças Propostas Condicionais (Fases I–J — Somente se Fase H Aprovar)

### Backup Pré-Patch (`10/10` Backups)
- Confirmar `cs2.exe = 0`, `Repo DLL == Server DLL == R8`, `9/9` backups íntegros; gerar `backups/CsBotManager.dll.stage2_pre_r1_candidate.bak` com `/p:SkipCsBotDeploy=true` (`10/10` backups) e registrar autorização/diff/rollback em `pre_patch_stage2_r1_authorization.json`.

### Arquivos C# e Ferramentas Propostos
- **[NEW] `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtRouteNavigator.cs`**: construtor e navegador waypoint-a-waypoint/portal-a-portal sobre `NavMeshGraph` (`MinPortalWidthUnits = 24.0u`, `CtCertifiedPhaseRoute`, `CtPhaseRouteHash`, avanço progressivo de `WaypointIndex` sem jamais usar destino final direto enquanto houver waypoints intermediários, detecção de progresso e stuck por membro).
- **[MODIFY] `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtFullTeamContracts.cs`**: adicionar `CtMemberLossKind` (`MEMBER_DEAD`, `PAWN_HANDLE_STALE`, `MEMBER_INVALID_TRANSIENT`, `MEMBER_DISCONNECTED`, `COMBAT_PREEMPTION`), `CtDegradedExecutionIdentity` (`CtDegradedExecutionId`, `ParentCtTeamPlanHash`, `ActiveMemberSetHash`, `LostMemberSetHash`, `CoverageStateHash`), `CtDegradedPolicyDecision`, `CtCertifiedPhaseRoute` e `RecordTickTrace` em `PositioningV4CtTelemetryLogger` (`positioning_v4_ct_tick_trace.jsonl`).
- **[MODIFY] `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtFullTeamPlannerAndCoordinator.cs`**:
  - Integrar certificação de rota waypoint-a-waypoint no `BuildFreezeTimePlan` (rejeitando qualquer rota cujo tempo certificado exceda `18.0s` sem aumentar o deadline);
  - Implementar `HandleMemberLostOrInvalid(int slot, int tick, CtMemberLossKind kind, bool alreadyHandedOffToV3)` com tombstone, liberação atômica dos 10 recursos, emissão de `V4_CT_MEMBER_REMOVED`, criação de `CtDegradedExecutionIdentity` e decisão da Fase C (`CONTINUE_DEGRADED_DEFENSE` / `CANCEL_SUBGROUP` / `CANCEL_FULL_TEAM` / `FALLBACK_SURVIVORS_TO_UTILITY`);
  - Substituir o alvo de movimento em `EvaluateBotTick` pelo próximo waypoint certificado (nunca coordenada final direta).
- **[MODIFY] `src/CsBotManager/PositioningV4/CtFullTeam/CsBotManagerPlugin.PositioningV4CtFullTeam.cs`**:
  - Substituir o cancelamento coletivo em `if (bot == null || !bot.IsValid || !bot.PawnIsAlive || pawn == null || pos == null)` por chamada a `HandleMemberLostOrInvalid(...)`, liberando apenas o slot perdido quando a política retornar `CONTINUE_DEGRADED_DEFENSE` (e restaurando todos os sobreviventes apenas se retornar `CANCEL_FULL_TEAM` / `FALLBACK_SURVIVORS_TO_UTILITY`);
  - Passar `NavMeshGraph.Default` para certificação de rotas em `TryStartPositioningV4CtFullTeamOnFreezeEnd` e gravar `RecordTickTrace`.
- **[MODIFY] `tests/CsBotManager.Tests/PositioningV4CtFullTeamStage2Tests.cs`**: adicionar os 25 novos testes R1 (TDD: validar pré-patch **RED** → pós-patch **GREEN**) cobrindo todos os cenários da Fase J.
- **[NEW] `tools/positioning_v4_stage2_r1_resilience/run_offline_phases_a_to_h.py`** e **`run_live_validation_stage2_r1.py`**: pipeline offline A–H e runner live progressivo da Fase K.
- **ZERO alteração em:** Stage 1 (`TR_TWO_BOT`), `TR_SINGLE`, `V3`, CT baseline, `NavMesh`, `MapProfile`, `ONNX`, datasets, thresholds ou runner 2B.14.

---

## 5. Plano de Verificação, Validação Live Progressiva (Fase K–L) e Rollback

### Fase J — Testes Automatizados e Regressão (`NEW_REGRESSION = 0`)
```powershell
dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj --filter "FullyQualifiedName~PositioningV4CtFullTeamStage2Tests|FullyQualifiedName~PositioningV4|FullyQualifiedName~MovementAuthority|FullyQualifiedName~PositioningV3Ct" --nologo --verbosity minimal
dotnet build src/CsBotManager/CsBotManager.csproj -c Release --nologo -v minimal
python tools/positioning_v4_2b14_playtest/run_canonical_tests.py
```
Confirmar `0` falhas, `0` skipped, `NEW_REGRESSION = 0`, `Repo DLL == Server DLL`, `10/10` backups intactos, flags default `OFF` e `cs2.exe = 0`.

### Fase K — Revalidação Live Progressiva (Parada no Primeiro Gate Vermelho)
1. **`Shadow5`:** `>= 5` planos CT 5/5 com rotas waypoint-a-waypoint, member-loss shadow, `CtDegradedExecutionIdentity` shadow, `0` comandos físicos, `0` impacto.
2. **`Smoke5`:** `5/5` commit, 5 owners, rotas waypoint-a-waypoint, resource release, cleanup `0` resíduo, `0` crash.
3. **`Diagnostic20`:** `A/Mid/B`, rotas completas, handoff `>= 80%`, `>= 2` planos completos, `0` cancelamento coletivo automático por morte individual, `0` abandono duplo, `0` destino duplicado, `0` `knife_at_risk`, `0` timeout controlável, `0` stuck não recuperado, `0` partial commit, `0` resíduo *(máx. 1 reparo localizado somente para defeito novo reproduzível da R1)*.
4. **`Canary30` (30 rounds fixos):** `>= 12` rounds CT inicialmente `5/5`, member-loss handling correto, handoff `>= 80%` das oportunidades controláveis resolvidas, `>= 4` planos completos, `0` collective cancel indevido, `0` hard-block violation, `0` resíduo.
5. **`Validation60` (60 rounds fixos — somente com `Canary30` verde):** `>= 25` rounds inicialmente `5/5`, `>= 2/3` janelas de 20 rounds com `>= 5` planos, handoff `>= 80%`, `>= 8` planos completos, member cleanup `100%`, `0` collective cancel indevido, `0` partial commit, `0` destino duplicado, `0` `knife_at_risk`, `0` timeout controlável, `0` ownership gap, `0` dual owner, `0` abandono simultâneo, `0` resíduo, `csbot-report-skeptic --strict = PASS`, `cs2.exe = 0`.

### Fase L — Veredito Final, Rollback e Parada Obrigatória
- Emitir exatamente um veredito: `POSITIONING_V4_CT_FULL_TEAM_APPROVED`, `POSITIONING_V4_CT_FULL_TEAM_LIVE_BLOCKED`, `POSITIONING_V4_CT_FULL_TEAM_REGRESSION_BLOCKED` ou `POSITIONING_V4_CT_FULL_TEAM_VALIDATION_INCONCLUSIVE`, separando explicitamente: `initial defense`, `full-route deployment`, `holds`, `rotations`, `member-loss resilience`, `degraded continuation`, `retake = shadow-only`, `defuse = shadow-only`, `save = shadow-only`, `aim quality = not instrumented`, `human homologation = not executed`.
- **Rollback imediato** (restaurando DLL R8 `1bb4645085ce2f350e3b20214bbf442d6114e83133f6d313f9ab7e71f2b86626` em repo/servidor, flags `OFF`, `10/10` backups verificados, logs preservados, `cs2.exe = 0`) diante de qualquer gatilho de regressão ou violação de segurança.
- **Autonomia e Parada Final:** após aprovação deste plano, executar autonomamente Fases A–H offline e, se Fase H emitir `V4_CT_STAGE2_R1_IMPLEMENTATION_APPROVED`, executar I–L parando no primeiro gate vermelho. Mesmo com `POSITIONING_V4_CT_FULL_TEAM_APPROVED`, selar Stage 2-R1, rodar `csbot-report-skeptic --strict`, confirmar `cs2.exe = 0` e **parar** sem iniciar Stage 3 (TR full-team), 2v2, 5v5, soak, homologação humana, mira completa, promoção para produção ou `git commit`/`git tag`.
