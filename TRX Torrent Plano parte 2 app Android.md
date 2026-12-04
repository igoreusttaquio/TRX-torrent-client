# TRX Torrent — Plano parte 2: app Android

Dec 3, 2026 · @Igor Eustáquio da Silva

## Visão

A parte 2 é o **TRX Remote**, um app Android feito em Flutter para controlar o TRX do computador de qualquer lugar, sem abrir porta no roteador. A VPS que você já tem serve de ponte entre o computador e o celular.

Este plano continua a [parte 1](https://claude.ai/artifact/DXV5dEkitmG9EzcTtthoun). Ele substitui a página web local da fase 5 por este caminho, mas o pareamento continua sendo por QR code.

Pelo app dá para ver downloads com progresso, velocidade e nota de saúde, além de adicionar links magnet ou arquivos .torrent, pausar, retomar e remover. O app também avisa quando um download termina.

## Modelo de cobrança

Decisão do dono do projeto (4 dez 2026): **o TRX Remote é o produto pago, por assinatura**. Ele depende da VPS, que tem custo mensal. O app de computador (Windows e Linux) continua **grátis e de código aberto**, sem anúncios e sem telemetria; a assinatura paga só o controle remoto.

Antes de começar a parte 2, revisar este plano pensando na assinatura:
- **Cobrança:** Google Play Billing (assinatura na Play Store) ou um meio de pagamento próprio (Stripe, Mercado Pago) com distribuição do APK. Isso também decide a pergunta da Play Store abaixo.
- **Verificação da assinatura:** onde ela é conferida (no relay, a cada conexão, para não depender só do app), o que acontece quando ela vence (o pareamento para; o desktop continua funcionando normal) e período de teste grátis.
- **Custos da VPS:** custo mensal atual, quantos usuários simultâneos ela aguenta, quanto tráfego cada usuário gera (só comandos e status, sem conteúdo de torrent) e o preço mínimo da assinatura para cobrir isso.
- **Desktop sem amarras:** o código do relay e do módulo `Remote` no desktop pode continuar aberto; o que é pago é o serviço hospedado.

## Arquitetura

&#91;embedded content: arquitetura · 3 peças, 2 conexões\]

A VPS é só uma ponte: os comandos e o status passam por ela, mas os torrents continuam sendo baixados no computador.

## Pareamento, mensagens e segurança

O pareamento acontece uma vez só, pelo QR code, e depois o celular se conecta sozinho.

1. No desktop, o usuário abre Configurações › Celular. O TRX pede à VPS um código de pareamento, válido por 5 minutos, e mostra o QR code com o endereço da VPS e esse código.
2. O app Android lê o QR code e envia o código à VPS. A VPS liga os dois aparelhos e devolve um token de longa duração para cada lado.
3. Daí em diante, os dois abrem WebSocket (`wss://`) com seu token. A VPS só repassa mensagens entre aparelhos do mesmo par.

**Mensagens**: JSON com `type`, `id` e `payload`.

| Direção | Tipos |
| --- | --- |
| Celular → desktop | `list`, `add_magnet`, `add_torrent` (arquivo em base64), `pause`, `resume`, `remove` |
| Desktop → celular | `snapshot` (lista completa), `update` (mudanças a cada 1 s), `completed`, `error`, `ack` |

**Segurança**

- HTTPS obrigatório na VPS, com Caddy e certificado automático do Let's Encrypt.
- Tokens aleatórios de 32 bytes. A VPS guarda só o hash deles, e cada token pode ser revogado no desktop.
- A VPS não guarda o conteúdo dos torrents, só os pares e os tokens.
- Limite de tentativas no pareamento, para impedir que alguém adivinhe códigos.

## Identidade no Flutter

O app usa a mesma paleta, o mesmo logo e as mesmas fontes do desktop, com tema escuro como padrão e tema claro opcional.

| Papel no `ColorScheme` | Cor | Hex |
| --- | --- | --- |
| `primary` (download, ações principais) | Current | #14C8B4 |
| `primary` no tema claro | Current escuro | #0E8F82 |
| `secondary` (upload, destaques) | Spark | #FF6B4A |
| `surface` no tema escuro | Ink | #0E1116 |
| `surfaceContainer` (cards) | Night | #18202B |
| `surface` no tema claro | Paper | #F4F6F8 |
| `onSurfaceVariant` (texto secundário) | Slate | #5B6675 |

- Fontes pelo pacote `google_fonts`: Space Grotesk nos títulos e Inter no texto.
- Ícone do app: `trx-icone-app-1024.png` do pacote do logo, gerado com `flutter_launcher_icons`, incluindo o ícone adaptativo do Android.
- As cores ficam num único arquivo, `lib/theme/trx_theme.dart`, e nenhuma tela usa hex solto.

## Briefing para o desenvolvimento

Esta seção é para colar direto no agente que vai programar. Só comece a parte 2 depois que a fase 3 da parte 1 estiver pronta, e faça uma fase por vez.

**Regras gerais**

- Três peças no mesmo repositório: `src/TRX.Relay` (servidor da VPS), `src/TRX.Core/Remote` (cliente no desktop) e `mobile/trx_remote` (app Flutter).
- Relay em ASP.NET Core (.NET 8) com WebSocket puro e SQLite para pares e tokens, rodando em Docker atrás do Caddy.
- App em Flutter estável e Dart 3, só Android (minSdk 24), com Riverpod para estado, `web_socket_channel`, `mobile_scanner` para o QR code e `flutter_local_notifications`.
- O formato das mensagens fica descrito num arquivo só, `docs/protocol.md`, que os três lados seguem.
- Testes: xUnit no relay e no Core, `flutter test` no app.

**Fases e critérios de aceite**

1. **Relay**: endpoints de pareamento, WebSocket com token, repasse entre aparelhos do par, `docker-compose.yml` com Caddy.
   - Aceite: dois clientes de teste pareiam e trocam mensagens pela VPS com HTTPS.
2. **Lado desktop**: módulo Remote no Core que conecta na VPS, reconecta sozinho, mostra o QR code nas configurações e responde aos comandos.
   - Aceite: um cliente de teste no terminal lista e pausa downloads do TRX real.
3. **App Android, base**: tema TRX, tela de pareamento com câmera e lista de downloads com progresso, velocidade e nota de saúde.
   - Aceite: no 4G, fora de casa, o celular mostra os downloads do computador atualizando a cada segundo.
4. **App Android, ações**: adicionar magnet, abrir .torrent pelo compartilhamento do Android, pausar, retomar, remover, aviso de download concluído e revogação de aparelho.
   - Aceite: um link magnet compartilhado do navegador do celular começa a baixar no computador.
5. **Publicação**: ícone, splash, APK assinado e AAB para a Play Store.
   - Aceite: o APK instala num celular limpo e pareia em menos de 1 minuto.

## Decisões em aberto

- [ ] Domínio para a VPS, por exemplo `relay.seudominio.com`
- [ ] Criptografia de ponta a ponta entre celular e desktop, para que nem a VPS leia os comandos: vale adicionar na fase 4?
- [ ] Publicar na Play Store ou distribuir só o APK (depende do meio de cobrança da assinatura)
- [ ] Preço da assinatura, período de teste e meio de pagamento
- [ ] Um celular por computador ou vários aparelhos pareados
