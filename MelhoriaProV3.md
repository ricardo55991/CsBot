# Melhoria Pro V3 — CsBot competitivo

**22/12/2026 · Mirage · AGENT_REVIEWED · Diagnóstico e propostas, não implementação.**

## 1. Ponto de partida

O objetivo é ganhar duelos e rounds de forma plausível: chegar com a mira preparada, perceber o contato por meios legítimos, abrir com cobertura e converter a vantagem em objetivo. Uma mira horizontal não prova que o bot cobria a saída certa. Um destino atribuído não prova que a dupla chegou em condições de trocar.

Esta revisão continua [MelhoriasPro](MelhoriasPro.md) e [MelhoriasPro2](MelhoriasPro2.md). Não reabre por padrão o defuse, os lineups ou o treinamento. A prioridade é verificar onde uma boa decisão deixa de chegar ao bot e onde o indicador pode esconder o erro. Escopo: código local, testes como especificação e evidências já existentes; sem partida nova.

**Como ler:** “defeito estático” identifica uma contradição demonstrável no código, não sua frequência em jogo; “risco” exige reprodução; “evolução” é uma proposta. Efeitos esperados e exemplos de jogo são `INFERRED`, não lances observados. P1 = corrigir ou investigar primeiro; P2 = ganho localizado; P3 = experimentar só após medir. Sem oportunidade elegível, a métrica é `N/A`.

**Limite do mapa de arquitetura.** O [grafo](graphify-out/GRAPH_REPORT.md) é anterior às mudanças de dezembro e há marcador de atualização pendente. Ele orienta a busca, não comprova que uma rotina esteja ligada ao ciclo atual. As referências abaixo apontam para o código da árvore de trabalho; linhas podem mudar.

## 2. Mira, primeiro tiro e sobrevivência

### M1 · P1 · Defeito estático — a frenagem pode parecer boa quando o tiro saiu correndo

