# CsBot — Correções Arquiteturais de Autoridade e Segurança

**Data (UTC):** 2026-12-30  
**Status global:** `IMPLEMENTED_UNVALIDATED`  
**Natureza dos dados:** `INFERRED` (análise estática + diff local, sem partida CS2)

---

## 1) Baseline, escopo e trilha de auditoria

### Baseline pré-edição
- Arquivo: `reports/correcoes_autoridade_baseline_20261230T211018Z.txt`
- Conteúdo: branch, commit HEAD, `git status --short`, `git diff --stat`

### Diff completo da intervenção
- Arquivo: `reports/correcoes_autoridade_diff_20261230T211552Z.patch`

### Relatório canônico desta entrega
- Arquivo: `CsBot_Correcoes_Arquiteturais_Autoridade_Seguranca.md`

### Comandos executados (reprodutíveis)
```bash
git -C "D:/Projetos/Outhers/CsBot" status --short
git -C "D:/Projetos/Outhers/CsBot" diff > "reports/correcoes_autoridade_diff_20261230T211552Z.patch"
dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj --filter "FullyQualifiedName~UTL03_StandSpotSafetyEvaluator_FailClosedWhenSafetyInputsUnavailableOutsideInternalContext|FullyQualifiedName~ClassifyPostBuySnapshot_DoesNotEscalateToLightBuy_WhenOnlyCarryArmorAndNoFreezeSpend"
```

### Resultado de validação automatizada local
- `dotnet test`: **não executável no ambiente atual** por ausência de dependências externas (`CounterStrikeSharp.API`, `BotControllerApi`) no host local.
- Classificação: `BLOCKED_INSUFFICIENT_EVIDENCE` para execução de testes neste ambiente específico.

---

## 2) Reconstrução de contratos e fronteiras (antes da correção)

## AUTH-LOOK (AUTH-02)
- Contrato-alvo: centralizar escrita efetiva de look/stop via `MovementArbitrator`.
- Escritas diretas identificadas em pontos de alto impacto:
  - callback anti-flash contextual (plugin)
  - preempção de ameaça imediata no CT V4
  - pre-aim no caminho de steering isolado (`NativeCcsBotLocomotionBridge`)

### AUTH-WEAPON (AUTH-03)
- Contrato-alvo: tentativa real de troca de arma deve ser autorizada por `BotWeaponAuthorityGate` (ou marcada explicitamente como já autorizada no writer dono do lease).
- Causa observada: `ForceEquipBestFirearm(..., authorizationChecked: false)` em múltiplos callsites sem validação central obrigatória dentro do próprio método.

### AUTH-STOP
- Contrato-alvo: evitar conflitos de writers concorrentes em `IsStopping`, preferindo intents no arbitrador.
- Causa observada: preempção CT de ameaça imediata fazia escrita direta em `IsStopping=false` fora de arbitragem.

### StandSpotSafetyEvaluator
- Contrato-alvo: não aprovar pré-entrada quando dados críticos de segurança estiverem indisponíveis.
- Causa observada: branch inicial aprovava (`APPROVED_SAFE`) com checker indisponível e/ou ameaças indisponíveis.

### ECON FULL_ECO → LIGHT_BUY
- Contrato-alvo: classificação pós-buy coerente com investimento real no freeze.
- Causa observada: `ArmorCount >= 2` promovia `LIGHT_BUY` mesmo com `SpentDuringFreezeTime = 0`.

---

## 3) Correções cirúrgicas aplicadas

## Item 1 — AUTH-LOOK
**Classificação:** `IMPLEMENTED_UNVALIDATED` (com exceção `NO_CHANGE_JUSTIFIED`)

### Implementado
1. **Anti-flash contextual (plugin)**
   - Removida escrita direta de `LookAtSpot` no callback.
   - Mantido `SetAntiFlashLookOverride(...)` e adicionado apply imediato via `MovementArbitrator.ApplyStandaloneAntiFlashLookIfEligible(...)`.

