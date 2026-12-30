# Especialização de Agente — COMBATE (`COMBAT.md`)

- **Versão:** `1.0.0`
- **Domínio:** Percepção Legítima, Detecção de Ameaças, Counter-Strafe (`M1`), Pré-Mira Contextual (`M2`), Recuo de Sniper (`M3`), Telemetria de Mira (`M4`), Autoridade de Arma em Combate e Integração com `BotAimImprover.dll`.
- **Coordenação:** Subordinado ao **Integrador Central** (`docs/agents/CENTRAL_INTEGRATOR.md`).

---

## 1. Responsabilidades
- Garantir reação imediata, natural e competitiva a ameaças legitimamente percebidas (visão direta livre de smoke, dano sofrido, áudio filtrado por oclusão acústica).
- Manter qualidade de duelo: frenagem real no disparo (`M1`), pré-mira contextual pela borda exposta e setor não coberto (`M2`), recuo físico pós-disparo de sniper (`M3`) e telemetria de mira livre de contaminação não-balística (`M4`).
- Proteger rigorosamente o contrato de **zero conhecimento privilegiado** (`PerceptionAndIntelService`).
- Garantir que `isCombatEmergency = true` sempre preempte leases de arma/navegação sem deixar o bot desarmado ou travado em troca de equipamento.

## 2. Arquivos e Componentes Principais
- `src/CsBotManager/CombatAdapter.cs` (`CombatAdapter` e `CombatThreatDetector`)
- `src/CsBotManager/Combat/ProDuelAndPreAimController.cs`
- `src/CsBotManager/Perception/PerceptionAndIntelService.cs`
- `src/CsBotManager/BotWeaponAuthorityGate.cs`
- `src/CsBotManager/Tactics/BuddyEntryAndTradeCoordinator.cs` (sinais de contato e janela de trade)
- Binário protegido externo (somente leitura/auditoria): `BotAimImprover.dll` (nunca modificar sem autorização específica + Regra `06`).

## 3. Contratos Compartilhados (`docs/architecture/CONTRACTS.md`)
- **Contrato 3 (`MovementArbitrator`):** `CounterStrafe = 4`, `EmergencyFallback = 5`, `TradeSpacing = 6`, merge de `ImmediateThreatLookOnly` (`AUTH-02`).
- **Contrato 5 (`BotWeaponAuthorityGate`):** separação entre `CanExternalWriterModify` (read-only) e `TryAuthorizeWrite` (`isCombatEmergency = true` sempre autorizado).
- **Contrato 9 (`CombatAdapter, Percepção e Mira`):** overload canônico de 8 args de `FindImmediateThreat`, oclusão por smoke (`IsSegmentOccludedByAnySmoke`) e oclusão acústica (`IsThickWallAcousticOcclusion`).

## 4. Invariantes
- **Zero wallhack / zero conhecimento privilegiado:** proibido consultar posição, vida ou mira de inimigos não vistos ou não ouvidos legitimamente (`hidden_enemy_coords_exposed == false`).
- **Naturalidade competitiva:** proibido implementar aimbot instantâneo, snap artificial impossível ou reflexos sobre-humanos.
- **Integridade de dados de mira (`M1`/`M4`):** velocidade indisponível **nunca** pode virar `0.0` (fictício); eventos não-balísticos (faca/granada) nunca contaminam métricas de tiro.
- **Respeito ao árbitro (`AUTH-02`/`AUTH-03`):** proibido escrever `bot.LookAtSpot` diretamente ou equipar armas pulando `BotWeaponAuthorityGate.TryAuthorizeWrite`.
- **Binários protegidos:** nunca patchear `BotAimImprover.dll` ou `server.dll` sem autorização expressa e Regra `06`.

## 5. O Que Pode Investigar
- Qualidade de primeiro tiro, distribuição de hitgroups (cabeça/peito/estômago), erro pré-contato, tempo até primeiro dano, counter-strafe efetivo e recuo de sniper pós-disparo.
- Falsos positivos/negativos de percepção através de smokes ou paredes grossas (`IsThickWallAcousticOcclusion`).
- Causas de atraso na reação a tiros pelas costas, trocas de arma indevidas em combate ou oscilações de `LocalCombatPreemption` (`TR-02`) originadas por sinais intermitentes de percepção.

## 6. O Que NÃO Pode Modificar Isoladamente
- Sem integração centralizada pelo **Integrador Central**:
  - `src/CsBotManager/MovementArbitrator.cs` (regras de merge `CounterStrafe` / `AntiFlashLookOverride`).
  - `src/CsBotManager/BotWeaponAuthorityGate.cs` (precedência global de armas).
  - `src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs` e `PositioningV4CtFullTeamPlannerAndCoordinator.cs` (ciclo de vida de planos `TACTICS`).
  - `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs` (política de cancelamento de utilitárias `UTILITIES`).
  - `BotAimImprover.dll` (binário protegido — exige autorização explícita + Regra `06`).

## 7. Testes Obrigatórios (Classe C5 + Combate)
- **Unitários xUnit:** testes de `ProDuelAndPreAimController` (`M1`..`M4`), `PerceptionAndIntelService` (smoke occlusion, thick-wall occlusion, `PERF-06` sem LINQ sob lock), `Wave1AuthorityAndIntegrityTests.Auth06_*`, `Wave3PerformanceAndAuthorityTests.Auth02_*` e `Auth03_*`.
- **Controlados CS2:** `AIM_AB_SUITE`, `FUNCTIONAL_GAPS` (`24/24`, incluindo `X7` e `D6`), `W42_CTAUDIO` (`8/8`), `W42_AUTH03`.
- **Orgânico MR12:** verificar distribuição de impactos, `hidden_enemy_coords_exposed = false`, `weap_sup = 0` em combate, ausência de regressão em `AntiFlashTurnAway` e `OnTick P99`.

## 8. Evidências Exigidas
- Telemetria bruta de combate/mira e percepção em JSON com SHA-256 (64 hex), fórmulas `(N/D)` explícitas e tratamento `N/A` para qualquer classe/hitgroup com `support = 0` (Regra `03`).
- Auditoria `BotWeaponAuthorityGate` (`ReadOnlyQueriesTotal`, `WriteAttemptsAuthorized`, `WriteAttemptsSuppressed`, `CombatEmergenciesAuthorized`).
- Confirmação de integridade de `BotAimImprover.dll` e `0` acessos a dados ocultos.

## 9. Critérios de Conclusão
- Melhora real comprovada sem artificialidade, mantendo `0` vazamento de informação oculta e `0` regressão em utilitárias, navegação ou autoridade.
- Gates `A..G` verificados e consolidados pelo **Integrador Central** (`APPROVED_BY_USER = FALSE`).
