# TRX Torrent — Plano

Dec 3, 2026 · @Igor Eustáquio da Silva

## Visão

O TRX Torrent é um cliente BitTorrent para desktop, feito em C# com Avalonia, que roda no Windows, no macOS e no Linux. A aposta é ser o cliente bonito, leve e sem anúncios que deixa você assistir enquanto baixa.

O nome junta **TR**, de torrent, com **X**, de exchange, a troca entre peers. Ele é curto, funciona em qualquer idioma e pode ser usado como "TRX Torrent" quando for preciso deixar claro o que o app faz.

## Diferenciais

O principal diferencial é **streaming com um visual caprichado**. Os outros três dão apoio a ele.

| Diferencial | O que significa na prática | Por que importa |
| --- | --- | --- |
| Streaming na hora | Baixa os pedaços em ordem e toca o vídeo antes de terminar | Quase nenhum cliente faz isso bem |
| Visual moderno | Interface limpa e igual no Windows, macOS e Linux | A maioria dos clientes tem cara de 2008 |
| Leve e sem anúncios | Pouca memória, nada de propaganda ou instalador com extras | Era a maior reclamação contra o uTorrent |
| Agendamento inteligente | Reduz a banda sozinho durante jogos ou chamadas | Ninguém precisa lembrar de pausar |

Também entram dois extras:

- **Saúde do torrent**: uma nota simples, de rápido a pode não terminar, calculada a partir de seeds, peers e disponibilidade de cada pedaço. Serve para quem não entende de seeds e peers.
- **Controle pelo celular**: o app Android TRX Remote, em Flutter, controla o desktop de qualquer lugar usando a VPS como ponte, sem abrir porta no roteador. O pareamento é por QR code. Dali dá para adicionar, pausar e acompanhar downloads. Os detalhes estão no arquivo `TRX Torrent Plano parte 2 app Android.md`.

## Stack e arquitetura

O motor do torrent fica numa biblioteca separada da interface, assim dá para testar sem abrir o app.

- **TRX.Core**: biblioteca .NET com o motor (bencode, tracker, peers, pedaços, disco). Não conhece o Avalonia.
- **TRX.App**: interface em Avalonia no padrão MVVM, que só conversa com o Core.
- **TRX.Tests**: testes do Core, com arquivos torrent de exemplo.

O .NET já tem o principal: `TcpClient` e `HttpClient` para rede, `SHA1` para conferir pedaços e async/await para muitos peers ao mesmo tempo. O parser de bencode é feito à mão.

## Roadmap

&#91;embedded content: roadmap · 5 fases, 2 marcos\]

As fases 1 e 2 já dão um cliente que só baixa. O streaming da fase 4 é o que diferencia o app, então ele vem antes dos extras. Ainda não há datas: elas entram quando você definir o ritmo.

## Identidade

