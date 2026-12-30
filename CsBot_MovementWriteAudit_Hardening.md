# CsBot — MovementWriteAudit Hardening (Otimização de Hot Path)

**Data:** 2026-12-30  
**Escopo:** otimização **exclusiva** de `MovementWriteAudit` para reduzir alocações e contenção em caminhos de 64 Hz, preservando semântica diagnóstica.

**Status:** `IMPLEMENTED_UNVALIDATED`

---

## 1) Arquivo alterado

- `src/CsBotManager/Telemetry/MovementWriteAudit.cs`

Nenhum outro subsistema foi alterado nesta etapa.

---

## 2) Problema observado (antes)

No desenho anterior, havia custos recorrentes por tick:

1. **Strings dinâmicas por chamada**
   - `BuildWriterKey(...)` + interpolação para `RecordLookAtWrite`/`RecordForceEquipRequest`.
   - composição dinâmica adicional em `RecordIsStoppingWrite`.
   - composição de par de sobrescrita `"{prev}=>{key}"` em transições.

2. **Atualização de contador por `AddOrUpdate` em `ConcurrentDictionary<string,long>`**
   - maior contenção e custo de merge em hot path.

---

## 3) Otimização implementada

## 3.1 Catálogos de chaves estáveis (sem string nova por tick)
Foram introduzidos caches concorrentes:

- `_baseKeyCatalog: (Writer, Authorized, Path) -> string`
- `_isStoppingKeyCatalog: (Writer, Authorized, Path, Value) -> string`
- `_pairKeyCatalog: (Prev, Curr) -> string`

Comportamento:
- a string de chave é montada **apenas no primeiro uso** da combinação;
- chamadas subsequentes reutilizam a mesma referência estável.

## 3.2 Contadores com `CounterCell` + `Interlocked`
Substituição de `ConcurrentDictionary<string,long>.AddOrUpdate(...)` por:

- `ConcurrentDictionary<string, CounterCell>`
- incremento por `Interlocked.Increment(ref cell.Value)`

Isso reduz contenção de escrita/replace no valor do dicionário.

## 3.3 Snapshot semântico preservado
`GetSnapshot()` continua retornando exatamente o mesmo contrato público:

- totais globais;
- `Dictionary<string,long>` para:
  - `LookAtWritesByWriter`
  - `IsStoppingWritesByWriter`
  - `ForceEquipRequestsByWriter`
  - `LookAtOverwritePairs`
  - `IsStoppingOverwritePairs`

Formato textual das chaves foi preservado:
- `writer|auth=0|path=...`
- `writer|auth=1|path=...|value=0/1`
- `prev=>curr`

---

## 4) Revisão estática rigorosa

## 4.1 Assinaturas e contratos
- APIs públicas (`RecordLookAtWrite`, `RecordIsStoppingWrite`, `RecordForceEquipRequest`, `GetSnapshot`, `Reset`) foram preservadas.
- `MovementWriteAuditSnapshot` preservado.
- Não houve alteração em callsites ou semântica de entrada/saída dos eventos.

## 4.2 Nullability
- `NormalizeWriter`/`NormalizePath` mantém fallback canônico para `UNKNOWN_WRITER` / `unspecified`.
- Não há uso inseguro de referência nula introduzido no arquivo.

## 4.3 Concorrência
- Contadores globais via `Interlocked`.
- Dicionários via `ConcurrentDictionary`.
- Incremento em `CounterCell` com `Interlocked` evita write races.
- Snapshot usa `Interlocked.Read` por célula.

## 4.4 Alocação/overhead
Melhorias objetivas:
- elimina concatenação de string por tick para combinações já vistas;
- elimina `AddOrUpdate` com escrita de valor long em cada evento;
- mantém somente lookup em cache + incremento atômico.

Custos remanescentes (aceitáveis para diagnóstico):
- criação inicial de chave no primeiro uso de uma combinação nova;
- lookup concorrente em dicionários (esperado).

## 4.5 Compatibilidade de semântica diagnóstica
- Sem perda de informação.
- Mesmo conjunto de dimensões diagnósticas (writer, autorização, path, value, overwrite pair).
- Sem alteração de gameplay/autoridade efetiva.

---

## 5) Riscos de regressão

1. **Crescimento de catálogos de chave ao longo da sessão**
   - Mitigado por `Reset()` limpando catálogos e estados por slot.

2. **Diferença de ordenação de dicionário no snapshot**
   - Não altera semântica; somente ordem de serialização pode variar.

Não foram encontrados riscos de alteração funcional de gameplay.

---

## 6) Pendências de validação

1. Verificação em runtime no ambiente CS2 para confirmar redução de alocação/GC em carga.
2. Comparação de payloads de auditoria antes/depois para confirmar equivalência total de semântica em dados reais.

---

## 7) Observação de execução

Conforme solicitado, **não há declaração de build ou testes aprovados** nesta etapa sem execução no ambiente alvo.
