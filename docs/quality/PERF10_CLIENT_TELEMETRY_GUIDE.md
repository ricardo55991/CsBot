# Guia de Captura do Cliente — `PERF-10` (Alerta Vermelho de Latência)

- **Status:** `INSTRUMENTED_AWAITING_CLIENT_CAPTURE`
- **Aviso explícito:** o plugin do servidor (`CsBotManager`) **não** detecta a cor do HUD do cliente CS2. A identificação da causa-raiz depende da correlação temporal (`[-5s, +5s]`) entre telemetria do servidor e captura/marcador do cliente.

## 1. ConVars Nativas do Cliente CS2 (Recomendadas para a MR12 Final)
Adicionar ao `autoexec.cfg` ou console do cliente antes da partida:
```text
cl_hud_telemetry_frametime_show 2
cl_hud_telemetry_ping_show 2
cl_hud_telemetry_net_misdelivery_show 2
cl_hud_telemetry_serverrecvmargin_graph_show 2
```
Opcionalmente iniciar o cliente com `-condebug` para gerar `console.log` com timestamps e avisos de rede.

## 2. Captura de Marcador Quando o Aviso Vermelho Aparecer
Durante a partida, sempre que o aviso vermelho de latência aparecer no HUD do cliente:
- **Via console/chat do jogo:** `!latmark <descricao_curta>` ou `csbot_latmark <descricao_curta>`.
- **Via arquivo flag externo (sem alt-tab dentro do servidor):** gravar JSON em `<CS2_SERVER_DIR>/debug_logs/perf10_marker.flag` (mesmo diretório real instanciado em `CsBotManagerPlugin.cs` para `decision_trace_audit_*.jsonl` e `freeze_time_c4_audit_*.jsonl`):
  ```json
  {"client_utc_ticks": 639000000000000000, "detail": "hud_red_alert"}
  ```
- O servidor também captura automaticamente janelas limitadas (máx. `32`/partida, cooldown `10s`) quando `tick_duration_ms > 31.25ms`.

## 3. Formato Opcional de Amostras do Cliente (`client_perf10.jsonl`)
```json
{"utc_ticks": 639000000000000000, "frame_time_ms": 14.2, "fps": 70.4, "ping_ms": 12.0, "jitter_ms": 2.1, "loss_pct": 0.0}
```

## 4. Execução do Correlacionador `[-5s, +5s]`
```powershell
python tools/correlate_perf10_latency.py `
  --server-jsonl "reports/.../perf10_latency_windows_<match_id>.jsonl" `
  --client-jsonl "reports/.../client_perf10.jsonl" `
  --out "reports/.../perf10_correlation_report.json"
```

## 5. Classificações Canônicas
- `CLIENT_FRAME_TIME_SPIKE`
- `NETWORK_RTT_SPIKE`
- `NETWORK_JITTER_OR_LOSS`
- `SERVER_TICK_SPIKE`
- `PLUGIN_COMPONENT_SPIKE`
- `MULTIFACTOR`
- `INSUFFICIENT_EVIDENCE`
