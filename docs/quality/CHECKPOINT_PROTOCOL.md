# CsBot — Protocolo de Checkpoints Persistentes e Separação de Contexto (`CHECKPOINT_PROTOCOL.md`)

- **Versão:** `1.0.0`
- **Rótulo de revisão:** `AGENT_REVIEWED` (`APPROVED_BY_USER = FALSE`).
- **Finalidade:** Garantir continuidade sem perda de contexto, sem regressões e sem poluição da janela de contexto entre sessões longas, compactações (`/compact`) e trocas de frente de trabalho.

---

## 1. Separação Obrigatória em 4 Camadas de Contexto

Nunca misturar regras permanentes, contratos técnicos, estado volátil de execução e histórico acumulado em um único arquivo gigante.

| Camada | Natureza | Fonte Canônica no Repositório | Política de Carregamento |
|---|---|---|---|
| **1. `REGRAS PERMANENTES`** | Invariantes de governança, segurança, autoridade, evidência e parada | `AGENTS.md` + `.agents/rules/01..16*.md` | Carregada automaticamente (`always_on`). Deve permanecer curta e estável. |
| **2. `CONTRATOS ARQUITETURAIS`** | Produtores, consumidores, precedências, fluxos, especializações e gates | `docs/architecture/CONTRACTS.md`, `docs/architecture/SYSTEM_MAP.md`, `docs/quality/VALIDATION_GATES.md`, `docs/agents/*.md` | Carregada **sob demanda** conforme o domínio da tarefa (Regra `12`). |
| **3. `ESTADO ATUAL DA EXECUÇÃO`** | Snapshot objetivo da missão/onda ativa: baseline, diffs, testes, evidências e próximo passo exato | `reports/melhorias_pro/<escopo>/execution_checkpoint.json` (ou equivalente por missão) | Lida no início da retomada e atualizada a cada marco relevante. |
| **4. `HISTÓRICO DE PROBLEMAS`** | Registro cumulativo e não-destrutivo de todas as ondas, achados, métricas e pendências residuais | `CsBot_Master_Issues_Tracker.md` + relatórios canônicos `CsBot_*.md` | Atualizada no fechamento de cada missão; nunca sobrescrever histórico anterior. |

---

## 2. Campos Obrigatórios de Todo Checkpoint Persistente

Todo checkpoint de missão (em JSON estruturado, opcionalmente acompanhado de resumo curto no relatório canônico) **DEVE** conter os 9 campos abaixo:

1. **`baseline_and_hashes`**:
   - Versão/commit Git, estado do working tree, caminho relativo + tamanho em bytes + SHA-256 completo (64 hex) da `CsBotManager.dll` (local e servidor, `deploy_parity`), backup Regra `06` e status dos artefatos protegidos (`N/D`).
2. **`mission_objective`**:
   - Escopo autorizado explícito, escopo explicitamente fora da missão e veredito-alvo.
3. **`changes_made`**:
   - Lista de arquivos modificados/criados (caminhos relativos), resumo cirúrgico da mudança e classificação (`DOCUMENTATION`, `PRODUCTION_CODE`, `TEST_ONLY`, `HARNESS`).
4. **`architectural_decisions`**:
   - Decisões tomadas com justificativa causal, contratos consultados (`CONTRACTS.md`) e alternativas descartadas (incluindo itens `NO_CHANGE_JUSTIFIED`).
5. **`tests_executed`**:
   - Comandos exatos reproduzíveis, contagens `(N/D)`, classificação (`UNIT`, `CONTROLLED`, `ORGANIC_MR12`), e verificação de cobertura por classe de comportamento (`GATE D`).
6. **`evidence`**:
   - Caminhos relativos dos artefatos brutos (`.json`, `.jsonl`, `.md`), SHA-256 completo (64 hex), rótulo de natureza do dado (`REAL`, `SIMULATED`, `TEMPLATED`, `SYNTHETIC`, `INFERRED`) e fórmulas `(N/D)`.