2. **CT V4 ameaça imediata**
   - Removida escrita direta de `LookAtSpot`.
   - Substituída por `PublishIntent` no `MovementArbitrator` (`EmergencyFallback` + `ReleaseHoldAndRepath` + look sanitizado).

### Exceção legítima mantida (`NO_CHANGE_JUSTIFIED`)
- `MOVEMENT_AUTHORITY_ISOLATION_PREAIM` em `NativeCcsBotLocomotionBridge` permaneceu inalterado por ser caminho de steering isolado/lease canário com objetivo de continuidade física local; mudança ali exigiria alteração estrutural de fronteira de módulo (não cirúrgica).

---

## Item 2 — AUTH-WEAPON
**Classificação:** `IMPLEMENTED_UNVALIDATED`

### Implementado
1. `BotLocomotionDriver.ForceEquipBestFirearm(...)` passou a:
   - exigir autorização automática no `WeaponAuthorityGate` quando `authorizationChecked=false`;
   - abortar escrita e registrar request suprimido se autorização negar.
2. `ForceSwitchToBestCombatWeapon(...)` passou a invocar `ForceEquipBestFirearm(..., isCombatEmergency: true)`.
3. Callsites internos de owner V4 marcados explicitamente como `authorizationChecked: true`:
   - `POSITIONING_V4_TR`
   - `POSITIONING_V4_CT`

### Resultado esperado
- Escritas externas sem lease/autorização explícita deixam de bypassar gate por acidente.

---

## Item 3 — AUTH-STOP
**Classificação:** `IMPLEMENTED_UNVALIDATED`

### Implementado
- No CT V4 (preempção imediata), retirada escrita direta `IsStopping=false`.
- Substituição por intent arbitrado (`ReleaseHoldAndRepath`) no `MovementArbitrator`.

### Efeito arquitetural
- Reduz competição entre writer local CT e writer vencedor do arbitrador no mesmo tick.

---

## Item 4 — StandSpotSafetyEvaluator fail-open
**Classificação:** `IMPLEMENTED_UNVALIDATED`

### Implementado
- Nova política de indisponibilidade de dados:
  - `KnownThreats == null` + **pré-entrada** => `STANDSPOT_SAFETY_DATA_UNAVAILABLE` (fail-closed)
  - checker de oclusão `null` + **pré-entrada** => `STANDSPOT_SAFETY_DATA_UNAVAILABLE` (fail-closed)
  - contexto interno (`post-plant/retake/emergência`) mantém fallback permitido com penalização (`APPROVED_INTERNAL_CONTEXT_SAFETY_DATA_UNAVAILABLE`)
  - `KnownThreats.Count == 0` continua `APPROVED_SAFE`

---

## Item 5 — ECON FULL_ECO → LIGHT_BUY
**Classificação:** `IMPLEMENTED_UNVALIDATED`

### Implementado
- Em `ClassifyPostBuySnapshot(...)`, o gatilho por armadura para `LIGHT_BUY` agora exige investimento real:
  - de: `ArmorCount >= 2`
  - para: `ArmorCount >= 2 && SpentDuringFreezeTime > 0`

### Efeito esperado
- Evita promoção indevida para `LIGHT_BUY` quando a armadura é carry-over sem compra no freeze.

---

## 4) Arquivos alterados

### Código de produção
- `src/CsBotManager/BotLocomotionDriver.cs`
- `src/CsBotManager/CsBotManagerPlugin.cs`
- `src/CsBotManager/EconomyManager.cs`
- `src/CsBotManager/PositioningV4/CsBotManagerPlugin.PositioningV4.cs`
- `src/CsBotManager/PositioningV4/CtFullTeam/CsBotManagerPlugin.PositioningV4CtFullTeam.cs`
- `src/CsBotManager/Utility/StandSpotSafetyEvaluator.cs`

### Testes preparados
- `tests/CsBotManager.Tests/UtilityCoordinationAndSafetyTests.cs`
  - `UTL03_StandSpotSafetyEvaluator_FailClosedWhenSafetyInputsUnavailableOutsideInternalContext`