Nome escolhido: **TRX Torrent**. O logo tem três direções no [canvas de design](https://claude.ai/artifact/J2JDHro2GAcFe7VY3Y7Smn): A, Pedaços; B, Troca; C, Correnteza. Escolhida: a B, o X feito de duas setas.

| Cor | Hex | Uso |
| --- | --- | --- |
| Ink | #0E1116 | Fundo escuro e texto |
| Night | #18202B | Painéis e cards |
| Current | #14C8B4 | Cor principal, download |
| Spark | #FF6B4A | Destaque, upload |
| Paper | #F4F6F8 | Fundo claro |
| Slate | #5B6675 | Texto secundário |

Tipografia: Space Grotesk no nome e nos títulos, Inter no texto da interface.

## Segurança e confiança

O uTorrent perdeu a confiança das pessoas com instaladores que traziam outros programas, anúncios e um minerador de criptomoeda escondido. O TRX se compromete com o contrário:

- **Sem nada escondido**: sem anúncios, sem telemetria, sem programas de terceiros no instalador, sem mineração, sem "ofertas". O app só abre conexões de BitTorrent (peers, trackers e DHT).
- **Código aberto e build público**: os instaladores saem da CI a partir do código público, com o SHA-256 de cada arquivo publicado junto. A meta é que o build seja reproduzível.
- **Instaladores assinados**: Authenticode no Windows e notarização da Apple no macOS (ainda por fazer).
- **Atualização assinada**: a CI assina o `SHA256SUMS.txt` de cada versão com uma chave ECDSA P-256 (secret `UPDATE_SIGNING_KEY`). O app só instala uma versão nova se a assinatura bater com a chave pública embutida nele e o arquivo bater com o hash. Sem a chave privada, nem quem invadir a conta do GitHub publica uma atualização que o app aceite.
- **Dependências travadas**: o Core não tem nenhuma dependência. O app usa lock files do NuGet, e o build quebra se a auditoria achar uma vulnerabilidade moderada ou pior. A LibVLC acompanha as versões de segurança do VLC.
- **Proteção contra o conteúdo baixado**:
  - O app nunca executa o que baixa: só abre a pasta, e o player só aceita vídeo.
  - Os arquivos recebem a marca da internet do Windows, então o SmartScreen confere programas e o Office abre documentos em modo protegido.
  - Torrents que trazem programas, scripts, atalhos ou macros ganham um selo. Um programa no meio de um filme ou uma extensão disfarçada (`filme.mp4.exe`) é marcado como suspeito, com um aviso que fica na tela.
  - Caminhos maliciosos no .torrent (`..`, nomes reservados) são recusados.
- **Rede**: mensagens, metadados e respostas de tracker têm tamanho máximo. O bencode tem profundidade limitada, e os metadados recebidos são conferidos pelo SHA-1 antes de usar.

## Publicação e atualização

- **Landing page** em `/docs`, servida pelo GitHub Pages (Settings › Pages › branch `main`, pasta `/docs`). Ela descobre o repositório pelo endereço e mostra a última versão.
- **Instaladores** pelo GitHub Actions (`.github/workflows/release.yml`), ao empurrar uma tag `v1.2.3`:
  - Windows: Inno Setup 6.7.3 (fixado pelo hash), instalação por usuário, associação opcional com `.torrent` e `magnet:`. O instalador é testado (instalar e desinstalar) na própria CI.
  - Linux: `.deb` (em `/opt/trx-torrent`, usa a LibVLC do sistema) e `.tar.gz`. O `.deb` também é instalado e removido na CI.
  - `SHA256SUMS.txt` e `SHA256SUMS.txt.sig`; a CI confere a assinatura com a chave pública do app antes de publicar.
- **No app**: procura versão nova 8 s depois de abrir e a cada 6 h (só fala com `api.github.com`). Mostra as novidades, baixa e confere, e o botão "Fechar e atualizar" grava a lista, fecha, roda o instalador em silêncio e abre o TRX de novo. Instalar à mão com o app aberto também funciona: o Restart Manager pede para o TRX fechar, e ele grava a lista antes de sair.
- **Para publicar uma versão**: `git tag v0.2.0 && git push origin v0.2.0`. Tags com sufixo (`v0.2.0-beta.1`) saem como pré-lançamento e não são oferecidas pelo atualizador.

## Decisões em aberto e próximos passos

- [x] Exportar o logo B em SVG e PNG para o ícone do app
- [ ] Pôr a chave de assinatura no secret `UPDATE_SIGNING_KEY` do repositório e ligar o GitHub Pages
- [ ] Certificado Authenticode para o instalador do Windows (tira o aviso do SmartScreen)
- [ ] Conferir se "TRX Torrent" está livre no GitHub e se há domínio disponível
- [x] Criar a solução com TRX.Core, TRX.App e TRX.Tests
- [x] Escrever o parser de bencode e testar com um torrent real
- [ ] Decidir a licença do projeto (por exemplo MIT ou GPL)
- [x] Definir que player usar no streaming: LibVLCSharp 3.10 com LibVLC 3.0.24 (LGPL; pesa na escolha da licença)

## Briefing para o desenvolvimento

Esta seção é para colar direto no agente que vai programar. Cada fase só termina quando o critério de aceite passar.

**Regras gerais**

- .NET 8, C# com nullable ativado, Avalonia 11 com MVVM (CommunityToolkit.Mvvm).
- Solução `TRX.sln` com `src/TRX.Core`, `src/TRX.App` e `tests/TRX.Tests` (xUnit).
- O Core não referencia o Avalonia. Toda rede é async e aceita `CancellationToken`.
- Não usar bibliotecas prontas de BitTorrent, como o MonoTorrent: o protocolo é implementado do zero.
- Commits pequenos, um por tarefa, e testes rodando antes de cada commit.

**Fases e critérios de aceite**

1. **Base**: parser e serializador de bencode, leitura do .torrent, cálculo do info hash (SHA-1 do dicionário `info` original) e anúncio HTTP ao tracker com resposta compacta.
   - Aceite: testes do bencode passam e um torrent público, como uma ISO do Ubuntu, devolve uma lista de peers.
2. **Download**: handshake, mensagens do protocolo (BEP 3), blocos de 16 KiB, até 64 pedidos em aberto por peer (configurável; 5 limitava a uns 800 KiB/s por peer), conferência de SHA-1 por pedaço, gravação no disco e suporte a vários arquivos.
   - Aceite: a ISO baixa inteira e o checksum oficial bate.
3. **App**: janela com lista de downloads, adicionar .torrent, progresso, velocidade, peers, pausar e retomar. Tema escuro com a paleta do plano.
   - Aceite: dá para fazer o download da fase 2 pela interface, sem terminal.
4. **Diferencial**: modo streaming que prioriza os pedaços em ordem a partir da posição do player, player embutido (LibVLCSharp) e upload para outros peers.
   - Aceite: um vídeo começa a tocar antes de 10% baixado e o app envia dados quando outro cliente pede.
   - Status: concluída. O Big Buck Bunny começou a tocar com 0,8% baixado, e o `trx-cli --peer` baixou a ISO só do app, com o SHA-256 oficial.
5. **Extras**: DHT (BEP 5), links magnet (BEP 9), limite de banda por horário, instaladores para Windows, macOS e Linux, nota de saúde do torrent e controle pelo celular. O controle pelo celular não é mais uma página web local: ele segue o plano da parte 2 (`TRX Torrent Plano parte 2 app Android.md`), com o app Android TRX Remote em Flutter, a VPS como ponte (`src/TRX.Relay`), o módulo `src/TRX.Core/Remote` no desktop e pareamento por QR code com token.
   - Aceite: um link magnet sem tracker baixa normalmente, a nota de saúde aparece em cada torrent e os critérios de aceite das fases da parte 2 passam.
   - Status: DHT, magnet, limite de banda por horário e nota de saúde prontos. O magnet do Ubuntu 24.04.5, sem tracker, achou 466 peers pelo DHT, baixou em 2 min 49 s e o SHA-256 bate. Falta: melhorias no player e os instaladores.
   - Fora do escopo por ora: a parte 2 (app Android) fica para depois, por decisão do dono do projeto.
   - Cobrança (decidido em 4 dez 2026): o app de computador é e continua **grátis e de código aberto**, sem anúncios e sem telemetria. A parte 2 (TRX Remote, Android) será o **produto pago, por assinatura**, porque usa a VPS, que tem custo mensal. Detalhes no plano da parte 2.
   - Ordem: primeiro a fase 4 e os demais itens desta fase 5. A parte 2 só começa quando não houver mais nenhuma pendência no plano principal. Leia a parte 2 antes de começá-la.

**Identidade visual**: logo B do [canvas de design](https://claude.ai/artifact/J2JDHro2GAcFe7VY3Y7Smn), cores e fontes da seção Identidade.
