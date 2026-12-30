# MelhoriasPro — bots difíceis, naturais e bons aliados

**CsBot · Mirage · revisão de 17/12/2026 · AGENT_REVIEWED**

Quero que o adversário vença porque preparou o duelo e que o aliado me ajude a vencê-lo. O teste mais importante: se eu trocar de lado, os dois times continuam sujeitos às mesmas informações, ao mesmo tempo de reação e às mesmas limitações físicas?

**Base:** árvore local sobre `6215bcb`, incluindo alterações ainda não commitadas. Os links apontam para a cópia de trabalho, não necessariamente para aquele commit. O grafo local é anterior a mudanças de locomoção; serve para localizar dependências, não para provar execução. Prevalecem os trechos de código vinculados.

**Como ler:** P0 = corrigir antes de regular dificuldade; P1 = comportamento de partida; P2 = refinamento. *Defeito* indica uma contradição verificável no código; *risco* depende do caminho ativo ou do motor; *evolução* é uma capacidade proposta. Código observado: `REAL` (fonte). Impacto em partida: `INFERRED`. Exemplos e cenários propostos: `SYNTHETIC`. Os trechos são pseudocódigo C# com contratos novos, não patches aplicados. Testes são critérios futuros, não resultados de partida.

## Duelo: perceber antes de mirar

### 01 · P0 · Defeito — ver um jogador não torna os outros visíveis