- `tests/CsBotManager.Tests/EconomyAndIglTests.cs`
  - `ClassifyPostBuySnapshot_DoesNotEscalateToLightBuy_WhenOnlyCarryArmorAndNoFreezeSpend`

### Evidências auxiliares
- `reports/correcoes_autoridade_baseline_20261230T211018Z.txt`
- `reports/correcoes_autoridade_diff_20261230T211552Z.patch`

### Testes unitários/regressão preparados por alteração

| Alteração | Tipo | Estado |
|---|---|---|
| AUTH-LOOK (anti-flash via arbitrador) | Regressão de writer único: validar que callback anti-flash não escreve `LookAtSpot` fora do `MovementArbitrator` e que override continua aplicado no mesmo tick lógico | `PREPARED_NOT_EXECUTED` (depende runtime CS2 + mocks de bot/pawn) |
| AUTH-WEAPON (gate obrigatório em `ForceEquipBestFirearm`) | Unitário de autorização: tentativa com `authorizationChecked=false` e gate negando deve suprimir switch; com emergência deve autorizar | `PREPARED_NOT_EXECUTED` (depende fixture de `CCSPlayerController`/`WeaponServices`) |
| AUTH-STOP (preempção CT via intent) | Regressão de arbitragem: preempção imediata deve publicar intent `EmergencyFallback/ReleaseHoldAndRepath` e evitar escrita direta em `IsStopping` | `PREPARED_NOT_EXECUTED` (depende pipeline de tick/arbitrador integrado) |
| StandSpot fail-open | `UTL03_StandSpotSafetyEvaluator_FailClosedWhenSafetyInputsUnavailableOutsideInternalContext` | `IMPLEMENTED_NOT_EXECUTED_IN_THIS_ENV` |
| ECON FULL_ECO→LIGHT_BUY | `ClassifyPostBuySnapshot_DoesNotEscalateToLightBuy_WhenOnlyCarryArmorAndNoFreezeSpend` | `IMPLEMENTED_NOT_EXECUTED_IN_THIS_ENV` |

---

## 5) Riscos e impactos cruzados

1. **Latência de aplicação de look anti-flash:** migração para caminho arbitrado pode alterar microtiming (não semântica).  
2. **Supressão de switch de arma por gate:** writers antes permissivos agora podem ser suprimidos quando lease/lock estiver ativo (esperado por contrato AUTH-03).  
3. **Seleção de utilidade defensiva:** fail-closed em pré-entrada pode reduzir agressividade quando telemetria estiver indisponível.  
4. **Economia pós-buy:** redução de falsos `LIGHT_BUY` por carry-over de armadura; precisa validação orgânica para confirmar ausência de regressão de calling tático.

---

## 6) Rollback determinístico

1. Restaurar patch completo:
```bash
git -C "D:/Projetos/Outhers/CsBot" apply -R "reports/correcoes_autoridade_diff_20261230T211552Z.patch"
```
2. Conferir árvore:
```bash
git -C "D:/Projetos/Outhers/CsBot" status --short
```
3. Se necessário, restaurar arquivos individualmente do commit anterior:
```bash
git -C "D:/Projetos/Outhers/CsBot" checkout -- <arquivo>
```

---

## 7) Matriz final por item solicitado

| Item da missão | Classificação final |
|---|---|
| 1. AUTH-LOOK | `IMPLEMENTED_UNVALIDATED` (com subcaso explícito `NO_CHANGE_JUSTIFIED` no pre-aim isolado) |
| 2. AUTH-WEAPON | `IMPLEMENTED_UNVALIDATED` |
| 3. AUTH-STOP | `IMPLEMENTED_UNVALIDATED` |
| 4. StandSpotSafetyEvaluator fail-open | `IMPLEMENTED_UNVALIDATED` |
| 5. ECON FULL_ECO → LIGHT_BUY | `IMPLEMENTED_UNVALIDATED` |

---

**Encerramento da fase:** concluído em modo estático (`AGENT_REVIEWED`), sem declarar `PASS`, sem homologação e sem execução de partida. Aguardando validação posterior no ambiente completo do CS2.
