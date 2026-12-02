![Instituto Federal do Ceará - Campus Cedro](../Referencias_Academicas/logo_ifce.png)

**Introdução ao Desenvolvimento de Jogos Digitais**  
**Professor Michael Lopes**  
**Equipe:**  
**Marcus Vinícius Figueiredo Uchôa**  
**João Vitor Fidelix da Silva**  
**Ryan Coelho Rodrigues Paulino**  
**Pedro Thiago de Mendonça**  
**Alexandre Kawan Silva Ferraz**  

***GDD – Game Design Document***

**Dying Horizon**

**Cedro, CE - 2026**

# Dying Horizon

## 1 High Concept
Dead Horizon é um jogo de sobrevivência e exploração em visão Top-Down/Isométrica, ambientado em um mundo pós-apocalíptico causado por uma guerra nuclear, contando com suporte a modo **Multiplayer Local** (tela compartilhada / mesma máquina e rede local). O jogador deverá explorar um mundo aberto gerado proceduralmente, procurar recursos, enfrentar criaturas mutantes, construir abrigos e formar ou integrar facções para sobreviver e dominar o território. O jogo terá sistemas de fome, sede, estresse, radiação, crafting, furtividade, combate, clima e disputa por influência. O diferencial será a geração procedural do interior do mapa dividido em zonas (semelhante ao sistema de biomas) com diferentes níveis de perigo e progressão de inimigos, fazendo com que os jogadores precisem se preparar e cooperar antes de explorar e disputar áreas mais perigosas.

## 2 Gameplay e Enredo

*Enredo*  
*Entre as décadas de 1950 e 1960, duas grandes potências entraram em guerra e utilizaram armas nucleares. O conflito destruiu grande parte do mundo e deixou áreas contaminadas por radiação.*

*A radiação causou mutações em pessoas e animais, criando criaturas perigosas. Poucos humanos conseguiram sobreviver.*

*O jogador controla um sobrevivente que precisa explorar esse novo mundo em busca de comida, água, armas e outros recursos. Seu objetivo é sobreviver em meio ao caos, fortalecer sua base e unir forças em facções para alcançar a maior influência possível na região.*

*Fases e Geração Procedural do Mapa*  
*O jogo será de mundo aberto e contínuo, portanto não terá fases tradicionais nem um fim pré-determinado. O mundo possui um tamanho definido, sendo inteiramente cercado por um oceano intransponível que estabelece os limites físicos do mapa.*

*Dentro desse território cercado pelo mar, o interior do mapa conta com geração procedural inspirada no sistema de biomas do Minecraft: em vez de biomas tradicionais, o algoritmo gera e distribui proceduralmente as diferentes zonas do jogo (Zona Litorânea nas bordas costeiras, Zona da Cidade, Zona Industrial e Zona Radioativa no interior), cada uma com seus próprios perigos, estruturas, pontos de interesse e recursos. Assim, cada partida em mundo gerado apresenta uma geografia inédita para exploração e disputa territorial.*

*Gameplay*  
*O jogador deverá explorar o mapa, procurar recursos, comer e beber para sobreviver, controlar seu nível de estresse, evitar ou enfrentar inimigos, criar itens através de crafting, construir abrigos, utilizar diferentes armas e equipamentos e interagir com outros jogadores no multiplayer local.*

*Sistema de Recursos*  
*Os principais recursos serão comida, água, medicamentos, munição, materiais e peças para crafting. Os recursos serão limitados, fazendo com que o jogador precise escolher cuidadosamente como utilizá-los e disputar o controle das áreas mais ricas do mapa.*

*Sistema de Crafting (Fabricação, Desmontagem e Manutenção)*  
*O sistema de crafting é o elo central entre a exploração das zonas procedurais, o combate e a manutenção dos abrigos, operando em múltiplos níveis de complexidade:*

* **Modos e Estações de Fabricação:**
  * **Crafting Rápido (Mochila):** Acessível diretamente na interface do inventário (ao lado da grade de 20 espaços) para receitas simples e emergenciais em campo (ex.: ataduras improvisadas, estacas de madeira, desmontagem básica). Cada criação exige um breve tempo de canalização (barra de progresso), deixando o jogador vulnerável durante o processo.
  * **Fogueira:** Permite cozinhar alimentos coletados e ferver água contaminada, prevenindo infecções e restaurando fome, sede e estresse.
  * **Bancada de Trabalho (Abrigo):** Construída dentro da base da facção; desbloqueia a fabricação de armas, munições artesanais, armadilhas mecânicas (como a armadilha de arco com flecha acionada por fio), coletes, filtros de máscara de gás e kits de reparo. No modo Multiplayer Local, a bancada puxa materiais automaticamente do baú compartilhado da base.
  * **Estações Estratégicas de Mapa (Ex.: Metalúrgica na Zona Industrial):** Instalações fixas encontradas no mundo aberto que permitem forjar peças de conserto pesadas, chapas metálicas e fortificações avançadas. Por não poderem ser carregadas, tornam-se pontos críticos de disputa territorial e influência entre facções.

