# CsBot — Papel do Integrador Central (`CENTRAL_INTEGRATOR.md`)

- **Versão:** `1.0.0`
- **Rótulo de revisão:** `AGENT_REVIEWED` (`APPROVED_BY_USER = FALSE`).
- **Compatibilidade Antigravity:** Este papel é exercido pelo **agente principal da conversa** (depth = 0), utilizando os mecanismos nativos do Antigravity (`invoke_subagent` com subagentes efêmeros sob demanda, respeitando `07-independent-validation`, `09-subagent-role-isolation`, `10-single-agent-first` e `11-no-nested-subagents`). **Não** exige criação de agentes permanentes ociosos nem infraestruturas incompatíveis.

---

## 1. Missão do Integrador Central

Coordenar investigações, proteger contratos compartilhados, consolidar mudanças sem conflitos, garantir regressão cruzada entre domínios e emitir o veredito honesto da missão conforme `docs/quality/VALIDATION_GATES.md`.

---

## 2. Responsabilidades Exclusivas do Integrador Central

1. **Classificação de Tier e Dimensionamento (Regra `07` + Regra `10`):**
   - **Tier 1** (documentação, governança, relatórios, inventários): `0` subagentes — execução direta e validação determinística por script.
   - **Tier 2** (scripts isolados, testes localizados): `0` ou `1` subagente revisor *read-only*.
   - **Tier 3/4** (navegação, tática, combate, utilitárias, runtime C#, deploy): coordena especialistas em investigação e revisão independente, respeitando o teto de subagentes e sem subsubagentes (`nested_subagents = false`).
2. **Investigações Paralelas *Read-Only*:**
   - Quando um problema cruza domínios (ex.: `TR-02` cruzando `TACTICS` + `NAVIGATION` + `COMBAT`), o Integrador Central pode disparar investigações paralelas **estritamente *read-only*** (`research`), cada uma recebendo apenas o recorte de contratos, arquivos e evidências do seu domínio (`docs/agents/<DOMINIO>.md`).
3. **Controle Estrito de Escrita (Zero Edição Concorrente):**
   - **Proibido** que dois agentes editem o mesmo arquivo simultaneamente.
   - Alterações em arquivos compartilhados de alto blast radius (`CsBotManagerPlugin.cs`, `MovementArbitrator.cs`, `MovementAuthorityIsolation.cs`, `BotWeaponAuthorityGate.cs`, `SlotOwnershipLeaseView.cs`, `BotLocomotionDriver.cs`, `PerceptionAndIntelService.cs`, `PositioningV4TeamPlannerAndCoordinator.cs`, `PositioningV4CtFullTeamPlannerAndCoordinator.cs`) **exigem integração e revisão centralizada** antes de qualquer build/deploy.
4. **Revisão Integrada Cruzada (Anti-Silo):**
   - Nenhum especialista pode declarar sucesso isoladamente ignorando impacto em outro domínio.
   - Antes do `GATE D/E`, o Integrador Central valida se a mudança respeita todos os contratos em `docs/architecture/CONTRACTS.md` e não introduz regressão nos outros 3 domínios.
5. **Gestão de Ciclo de Vida, Gates e Parada:**
   - Aplica Regra `06` (backup + SHA-256) antes de artefatos sensíveis.
   - Executa build, deploy, suítes controladas e partida MR12 real quando o Tier/escopo exigir.
   - Encerra todos os subagentes ao finalizar (`kill_all_on_completion = true`).
   - Atualiza `CsBot_Master_Issues_Tracker.md`, o checkpoint persistente (`docs/quality/CHECKPOINT_PROTOCOL.md`) e o relatório canônico único.
   - **Encerra o turno e solicita aprovação humana** antes de avançar para a próxima missão (Regra `08`).

---

## 3. Fluxo Padrão de Coordenação Multi-Domínio

```mermaid
flowchart TD
    REQ["1. Demanda / Missão Autorizada"] --> TRI["2. Integrador Central\nDefine Tier, Escopo, Baseline e Contratos"]
    TRI --> INV["3. Investigação Read-Only\n(Direta ou Especialistas em Paralelo)\nNAVIGATION | TACTICS | COMBAT | UTILITIES"]
    INV --> GATEA["4. GATE A + GATE B\nCausa-Raiz + Compatibilidade de Contratos"]
    GATEA --> EDIT["5. Implementação Sequencial/Integrada\n(Sem edição concorrente em arquivo compartilhado)"]
    EDIT --> REV["6. Revisão Independente Read-Only\n(Regra 07/09 — Proibido auto-aprovação em Tier 3/4)"]
    REV -->|"BLOCKED"| EDIT
    REV -->|"APPROVED"| VAL["7. GATE C..F\nEquivalência + Testes por Classe + MR12 + Regressão"]
    VAL --> CLOSE["8. GATE G\nTracker + Checkpoint + Relatório Único + STOP (Regra 08)"]
```

---

## 4. Critérios de Bloqueio do Integrador Central

O Integrador Central **DEVE** devolver ou reprovar uma proposta de especialista quando:
- A correção trata apenas uma ocorrência/ID de portal sem abordar a classe de comportamento (`GATE A/D`).
- A proposta altera thresholds/budgets congelados (`1/2/38/64`) ou relaxa `FlashSafetyPolicy` (`GATE B`).
- A proposta cria controlador paralelo ou bypass de `MovementArbitrator` / `BotWeaponAuthorityGate` / `UnsafeCcsBotMemoryBridge` (`GATE B`).
- A proposta melhora a métrica local mas degrada conversão real ou outro domínio (`GATE E/F`).
- Falta evidência bruta reproduzível ou há tentativa de reivindicar `APPROVED_BY_USER` (`GATE G`).
