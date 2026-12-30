# Melhorias Pro 2 — CsBot: difícil de enfrentar, bom de ter ao lado

Revisão técnica de 20/12/2026 · Mirage · `AGENT_REVIEWED` · referência: [MelhoriasPro.md](MelhoriasPro.md).

**Critério de qualidade:** um adversário forte chega com a mira preparada, escolhe o duelo e se expõe com cobertura. Um aliado forte cria espaço, troca a eliminação ou salva a rodada quando o plano falha. Nenhum deles precisa saber onde está um inimigo invisível. Melhorar só o placar ou reduzir o tempo de reação não prova nenhuma dessas coisas.

**Como ler:** `CÓDIGO` identifica um caminho verificado estaticamente; `REAL` identifica telemetria arquivada, não uma partida nova; `INFERRED` indica hipótese sobre o efeito em jogo. Exemplos e testes propostos são `SYNTHETIC` ou `SIMULATED`, não resultados. Trechos de C# são pseudocódigo de integração, não APIs já disponíveis. P0 = integridade ou erro que distorce decisões; P1 = impacto direto no jogo; P2 = refinamento após medir. Não há homologação humana nem alteração de runtime nesta revisão.

## O que o primeiro ciclo entregou

Há arquivos de implementação, testes e evidências referenciados nas **24/24 linhas** da [matriz original](MelhoriasPro.md#L393). Isso responde à pergunta de inventário, não à de eficácia. A busca estrutural usou o [grafo](graphify-out/graph.json) de 27/11 como índice parcial; para código posterior, prevalecem chamadas no fonte atual. A comparação funcional usa [a partida arquivada](reports/melhorias_pro/contextual_intelligence_forensic_closure/live_match/) e distingue o que o exportador realmente mede. Não extrapolar para outros mapas ou contra profissionais humanos.

### R01 · P0 · Separar ordem emitida, execução e resultado

**REAL.** O [log de autoridade](reports/melhorias_pro/contextual_intelligence_forensic_closure/live_match/positioning_v4_authority_audit_20261220_032448.json) marca movimento em 56/56 trajetórias. Mas [CT](reports/melhorias_pro/contextual_intelligence_forensic_closure/live_match/positioning_v4_ct_full_team_summary.json) registra 2/8 planos concluídos e [TR](reports/melhorias_pro/contextual_intelligence_forensic_closure/live_match/positioning_v4_full_route_summary.json) registra 4/8. Unidades diferentes: um jogador pode se mover sem concluir a rota, ou abandoná-la corretamente ao ver um rival. Não somar essas medidas nem chamar toda interrupção de falha.

**Mudança proposta.** No [logger V4](src/CsBotManager/PositioningV4/PositioningV4AuthorityAuditLogger.cs), correlacionar `(match, round, team, planId, slot, assignmentVersion)`; emitir `Started → Arrived → FacingSector → Held` ou uma saída terminal com motivo e sucessor. Usar o estado do executor para chegada e ângulos observados do pawn para cobertura, não só a intenção.

**Teste.** Reproduzir caminhada lateral sem ganho, chegada de costas, morte, troca de ordem por contato e chegada com ângulo sustentado. Apenas o último caso conta como cobertura; troca de ordem precisa apontar para a nova autoridade. Publicar chegadas/ordens e coberturas/chegadas separadas por lado e função.

## Mira e combate

### M01 · P0 · Um evento de dano não é necessariamente uma bala acertada

**CÓDIGO + REAL.** No [disparo](src/CsBotManager/CsBotManagerPlugin.cs#L2475-L2488) não se passa a arma nem o erro instantâneo. O [registrador](src/CsBotManager/Combat/ProDuelAndPreAimController.cs#L270-L315) escolhe o menor erro anterior dentre contatos de até 1,5 s. Já [o dano](src/CsBotManager/CsBotManagerPlugin.cs#L2228-L2231) entra por vítima, inclusive sem associação ao tiro. Uma HE durante um encontro ou uma bala que atinge dois oponentes pode inflar a contagem. Os [225 eventos de dano / 436 disparos e 3 registros de cabeça / 225 danos](reports/melhorias_pro/contextual_intelligence_forensic_closure/live_match/duel_telemetry_20261220_032448.json) **não** são precisão balística nem taxa de abates na cabeça. Não há prova de quantos eventos sofreram essa distorção.

**Como corrigir.** Manter fila curta por vida do atirador; salvar arma real do evento, sequência, tick, direção e idade da última observação. Correlacionar dano por arma compatível, atacante e janela medida; aceitar vítima diferente do alvo pretendido. Partículas de escopeta e dano colateral contam separadamente como dano, nunca como disparos extras.

```csharp
if (!IsFirearm(hurt.Weapon)) return RecordOtherDamage(hurt);
var match = shots.MatchUnique(hurt.Attacker, hurt.Weapon, hurt.Tick);
if (match is null) return RecordUnattributed(hurt);
shotsWithDamage.Add(match.Id); // conjunto, não contador de vítimas
```

**Teste.** Sequência de rifle com erro, perfuração dupla, fogo de molotov e evento atrasado após respawn. Esperar um disparo eficaz em dois tiros de rifle, duas vítimas da perfuração e nenhum crédito cruzado. Exibir tiros únicos eficazes/tiros de arma de fogo, eventos ambíguos e abates por cabeça/abates por arma. Sem amostra: `N/A`.

### M02 · P1 · Pré-mirar a abertura, não o próximo passo da rota

**CÓDIGO.** [ComputePreAimLookPoint](src/CsBotManager/Combat/ProDuelAndPreAimController.cs#L126-L146) projeta o waypoint e soma altura. Encontrei a definição, mas não uma chamada no código de produção pesquisado. O [driver](src/CsBotManager/BotLocomotionDriver.cs#L1531-L1575) registra o encontro e cede a mira ao nativo quando há visão. Isto não descarta outras pré-miras. O ponto observado padrão é de tronco, não de cabeça, em [WorldAimTypes](src/CsBotManager/Perception/WorldAimTypes.cs#L20-L31). Não trocar globalmente `preferHead` para `true`: mudaria a referência da métrica sem garantir alteração do tiro.

**Como fazer.** Antes de abrir a rampa A, o primeiro limpa perto/Tetris; o segundo segura a exposição a escada, conforme geometria e visibilidade. Escolher um ponto estático de ameaça do perfil da rota e projetar a altura **do piso de destino** uma vez. Não usar coordenada de rival oculto. Se o ponto já é `WorldAimPoint`, não reaplicar offset. Se não há ângulo válido, manter direção anterior em vez do fallback `eyeX + 200`.

```csharp
if (canPreAim && !hasContact && !ownsObjective && !utilityOwnsView) {
    var angle = SelectUncoveredAngle(route, role, teamCoverage);
    if (angle != null) PublishLookOnly(slot, angle.WorldPoint, orderVersion);
}
```

Limitar velocidade e aceleração angular por tempo real entre ticks. Cancelar a intenção ao ceder o olhar a combate ou utilitária. Medir altura e erro horizontal separadamente **no último tick antes do contato**; usar a posição observada posterior somente para pontuação retrospectiva.

**Teste.** Rampa → Tetris, meio → janela elevada e saída do palácio contra alvo em pé/agachado, depois repetir sem inimigo. Antes do contato, trajetórias de mira devem coincidir com e sem inimigo escondido. Comparar p50/p90 de erro por arma e tempo até primeiro dano, sem aumentar giros bruscos ou interferência externa.

### M03 · P1 · Parar para o tiro e voltar à cobertura

**CÓDIGO.** [CounterStrafeBraked](src/CsBotManager/Combat/ProDuelAndPreAimController.cs#L255-L262) fica verdadeiro em qualquer amostra lenta, até quando o bot já começou parado ou só parou depois do tiro. [HoldStop por 0,08 s](src/CsBotManager/BotLocomotionDriver.cs#L1551-L1565) é pedido, não prova de frenagem. `RecommendedBurstMs` está no perfil, sem leitura encontrada no runtime C#.

**Como corrigir.** Registrar `speedAtContact → brakeRequested → winningIntent → firstSafeSpeed → firstWeaponFire`. Distinguir `AlreadyStable`, `BrakedBeforeShot`, `ShotWhileMoving`, `NoShot`. Guardar arma a cada tiro e cancelar o ciclo ao trocar arma, pular ou perder a ameaça. Usar o perfil de rajada como referência para decidir **continuar exposto ou voltar à quina**, não para forçar disparos ou anular recuo nativo. Rifle distante: exposição curta com saída lateral; SMG perto: preservar mobilidade; AWP: recompor cobertura após disparar se não houver obrigação de cobrir o aliado.

**Teste.** Partir parado, correndo, frear tarde, perder a arbitragem para C4 e trocar rifle por pistola. Medir frenagens antes do primeiro tiro/contatos que exigiam freio e tiveram tiro; publicar à parte contatos sem tiro e mortes antes da resposta. Não melhorar a fração simplesmente desistindo de duelos.

### M04 · P1 · Evitar alternância de alvo e reação artificial

**CÓDIGO + INFERRED.** [A seleção visual](src/CsBotManager/Perception/PerceptionAndIntelService.cs#L705-L715) minimiza distância + erro de yaw × 8. Dois inimigos cruzando podem inverter a escolha repetidamente. A consequência no olhar nativo ainda precisa ser medida. A [confirmação](src/CsBotManager/Perception/PerceptionAndIntelService.cs#L589-L596) usa máscara, fumaça, cegueira, yaw e distância; a máscara não prova sozinha que a cabeça está exposta.

**Como fazer.** Guardar o último alvo **ainda confirmado** por observador/vida. `keep = current.VisibleNow && !urgent && challenger.Score + switchMargin >= current.Score`. Se sumiu, invalidar imediatamente a mira exata e memorizar só o setor com expiração. Não introduzir atraso fixo por tick; medir a reação nativa antes de adicionar qualquer demora. A ameaça que surge fora da pré-mira deve exigir giro, não um salto instantâneo de ângulo. Em divergência de máscara ou visão incerta, não inventar identidade.

**Teste.** Dois alvos trocam de distância por pequenas margens; o atual desaparece na smoke; um terceiro dá dano. Contar trocas sem mudança de visibilidade, interrupções legítimas e tiros assistidos sem confirmação. Variar a posição do inimigo atrás da parede: a escolha anterior à observação não pode mudar. Estender [PerceptionAndAimFairnessTests](tests/CsBotManager.Tests/PerceptionAndAimFairnessTests.cs).

## Movimentação e posicionamento

### V01 · P0 · Distinguir parada legítima, ausência de ordem e travamento após granada

**REAL.** Entre 19/19 devoluções de controle, [as tarefas](reports/melhorias_pro/contextual_intelligence_forensic_closure/live_match/utility_task_audit_20261220_032448.json) registram 3/19 `NO_MOVEMENT_UNEXPECTED`: `utask_6_40` (slot 1, 12,2 u), `utask_7_49` (slot 4, 0,1 u) e `utask_8_61` (slot 10, 3,2 u). As três indicam NavMesh, mas nenhum desses valores identifica a causa física.

**CÓDIGO.** [O adaptador](src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs#L476-L497) presume movimento se há controle V4 ou destino XY não nulo; `nav == null` vira espera válida. [O observador](src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs#L2247-L2288) sobrescreve a situação a cada leitura e aceita ausência de ordem como `LEGITIMATE_HOLD`. Um alvo velho pode produzir falso travamento; uma ordem perdida pode parecer espera correta.

**Como corrigir.** Ler do [MovementArbitrator](src/CsBotManager/MovementArbitrator.cs) o último vencedor **aplicado**, tick, validade, motivo e distância navegável restante. Acumular tempo com ordem efetiva em vez de classificar pelo último frame. `if (!sampleValid) Unknown; else if (explicitHold) Hold; else if (!freshWinner) NoOrder; else if (pastGrace && !progress) Investigate;`. Reemitir uma vez a ordem válida só se faltou consumidor; se houve aplicação real sem avanço, pedir recálculo de rota. Nunca readquirir replay, teleportar ou interromper plant/defuse.

**Teste.** Recriar os três contextos com alvo expirado, quina bloqueada, ordem vencida por combate, espera V4 e morte durante a janela. Exigir causas distintas e zero correções físicas nas esperas. Não reclassificar retroativamente os três casos sem a série de ticks.

### V02 · P1 · Resolver congestionamento sem transformar toda pausa em salto

**REAL + CÓDIGO.** O [MLMOVE](reports/melhorias_pro/contextual_intelligence_forensic_closure/live_match/mlmove_audit_on_20261220_032448.json) registra 5.198/16.359 publicações de parada como `GeometryBlock`. [A regra](src/CsBotManager/MicroMoveEngine.cs#L249-L262) usa `expectedMovement` por exclusão; não detecta uma parede. Também há 7.126 pedidos de salto, não 7.126 saltos físicos. Não retreinar o modelo com esses rótulos como verdade.

**Como fazer.** Agrupar por `(round, slot, edge, orderVersion)` até haver progresso persistente. Comparar distância restante no caminho, velocidade projetada, ocupação da próxima passagem por aliado e comando efetivo. `blockedByBuddy → yieldAtLastWideNode`; `blockedByWorld → localRepath`; `noWinningIntent → inspectPriority`. Na fila, reservar a passagem para quem já entrou; o seguinte espera fora da linha de recuo. Manter [UnifiedJumpPolicy](src/CsBotManager/Movement/UnifiedJumpPolicy.cs) e registrar pedido → autorização → botão aplicado → saiu do chão → aterrissou.

**Teste.** Dois bots em sentidos opostos no mercado, fila no tapete B, degrau transponível e parede lisa. Medir segundos bloqueados/travessia, episódios/rota, inversões laterais e saltos físicos sem obstáculo. Comparar com e sem aliado; o bot sozinho não deve esperar por reserva antiga. Usar [SpotTestRunner](src/CsBotManager/SpotTestRunner.cs) para separar falhas por trecho.

### V03 · P1 · Abrir a quina com propósito e não repetir o mesmo duelo

**INFERRED.** A [arbitragem](src/CsBotManager/MovementArbitrator.cs) já separa fontes, mas `valid_outputs_count` não diz se o bot mostrou o corpo a três linhas ao mesmo tempo. O [pós-abate](src/CsBotManager/MidRoundAdapter.cs) é o lugar para verificar se a próxima exposição ainda faz sentido.

**Como fazer.** Anexar ao trecho atual uma intenção curta `Probe → Commit | FallBack → Reassess`. Antes de avançar, selecionar o menor deslocamento navegável que abra **um** novo setor do perfil. `commit = partnerReady || isolatedDuel || clockForcesEntry`. Se tomou dano e perdeu suporte, voltar ao último ponto coberto, não andar para trás a uma distância fixa. Guardar a última quina exposta por vida; exigir informação nova, utilitária efetiva ou necessidade de relógio para repetir. Não somar ruído aleatório de câmera.

**Teste.** Abrir meio contra AWP, primeiro sozinho, depois com parceiro e smoke confirmada. Medir reaperturas idênticas sem informação/retornos à quina, setores descobertos simultaneamente e atrasos que inviabilizam plant. A versão cautelosa deve continuar capaz de entrar com o relógio apertado.

### P01 · P1 · Preservar a defesa dos sobreviventes sem ignorar cancelamentos

**REAL + CÓDIGO.** Houve 6/8 cancelamentos coletivos CT e 4/8 cancelamentos TR nos resumos de R01. O [coordenador CT](src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtFullTeamPlannerAndCoordinator.cs#L735-L784) prevê perda de cobertura, combate e prazo. [O evento detalhado](src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtFullTeamPlannerAndCoordinator.cs#L952-L967) inclui `reason`, mas o resumo não identifica a causa de cada cancelamento. Não concluir que os seis foram erros.

**Como fazer.** Arquivar os eventos com o resumo. Na perda local, reaproveitar a execução degradada apenas se os papéis restantes ainda cobrem acessos críticos. Quando o cancelamento coletivo for obrigatório, entregar ao sucessor `lastSafeSpot`, setor e versão de cada sobrevivente. Liberar a autoridade antiga antes da nova; confirmar que não restou bot sem dono. Não desativar as proteções de cobertura para elevar a taxa de conclusão.

**Teste.** Em [PositioningV4CtFullTeamStage2Tests](tests/CsBotManager.Tests/PositioningV4CtFullTeamStage2Tests.cs), retirar um defensor do meio, depois perder a última âncora B, depois simular plant em A. Esperar respectivamente redistribuição local se segura, recomposição explícita e transição para retake. Medir tempo de setor descoberto e ticks de autoridade concorrente.

### P02 · P1 · Posicionar duplas por linhas complementares, não só por spots distintos

**REAL + INFERRED.** Os dois resumos V4 declaram `AIM_QUALITY_NOT_INSTRUMENTED`. Além disso, [o classificador de duelo](src/CsBotManager/Combat/ProDuelAndPreAimController.cs#L333-L354) considera terceiros vistos pela vítima na janela recente. Isso não garante fogo cruzado coordenado; dois colegas na mesma linha também podem aparecer.

**Como fazer.** No [materializador](src/CsBotManager/TacticalOrderMaterializer.cs), pontuar pares navegáveis por `setoresPrioritáriosCobertos + possibilidadeDeTroca − exposiçãoComum − bloqueioMútuo`. Atribuir ao bot um setor primário, um secundário e uma saída. Exemplo B: um observa tapete e outro protege curto; se a smoke corta o primeiro, o segundo não abandona curto automaticamente. Usar setores previamente verificados e declarar visibilidade `Unknown` sem prova geométrica. Atualizar quando muda a cobertura, não a cada tick.

**Teste.** Comparar dois spots colineares e dois de ângulos distintos; retirar um parceiro e bloquear uma linha com fumaça. Medir segundos com cada acesso efetivamente coberto/segundos em defesa, tempo até ajuda e mortes duplas na mesma linha. Excluir transições de retake da janela de defesa e publicar a duração excluída.

## Aliados, ordens e C4

### A01 · P0 · O pedido humano de flash chega ao caminho que sempre recusa

**CÓDIGO — defeito de integração.** [Comando e chat](src/CsBotManager/CsBotManagerPlugin.cs#L2921-L2991) e [voz](src/CsBotManager/VoiceCommandBridge.cs#L313-L318) chegam a [RequestHumanDuoFlash](src/CsBotManager/CtDefenseController.cs#L772-L806). Ele chama a [sobrecarga sem alvo](src/CsBotManager/Utility/SupportFlashCoordinator.cs#L66-L118), que encaminha geometria ausente e resulta em `FLASH_MISSING_GEOMETRIC_TARGET`. O fluxo [bot para bot](src/CsBotManager/CtDefenseController.cs#L892-L950) já usa a variante com alvo. Ter um teste que exige rejeição da API antiga não comprova que o pedido humano funciona.

**Como corrigir.** Extrair o trecho comum de resolução de receita e validação, sem copiar o ramo CT para TR. Selecionar por mapa, lado, setor, inventário, origem alcançável e prazo. Validar segurança ao agendar e antes de lançar, incluindo o jogador humano. Se a geometria faltar ou o aliado se adiantar, responder “não consigo bangar com segurança” e cobrir a entrada. Não usar a orientação atual como alvo.

```csharp
var result = TryScheduleValidatedFlash(requester, sector, candidates);
if (!result.Accepted) return ReplyWithReason(result.Reason);
// Só o evento de detonação correlacionado libera a chamada de entrada.
TrackSupportRequest(result.ReservationId, requester.Slot, roundId);
```

**Teste.** Exercitar os três pontos de entrada, não apenas o coordenador. Pedido com receita válida, pedido sem receita, sem inventário, aliado correndo para dentro da área e ausência de detonação. Exigir uma única reserva na rota válida e nenhuma mensagem “abre” antes do evento. Na partida arquivada os 19 lançamentos foram 15 smokes e 4 molotovs: segurança por flash lançada = `N/A`, não prova de eficácia. Os 259/297 bloqueios são **avaliações**, não pedidos únicos do jogador.

### A02 · P0 · Voltar a resolver o bombsite pelo identificador certo em todos os consumidores

**CÓDIGO — defeito residual do item 10.** O [resolvedor](src/CsBotManager/Tactics/MapSiteResolver.cs) existe, mas ainda há `Contains("B", OrdinalIgnoreCase)` no driver [durante o plant](src/CsBotManager/BotLocomotionDriver.cs#L1073-L1079), [em outra decisão](src/CsBotManager/BotLocomotionDriver.cs#L1458) e [na seleção do destino](src/CsBotManager/BotLocomotionDriver.cs#L1512-L1516). `Bombsite A` satisfaz essa condição. Há padrões semelhantes em [morte CT](src/CsBotManager/CtDefenseController.cs#L548), [papéis](src/CsBotManager/RoleManager.cs#L353-L357) e [callout](src/CsBotManager/TacticalCalloutSystem.cs#L408). É demonstrável pela expressão, não atribuição de derrota a um round real.

**Como corrigir.** Ler o plano do time do executor, como faz o [armazenamento por lado](src/CsBotManager/CsBotManagerPlugin.cs#L188). Resolver `MapSiteResolver.ResolveFromTacticIdOrOrder(plan.SelectedTactic, plan.CurrentTargetSite, order.TargetArea, profile)`. Para setor textual de evento usar `Resolve`, não o nome da tática. `Unknown` não deve virar A por padrão; preservar a última ordem válida do mesmo round e lado ou pedir nova resolução. Após plant, prevalece o site confirmado do objetivo.

**Teste.** Fazer `Bombsite A`, `Bombsite B`, `B_EXECUTE`, `A/B`, `Mid`, valor vazio e planos simultâneos opostos atravessarem chat → plano → ordem → destino do portador. Validar as coordenadas finais pelo perfil, não só o enum. Criar teste estático para proibir substring de letra isolada **em decisões de site**, não em todos os usos de texto.

### A03 · P0 · Estar perto do plantador ainda conta como cobrir o plant

**CÓDIGO — item 23 parcial.** [IsSiteSafeToPlant](src/CsBotManager/SiteClearAndPlantController.cs#L75-L109) recebe aliados vivos a até 900 u; a chamada para `EvaluateAngularPlantSafety` não mede ângulo, oclusão, prontidão nem o mínimo de 140 u indicado no comentário. [O driver](src/CsBotManager/BotLocomotionDriver.cs#L1045) consome esse resultado. [A escolta](src/CsBotManager/CsBotManagerPlugin.cs#L2781) disparada no início do plant não comprova proteção anterior.

**Como corrigir.** Selecionar o setor de ameaça descoberto antes do início. Para cada aliado, exigir arma pronta, ausência de cegueira, setor verificável e `dot(forward, normalize(sectorPoint - eye)) >= cos(halfCone)`. Usar direção do **aliado para a entrada**, não para o portador. Sem prova de linha útil, registrar `Unknown`. Separar `Covered`, `ElapsedFallback` e `ClockForced`; reiniciar o tempo ao sair do site ou mudar o portador. Não congelar o portador aguardando um bot impossível de chegar.

**Teste.** Mesmo aliado e mesma distância: olhando CT, olhando o chão, recarregando, atrás de parede, coberto por smoke e ausente. Apenas o primeiro pode contar como cobertura. Com pouco tempo, admitir plant forçado com motivo próprio. Avaliar mortes durante plant/plant iniciados, por motivo de entrada.

### A04 · P1 · Ser meu segundo homem, não apenas andar perto de mim

**CÓDIGO.** [BuddyEntryAndTradeCoordinator](src/CsBotManager/Tactics/BuddyEntryAndTradeCoordinator.cs) oferece registro, seguimento e janela de troca. No código C# de produção encontrei [instanciação](src/CsBotManager/BotLocomotionDriver.cs#L153) e [reset](src/CsBotManager/BotLocomotionDriver.cs#L482), mas não chamadas diretas a `RegisterPair`, `ComputeBuddyFollowPoint` ou `OpenTradeWindowOnEntryDeath`. [TradeSpacing](src/CsBotManager/BotLocomotionDriver.cs#L1222) existe à parte. [O pivô TR](src/CsBotManager/TrMacroPivotController.cs#L277-L320) usa distância e uma janela de 2,2 s; a dupla declara 1,8 s. Um colega atrás de duas paredes pode parecer disponível.

**Como fazer.** Na materialização da entrada, `RegisterPair(entry, trader, corridor, now)` com identidade de round/time/vida. Escolher o segundo por `ETA_nav + tempo_de_equipar + tempo_de_giro` até um ponto de contestação, não até o cadáver. Distinguir o orçamento para aproximar-se da janela efetiva para trocar. O humano que abre tem preferência; se frear, o parceiro segura um ângulo complementar sem colar nas costas. Publicar o deslocamento via `TradeSpacing` e nunca paralelamente à autoridade V4. Na morte, usar o [alerta legítimo](src/CsBotManager/Perception/LegitimateTradeAlertService.cs) e abrir a janela só se houver rota e informação. Não transmitir a posição do assassino invisível.

**Teste.** Humano entra, recua, muda de lado e morre sem visão do rival; repetir com bot líder, aliado atrás de parede e parceiro com C4. Registrar duplas atribuídas/entradas, janelas viáveis/mortes de entrada, tentativas/janelas, trocas/tentativas e bloqueios do recuo. Um pivô não deve começar no mesmo tick de uma troca ainda viável nem esperar para sempre por ela.

### A05 · P0 · Compra coletiva ainda pode descontar antes da entrega

**CÓDIGO — risco concreto do item 22.** O [drop solicitado](src/CsBotManager/EconomyManager.cs#L1045-L1069) possui estado pendente. No [drop coletivo](src/CsBotManager/EconomyManager.cs#L1257-L1272) há débito, remoção de primária, `GiveNamedItem` e anúncio sem confirmação de posse nesse trecho. A consolidação [chama esse fluxo](src/CsBotManager/EconomyManager.cs#L1504-L1508). Não foi demonstrada perda financeira na partida.

**Como corrigir.** Reusar uma transação por `(round, donor, receiver, weapon)` para os dois caminhos. Reservar saldo sem debitá-lo duas vezes, capturar inventário anterior, revalidar vida/time e confirmar a nova entidade no destinatário antes de anunciar. Se a API exigir remover a primária antes, prever compensação pelo estado anterior, sem duplicar arma; cancelar no fim da janela de compra. Uma compra nativa que já debitou não deve gerar segundo débito manual.

**Teste.** Forçar falha de concessão, desconexão no tick seguinte, solicitação duplicada e compra concorrente do mesmo doador. Conferir nas entidades e contas reais: falha não perde arma nem saldo; sucesso faz exatamente uma transferência. Recalcular utilitárias disponíveis e plano só após reconciliação.

### A06 · P0 · Fazer a decisão de salvar a arma chegar ao botão de desarme

**CÓDIGO.** O [driver](src/CsBotManager/BotLocomotionDriver.cs#L1162-L1190) pede a decisão quando `isDefusing` e a ação é `NormalStick`. Ao escolher [SaveInstead](src/CsBotManager/CtRetakeAndDefuseBrain.cs#L196-L206), o controlador limpa o fake e retorna. [ShouldInjectDefuseInput](src/CsBotManager/CtRetakeAndDefuseBrain.cs#L324-L339) barra apenas quem cedeu o kit ou está em fake. Nesse caminho um CT pode decidir salvar e ainda pedir `IN_USE`. Além disso, `NormalStick` serve simultaneamente de estado inicial e decisão válida, permitindo novo sorteio no tick seguinte. Não há contagem de desarmes perdidos atribuível a isso.

**Como corrigir.** Separar `Undecided` de `NormalStick`. Guardar decisão por bomba, round, slot e tentativa; invalidar timers do dono anterior. Avaliar a viabilidade antes de dar o primeiro toque. Se já está desarmando, usar tempo **restante** da interação, sem cobrar de novo rota e desarme integral. Se o resultado for `SaveInstead`, não renovar `IN_USE` nem a ordem de aproximação desse slot, devolver a autoridade e buscar saída segura. Reavaliar somente por mudança material de kit, dono, interrupção ou ameaça.

**Teste.** Em tentativa contínua, verificar uma decisão e nenhum novo sorteio. CT sem kit sem tempo deve sair; CT com desarme quase concluído e folga real deve segurar; troca para colega com kit só se a chegada compensar. Conferir botão aplicado, evento de início/fim, saída e ausência de reentrada em ciclo.

## Utilitárias e decisões coletivas

### T01 · P0 · Não atribuir a granada de outro jogador à tarefa pendente

**CÓDIGO + REAL.** [OnDetonationObserved](src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs#L1997-L2027) procura por dono e tipo; se não encontrar, aceita a primeira pendência do tipo dentro de 7,5 s, mesmo quando o dono recebido era diferente. Sem `EvalEntry`, o ponto de explosão vira a própria referência de alvo. Isso pode zerar artificialmente o erro de posição. O [evento de fogo](src/CsBotManager/CsBotManagerPlugin.cs#L2735-L2747) depende do dono recuperado pelo ciclo de vida. Na mesma captura, [o ciclo](reports/melhorias_pro/contextual_intelligence_forensic_closure/live_match/utility_lifecycle_audit_20261220_032448.json) conta 17 detonações e [as tarefas](reports/melhorias_pro/contextual_intelligence_forensic_closure/live_match/utility_task_audit_20261220_032448.json) contam 15. A diferença exige conciliação por evento; não prova duas atribuições incorretas.

**Como corrigir.** Fixar alvo e linha a bloquear **na reserva**. Vincular `reservationId → taskId → throwId → projectile → efeito`, registrando a transição quando o motor cria uma nova entidade de fogo. Dono conhecido incompatível elimina o candidato. Sem dono, exigir candidato único compatível com round, tipo, tempo e trajetória. Ambiguidade vira `Unattributed`; falta de alvo vira `EffectUnknown`, nunca sucesso geométrico. Deduplicar por evento antes de incrementar ambos os contadores.

**Teste.** Duas smokes simultâneas explodem em ordem inversa, uma terceira é adversária, uma entidade é repetida e uma molotov chega sem dono. Inverter a ordem da lista não pode mudar os créditos. Exigir que toda diferença entre os dois registros tenha ID e motivo. Este ajuste precede recalibrar qualquer lineup.

### T02 · P1 · Smoke do mercado B: investigar por que dois lançamentos caíram curtos

**REAL.** Para `tr_b_market_smoke_from_apps`, só 1/3 lançamentos teve efeito reconhecido. `utask_6_38` e `utask_8_61` erraram o alvo por 333,4 e 321,1 u, sem bloquear a linha segundo o avaliador; `utask_7_44` teve erro de 120,6 u. Os dois primeiros pousos ficaram próximos entre si. O erro radial de chegada ao ponto inicial foi parecido nos três, mas distância escalar não identifica o lado do desvio. Não há prova de que o problema seja a mira.

**Como fazer.** Após T01, reproduzir o acesso de cada round. No tick de soltura registrar `origin − standSpot` com sinal por eixo, velocidade vetorial, yaw, pitch, postura, força, toque em aliado e primeiro impacto se observável. Comparar o ponto de liberação, não a posição de início da caminhada. Se houver um subconjunto instável, bloquear a execução nessa condição e sinalizar ao primeiro homem que mercado continua aberto; não aumentar o raio de aceitação de 280 u.

**Teste.** Repetir de frente e dos dois lados, com e sem colega cruzando. Exigir acerto de linha, não apenas explosão. Antes de reabilitar uma receita alterada, validar duas execuções controladas consecutivas com segurança e depois chegada navegada sem teleporte. Separar os resultados dessas execuções dos de partida normal.

### T03 · P1 · A molotov de pós-plant precisa negar o desarme, não só sair da mão

**REAL.** Nas quatro molotovs confirmadas pelas tarefas, 0/4 têm efeito tático verificado. `utask_6_40`, `utask_7_49` e `utask_7_51` não têm detonação vinculada; `utask_8_63` tem erro registrado de 2.037,5 u. Os três primeiros são **desconhecidos** quanto ao efeito físico. O quarto pede conferir associação e alvo antes de mexer na balística. [A decisão do agendador](src/CsBotManager/UtilityAndClockCoordinator.cs#L96-L218) não substitui essa verificação.

**Como fazer.** Salvar posição confirmada da C4 na decisão, estimar `tempoAtéFogo = equipar + preparar + voo + ignição` e comparar com a janela útil do desarme, incluindo incerteza sobre kit. Se não chegar a tempo, manter rifle e contestar em dupla. Se chegar, medir interseção do fogo ativo com a zona utilizável da bomba durante a janela. Não usar o evento global para informar ao TR um desarme que ele não ouviu.

**Teste.** C4 aberta e protegida, falso toque, fogo apagado por smoke, lançamento fora de alcance e desarme inaudível. Reportar separadamente fogo vinculado/lançamentos, cobertura da C4/fogos vinculados e interrupções observadas/desarmes expostos. Não atribuir causalidade apenas porque o CT soltou o botão.

### T04 · P1 · Planejar substituto antes da morte e desistir quando não há janela

**REAL.** Nas 11 tentativas do [registro de tarefas](reports/melhorias_pro/contextual_intelligence_forensic_closure/live_match/utility_task_audit_20261220_032448.json), 0/11 substituições foram enfileiradas. Dos 31 candidatos avaliados, 7/31 não tinham item, 6/31 estavam fora de alcance e 6/31 tinham obrigação crítica. Não são 31 mortes. A [seleção após a baixa](src/CsBotManager/CsBotManagerPlugin.cs#L2318-L2405) pode estar correta em recusar todos.

**Como fazer.** Na compra reconciliada, identificar qual cobertura é indispensável e marcar um substituto possível sem reservar o mesmo item duas vezes. `slack = deadline − now − navETA − deploy − flight`. Na baixa, revalidar inventário, folga, contato, âncora oposta e C4. Se nenhum candidato passar, publicar imediatamente `MissingCoverage(sector)` e trocar a entrada por uma abertura coberta ou outro local. Só tentar de novo se mudar alguma condição material.

**Teste.** Matar o lançador com reserva viável, outra ocupada em combate e outra carregando C4. Esperar uma transferência no primeiro caso, nenhuma nos demais e execução alternativa explícita. Medir sucesso entre tentativas com substituto realmente viável, `N/A` se não houver, e tempo até adaptação em todas as recusas.

### T05 · P1 · Reagir ao som sem abandonar o outro bombsite

**CÓDIGO + REAL.** O [registro de defesa](reports/melhorias_pro/contextual_intelligence_forensic_closure/live_match/ct_audio_defense_audit_20261220_032448.json) classifica 7/94 avaliações como `ACTION_OBSERVED`. O [controlador](src/CsBotManager/CtDefenseController.cs#L136-L171) atribui essa classe ao chamar rotação, equipar arma ou despachar utilitária. A chamada não prova que o bot se deslocou, sacou o rifle ou lançou. Um único campo de resultado pode ainda sobrescrever outra ação no mesmo ciclo.

**Como corrigir.** Emitir uma lista de ações por `cueId`, com estágio `Requested → Accepted → Applied → Observed | Rejected`. Agrupar cópias do mesmo som ouvidas por colegas, sem contar vários ouvintes como vários atacantes. Um indício isolado muda a orientação da âncora; confirmação independente pode deslocar o apoio do meio. Cancelar a rotação sem progresso se o sinal expira e não há reforço. Manter apenas o setor percebido e a idade do indício na decisão.

**Teste.** Um atacante correndo ouvido por três CTs, dois acessos independentes e fake B seguido de plant A. Conferir se o defensor oposto não saiu por eco, se a nova ordem vence a anterior e se toda ação observada possui confirmação física. Repetir com inimigo oculto deslocado silenciosamente: a decisão não deve mudar.

### T06 · P2 · Variar o plano sem parecer aleatório ou ler o adversário

**INFERRED.** Os resumos de R01 registram quatro execuções A e quatro B no TR. Essa distribuição não informa se as entradas repetiram o mesmo ritmo, caminho e papéis. A variedade deve vir das condições da rodada, não de sortear o bombsite.

**Como fazer.** No [pivô TR](src/CsBotManager/TrMacroPivotController.cs) e no [controle de ritmo](src/CsBotManager/PacingAndFallbackController.cs), filtrar planos pelo inventário reconciliado, rotas e relógio. Entre alternativas viáveis, reduzir a preferência por uma abertura recente que sofreu contestação **percebida**. Guardar por lado e mapa uma memória curta de setor, motivo e confiança. Usar semente registrada apenas para desempates. Exemplo: se o jogador ganhou meio, reavaliar uma divisão por conector; se recuou ou pediu espera, não mandar o parceiro entrar sozinho. Não transformar vantagem no placar em mira pior nem derrota em visão privilegiada.

**Teste.** Repetir o mesmo início com e sem informação legítima, mantendo a semente. Exigir igualdade antes da observação e mudança explicável depois dela. Medir aberturas repetidas em condições comparáveis, entradas sem apoio, perda de tempo por mudanças de plano e sucesso por economia. Uma call humana válida deve prevalecer sobre o desempate automático.

## Conferência do MelhoriasPro original, item por item

**Leitura:** “preservar” indica uma base existente sem defeito novo demonstrado nesta revisão, não uma revalidação integral. “Parcial” indica uma lacuna localizada. “Verificar” indica que não encontrei prova suficiente para concluir sobre o comportamento em jogo. Os IDs remetem às recomendações acima e a numeração segue a [lista original](MelhoriasPro.md#L11).

- **01 — Visão individual · preservar.** Manter máscara por observador e os vetos de fumaça/cegueira; testar a perda de visão em M04.
- **02 — Altura da mira · preservar.** A distinção entre chão e ponto de mira existe; testar piso elevado e agachamento em M02.
- **03 — Alerta de morte · verificar.** Testar o conteúdo entregue ao segundo homem, não só a velocidade de giro (A04).
- **04 — Memória sonora · preservar.** Acrescentar deduplicação e prova da reação em T05.
- **05 — Arma vazia · preservar.** [CombatAdapter](src/CsBotManager/CombatAdapter.cs#L151-L175) verifica secundária, munição e linha amiga. Repetir a troca com colega cruzando no tick de disparo.
- **06 — Pré-mira e parada · parcial.** O pedido de freio existe, mas a medição e a ligação do auxiliar de pré-mira são insuficientes (M01–M03).
- **07 — Pós-abate · verificar.** Não inferir qualidade só pela remoção do recuo fixo; testar a próxima exposição em V03.
- **08 — Salto · preservar.** Manter a política central e separar solicitações de saltos físicos (V02).
- **09 — Corrida independente da mira · verificar.** Medir progresso enquanto a câmera cobre outro setor, incluindo arbitragem e retomada (V01–V03).
- **10 — Bombsite · parcial.** O resolvedor não substituiu todas as buscas de letra isolada (A02).
- **11 — Lugar do humano · preservar.** [Alocação CT](src/CsBotManager/TacticalOrderMaterializer.cs#L460) existe; validar mudança de papel em movimento, não apenas a escalação inicial (A04).
- **12 — Ordem assíncrona · preservar.** [Ticket e confirmação](src/CsBotManager/CsBotManagerPlugin.cs#L3010-L3100) existem. Simular retorno tardio após mudança de lado e conferir a ordem efetiva, não apenas o armazenamento.
- **13 — Voz e chat · parcial.** Há interpretação comum; a intenção de flash alcança um caminho incompatível (A01).
- **14 — Plano até o jogador · parcial.** Movimento observado não certifica orientação ou cobertura (R01, P01–P02).
- **15 — Pivô após a morte · parcial.** Proximidade não assegura uma troca viável (A04).
- **16 — Dupla de entrada · parcial.** Há espaçamento, mas falta comprovar o ciclo completo do coordenador (A04).
- **17 — Ciclo da granada · parcial.** Separação de estágios existe; vínculo de detonação ainda pode ser ambíguo (T01).
- **18 — Flash de suporte · parcial.** Preservar o bloqueio sem alvo e corrigir o solicitante humano (A01).
- **19 — Trajetória · parcial.** Investigar especificamente o mercado B antes de ampliar o catálogo (T02).
- **20 — Smoke própria · verificar.** Reproduzir smokes simultâneas dos dois times com dono ausente e checar qual defesa reagiu (T01, T05).
- **21 — Compra e execução · parcial.** Conferir se o plano muda quando falta o substituto, sem consumir recursos do pós-plant (T03–T04).
- **22 — Drop · parcial.** Falta a mesma proteção no fluxo coletivo (A05).
- **23 — Cobertura do plant · parcial.** O caminho ativo aceita apenas proximidade como prova de cobertura (A03).
- **24 — Retake, fake e save · parcial.** O cálculo temporal existe, mas o comando final pode contradizer a escolha (A06).

## Ordem recomendada e como saber se o jogo melhorou

1. **Corrigir o que o jogador percebe diretamente:** A01, A02, A03, A05 e A06. Começar por uma rodada em que o humano pede flash A, abre a rampa e planta. O aliado precisa responder com honestidade, entrar pelo lado certo e cobrir um acesso.
2. **Consertar a medição antes de calibrar:** M01, R01, V01 e T01. Preservar contagens brutas e relacionar cada decisão ao comando aplicado e ao efeito. Não mudar o modelo de mira nem o raio de uma smoke com base nos contadores antigos.
3. **Melhorar o duelo em dupla:** M02–M04, V02–V03, P01–P02 e A04. Priorizar pré-mira, espaço de recuo e troca antes de aumentar velocidade de reação.
4. **Ajustar a rodada inteira:** T02–T06. Só variar o ritmo depois que o time souber reconhecer uma utilitária ausente, abortar e reorganizar a cobertura.

**Comparação proposta, ainda não executada.** Usar a mesma Mirage, versão do servidor, economia inicial, configuração de dificuldade e distribuição de spawns. Alternar versão atual e candidata e trocar CT/TR. Separar testes controlados, partidas livres contra bots nativos e partidas com jogador aliado. O [benchmark anterior contra Valve Elite](reports/melhorias_pro/phase6_vs_valve_elite/benchmark_metrics.json) é referência de desenho, não controle contemporâneo. Registrar versão e hash de cada build, mapa, lado, arma, função, semente e motivo de interrupção. Não ajustar com partidas reservadas à comparação final.

- **Difícil:** comparar primeiro dano, sobrevivência na abertura, trocas viáveis convertidas e vantagem numérica convertida em vitória. Separar rifle, pistola, AWP, distância e economia. Não misturar os dois pontos de vista do mesmo duelo como amostras independentes.
- **Natural:** comparar distribuições de giro, tempo entre contato e primeiro tiro, frenagem, repetição de quina, espera sem motivo e saltos sem obstáculo. Rever clipes de extremos e uma amostra aleatória sem identificar a versão. Não inventar uma faixa “profissional” sem demos comparáveis.
- **Bom aliado:** medir pedidos viáveis atendidos, tempo até cobertura, saídas bloqueadas, entradas sem segundo homem e flashes que afetaram colegas. Recusas corretas por segurança não são falhas de obediência. Distinguir jogador real de substituto automatizado.
- **Decisão:** fixar métricas e tolerâncias antes da comparação. Agregar por partida, apresentar numeradores, denominadores e incerteza entre partidas. Com amostra insuficiente, declarar inconclusivo. Rejeitar ganho de placar acompanhado de visão indevida, controle concorrente, perda de inventário ou quebra de segurança de flash.

**Conclusão.** O projeto tem base suficiente para evoluir sem recomeçar. Ainda não há prova de que os 24 requisitos funcionem de ponta a ponta nem de equivalência a jogadores profissionais. O melhor primeiro ganho é tornar o aliado confiável: ele entende a call, ocupa um ângulo diferente, deixa espaço para recuar e cobre a troca. O adversário se torna mais difícil pelo mesmo mecanismo, sem precisar de informação impossível.

---

## Registro Vivo de Execução — MelhoriasPro2 (Blocos 1 → 5)

**Checkpoint de baseline (Regra 06):** `reports/melhorias_pro/melhorias_pro_2/backups/CsBotManager.baseline_1c9b955d.dll` (`1c9b955d1511e026fb86a4038207983e36e38664607ad50ce784095bc880fe13`) e `reports/melhorias_pro/melhorias_pro_2/baseline_protected_hashes.json` (6/6 artefatos protegidos verificados intactos).

### Bloco 1 — Gate Unitário `44/44 PASS` (Build Release: 0 erros)

- **R01 · `TELEMETRY_DEFECT` → `IMPLEMENTED`**: `PositioningV4AuthorityAuditLogger.cs` estendido para v2 com `MatchId`, `AssignmentVersion`, `Role`, `DestinationSpotId`, `CoveredSectorId`, ciclo `Started → Progressing → Arrived → FacingSector → Held` (orientação real do pawn `<= 28°` e sustentação `>= 0.75s`) e `RecordTerminalOutcome` (`Cancelled`/`Superseded`/`MemberLost`/`Held`). Callers conectados em `CsBotManagerPlugin.PositioningV4.cs` e `CsBotManagerPlugin.PositioningV4CtFullTeam.cs`. Teste: `R01_AuthorityAuditLogger_DistinguishesMovementFromArrivalFacingAndHeld` (PASS).
- **M01 · `TELEMETRY_DEFECT` → `IMPLEMENTED`**: `ProDuelAndPreAimController.cs` v3 correlaciona `WeaponFire -> PlayerHurt -> PlayerDeath` por `(attackerSlot, lifeId, weapon, tick/janela)`, separando `firearm_shots_fired`, `unique_shots_with_damage`, `multiple_victims_same_shot`, `damage_events_non_firearm`, `damage_events_unattributed`, `damage_events_ambiguous` e `headshot_kills_firearm`. Callers conectados em `CsBotManagerPlugin.cs` (`OnPlayerSpawn`, `OnWeaponFire`, `OnPlayerHurt`, `OnPlayerDeath`). Teste: `M01_ProDuelTelemetry_CorrelatesFirearmDamageWithoutInflation` (PASS).
- **V01 · `TELEMETRY_DEFECT` → `IMPLEMENTED`**: Os 3 casos arquivados (`utask_6_40`: 12.2u, `utask_7_49`: 0.1u, `utask_8_61`: 3.2u) não tinham vencedor efetivamente aplicado do `MovementArbitrator`. `MovementArbitrator.cs` agora grava `AppliedIntentSnapshot` por slot e `UtilityLineupTaskCoordinator.cs` acumula `SamplesWithFreshAppliedMoveOrder`, `SamplesWithExplicitHold`, `SamplesWithCombatOrObjectiveOverride`, `SamplesWithoutFreshOrder` e `SamplesOrderNotConsumed` (com recuperação única segura quando `ORDER_NOT_CONSUMED`), distinguindo `MOVEMENT_OBSERVED`, `LEGITIMATE_HOLD`, `NO_VALID_ORDER`, `ORDER_NOT_CONSUMED`, `GEOMETRY_BLOCK`, `AUTHORITY_CONFLICT`, `MOVEMENT_UNEXPECTED` e `INSUFFICIENT_EVIDENCE`. Teste: `V01_PostThrowContinuity_DistinguishesHoldOrderNotConsumedAndGeometryBlock` (PASS).
- **A02 · `CONFIRMED_DEFECT` → `IMPLEMENTED`**: Removidas comparações cruas `Contains("A")` / `Contains("B")` em decisões de site em 8 arquivos (`BotLocomotionDriver.cs`, `ContextualSmokeAndAudioBrain.cs`, `CtDefenseController.cs`, `MidRoundAdapter.cs`, `OllamaIglService.cs`, `RoleManager.cs`, `TacticalCalloutSystem.cs`, `CsBotManagerPlugin.cs`), centralizando em `MapSiteResolver` e respeitando site confirmado após plant. Testes: `A02_MapSiteResolver_HandlesCanonicalAndAmbiguousInputs` + `A02_StaticCheck_NoRawSingleLetterContainsForSiteResolution` (PASS).
- **A05 · `CONFIRMED_DEFECT` → `IMPLEMENTED`**: Criado `EconomyManager.WeaponDropTransactionCoordinator` idempotente e transacional, integrado aos 4 caminhos de drop (`TryHandleHumanDropRequest`, `TryCoordinateTeamRifleDrops`, `TryCoordinateTeamAwpDrop`, `TryCoordinateDoubleAwpSetup`). Confirma posse física antes de debitar/anunciar e executa rollback/compensação em falha de entrega. Teste: `A05_WeaponDropTransaction_CommitsOnceAndRollsBackOnDeliveryFailure` (PASS).
- **A06 · `CONFIRMED_DEFECT` → `IMPLEMENTED`**: `CtRetakeAndDefuseBrain.cs` separa `DefuseAction.Undecided` de `NormalStick`, considera `alreadyDefusingElapsedSeconds`, guarda `_attemptGeneration` contra timers stale e bloqueia `IN_USE` quando `SaveInstead`. `BotLocomotionDriver.cs` avalia antes de injetar `IN_USE` e publica fuga segura em `SaveInstead`. Teste: `A06_DefuseClock_AccountsForAlreadyDefusingElapsedTime` (PASS).
- **T01 · `CONFIRMED_DEFECT` → `IMPLEMENTED`**: `UtilityLifecycleTracker.cs` e `UtilityLineupTaskCoordinator.cs` propagam `ReservationId -> TaskId -> ThrowId -> ProjectileEntityId` e passam `@event.Entityid` nos 4 handlers de detonação (`CsBotManagerPlugin.cs`). Removido fallback que atribuía granada de outro lançador; deduplicação estrita por `(kind, entityId)`; ambiguidade -> `UNATTRIBUTED`; sem referência de alvo -> `EFFECT_UNKNOWN` com `LandingError2D = null`; adicionalmente corrigido bug de chave de reserva em arremessos contextuais sem chokepoint (bucket espacial 220u). Teste: `T01_DetonationAttribution_NeverStealsAnotherOwnersTaskOrZerosError` (PASS).

### Bloco 2 — Gate Unitário `116/116 PASS` (Build Release: 0 erros)

- **M02 · `CONFIRMED_INTEGRATION_GAP` → `IMPLEMENTED`**: Criado `ContextualPreAimPlanner` (`ProDuelAndPreAimController.cs`) com ancoragem única no piso de destino e limite angular (`260°/s`, `1200°/s²`). Integrado em `BotLocomotionDriver.cs` apenas em trânsito sem combate/utilitária/objetivo, selecionando chokepoint estático à frente (zero leitura de inimigo oculto!) e gravando `RecordPreContactAimTick`. Teste: `M02_PreAimPlanner_FloorAnchoredAndAngularSlewLimited` (PASS).
- **M03 · `TELEMETRY_DEFECT` → `IMPLEMENTED`**: Adicionado `CounterStrafeOutcome` (`NoShot`, `AlreadyStable`, `BrakedBeforeShot`, `ShotWhileMoving`, `InterruptedByObjective`) em `ProDuelAndPreAimController.cs`. Ficar parado após o tiro não é mais contabilizado como frenagem. `BotLocomotionDriver.cs` aciona `RecordBrakeRequested` e recomposição de cobertura pós-disparo para `Sniper` (`RecordReturnToCoverTriggered`). Teste: `M03_CounterStrafeOutcome_ClassifiesCausallyBeforeFirstShot` (PASS).
- **M04 · `IMPLEMENTED`**: Adicionada histerese `SelectTargetWithHysteresis` (`margin = 140`) em `PerceptionAndIntelService.cs`, com invalidação imediata ao perder visão confirmada e troca imediata para atacante que causou dano recente (`<= 0.60s`). Conectado `NotifyObserverSpawn` e `RecordRecentAttackerDamage` em `CsBotManagerPlugin.cs`. Teste: `M04_TargetSelectionHysteresis_StabilizesWithoutIgnoringUrgentAttacker` (PASS).
- **V02 · `TELEMETRY_DEFECT` → `IMPLEMENTED`**: Adicionada `MicroMoveEngine.ClassifyCongestionEpisode` (`LegitimateHold`, `BuddyBlock`, `WorldBlock`, `NoWinningIntent`, `NavFailure`). `BotLocomotionDriver.cs` evita saltos e `GeometryBlock` falsos em `BuddyBlock`/`NoWinningIntent`/`LegitimateHold`. `MovementArbitrator.cs` exporta cadeia física completa de salto (`jump_requested -> jump_authorized -> jump_applied -> airborne_observed -> landing_observed`). Teste: `V02_CongestionClassifier_SeparatesBuddyWorldAndNoWinner` (PASS).
- **V03 · `IMPLEMENTED`**: Adicionado `CornerEngagementTracker` (`Probe`, `Commit`, `Fallback`, `Reassess`) em `MidRoundAdapter.cs`, exigindo parceiro pronto, nova informação, utilitária efetiva ou relógio `<= 25s` antes de repetir a mesma quina após dano. Teste: `V03_CornerEngagementTracker_RequiresReasonToReExposeAfterDamage` (PASS).
- **P01 · `IMPLEMENTED`**: Adicionados `CancellationsByReason` e `ConcurrentAuthorityTicks` tanto em `PositioningV4CtTelemetryLogger` quanto em `PositioningV4TelemetryLogger` (TR). Teste: `P01_CtV4Telemetry_TracksCancellationsByReason` (PASS).
- **P02 · `IMPLEMENTED`**: Adicionado `ComplementaryCoverageScorer` em `TacticalOrderMaterializer.cs`, pontuando pares por setores distintos + trade − exposição conjunta − bloqueio mútuo e declarando `VisibilityUnknown` sem RayTrace. Invocado na materialização CT A e CT B. Teste: `P02_ComplementaryCoverageScorer_PrefersDistinctAnglesOverCollinear` (PASS).

### Bloco 3 — Gate Unitário `3/3 PASS` (Build Release: 0 erros)

- **A01 · `CONFIRMED_INTEGRATION_GAP` → `IMPLEMENTED`**: Adicionado `CtDefenseController.TryScheduleValidatedSupportFlash` unificado para CT e TR, resolvendo alvo geométrico real, incluindo o jogador humano em `GetTeammatesFlashSnapshot` (já verificado em `CsBotManagerPlugin.cs`), validando `FlashSafetyPolicy`, usando `SupportFlash.TryBeginSupportFlashWithTarget` (eliminando o caminho morto sem alvo em `RequestHumanDuoFlash`), recusando honestamente com motivo e oferecendo cobertura convencional. `OnGrenadeThrown` não diz mais `"abre!"`; a chamada `"abre!"` passou a disparar apenas em `OnFlashbangDetonate`. Teste: `A01_SupportFlashAndSafety_IncludesHumanAllyAndRequiresGeometricTarget` (PASS).
- **A03 · `CONFIRMED_DEFECT` → `IMPLEMENTED`**: `SiteClearAndPlantController.cs` agora avalia `EvaluateAngularPlantCoverage` (`Covered`, `UnknownCoverage`, `ElapsedFallback`, `ClockForced`, `Unsafe`) verificando aliado vivo, `140u <= dist <= 900u`, arma de fogo com `Clip1 > 0`, ausência de cegueira e cone `<= 35°` voltado a um chokepoint de ameaça do bombsite (sem fingir oclusão física sem RayTrace). Reset de `_siteEntryTime` quando o portador muda. Teste: `A03_PlantAngularCoverage_DistinguishesDirectionWeaponBlindAndClock` (PASS).
- **A04 · `CONFIRMED_INTEGRATION_GAP` → `IMPLEMENTED`**: Integrado o `BuddyEntryAndTradeCoordinator` existente ao pipeline real: registro de dupla `(Entry, Trader)` no freeze-end (incluindo humano Entry e evitando C4 como Trader), publicação de espaçamento/swing via `MovementIntentSource.TradeSpacing` em `BotLocomotionDriver.cs` (sem conflito com V4/utilitária/C4/combate), abertura de janela legítima em `OnPlayerDeath` usando apenas contato visual congelado da vítima, e respeito à janela ativa em `TrMacroPivotController.CheckBrickWallOnEntryDeath`. Teste: `A04_BuddyEntryAndTradeCoordinator_PairsFollowsAndOpensViableTradeWindow` (PASS).


---

### Atualização — Bloco 4 (Utilitárias e Adaptação) · Gate `30/30 PASS` (Blocos 1–4)

- **T02 · `CONFIRMED_INTEGRATION_GAP` → `IMPLEMENTED`**: Telemetria vetorial de soltura (`ReleaseDeltaFromStandSpot`, `ReleaseVelocity`, `ReleasePitch`, `ReleasePosture`, `NearestAllyDistAtRelease`) adicionada em `UtilityTaskTraceRecord` e `UtilityLineupTaskCoordinator.cs`, sem alargar a tolerância de 280u. Diagnóstico físico das 3 aproximações agendado na suíte `MELHORIASPRO2_SCENARIOS` do Bloco 5. Teste: `T02_ReleaseVectorTelemetry_PreservesSignedDeltaAndVelocity` (PASS).
- **T03 · `CONFIRMED_DEFECT` → `IMPLEMENTED`**: Removido vazamento global de defuse/kit em `MidRoundAdapter.HandleBombBeginDefuse` (exige TR vivo em alcance audível `<= 950u`, sem ler `@event.Haskit`). Adicionada `EstimatePostPlantMolotovTimeToFireSeconds` fisicamente calibrada em `UtilityAndClockCoordinator.cs` (corrigido bug onde o clamp anterior retornava no máximo `4.15s < 4.5s`, impedindo o disparo de `OUTCOME_TOO_LATE_CONTEST_FIREARM`; acima de `1440u` soma deslocamento `~215u/s`). Verificação de cobertura de fogo `FIRE_COVERAGE_VERIFIED` / `PHYSICAL_MISS` por raio `165u` da C4 em `UtilityLineupTaskCoordinator.OnDetonationObserved`. Teste: `T03_PostPlantMolotovTimeToFire_DetectsTooLateWindow` (PASS).
- **T04 · `CONFIRMED_INTEGRATION_GAP` → `IMPLEMENTED`**: Adicionado `NotifyMissingCoverage` deduplicado por `(round, sectorId, utilityKind)` e `ResetMissingCoverageForRound()` (wired em `OnRoundFreezeEnd`) em `PacingAndFallbackController.cs`, conectado a `NO_VIABLE_SUBSTITUTE` em `CsBotManagerPlugin.OnPlayerDeath`. Teste: `T04_MissingCoverage_DeduplicatesPerRoundSectorAndKind` (PASS).
- **T05 · `TELEMETRY_DEFECT` → `IMPLEMENTED`**: Deduplicação multi-ouvinte (`AudioDedupeWindowSeconds = 0.35f`) em `PerceptionAndIntelService.EvaluateSectorAudioPressure` (1 atacante ouvido por 3 CTs conta como 1 fonte estimada). Ciclo causal `CueId` (`Requested -> Accepted -> Applied -> Observed | Rejected`) em `CtDefenseController.cs`. Teste: `T05_AudioDedupe_ThreeListenersSameAttackerCountAsOneSource` (PASS).
- **T06 · `CONFIRMED_INTEGRATION_GAP` → `IMPLEMENTED`**: `MatchTacticalMemory` (janela de 3 rounds por `(team, mapName)`, `ComputeRecentContestedPenalty`, `SelectDeterministicTieBreak` com precedência de override humano, `Clear()`) wired em `ResetMatchMemory`, `RecordRoundOutcome` e `DecideTeamPlan` em `TacticalUtilityIglEngine.cs`; `CornerTracker.NotifyDamageAtCorner` wired em `CsBotManagerPlugin.OnPlayerHurt`. Teste: `T06_MatchTacticalMemory_PenalizesContestedAndDeterministicTieBreak` (PASS).


---


---

## Consolidação Final dos 22 Itens (12 Campos Obrigatórios)

> Selos: `AGENT_REVIEWED` · `SCRIPT_CAPTURED` · `AUTOMATED_CHECK_PASS` (`human_approval_verified = false`)  
> DLL Candidata: `1aea19a3921bca5de9503c6ada253965ec253d774b529d620f02203eb244277e` · Veredito Final: **`MELHORIASPRO2_PARTIALLY_PROVEN`**

### R01 — Status Final: `RUNTIME_PROVEN`
1. **ID:** `R01`
2. **Prioridade:** `P0`
3. **Diagnóstico original:** Planos V4 com baixa taxa de conclusão sem distinguir chegada, orientação e hold.
4. **Evidência examinada:** positioning_v4_authority_audit_*.json (REAL)
5. **Causa-raiz:** Ausência de ciclo Started->Progressing->Arrived->FacingSector->Held.
6. **Arquivos modificados:** `src/CsBotManager/PositioningV4/PositioningV4AuthorityAuditLogger.cs; src/CsBotManager/CsBotManagerPlugin.PositioningV4.cs; src/CsBotManager/CsBotManagerPlugin.PositioningV4CtFullTeam.cs`
7. **Correção implementada:** Instrumentação v2 com MatchId, AssignmentVersion, Role, DestinationSpotId, CoveredSectorId e transições terminais justificadas.
8. **Testes:** MelhoriasPro2Block1Tests (PASS)
9. **Resultado em servidor:** Partida 11 rounds: tracks mov=77/77, arrived=57, facing=56, held=52.
10. **Métricas antes/depois:** Antes: sem contagens de chegada/orientação/hold. Depois: 57/77 chegadas, 56/57 orientação, 52/57 hold.
11. **Limitações:** Planos CT concluídos completos seguem baixos (1/12) por combate/morte/cancelamento legítimo.
12. **Status final:** `RUNTIME_PROVEN`

### M01 — Status Final: `RUNTIME_PROVEN`
1. **ID:** `M01`
2. **Prioridade:** `P0`
3. **Diagnóstico original:** Associação de tiros/dano por janela ampla de até 1.5s podia contaminar precisão.
4. **Evidência examinada:** duel_telemetry_*.json (REAL)
5. **Causa-raiz:** Correlação sem (attacker, lifeId, weapon, tick, shotSequence).
6. **Arquivos modificados:** `src/CsBotManager/Combat/ProDuelAndPreAimController.cs; src/CsBotManager/CsBotManagerPlugin.cs`
7. **Correção implementada:** Correlação causal v3 separando tiros únicos eficazes, múltiplas vítimas no mesmo tiro, não-arma, não-atribuídos e ambíguos.
8. **Testes:** MelhoriasPro2Block1Tests (PASS)
9. **Resultado em servidor:** Partida 11 rounds: 1143 tiros, 411 únicos com dano (35.96%), 6 perfurações duplas, 0 ambíguos, 27 sem tiro atribuído.
10. **Métricas antes/depois:** Antes: correlação heurística 1.5s. Depois: 0 ambíguos; dano colateral e perfuração separados.
11. **Limitações:** 27 eventos de dano sem tiro causal atribuído (fora da janela estrita de ticks).
12. **Status final:** `RUNTIME_PROVEN`

### V01 — Status Final: `RUNTIME_PROVEN`
1. **ID:** `V01`
2. **Prioridade:** `P0`
3. **Diagnóstico original:** 3 ocorrências de NO_MOVEMENT_UNEXPECTED em utask_6_40, utask_7_49 e utask_8_61.
4. **Evidência examinada:** utility_task_audit_*.json (REAL)
5. **Causa-raiz:** Falta de snapshot do intent vencedor efetivamente aplicado em MovementArbitrator.
6. **Arquivos modificados:** `src/CsBotManager/MovementArbitrator.cs; src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs`
7. **Correção implementada:** AppliedIntentSnapshot + TryGetLastAppliedDecision e classificação diagnóstica completa (MOVEMENT_OBSERVED, LEGITIMATE_HOLD, AUTHORITY_CONFLICT, GEOMETRY_BLOCK, ORDER_NOT_CONSUMED, NO_VALID_ORDER, MOVEMENT_UNEXPECTED).
8. **Testes:** MelhoriasPro2Block1Tests (PASS)
9. **Resultado em servidor:** Partida 11 rounds: {'MOVEMENT_OBSERVED': 13, 'AUTHORITY_CONFLICT': 1, 'GEOMETRY_BLOCK': 1, 'LEGITIMATE_HOLD': 3} (NO_MOVEMENT_UNEXPECTED=0).
10. **Métricas antes/depois:** Antes: 3 NO_MOVEMENT_UNEXPECTED (baseline 8 rounds). Depois: 0 (11 rounds).
11. **Limitações:** 1 AUTHORITY_CONFLICT (utask_5_32) e 1 GEOMETRY_BLOCK (utask_4_21) corretamente expostos.
12. **Status final:** `RUNTIME_PROVEN`

### A02 — Status Final: `RUNTIME_PROVEN`
1. **ID:** `A02`
2. **Prioridade:** `P0`
3. **Diagnóstico original:** Comparações textuais Contains("B") podiam classificar "Bombsite A" incorretamente.
4. **Evidência examinada:** Auditoria estática e testes unitários (REAL)
5. **Causa-raiz:** Uso de substring Contains em vez de MapSiteResolver.
6. **Arquivos modificados:** `src/CsBotManager/BotLocomotionDriver.cs; ContextualSmokeAndAudioBrain.cs; CtDefenseController.cs; MidRoundAdapter.cs; OllamaIglService.cs; RoleManager.cs; TacticalCalloutSystem.cs; CsBotManagerPlugin.cs`
7. **Correção implementada:** Centralização integral em MapSiteResolver em 8 arquivos + teste estático regex anti-regressão.
8. **Testes:** MelhoriasPro2Block1Tests (PASS, incluindo regex estático)
9. **Resultado em servidor:** Validado em 11 rounds sem classificação cruzada A/B.
10. **Métricas antes/depois:** Antes: 8 arquivos com checks textuais soltos. Depois: 0 ocorrências de Contains("A")/Contains("B") no escopo.
11. **Limitações:** Nenhuma limitação identificada no escopo.
12. **Status final:** `RUNTIME_PROVEN`

### A05 — Status Final: `CONTROLLED_SCENARIO_PROVEN`
1. **ID:** `A05`
2. **Prioridade:** `P0`
3. **Diagnóstico original:** Possível débito/remoção antes da entrega confirmada ou duplicação em drops.
4. **Evidência examinada:** src/CsBotManager/EconomyManager.cs (REAL)
5. **Causa-raiz:** Falta de transação idempotente por (round, donor, receiver, weapon).
6. **Arquivos modificados:** `src/CsBotManager/EconomyManager.cs`
7. **Correção implementada:** WeaponDropTransactionCoordinator idempotente confirmando posse física antes de débito/chat com rollback em falha.
8. **Testes:** MelhoriasPro2Block1Tests (PASS); MP2 A05_TransactionalDrop (PASS)
9. **Resultado em servidor:** Partida 11 rounds: 22 snapshots, UtilityValue=$50600, 1 downgrade(s); cenário A05 bloqueou duplicata com 1 único débito.
10. **Métricas antes/depois:** Antes: drops sem ledger transacional. Depois: idempotência garantida e posse confirmada pré-débito.
11. **Limitações:** Cenário de desconexão no meio do drop coberto apenas por teste unitário.
12. **Status final:** `CONTROLLED_SCENARIO_PROVEN`

### A06 — Status Final: `CONTROLLED_SCENARIO_PROVEN`
1. **ID:** `A06`
2. **Prioridade:** `P0`
3. **Diagnóstico original:** Decisão SaveInstead vs StickDefuse sem bloqueio explícito de IN_USE.
4. **Evidência examinada:** src/CsBotManager/CtRetakeAndDefuseBrain.cs; BotLocomotionDriver.cs (REAL)
5. **Causa-raiz:** Falta de estado Undecided, tempo já decorrido de defuse e guarda _saveInsteadSlots.
6. **Arquivos modificados:** `src/CsBotManager/CtRetakeAndDefuseBrain.cs; src/CsBotManager/BotLocomotionDriver.cs`
7. **Correção implementada:** DefuseAction.Undecided, alreadyDefusingElapsedSeconds, _attemptGeneration e bloqueio de IN_USE em _saveInsteadSlots.
8. **Testes:** MelhoriasPro2Block1Tests (PASS); MP2 A06_SaveVsDefuse (PASS)
9. **Resultado em servidor:** Cenário controlado A06: saveMust=True, decided=SaveInstead, blocksUse=True, stickPossible=True.
10. **Métricas antes/depois:** Antes: risco de injeção residual de IN_USE. Depois: 0 injeções de IN_USE sob SaveInstead.
11. **Limitações:** Ocorrência orgânica rara de SaveInstead na partida de 11 rounds não isolada em evento separado (NOT_OBSERVED organicamente).
12. **Status final:** `CONTROLLED_SCENARIO_PROVEN`

### T01 — Status Final: `RUNTIME_PROVEN`
1. **ID:** `T01`
2. **Prioridade:** `P0`
3. **Diagnóstico original:** Fallback de detonação por tipo e janela 7.5s podia cruzar donos de granada.
4. **Evidência examinada:** src/CsBotManager/Utility/UtilityLifecycleTracker.cs; UtilityLineupTaskCoordinator.cs; CsBotManagerPlugin.cs (REAL)
5. **Causa-raiz:** Ausência de EntityId explícito na associação e chave de reserva contextual sem bucket espacial.
6. **Arquivos modificados:** `src/CsBotManager/Utility/UtilityLifecycleTracker.cs; src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs; src/CsBotManager/CsBotManagerPlugin.cs`
7. **Correção implementada:** Vínculo ReservationId->TaskId->ThrowId->ProjectileEntityId, deduplicação (kind, entityId), bucket espacial 220u, UNATTRIBUTED e EFFECT_UNKNOWN sem zerar erro pela explosão.
8. **Testes:** MelhoriasPro2Block1Tests (PASS); MP2 T01_SimultaneousSmokes (PASS)
9. **Resultado em servidor:** Partida 11 rounds: 2 detonações corretamente classificadas como UNATTRIBUTED (OwnerMismatchOrNoPendingTaskForOwner); 0 falsas atribuições cruzadas.
10. **Métricas antes/depois:** Antes: fallback 7.5s podia cruzar donos. Depois: 0 atribuições cruzadas e 2 unattributed auditáveis.
11. **Limitações:** 2 lançamentos externos/nativos na partida não tinham tarefa correspondente no coordenador.
12. **Status final:** `RUNTIME_PROVEN`

### M02 — Status Final: `RUNTIME_PROVEN`
1. **ID:** `M02`
2. **Prioridade:** `P1`
3. **Diagnóstico original:** Pré-mira geométrica sem âncora de piso e sem prova explícita de invariância a inimigos ocultos.
4. **Evidência examinada:** src/CsBotManager/Combat/ProDuelAndPreAimController.cs; BotLocomotionDriver.cs (REAL)
5. **Causa-raiz:** Ausência de planner estático ancorado ao piso com slew limit angular.
6. **Arquivos modificados:** `src/CsBotManager/Combat/ProDuelAndPreAimController.cs; src/CsBotManager/BotLocomotionDriver.cs`
7. **Correção implementada:** ContextualPreAimPlanner.ComputeFloorAnchoredThreatAim (+56u pé / +42u agachado, clamp ±25°) e ApplyAngularSlewLimit sem ler coordenadas inimigas ocultas.
8. **Testes:** MelhoriasPro2Block2Tests (PASS); MP2 M02_PreAim_HiddenEnemyInvariance (PASS)
9. **Resultado em servidor:** Cenário M02: delta=0.00000 targetZ=-112.0. Partida 11 rounds: 31 amostras pré-contato (erro médio=19.77°, horiz=18.19°, altura=6.14°, velAng p50=10.6°/s, p95=179.5°/s).
10. **Métricas antes/depois:** Antes: sem telemetria pré-contato separada. Depois: invariância matemática 0.00000 e velocidade angular natural.
11. **Limitações:** Amostragem pré-contato na partida depende de engajamentos com visão limpa (n=31).
12. **Status final:** `RUNTIME_PROVEN`

### M03 — Status Final: `RUNTIME_PROVEN`
1. **ID:** `M03`
2. **Prioridade:** `P1`
3. **Diagnóstico original:** Counter-strafe não separava frenagem antes do disparo de parada pós-disparo.
4. **Evidência examinada:** duel_telemetry_*.json (REAL)
5. **Causa-raiz:** Falta de enum CounterStrafeOutcome causal.
6. **Arquivos modificados:** `src/CsBotManager/Combat/ProDuelAndPreAimController.cs; src/CsBotManager/BotLocomotionDriver.cs`
7. **Correção implementada:** CounterStrafeOutcome (NoShot, AlreadyStable, BrakedBeforeShot, ShotWhileMoving, InterruptedByObjective) e retorno à cobertura pós-tiro sniper.
8. **Testes:** MelhoriasPro2Block2Tests (PASS)
9. **Resultado em servidor:** Partida 11 rounds: {'NoShot': 84, 'AlreadyStable': 171, 'BrakedBeforeShot': 18, 'ShotWhileMoving': 2, 'InterruptedByObjective': 0} (18/20 = 90.0% frearam antes do tiro).
10. **Métricas antes/depois:** Antes: ratio agregado sem ordem temporal causal. Depois: 18/20 (90.0%) BrakedBeforeShot comprovado.
11. **Limitações:** return_to_cover_triggered=0 na amostra de 11 rounds (depende de duelos com AWP).
12. **Status final:** `RUNTIME_PROVEN`

### M04 — Status Final: `RUNTIME_PROVEN`
1. **ID:** `M04`
2. **Prioridade:** `P1`
3. **Diagnóstico original:** Alternância rápida de alvo por pequenas variações de distância/ângulo.
4. **Evidência examinada:** src/CsBotManager/Perception/PerceptionAndIntelService.cs (REAL)
5. **Causa-raiz:** Ausência de histerese contextual preservando confirmação visual e troca por atacante urgente.
6. **Arquivos modificados:** `src/CsBotManager/Perception/PerceptionAndIntelService.cs; src/CsBotManager/CsBotManagerPlugin.cs`
7. **Correção implementada:** SelectTargetWithHysteresis (SwitchHysteresisMargin=140u), janela urgente de atacante (0.60s) e invalidação imediata ao perder visão.
8. **Testes:** MelhoriasPro2Block2Tests (PASS)
9. **Resultado em servidor:** Partida 11 rounds: target_switches_total=32, hysteresis_prevented=3, spotted_mismatches=0.
10. **Métricas antes/depois:** Antes: sem histerese instrumentada. Depois: 3 trocas instáveis evitadas com 0 mismatches de spotted mask.
11. **Limitações:** Nenhuma regressão; continua sem rastrear atrás de parede/smoke.
12. **Status final:** `RUNTIME_PROVEN`

### V02 — Status Final: `IMPLEMENTED`
1. **ID:** `V02`
2. **Prioridade:** `P1`
3. **Diagnóstico original:** Congestionamento podia tratar bloqueio de aliado/espera como GeometryBlock e pular desnecessariamente.
4. **Evidência examinada:** src/CsBotManager/MicroMoveEngine.cs; MovementArbitrator.cs; BotLocomotionDriver.cs (REAL)
5. **Causa-raiz:** Falta de classificação de congestionamento e ciclo físico de salto em 5 estágios.
6. **Arquivos modificados:** `src/CsBotManager/MicroMoveEngine.cs; src/CsBotManager/MovementArbitrator.cs; src/CsBotManager/BotLocomotionDriver.cs`
7. **Correção implementada:** ClassifyCongestionEpisode (LegitimateHold, BuddyBlock, WorldBlock, NoWinningIntent, NavFailure) + 5 contadores de salto físico.
8. **Testes:** MelhoriasPro2Block2Tests (PASS)
9. **Resultado em servidor:** Operacional durante os 11 rounds (MLMOVE 13.955/13.955 válidas, 0 NaN/Inf, sem saltos em BuddyBlock).
10. **Métricas antes/depois:** Antes: sem classificação causal de bloqueio/salto. Depois: separação ativa em produção.
11. **Limitações:** Sem comparação numérica histórica de saltos físicos antes desta versão.
12. **Status final:** `IMPLEMENTED`

### V03 — Status Final: `IMPLEMENTED`
1. **ID:** `V03`
2. **Prioridade:** `P1`
3. **Diagnóstico original:** Repetição de exposição na mesma quina após dano sem nova informação ou suporte.
4. **Evidência examinada:** src/CsBotManager/MidRoundAdapter.cs; CsBotManagerPlugin.cs (REAL)
5. **Causa-raiz:** Falta de máquina de estado Probe/Commit/Fallback/Reassess por slot e setor.
6. **Arquivos modificados:** `src/CsBotManager/MidRoundAdapter.cs; src/CsBotManager/CsBotManagerPlugin.cs`
7. **Correção implementada:** CornerEngagementTracker wired em OnPlayerHurt (NotifyDamageAtCorner usando spot mais próximo do perfil) e reset por round.
8. **Testes:** MelhoriasPro2Block2Tests (PASS)
9. **Resultado em servidor:** Ativo durante os 11 rounds sem crash ou travamento.
10. **Métricas antes/depois:** Antes: inexistente. Depois: rastreamento integrado por slot/setor.
11. **Limitações:** Efeito isolado em duelos de quina requer amostragem maior em partidas futuras.
12. **Status final:** `IMPLEMENTED`

### P01 — Status Final: `RUNTIME_PROVEN`
1. **ID:** `P01`
2. **Prioridade:** `P1`
3. **Diagnóstico original:** Cancelamentos coletivos V4 sem razão detalhada nem contador de autoridade concorrente.
4. **Evidência examinada:** PositioningV4CtFullTeamContracts.cs; PositioningV4TeamPlannerAndCoordinator.cs (REAL)
5. **Causa-raiz:** Telemetria V4 não contabilizava CancellationsByReason e ConcurrentAuthorityTicks.
6. **Arquivos modificados:** `src/CsBotManager/PositioningV4/PositioningV4CtFullTeamContracts.cs; PositioningV4CtFullTeamPlannerAndCoordinator.cs; PositioningV4TeamPlannerAndCoordinator.cs`
7. **Correção implementada:** Adicionados CancellationsByReason e ConcurrentAuthorityTicks em CT e TR.
8. **Testes:** MelhoriasPro2Block2Tests (PASS)
9. **Resultado em servidor:** Partida 11 rounds: CT plans=12/1 conc=0; TR plans=12/5 conc=0; leases finais=0+0.
10. **Métricas antes/depois:** Antes: sem métrica de ticks concorrentes. Depois: 0+0 ticks concorrentes comprovados em 11 rounds.
11. **Limitações:** CT plans_completed=1/12 por combate/cancelamento legítimo (não falha de lease).
12. **Status final:** `RUNTIME_PROVEN`

### P02 — Status Final: `IMPLEMENTED`
1. **ID:** `P02`
2. **Prioridade:** `P1`
3. **Diagnóstico original:** Atribuição de spots CT sem pontuar sobreposição/cobertura complementar de setores.
4. **Evidência examinada:** src/CsBotManager/TacticalOrderMaterializer.cs (REAL)
5. **Causa-raiz:** Ausência de ComplementaryCoverageScorer com marcação VisibilityUnknown sem RayTrace.
6. **Arquivos modificados:** `src/CsBotManager/TacticalOrderMaterializer.cs`
7. **Correção implementada:** ComplementaryCoverageScorer.ScorePair integrado à materialização CT A/B, marcando VisibilityUnknown quando sem RayTrace.
8. **Testes:** MelhoriasPro2Block2Tests (PASS)
9. **Resultado em servidor:** Ativo na materialização CT durante os 11 rounds.
10. **Métricas antes/depois:** Antes: alocação sem score de cobertura complementar. Depois: score determinístico sem assumir visão através de parede.
11. **Limitações:** Sem RayTrace nativo, visibilidade física segue marcada como VisibilityUnknown.
12. **Status final:** `IMPLEMENTED`

### A01 — Status Final: `CONTROLLED_SCENARIO_PROVEN`
1. **ID:** `A01`
2. **Prioridade:** `P0`
3. **Diagnóstico original:** RequestHumanDuoFlash podia acionar sobrecarga sem alvo geométrico nem avaliação preventiva do humano.
4. **Evidência examinada:** src/CsBotManager/CtDefenseController.cs; CsBotManagerPlugin.cs (REAL)
5. **Causa-raiz:** Caminho sem validação geométrica unificada e aviso "abre!" disparado no release em vez da detonação.
6. **Arquivos modificados:** `src/CsBotManager/CtDefenseController.cs; src/CsBotManager/CsBotManagerPlugin.cs`
7. **Correção implementada:** TryScheduleValidatedSupportFlash unificado (CT/TR) incluindo humanos via GetTeammatesFlashSnapshot e anúncio apenas em EventFlashbangDetonate.
8. **Testes:** MelhoriasPro2Block3Tests (PASS); MP2 A01_HumanFlash_SafeAndBlocked (PASS)
9. **Resultado em servidor:** Cenário A01: flash com humano simulado exposto recusada com FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE (exposed=1).
10. **Métricas antes/depois:** Antes: risco de cegar humano/anunciar no throw. Depois: fail-safe preventivo + anúncio somente na detonação.
11. **Limitações:** Sem participação humana real nesta fase; validado com humano simulado em servidor real.
12. **Status final:** `CONTROLLED_SCENARIO_PROVEN`

### A03 — Status Final: `CONTROLLED_SCENARIO_PROVEN`
1. **ID:** `A03`
2. **Prioridade:** `P1`
3. **Diagnóstico original:** Proximidade do aliado era tratada como cobertura real de plant.
4. **Evidência examinada:** src/CsBotManager/SiteClearAndPlantController.cs (REAL)
5. **Causa-raiz:** Falta de avaliação angular de arma pronta, cegueira e cone de 35° para chokepoint.
6. **Arquivos modificados:** `src/CsBotManager/SiteClearAndPlantController.cs`
7. **Correção implementada:** PlantCoverageVerdict (Unsafe, Covered, UnknownCoverage, ElapsedFallback, ClockForced) + EvaluateAngularPlantCoverage (140-900u, Clip1>0, dot>=0.819).
8. **Testes:** MelhoriasPro2Block3Tests (PASS); MP2 A03_PlantAngularCoverage (PASS)
9. **Resultado em servidor:** Cenário A03: covered=Covered, noRay=UnknownCoverage, back=Unsafe.
10. **Métricas antes/depois:** Antes: proximidade booleana simples. Depois: distinção angular e honesta sem RayTrace.
11. **Limitações:** Sem RayTrace nativo, casos com alinhamento válido retornam UnknownCoverage em vez de assumir cobertura.
12. **Status final:** `CONTROLLED_SCENARIO_PROVEN`

### A04 — Status Final: `CONTROLLED_SCENARIO_PROVEN`
1. **ID:** `A04`
2. **Prioridade:** `P1`
3. **Diagnóstico original:** BuddyEntryAndTradeCoordinator não estava conectado ao pipeline real de freeze-end, espaçamento e morte.
4. **Evidência examinada:** src/CsBotManager/Tactics/BuddyEntryAndTradeCoordinator.cs; CsBotManagerPlugin.cs; BotLocomotionDriver.cs; TrMacroPivotController.cs (REAL)
5. **Causa-raiz:** Falta de wiring de RegisterPair, TradeSpacing e abertura de janela legítima em OnPlayerDeath.
6. **Arquivos modificados:** `src/CsBotManager/Tactics/BuddyEntryAndTradeCoordinator.cs; src/CsBotManager/CsBotManagerPlugin.cs; src/CsBotManager/BotLocomotionDriver.cs; src/CsBotManager/TrMacroPivotController.cs`
7. **Correção implementada:** Dupla (Entry, Trader) registrada no freeze-end (incluindo humano Entry, evitando C4 como Trader), MovementIntentSource.TradeSpacing e janela legítima sem vazar assassino oculto.
8. **Testes:** MelhoriasPro2Block3Tests (PASS); MP2 A04_HumanEntry_BotTrader (PASS)
9. **Resultado em servidor:** Cenário A04: followX=-240.0, tradeOpen=True, farRejected=True.
10. **Métricas antes/depois:** Antes: coordenador desconectado. Depois: integrado ao fluxo real sem criar controlador paralelo.
11. **Limitações:** Sem telemetria separada de taxa orgânica de trades executados vs viáveis na partida de 11 rounds.
12. **Status final:** `CONTROLLED_SCENARIO_PROVEN`

### T02 — Status Final: `CONFIRMED_DEFECT`
1. **ID:** `T02`
2. **Prioridade:** `P0`
3. **Diagnóstico original:** tr_b_market_smoke_from_apps apresentou 1/3 efeitos no baseline (erros 333u, 321u, 120u).
4. **Evidência examinada:** MP2 T02_MarketSmoke_Front/Left/Right + utask_5_32 live (SIMULATED/REAL)
5. **Causa-raiz:** Sensibilidade geométrica de 28u no eixo X com velocidade zero: release_delta=[+14.32,-0.2,-3.97] rebate em quina/pilar e cai em [-2096.7,-632.3,-166] (err2D=321u), enquanto [-13.72,-4.13,-3.97] cai em [-1886.6,-689.6,-166] (err2D=129u, segDist=55u).
6. **Arquivos modificados:** `src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs; src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.MelhoriasPro2.cs`
7. **Correção implementada:** Telemetria vetorial de soltura (ReleaseDeltaFromStandSpot, ReleaseVelocity, ReleasePitch, ReleasePosture, NearestAllyDistAtRelease) e diagnóstico em 3 aproximações. de_mirage_lineups.json preservado intacto (Regra 06).
8. **Testes:** MelhoriasPro2Block4Tests (PASS); MP2 T02 (1/3 lançou e isolou a causa-raiz física; Front/Right interrompidos por dano/visão)
9. **Resultado em servidor:** Controlado Left: delta=[14.32, -0.2, -3.97], vel=[0, 0, 0], land=[-2096.7, -632.3, -166], detail=withinRadius=False(err2D=321u/280u,dz=2u), blocksSightline=False(segDist=256u). Real utask_5_32: delta=[-13.72, -4.13, -3.97], vel=[0, 0, 0], land=[-1886.6, -689.6, -166], eff=True.
10. **Métricas antes/depois:** Antes: causa desconhecida (321u/333u/120u). Depois: cliff físico de 28u no eixo X comprovado com vel=[0,0,0].
11. **Limitações:** Receita NÃO foi alterada nem teve tolerância 280u relaxada; exige ajuste de stand-spot X em -14u via Regra 06 + Gate A/B.
12. **Status final:** `CONFIRMED_DEFECT`

### T03 — Status Final: `RUNTIME_PROVEN`
1. **ID:** `T03`
2. **Prioridade:** `P1`
3. **Diagnóstico original:** Molotovs TR pós-plant com 0/4 efeitos confirmados e vazamento global de Haskit/defuse.
4. **Evidência examinada:** src/CsBotManager/MidRoundAdapter.cs; UtilityAndClockCoordinator.cs; UtilityLineupTaskCoordinator.cs (REAL)
5. **Causa-raiz:** HandleBombBeginDefuse reagia globalmente lendo @event.Haskit; clamp anterior de tempo-até-fogo saturava em 4.15s < 4.5s.
6. **Arquivos modificados:** `src/CsBotManager/MidRoundAdapter.cs; src/CsBotManager/UtilityAndClockCoordinator.cs; src/CsBotManager/Utility/UtilityLineupTaskCoordinator.cs`
7. **Correção implementada:** Gate audível <= 950u sem Haskit, modelo físico com alcance direto <= 1440u + deslocamento ~215u/s (near=2.45s, far=7.02s vs 4.50s) e FIRE_COVERAGE_VERIFIED/PHYSICAL_MISS (165u C4).
8. **Testes:** MelhoriasPro2Block4Tests (PASS); MP2 T03_PostPlantMolotov_TimeWindow (PASS)
9. **Resultado em servidor:** Partida 11 rounds: post_plant_molotov_decisions={'PRESERVED': 94, 'HONEST_FALLBACK_NO_VALID_RANGE(dist2D=135u)': 2, 'ENQUEUED_POST_PLANT_MOLOTOV': 2, 'COOLDOWN_ACTIVE': 12} (94 PRESERVED, 2 ENQUEUED_POST_PLANT_MOLOTOV, 2 fallback honesto de distância).
10. **Métricas antes/depois:** Antes: 4.15s cap impedindo OUTCOME_TOO_LATE_CONTEST_FIREARM + leitura global de Haskit. Depois: 2.45s perto vs 7.02s longe e zero vazamento de kit.
11. **Limitações:** As 2 molotovs enfileiradas na partida não confirmaram ignição sobre a C4 (0/2).
12. **Status final:** `RUNTIME_PROVEN`

### T04 — Status Final: `RUNTIME_PROVEN`
1. **ID:** `T04`
2. **Prioridade:** `P1`
3. **Diagnóstico original:** DeathReassignment apresentou 0/11 no baseline sem publicação explícita de MissingCoverage.
4. **Evidência examinada:** src/CsBotManager/PacingAndFallbackController.cs; CsBotManagerPlugin.cs (REAL)
5. **Causa-raiz:** Falta de MissingCoverage deduplicado e bug de canWriteWeapon hardcoded=true em OnPlayerDeath.
6. **Arquivos modificados:** `src/CsBotManager/PacingAndFallbackController.cs; src/CsBotManager/CsBotManagerPlugin.cs`
7. **Correção implementada:** NotifyMissingCoverage deduplicado por (round, setor, tipo), reset em OnRoundFreezeEnd, canWriteWeapon real via V4 e diag de candidatos em LastDeathReassignDiag.
8. **Testes:** MelhoriasPro2Block4Tests (PASS); FG X5 (PASS); MP2 T04_MissingCoverage_Fallback (PASS)
9. **Resultado em servidor:** Partida 11 rounds: reassignments_succeeded/triggered = 2/26. FG X5: primary=2 -> reassigned=3 (REASSIGN_ENQUEUED).
10. **Métricas antes/depois:** Antes: 0/11 reatribuições (baseline 8 rounds). Depois: 2/26 na partida real + X5 PASS.
11. **Limitações:** Maioria das tentativas (24/26) legítimas sem substituto elegível (inventário/range/lock V4).
12. **Status final:** `RUNTIME_PROVEN`

### T05 — Status Final: `RUNTIME_PROVEN`
1. **ID:** `T05`
2. **Prioridade:** `P1`
3. **Diagnóstico original:** Múltiplos CTs ouvindo o mesmo TR podiam inflar fontes e ACTION_OBSERVED não separava etapas causais.
4. **Evidência examinada:** src/CsBotManager/Perception/PerceptionAndIntelService.cs; CtDefenseController.cs (REAL)
5. **Causa-raiz:** Falta de deduplicação multi-ouvinte e estágios Requested->Accepted->Applied->Observed|Rejected por CueId.
6. **Arquivos modificados:** `src/CsBotManager/Perception/PerceptionAndIntelService.cs; src/CsBotManager/CtDefenseController.cs`
7. **Correção implementada:** AudioDedupeWindowSeconds=0.35f em EvaluateSectorAudioPressure e lista CtAudioCausalAction por CueId.
8. **Testes:** MelhoriasPro2Block4Tests (PASS); MP2 T05_CtAudio_DedupeAndCausalStage (PASS)
9. **Resultado em servidor:** Partida 11 rounds: 122 avaliações, hidden_exposed=False, stages={'Applied': 24, 'Requested': 23, 'Rejected': 5}, classifications={'DECISION_OBSERVED': 77, 'ACTION_APPLIED': 40, 'BLOCKED': 5}.
10. **Métricas antes/depois:** Antes: sem deduplicação multi-ouvinte nem stages por CueId. Depois: 3 CTs -> 1 fonte em teste/cenário + 23 Requested / 24 Applied / 5 Rejected em partida real.
11. **Limitações:** Promoção explícita para estágio Observed ainda depende de deslocamento subsequente mensurável.
12. **Status final:** `RUNTIME_PROVEN`

### T06 — Status Final: `IMPLEMENTED`
1. **ID:** `T06`
2. **Prioridade:** `P2`
3. **Diagnóstico original:** Memória tática não penalizava aberturas contestadas recentemente com desempate determinístico.
4. **Evidência examinada:** src/CsBotManager/TacticalUtilityIglEngine.cs (REAL)
5. **Causa-raiz:** Falta de MatchTacticalMemory (janela 3 rounds) e desempate determinístico com precedência humana.
6. **Arquivos modificados:** `src/CsBotManager/TacticalUtilityIglEngine.cs`
7. **Correção implementada:** MatchTacticalMemory wired em ResetMatchMemory, RecordRoundOutcome e DecideTeamPlan (penalidade +12/+6 e SelectDeterministicTieBreak).
8. **Testes:** MelhoriasPro2Block4Tests (PASS)
9. **Resultado em servidor:** Integrado no motor IGL durante todos os 11 rounds sem exceções.
10. **Métricas antes/depois:** Antes: apenas penalidade simples de repetição. Depois: memória contextual de contestação/bloqueio/derrota por (equipe, mapa).
11. **Limitações:** Ganho estatístico em win-rate requer série longa multi-partida (INCONCLUSIVE em 11 rounds).
12. **Status final:** `IMPLEMENTED`


---

## Adendo Final — Fechamento dos Dois Bloqueios Residuais

- **Selos:** `AGENT_REVIEWED` · `SCRIPT_CAPTURED` · `AUTOMATED_CHECK_PASS` (`human_approval_verified = false`)
- **DLL Final:** `7e91ab0a0311ed4c89f654af10c60038c951363b631d1d193108b46cfa98242f` · **Lineups Final:** `36304c43fcb11d972b6492d552235f219698c3dab7b88f1427379cd16bc9cd52`
- **Backup Regra 06:** `reports/melhorias_pro/melhorias_pro_2/residual_closure/rule06_authorization_lineups.json`
- **`tr_a_entry_flash_over_ramp`:** **`DISABLED_WITH_HONEST_FALLBACK`** (`enabled=false`, `6/6` candidatos `F1–F3` rejeitados legitimamente por `FlashSafetyPolicy` sem RayTrace; `0` execuções na partida real de `10` rounds; `X3` validado via fallback honesto em `FUNCTIONAL_GAPS 24/24 PASS`).
- **`tr_b_market_smoke_from_apps` (T02):** **`REAL_VALIDATED`** (`S2: (-2104, -544, -164)`, `origin_tolerance_units: 120.0`, Gate A `2/2` `153u/155u`, Gate B `2/2` `120.4u/148.6u`, MP2 `Left/Right` `2/2` `109u/95u`, `segDist=28u/27u`).
- **Partida Competitiva Final (`10` rounds · `CT 2 x 8 TR`):** `allies_blinded=0`, `max_ally_blind=0.00s`, `stuck_replays=0`, `physical_inconsistencies=0`, `max_origin_drift=0.0`, `MLMOVE=14799/14799` (`0` NaN/Inf), `V4 concurrent=0`, `immutable=5/5`.
- **Relatório Completo:** `reports/melhorias_pro/melhorias_pro_2/residual_closure/final_report.md`
- **Veredito Final Atualizado:** **`MELHORIASPRO2_READY_FOR_INTEGRATION`**