* **Progressão de Receitas por Tier (Alinhada às Zonas do Mapa):**

| Tier | Zona Principal | Materiais Típicos | Exemplos de Itens Fabricáveis |
| :--- | :--- | :--- | :--- |
| **Tier 1 — Básico** | Zona Litorânea | Madeira, fibras/corda, sucata leve, pedra, carne de Kraby/Birdie | Fogueira, faca improvisada, atadura simples, armadilha de estacas no chão |
| **Tier 2 — Urbano** | Zona da Cidade | Tecidos (Mall), químicos/álcool (Hospital), filtros (Atacadão), fios e pregos | Filtro de água portátil, kit médico, armadilha de arco com fio, silenciador improvisado, colete leve |
| **Tier 3 — Industrial** | Zona Industrial | Chapas metálicas, peças mecânicas (Gerador), engrenagens, pólvora industrial | Peças de conserto (Metalúrgica), colete reforçado, máscara de gás, munição padrão, barricadas de base |
| **Tier 4 — Endgame** | Zona Radioativa | Ligas raras da cratera, filtros de carvão/chumbo, componentes eletrônicos raros | Traje anti-radiação completo, descontaminante avançado, munição de alto impacto, dispositivos de influência de facção |

* **Mecânicas Complementares de Crafting:**
  * **Desmontagem (Salvage):** Itens duplicados, excedentes ou danificados podem ser desmontados em sucata, tecido e peças mecânicas, auxiliando na gestão estratégica dos 20 espaços da mochila.
  * **Durabilidade e Reparo:** Armas, armaduras e filtros sofrem desgaste com o uso e sob eventos climáticos como a **chuva ácida**, tornando a produção de peças e kits de reparo essencial para a sobrevivência contínua.
  * **Esquemas Técnicos (Blueprints):** Receitas de Tier 1 começam desbloqueadas. Receitas dos Tiers 2 a 4 são descobertas por meio de manuais técnicos da era 1950–1960 espalhados por hospitais, fábricas e depósitos, podendo ser estudados e compartilhados com toda a facção no abrigo.
  * **Risco, Ruído e Cooperação:** Fabricar itens metálicos ou pesados fora da safezone gera **ruído**, podendo atrair infectados urbanos sensíveis ao som. No Multiplayer Local, o sistema incentiva a divisão de funções (enquanto parte do grupo coleta ou vigia, outro integrante fabrica suprimentos e fortificações na base).

*Abrigos*  
*Os abrigos serão locais importantes para a sobrevivência e servirão como bases de operação para os jogadores e suas facções. Neles, o jogador poderá guardar recursos, descansar, recuperar-se dos efeitos da exploração e criar novos equipamentos.*

*Também será possível melhorar e fortificar algumas estruturas do abrigo utilizando materiais encontrados durante a exploração, protegendo o território contra invasores e criaturas.*

*Progressão dos Inimigos*  
*A ameaça das criaturas mutantes segue uma progressão estruturada conforme o jogador avança das margens costeiras em direção às zonas mais profundas e contaminadas do mapa:*

* **Nível 1 — Zona Litorânea (Iniciante):** *Presença reduzida de inimigos e ameaças básicas com ataques exclusivamente corpo a corpo ou investidas simples (como caranguejos mutantes Kraby, zumbis lentos e aves mutantes Birdie). Possuem pouca vida e causam baixo dano, permitindo que novos jogadores aprendam as mecânicas de combate e furtividade com armas improvisadas.*
* **Nível 2 — Zona da Cidade (Intermediário):** *Aumento expressivo na densidade de criaturas. Os infectados urbanos são mais ágeis, agressivos e reagem a estímulos sonoros (como disparos de armas de fogo), podendo formar pequenos grupos que cercam o jogador dentro de prédios, hospitais e centros comerciais. Exigem o uso de armas de fogo leves, furtividade e gerenciamento de estresse.*
* **Nível 3 — Zona Industrial (Avançado):** *Mutantes severamente alterados pelo ambiente fabril e químico. Apresentam maior resistência física (alta barra de vida), ataques mais pesados e patrulham áreas críticas de coleta de peças mecânicas e metalúrgicas. Enfrentá-los requer armamento pesado, coletes de proteção e uso estratégico de armadilhas.*
* **Nível 4 — Zona Radioativa (Extremo / Endgame):** *No epicentro das explosões nucleares surgem as formas de vida mais letais e deformadas do jogo. São inimigos de altíssima resistência, grande velocidade e ataques devastadores que também agravam a contaminação radioativa do jogador. Superar os inimigos dessa zona exige trajes de proteção contra radiação, armas de alto calibre e, preferencialmente, a atuação coordenada de membros de uma facção.*

