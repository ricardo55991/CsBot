# CsBot · Canary60 da 2B.10.24F em Mirage

**POSITIONING_V3_TR_CERTIFIED_REBIND_FAILED** · AGENT_REVIEWED

A candidata executou 60 rounds com 11 grants em 11 rounds distintos. O servidor registrou a execução `20261126T033108Z_pid5640_29b0`. Chegaram ao destino 1/11 (9.1%) dos grants. A 24E registrara 2/7 (28.6%). São duas partidas com oportunidades diferentes. A comparação é descritiva.

## Instalação, armazenamento e testes

O diretório dedicado em H: contém o servidor, os modelos, o plugin e seus logs. A biblioteca Steam em H: também contém o cliente do jogo. Em F:, o pipeline MLMove reúne demos, extração e checkpoints. O corpus Mirage reúne shards, manifests e dados de treino. O runner desta partida iniciou o executável dedicado em H:. [Inventário](storage_inventory.json)

O launcher interativo inicia serviços auxiliares. O smoke test do servidor chama o debug de cinco rounds. A validação 24F usou a captura de 60 rounds do runner 24C, em diretório próprio e com a identidade da candidata 24F. A captura usou o ambiente TR_SINGLE do projeto, em de_mirage. [Runner](canary.py) · [Ambiente e identidade da sessão](capture.json)

O teste temporário de escrita no diretório do plugin completou criação, leitura e remoção. A cópia efetiva substituiu a DLL e o PDB após backup da 24E. O volume e a identidade do processo estão registrados na coleta local. A falha MSB3021 deixou de se reproduzir. Atribuir seu primeiro episódio a um processo, antivírus ou shadow copy exigiria evidência histórica indisponível. [Deploy](deploy.json) · [Identidade local](host_identity.json) · [Backup](predeploy_24e)

- DLL 24E anterior · `42153a332fc10ae0303cd225aae494ba5d21b34c19d2abaa3fdc571bcb77cedb`
- DLL 24F local, instalada e carregada · `86a8c3708a2beac274b061a02ed0dd88f8295be5976cc26b52fd5e3fc775fedf`

As identidades de modelo TR, dados externos e baseline CT constam na coleta. O perfil Mirage e seu grafo NavMesh têm o mesmo hash na origem e no servidor. [Modelos](model_identity.json) · [MapProfiles](profiles.json)

- VSTest no sandbox · N/A (0 testes executados). [targeted.trx](targeted.trx)
- VSTest no host · 20/20 aprovados. [host.trx](host.trx)
- Invocação direta das fixtures sintéticas · 20/20 na candidata. Nos 20 métodos preexistentes comparados pelo nome, houve 0/20 novas falhas. [Testes 24F](test_result.json) · [Base](regression_baseline.json) · [Candidata](regression_candidate.json)

O VSTest do sandbox expirou ao conectar ao testhost. A execução no host usou a mesma assembly e o mesmo filtro. O resultado se aplica aos métodos direcionados. [Log no sandbox](vstest.log) · [Log no host](host.log)

## Gates da partida

| Medida | 24E · 30 rounds | 24F · 60 rounds | Mínimo |
|---|---:|---:|---:|
| Chegada / grants | 2/7 (28.6%) | 1/11 (9.1%) | 80% |
| Dwell completo / chegadas | 2/2 (100.0%) | 1/1 (100.0%) | 80% |
| Pronto / chegadas | 2/2 (100.0%) | 1/1 (100.0%) | 100% |
| ON_TIME / chegadas | 2/2 (100.0%) | 1/1 (100.0%) | 70% |
| Utilidade restaurada / fallbacks | 5/5 (100.0%) | 10/10 (100.0%) | 100% |

Detour oficial médio da 24F · soma 0.037000 / 1 chegadas com medida = 0.037. Limite 1,20. A definição 24F encerra a distância oficial na chegada que inicia o dwell concluído. A 24E incluía deslocamento posterior nessa medida.

Grants, reservas e liberações são reconciliados por transação, lease e reserva. Divergências encontradas · 0. Gates técnicos legados com falha · nenhum. [Transações e denominadores](metrics_24F.json) · [Controle histórico](metrics_24E.json) · [Auditoria técnica](evaluation.json)

## Rotas, rebind e causas de fallback

| Spot | Chegadas / grants |
|---|---:|
| `a_palace_deep_room` | 0/2 (0.0%) |
| `tr_a_ramp_staging_wait` | 0/8 (0.0%) |
| `tr_b_apps_house_staging` | 1/1 (100.0%) |

Decisões de rota no stream de autoridade · {'ORIGINAL_ROUTE': 1877, 'TR_ROUTE_REBIND_NOT_CERTIFIED': 1145}. As oportunidades são deduplicadas por execução, round, tick, bot, spot e hash original. Houve 46 combinações distintas de round, bot e spot com retrocesso. Um rebind certificado ainda depende dos demais critérios de admissão. [Rejeições, sufixos e taxas por rota](metrics_24F.json)

| Round | Spot | Desfecho | Movimento total (u) |
|---:|---|---|---:|
| 2 | tr_a_ramp_staging_wait | TR_BOMB_DROPPED_RESPONSIBILITY | 652.3062638900971 |
| 5 | tr_a_ramp_staging_wait | NEURAL_LOCAL_RECOVERY_EXHAUSTED | 345.6738732550847 |
| 6 | tr_a_ramp_staging_wait | SPOT_OCCUPIED | 1054.2747516665593 |
| 8 | tr_b_apps_house_staging | Chegada · ON_TIME | 351.1265905567403 |
| 15 | tr_a_ramp_staging_wait | CONTACT_INTERRUPTION | 1286.191806714059 |
| 20 | a_palace_deep_room | CONTACT_INTERRUPTION | 155.91345627586426 |
| 35 | tr_a_ramp_staging_wait | NEURAL_LOCAL_RECOVERY_EXHAUSTED | 379.80445345410766 |
| 39 | tr_a_ramp_staging_wait | NEURAL_LOCAL_RECOVERY_EXHAUSTED | 262.5765389630156 |
| 47 | tr_a_ramp_staging_wait | SPOT_OCCUPIED | 1387.7599617442522 |
| 49 | a_palace_deep_room | CONTACT_INTERRUPTION | 199.50036185004362 |
| 52 | tr_a_ramp_staging_wait | SPOT_OCCUPIED | 505.37034655892586 |