7. **`problems_found`**:
   - Defeitos, regressões, artefatos de harness ou riscos descobertos durante a execução, classificados por severidade (`P0`..`P3`) e ID do tracker.
8. **`pending_items`**:
   - Pendências ainda abertas (distinguindo `IMPLEMENTED`, `CONTROLLED_VALIDATED`, `ORGANIC_VALIDATED`, `PARTIALLY_VALIDATED`, `RESIDUAL_OPEN`, `HUMAN_HOMOLOGATED = NENHUM`).
9. **`next_action`**:
   - Próxima ação objetiva recomendada após aprovação humana (Regra `08`), indicando especialista(s) envolvido(s) e gate de entrada.

---

## 3. Modelo Canônico de Checkpoint (`execution_checkpoint.json`)

```json
{
  "schema_version": "csbot_checkpoint_v1",
  "updated_at": "YYYY-MM-DDTHH:MM:SS-03:00",
  "review_label": "AGENT_REVIEWED",
  "approved_by_user": false,
  "verdict": "IN_PROGRESS | PASS | PARTIAL | BLOCKED | FAIL",
  "baseline_and_hashes": {
    "git_head": "<commit>",
    "dll_local_path": "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll",
    "dll_sha256": "<64-hex>",
    "deploy_parity": true,
    "rule06_backup_path": "<repo-relative-path>",
    "protected_artifacts_intact": "20/20"
  },
  "mission_objective": {
    "authorized_scope": [],
    "out_of_scope": []
  },
  "changes_made": [
    {
      "path": "<repo-relative-path>",
      "category": "PRODUCTION_CODE | TEST_ONLY | DOCUMENTATION",
      "summary": "<resumo cirurgico>"
    }
  ],
  "architectural_decisions": [
    {
      "id": "DEC-01",
      "decision": "<decisao>",
      "rationale": "<causa-raiz / contrato>",
      "rejected_alternatives": []
    }
  ],
  "tests_executed": [
    {
      "suite": "<nome>",
      "kind": "UNIT | CONTROLLED | ORGANIC_MR12",
      "command": "<comando reproduzivel>",
      "passed": 0,
      "total": 0,
      "status": "PASS | PARTIAL | FAIL"
    }
  ],
  "evidence": [
    {
      "path": "<repo-relative-path>",
      "sha256": "<64-hex>",
      "data_nature": "REAL | SIMULATED | SYNTHETIC | INFERRED",
      "key_metrics": {}
    }
  ],
  "problems_found": [
    {
      "tracker_id": "<ID>",
      "severity": "P0 | P1 | P2 | P3",
      "description": "<fato observado>",
      "status": "OPEN | FIXED | MITIGATED"
    }
  ],
  "pending_items": [],
  "next_action": {
    "requires_user_approval": true,
    "recommended_step": "<proxima investigacao/acao>",
    "specialists_needed": [],
    "entry_gate": "GATE_A"
  }
}
```

---

## 4. Protocolo de Retomada de Sessão (Anti-Bloat)

Ao iniciar ou retomar uma sessão no CsBot:
1. `AGENTS.md` já estará ativo automaticamente (não reler integralmente).
2. Ler apenas o `execution_checkpoint.json` da missão ativa (ou a seção mais recente do `CsBot_Master_Issues_Tracker.md`).
3. Abrir **somente** o(s) documento(s) de especialização em `docs/agents/*.md` e as seções relevantes de `docs/architecture/CONTRACTS.md` necessários para o escopo autorizado.
4. Nunca despejar logs extensos ou múltiplos relatórios legados no contexto (Regras `12`, `15` e `16`).
5. Ao encerrar qualquer missão, atualizar o checkpoint + `CsBot_Master_Issues_Tracker.md` + relatório canônico único e **parar aguardando aprovação humana** (Regra `08`).