*Multiplayer Local, Facções e Objetivo do Jogo*  
*O jogo contará com modo **Multiplayer Local** estruturado em formato contínuo e persistente, sem um fim pré-determinado (sandbox contínuo). Os jogadores compartilham a mesma sessão de jogo localmente, onde podem atuar em cooperação ou criar/integrar **facções** distintas.*

*O principal objetivo é expandir o domínio da facção e **obter o máximo de influência possível**. Para isso, é necessário explorar as zonas geradas proceduralmente, dominar pontos estratégicos de coleta (como fábricas, hospitais e depósitos), construir bases fortificadas, acumular armamentos e defender territórios tanto contra as criaturas mutantes quanto contra a facção adversária. Assim, a exploração, a progressão contra inimigos cada vez mais fortes e o gerenciamento coletivo de recursos estão diretamente ligados à hegemonia e influência no mapa.*

## 3 Concorrência
Jogos de sobrevivência e construção 2D como project zomboid ou jogos de visão 2D estilo rouguelike

## 4 Fluxo do jogo
O ciclo de estados do jogo opera em uma estrutura contínua focada na sobrevivência, no gerenciamento de riscos e na disputa multiplayer local por influência:

* **Menu Principal:** Opções de Novo Jogo / Multiplayer Local, Carregar Sobrevivente, Configurações e Sair.
* **Loop de Gameplay:** Exploração em tempo real no mapa procedural, Gerenciamento de Inventário/Crafting, Combate/Furtividade e Disputa Territorial entre Facções em cooperação ou confronto local.
* **Abrigo / Base da Facção (Safezone):** Onde o progresso do jogador e os recursos da facção são mantidos em segurança. Permite reparo de itens, descanso, recuperação de status, fortificação da base e upgrade de equipamentos.
* **Dinâmica Contínua de Jogo (Sem Fim Tradicional):**
  * *Morte e Renascimento (Respawn):* Acionada por morte em combate (zerar barra de vida) ou falência múltipla de órgãos por radiação máxima. O jogador perde os recursos não armazenados e retorna ao ponto de renascimento na costa ou na base de sua facção.
  * *Domínio e Influência (Objetivo Contínuo):* Como o jogo opera sem fim pré-determinado, o ápice da progressão consiste em consolidar sua facção no topo de influência do mundo através do controle de zonas estratégicas, expansão de bases e domínio de recursos raros.

## 5 Level Design

*Estrutura Procedural do Mundo*  
*O mapa possui um tamanho fixo delimitado por um oceano intransponível ao redor de toda a sua extensão. No seu interior, a geração procedural distribui as quatro zonas abaixo de maneira orgânica e semelhante aos biomas do Minecraft, garantindo que cada partida tenha rotas, vizinhanças de zonas e layouts urbanos/industriais exclusivos.*

*Zona Litorânea — Área Inicial*  
*A Zona Litorânea será o primeiro local onde o personagem aparecerá (spawn), margeando o oceano intransponível. A região terá praias, casas e construções abandonadas, barcos e veículos destruídos. Será uma área com recursos básicos e poucos inimigos, servindo para que o jogador conheça os sistemas do jogo e consiga os primeiros equipamentos necessários para sua sobrevivência.*

*Zona da Cidade*  
*A Zona da Cidade será composta por prédios, casas e estabelecimentos abandonados. A região possuirá uma grande quantidade de recursos, mas também terá maior presença de criaturas, além de algumas áreas contaminadas por radiação. O jogador poderá encontrar armas, alimentos, medicamentos e outros itens importantes.*

*Zona Industrial*  
*A Zona Industrial será formada por fábricas, depósitos e instalações abandonadas. Será uma região importante para encontrar materiais, peças mecânicas e equipamentos necessários para o progresso do jogador e fortificação das bases da facção, porém terá uma quantidade maior de inimigos e áreas perigosas.*

*Zona Radioativa*  
*A Zona Radioativa será uma das áreas mais perigosas do mapa. Ela terá altos níveis de radiação, criaturas mutantes de nível máximo e recursos raros. Para explorá-la por mais tempo, o jogador precisará encontrar equipamentos capazes de protegê-lo da radiação.*

