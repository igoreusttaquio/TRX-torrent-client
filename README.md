<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/logo-fundo-escuro.svg">
  <img src="docs/assets/logo-fundo-claro.svg" alt="TRX Torrent" width="360">
</picture>

### Baixe torrents. Assista enquanto baixa.

Cliente BitTorrent leve para Windows e Linux, com player embutido, links magnet,
placar de saúde para cada torrent e atualização assinada.
**Sem anúncios, sem telemetria, sem nada escondido no instalador.**

[![CI](https://github.com/igoreusttaquio/TRX-torrent-client/actions/workflows/ci.yml/badge.svg)](https://github.com/igoreusttaquio/TRX-torrent-client/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/igoreusttaquio/TRX-torrent-client?label=vers%C3%A3o&color=14C8B4)](https://github.com/igoreusttaquio/TRX-torrent-client/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/igoreusttaquio/TRX-torrent-client/total?label=downloads&color=FF6B4A)](https://github.com/igoreusttaquio/TRX-torrent-client/releases)

![C#](https://img.shields.io/badge/C%23-14-512BD4?logo=dotnet&logoColor=white)
![.NET](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![Avalonia](https://img.shields.io/badge/Avalonia-12-8B44AC?logo=data:image/svg%2bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9IjAgMCAyNCAyNCI+PHBhdGggZmlsbD0id2hpdGUiIGQ9Ik0xMiAyYTEwIDEwIDAgMSAwIDAgMjBoMTBWMTJBMTAgMTAgMCAwIDAgMTIgMnptMCA1YTUgNSAwIDEgMSAwIDEwIDUgNSAwIDAgMSAwLTEweiIvPjwvc3ZnPg==)
![LibVLC](https://img.shields.io/badge/LibVLC-3.0-FF8800?logo=vlcmediaplayer&logoColor=white)
![xUnit](https://img.shields.io/badge/testes-xUnit-5E2750)
![Inno Setup](https://img.shields.io/badge/instalador-Inno%20Setup-264B99)
![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?logo=windows&logoColor=white)
![Linux](https://img.shields.io/badge/Linux-.deb%20%7C%20.tar.gz-FCC624?logo=linux&logoColor=black)

[**Baixar**](https://github.com/igoreusttaquio/TRX-torrent-client/releases/latest) ·
[Site](https://igoreusttaquio.github.io/TRX-torrent-client/) ·
[Recursos](#recursos) ·
[Segurança](#segurança) ·
[Compilar](#compilar-do-código)

<br>

<img src="docs/assets/app-escuro.png" alt="Janela principal do TRX Torrent no tema escuro" width="900">

</div>

---

## Recursos

| | |
| --- | --- |
| **Assista enquanto baixa** | O TRX baixa primeiro o começo do vídeo e abre o player assim que dá para tocar. Avance para qualquer ponto e ele busca aquele trecho na hora. |
| **Links magnet, sem tracker** | Cole um link e pronto: a rede DHT acha quem tem o arquivo mesmo quando o link não traz tracker. |
| **Saúde de cada torrent** | Um placar diz se o torrent vai **rápido**, **bom**, **lento** ou se corre risco de nunca terminar. |
| **Escolha o que baixar** | Marque só os arquivos que quer. Num torrent suspeito, os programas já vêm desmarcados e nem chegam ao disco. |
| **Fica na bandeja** | Fechar a janela deixa o TRX baixando ao lado do relógio. Um clique no ícone mostra um resumo com velocidade e progresso. |
| **Limite por horário** | Limites de download e upload, e um modo lento que liga sozinho no horário e nos dias marcados, ou com um clique. |
| **Detalhes de verdade** | Mapa de pedaços, peers e o programa que cada um usa, trackers e o gráfico de velocidade dos últimos minutos. |
| **Claro ou escuro** | Segue o tema do sistema ou o que você escolher. |
| **Atualiza sozinho** | O app avisa quando sai versão nova, mostra as novidades e, se você quiser, fecha, instala e abre de novo, sem perder os downloads. |
| **Mais peers** | Trackers HTTP e UDP ao mesmo tempo, DHT e abertura automática da porta no roteador (UPnP), para outros peers conseguirem conectar em você. |
| **Protocolo feito do zero** | Bencode, peer wire, trackers HTTP e UDP (BEP 15), DHT (BEP 5), metadados por magnet (BEP 9/10), UPnP: tudo escrito em C#, sem biblioteca de BitTorrent. |

<table>
  <tr>
    <td width="50%"><img src="docs/assets/app-player.png" alt="Player do TRX tocando um vídeo"></td>
    <td width="50%"><img src="docs/assets/app-claro.png" alt="Janela principal no tema claro"></td>
  </tr>
  <tr>
    <td align="center"><sub>Player: tela cheia, velocidade de 0,5× a 2×, nitidez e preencher a tela.<br>Vídeo: <i>Big Buck Bunny</i> (CC BY, Blender Foundation).</sub></td>
    <td align="center"><sub>Tema claro, com os detalhes do torrent e a saúde dele.</sub></td>
  </tr>
</table>

## Segurança

Clientes de torrent famosos já vieram com anúncios, programas de brinde e até mineradores de criptomoeda.
O TRX foi pensado para que isso não aconteça, e para você poder conferir:

- **Nada além do app.** Sem anúncios, sem telemetria, sem "ofertas" no instalador. O app só fala com peers, trackers, a DHT, o seu roteador (UPnP, para abrir a porta) e, para procurar atualização, com `api.github.com`.
- **Instaladores feitos em público.** Cada versão sai do [GitHub Actions](.github/workflows/release.yml) a partir deste código, com o SHA-256 de cada arquivo publicado.
- **Atualização assinada.** A lista de hashes de cada versão é assinada (ECDSA P-256). O app só instala uma versão nova se a assinatura bater com a chave embutida nele e o arquivo bater com o hash.
- **Dependências travadas.** Lock files do NuGet e auditoria de vulnerabilidades no build. As actions da CI e o Inno Setup são fixados por hash.
- **Proteção contra o que você baixa.** O TRX nunca executa arquivos baixados. No Windows, ele marca os arquivos como vindos da internet. Programas no meio de um filme, extensões disfarçadas (`filme.mp4.exe`) e atalhos ganham o selo **SUSPEITO**:

<div align="center">
  <img src="docs/assets/seguranca-card.png" alt="Torrent marcado como SUSPEITO" width="760"><br>
  <img src="docs/assets/seguranca-arquivos.png" alt="Lista de arquivos com o aviso de programa disfarçado" width="760">
</div>

## Baixar

| Sistema | Arquivo |
| --- | --- |
| Windows 10 e 11 (64 bits) | [`TRX-Torrent-Setup-x64.exe`](https://github.com/igoreusttaquio/TRX-torrent-client/releases/latest/download/TRX-Torrent-Setup-x64.exe) |
| Ubuntu, Debian, Mint (64 bits) | [`trx-torrent_amd64.deb`](https://github.com/igoreusttaquio/TRX-torrent-client/releases/latest/download/trx-torrent_amd64.deb) |
| Outras distribuições Linux | [`trx-torrent-linux-x64.tar.gz`](https://github.com/igoreusttaquio/TRX-torrent-client/releases/latest/download/trx-torrent-linux-x64.tar.gz) (precisa da LibVLC do sistema) |

```bash
# Linux (.deb)
sudo apt install ./trx-torrent_amd64.deb

# Conferir o download
sha256sum -c SHA256SUMS.txt --ignore-missing     # Linux
Get-FileHash .\TRX-Torrent-Setup-x64.exe         # Windows (PowerShell)
```

> O instalador do Windows ainda não tem assinatura Authenticode, então o SmartScreen pode avisar.
> Confira o SHA-256 e clique em **Mais informações › Executar assim mesmo**.

## Compilar do código

Precisa do [.NET SDK 10](https://dotnet.microsoft.com/download).

```bash
git clone https://github.com/igoreusttaquio/TRX-torrent-client.git
cd TRX-torrent-client

dotnet build TRX.slnx
dotnet test TRX.slnx --filter "Category!=Network"   # sem os testes que usam a internet
dotnet run --project src/TRX.App                    # abre o app
```

No Linux, instale a LibVLC para o player: `sudo apt install libvlc5 vlc-plugin-base`.

**Linha de comando**, útil para testar o protocolo sem a interface:

```bash
dotnet run --project src/TRX.Cli -- <arquivo.torrent | link magnet> [pasta] [--peer host:porta] [--no-trackers] [--no-dht]
```

Para rodar o app sem mexer na sua lista de downloads, aponte `TRX_DATA_DIR` para outra pasta.
`TRX_LOG=1` grava um diagnóstico em `trx.log` na pasta de dados, e `TRX --sair` fecha o TRX que estiver aberto.

## Estrutura

```
src/
  TRX.Core/      O protocolo BitTorrent, sem dependências
    Bencode/       codificação dos .torrent e das mensagens
    Torrents/      metainfo, info hash, links magnet
    Peers/         peer wire, extensões (BEP 10) e metadados (BEP 9)
    Trackers/      trackers HTTP e UDP
    Dht/           DHT (BEP 5): tabela de rotas e busca de peers
    Network/       UPnP: abre a porta no roteador
    Downloads/     escolha de pedaços, streaming, gerenciador de downloads
    Storage/       gravação dos arquivos no disco
    Bandwidth/     limites de banda e modo lento por horário
    Security/      riscos nos arquivos e marca da internet
    Updates/       procura e confere atualizações assinadas
  TRX.App/       Interface em Avalonia (MVVM) e player com LibVLC
  TRX.Cli/       Cliente de linha de comando
tests/TRX.Tests/ Testes em xUnit
installer/       Inno Setup (Windows) e .deb/.tar.gz (Linux)
docs/            Site do projeto (GitHub Pages)
```

## Publicar uma versão

```bash
git tag v0.2.0
git push origin v0.2.0
```

O [workflow de release](.github/workflows/release.yml) testa, monta os instaladores, testa instalar e desinstalar cada um,
assina a lista de hashes e publica em **Releases**. Tags com sufixo (`v0.2.0-beta.1`) saem como pré-lançamento.
A assinatura usa o secret `UPDATE_SIGNING_KEY`; sem ele a versão sai, mas o app não se atualiza sozinho para ela.

## Créditos

- Player: [LibVLC](https://www.videolan.org/vlc/libvlc.html) via [LibVLCSharp](https://github.com/videolan/libvlcsharp) (LGPL 2.1)
- Interface: [Avalonia](https://avaloniaui.net) e [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet)
- Ícones: [Lucide](https://lucide.dev) (ISC)
- Fonte: [Inter](https://rsms.me/inter/) (OFL)

---

<div align="center"><sub>Feito com C# e Avalonia. O BitTorrent é só um jeito de distribuir arquivos: use com responsabilidade.</sub></div>