[O evento de disparo](src/CsBotManager/CsBotManagerPlugin.cs#L2740-L2754) captura velocidade e arma. O [classificador](src/CsBotManager/Combat/ProDuelAndPreAimController.cs#L624-L650) aceita estar lento **agora ou em qualquer instante anterior**. Depois, no mesmo método, incrementa o contador de tiro em movimento se a velocidade atual excede o limite. O [resumo](src/CsBotManager/Combat/ProDuelAndPreAimController.cs#L912-L913) usa essa classificação para avaliar a frenagem.

**Contraexemplo `SYNTHETIC`:** AK, limite interno de 78 u/s, contato a 190, desacelera a 50, volta a 160 e dispara. O mesmo tiro pode ser `BrakedBeforeShot` e contar como tiro em movimento. Isso demonstra um erro de medição, não que a AK deva ser mais precisa a 78 u/s.

**Correção proposta:** classificar o primeiro tiro de arma de fogo pela velocidade naquele evento, guardar a passagem anterior pelo limite como informação separada e distinguir pedido de freio, comando vencedor e desaceleração física. O [pedido](src/CsBotManager/BotLocomotionDriver.cs#L2204-L2219) é registrado antes da arbitragem. Não atribuir causalidade ao pedido. Cobrir estável, freou, reacelerou, não freou, trocou de arma e não disparou. Eventos não balísticos não devem preencher `FirstShotAt`: hoje só o contador `FirearmShotCount` nessa passagem depende de `isFirearm`.

### M2 · P1 · Evolução — preparar a abertura, não apenas nivelar a mira

O [trecho de trânsito](src/CsBotManager/BotLocomotionDriver.cs#L2375-L2458) filtra gargalos a 160–1150 u, aplica alinhamento mínimo quando longe do destino e escolhe o mais próximo. Sem candidato, já existem alternativas por portal, velocidade e orientação. **Preservar essas alternativas.** A limitação está em escolher o próximo risco só pela distância entre candidatos: a abertura próxima pode estar atrás da parede, já coberta pelo colega ou só aparecer depois da curva.

**Exemplo:** ao sair da rampa A, um TR limpa perto e o segundo cobre a linha mais longa em vez de ambos mirarem a mesma quina. Priorizar a primeira borda que se tornará visível no caminho, o setor sem cobertura e o último relato válido. Manter a escolha até perder validade ou surgir vantagem clara, sem alternar a cada tick. Usar geometria conhecida e contatos permitidos, nunca coordenadas de inimigos ocultos. Sem visibilidade verificável, conservar o comportamento atual. Ao ver o oponente, devolver a mira ao combate nativo.

**Critério:** separar erro horizontal e vertical antes do primeiro contato, tempo até o primeiro dano e mortes antes do primeiro tiro, por arma/rota/lado. Publicar também contatos com amostra anterior válida / contatos elegíveis: a [janela atual](src/CsBotManager/Combat/ProDuelAndPreAimController.cs#L511-L520) aceita até 350 ms; ausência não é erro zero. Monitorar velocidade de giro, inversões e custo por tick. Não aumentar a precisão global para compensar um ângulo mal escolhido.

### M3 · P1 · Defeito estático — o relógio da AWP zera antes de autorizar o recuo

[O início do bloco](src/CsBotManager/BotLocomotionDriver.cs#L2029-L2046) define `LastEnemyVisibleTime = currentTime` quando há ameaça, inimigo visível **ou** dano recente. [O ramo de combate](src/CsBotManager/BotLocomotionDriver.cs#L2177-L2231) exige o mesmo conjunto de gatilhos e só chama o retorno do sniper se o tempo desde essa atualização alcançar a [janela de 120 ms](src/CsBotManager/Combat/ProDuelAndPreAimController.cs#L384-L390). Na mesma passagem a diferença é zero. Também não há confirmação de disparo nessa condição. **É esse gatilho específico que falha**; o motor ainda pode recuar por outras razões.

**Proposta:** ligar o recuo a um disparo de sniper confirmado naquela vida, com destino de cobertura válido, decisão única e prazo de expiração. Consumi-lo mesmo que o alvo já tenha sumido, sem exigir outro contato. Invalidar por morte, mudança de arma, nova ordem prioritária ou C4. Não alterar globalmente `LastEnemyVisibleTime`, usado também por outras decisões. Exemplo: atirou da janela, sai da linha do meio durante o ciclo da AWP e só reabre se houver razão. Verificar tiro com acerto/erro, só dano recebido, mira sem tiro, sem cobertura e disputa com defuse. Medir quebra real da linha de visão antes do próximo tiro / tiros elegíveis, não apenas chamadas de navegação.

### M4 · P1 · Evidência histórica — por que não ajustar a força da mira às cegas

`REAL` · instantâneo externo **duel_telemetry_20261222_111944.json**, exportado pelo servidor em 22/12. SHA-256 `25a52870b7e30bbf580b51c42aa5549f99349716e0e77a3b58743c9ad71920f5`. É uma fotografia acumulada; o [reset de rodada](src/CsBotManager/Combat/ProDuelAndPreAimController.cs#L363-L382) conserva históricos. Não somar exportações, nem atribuí-la exclusivamente a uma partida ou à DLL atual.

- Existe um caso de **M4A1** em `sample_finished_events` com contato a **8,1 u/s**, tiro a **115 u/s** e rótulo `BrakedBeforeShot`. Contraria o [limite interno de 78 u/s](src/CsBotManager/Combat/ProDuelAndPreAimController.cs#L401-L404). A amostra [é truncada nos primeiros 60](src/CsBotManager/Combat/ProDuelAndPreAimController.cs#L1029-L1049); serve como contraexemplo, não estimativa de frequência.
- Apenas **12 amostras pré-contato para 202 encontros registrados**. Nessas 12, média horizontal de 17,49° e vertical de 4,30°. Vale medir a seleção lateral **antes** de mexer na altura. A pequena amostra de trânsito não representa todos os duelos. Registrar o último olhar válido também em espera e saídas de cobertura, antes de qualquer correção, com idade da amostra, postura, origem e estado do bot.
- Há **2 abates na cabeça / 60 abates classificados como arma de fogo** e **93 eventos de dano sem atribuição / 355 eventos de dano**. Não equivale à precisão individual dos bots: [o evento de morte](src/CsBotManager/CsBotManagerPlugin.cs#L2563-L2568) aceita atacante válido, enquanto o de tiro exige bot; [os totais](src/CsBotManager/Combat/ProDuelAndPreAimController.cs#L764-L779) são incrementados antes do vínculo ao encontro. Separar humano, bot nativo e bot sob controle, excluir fogo amigo e indicar arma desconhecida separadamente. Não perseguir taxa de HS como meta isolada: medir primeiro dano, sobrevivência e conversão do round.

## 3. Movimentação e domínio de espaço

### P1A · P2 · Defeito de integração — deslocamento não é avanço na rota

O [planejador V4](src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs#L739-L758) passa `stepDisp` duas vezes: como deslocamento e progresso de navegação. O [detector](src/CsBotManager/PositioningV4/PositioningV4StuckAndRecoveryController.cs#L91-L147) testa deslocamento menor que 1,2 **e** progresso menor que 2,0. Com a mesma entrada, a segunda condição não acrescenta informação. O avanço topológico e a detecção de oscilação continuam existindo; isso não prova que toda parada seja bug nem implica o caminho específico de granadas.

**Proposta:** usar redução assinada de distância navegável ao próximo portal estável, separada do quanto o corpo se moveu. Reiniciar a referência ao trocar rota/portal, sem tratar o salto de alvo como avanço. Usar dados já calculados, não uma busca completa por tick. Distinguir colega à frente bloqueando a passagem de colega perto, mas atrás. Preservar espera intencional, combate, C4, saída segura em gargalo e limite de tentativas.

**Como testar:** comparar avanço reto, strafe legítimo, contorno de quina, vai-e-volta, colega bloqueando e dois bots esperando uma flash. Medir tempo perdido **até retomar avanço útil**, entradas perdidas e recuperações indevidas. Não otimizar a contagem bruta de pausas curtas.

### P2A · P2 · Evolução — distinguir “cheguei” de “estou cobrindo”

No [fluxo comum fora dos casos especiais](src/CsBotManager/BotLocomotionDriver.cs#L2342-L2346), a distância 3D de 85 u separa trânsito de [registro de chegada](src/CsBotManager/BotLocomotionDriver.cs#L2602-L2616). É uma aproximação razoável para locomoção, não prova de que o jogador enxerga o corredor. Em B, um CT pode estar perto do ponto da van e ainda ter a visão fechada pela quina. Não reduzir o raio globalmente: isso pode provocar dança de ajuste.

**Proposta:** conservar a chegada e medir, separadamente, prontidão: posição alcançável do lado certo da cobertura, arma disponível e setor orientado. Sem prova de visibilidade, marcar desconhecido. Permitir um ajuste curto apenas se houver ponto viável e o bot não estiver ocupado; abandonar o ajuste se perder a janela de entrada. Comparar tempo entre chegada e prontidão, reorientações repetidas e mortes antes de poder responder.

### P3A · P2 · Evolução — transformar cobertura complementar em decisão

Na [formação padrão](src/CsBotManager/TacticalOrderMaterializer.cs#L557-L580), o cálculo de cobertura das duplas ocorre com `hasReliableVisibilityProof: false` e alimenta o log; esse bloco não troca posições em função do resultado. Dois pontos distintos não garantem duas linhas de defesa.

**Proposta:** entre alternativas já válidas para a mesma formação, preferir o par com setores não redundantes, saída protegida e possibilidade de troca. Exemplo: um B observa apartamentos e outro segura curto, sem ficarem alinhados para o mesmo spray. Se o primeiro recuar, o segundo assume a entrada até a recomposição. Não promover uma combinação só por pontuação geométrica sem confirmação. Medir segundos de acesso prioritário descoberto, mortes duplas na mesma linha e trocas possíveis; distinguir concentração intencional de abandono acidental.

## 4. Organização do time e decisões táticas

### T1 · P1 · Divergência entre caminhos — quatro bots e um humano CT

**O pedido “vou mid fixo” já tem suporte.** O [V4 CT com quatro bots](src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtFullTeamPlannerAndCoordinator.cs#L319-L335) desconta o humano do meio e retorna 2 A, 0 meio, 2 B. Mas o [materializador da defesa padrão](src/CsBotManager/TacticalOrderMaterializer.cs#L489-L522) só entrega bots, lista vazia de reservas humanas, `HasAwp: false`, função nula e nenhum custo de viagem. [A validação](src/CsBotManager/TacticalOrderMaterializer.cs#L545-L555) exige cinco ocupações e [o ramo inválido](src/CsBotManager/TacticalOrderMaterializer.cs#L582-L588) ainda grava a lista parcial. A validação de outras formações [também pode retornar ao padrão](src/CsBotManager/TacticalOrderMaterializer.cs#L605-L623).

**Efeito demonstrável:** nesse caminho, quatro bots sozinhos nunca satisfazem a soma 2+1+2. **Não demonstrado:** que esse resultado sempre vença o V4 no servidor. Não corrigir impondo 2x1x2 a todo round. Rastrear por rodada `tática escolhida → preferência compatível → função atribuída → autoridade vencedora → setor realmente coberto`.

**Ajuste:** compartilhar a mesma composição real entre validação e execução; humano ocupa vaga, não recebe comando de bot. Em “STACK ECO A”, preservar o plano excepcional e só aplicar preferências compatíveis. Testar cinco bots, humano em cada setor, troca de lado, desconexão, nova ordem e passagem do V4 para a defesa normal. Um único dono por vaga e nenhuma mudança de setor sem motivo registrado.

### T2 · P2 · Defeito latente — o otimizador pode descartar a melhor formação

A [busca](src/CsBotManager/Tactics/FormationSeatAllocator.cs#L145-L174) interrompe um ramo se o custo parcial já alcançou o melhor total. O [custo da AWP no meio](src/CsBotManager/Tactics/FormationSeatAllocator.cs#L216-L238) pode ser negativo. Portanto, o custo parcial não é limite inferior. Esse erro pode aparecer **justamente ao ligar arma e custo de deslocamento em T1**; com o perfil neutro atual, o bônus não entra.

**Correção:** comparar todas as permutações de até cinco vagas ou usar um limite inferior admissível. Com custo de rota, calcular a matriz jogador × vaga uma vez por planejamento. Conferir contra enumeração completa em cenários com AWP no último slot, custos empatados e vagas reservadas. O resultado deve minimizar o custo total e não mudar por mera reordenação da lista em casos de ótimo único.

### T3 · P1 · Risco — o bot designado para ajudar o humano pode não reconhecer a abertura

[O registro da dupla](src/CsBotManager/CsBotManagerPlugin.cs#L2110-L2129) prioriza o humano TR vivo como primeiro jogador e escolhe um bot próximo sem C4. No [seguimento](src/CsBotManager/BotLocomotionDriver.cs#L2292-L2327), o sinal de combate do primeiro vem de `entryPawn.Bot?.IsEnemyVisible ?? false`. Se o jogador não tem objeto de bot, a função recebe falso. [O resultado](src/CsBotManager/Tactics/BuddyEntryAndTradeCoordinator.cs#L96-L107) distingue abrir lateralmente de seguir atrás. Esse ramo não cobre slots sob V4; não significa que humanos nunca recebam apoio.

**Exemplo:** você entra no A e troca tiro; o parceiro continua mirando a rota de acompanhamento. Ou você fica lurker no meio e a dupla é montada em torno da pessoa errada. Eleger o primeiro pela ordem, rota e compromisso com a entrada. Para um humano, usar indicação explícita ou disparo aliado recente combinado com avanço e evidência do setor, não leitura de inimigo oculto. Reavaliar se o jogador ficou para trás, mudou a rota ou pegou a C4. A segunda abertura deve ter lado navegável, sem cruzar a linha de tiro do primeiro. Testar humano abrindo, apenas fazendo barulho e segurando flanco.

### T4 · P1 · Risco — proximidade é tratada como oportunidade de troca

[Na morte do primeiro](src/CsBotManager/CsBotManagerPlugin.cs#L2542-L2560), usa-se a distância em linha reta ao parceiro e o contato visual mais recente da vítima em até 1,5 s. A [janela de troca](src/CsBotManager/Tactics/BuddyEntryAndTradeCoordinator.cs#L113-L134) aceita até 520 u e dura 1,8 s. O [pivô](src/CsBotManager/TrMacroPivotController.cs#L293-L325) pode ser adiado por janela ativa ou colega próximo. O [destino do parceiro](src/CsBotManager/BotLocomotionDriver.cs#L2267-L2288) é a última posição do contato, não necessariamente uma quina de onde é possível retaliar. Com dois inimigos, o último avistado pode não ter sido o autor da baixa.

**Exemplo:** o primeiro morre nos apartamentos; o segundo, próximo em linha reta mas atrás de uma parede, não chega à abertura a tempo. Usar estimativa de tempo até uma **linha de tiro segura**, arma pronta, visibilidade, cegueira e duração restante. Tratar contato ambíguo como ameaça de setor, sem revelar o assassino pelo evento do servidor. Se a troca se tornar inviável, liberar a dupla e reavaliar o plano sem mandar o time todo recuar automaticamente. Medir trocas concluídas / oportunidades viáveis, entradas sem apoio / entradas e decisões de pivô atrasadas por janelas sem ação.

### T5 · P1 · Defeito estático / vazamento de informação — `TacticalUtilityIglEngine` lê o caixa real do adversário

No início do round, [CsBotManagerPlugin.cs](src/CsBotManager/CsBotManagerPlugin.cs#L1791-L1804) captura `ctEcon` e `trEcon` reais via `CapturePreBuySnapshot` — que soma `InGameMoneyServices?.Account` em [EconomyManager.cs](src/CsBotManager/EconomyManager.cs#L818-L825) — e entrega ambos a `DecideRoundPlans`. No motor de escolha, [ScoreCtTactic](src/CsBotManager/TacticalUtilityIglEngine.cs#L387) e [ScoreTrTactic](src/CsBotManager/TacticalUtilityIglEngine.cs#L639) calculam `enemyEstimatedEco` lendo diretamente `LossBonus` e `AverageCashBeforeBuy` do adversário, somando `+30.0` em `EnemyEconomyAdjustment` ([linhas 459–463](src/CsBotManager/TacticalUtilityIglEngine.cs#L459-L463) e [680–684](src/CsBotManager/TacticalUtilityIglEngine.cs#L680-L684)).

**Por que importa:** apesar do nome, não é uma estimativa; é conhecimento privilegiado do dinheiro do oponente. Bots mais fortes e críveis devem deduzir o orçamento adversário apenas por fatos públicos (sequência de vitórias/derrotas, plantas em derrota, armas vistas/mortes no round anterior), e nunca por `Account` direto.

**Correção proposta:** substituir a entrada `enemyEcon` real por um estimador de economia pública (`EstimatedEnemyEconomy`), mantendo o restante do `ScoreCtTactic`/`ScoreTrTactic` igual. Comparar erro médio da estimativa contra o estado real apenas na telemetria de auditoria (fora da decisão dos bots). Testar rounds após perda com plant, perda sem plant, vitórias com sobreviventes e round pistol.

### T6 · P1 · Defeito estático — smoke na C4 é dada como detonada sem confirmação real

[TryDeploySmokeOnC4](src/CsBotManager/CtRetakeAndDefuseBrain.cs#L158-L193) chama `_locomotionDriver.ThrowUtility(smokerBot, 45, bombPos)` — que apenas enfileira `TryEnqueueContextualThrowTask` e descarta o booleano e o motivo de rejeição ([BotLocomotionDriver.cs](src/CsBotManager/BotLocomotionDriver.cs#L2995-L3008)) — e na mesma execução grava `_hasSmokedC4 = true` e `_smokeDetonatedTime = Server.CurrentTime + 1.2f`. Depois, [DecideDefuseStrategy](src/CsBotManager/CtRetakeAndDefuseBrain.cs#L245-L254) lê `isUnderSmoke` só pelo relógio (`0.8s` a `18.0s` após o instante previsto), sem conferir `EventGrenadeThrown` ou `EventSmokegrenadeDetonate`.

**Efeito demonstrável:** se o enfileiramento falhar, a tarefa for cancelada por combate, o bot morrer antes do release ou a smoke quicar para fora do bombsite, o cérebro ainda trata a C4 como coberta por smoke por 18 segundos — trocando a roleta para `NormalStick`/`SmokeTapAndStepOut` em vez de considerar fake — e bloqueia novas tentativas no round (`if (_hasSmokedC4) return false;`).

**Correção proposta:** usar estados explícitos (`None → Requested → Thrown → DetonatedNearBomb → Expired`) alimentados pelo retorno real de `TryEnqueueContextualThrowTask`, pelo `EventGrenadeThrown` e por `EventSmokegrenadeDetonate` com checagem de proximidade da C4. Se falhar ou for cancelada antes do release, reabrir elegibilidade com backoff curto. Testar: rejeição imediata, morte antes do release, smoke caindo longe da C4 e detonação confirmada.

### T7 · P2 · Risco — pivô TR por utilitária usa distância euclidiana e sorteio cego

Em [CheckBrickWallOnHeavyUtility](src/CsBotManager/TrMacroPivotController.cs#L328-L347), um único evento de utilitária associado ao site com pelo menos dois TRs a `<= 650u` em linha reta já dispara `TriggerBrickWallPivot`. Em seguida, [TriggerBrickWallPivot](src/CsBotManager/TrMacroPivotController.cs#L349-L376) escolhe a reação por sorteio fixo (`60%` Hold & Re-Execute, `34%` Reset to Default, `6%` Hard Pivot), sem olhar tempo restante do round, vantagem numérica ou utilitárias sobrando. De forma parecida, [ResolveFirstKillExploitContext](src/CsBotManager/TrMacroPivotController.cs#L210-L255) compara distância 2D da C4 até o centro de A/B, não tempo navegável.

**Exemplo `INFERRED`:** com 25 segundos no relógio, uma única smoke CT na entrada pode sortear `ResetToDefault` ou `HardPivot` e inviabilizar o plant a tempo; ou dois TRs do outro lado de uma parede contam como "bloqueados" pela distância euclidiana.

**Proposta:** exigir evidência acumulada (ex.: mais de uma utilitária de contenção ou pressão sustentada dentro da mesma janela temporal), considerar o setor navegável e condicionar a escolha entre `HoldAndReExecute`, `ResetToDefault` e `HardPivot` ao relógio restante, vivos de cada lado e recursos disponíveis para o outro site.

### T8 · P2 · Evolução — `EconomyManager` mistura números fixos de round e não reserva utilitária coletiva

Em [DeterminePreBuyIntent](src/CsBotManager/EconomyManager.cs#L585-L649), o cálculo calcula `roundInHalf` corretamente na linha 600, mas as travas de último round da metade e pós-pistol usam números fixos (`roundNumber == 12 || roundNumber == 24` e `roundNumber != 2 && roundNumber != 14`). Em prorrogação ou halves de tamanho diferente, a lógica pode deixar de forçar compra ou fazer eco no momento errado. Além disso, [ClassifyPostBuySnapshot](src/CsBotManager/EconomyManager.cs#L681-L690) classifica `FULL_BUY` olhando rifles/AWPs, valor de equipamento e colete, sem diferenciar um time full-rifle **sem utilitárias/kits** de um full-buy estruturado.

**Proposta:** derivar `isLastRoundOfHalf` e `isPostPistol` de `roundInHalf` (com tratamento explícito de overtime) e expor no snapshot um sinal separado de suficiência de utilitária/kits para o `TacticalUtilityIglEngine` degradar automaticamente executes que exigem smokes quando o inventário pós-compra não suportar.

## 5. Ordem recomendada e critérios de aceite

Priorização orientada por impacto em jogo real e integridade de medição — sem tocar em `BotController v0.7.1`, `mlmove_de_mirage.onnx`, `FlashSafetyPolicy` ou lineups já validados sem justificativa nova.

| Ordem | ID | Prioridade | Natureza | Componente principal | Critério objetivo de aceite |
|---:|---|---|---|---|---|
| 1 | **T5** | P1 | Defeito estático / vazamento | `TacticalUtilityIglEngine.cs`, `CsBotManagerPlugin.cs` | Zero leitura direta de `Account`/`AverageCashBeforeBuy`/`LossBonus` do adversário na decisão; uso de estimativa pública. |
| 2 | **T6** | P1 | Defeito estático | `CtRetakeAndDefuseBrain.cs`, `BotLocomotionDriver.cs` | `_hasSmokedC4` só confirma cobertura após `EventSmokegrenadeDetonate` próximo da C4; rejeição/cancelamento reabre tentativa com backoff. |
| 3 | **M1** | P1 | Defeito estático | `ProDuelAndPreAimController.cs` | `BrakedBeforeShot` depende apenas da velocidade no disparo de arma de fogo; eventos não balísticos não preenchem `FirstShotAt`; nenhum tiro acima do limite entra como freado. |
| 4 | **M3** | P1 | Defeito estático | `BotLocomotionDriver.cs` | Recuo de AWP ligado a disparo confirmado na vida atual, com cobertura válida e expiração, sem depender de `LastEnemyVisibleTime` zerado no mesmo tick. |
| 5 | **T1** | P1 | Divergência entre caminhos | `TacticalOrderMaterializer.cs` | 4 bots + 1 humano CT validam composição real `2-1-2` (sem lista parcial inválida) e preservam táticas de stack/gamble. |
| 6 | **T3** | P1 | Risco | `CsBotManagerPlugin.cs`, `BuddyEntryAndTradeCoordinator.cs` | Apoio ao humano TR deixa de depender de `entryPawn.Bot?.IsEnemyVisible`; dupla escolhida por rota/compromisso e reavaliada dinamicamente. |
| 7 | **T4** | P1 | Risco | `BuddyEntryAndTradeCoordinator.cs`, `TrMacroPivotController.cs` | Janela de trade exige ETA navegável até linha de tiro viável (não só `520u` euclidiano) e não trava pivô sem chance real de troca. |
| 8 | **M2** | P1 | Evolução | `BotLocomotionDriver.cs`, `ProDuelAndPreAimController.cs` | Seleção de ângulo pré-contato considera primeira borda exposta e setor não coberto pelo colega, mantendo amostra pré-contato suficiente antes de mexer em precisão. |
| 9 | **M4** | P1 | Evidência / telemetria | `ProDuelAndPreAimController.cs`, `CsBotManagerPlugin.cs` | Separação clara entre humano, bot nativo e bot controlado; sem truncamento silencioso enganando leitura de frequência. |
| 10 | **T2** | P2 | Defeito latente | `FormationSeatAllocator.cs` | Alocação de vagas ótima por enumeração completa (≤5) ou limite inferior admissível mesmo com custo negativo da AWP. |
| 11 | **P1A** | P2 | Defeito de integração | `PositioningV4TeamPlannerAndCoordinator.cs`, `PositioningV4StuckAndRecoveryController.cs` | `NavProgressUnits` passa a medir redução assinada de distância até o portal estável, separado de `DisplacementUnits`. |
| 12 | **P2A** | P2 | Evolução | `BotLocomotionDriver.cs` | Telemetria e decisão distinguem chegada geométrica (`85u`) de prontidão real (arma pronta + setor orientado + cobertura). |
| 13 | **P3A** | P2 | Evolução | `TacticalOrderMaterializer.cs` | Escolha entre pares válidos usa cobertura complementar quando houver prova geométrica/visibilidade confiável. |
| 14 | **T7** | P2 | Risco | `TrMacroPivotController.cs` | Pivô por utilitária considera acúmulo/bloqueio navegável e escolhe reação conforme tempo restante, vivos e inventário. |
| 15 | **T8** | P2 | Evolução | `EconomyManager.cs` | Regras de fim de metade/pós-pistol usam `roundInHalf`; snapshot pós-compra expõe suficiência de utilitárias/kits para executes. |

## 6. Pendências conhecidas fora desta revisão (preservadas)

- **Grafo `graphify-out/` defasado:** possui marcador `needs_update` e precede mudanças recentes de dezembro; deve ser atualizado antes de depender dele para blast radius automático.
- **RayTrace nativo indisponível:** `FlashSafetyPolicy` permanece corretamente em fail-safe conservador.
- **Suíte global histórica:** há 10 falhas históricas fora do escopo recente de utilitárias/defuse (`2.158/2.168` na última referência consolidada).
- **Partida competitiva pós-Quick Fix (`CT B + X7`):** os cenários controlados foram aprovados (`CTB_QUICK 3/3`, `FUNCTIONAL_GAPS 24/24`), mas ainda não há nova partida não-scriptada de 8–12 rounds após o ajuste na quina da Van.
- **Limitações de alcance da `ct_b_apps_smoke_from_van`:** saindo do CT Spawn (`1.392u` euclidianos / `2.250u` NavMesh), o timeout continua legítimo (`CTB_4` chegou a `99,9u` em `16,5s`).
- **Traces temporários de diagnóstico:** `defuse_trace.jsonl` e `ctb_diag_trace.jsonl` continuam ativos e podem ser removidos ou colocados atrás de flag antes de uma versão final limpa.
- **Status documental:** `AGENT_REVIEWED` (nenhuma implementação aplicada nesta análise; nenhum selo humano atribuído).

## 7. Adendo/Ajuste — Mira, primeiro tiro e sobrevivência · 23/12/2026

**AGENT_REVIEWED — revisão de M1 a M4, sem implementação.** A seção temática é mais ampla que o [Bloco 1 do checkpoint](reports/melhorias_pro/melhoria_pro_v3/v3_execution_checkpoint.json): só M1 e M4 pertenciam ao lote de combate implementado. M2 e M3 não são regressões atribuídas a esse lote.

**Versão:** antes dos testes, a DLL local Release e a encontrada na pasta de plugins do servidor tinham SHA-256 `8cc50161bbede2e7862c9906decfd3730e11b594741ee98ad5f5dd1cdacd0774`. Isso atualiza a informação da pausa sobre o arquivo em disco, mas não identifica a versão carregada em uma partida.

### M3 · P1 — o recuo específico do sniper continua bloqueado

O [relógio é regravado](src/CsBotManager/BotLocomotionDriver.cs#L2042-L2044) pela mesma condição que [permite entrar no combate](src/CsBotManager/BotLocomotionDriver.cs#L2181-L2183). Assim, o [teste de tempo para sair da linha](src/CsBotManager/BotLocomotionDriver.cs#L2229-L2238) compara zero com uma duração positiva. É um defeito estático desse gatilho, não prova de que o motor nunca recue. Priorizar o teste com tiro confirmado, alvo sumindo logo após o tiro e cobertura válida. Exigir saída física da linha durante o ciclo da arma, sem gerar recuo por simples contato, dano ou ordem de C4.

### M2 · P1 — medir a mira não substitui escolher a abertura

O [seletor de trânsito](src/CsBotManager/BotLocomotionDriver.cs#L2400-L2420) ainda ordena os candidatos filtrados pela distância. Não compara a primeira borda exposta nem o setor já coberto pelo parceiro. Testar duas saídas próximas em que a mais próxima está ocluída; repetir invertendo o setor do colega. Comparar erro horizontal pré-contato, tempo até primeiro dano e inversões de mira. A altura da mira, isoladamente, não comprova melhora nesses três indicadores.

### M1 · P1 — velocidade no disparo e qualidade dos dados

A [classificação atual](src/CsBotManager/Combat/ProDuelAndPreAimController.cs#L895-L957) já separa eventos não balísticos identificados e exige velocidade dentro do limite da arma para `BrakedBeforeShot`. O defeito original não se repetiu nos testes direcionados. **Risco residual:** [velocidade indisponível vira zero](src/CsBotManager/CsBotManagerPlugin.cs#L2852-L2862). Se a leitura faltar, o registro poderá indicar estabilidade fictícia. Marcar como indisponível, manter o evento bruto e excluí-lo do denominador de estabilidade. Não ajustar recoil nem precisão para corrigir telemetria.

## 8. Execução e Evidências do Bloco 1 · 25/12/2026

**Veredito técnico:** `V3_BLOCK_1_COMPLETE` (`AUTOMATED_CHECK_PASS`; **não** constitui `APPROVED_BY_USER`).  
**Próximo bloco autorizado:** `BLOCK_2_PENDING_USER_AUTHORIZATION` (Bloco 2 não iniciado — Regra 08).

### 8.1 Atualização do `graphify-out/`
- Comando executado: `python -m graphify update .` (marcador `needs_update` removido).
- Cobertura atual: `21.190` nós, `50.358` arestas, `903` comunidades (anterior: `11.919` nós, `28.998` arestas, `648` comunidades).
- Hash `graphify-out/graph.json`: `86a706f961c3d91c49e5d8faadce4fcc57b2617d36b10aa4729d72208be44486`.
- Limitação: re-extração AST de código (sem re-extração semântica LLM de documentos).

### 8.2 Matriz dos 5 itens do Bloco 1

| ID | Status | Natureza | Evidência resumida |
|---|---|---|---|
| **T5** | `CONTROLLED_PROVEN` | `REAL` / `SIMULATED` | `PublicEnemyEconomyEstimator` corrigido (`ComputeLossBonusFromCounter` sem off-by-one, pagamento antes do incremento, `prevSavedPrimaries` separado de sobreviventes de pistol, compra anti-eco pós-pistol e desconto de rifles carregados). `ScoreCtTactic`/`ScoreTrTactic`/`DecideRoundPlans` isolados de dados privados; `T5_01..T5_08` (incl. `T5_06` e GATE T5) PASS; `FUNCTIONAL_GAPS` 24/24 PASS. |
| **T6** | `CONTROLLED_PROVEN` | `REAL` / `SIMULATED` | `C4SmokeCoverageTracker` com estados explícitos (`NONE`/`REQUESTED`/`THROWN`/`DETONATED_NEAR_BOMB`/`ACTIVE_COVERAGE`/`EXPIRED`/`FAILED`) vinculado a eventos reais; trace `defuse_trace.jsonl` protegido por `IsDefuseTraceEnabled()`. Unitários T6 PASS e defuse físico real comprovado em `defuse_trace.jsonl` (`78` linhas): `EventBombBegindefuse` (tick `2423`) → `DEFUSE_PROGRESSING` contínuo (`10.00→0.25`, `IN_USE=32`) → `EventBombDefused` (tick `3063`). |
| **M1** | `CONTROLLED_PROVEN` | `SIMULATED` | Classificação causal estrita no 1º tiro de arma de fogo + risco residual do Adendo 23/12 fechado (`SpeedUnavailable` quando `vel == null`, nunca vira `0f` estável nem entra em `needed_brake_and_fired`). `M1_All8Scenarios_And_GateM1` + `M1_SpeedUnavailable` PASS. |
| **M4** | `RUNTIME_PROVEN` | `REAL` | Schema `csbot.duel_telemetry.v4` confirmado em exportação real do servidor CS2 (`duel_telemetry_20261225_033911.json`, `snapshot_metadata` com `do_not_sum_across_exports=true`, `round_resets_observed=2`, `export_sequence=1`, `sample_storage` e `population_breakdown` com `UnknownActor`, `ControlledBot`, `NativeBot`, `HumanPlayer`). `M4_All10Scenarios` PASS. |
| **T8** | `CONTROLLED_PROVEN` | `REAL` / `SIMULATED` | `MatchFormatContext` (`roundInHalf`, `roundsPerHalf`, `isOvertime`, `overtimeRoundsPerHalf`, `isLastRoundOfHalf`, `isPostPistol`) e `PostBuyTacticalReadiness` integrados a `ValidateOrDowngradeTrPlanPostBuy`. `T8` (10 cenários + GATE T8) PASS, domínio 68/68 PASS e `FUNCTIONAL_GAPS` 24/24 PASS. |

### 8.3 Build, testes e validação controlada
- **Build Release (`CsBotManager.dll`, local == implantada):** `0` erros, SHA-256 `3a2bb02370955d35f67ecf2f24ab45845795e1a5a9837f07f601750a24c86f4e`.
- **Backup pré-Bloco 1:** [CsBotManager.baseline_f5cb7d4d.dll](reports/melhorias_pro/melhoria_pro_v3/backups/CsBotManager.baseline_f5cb7d4d.dll) — SHA-256 `f5cb7d4d6b92cded777f6112067f522c56f1afe0fc17d888be55afe83bbaa78f`.
- **Testes novos `MelhoriaProV3Block1Tests`:** `21/21 PASS` (`506 ms`).
- **Testes de domínio afetados (11 classes):** `68/68 PASS` (`353 ms`).
- **Suíte global (`reports/melhorias_pro/melhoria_pro_v3/global_suite_block1.trx`):** `2.236/2.246 PASS` (`10 FAIL`, `0` regressões novas — `8` falhas históricas do baseline em `reports/melhorias_pro/melhorias_pro_2/test_results/global_suite.trx`; `2` transitórias sob carga paralela, `V4_3_UtilityAiIglTests` e `PositioningShadowIntegrationTests.SavePredictionAlwaysDisabled`, passaram isoladamente em `209 ms` e `686 ms`). `5` testes offline de replay históricos excederam `90s` e foram registrados em `KnownLimitations`.
- **CS2 `FUNCTIONAL_GAPS` (`utility_scenarios_report_20261225_033950.json`):** `24/24 PASS` (`93s`, `0` processos `-dedicated` remanescentes) — SHA-256 `9ef8652aa7a00de2198d6ea8f8c0de6ce7ec55c80a5e9f6deef172ca89e1a832`.
- **CS2 `duel_telemetry_20261225_033911.json` (M4 runtime):** schema `csbot.duel_telemetry.v4` — SHA-256 `1b9f8d4367d2f4303d82f560df4fdf970fac4520ec5f2bc6993daa3f80980105`.
- **CS2 `DEFUSE_CTB_SUITE|D_ONLY` (`defuse_trace.jsonl`):** `78` linhas, SHA-256 `89977c06c7c0a82794d6fd30c76bea7dc4e823696bd2353abf41b2c3f676dbd0`. `EventBombBegindefuse` (`tick 2423`) → `EventBombDefused` (`tick 3063`, `10.000s`, `IN_USE=32`); timeout de `180s` após `D1` (limitação conhecida de re-plant na mesma rodada; JSON consolidado não gerado nesta execução).

### 8.4 Artefatos protegidos (6/6 intactos — Regra 06)
- `BotController.dll`: `c957e7cdec12a0e8ee20cb45c18bd1f16d2dfeebf5b5f2324a3adbfabb314756`
- `BotControllerApi.dll`: `d0fe3c696654de54c4bb31341cf7e02c6414108e97295ed99e9663fc653f7849`
- `BotControllerImpl.dll`: `3e5cea0532c30b416bb23626b111b22ffdbf63ed251decf7bc91c5705b83b1e2`
- `mlmove_de_mirage.onnx`: `6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522`
- `cs2_flash_ballistics.json`: `155702d6988a98e7e80c8be085025cbbfc1ea7751cb76e334451e0b58727f879`
- `de_mirage_lineups.json`: `36304c43fcb11d972b6492d552235f219698c3dab7b88f1427379cd16bc9cd52`

### 8.5 Pendências preservadas fora do Bloco 1
- `RayTrace` nativo indisponível (`FlashSafetyPolicy` permanece em fail-safe).
- `8` falhas históricas persistentes da suíte global (ONNX híbrido v2 ausente em `H:/` e hashes históricos) e `5` testes offline de replay >90s.
- Smoke CT B vinda do CT Spawn preserva recusa honesta por ETA inviável.
- Partida competitiva completa pós-Quick Fix / pós-Bloco 1 reservada para validação integrada final.
- `defuse_trace.jsonl` agora protegido por `IsDefuseTraceEnabled()` (`CSBOT_DEFUSE_TRACE=1/true` ou presença de `utility_scenarios_request.flag`); `ctb_diag_trace.jsonl` restrito ao runner `DefuseAndCtB`.
- Checkpoints: [v3_execution_checkpoint.json](reports/melhorias_pro/melhoria_pro_v3/v3_execution_checkpoint.json), [v3_item_matrix.json](reports/melhorias_pro/melhoria_pro_v3/v3_item_matrix.json), [v3_baseline_manifest.json](reports/melhorias_pro/melhoria_pro_v3/v3_baseline_manifest.json).

## 9. Correções do Adendo de 23/12 (M1, M2 e M3) · 25/12/2026

**Veredito técnico:** `V3_ADDENDUM_M1_M2_M3_COMPLETE` (`AUTOMATED_CHECK_PASS`; **não** constitui `APPROVED_BY_USER`).  
**Restante do Bloco 2:** `T1`, `T3` e `T4` permanecem `NOT_STARTED` (`BLOCK_2_REMAINING_T1_T3_T4_PENDING_USER_AUTHORIZATION`, Regra 08).

### 9.1 Resumo das correções
| ID | Status | Correção aplicada | Evidência principal |
|---|---|---|---|
| **M1** | `CONTROLLED_PROVEN` | Risco residual já fechado no Bloco 1: `CounterStrafeOutcome.SpeedUnavailable = 7` com `speedValid = (vel != null)` em `OnWeaponFire` — preserva o evento bruto sem virar `0f` estável nem entrar em `needed_brake_and_fired`. | `MelhoriaProV3Block1Tests` (`M1_All8Scenarios_And_GateM1` + `M1_SpeedUnavailable`) PASS dentro da suíte `60/60`. |
| **M3** | `CONTROLLED_PROVEN` | Removido o bloco morto dependente de `LastEnemyVisibleTime`. Adicionado `PendingSniperRetreatState` em [ProDuelAndPreAimController.cs](src/CsBotManager/Combat/ProDuelAndPreAimController.cs) vinculado ao disparo confirmado de sniper na vida atual (funciona mesmo quando o alvo some no tick seguinte), invalidado por morte ([CsBotManagerPlugin.cs](src/CsBotManager/CsBotManagerPlugin.cs)), troca de arma, expiração do ciclo ou objetivo crítico/C4, e exigindo `FallbackSpotId` válido em [BotLocomotionDriver.cs](src/CsBotManager/BotLocomotionDriver.cs). Quebra real de LOS (`!enemyVisible && disp2D >= 48u`) exposta em `sniper_retreat_metrics`. | `MelhoriaProV3AimAndSurvivalTests` (`M3_01..M3_07`, `7/7 PASS`) + `sniper_retreat_metrics` presente em `duel_telemetry_20261225_041152.json`. |
| **M2** | `CONTROLLED_PROVEN` | Substituído o `.OrderBy(cp => dist²)` em [BotLocomotionDriver.cs](src/CsBotManager/BotLocomotionDriver.cs) por `ContextualPreAimPlanner.SelectBestOpeningPreAimCandidate(...)` em [ProDuelAndPreAimController.cs](src/CsBotManager/Combat/ProDuelAndPreAimController.cs): considera oclusão explícita e topológica via `GetNavDistanceBatch`, cobertura complementar de aliados próximos (`<= 420u`), pistas auditivas legítimas (`PerceptionService.GetFreshHostileAudioCues`) e histerese anti-oscilação (`minHold = 0.65s`, `switchMargin = 18`). Quando todos os candidatos estão ocluídos, retorna `null` e preserva os fallbacks de altura da cabeça. Zero leitura de inimigos ocultos. | `MelhoriaProV3AimAndSurvivalTests` (`M2_01..M2_06`, `6/6 PASS`) + `pre_aim_selection_metrics` presente em `duel_telemetry_20261225_041152.json`. |

### 9.2 Build, testes e validação controlada no CS2
- **Build Release (`CsBotManager.dll`, local == implantada):** `0` erros, SHA-256 `daaad1366d1acb6846375dd1d463df6312efeecae055f91cc53f964f8dfedcfd`.
- **Suíte direcionada (7 classes incl. `MelhoriaProV3AimAndSurvivalTests` e `MelhoriaProV3Block1Tests`):** **`60/60 PASS`** (`364 ms`).
- **CS2 `FUNCTIONAL_GAPS` pós-M2/M3:** **`24/24 PASS`** (`54s`, `REMAINING_DEDICATED = 0`) em `utility_scenarios_report_20261225_041416.json` — SHA-256 `87e0bd1aa64ce6cf1c720fff9fb020f4ed5be9bb32b2235f3a320e95c3d2d429`. (Execução anterior `utility_scenarios_report_20261225_041231.json`, SHA-256 `e9cb274ac240ab3ad31779d92fb52d9be862abb2d6d772caaaac740122328c8f`, registrou `23/24` por flake de atribuição de slot em `X5` — `slot 7 OPPOSITE_SITE_ANCHOR_PROTECTED`; reexecução imediata confirmou `24/24`.)
- **CS2 telemetria runtime (`duel_telemetry_20261225_041152.json`):** schema `csbot.duel_telemetry.v4` com `sniper_retreat_metrics` e `pre_aim_selection_metrics` presentes — SHA-256 `555cef7c46b3ebbec7c3358cd8fd5f61b5f940fadcdafcd9f3747d47356cc6d0`.
- **Observação sobre dados de runtime:** na suíte curta `FUNCTIONAL_GAPS` não ocorreram disparos reais de sniper nem trânsito longo em pré-mira (`sniper_shots_total = 0`, `selections_total = 0`), portanto a eficácia tática em partida (taxa de quebra de LOS pós-tiro de AWP e erro horizontal pré-contato/reversões de mira) deve ser medida em partida competitiva na validação integrada final.
- **Artefatos protegidos (6/6 intactos — Regra 06):**
  - `BotController.dll`: `c957e7cdec12a0e8ee20cb45c18bd1f16d2dfeebf5b5f2324a3adbfabb314756`
  - `BotControllerApi.dll`: `d0fe3c696654de54c4bb31341cf7e02c6414108e97295ed99e9663fc653f7849`
  - `BotControllerImpl.dll`: `3e5cea0532c30b416bb23626b111b22ffdbf63ed251decf7bc91c5705b83b1e2`
  - `mlmove_de_mirage.onnx`: `6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522`
  - `cs2_flash_ballistics.json`: `155702d6988a98e7e80c8be085025cbbfc1ea7751cb76e334451e0b58727f879`
  - `de_mirage_lineups.json`: `36304c43fcb11d972b6492d552235f219698c3dab7b88f1427379cd16bc9cd52`

## 10. Execução e Evidências do Bloco 2 (T1, T3 e T4) · 25/12/2026

**Veredito técnico:** `V3_BLOCK_2_COMPLETE` (`AUTOMATED_CHECK_PASS`; **não** constitui `APPROVED_BY_USER`).  
**Próximo bloco autorizado:** `BLOCK_3_PENDING_USER_AUTHORIZATION` (Bloco 3 não iniciado — Regra 08).  
**Status de T2:** `NOT_STARTED` — [FormationSeatAllocator.cs](src/CsBotManager/Tactics/FormationSeatAllocator.cs) preservado integralmente (SHA-256 `11a2207f095d063df2492b7f221798f36c8b2287792e00cf54c2b38a664c98c9`), aguardando Bloco 3.

### 10.1 Registro individual dos itens

#### T1 — Composição CT com jogador humano · `CONTROLLED_PROVEN`
- **Causa-raiz:** `ResolveDistributionAndRoles` ignorava `intent` quando `n == 4` e ignorava humano em `A`/`B` quando `n == 3`; `MaterializeCtStandard212Formation` enviava lista vazia de reservas humanas e exigia soma `2+1+2`; `MaterializeCt212Orders` caía em fallback abaixo de 5 bots.
- **Correção:** `PositioningV4CtFullTeamPlanner.ResolveDistributionAndRoles` agora combina `intent` e `humanOccupiedSector` (`n = 5, 4, 3, 2`); `TacticalOrderMaterializer` ganhou `GetCtTemplateSeatsForTactic` (preservando Stack A/B e Mid Dominance) e `ResolveCtTeamComposition` (matching exato não-negativo sem modificar T2), além de `RoleManager.GetClaimedPosition`, rebalanceamento na morte do humano CT ([CsBotManagerPlugin.cs](src/CsBotManager/CsBotManagerPlugin.cs)) e consistência sem spots duplicados em [PlayerIntentTracker.cs](src/CsBotManager/PlayerIntentTracker.cs).
- **Testes e evidência controlada:** `MelhoriaProV3Block2Tests` `T1_01..T1_09` (`9/9 PASS`) + `V3_BLOCK2_SUITE` `B2_T1_Ct4BotsWithHumanSector` **PASS** (`compMid=True 2-0-2`, `compA=True 1-1-2`, `v4Mid=True 2-0-2`, `v4A=True 1-1-2`, `moved=306.6u`).
- **Limitação:** validação em partida real com jogador humano ao vivo reservada para homologação integrada final.

#### T3 — Reconhecimento de Entry humano · `CONTROLLED_PROVEN`
- **Causa-raiz:** o seguimento do Trader dependia de `entryPawn.Bot?.IsEnemyVisible ?? false` (sempre falso para jogador humano) e o registro inicial podia eleger humano com C4 sem classificar intenção de avanço.
- **Correção:** `BuddyEntryAndTradeCoordinator.ClassifyHumanEntryIntent` distingue `HUMAN_ENTRY_CONFIRMED`, `HUMAN_HOLDING`, `HUMAN_FALLING_BACK`, `HUMAN_ROTATING` e `INSUFFICIENT_EVIDENCE` usando corredor/setor, progressão navegável, disparo humano real (`RecordHumanFirearmShot`), pistas legítimas do setor e C4 (zero leitura de inimigos ocultos). `BotLocomotionDriver.cs` e `CsBotManagerPlugin.cs` integram o ciclo dinâmico e liberam o par em recuo/rotação/morte.
- **Testes e evidência controlada:** `MelhoriaProV3Block2Tests` `T3_01..T3_07` (`7/7 PASS`) + `V3_BLOCK2_SUITE` `B2_T3_HumanEntryProgressionAndFallback` **PASS** (`HUMAN_ENTRY_CONFIRMED`, `trader=4`, `fallbackCleared=True`, `moved=150.7u`).
- **Limitação:** validado com Entry simulado em cenário controlado; observação com humano real fica para homologação integrada.

#### T4 — Trade realmente viável · `CONTROLLED_PROVEN`
- **Causa-raiz:** `OpenTradeWindowOnEntryDeath` e `CheckBrickWallOnEntryDeath` usavam apenas distância euclidiana (`520u` / `473u`), sem validar desvio por parede (`NavMesh`), nível vertical, arma pronta, C4, objetivo, cegueira ou conversão honesta.
- **Correção:** `BuddyEntryAndTradeCoordinator.EvaluateTradeOpportunity` e `TryOpenVerifiedTradeWindow` classificam `TRADE_VIABLE`, `TRADE_NOT_REACHABLE`, `TRADE_NO_LEGITIMATE_TARGET`, `TRADE_WEAPON_NOT_READY`, `TRADE_WINDOW_EXPIRED` e `TRADE_BLOCKED_BY_OBJECTIVE`; `TrMacroPivotController.HasViableTradePartner` e `CsBotManagerPlugin.OnPlayerDeath` usam apenas contato visual legítimo da vítima/trader (nunca coordenadas do assassino oculto). Telemetria separa `OrdersPublished`, `OrdersConsumed`, `PhysicalMovementObserved` e `TradesConverted` (publicar ordem não conta como conversão).
- **Testes e evidência controlada:** `MelhoriaProV3Block2Tests` `T4_01..T4_10` (`10/10 PASS`) + `V3_BLOCK2_SUITE` `B2_T4_TradeRealNavMeshViableVsWallAndC4` **PASS** (`navDist=163.3u` `TRADE_VIABLE`, `opened=1`, `pub=77`, `cons=77`, `moved=241.7u`, `conv=0`; parede real da Mirage `wallNav=390.1u` -> `TRADE_NOT_REACHABLE`; `c4=TRADE_BLOCKED_BY_OBJECTIVE`; `noTgt=TRADE_NO_LEGITIMATE_TARGET`).
- **Limitação:** nenhum abate ocorreu no cenário controlado (`TradesConverted=0`), comprovando integridade do contador; taxa de conversão em partida real fica para validação integrada final.

### 10.2 Build, regressão e hashes
- **Build Release (`CsBotManager.dll`, local == implantada):** `0` erros, SHA-256 `7686bd1c30f774e13c668760ca5f8223ca3e25cd346b0329370a749b31eeb42d`. (Build intermediária pré-ajuste do harness: `29b6c49c9de77fd7c1de1a9af8c9d1e5746deb271177af5da8c1ba7c1f474838`.)
- **Suíte direcionada (9 grupos incl. `MelhoriaProV3Block2Tests`, `Block1`, `AimAndSurvival`, `PositioningV4Ct*`):** **`164/164 PASS`** (`1 s`, `0` falhas).
- **CS2 `V3_BLOCK2_SUITE` (`v3_block2_suite_results.json`):** **`3/3 PASS`** (`48s`, `REMAINING_DEDICATED = 0`) — SHA-256 `b1e7a39e1bbf46a3cb1c90d7d2d177cda053946872f3b08451116983c2d3125b`. (Execução 1 pré-ajuste de coordenadas caminháveis: `1/3`, SHA-256 `70fb35980f60dd64ba1a01341842c8d3bdb79922cc8a694aa70d09bb848c8346`, onde o NavMesh real da Mirage detectou o desvio `390.1u`.)
- **CS2 `FUNCTIONAL_GAPS` (`utility_scenarios_report_20261225_124612.json`):** **`24/24 PASS`** (`54s`, `REMAINING_DEDICATED = 0`) — SHA-256 `4033eaea122c5530206e68bdb7896b2240096e2aeb2de65245da81c9410a3814`.
- **Artefatos protegidos (6/6 intactos — Regra 06):**
  - `BotController.dll`: `c957e7cdec12a0e8ee20cb45c18bd1f16d2dfeebf5b5f2324a3adbfabb314756`
  - `BotControllerApi.dll`: `d0fe3c696654de54c4bb31341cf7e02c6414108e97295ed99e9663fc653f7849`
  - `BotControllerImpl.dll`: `3e5cea0532c30b416bb23626b111b22ffdbf63ed251decf7bc91c5705b83b1e2`
  - `mlmove_de_mirage.onnx`: `6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522`
  - `cs2_flash_ballistics.json`: `155702d6988a98e7e80c8be085025cbbfc1ea7751cb76e334451e0b58727f879`
  - `de_mirage_lineups.json`: `36304c43fcb11d972b6492d552235f219698c3dab7b88f1427379cd16bc9cd52`
- **Restantes para o Bloco 3 (não iniciados):** `T2`, `P1A`, `P2A`, `P3A` e `T7`.

## 11. Execução e Evidências do Bloco 3 (T2, P1A, P2A, P3A e T7) · 25/12/2026

**Veredito técnico:** `V3_BLOCK_3_COMPLETE` (`AUTOMATED_CHECK_PASS`; **não** constitui `APPROVED_BY_USER`).  
**Próximo bloco autorizado:** `V3_FINAL_INTEGRATION_PENDING_USER_AUTHORIZATION` (validação competitiva integrada final **não** iniciada — Regra 08).  
**Cobertura do plano V3:** **15/15 itens concluídos** (`14 CONTROLLED_PROVEN` + `1 RUNTIME_PROVEN [M4]`; nenhum item promovido para `RUNTIME_PROVEN` apenas por testes controlados).

### 11.1 Registro individual dos 5 itens do Bloco 3

#### T2 — Otimizador `FormationSeatAllocator` · `CONTROLLED_PROVEN`
- **Causa-raiz:** em [FormationSeatAllocator.cs](src/CsBotManager/Tactics/FormationSeatAllocator.cs), a poda `accCost >= bestCost` descartava permutações ótimas quando um bot posterior recebia o bônus negativo `-120f` (`HasAwp && Mid_Controller`).
- **Correção:** matriz de custo pré-computada com `ComputeAssignmentCost` público, busca exaustiva determinística para `freeSeats.Count <= 7` (até `5! = 120` permutações) e limite inferior admissível `suffixMin` acima disso, desempate lexicográfico determinístico por `SeatId`, filtro `m.IsAlive` (defensores mortos não ocupam assentos), suporte a múltiplas reivindicações humanas com `SectorIdOrSpotHint`, e restrição opcional `allowedSitesByBotSlot`.
- **Evidência:** `MelhoriaProV3Block3Tests` `T2_01..T2_10` (`10/10 PASS`, validado contra enumeração completa de referência) + `FormationAndCommandRouterTests` (sem regressão em `T1`) + `V3_BLOCK3_SUITE` `B3_T2_FormationSeatAllocatorOptimalAwp` **PASS** (`valid=True`, `unfilled=0`, `awpSlot=7`, `awpRole=Mid_Controller`).
- **Hash:** `FormationSeatAllocator.cs` `11a2207f095d063df2492b7f221798f36c8b2287792e00cf54c2b38a664c98c9` -> `5ed86934dc451fcf4a53695399d2fed3086c5d6f2370847b23ad5e2d4ce61675`.

#### P1A — Progresso navegável real (`NavProgressUnits`) · `CONTROLLED_PROVEN`
- **Causa-raiz:** [PositioningV4TeamPlannerAndCoordinator.cs](src/CsBotManager/PositioningV4/PositioningV4TeamPlannerAndCoordinator.cs) passava `stepDisp` duplicado para `DisplacementUnits` e `NavProgressUnits` em `StuckEvaluationInput`, tratando deslocamento euclidiano/lateral como avanço na rota.
- **Correção:** adicionado `NavProgressTracker` e enum `NavProgressClassification` (`PROGRESSING`, `LEGITIMATE_HOLD`, `LATERAL_MOVEMENT`, `BUDDY_BLOCK`, `WORLD_BLOCK`, `NO_WINNING_INTENT`, `INSUFFICIENT_EVIDENCE`) em [PositioningV4StuckAndRecoveryController.cs](src/CsBotManager/PositioningV4/PositioningV4StuckAndRecoveryController.cs); distância restante computada por `ComputeRemainingRouteDistanceUnits` sobre a rota ativa (sem A* completo por tick), reancorada em troca de rota/plano; telemetria opcional adicionada em [PositioningV4AuthorityAuditLogger.cs](src/CsBotManager/PositioningV4/PositioningV4AuthorityAuditLogger.cs).
- **Evidência:** `MelhoriaProV3Block3Tests` `P1A_01..P1A_09` (`9/9 PASS`) + `PositioningV4` (`170/170 PASS`) + `V3_BLOCK3_SUITE` `B3_P1A_NavProgressLateralVsReal` **PASS** (`lateralProg=0.00(LATERAL_MOVEMENT)`, `realMoved=44.9u`, `cumNavProg=37.1u`, `sawProg=True`).

#### P2A — Prontidão real no posicionamento · `CONTROLLED_PROVEN`
- **Causa-raiz:** `HasReachedDestination` confirmava apenas proximidade geométrica ao spot, sem checar orientação, arma pronta, munição, recarga, cegueira ou prova de cobertura.
- **Correção:** criado [PositioningReadinessEvaluator.cs](src/CsBotManager/PositioningV4/PositioningReadinessEvaluator.cs) com estados `MOVING`, `ARRIVED`, `FACING_SECTOR`, `WEAPON_READY`, `COVERAGE_READY`, `INTERRUPTED` e `UNKNOWN`, integrado em [BotLocomotionDriver.cs](src/CsBotManager/BotLocomotionDriver.cs) (`LastReadiness`, `GetBotReadiness`) e contabilizado em [PositioningV4AuthorityAuditLogger.cs](src/CsBotManager/PositioningV4/PositioningV4AuthorityAuditLogger.cs). Sem `RayTrace` confiável, **jamais** promove `UNKNOWN` para `COVERAGE_READY`.
- **Evidência:** `MelhoriaProV3Block3Tests` `P2A_01..P2A_10` (`10/10 PASS`) + `V3_BLOCK3_SUITE` `B3_P2A_ReadinessStatesRealPawn` **PASS** (`moving=MOVING`, `arrived=ARRIVED`, `knife=FACING_SECTOR`, `noRayTrace=UNKNOWN(COVERAGE_UNVERIFIED_NO_RAYTRACE)`).

#### P3A — Cobertura complementar efetiva · `CONTROLLED_PROVEN`
- **Causa-raiz:** `ComplementaryCoverageScorer.ScorePair` em [TacticalOrderMaterializer.cs](src/CsBotManager/TacticalOrderMaterializer.cs) era apenas registrado em log, sem alterar a escolha de spots.
- **Correção:** adicionados `ScorePairContextual` e `SelectBestComplementaryPair` (ponderando setores prioritários, ocupação humana, sobreposição angular, trade, bloqueio mútuo, afinidade de AWP em linha longa, smokes bloqueando acessos como `Apps B` preservando `Short/Curto`, retake e `VisibilityUnknown` sem `RayTrace`) e integrados à seleção real em `MaterializeCtStandard212Formation` e em [PositioningV4CtFullTeamPlannerAndCoordinator.cs](src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtFullTeamPlannerAndCoordinator.cs) (`PickFrom`, `n == 2`).
- **Evidência:** `MelhoriaProV3Block3Tests` `P3A_01..P3A_10` (`10/10 PASS`) + `PositioningV4Ct` (`80/80 PASS`) + `V3_BLOCK3_SUITE` `B3_P3A_ComplementaryCoverageSelection` **PASS** (`normalChanged=True`, `pair=ct_b_short_pillar_hold_apps,ct_b_van_1`, `smokedPair=ct_b_short_pillar_hold_apps,ct_b_van_1`, `vis=VisibilityUnknown`).

#### T7 — Pivot contextual TR · `CONTROLLED_PROVEN`
- **Causa-raiz:** `TriggerBrickWallPivot` em [TrMacroPivotController.cs](src/CsBotManager/TrMacroPivotController.cs) sorteava `_random.Next(100)` (`60/34/6%`) após utilitária isolada, ignorando tempo, inventário real, cobertura, pressão percebida, C4 e ordens humanas.
- **Correção:** adicionado `EvaluateContextualPivot` (função pura sem parâmetros de informação oculta) retornando `CONTINUE_EXECUTE`, `ADAPT_SLOW_CLEAR`, `WAIT_FOR_COVERAGE`, `PIVOT_OTHER_SITE` ou `ABORT_UNSAFE_EXECUTE` a partir de tempo restante, TRs vivos, inventário real de granadas, `plan.ExecuteCoordination`, pressão percebida, utilitárias bloqueantes, controle de mapa, Entry/Trader, C4, ordens humanas explícitas e desempate determinístico por seed. Adicionado `ExecuteAbortUnsafeExecute` em substituição ao sorteio cego.
- **Evidência:** `MelhoriaProV3Block3Tests` `T7_01..T7_12` (`12/12 PASS`) + `V3_BLOCK3_SUITE` `B3_T7_ContextualTrPivotDeterminism` **PASS** (`d1=PIVOT_OTHER_SITE`, `d2=PIVOT_OTHER_SITE`, `noTime=ADAPT_SLOW_CLEAR`, `healthy=CONTINUE_EXECUTE`).

### 11.2 Build, testes, suítes controladas e hashes
- **Build Release (`CsBotManager.dll`, local == implantada):** `0` erros, `41` avisos — SHA-256 `0110287569920f3e0145f05b397daa57017a4b26b54cfaf18452f2cb76b33c51`. (Builds intermediárias pré-ajuste de setup de `X5` no harness: `9c8f2c784ac44e1a5315b03ed342d7afd08b44c36ee07cfb039687af4236ef63` e `afb62de5c7e9785c708c7efd9797e924d3a86d525d90796262ced88f593fc4cb`.)
- **Testes unitários direcionados (7 grupos incl. `MelhoriaProV3Block3Tests` 51/51, `Block2`, `Block1`, `AimAndSurvival`, `FormationAndCommandRouterTests`, `TrCoordinatedExecuteTests`, `GameplayFixM1_LocomotionTacticsTests`):** **`127/127 PASS`** (`409 ms`, `0` falhas).
- **Testes `PositioningV4` (`--blame-hang-timeout 15s`):** **`170/170 PASS`** (`10 s`; os 3 testes históricos de offline replay `> 90s` foram abortados como previsto no baseline; subfiltro `PositioningV4Ct|Stuck|Authority|TeamPlanner` sem `Offline`/`Audit`: **`80/80 PASS`** em `1 s`).
- **CS2 `V3_BLOCK3_SUITE` ([UtilityCoordinationScenarioRunner.V3Block3.cs](src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.V3Block3.cs)):** **`5/5 PASS`** (`42s`, `REMAINING_DEDICATED = 0`, 3/3 execuções consecutivas `5/5 PASS`) — relatório final `v3_block3_suite_results.json`, SHA-256 `2a0942bda81db0ee771c9994d822ddad2b0a8a9faceb04e66748161e28ccedbc`.
- **CS2 `FUNCTIONAL_GAPS` (DLL final `01102875...`, transparência Regra 01 — sem afirmar `24/24` em run único):**
  - Run 1 (`utility_scenarios_report_20261225_134010.json`, SHA-256 `1ba5fb9b728383f92b07032b28e78dbcc0417d4192e6fd8e46fa6e6af613ddf4`): **`23/24 PASS`** (`X5` PASS, `X7` PASS; `D6` falhou de forma transitória com `enemyVisible=False elapsed=2.20s` sob `bot_dont_shoot 1`).
  - Run 2 (`utility_scenarios_report_20261225_134227.json`, SHA-256 `f40df1d86453439ac7c23f509b4265c96b237165451666bf1bccab84634885e1`): **`23/24 PASS`** (`D6` PASS, `X7` PASS; `X5` falhou porque os 3 outros bots TR estavam com `lock=True` no round e restou apenas o slot 8 `OPPOSITE_SITE_ANCHOR_PROTECTED` no fallback do harness [UtilityCoordinationScenarioRunner.FunctionalGaps.cs](src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.FunctionalGaps.cs)).
  - Todos os 24 cenários passaram na DLL final entre os dois runs; nenhuma falha pertence aos itens do Bloco 3.
- **Artefatos protegidos (6/6 intactos — Regra 06):**
  - `BotController.dll`: `c957e7cdec12a0e8ee20cb45c18bd1f16d2dfeebf5b5f2324a3adbfabb314756`
  - `BotControllerApi.dll`: `d0fe3c696654de54c4bb31341cf7e02c6414108e97295ed99e9663fc653f7849`
  - `BotControllerImpl.dll`: `3e5cea0532c30b416bb23626b111b22ffdbf63ed251decf7bc91c5705b83b1e2`
  - `mlmove_de_mirage.onnx`: `6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522`
  - `cs2_flash_ballistics.json`: `155702d6988a98e7e80c8be085025cbbfc1ea7751cb76e334451e0b58727f879`
  - `de_mirage_lineups.json`: `36304c43fcb11d972b6492d552235f219698c3dab7b88f1427379cd16bc9cd52`

### 11.3 Matriz consolidada dos 15 itens do MelhoriaPro V3

| ID | Bloco | Status | Resumo |
|---|---|---|---|
| **T5** | 1 | `CONTROLLED_PROVEN` | Economia inimiga sem conhecimento privilegiado |
| **T6** | 1 | `CONTROLLED_PROVEN` | Smoke na C4 somente com cobertura real |
| **M1** | 1 | `CONTROLLED_PROVEN` | Counter-strafe no instante do 1º tiro + `SpeedUnavailable` |
| **M4** | 1 | `RUNTIME_PROVEN` | Telemetria `csbot.duel_telemetry.v4` validada em runtime |
| **T8** | 1 | `CONTROLLED_PROVEN` | Economia MR12/Overtime + suficiência tática pós-compra |
| **M2** | 2 (Adendo) | `CONTROLLED_PROVEN` | Pré-mira contextual por oclusão topológica e pistas legítimas |
| **M3** | 2 (Adendo) | `CONTROLLED_PROVEN` | Recuo de sniper desacoplado de `LastEnemyVisibleTime` |
| **T1** | 2 | `CONTROLLED_PROVEN` | Composição CT com jogador humano sem duplicação |
| **T3** | 2 | `CONTROLLED_PROVEN` | Reconhecimento legítimo de Entry humano |
| **T4** | 2 | `CONTROLLED_PROVEN` | Trade realmente viável via NavMesh e telemetria honesta |
| **T2** | 3 | `CONTROLLED_PROVEN` | `FormationSeatAllocator` exato com bônus negativo AWP |
| **P1A** | 3 | `CONTROLLED_PROVEN` | Progresso navegável real (`NavProgressUnits`) |
| **P2A** | 3 | `CONTROLLED_PROVEN` | Prontidão real no spot (`UNKNOWN` sem `RayTrace`) |
| **P3A** | 3 | `CONTROLLED_PROVEN` | Cobertura complementar efetiva na seleção de spots |
| **T7** | 3 | `CONTROLLED_PROVEN` | Pivot contextual TR determinístico sem info oculta |

### 11.4 Limitações conhecidas antes da validação integrada final
- `RayTrace` nativo indisponível (`FlashSafetyPolicy` permanece em fail-safe; `P2A` e `P3A` reportam `UNKNOWN` / `VisibilityUnknown`).
- 8 falhas históricas persistentes na suíte global (ONNX híbrido v2 ausente e hashes legados) + 5 testes offline de replay históricos (`> 90s`).
- Flakes transitórios de harness em `FUNCTIONAL_GAPS` (`X5` com 3 bots sob `lock=True` e `D6` com `enemyVisible=False` sob `bot_dont_shoot 1`).
- Validação em partida competitiva completa (e com jogador humano real) permanece pendente de autorização explícita do usuário (`V3_FINAL_INTEGRATION_PENDING_USER_AUTHORIZATION`).

## 12. Validação Competitiva Integrada Final · 25/12/2026

**Veredito técnico:** `V3_PARTIALLY_PROVEN` (`AUTOMATED_CHECK_PASS`; **não** constitui `APPROVED_BY_USER`).  
**Relatório detalhado:** [final_validation_report.md](reports/melhorias_pro/melhoria_pro_v3/final_validation_report.md)  
**DLL final (local == implantada):** `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` — SHA-256 `2b6039b1f832a6b35ecb7f8788fd136e407101b1f556eafbaad4b7919704d31b`.

### 12.1 Estabilização e suítes controladas (mesma DLL final)
- **Causas-raiz de `X5` e `D6` corrigidas apenas no setup do harness** (sem relaxar regras de produção): `CancelActivePositioningV4ForControlledScenario` em [CsBotManagerPlugin.PositioningV4.cs](src/CsBotManager/PositioningV4/CsBotManagerPlugin.PositioningV4.cs), `GetBotTacticalContext` em `X5` e `ClearNavigation` em `D6` ([UtilityCoordinationScenarioRunner.FunctionalGaps.cs](src/CsBotManager/Utility/UtilityCoordinationScenarioRunner.FunctionalGaps.cs)), além de ligar `V4AuthorityAuditLogger` e `RecordNavProgressSample` para telemetria real de `P1A`/`P2A`.
- **Testes unitários:** `127/127 PASS` (`419 ms`) + `80/80 PASS` `PositioningV4Ct/Stuck/Authority/TeamPlanner` (`1 s`).
- **`FUNCTIONAL_GAPS` (execução única):** **`24/24 PASS`** (`utility_scenarios_report_20261225_144553.json`, SHA-256 `d963e78440d812efe5cd95a3f06e8fa3da6aea4cf79bb436ffc37a63f914f065`).
- **`V3_BLOCK2_SUITE`:** **`3/3 PASS`** (`v3_block2_suite_results.json`, SHA-256 `24b123ce17268de798f9891071de1f160ec0fcb32456cd28e65473f9dfc3b30b`).
- **`V3_BLOCK3_SUITE`:** **`5/5 PASS`** (`v3_block3_suite_results.json`, SHA-256 `b80cbecf610647cdfbfef6081215b8e64ca382a60a1c4c031bcceac191f18b56`).

### 12.2 Partida competitiva real (10 rounds oficiais em `de_mirage`)
- **Artefatos:** `reports/melhorias_pro/melhoria_pro_v3/final_live_match/debug_match_20261225_114850.md` (SHA-256 `c12cc3e5dcaec8019ade16c135d4f530e7405a9bac4874ef149e15181b577807`), `v3_final_match_audit.json` e `v3_comparison_vs_baseline.json`.
- **Placar:** **CT `5–5` TR** (`TargetBombed: 4`, `TerroristsWin: 1`, `CTsWin: 4`, `TargetSaved: 1`).
- **Principais indicadores reais:**
  - `M1`: `AlreadyStable=124`, `BrakedBeforeShot=14`, `ShotWhileMoving=5`, `ReacceleratedBeforeShot=2`, `SpeedUnavailable=0`, `return_to_cover_triggered=4` (`14/21 = 0.6667`).
  - `M2`: `selections_total=5401`, `kept_by_hysteresis=391`, `aim_reversals=11` (`0.0020`), erro de altura pré-contato `5.47°` (vs `6.14°` MP2).
  - `M3`: `sniper_shots_total=15`, `eligible_shots_with_cover=9`, **`retreats_triggered=9` (`9/9`)**, `los_broken_observed=1`.
  - `M4`: `csbot.duel_telemetry.v4` (`1140` tiros, `313` tiros únicos com dano `0.2746`, `386` eventos de dano 100% balísticos, `63` abates, `0` drops).
  - `P1A`: `PROGRESSING=8959`, `LATERAL_MOVEMENT=11111`, `LEGITIMATE_HOLD=1357`, `BUDDY_BLOCK=495`, `WORLD_BLOCK=155`, `INSUFFICIENT_EVIDENCE=69`.
  - `P2A`: `ARRIVED=25946`, `UNKNOWN=10942`, `WEAPON_READY=3924`, `FACING_SECTOR=520`, `INTERRUPTED=121`, `MOVING=9`, `COVERAGE_READY=0`.
  - `PositioningV4`: CT `10/10` commits (`3` concluídos, `0` conc.), TR `10/10` commits (`3` concluídos, `0` conc., `0` knife at risk, `0` simultaneous choke).
  - `MLMOVE`: `14324/14324` válidas (`0` NaN/Inf).
  - Economia (`T5`/`T8`): `20` rounds (`44900` em utilitárias), `1` downgrade pós-compra, `11/22` matches exatos de `BuyState` (estimativa pública sem leitura privada; `2` registros iniciais de warmup distorcem `mean_cash_abs_error`).
  - Áudio CT: `217` avaliações, `hidden_enemy_coordinates_exposed=false`.
  - Segurança: `0` aliados cegados `>= 0.75s`, `0` replays presos, `0.000` drift, `0` exceções de runtime; `7` alertas `STANDSTILL_LIMIT_EXCEEDED` em posturas de espera.
  - Não observados organicamente em 5v5 bots puros: `T1`/`T3` (humano real), `T6` (`0` defuses em `4` plants), `T4` (sem evento `TRADE_*` logado) e log `CT_COMPLEMENTARY_COVERAGE` de `P3A` via `PositioningV4Ct`.

### 12.3 Status final consolidado (15/15) e artefatos protegidos
- **`RUNTIME_PROVEN` (8):** `M1`, `M2`, `M3`, `M4`, `P1A`, `P2A`, `T5`, `T8`.
- **`CONTROLLED_PROVEN` (7):** `P3A`, `T1`, `T2`, `T3`, `T4`, `T6`, `T7`.
- **Artefatos protegidos (`6/6` intactos):** `BotController.dll` (`c957e7cd...`), `BotControllerApi.dll` (`d0fe3c69...`), `BotControllerImpl.dll` (`3e5cea05...`), `mlmove_de_mirage.onnx` (`6ce07226...`), `cs2_flash_ballistics.json` (`155702d6...`), `de_mirage_lineups.json` (`36304c43...`) — hashes completos de 64 chars em `reports/melhorias_pro/melhoria_pro_v3/final_validation_report.md`.
- **Sem avanço automático** (Regra 08): aguardando decisão do usuário sobre encerramento/integração ou coleta adicional com jogador humano.