## 6 Interface de usuário
* **HUD de Combate e Sobrevivência:**
  * *Canto inferior esquerdo:* Barras de vida, energia, fome, sede e contaminação radioativa.
  * *Canto inferior direito:* Arma equipada e contador de munição (carregador atual e reserva).
* **Inventário e Crafting:**
  * *Mochila:* Grade de 20 espaços, slots de equipamento (arma principal, secundária, colete, máscara de gás) e painel lateral de **Crafting Rápido** com filtro por categoria (Sobrevivência, Armadilhas, Médico, Desmontagem) e indicador visual de materiais disponíveis/faltantes.
  * *Menu Contextual de Estações:* Ao interagir com uma Fogueira, Bancada de Trabalho ou a Metalúrgica, abre-se a árvore de receitas da estação com tempo de fabricação, custo de recursos e opção de usar materiais do baú da facção.

## 7 Áudio e música
Som ambiente com efeitos sonoros (armas, passos, grunhidos)

## 8 Concept Art e referências visuais

*Mochila e inventário*

![Mochila e inventário](../../Concept_Art_e_Mapas/04_Interface_UI_HUD/01_inventario_mochila_concept.jpg)

*Fase na área urbana*

![Fase na área urbana](../../Concept_Art_e_Mapas/04_Interface_UI_HUD/02_gameplay_hud_combate_concept.jpg)

*Mapa Geral das Zonas*

![Mapa Geral das Zonas](../../Concept_Art_e_Mapas/01_Mapas_e_Zonas/00_mapa_macro_zonas.jpg)

*Zona Litoral (Início)*

![Zona Litoral](../../Concept_Art_e_Mapas/01_Mapas_e_Zonas/01_zona_litoranea_inicio.jpg)

*Inimigos da Zona Litoral (Kraby, Zombie e Birdie)*

![Inimigos da Zona Litoral](../../Concept_Art_e_Mapas/02_Personagens_e_Inimigos/02_inimigos_zona_litoral_concept.jpg)

*Zona Urbana (Hospital, Atacadão e Shopping)*

![Zona Urbana](../../Concept_Art_e_Mapas/01_Mapas_e_Zonas/02_zona_urbana_cidade.jpg)

*Zona Industrial (Metalúrgica e Gerador)*

![Zona Industrial](../../Concept_Art_e_Mapas/01_Mapas_e_Zonas/03_zona_industrial.jpg)

*Zona Radioativa (Cratera Nuclear)*

![Zona Radioativa](../../Concept_Art_e_Mapas/01_Mapas_e_Zonas/04_zona_radioativa_cratera.jpg)

*Personagem e Equipamentos (Concept Art e Sprite Pixel Art)*

![Personagem Concept](../../Concept_Art_e_Mapas/02_Personagens_e_Inimigos/01_sobrevivente_equipamentos_concept.jpg)

![Sprite Pixel Art](../../Sprites/Personagens/Sobrevivente/spr_survivor_idle.png)

*Sistema de Armadilhas*

![Armadilhas](../../Concept_Art_e_Mapas/03_Mecanicas_e_Sistemas/01_sistema_armadilhas_concept.jpg)

## 9 Testes do jogo
* *Testes de Jogabilidade (Playtesting): Amigos e colegas de classe jogam sem receber instruções prévias. O objetivo é ver se o jogador entende a interface, se acha os recursos básicos com facilidade e se a dificuldade e progressão das zonas estão justas.*
* *Testes Unitários: Verificação isolada das regras do código, como a contagem de fome, sede, vida e consumo correto dos materiais no crafting.*
* *Testes de Integração: Validação da transição entre sistemas e sincronização de controles no multiplayer local, garantindo que o jogo salve e carregue o inventário, a posição dos jogadores, a semente (seed) da geração procedural do mapa e o progresso das bases e facções sem corromper os dados.*
* *Testes Exploratórios: Sessões livres procurando falhas de colisão no mapa gerado proceduralmente (personagem atravessando paredes, transpondo o limite do oceano ou ficando preso na transição entre zonas) e travamento de animações.*

## 10 Ideias adicionais e observações
**Clima Extremo:** Chuva ácida que obriga o jogador a se abrigar para não perder vida e quebrar equipamentos.

**Ferimentos Realistas:** Ossos quebrados após quedas (deixando o personagem mancando) e infecções por consumir água suja.  
**Multiplayer Local e Facções:** Opção de jogo multiplayer local onde os jogadores podem formar alianças ou facções rivais, dividir tarefas na base (vigília, coleta, fabricação) e disputar pontos de influência pelo mapa.  
**Sobreviventes (NPCs):** Pequenos acampamentos para trocar comida e munição por equipamentos e materiais raros.