## Onde a execução perdeu oportunidades

- R5 · alvos no fim do tick e contagem de observações · {'[1148.6, -989.1, -257]': 177, '[1191.5, 135.5, -162]': 1}.
- R35 · alvos no fim do tick e contagem de observações · {'[1148.6, -989.1, -257]': 174, '[1191.5, 135.5, -162]': 1}.
- R39 · alvos no fim do tick e contagem de observações · {'[1148.6, -989.1, -257]': 147, '[1144.2, 210.1, -227.5]': 1}.

R5, R35 e R39 repetiram o bloqueio na NavArea 743, durante a transição STEP_DOWN para `t_spawn_ramp_exit`. Em cada caso o alvo de recuperação apareceu por um tick e o alvo principal voltou. O código classifica `STATIC_OBSTACLE` por velocidade baixa ou stall lateral após excluir outras condições. A classificação localiza o sintoma, e a telemetria disponível deixa a colisão física específica indeterminada. O caso R39 chegou a marcar recuperação bem-sucedida em uma etapa antes de esgotar o processo. A duração de um tick isoladamente é insuficiente para atribuir desincronização. [Cruzamento por tick](forensics.json)

- R5 · NEURAL_LOCAL_RECOVERY_EXHAUSTED em tr_a_ramp_staging_wait. O executor registrou ABORTED, waypoint 0, NavArea 743 e causa STATIC_OBSTACLE. A autoridade terminou com 1956.6 u restantes. A classificação do controlador identifica o sintoma observado.
- R8 · chegada em rota de mesma área, com distância inicial de 47.95 u. O bot acumulou 1.7568649774778524 u antes da chegada e 349.3697255792625 u durante o dwell. Esse caso explica por que uma chegada pode ter detour muito abaixo de 1 e por que a média depende da composição das rotas.
- R35 · NEURAL_LOCAL_RECOVERY_EXHAUSTED em tr_a_ramp_staging_wait. O executor registrou ABORTED, waypoint 0, NavArea 743 e causa STATIC_OBSTACLE. A autoridade terminou com 1956.1 u restantes. A classificação do controlador identifica o sintoma observado.
- R39 · NEURAL_LOCAL_RECOVERY_EXHAUSTED em tr_a_ramp_staging_wait. O executor registrou ABORTED, waypoint 0, NavArea 743 e causa STATIC_OBSTACLE. A autoridade terminou com 1956.8 u restantes. A classificação do controlador identifica o sintoma observado.

[Autoridade por transação](metrics_24F.json) · [Telemetria do executor](raw/opening_canary_telemetry.jsonl) · [Movimento por tick](raw/canary_authority_ticks.jsonl)

Entre os sufixos avaliados nas oportunidades de retrocesso, os motivos registrados foram {'MANDATORY_PREFIX_NOT_PROVEN': 5058, 'ENTRY_CERTIFICATION:ENTRY_PORTAL_INVALID': 483, 'ENTRY_CERTIFICATION:ENTRY_NAV_DETOUR_EXCESSIVE': 886}. A unidade de contagem aqui é o sufixo avaliado por decisão. Em B Apps, a única chegada veio da rota original de mesma área. Com zero rebinds certificados, a execução observou rejeição segura e deixa a chegada após rebind sem amostra.

Safety na captura · 0 grants CT, 0 grants a carrier, 0 sobreposições e 0 eventos terminais com resíduo. Houve 11 reservas e 11 liberações. O marcador de conclusão e os 60 rounds sustentam o encerramento da partida. [Auditoria técnica](evaluation.json)

O caso reproduzível para isolar a causa é a saída do spawn TR para A Ramp. O teste diagnóstico deve reconstruir o caminho até o waypoint 0 a partir da NavArea 743 e confrontar o subgoal do motor com a transição STEP_DOWN. Uma captura local com trace da geometria e posição projetada permite distinguir colisão de alvo inacessível ou de progresso mal medido. O resultado atual identifica o trecho e a sequência de falha, com causa física ainda indeterminada. A calibração dessa rota requer evidência desse teste.

## Limites da decisão

Os gates funcionais abaixo do limite foram destination. A comparação entre versões usa a chegada bruta como indicador principal. Fallbacks por mudança do objetivo continuam no denominador. As estatísticas por rota refletem a seleção de oportunidades desta execução. [Decisão](decision.json)

O veredito utiliza os limites da 24F e a medida official_detour. O avaliador herdado também aplica regras históricas de abort e timeout e aceita alguns denominadores vazios. Por isso seu status agregado isolado é insuficiente para decidir a 24F.

As capturas do servidor e do host são REAL e SCRIPT_CAPTURED. A atribuição causal é INFERRED. A aprovação humana e a entrada em outra fase dependem de decisão do operador.

## Reprodução

Com a captura selada, execute na raiz do repositório:

```powershell
python reports/24f_runtime_resume/analyze.py
python reports/24f_runtime_resume/forensics.py
python reports/24f_runtime_resume/render.py
```

[Índice de evidências e SHA-256](deliverable_evidence.json)
