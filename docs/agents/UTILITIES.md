# Especialização de Agente — UTILITÁRIAS (`UTILITIES.md`)

- **Versão:** `1.0.0`
- **Domínio:** Lineups de Smoke/Flash/Molotov/HE, `FlashSafetyPolicy`, `AntiFlashTurnAway`, Utilitárias Contextuais (Ofensivas TR e Defensivas CT), Segurança das Origens de Lançamento e Execução Física Determinística.
- **Coordenação:** Subordinado ao **Integrador Central** (`docs/agents/CENTRAL_INTEGRATOR.md`).

---

## 1. Responsabilidades
- Garantir utilitárias taticamente úteis, coordenadas e fisicamente seguras (smokes iniciais protegidas, flashes coordenadas de abertura/retake, molotovs de execução/pós-plant e HEs contextuais).
- Investigar e resolver as lacunas orgânicas abertas: flashes coordenadas TR (`UTL-01`), diversidade e conversão de utilitárias defensivas CT (`UTL-02`), e segurança/exposição da origem de lançamento `StandSpot` (`UTL-03`), além do ajuste determinístico do harness `W4F4` (`QA-01`).
- Garantir execução física limpa sem replays presos (`stuck_replay = 0`), sem drift anômalo e sem inconsistência física (`FL_ONGROUND`).

## 2. Arquivos e Componentes Principais
- `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs` e `UtilityLineupTaskCoordinator.AuditExport.cs`
- `src/CsBotManager/Utility/DeterministicUtilityThrowCoordinator.cs`
- `src/CsBotManager/Utility/FlashSafetyPolicy.cs`
- `src/CsBotManager/Utility/UtilityLineupCatalog.cs`
- `src/CsBotManager/Utility/UtilityLineupTacticalEvaluator.cs`
- `src/CsBotManager/Utility/UtilityTaskContracts.cs`
- `src/CsBotManager/MapProfiles/de_mirage_lineups.json` *(artefato sensível — Regra `06`)*
- `src/CsBotManager/MapProfiles/cs2_flash_ballistics.json` *(artefato protegido — Regra `06`)*
- `src/CsBotManager/PacingAndFallbackController.cs` (`UpdateExecuteSupportUtilityTick` — interface com `TACTICS`)

## 3. Contratos Compartilhados (`docs/architecture/CONTRACTS.md`)
- **Contrato 3 (`MovementArbitrator`):** `AntiFlashLookOverride` (`SetAntiFlashLookOverride`, `ApplyStandaloneAntiFlashLookIfEligible`, `ClearAntiFlashLookByTask`).
- **Contrato 5 (`BotWeaponAuthorityGate`):** `IsUtilityThrowOrBrakeLocked` protege o lançamento contra troca concorrente de arma, enquanto `isCombatEmergency = true` sempre preempta.
- **Contrato 6 (`SlotOwnershipLeaseView`):** `UtilityThrow (2)` > `V4` > `UtilityTask (6)`, mas sempre abaixo de `BombObjective (1)`.
- **Contrato 8 (`Utility AI`):** `FlashSafetyPolicy` (`MaxSafeAllyBlindDurationSeconds = 0.75f`), `FLASH_THROWER_EXPOSED_OPEN_LOS`, `HE` wall check `140u` + fallback `-14°` *fail-closed*.

## 4. Invariantes
- **Segurança inegociável:** nunca relaxar `MaxSafeAllyBlindDurationSeconds = 0.75f`, nunca remover `FLASH_THROWER_EXPOSED_OPEN_LOS`, nunca desligar checagem de parede frontal em HE (`HE_SAFETY_UNPROVEN_PRESERVED`) e nunca remover checagem de `FL_ONGROUND`.
- **Zero dano/cegueira indevida de aliados:** `0` falsos negativos de flash (`pfn = 0`) e `0` dano amigo por HE.
- **Proteção de lineups e balística (Regra `06`):** nunca modificar `de_mirage_lineups.json` ou `cs2_flash_ballistics.json` sem backup, SHA-256 anterior, justificativa e revalidação de Gate A/B.
- **Cancelamento imediato em combate:** contato inimigo legítimo durante preparo de granada cancela a task e devolve a arma primária ao bot (`X7`).
- **Multi-mapa:** usar `MapUtilityTargetRegistry` (`MAP-05`), nunca reintroduzir fallbacks hardcoded de Mirage.

## 5. O Que Pode Investigar
- Motivos de rejeição, bloqueio ou não-conversão orgânica de flashes TR (`UTL-01`) e utilitárias defensivas CT (`UTL-02`), usando os JSONLs de auditoria (`flash_safety_policy`, `he_contextual_audit`, `ct_audio_defense_audit`, telemetria de tasks).
- Exposição tática de `StandSpot` (visibilidade inimiga conhecida / falta de cobertura) durante aproximação e frenagem (`UTL-03`).
- Tempo de aproximação, ETA e falhas `OUTSIDE_LINEUP_ORIGIN` sem relaxar tolerâncias físicas.
- Higiene de harness em cenários de utilitária (`W4F4` selecionando portador de C4 — `QA-01`).

## 6. O Que NÃO Pode Modificar Isoladamente
- Sem integração centralizada pelo **Integrador Central**:
  - `src/CsBotManager/MovementArbitrator.cs` (pipeline de `AntiFlashLookOverride` e prioridades).
  - `src/CsBotManager/BotWeaponAuthorityGate.cs` (locks de arma).
  - `src/CsBotManager/BotLocomotionDriver.cs` e `CsBotManagerPlugin.cs` (agendamento no `OnTick` e locks de objetivo C4).
  - `src/CsBotManager/MapProfiles/de_mirage_lineups.json` e `cs2_flash_ballistics.json` (exigem Regra `06` + revalidação completa).
  - `BotController.dll` / `BotControllerApi.dll` / `BotControllerImpl.dll` (binários protegidos).

## 7. Testes Obrigatórios (Classe C4 + Regressão)
- **Unitários xUnit:** `CompetitiveAimUtilityClosureTests` (incluindo `F2_F3_WallObstructionCallback_*`), `PlantZoneAndUtilityApproachTests`, testes de `FlashSafetyPolicy`, `AntiFlashLookOverride` e `MapUtilityTargetRegistry`.
- **Controlados CS2:** `WAVE4_FLASH_SUITE` (`4/4 PASS` repetível), `FUNCTIONAL_GAPS` (`24/24`, incluindo `X7`), cenários de CT defensive utility e smoke TR/CT.
- **Orgânico MR12:** comprovar lançamentos, detonações e efeito tático real (`smoke`, `flash`, `molotov`, `HE`), mantendo `0` aliados cegados acima do limite, `0` dano HE amigo, `0` `stuck_replay`, `0` inconsistência física.

## 8. Evidências Exigidas
- Relatórios brutos de utilitárias (`requested`, `started`, `confirmed`, `detonated`, `effective`, `stuck_replay`, `physical_inconsistency`, `max_origin_drift`, `allies_blinded`, `enemies_blinded`, `max_ally_blind_s`, `he_friendly_damage`) com SHA-256 completo (64 hex) e fórmulas `(N/D)`.
- Provas de preservação de hashes dos arquivos de lineups/balística (`Regra 06`).

## 9. Critérios de Conclusão
- Melhora real na utilidade tática (taxa de conversão/diversidade/segurança de origem) **sem** qualquer relaxamento de `FlashSafetyPolicy` ou regressão física.
- Gates `A..G` validados e consolidados pelo **Integrador Central** (`APPROVED_BY_USER = FALSE`).