[CombatThreatDetector](src/CsBotManager/CombatAdapter.cs#L238-L311) passa o mesmo `nativeVisible` para cada rival, aceita qualquer candidato quando esse sinal é verdadeiro e escolhe o mais próximo. Mesmo sem esse sinal, proximidade, velocidade ou cone bastam; o método não verifica parede ou fumaça. [O consumidor](src/CsBotManager/BotLocomotionDriver.cs#L1412-L1436) distingue visibilidade nativa de alerta. Isso prova um erro de identificação e risco de interrupção indevida, **não** que o bot tenha atirado através da parede.

**Implementação.** Separar o reflexo defensivo sem alvo da identificação individual. Produzir uma amostra por observador, adversário e tick. Confirmar linha de visão e obstruções por alvo, respeitar cegueira e orientação. Sem API confiável, delegar o duelo à IA nativa sem inventar um alvo. Som só entrega setor, instante e incerteza, nunca posição atualizada do jogador.

```csharp
var seen = samples.Where(s => s.VisualConfirmed && !s.Occluded && !s.ObserverBlind);
var target = RankByExposureAndThreat(seen, previousTarget).FirstOrDefault();
if (target != null) return Engage(target);
if (nativeVisible) return YieldToNativeCombat(); // identidade desconhecida
return audio.IsFresh ? CheckEntrance(audio.Sector) : ContinueOrder();
```

**Teste.** A visível longe, B silencioso atrás de parede perto: selecionar A, inclusive invertendo a ordem dos jogadores. Remover A: manter rota. Fazer B correr e parar: investigar a entrada sem segui-lo pela parede. Repetir com flash, fumaça e saída lateral à vista. Registrar `observer, candidate, cue, los, blockedBy, decision`; mover apenas B oculto não deve alterar a decisão sem novo estímulo.

### 02 · P0 · Defeito — a mira recebe altura duas vezes

[Origem do ponto](src/CsBotManager/CombatAdapter.cs#L302-L306): `epos.Z + 52`. [Consumo](src/CsBotManager/BotLocomotionDriver.cs#L1422-L1434): `immediateThreatPos.Z + 56`. Entram 108 unidades acima da origem antes do limitador. É um candidato concreto para mira alta no alerta sem visão, não uma explicação comprovada de toda olhada para o céu.

**Implementação.** Distinguir origem no chão, olhos do observador e ponto de mira no mundo. Aplicar altura uma vez, conforme postura observável; para som usar a altura do ângulo no mapa. Calcular inclinação a partir dos olhos e não aplicar o limitador da navegação em um duelo visível.

```csharp
WorldAim aim = visible ? FromObservedPose(contact) : EntranceAim(cue.Sector);
return SanitizeNavigationAim(observer.EyePosition, aim.Position); // sem outro +Z
```

**Teste.** Injetar origem Z=100 e ponto já resolvido Z=152: a entrada do sanitizador deve ser 152, não 208. Variar agachado, rampa, janela alta e alvo muito próximo. Estender [GameplayBehaviorFixesTests](tests/CsBotManager.Tests/GameplayBehaviorFixesTests.cs) para validar produtor **e** consumidor, não só o limite final.

### 03 · P0 · Risco — avisar uma morte sem revelar o assassino a todos

[Eventos de dano e morte](src/CsBotManager/CsBotManagerPlugin.cs#L1855-L1893) encaminham a origem do atacante. [O alerta](src/CsBotManager/BotLocomotionDriver.cs#L1704-L1754) pode girar o aliado instantaneamente por `Teleport` acima de 60°, alterar destino, prioridade e postura. A proximidade do morto justifica atenção, não conhecimento exato nem abandono coletivo do posto.

**Implementação.** Publicar o último contato legítimo da vítima, imutável e com validade. Se nada foi visto, só setor do incidente ou som ouvido. Escolher um parceiro com rota curta até uma linha de troca e reservar outro para cobrir a saída. Não sobrescrever plant, defuse, duelo atual nem a ordem base. Expirar o alerta e retomar a função se o plano ainda valer.

```csharp
var cue = known.LastSeenBefore(victim, deathTick) ?? IncidentAt(victimSector);
var trader = team.Where(CanLeavePost).MinByOrNone(b => EtaToTradeAngle(b, cue));
trader?.PushTemporaryOrder(CheckAngle(cue), plan.Version, cue.ExpiresAt);
```

**Teste.** Morte na janela por conector: um aliado apto abre o ângulo, o outro mantém a cobertura. Mover o assassino após sumir: o ponto comunicado não se move. Repetir com parede, ninguém apto, parceiro desarmando e dois alertas do mesmo duelo. Exigir uma atribuição por incidente e nenhum giro instantâneo imposto pelo alerta.

### 04 · P0 · Defeito — os ouvidos dos dois times compartilham a mesma memória

[O armazenamento](src/CsBotManager/TacticalCalloutSystem.cs#L24-L30) é por setor e guarda `IsEnemy` sem identificar o ouvinte. [A gravação](src/CsBotManager/TacticalCalloutSystem.cs#L420-L495) pode marcar o tiro como inimigo se **algum** rival ouviu. [A consulta](src/CsBotManager/TacticalCalloutSystem.cs#L110-L145) aceita atividade recente no setor do candidato. Um som não identifica todos os ocupantes, nem deve confirmar que estão visíveis. Setores adjacentes também podem ter paredes.

**Implementação.** Trocar o booleano global por `AudioCue(round, listener, sourceTeam, heardSector, kind, at, confidence)`. Gerar para ouvintes elegíveis no instante do evento. Separar memória pessoal de aviso compartilhado, com atraso e perda de precisão. Limpar na troca de lado, round ou dono do slot. Não consultar o setor verdadeiro atual do adversário para decidir se foi ouvido.

```csharp
foreach (var listener in AudibleListeners(sound))
    memory[round, listener.Id].Add(EstimateSector(listener, sound));
var cues = memory[round, self.Id].Fresh(now).Where(c => c.SourceTeam != self.Team);
```

**Teste.** TR atira perto de CT1 e longe de CT2. Só CT1 reage de imediato; CT2 pode receber a call depois. Um TR silencioso no mesmo setor não aparece como segundo contato. Repetir após inverter lados e reutilizar slot. Verificar que som de aliado nunca vira contagem de inimigos.

### 05 · P1 · Risco — arma vazia não é autorização para atirar

[CombatAdapter](src/CsBotManager/CombatAdapter.cs#L89-L141) pede `slot2` e injeta `IN_ATTACK` por 300 no mesmo fluxo, se a primária está vazia e o contato percebido está perto. [A percepção aceita áudio](src/CsBotManager/TacticalCalloutSystem.cs#L118-L130). O pedido não prova que a pistola foi equipada, tem munição ou que houve disparo.

**Implementação.** Separar escolha da arma, confirmação e fogo. Preferir o disparo nativo; se o plugin precisar decidir, validar arma ativa, prontidão, visibilidade e corredor sem aliado no tick da decisão. Sem secundária útil, procurar cobertura antes de recarregar. Cancelar se o alvo desaparecer ou a vida mudar.

```csharp
if (primary.Empty && pistol.Loaded && exposed) return RequestSwitch(pistol);
if (!active.Ready || !seenNow || teammateInLane) return HoldFire();
return DelegateFireToNative();
```

**Teste.** Simular troca que demora, pistola vazia, contato só auditivo e colega cruzando a mira. Nenhum pedido de ataque nessas condições. No caso positivo, associar `weapon_fire` à arma efetivamente equipada, não ao comando de troca.

### 06 · P1 · Evolução — ganhar o duelo pela pré-mira e pela parada

[Controle de olhar](src/CsBotManager/MovementArbitrator.cs#L918-L951) e [proteção de pitch](src/CsBotManager/BotLocomotionDriver.cs#L916-L931) são pontos de integração. O segundo pode zerar a inclinação abruptamente. Não assumir que o plugin domina todos os disparos ou que uma configuração de cabeça produz precisão profissional.

**Implementação.** Durante deslocamento, mirar a quina que será revelada, na altura esperada conforme desnível e postura provável. Ao surgir contato, preservar o ângulo já preparado e ceder a um único controlador de combate. Usar perfil por arma: rifle freia antes da primeira bala e interrompe rajada longa se perder precisão; AWP prioriza linha estreita e saída após tiro; SMG permite mais mobilidade curta. Separar aquisição inesperada de reaparecimento previsto. Amostrar a latência uma vez por encontro, não a cada tick. Não corrigir recuo por teleporte nem simular humanidade com tremor aleatório.

```csharp
if (!seenNow) return PreAim(nextExposedEdge, pose, angularSpeedLimit * dt);
var duel = encounters.GetOrStart(life, contact.Id, firstVisualTick, wasPreAimed);
if (duel.Acquiring(now) || !weapon.AccurateEnough(speed, range)) return BrakeAndTrack();
return NativeDuel(weapon, clearFriendlyLane);
```

**Teste.** Comparar saída de caverna contra CT preparado e aparição lateral surpresa, com rifle, SMG e AWP. Registrar erro angular antes do contato, tempo de visão até primeiro tiro, velocidade no tiro, tiros por rajada e giros por tick. Separar disparos de prefire por ângulo conhecido. A vantagem deve aparecer primeiro na pré-mira e na parada; rejeitar melhoria de abates acompanhada de mira seguindo oclusões ou saltos angulares. Calibrar com referências observadas, não com um número universal de milissegundos.

### 07 · P1 · Risco — depois do abate, limpar o próximo ângulo em vez de andar de ré

[MidRoundAdapter](src/CsBotManager/MidRoundAdapter.cs#L382-L412) consulta jogadores vivos em 750 unidades mesmo sem visão. Se não achar outro, calcula um recuo de 120 unidades pelo yaw e mantém foco na vítima. A posição de um adversário silencioso pode mudar a ação; o ponto para trás não é necessariamente cobertura.

**Implementação.** Após a eliminação, reavaliar as entradas expostas a partir de informações da equipe e das responsabilidades dos aliados. Manter o ângulo se houver chance de segunda entrada; se exposto a duas linhas, mover lateralmente até cobertura navegável sem virar as costas. Não recuar automaticamente.

```csharp
var lane = PickUncoveredLane(visibleGeometry, sharedIntel, allyAssignments);
var cover = FindReachableCoverKeepingSight(lane, pawn);
return cover.IsSafer ? StrafeTo(cover, face: lane) : Hold(lane);
```

**Teste.** CT mata Palácio e Caverna segue descoberta: verificar o ângulo seguinte, com e sem aliado cobrindo Caverna. Repetir com adversário escondido dentro e fora dos 750 sem pistas; decisões idênticas. Colocar uma parede atrás do CT: nenhum recuo contra ela.

## Movimento: obedecer à rota sem parecer puxado por um fio

### 08 · P0 · Defeito — o mesmo salto tem regras diferentes conforme a origem

[MicroMove](src/CsBotManager/MicroMoveEngine.cs#L1095-L1107) exige subida de 20 a 64 unidades, veta agachamento e combate. [O filtro não canário](src/CsBotManager/MovementArbitrator.cs#L958-L984) reconhece `Window`/`StepUp` pelo texto, usa 96 ticks e pode recusar MicroMove sem essa descrição. São vetos independentes, não um único `plano && combate`. Um salto necessário para sair da janela pode terminar **abaixo** de onde começa. A diferença até o destino final também não mede o obstáculo imediato.

**Implementação.** Usar [GeometricTransitionPlanner](src/CsBotManager/GeometricTransitionPlanner.cs#L445-L487) para classificar a aresta local e [JumpExecutionGate](src/CsBotManager/JumpExecutionGate.cs#L9-L24) para guardar pulso e aterrissagem. MicroMove sugere o gesto, não decide a travessia. Um único filtro no executor por caminho, inclusive o experimental, com autorização tipada por rota, trecho, posição de saída, zona de pouso e validade. Distinguir queda simples de salto de vão e de agachamento necessário. Combate cancela salto cosmético, não altera uma travessia já no ar.

```csharp
bool allow = edge.RequiresJump && edge.ValidFor(route, position) && onGround
          && landingClear && !gate.AlreadyIssued(edge.Id, attempt) && gate.Ready(now)
          && (!inCombat || edge.IsCommittedEscape) && (!duck || edge.RequiresDuck);
return allow ? buttons | Jump : buttons & ~Jump;
```

**Teste.** Mesmo pedido por ONNX, rota, recuperação e caminho experimental: corredor plano e rampa caminhável sem pulso; janela → meio com vão validado e Tetris com degrau real, um pulso por tentativa; descida andando sem pulo; `WindowShopping` sem efeito. Cruzar com combate e pouso bloqueado. Comparar pedido, botão final, saída do chão e pouso; separar salto nativo de comando do plugin. Ver [testes semânticos](tests/CsBotManager.Tests/Phase17SemanticAndJumpTests.cs).

### 09 · P0 · Risco — separar a direção da corrida da direção da mira

[Arbitragem](src/CsBotManager/MovementArbitrator.cs#L861-L877) chama a [ponte de navegação](src/CsBotManager/MovementAuthorityIsolation.cs#L475-L501), que usa `abs(vz) < 35` e pode impor velocidade XY e yaw via `Teleport`. Velocidade vertical pequena também ocorre no ápice de um salto. O método altera velocidade/ângulo, **não posição** nesse trecho. Pode disputar a frenagem, o strafe e o controle aéreo.

**Implementação.** Deixar o destino com o plano, o próximo corredor com a malha e a execução fina com um único escritor. Consultar estado real de chão e escada. Tentar comando nativo primeiro; intervenção só após falta de progresso mensurada, com aceleração limitada, motivo e prazo. Invalidar recuperação em combate, C4, troca de rota e respawn. Manter orientação independente do vetor de movimento.

```csharp
if (!onGround || onLadder || objectiveLocked || fighting) return YieldMotor();
if (progress.AdvancingAlongPath) return NativeMove(nextCorner, lookLane);
return BoundedRecovery(nextCorner, maxAcceleration * dt, attemptId);
```

**Teste.** Janela no ápice, escada, curva de Mercado, deslocamento lateral mirando Palácio e freada ao ver contato. Esperar zero correção horizontal no ar e nenhum giro de navegação durante combate. Medir variação de velocidade por tick e progresso ao longo da rota, não só distância em linha reta ao destino. Comparar também com a ponte desligada para não reintroduzir o rush nativo.

## Defesa, ataque e o jogador humano

### 10 · P0 · Defeito — “Bombsite A” também contém a letra B

[Crossfire CT](src/CsBotManager/CtDefenseController.cs#L63-L96) testa `Contains("B")` antes de A. Nesse ramo, `Bombsite A` entra na lista B. [A consulta alternativa](src/CsBotManager/CtDefenseController.cs#L445-L472) também usa substring. [A detecção de pressão](src/CsBotManager/CtDefenseController.cs#L200-L224) pode marcar `Bombsite A` como A **e** B e acionar antifake. São caminhos condicionais: o ramo com formação completa pode desviar do primeiro. É uma hipótese prioritária para “mandei A e foram B”, não a atribuição definitiva daquele round.

**Implementação.** Resolver uma única vez no perfil do mapa, por ID, aliases exatos normalizados e setor associado. Usar `Site.A`, `Site.B`, `Mid`, `Unknown` internamente. Mid pode dar acesso aos dois lados, mas não confirma nenhum. Usar a mesma resolução no [pivô TR](src/CsBotManager/TrMacroPivotController.cs#L327-L330), nunca o texto do título da tática. Em caso desconhecido manter posto e registrar a chave.

```csharp
var site = profile.ResolveSector(normalizedSectorId).AssociatedSite;
if (site is not (Site.A or Site.B)) return KeepAssignment();
pressure[site].Observe(cue); // um único lado por evidência
```

**Teste.** Casos parametrizados `Bombsite A`, `Bombsite B`, `A`, `B`, `Palácio`, `Tapete`, `Meio`, `desconhecido`. A primeira entrada não pode incrementar B nem disparar antifake sozinha. Integrar “todos A” com quatro bots e com cinco: conferir o setor do destino físico e não apenas o nome da call.

### 11 · P0 · Defeito — quatro bots e um humano não são cinco bots

[A formação padrão](src/CsBotManager/TacticalOrderMaterializer.cs#L440-L448) completa a lista com `list.Count + 1`. Com slots `[2, 3, 5, 9]`, acrescenta outro `5`; [a gravação por chave](src/CsBotManager/TacticalOrderMaterializer.cs#L527-L540) pode sobrescrever um posto. [Outra remarcação](src/CsBotManager/TacticalOrderMaterializer.cs#L557-L602) usa `10 + i` quando faltam bots. Esses valores não identificam necessariamente o humano. Isso permite validar cinco funções no papel sem cinco donos reais.

**Implementação.** Separar o modelo abstrato da formação de seus ocupantes. Reservar primeiro ordens humanas explícitas; depois distribuir as funções restantes entre jogadores reais por tempo de chegada, arma e compatibilidade. Para cinco vagas, enumerar permutações viáveis no momento da escalação é suficiente. Uma vaga não preenchida é uma lacuna declarada. Só publicar depois de validar unicidade de dono, função e spot.

```csharp
var free = formation.Seats.ExceptBy(humanClaims.Select(c => c.SeatId), s => s.Id);
var draft = MinCostMatching(realBots, free, cost: TravelAndRoleCost);
if (!UniqueOwners(draft) || !CoversRequiredLanes(draft, humanClaims)) return Replan();
return CommitAtomic(draft, humanClaims);
```

**Teste.** “Eu fico meio” em 2-1-2: humano no meio, dois bots A e dois B. Se o humano assumir A, sobram um A, um meio e dois B. Permutar slots, incluir slot 5, testar dois humanos, espectador e desconexão. Nenhuma ordem para jogador inventado. Distinguir “eu fico meio neste round” de “fixo meio”: só a segunda sobrevive ao round, e deve ser revalidada na troca de lado/mapa.

### 12 · P0 · Risco — a call nova deve vencer a resposta antiga e nunca mudar o rival

[Chat](src/CsBotManager/CsBotManagerPlugin.cs#L2127-L2160) pode aplicar uma call léxica antes de incrementar a sequência assíncrona. [O retorno](src/CsBotManager/CsBotManagerPlugin.cs#L2196-L2223) verifica a sequência global e publica também em `_currentPlan`. [A fumaça](src/CsBotManager/CsBotManagerPlugin.cs#L2008-L2026) entrega esse mesmo plano a controladores TR e CT. Existe risco tanto de resposta atrasada substituir a mais nova quanto de um evento ler o lado errado.

**Implementação.** Uma versão por `(partida, round interno, lado, domínio)`. Reservar no recebimento de toda ordem válida, inclusive léxica, voz e troca manual. Separar domínio de plano, pedido de arma e nota. Aplicar só no thread do jogo com autor ainda válido; callbacks recebem plano do lado, não o último mostrado na HUD. Sem plano daquele lado, preservar estado seguro, nunca pegar o adversário.

```csharp
var ticket = versions.Begin(match, roundId, side, CommandDomain.Plan);
var draft = TryLexical(input) ?? await InterpretAsync(snapshot, input);
OnGameThread(() => { if (versions.IsCurrent(ticket) && SameAuthorAndTeam(ticket))
    plans[side].Commit(draft, ticket); });
```

**Teste.** Atrasar artificialmente “vamos B”, aplicar “todos A” por via rápida e liberar a resposta antiga. A deve continuar ativa, inclusive após smoke. Em paralelo ordenar B no outro time, depois reiniciar round com o mesmo placar. Conferir `ticket, side, accepted/rejected, reason` e os destinos efetivos.

### 13 · P0 · Defeito — “não entra”, “banga A” e “despausar” podem fazer o contrário

[Atalhos de voz](src/CsBotManager/VoiceCommandBridge.cs#L239-L267) chamam execução por substring (`entra`, `vai`, `go`), antes de analisar negação. `segura agora` contém `go`; `banga A` contém `b` em **banga**, podendo selecionar Tapete. [Pausa](src/CsBotManager/VoiceCommandBridge.cs#L328-L340) testa `pausar` antes de `despausar`. [O autor](src/CsBotManager/VoiceCommandBridge.cs#L211-L219) é o primeiro não bot da lista. Melhorar o LLM não corrige um retorno antecipado.

**Implementação.** Unificar voz e `!tatica` após transcrição. Resolver emissor pela sessão vinculada; se ambíguo, não ordenar. Separar intenção, negação, setor, duração e condição temporal. Usar tokens inteiros, expressões compostas e aliases do mapa; distinguir “não entra” de “não segura, entra”. Enviar ambiguidade ao interpretador com saída tipada, sem executar até validar. Responder com ação real ou motivo de recusa.

```csharp
var clauses = ParseClauses(Normalize(text), activeMap);
var cmd = ResolveIntent(clauses, speaker, side);
if (cmd.Ambiguous || !cmd.HasValidScope) return AskForClarification();
return DispatchOnce(cmd.Id, cmd); // mesma política para voz e texto
```

**Teste.** Reproduzir frases acima, “vai de flash, não entra ainda”, “me dá uma AK”, “estou com AK”, “eu fico meio” e “entra quando estourar”. Verificar intenção, destinatário, setor, momento e ausência de efeitos extras nas duas entradas. Inverter ordem de dois humanos e inserir espectador. Estender [testes do dicionário](tests/CsBotManager.Tests/TacticalDictionaryRetrieverTests.cs) até o despacho, não só a busca.

### 14 · P1 · Risco — um plano precisa chegar aos pés e aos olhos do bot

[Consulta de ordem](src/CsBotManager/Models.cs#L384-L402) prioriza slot sobre função. [Defesa](src/CsBotManager/CtDefenseController.cs#L82-L118) pode editar a função, enquanto [RoleManager](src/CsBotManager/RoleManager.cs#L338-L356) tenta sincronizar cópias. [A troca automática](src/CsBotManager/PlayerIntentTracker.cs#L58-L85) pode redirecionar os aliados. Não basta exibir “2-1-2” se o consumidor lê outra ordem ou se o humano só atravessou um setor.

**Implementação.** Uma ordem executável por slot e revisão, função como índice, não segunda cópia. Dar à ordem uma zona de chegada, linha a vigiar e condição de saída. Autorizar desvio temporário de defesa imediata, depois retomar se a revisão continua válida. Exigir permanência e orientação compatível para inferir troca humana; uma reserva explícita prevalece. Em pressão sem C4, liberar primeiro o rotador; o último defensor só abandona o lado por motivo explícito.

```csharp
var order = plans[side].Orders[slot];
if (emergency.Valid) return Interrupt(order, emergency, resumeRevision: order.Revision);
if (!order.Zone.Contains(position)) return Approach(order.Zone, preAim: order.EntryLane);
return HoldUntil(order.Lane, order.ReleaseCondition);
```

**Teste.** Jogador cruza meio indo A: não trocar automaticamente. Depois assume meio: um bot troca e confirma sua cobertura. Na A, um vigia Palácio, outro Caverna; na B, um Tapete e outro Short. Uma flash não desmonta o lado oposto. Registrar `issued → accepted → moving → arrived → holding → released`, com olhar, motivo e último escritor. Distinguir posição ocupada sem ângulo útil de defesa efetiva.

### 15 · P1 · Defeito — morte do primeiro TR não prova que faltou troca

[O evento de morte](src/CsBotManager/CsBotManagerPlugin.cs#L1881-L1902) aciona mais de um adaptador. [O pivô TR](src/CsBotManager/TrMacroPivotController.cs#L275-L290) classifica morte precoce do Entry ou Rotator como `EntryDeathNoTrade` já no evento, sem aguardar o parceiro. [A seleção de resposta](src/CsBotManager/TrMacroPivotController.cs#L317-L344) sorteia a alternativa sem filtrar ali o tempo disponível. Proteger apenas o outro adaptador não basta.

**Implementação.** Abrir oportunidade de troca com ID, prazo, parceiro e ângulo alcançável. Se o parceiro neutralizar o autor ou conquistar espaço, continuar. Se falhar, considerar utilitárias, caminho da C4, defesa observada e relógio antes de variar entre ações viáveis. Um único coordenador confirma a revisão do plano, cancela timers antigos e informa a equipe.

```csharp
if (trade.Pending && trade.PartnerCanPeek && !trade.Expired) return SupportTrade();
if (trade.Converted || entry.SpaceSecured) return ContinueExecute();
var options = routes.Where(r => r.BombEta + r.ClearTime + plantTime + margin < left);
return options.Any() ? BestExpectedRound(options) : EmergencyDecision();
```

**Teste.** Entrada A, primeiro TR morre e o segundo mata logo depois: não girar. Repetir com aliado distante, com parede entre os dois e com C4 caída. No fim do round, rejeitar B se a bomba não chega a tempo. O mesmo incidente não pode gerar dois pivôs.

### 16 · P1 · Evolução — aliado que prepara a minha entrada sem bloquear minha saída

Usar o [agendador de abertura](src/CsBotManager/TeamOpeningRouteScheduler.cs#L7-L38) como ponto de integração, estendendo a coordenação para a próxima quina. Sair em horários distintos não garante troca útil quando o primeiro para ou corre.

**Implementação.** Formar duplas com funções de abrir e trocar, inclusive com humano. O segundo espera fora da linha de recuo do primeiro, pronto para ver o mesmo duelo logo depois, sem oferecer duas vítimas alinhadas. O terceiro protege outra linha ou prepara utilitária. Se o humano parar, preservar a saída; se avançar, ajustar pelo tempo até a quina, não por distância fixa. Em vantagem numérica, preferir contato simultâneo em duas linhas a duelos individuais.

```csharp
var peek = PredictExposure(entry.Path, entry.Speed, corner);
var support = PickReachableOffset(peek, exclude: entry.RetreatCorridor);
if (!support.Safe) return CoverOtherLane();
return ScheduleTrade(support, peek.EstimatedAt, flash.ExpectedPop);
```

**Teste.** Caverna e Tapete com humano andando, correndo, recuando e parando para lançar. Registrar tempo entre exposições, colisões, aliado na linha de tiro e rota de escape livre. Em 2x1, testar abertura dupla e cenário em que um deve apenas vigiar a C4. Não punir quem manteve a cobertura correta.

## Utilitárias: planejar, executar e verificar o efeito

### 17 · P0 · Defeito — uma granada solicitada já conta como detonada

[ThrowUtility](src/CsBotManager/BotLocomotionDriver.cs#L1837-L1875) registra a detonação na coordenada desejada antes de equipar. [O coordenador](src/CsBotManager/UtilityAndClockCoordinator.cs#L85-L101) cria um bloqueio temporário e [o evento real](src/CsBotManager/CsBotManagerPlugin.cs#L1995-L2006) volta a registrar smoke onde caiu. Se o bot morrer ou errar, pode ficar um bloqueio fictício. [O filtro](src/CsBotManager/UtilityAndClockCoordinator.cs#L37-L54) recebe o tipo, mas decide pelo ponto e tempo.

**Implementação.** Separar `Reserved → Equipped → Released → Detonated → Expired` de `Cancelled/Unknown`. Reserva curta evita duplicação de plano; só a detonação observada cria efeito espacial. Relacionar por round, lançador e entidade quando disponível; caso contrário usar janela temporal e tipo sem forçar associação ambígua. Efeitos simultâneos precisam de IDs distintos. Remover efeito pela expiração/extinção do motor quando disponível.

```csharp
var ticket = reservations.TryClaim(round, owner, kind, lane, deadline);
if (!ticket.Valid || !inventory.Has(kind)) return Cancel(ticket);
// No evento observado, não no pedido:
activeEffects.Upsert(eventId, observedKind, observedPosition, observedTime);
reservations.ResolveIfUnambiguous(observedThrow);
```

**Teste.** Sem smoke, morte antes de soltar, lançamento errado, evento duplicado e dois bots mirando a mesma passagem. Esperar nenhum efeito antes do evento, um efeito por entidade e posição real em caso de erro. Morte depois de soltar não apaga o projétil. Medir separadamente pedidos, liberações, detonações e efeito tático.

### 18 · P0 · Defeito — “abre agora” sem confirmar a flash

[Pedido de flash do humano](src/CsBotManager/CtDefenseController.cs#L553-L572) escolhe o mais próximo, passa só `43` e avisa após 1,2 s. O setor aparece na mensagem, mas não vira alvo nesse lançamento. [Sem coordenadas](src/CsBotManager/BotLocomotionDriver.cs#L1818-L1835), a mira segue o yaw atual. A mensagem pode mandar o jogador abrir mesmo quando nenhuma flash saiu.

**Implementação.** Selecionar quem possui flash e consegue lançá-la de abrigo até o setor pedido sem abandonar uma função crítica. Calcular onde deve estourar em relação à quina e à visão dos aliados. Informar **só ao time** “preparando”, “saiu” e “cancelada”; sinalizar abertura a partir da liberação confirmada e tempo de voo validado. Não anunciar estratégia em `PrintToChatAll`. O sinal de abertura deve ser cancelável antes da liberação.

```csharp
var play = FindSafeFlash(requestedLane, team, entry.Route, knownThreats);
if (play == null) return TellTeam("Sem flash segura; segura a entrada");
return ArmOnRelease(play, flight => CuePeekAt(flight.PopAt - entry.TimeToExpose));
```

**Teste.** Pedir flash Caverna com bot olhando para B, primeiro sem granada, depois com outro suporte habilitado. Repetir com humano olhando a explosão, bot morto, lançamento atrasado e mudança de plano. Medir cegueira útil no adversário e duração de cegueira aliada separadamente. Não orientar entrada por timer sem projétil.

### 19 · P1 · Risco — validar a trajetória, não apenas apontar para cima

[Arco e execução](src/CsBotManager/BotLocomotionDriver.cs#L1818-L1834) elevam o alvo conforme distância. [Temporizadores](src/CsBotManager/BotLocomotionDriver.cs#L1865-L1935) fazem a troca e o ataque; o caminho alternativo envia `+attack` sem a mesma conferência da arma. Um teto ou batente invalida o arco, e um callback tardio pode agir sobre a arma errada.

**Implementação.** Criar catálogo por mapa e versão com origem e tolerância, posição dos olhos, postura, pitch/yaw, tipo de lançamento, velocidade de saída, sequência de botões, janela de soltura, região e tempo de efeito esperados. Começar com lançamentos parados repetíveis antes de corrida e jumpthrow. Uma reserva exclusiva de mira e arma é revogada por morte, combate, mudança de ordem ou timeout. Só limpar o olhar se ainda pertencer ao lançamento. Nunca deduzir um lineup validado de coordenadas inventadas.

```csharp
if (!token.IsCurrent(life, plan) || !activeWeapon.Matches(recipe)) return AbortAndRelease();
if (!recipe.StartPose.Contains(pose) || !Aligned(view, recipe)) return AlignOrTimeout();
return ExecuteRecordedInputs(recipe, tick - startTick);
```

**Teste.** Validar separadamente smoke Janela, CT e Jungle, flash sobre Rampa e incendiária em posição coberta. Perturbar origem e velocidade, bloquear o teto, forçar troca de arma e cancelar antes de soltar. Comparar ponto observado e tempo de efeito com a região e janela especificadas. Rejeitar receita fora da tolerância, sem disparar o rifle nem deixar ataque preso.

### 20 · P1 · Defeito — uma smoke própria pode provocar resposta dos dois lados

[O evento](src/CsBotManager/CsBotManagerPlugin.cs#L1995-L2026) aciona reação CT, avaliação TR e pressão sem distinguir ali o time de quem lançou, atribui `isEnemy: true` e usa Meio se não localizar o setor. [A resposta incendiária](src/CsBotManager/UtilityAndClockCoordinator.cs#L104-L128) seleciona o CT mais próximo, envia comando direto e declara efeito. [O pivô TR](src/CsBotManager/TrMacroPivotController.cs#L294-L314) considera concentração de aliados perto da utilitária. Uma smoke de execução pode ser lida como barreira inimiga.

**Implementação.** Distinguir efeito físico de evidência tática. Toda fumaça pode obstruir; só informação legítima sobre origem e contexto muda a leitura do ataque. Uma smoke da equipe não confirma pressão rival. Origem desconhecida permanece desconhecida. Centralizar o lançamento reativo no executor do item 17 e evitar fogo onde a fumaça deve apagá-lo.

```csharp
UpdatePhysicalOcclusion(smoke);
if (smoke.MatchesOwnPlan(team) || !evidence.SupportsPush(team)) return KeepSetup();
var edge = FindDryChokeBeyondSmoke(smoke, predictedEntry);
return edge.SafeForAllies ? RequestIncendiary(edge) : HoldExitAngle();
```

**Teste.** Comparar smoke própria, adversária e desconhecida no mesmo local, com e sem passos. Verificar que a primeira não desmonta o execute, que a desconhecida não vira automaticamente Meio e que dois estímulos da mesma granada não contam como duas evidências. Sem incendiária não registrar fogo.

### 21 · P1 · Evolução — comprar e encadear utilitárias para uma jogada específica

Partir das [necessidades declaradas da estratégia](src/CsBotManager/TacticalUtilityIglEngine.cs#L742-L755) e do [coordenador](src/CsBotManager/UtilityAndClockCoordinator.cs#L28-L57). Presença no inventário não garante que o lançador chegou a tempo ou que pode largar a arma.

**Implementação.** Traduzir a call em tarefas com dono, substituto, pré-condições e prazo. Na A: bloquear as linhas que realmente ameaçam a entrada, limpar posição fechada, flash para a dupla e preservar recurso pós-plant. No CT, escalonar contenção para não gastar tudo no primeiro ruído. Escolher por benefício esperado menos dano aliado, exposição do lançador e custo de perder a granada mais tarde.

```csharp
var feasible = jobs.Where(j => j.HasOwner && j.ReadyBefore(deadline) && j.SafeForTeam);
var best = feasible.MaxByOrNone(j => j.ControlGain - j.FriendlyRisk - j.Exposure - j.FutureCost);
return best == null ? HoldResources() : ReserveAndSchedule(best);
```

- **Smoke:** cortar uma linha, sem cegar a própria AWP ou isolar quem já entrou. Testar cobertura parcial e renovação antes de dissipar.
- **Flash:** combinar com abertura concreta. Testar aliado virado, parceiro atrasado e segunda flash só quando existir nova janela de duelo.
- **HE:** priorizar grupo inferido por contatos recentes ou posição de plant plausível. Testar inimigo que saiu do último contato e aliado entrando na área; não usar coordenada oculta atual.
- **Molotov/incendiária:** desalojar ou atrasar uma passagem; nunca fechar a única saída do entry. Testar smoke que apaga o fogo e rota alternativa.
- **Decoy:** opcional, com desvio planejado e sem desfalcar compra necessária. Testar se o próprio time não interpreta o som como confirmação de ataque.

**Teste.** Remover o lançador de Jungle após a compra. Reatribuir se houver substituto com tempo; caso contrário anunciar a linha aberta e adaptar a entrada. Avaliar linhas efetivamente neutralizadas e utilitárias sobrepostas sem necessidade, não premiar bolso vazio no fim do round.

## Economia, C4 e decisões de fim de round

### 22 · P0 · Defeito — o drop pode descontar saldo e remover arma antes de confirmar entrega

[EconomyManager](src/CsBotManager/EconomyManager.cs#L648-L698) aceita `ak47` mesmo para CT, debita saldo, pode remover a primária anterior, chama `GiveNamedItem` e anuncia sucesso sem conferir a posse. Entregar diretamente também não equivale a comprar e largar uma arma no chão. Um CT pode repassar uma AK recuperada, não comprá-la como TR.

**Implementação.** Priorizar uma arma transferível já disponível. Para compra nova, validar lado, loadout, zona, janela de compra, saldo, colete, kit e utilitárias reservadas. Usar compra e drop do motor no modo competitivo; acompanhar entidade, recebedor e saldo. Distinguir “no chão” de “recebida”. Não apagar o equipamento do humano; se a compra ocorreu mas ninguém pegou, não criar arma ou reembolso duplicado.

```csharp
if (requests.Seen(id)) return requests.LastState(id);
var offer = FindOwnedTransfer(team, item) ?? FindLegalPurchase(team, item, budget);
if (offer == null) return ExplainAlternative();
return TrackUntilPickup(id, offer, recipient); // confirmação por inventário
```

**Teste.** CT pede AK sem arma recuperada, doador morto, compra encerrada, jogador já armado, recusa do motor e pedido repetido por voz/chat. Conferir saldo antes/depois, entidade única e recebedor correto. Em eco, preservar compra coletiva seguinte; no último round do lado, não poupar por um futuro que não existe. Estender [EconomyAndIglTests](tests/CsBotManager.Tests/EconomyAndIglTests.cs).

### 23 · P1 · Risco — estar perto do plantador não significa cobrir o plant

[SiteClearAndPlantController](src/CsBotManager/SiteClearAndPlantController.cs#L96-L117) considera qualquer CT percebido no trecho de veto e usa aliado a até 900 unidades ou permanência de 3,5 s como sinal para liberar. Um colega atrás de uma parede, olhando para outro lado, pode satisfazer a distância. Um som fora do bomb não equivale a uma linha de tiro sobre o plant.

**Implementação.** Mapear linhas que expõem cada região legal de plant. Contar cobertura somente por aliado com ângulo útil, arma pronta e visibilidade da entrada. Escolher plant protegido sob risco; plant aberto para Rampa/Palácio ou Tapete apenas quando alguém puder defendê-lo depois. Se o humano planta, bots cobrem em vez de atravessar a frente. Se a C4 cair, eleger um recuperador e um protetor.

```csharp
var candidates = legalPlants.Where(p => p.Eta + plantDuration + margin < roundLeft);
var pick = candidates.MaxByOrNone(p => CoveredLanes(p) + PostPlantValue(p) - Exposure(p));
return pick == null ? ResolveUrgency() : AssignCoverThenPlant(pick);
```

**Teste.** Aliado próximo atrás de parede contra aliado mais longe com linha útil, CT apenas ouvido e relógio crítico. Verificar início e término do plant, nenhuma interrupção por navegação comum e dois setores de pós-plant complementares. Em 1x1, não exigir cobertura impossível.

### 24 · P1 · Risco — decidir retake, fake e save com o tempo que ainda existe

[O cérebro de desarme](src/CsBotManager/CtRetakeAndDefuseBrain.cs#L112-L138) usa faixas fixas e sorteio; [o save](src/CsBotManager/BotLocomotionDriver.cs#L1013-L1035) pode cancelar `-use`, infere B por Y e escolhe coordenadas fixas. O lado da bomba não informa qual porta ameaça o bot que está guardando. Não assumir que cada ramo foi executado na última partida.

**Implementação.** Para cada CT, descontar deslocamento real pela malha, preparação, desarme restante e margem do prazo observado da C4. Preferir o primeiro que consegue terminar, não sempre o dono do kit. Proteger desarme já em curso se viável. Só simular toque se ainda couber sair e iniciar novo desarme completo. Separar relógio da bomba do relógio visual do round. No save escolher abrigo fora de perigo e vigiar a entrada mais provável a partir dali.

```csharp
var slack = bomb.Remaining - pathEta - setup - RemainingDefuse(actor, progress) - margin;
if (actor.Defusing && slack > 0 && allyCover) return MaintainUse();
if (team.All(c => c.Slack <= 0)) return EscapeAndWatchExit();
return CanAffordFullRestart() && baitUseful ? FakeWithCover() : ProtectBestDefuser();
```

**Teste.** CT sem kit já tocando versus colega com kit distante; tempo insuficiente para fake, mas suficiente para concluir; C4 B com saídas de Mercado e Short; defensor humano desarmando. Verificar tempo real até explosão, transição `use`, cobertura, sobrevivência e cancelamentos justificados. Nenhuma troca de plano comum deve interromper um desarme viável.

---

## Rastreabilidade Consolidada e Status Verificado (Fases 0 a 6)

> **Selo de Verificação:** `AUTOMATED_CHECK_PASS` (implementação, compilação `Release`, testes automatizados e partidas controladas em servidor CS2 headless concluídas; pendente exclusivamente homologação pessoal do usuário `APPROVED_BY_USER`).
> **Natureza dos Dados:** `REAL` para builds, testes unitários e telemetria de servidor CS2; `INFERRED` explicitamente marcado para coordenadas geométricas iniciais de lineups ainda não calibradas por trajetória ao vivo em `src/CsBotManager/MapProfiles/de_mirage_lineups.json`.

### Artefatos Finais Implantados e Hashes SHA-256

- **Commit Baseline Pré-Execução:** `b629cdc52eceb617a481a8fe2e6f1971cacab14`
- **Build Final `CsBotManager.dll`:** `2058481ea942859c61a2e5f34ef5f489fe0f37ac93b16cab6b34b69eecb8d713`
- **PDB Final `CsBotManager.pdb`:** `263365e1d1e1a55d8b4d8f2ca60bd8fe4146ca7ec5a4d34f15c39ea011762e5c`
- **Mapa `src/CsBotManager/MapProfiles/de_mirage.json`:** `6a14ddadb15850b568e556c0d96b7d1f4d0f32b3cdedcbf1f4d6b855c247a097` (Backup pré-alteração: `reports/melhorias_pro/phase6/backups/de_mirage.json.bak`, SHA-256 `2f305ddd8b6a69632f1ba9eda3374e3dc2b956ee5e76e7088b96695f04f58715`; Autorização formal: `reports/melhorias_pro/phase6/de_mirage_change_authorization.json`)
- **Lineups `src/CsBotManager/MapProfiles/de_mirage_lineups.json`:** `49cad6da692e446986f4b5bd333aef952b48beda3b886bc9e68b2acd42e2ab3a`
- **Modelo ONNX `mlmove_de_mirage.onnx`:** `6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522`

### Matriz de Rastreabilidade dos 24 Itens

| Item | Fase | Status (`AUTOMATED_CHECK_PASS`) | Principais Arquivos Criados / Modificados | Cobertura de Testes Unitários | Evidência / Ressalva Honesta |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **01** | Fase 1 | `AUTOMATED_CHECK_PASS` | `src/CsBotManager/Perception/PerceptionAndIntelService.cs`, `src/CsBotManager/CombatAdapter.cs`, `src/CsBotManager/TacticalCalloutSystem.cs` | `tests/CsBotManager.Tests/PerceptionAndAimFairnessTests.cs` | `reports/melhorias_pro/phase1/evidence.json` (`1362/1362` hits consistentes em `SpottedByMask` 0-based; `0` vazamentos globais) |
| **02** | Fase 1 | `AUTOMATED_CHECK_PASS` | `src/CsBotManager/Perception/WorldAimTypes.cs`, `src/CsBotManager/MovementArbitrator.cs`, `src/CsBotManager/BotLocomotionDriver.cs` | `tests/CsBotManager.Tests/PerceptionAndAimFairnessTests.cs` | `reports/melhorias_pro/phase1/evidence.json` (eliminado Z duplo `+52 + 56`; `bad_pitch_over_35deg = 0` na partida armada final) |
| **03** | Fase 1 | `AUTOMATED_CHECK_PASS` | `src/CsBotManager/Perception/LegitimateTradeAlertService.cs`, `src/CsBotManager/BotLocomotionDriver.cs`, `src/CsBotManager/CsBotManagerPlugin.cs` | `tests/CsBotManager.Tests/PerceptionAndAimFairnessTests.cs` | `reports/melhorias_pro/phase1/evidence.json` (`0` teleports instantâneos de yaw em alerta) |
| **04** | Fase 1 | `AUTOMATED_CHECK_PASS` | `src/CsBotManager/Perception/PerceptionAndIntelService.cs`, `src/CsBotManager/TacticalCalloutSystem.cs` | `tests/CsBotManager.Tests/PerceptionAndAimFairnessTests.cs` | `reports/melhorias_pro/phase1/evidence.json` (memória sonora por ouvinte sem vazamento entre times) |
| **05** | Fase 5 | `AUTOMATED_CHECK_PASS` | `src/CsBotManager/CombatAdapter.cs` | `tests/CsBotManager.Tests/ProDuelAndTeamSynergyTests.cs` | `reports/melhorias_pro/phase5/evidence.json` (`HasFriendlyInFireLane`, checagem de pistola + `Clip1 > 0` + visão real) |
| **06** | Fase 5 | `AUTOMATED_CHECK_PASS` | `src/CsBotManager/Combat/ProDuelAndPreAimController.cs`, `src/CsBotManager/BotLocomotionDriver.cs`, `src/CsBotManager/CsBotManagerPlugin.cs` | `tests/CsBotManager.Tests/ProDuelAndTeamSynergyTests.cs` | `reports/melhorias_pro/phase6_final/duel_telemetry.json` (`5.27°` erro angular inicial médio, `8.8 u/s` no tiro; **ressalva:** `native_aim_bottleneck_detected = true`, justificando política neural futura) |
| **07** | Fase 5 | `AUTOMATED_CHECK_PASS` | `src/CsBotManager/MidRoundAdapter.cs` | `tests/CsBotManager.Tests/ProDuelAndTeamSynergyTests.cs` | `reports/melhorias_pro/phase5/evidence.json` (removida varredura onisciente `750u` e recuo cego `120u`) |
| **08** | Fase 2 | `AUTOMATED_CHECK_PASS` | `src/CsBotManager/Movement/UnifiedJumpPolicy.cs`, `src/CsBotManager/MovementArbitrator.cs`, `src/CsBotManager/MovementAuthorityIsolation.cs` | `tests/CsBotManager.Tests/UnifiedJumpAndMotorTests.cs` | `reports/melhorias_pro/phase2/evidence.json` (`invalid_jump_events = 0` em todas as rodadas pós-Fase 2) |
| **09** | Fase 2 | `AUTOMATED_CHECK_PASS` | `src/CsBotManager/MovementAuthorityIsolation.cs`, `src/CsBotManager/MovementArbitrator.cs`, `src/CsBotManager/MicroMoveEngine.cs` | `tests/CsBotManager.Tests/UnifiedJumpAndMotorTests.cs` | `reports/melhorias_pro/phase2/mlmove_comparison.json` (`auto_anomalies` caiu de `25` no baseline para `1–4`; MLMOVE `16.02 Hz`, `p50=1.355ms`, `0 NaN`) |
| **10** | Fase 3 | `AUTOMATED_CHECK_PASS` | `src/CsBotManager/Tactics/MapSiteResolver.cs`, `src/CsBotManager/CtDefenseController.cs`, `src/CsBotManager/TrMacroPivotController.cs` | `tests/CsBotManager.Tests/FormationAndCommandRouterTests.cs` | `reports/melhorias_pro/phase3/evidence.json` (eliminados bugs `.Contains("B")` / `.Contains("A")` por substring) |
| **11** | Fase 3 | `AUTOMATED_CHECK_PASS` | `src/CsBotManager/Tactics/FormationSeatAllocator.cs`, `src/CsBotManager/TacticalOrderMaterializer.cs` | `tests/CsBotManager.Tests/FormationAndCommandRouterTests.cs` | `reports/melhorias_pro/phase3/evidence.json` (sem slots inventados `10+i`, reserva humana validada por time/mapa) |
| **12** | Fase 0/3 | `AUTOMATED_CHECK_PASS` | `src/CsBotManager/Domain/TeamPlanStore.cs`, `src/CsBotManager/VoiceCommandBridge.cs`, `src/CsBotManager/CsBotManagerPlugin.cs` | `tests/CsBotManager.Tests/TeamPlanStoreAndEventsTests.cs`, `tests/CsBotManager.Tests/FormationAndCommandRouterTests.cs` | `reports/melhorias_pro/phase0/evidence.json`, `reports/melhorias_pro/phase3/evidence.json` (isolamento CT/TR + tickets anti-corrida assíncrona) |
| **13** | Fase 3 | `AUTOMATED_CHECK_PASS` | `src/CsBotManager/Commands/UnifiedHumanCommandRouter.cs`, `src/CsBotManager/VoiceCommandBridge.cs`, `src/CsBotManager/CsBotManagerPlugin.cs` | `tests/CsBotManager.Tests/FormationAndCommandRouterTests.cs` | `reports/melhorias_pro/phase3/evidence.json` (roteador único voz+chat com tratamento de negação e escopo) |
| **14** | Fase 5 | `AUTOMATED_CHECK_PASS` | `src/CsBotManager/PlayerIntentTracker.cs`, `src/CsBotManager/RoleManager.cs` | `tests/CsBotManager.Tests/ProDuelAndTeamSynergyTests.cs` | `reports/melhorias_pro/phase5/evidence.json` (exige `>= 2.0s` de permanência contínua + prioridade contra desalocar anchor trancado) |
| **15** | Fase 5 | `AUTOMATED_CHECK_PASS` | `src/CsBotManager/TrMacroPivotController.cs` | `tests/CsBotManager.Tests/ProDuelAndTeamSynergyTests.cs` | `reports/melhorias_pro/phase5/evidence.json` (`HasViableTradePartnerNearby` checa distância viável em `<= 2.2s` antes do pivô precoce) |
| **16** | Fase 5 | `AUTOMATED_CHECK_PASS` | `src/CsBotManager/Tactics/BuddyEntryAndTradeCoordinator.cs`, `src/CsBotManager/BotLocomotionDriver.cs` | `tests/CsBotManager.Tests/ProDuelAndTeamSynergyTests.cs` | `reports/melhorias_pro/phase5/evidence.json` (espacamento `180u–320u`, deslocamento lateral em swing e janela de trade `1.8s`) |
| **17** | Fase 4 | `AUTOMATED_CHECK_PASS` | `src/CsBotManager/Utility/UtilityLifecycleTracker.cs`, `src/CsBotManager/UtilityAndClockCoordinator.cs`, `src/CsBotManager/CsBotManagerPlugin.cs` | `tests/CsBotManager.Tests/UtilityLifecycleAndLineupTests.cs` | `reports/melhorias_pro/phase4/evidence.json` (`3` reservas -> `2` canceladas sem detonação falsa) |
| **18** | Fase 4 | `AUTOMATED_CHECK_PASS` | `src/CsBotManager/Utility/SupportFlashCoordinator.cs`, `src/CsBotManager/CtDefenseController.cs`, `src/CsBotManager/CsBotManagerPlugin.cs` | `tests/CsBotManager.Tests/UtilityLifecycleAndLineupTests.cs` | `reports/melhorias_pro/phase4/evidence.json` (checa posse real de flash + alerta só em `EventGrenadeThrown`) |
| **19** | Fase 4 | `AUTOMATED_CHECK_PASS` | `src/CsBotManager/Utility/UtilityLineupCatalog.cs`, `src/CsBotManager/MapProfiles/de_mirage_lineups.json`, `src/CsBotManager/BotLocomotionDriver.cs` | `tests/CsBotManager.Tests/UtilityLifecycleAndLineupTests.cs` | `reports/melhorias_pro/phase4/evidence.json` (token exclusivo + checagem de arma ativa; lineups marcados como `INFERRED` até calibração ao vivo) |
| **20** | Fase 4 | `AUTOMATED_CHECK_PASS` | `src/CsBotManager/Utility/UtilityLifecycleTracker.cs`, `src/CsBotManager/CsBotManagerPlugin.cs` | `tests/CsBotManager.Tests/UtilityLifecycleAndLineupTests.cs` | `reports/melhorias_pro/phase4/evidence.json` (smoke própria separa oclusão física de pânico/pressão tática) |
| **21** | Fase 4 | `AUTOMATED_CHECK_PASS` | `src/CsBotManager/Utility/UtilityPlayScheduler.cs`, `src/CsBotManager/UtilityAndClockCoordinator.cs`, `src/CsBotManager/CsBotManagerPlugin.cs` | `tests/CsBotManager.Tests/UtilityLifecycleAndLineupTests.cs` | `reports/melhorias_pro/phase4/evidence.json` (score por valor contextual + reatribuição controlada em morte) |
| **22** | Fase 4 | `AUTOMATED_CHECK_PASS` | `src/CsBotManager/EconomyManager.cs`, `src/CsBotManager/CsBotManagerPlugin.cs` | `tests/CsBotManager.Tests/UtilityLifecycleAndLineupTests.cs`, `tests/CsBotManager.Tests/EconomyAndIglTests.cs` | `reports/melhorias_pro/phase4/evidence.json` (Opção A Competitiva Estrita: buyzone, buytime, reserva `$2000`/`$0`, legalidade por time, `EventItemPickup`) |
| **23** | Fase 6 | `AUTOMATED_CHECK_PASS` | `src/CsBotManager/MapProfiles/de_mirage.json`, `src/CsBotManager/SiteClearAndPlantController.cs`, `src/CsBotManager/CsBotManagerPlugin.cs` | `tests/CsBotManager.Tests/PlantAndRetakeClockTests.cs` | `reports/melhorias_pro/phase6/evidence.json` (`plant_spots` A/B, escolta de plant e recuperação de C4 dropada) |
| **24** | Fase 6 | `AUTOMATED_CHECK_PASS` | `src/CsBotManager/NavMeshGraph.cs`, `src/CsBotManager/CtRetakeAndDefuseBrain.cs`, `src/CsBotManager/BotLocomotionDriver.cs` | `tests/CsBotManager.Tests/PlantAndRetakeClockTests.cs` | `reports/melhorias_pro/phase6/evidence.json` (`EvaluateDefuseClock` `5s/10s + pathEta + margin`, save relativo sem `Y > -1000`) |


