# Claude Visual Chat

[English](README.md)

Um controle Avalonia que desenha conversas do [Claude Code](https://github.com/anthropics/claude-code) do jeito
que a extensão Claude Code do VS Code desenha. Entregue a ele as linhas que o `claude -p` escreve em stream-json, ou um
arquivo de sessão que o Claude Code guarda no disco; ele mostra a conversa e devolve o que o usuário fez (uma
mensagem, um sim ou não a um pedido de permissão, uma troca de modo, de modelo ou de effort, um comando `/`, uma imagem ou um arquivo, parar) como eventos .NET.

> Projeto da comunidade, sem vínculo com a Anthropic e sem o endosso dela.

![O app de exemplo tocando uma sessão gravada: uma edição e um arquivo novo, cada um permitido pelo usuário](docs/screenshot-pt.png)

- **Igual à extensão.** O layout segue a extensão Claude Code do VS Code: a linha do tempo com as bolinhas, as
  chamadas de ferramenta com os subtítulos, o diff lado a lado, o pedido de permissão e a caixa de resposta, com as
  mesmas fontes, tamanhos, espaçamentos e cores.
- **As cores do VS Code atual.** O padrão são as cores do "Dark 2026", o tema escuro padrão do VS Code atual. O
  "Dark Modern" vem junto, pronto para ligar (veja [Cores](#cores)).
- **Stream ou histórico.** A saída ao vivo do `claude -p --output-format stream-json`, ou um arquivo de sessão inteiro
  (`~/.claude/projects/<pasta>/<id da sessão>.jsonl`).
- **Desktop ou celular.** O layout da extensão por padrão, e um layout de toque para o celular
  (`Layout = ChatLayout.Touch`): texto maior, sem linha do tempo, a mensagem do usuário num balão, folhas para o
  modelo, o **+** e o uso, e um microfone para o seu próprio ditado (veja [Layout de toque](#layout-de-toque)).
- **Textos em inglês e em português do Brasil** já prontos; qualquer texto pode ser trocado.
- **Nada escondido.** A biblioteca não abre links, não baixa imagens, não roda processo e não toca em arquivo. O seu
  app sobe o `claude` e leva as linhas de um lado para o outro.

Feita para `netstandard2.0` com o Avalonia 11.0.10. As únicas dependências são `Avalonia` 11.0.10,
`Markdown.Avalonia.Tight` 11.0.3, `SkiaSharp` 2.88.7 (para reduzir e decodificar as imagens anexadas),
`System.Text.Json` 8.0.5 e `ClaudeCliProtocol` 0.2.0 (o protocolo: veja
[A biblioteca do protocolo](#a-biblioteca-do-protocolo)).

## Instalação

```sh
dotnet add package ClaudeVisualChat.Avalonia
```

O controle desenha as próprias partes, mas usa por dentro os controles padrão do Avalonia (caixa de texto, caixa de
seleção, barras de rolagem). Por isso, **o seu app precisa de um tema Avalonia**: Fluent ou Simple.

```xml
<Application xmlns="https://github.com/avaloniaui" RequestedThemeVariant="Dark">
  <Application.Styles>
    <FluentTheme />
  </Application.Styles>
</Application>
```

Depois, ponha a view onde quiser o chat:

```xml
<Window xmlns="https://github.com/avaloniaui"
        xmlns:cvc="using:ClaudeVisualChat.Controls">
  <cvc:ClaudeChatView Name="Chat" />
</Window>
```

## Início rápido

O seu app sobe o `claude -p` com stream-json na entrada e na saída, manda cada linha da saída para a conversa na
thread da UI e escreve na entrada o que o usuário faz:

```csharp
using System.Diagnostics;
using System.Text;
using Avalonia.Threading;
using ClaudeVisualChat;
using ClaudeVisualChat.Protocol;

var conversation = new ChatConversation();
Chat.Conversation = conversation; // a ClaudeChatView acima

var claude = Process.Start(new ProcessStartInfo("claude",
    "-p --input-format stream-json --output-format stream-json --verbose " +
    "--include-partial-messages --permission-prompt-tool stdio")
{
    WorkingDirectory = projectFolder, // a pasta em que o Claude trabalha
    RedirectStandardInput = true,
    RedirectStandardOutput = true,
    StandardOutputEncoding = Encoding.UTF8,
    UseShellExecute = false,
})!;

// claude -> view: uma linha JSON por evento, aplicada na thread da UI
claude.OutputDataReceived += (_, e) =>
{
    if (e.Data != null) Dispatcher.UIThread.Post(() => conversation.AppendLine(e.Data));
};
claude.BeginOutputReadLine();
// primeiro, o aperto de mão de controle que os SDKs oficiais mandam; os pedidos abaixo foram conferidos depois dele
Send(StdinMessages.Initialize("init_1"));

// view -> claude: cada coisa que o usuário faz é uma linha no stdin do claude
var ids = 0;
void Send(string line) { claude.StandardInput.Write(line + "\n"); claude.StandardInput.Flush(); }
conversation.MessageSubmitted += (_, e) => Send(StdinMessages.UserMessage(e));
conversation.PermissionAnswered += (_, e) => Send(StdinMessages.PermissionResponse(e));
conversation.PermissionModeRequested += (_, e) => Send(StdinMessages.SetPermissionMode("req_" + ++ids, e.Mode));
conversation.ModelRequested += (_, e) => Send(StdinMessages.SetModel("req_" + ++ids, e.Model));
conversation.EffortRequested += (_, e) => Send(StdinMessages.ApplyEffort("req_" + ++ids, e.Effort));
conversation.StopRequested += (_, _) => Send(StdinMessages.Interrupt("req_" + ++ids));
// o que um comando em execução já imprimiu: a resposta do claude só traz o id de pedido que você põe aqui
conversation.TaskOutputRequested += (_, e) =>
    Send(StdinMessages.GetTaskOutput(e.RequestId = "req_" + ++ids, e.TaskId));
```

O `StdinMessages.UserMessage(e)` escreve o texto, as imagens, uma linha marcadora para cada arquivo que chegou e o
`uuid` da mensagem, pelo qual o claude avisa quando pega uma mensagem mandada enquanto ele trabalha
(veja [Respostas e linha do tempo](#respostas-e-linha-do-tempo)). Use-o para todas as mensagens.

O `TaskOutputRequested` dispara enquanto um comando Bash ou PowerShell roda, no máximo uma vez por segundo para cada
comando. Ponha em `e.RequestId` o id que você manda, dentro do tratador: a resposta volta pelo `AppendLine`, é ligada ao
comando por esse id e vira o `ToolCallItem.LiveOutput` da chamada. A resposta tem de chegar ao `AppendLine` depois que o
tratador retornou: uma resposta dada dentro do tratador (um dublê de teste, um relay no mesmo processo) chega antes de o
pedido ser conhecido; assim ela se perde e esse comando não é mais perguntado. Um `claude` que não conhece o pedido
responde com erro; a terceira resposta de erro para a pergunta sobre esse comando (uma resposta sem `output` para na
hora). Sem tratador nada é pedido. O evento vem de um timer, não de algo que a pessoa fez; por isso um tratador que pode
falhar (um pipe para um `claude` que já saiu) trata a sua própria exceção.

Um `/model x` ou `/effort x` digitado também muda o claude, mas o chip só acompanha depois do próximo `system/init` ou
de uma resposta do `GetSettings`; por isso envie o `GetSettings` depois deles.

No Windows, um `claude` instalado pelo npm é `claude.cmd`: suba-o com `cmd /c claude ...` ou pelo caminho completo.

O `ChatConversation` não é thread-safe: chame-o na thread da UI, como acima. As linhas que ele não entende (em branco,
que não são JSON, de tipo desconhecido) são puladas. `ClaudeChatView.AvailableModes` define os modos de permissão
oferecidos (`plan`, `default`, `acceptEdits` e `auto` por padrão); os modelos ficam em
`ChatConversation.AvailableModels` (nenhum por padrão, o que esconde o chip de modelo; veja
[Modelo e effort](#modelo-e-effort)). O `PermissionModeRequested` e o `ModelRequested` disparam quando o usuário pede a
troca, antes de o claude confirmar: a escolha de modo ou de modelo só mostra o novo valor quando o claude o informa.

Uma view pode mostrar várias conversas, uma de cada vez: basta pôr outra em `Conversation`. O que o usuário escreveu e
não mandou fica com a conversa dele e volta com ela.

Uma mensagem que não chega ao claude (a conexão caiu, um relé a recusou) pode ser desfeita com os argumentos do
evento, na hora, dentro do handler, ou depois:

```csharp
conversation.MessageSubmitted += (_, e) =>
{
    if (!TrySend(StdinMessages.UserMessage(e))) conversation.UndoSubmit(e);
};
```

A mensagem sai da lista, o "trabalhando" some quando nada mais o mantém, e o texto volta à caixa de resposta se ela
estiver vazia (o `SubmitUndone` leva o texto, para quem quiser pô-lo em outro lugar).

## A biblioteca do protocolo

Desde a 0.12.0 o protocolo não está neste pacote. Os eventos, os blocos de conteúdo, os dois leitores
(`StreamJsonParser` e `TranscriptParser`) e os tipos que a conversa entrega (`SlashCommand`, `ModelOption`,
`ContextUsage`, `UsageLimits`, `PermissionDecision`…) são os do
[ClaudeCliProtocol](https://github.com/carlosdealmeida/claude-cli-protocol), do qual este pacote depende e que o NuGet
traz junto. O namespace deles é `ClaudeCliProtocol`:

```csharp
using ClaudeCliProtocol;           // os eventos, os leitores, SlashCommand, ModelOption, PermissionDecision…
using ClaudeVisualChat;            // a conversa e os itens dela
using ClaudeVisualChat.Protocol;   // StdinMessages
```

Essa biblioteca também sobe o claude e fala com ele, então um app não precisa escrever essa parte: o
`ProcessTransport` dela sobe o `claude -p` na máquina, e a `ClaudeSession` lê os eventos e manda os comandos. Para um
app assim, os dois eventos da conversa que levam mais do que um valor entregam o comando deles:
`MessageSubmittedEventArgs.ToCommand()` e `PermissionAnsweredEventArgs.ToCommand()`. O `StdinMessages` continua, para o
app que escreve as linhas ele mesmo, como faz o [Início rápido](#início-rápido); ele escreve as mesmas linhas de antes.

Dois eventos precisam do id do pedido dentro do handler (`e.RequestId`): o `TaskOutputRequested` e o
`TaskStopRequested`. Uma sessão cria os ids do que manda e diz o id assim que a chamada volta, antes de o comando chegar
ao claude: `_ = session.SendAsync(new StopTask(e.TaskId), out var id); e.RequestId = id;` (o mesmo com o
`GetTaskOutput`). Um id nulo quer dizer que a sessão fechou e nada foi enviado. A resposta chega pela sessão como
qualquer outra.

Vindo da 0.11: `using ClaudeVisualChat.Protocol;` vira `using ClaudeCliProtocol;` em cada arquivo que usa os eventos
ou os leitores, `ChatCommand` é `SlashCommand` e `ChatModel` é `ModelOption`. O [changelog](CHANGELOG.md) tem a lista
inteira.

## Anexos

A caixa de resposta aceita imagens: o botão **+** abre o seletor de arquivos, o Ctrl+V cola uma imagem (se a área de
transferência também tem texto, o texto vence) e dá para arrastar arquivos para o chat. Cada uma aparece como uma
pílula com miniatura, nome, tamanho e um ×; um clique na miniatura abre a prévia em tela cheia. As imagens são
reduzidas para caber (`MaxImageSide`, 1568 px por padrão, e `ImageBudgetBytes`, 3.750.000 bytes para a mensagem
inteira), no máximo `MaxImages` (10) por mensagem; uma imagem recusada diz o motivo (`ImageTooBig`, `TooManyImages` e
`NotAnImage` no `ChatStrings`). Uma mensagem pode ter só imagens. O host as manda junto com o texto, e a mensagem do
usuário as mostra como miniaturas acima do texto, numa linha só com os arquivos dela (48 px de altura e até 120 px de
largura, como na extensão):

```csharp
conversation.MessageSubmitted += (_, e) => Send(StdinMessages.UserMessage(e)); // o texto e as imagens
```

O `ChatConversation.AddImageAsync(bytes)` anexa uma imagem a partir do seu código. A redução e a decodificação usam o
SkiaSharp 2.88.7, de que o pacote agora depende; o Avalonia traz as bibliotecas nativas dele. No Windows a área de
transferência é lida pelas chamadas do sistema (PNG, depois DIB e DIBV5); nos outros sistemas, pelo `image/png` do
Avalonia.

## Arquivos anexados

A caixa de resposta também aceita arquivos PDF, de texto e CSV: o botão **+**, o arrastar e o Ctrl+V de arquivos
copiados no Explorer servem para eles como para as imagens, e imagens e arquivos juntos vão cada um para o seu lugar (um
texto na área de transferência ainda vence os arquivos). Com o `MaxFiles` em 0, o diálogo do **+** só oferece imagens.
Vale como arquivo um `.pdf` que começa com `%PDF-`, ou um `.txt`, `.log`, `.md`, `.json` ou `.csv` sem byte nulo nos
primeiros 8 KB; no máximo `MaxFiles` (5) por mensagem e `MaxFileBytes` (25 MB) cada um. Um arquivo recusado diz o motivo
(`FileTooBig`, `FileNotSupported` para o que não consegue ler, `UnsupportedFileTypes` para um tipo que não aceita e
`TooManyFiles` no `ChatStrings`). Cada um aparece como um chip com o ícone do tipo, o nome e o tamanho. Pelo seu código:
`ChatConversation.AddFileAsync(caminho)` (lê só o tamanho e os primeiros 8 KB) ou `AddFile(nome, bytes)`.

**Quem manda os arquivos é o seu app; o componente só os mostra.** O claude lê um arquivo de um caminho na máquina
dele, por isso o `MessageSubmitted` traz os arquivos em `e.Files` e o texto sem eles. O seu app manda cada arquivo para
a máquina em que o claude roda (a partir do `ChatFile.LocalPath`, em partes, ou do `ChatFile.Content`), escreve o
`Progress` (de 0 a 1) enquanto manda e o `RemotePath` quando o arquivo chega, e então manda a mensagem, que o
`StdinMessages.UserMessage(e)` escreve com uma linha marcadora por arquivo no fim:

```csharp
conversation.MessageSubmitted += async (_, e) =>
{
    try
    {
        foreach (var file in e.Files)
        {
            // do seu app: copiar ou subir o arquivo; o progresso vai na thread da UI
            file.RemotePath = await UploadAsync(file, p => Dispatcher.UIThread.Post(() => file.Progress = p));
        }
        Send(StdinMessages.UserMessage(e)); // o texto, as imagens e "[attached file: <caminho>]" para cada arquivo
    }
    catch (Exception) // qualquer falha: este handler é async void, então nada pode escapar dele
    {
        conversation.UndoSubmit(e); // a mensagem e os arquivos voltam para a caixa de resposta
    }
};
```

Enquanto o `Progress` está definido e o `RemotePath` não, o chip diz "Enviando 42%" e fica sem o ×. A linha marcadora é
`[attached file: <caminho>]`, sozinha na linha, no fim da mensagem; só contam as marcadoras de lá, então uma que o
usuário escreva no meio do texto continua texto. Quando o claude repete a mensagem, e num arquivo de sessão, a conversa
tira essas linhas do texto e mostra um chip para cada uma (com o nome da última parte do caminho e sem tamanho). O
Para o seu código, o `AttachedFileLine.Format(caminho)` escreve uma linha dessas e o `AttachedFileLine.Split(mensagem)`
as tira. Defina o `Progress` e o `RemotePath` na thread da UI.

## A caixa de resposta

As teclas da caixa, como na extensão 2.1.310:

- **Seta para cima e para baixo** trazem de volta os prompts desta conversa, os da fila inclusive. A seta para cima, com
  o cursor no começo do texto (a caixa vazia conta), traz o prompt anterior e guarda o que estava sendo escrito; a seta
  para baixo, com o cursor no fim, vai ao seguinte e, depois do mais novo, devolve o rascunho. Limpar a caixa encerra a
  volta. Um `/comando` recuperado não abre a paleta até ser editado.
- **Ctrl+J** quebra a linha. **Shift+Tab** anda pelos modos de permissão `default`, `acceptEdits`, `plan`, `auto` e de
  novo `default`, só entre os de `ClaudeChatView.AvailableModes`, e dispara o `PermissionModeRequested`. **Ctrl+Alt+F**
  alterna o [modo foco](#modo-foco). A view somente leitura não age por nenhum deles, e o Ctrl+J e o Shift+Tab não fazem nada com
  a paleta ou o menu de modelo abertos.
- **Um método de entrada compondo** (japonês, chinês, coreano…) fica com as suas teclas: enquanto ele compõe, o Enter
  não envia nada, as setas não trazem prompt e o Esc não interrompe nada, aqui e na paleta, na caixa de comentário do
  plano, no cartão de permissão, no "O que deu errado?" e nos painéis.
- `ClaudeChatView.UseCtrlEnterToSend` (false): o Enter envia. Em true, só Ctrl ou Cmd+Enter envia e o Enter quebra a
  linha (o layout de toque sempre quebra a linha no Enter e envia com Ctrl ou Cmd+Enter).

  ```xml
  <controls:ClaudeChatView Conversation="{Binding Chat}" UseCtrlEnterToSend="True" />
  ```

- **Soltar arquivos** em qualquer ponto do chat os anexa: enquanto um arrasto está sobre a view, "Solte para anexar como
  contexto" aparece sobre ela toda. Um arquivo de tipo que a caixa não aceita diz os tipos ("Tipo(s) de arquivo não
  suportado(s): .zip"). A view somente leitura não mostra nada e não aceita a soltura.
- **Caracteres invisíveis.** Um texto colado, e a mensagem na hora de enviar, perdem os caracteres de largura zero, o
  bloco de tags, os controles de direção, os seletores de variação e os códigos de controle, menos onde o texto precisa
  deles (um juntador numa palavra de escrita que junta letras ou entre emojis, os seletores depois de um emoji, uma
  marca de direção numa linha com letras da direita para a esquerda). Um aviso sobre a caixa diz quantos saíram; no
  envio ele preenche a caixa com o texto limpo, pede que se confira e não envia nada, e o envio seguinte vai. Quando
  nada sobra da mensagem, o aviso diz isso e a caixa fica vazia. O aviso termina com o ×, com uma edição do texto ou com
  outra conversa, e um pedido de permissão o esconde. Uma mensagem com mais de 50.000 caracteres não é enviada nem
  cortada: fica na caixa e o aviso diz quanto passou. Uma colagem que passe desse limite é recusada, nada dela entra, e
  o aviso diz isso.
- **Colagens longas.** A caixa lembra os textos longos colados nela (mais de 800 caracteres ou mais de duas quebras de
  linha) e o `MessageSubmittedEventArgs.InlinePastes` lista os que ainda estão na mensagem. O
  `StdinMessages.UserMessage(e)` os escreve como `inline_pastes`, só quando há algum.
- **`ultrathink`.** A palavra é pintada num arco-íris, com um brilho que passa por ela duas vezes depois de escrita, só
  enquanto o claude diz que o recurso está disponível (`ChatConversation.UltrathinkAvailable`, do `ultrathink_available` do
  `system/init` do modelo em uso ou do `ultrathinkAvailable` de uma resposta do `get_settings`, que o seu app repassa pelo
  `AppendLine`; desligado depois de `system/per_turn_effort_changed` e quando o modelo muda). Não é pintada num `/comando`,
  num caminho, num nome de arquivo, entre aspas, entre colchetes ou numa colagem longa. O claude sobe o esforço do turno
  sozinho; a view não pede nada. O `ReduceMotion` tira o brilho. As cores são `ClaudeChat.UltrathinkGradient` (um
  `LinearGradientBrush` horizontal de sete paradas) e `ClaudeChat.UltrathinkShine` (uma `Color`), com os valores do tema
  escuro; para um tema claro, os da extensão são:

  ```xml
  <LinearGradientBrush x:Key="ClaudeChat.UltrathinkGradient" StartPoint="0%,0%" EndPoint="100%,0%">
    <GradientStop Offset="0" Color="#C8322D" />
    <GradientStop Offset="0.1667" Color="#CD5F1E" />
    <GradientStop Offset="0.3333" Color="#A57800" />
    <GradientStop Offset="0.5" Color="#2D823C" />
    <GradientStop Offset="0.6667" Color="#2864B9" />
    <GradientStop Offset="0.8333" Color="#5A41AA" />
    <GradientStop Offset="1" Color="#A53C82" />
  </LinearGradientBrush>
  <Color x:Key="ClaudeChat.UltrathinkShine">#73FFFFFF</Color>
  ```
- No layout de desktop, o placeholder da caixa ociosa é "Peça ao Claude para editar…" (`ChatStrings.InputPlaceholder`);
  com o Claude trabalhando, "Pôr outra mensagem na fila…". O layout de toque mantém "Digite / para ver os comandos".
- **Um chat estreito.** No layout de desktop, a barra embaixo do texto é uma linha enquanto as peças cabem. Quando não
  cabem, elas descem para linhas embaixo dela em vez de uma ser desenhada sobre a outra, a menos necessária primeiro: o
  relógio do cache, o Remote Control, o chip de agentes, o anel de contexto, o chip do modelo e, por último, o modo. O
  +, o / e o enviar (e o parar) ficam na primeira linha, então num chat de 320 px de largura todas as peças continuam
  inteiras e clicáveis. Numa barra mais estreita que o +, o / e o enviar juntos, cada peça segue a anterior, linha após
  linha, e uma peça mais larga que uma linha inteira é cortada no fim (o modo com reticências). O relógio do cache tem
  lugar para os seus minutos mais largos, então as linhas não mudam conforme os minutos passam.

## Comandos

O botão `/` da barra, ou digitar `/` na caixa vazia, abre a paleta de comandos, em seções como a da extensão: Contexto
(anexar arquivo), Modelo (trocar de modelo e esforço, quando o seu app dá os `AvailableModels`; conta e uso), Comandos
com barra e Suporte ("Ver a documentação de ajuda", só onde o seu app trata o `LinkRequested`). Personalizar e
Configurações têm o seu lugar mas ainda não têm linhas, e uma seção sem nada para mostrar não aparece. O botão `/` abre
um campo de filtro e lista as ações; os comandos aparecem quando se digita algo nele, e um `/` digitado na caixa vazia
lista todas as seções, filtradas pelo que vem depois. Os comandos estão em ordem alfabética e, dentro de cada seção, são
ordenados por nome exato, prefixo, nome que contém e descrição. As setas movem, o Enter executa, o Tab insere o comando
na caixa e o Esc fecha. Depois de `/nome ` a dica dos argumentos do comando aparece como texto fantasma na caixa. Os
comandos são os que o claude lista na resposta do `initialize` (o pedido de controle que o seu app mandou no início
rápido): passe essa resposta ao `AppendLine` ou defina-os você mesmo.

```csharp
// SlashCommand fica no pacote do protocolo: using ClaudeCliProtocol;
conversation.Commands = new[] { new SlashCommand("review", "Revisar um pull request", "<pr>") };
```

Um comando que não é local vai ao claude como o texto de uma mensagem, como qualquer outro. Os que a própria conversa
trata (`ChatConversation.LocalCommands`: `context`, `usage`, `remote-control`, `rc`, `chrome`, `copy`, `tasks`, `bashes` e
`workflows`) disparam o `CommandInvoked` e não mandam nada. O `/copy` e o `/copy N` não pedem nada ao seu app: a view copia a
resposta para a área de transferência e diz isso numa linha embaixo. O `/tasks`, o `/bashes` e o `/workflows` também abrem o
[Mapa de agentes](#mapa-de-agentes) sozinhos, e o seu app pode ignorar o `CommandInvoked` deles. Como na extensão, a paleta só
lista o `/workflows` quando há algo digitado depois da "/". Os workflows em segundo plano ficam em
`ChatConversation.BackgroundTasks` (`BackgroundTaskInfo`), como o último retrato do claude os lista.

```csharp
conversation.CommandInvoked += (_, e) =>
{
    switch (e.Name)
    {
        case "context": Send(StdinMessages.GetContextUsage("req_" + ++ids)); break;  // a resposta enche o painel
        case "chrome": Send(StdinMessages.GetChromeStatus("req_" + ++ids)); break;
        case "remote-control": case "rc": ToggleRemoteControl(); break;               // veja abaixo
        // "copy": da própria view
    }
};
```

No `/chrome`, o claude responde ao `GetChromeStatus` com um `ControlAcknowledged` cujo `Response` diz `connected`
ou `paired_browser`; o componente não lê isso por você: o seu app lê o `ControlAcknowledged.Response` e define o
`conversation.BrowserStatus`.

O `/context` e o `/usage` abrem modais sobre a view inteira, como os da extensão (`ChatConversation.ShownPanel`): "Uso do
contexto" e "Conta e uso". Eles tomam o teclado enquanto estão abertos e o devolvem a quem o tinha; um pedido de
permissão que chega nesse meio-tempo espera o modal fechar. O Esc fecha um deles, e os dois abrem também com a view
somente leitura. Os números são os que o claude informou por último, e o `ContextUsage` vem da resposta do
`get_context_usage`:

- **Uso do contexto** mostra o modelo (`ContextUsage.Model`), a barra por categoria com a tabela dela, e os cinco maiores
  arquivos de memória (`ContextUsage.MemoryFiles`) e agentes personalizados (`ContextUsage.Agents`), por tokens.
- **Conta e uso** mostra a conta (`ChatConversation.Account`: `AuthMethod`, `Email`, `Organization` e `Plan`, vindos da
  conta na resposta do `initialize`), uma barra para cada limite com "Renova em 45m" embaixo, e o custo da sessão
  (`SessionCostUsd`) e os tempos (`SessionApiDurationMs`, e `SessionDurationMs` para o tempo de relógio). O "Gerenciar o
  uso em claude.ai" só aparece onde o seu app trata o `LinkRequested`. O `AuthMethod` é um código (`claudeai`,
  `api-key`, `bedrock`, `vertex`, `foundry`, `gateway`, `third-party`); a lista pode crescer, e um código que o seu app
  não conhece vale como nenhum. O `Plan` é o nome do plano, pronto para mostrar ("Max"), e não é traduzido.
- **Os limites.** O `UsageLimits` junta dois relatórios: as linhas `rate_limit_event` que o claude escreve (a sessão e a
  semana; o seu app só precisa passar todas as linhas pelo `AppendLine`) e a resposta do `get_usage`. Um evento de limite
  troca as janelas que nomeia e mantém as outras; a resposta do `get_usage` é um retrato inteiro e troca todas as
  janelas. **A barra do Sonnet e as barras por modelo (`UsageWindow.Model`) só aparecem quando o seu app entrega a
  resposta do `get_usage` à conversa** (a resposta de controle, pelo `AppendLine`): o componente nunca manda esse
  pedido, como nunca manda o `get_context_usage`. (`conversation.Apply(new UsageLimitsReported(limits))` é uma
  substituição opcional.) Sem dados ainda, o modal mostra "Carregando os dados de uso…" enquanto a conversa está ocupada
  e "Falha ao carregar os dados de uso" com um botão para tentar de novo depois de um erro de controle
  (`ControlAcknowledged.Error`; a conta chega como `AccountReported`).

No layout de toque a folha de uso fica no lugar deles, sem mudança.

## Modelo e effort

A barra mostra um chip com o modelo e o effort (**Opus 5.5 High**). Ele abre um menu com os modelos e um controle
deslizante com os níveis de effort que o modelo escolhido aceita. Os modelos vêm da conversa (não da view):

```csharp
// ModelOption fica no pacote do protocolo: using ClaudeCliProtocol;
conversation.AvailableModels = new[]
{
    new ModelOption("opus", "claude-opus-5-5", "Opus 5.5", "Para trabalho complexo e o dia a dia",
        new[] { "low", "medium", "high", "xhigh", "max" }),
    new ModelOption("haiku", "claude-haiku-4-5-20251001", "Haiku 4.5", "O mais rápido para respostas curtas",
        Array.Empty<string>()), // não aceita effort
};
```

A resposta do `initialize` traz a mesma lista, e o `AppendLine` a preenche. Como o modelo e o modo, o effort é pedido
primeiro e só aparece depois que o claude confirma: o `EffortRequested` traz o nível (`null` para o do próprio
modelo), e a resposta do `get_settings`, ou um `SettingsApplied`, move o chip. Um id de modelo com sufixo (`claude-opus-5-5[1m]`) encontra o seu modelo, e o chip mostra o sufixo
(**Opus 5.5 [1m] High**).

```csharp
conversation.EffortRequested += (_, e) =>
{
    Send(StdinMessages.ApplyEffort("req_" + ++ids, e.Effort));
    Send(StdinMessages.GetSettings("req_" + ++ids)); // a resposta diz o nível que vale agora
};
```

## Cache de prompt, browser e Remote Control

- **Cache de prompt.** Um relógio na barra conta os minutos que restam ao cache de prompt do claude, a partir do uso
  de cache da última resposta. Fica vermelho quando o cache provavelmente expirou. O `Clock` é a fonte de hora que ele
  lê (o exemplo toca a da própria gravação).
- **Browser.** O seu app informa o estado da extensão de browser: `BrowserStatus` (`Off`, `Connecting`, `Connected`,
  `NoBrowser`, `Error`, com `BrowserError`). Uma faixa sobre a caixa o conta, e o botão de desconectar dispara o
  `BrowserDisconnectRequested`; o estado só muda quando você o define.
- **Remote Control.** O `RemoteControlStatus` (`Off`, `Connecting`, `Connected`, `Error`), o `RemoteControlUrl` e o
  `RemoteControlError` mostram uma pílula na barra. Um clique nela dispara o `RemoteControlLinkRequested` (`RemoteControlLinkRequestedEventArgs`) com o link,
  que o seu app abre (a biblioteca não abre nada). As linhas `bridge_state` do claude movem o estado sozinhas.

```csharp
conversation.BrowserStatus = ChatBrowserStatus.Connected;
conversation.BrowserDisconnectRequested += (_, _) =>
{
    DisconnectBrowser(); // do seu app
    conversation.BrowserStatus = ChatBrowserStatus.Off;
};

conversation.RemoteControlStatus = ChatRemoteControlStatus.Connecting;
Send(StdinMessages.RemoteControl("req_" + ++ids, true)); // a resposta traz o link
conversation.RemoteControlLinkRequested += (_, e) =>
    Process.Start(new ProcessStartInfo(e.Url) { UseShellExecute = true });
```

## Mapa de agentes

![O mapa de agentes da sessão inventada do exemplo: o agente principal à esquerda, os agentes dele à direita, o mais novo em cima, três deles trabalhando](docs/screenshot-agents-pt.png)

Depois que a conversa teve um agente, a barra mostra um chip com quantos estão trabalhando (**● 3 agentes**,
**0 agentes** quando todos terminaram, como a extensão conta); a bolinha é azul, verde, vermelha ou cinza (veja abaixo). Um clique nele, ou o
`ChatConversation.ShowAgents()`, abre o mapa de agentes sobre a view (o `ShownPanel` vira `ChatPanel.Agents`): o
cartão do agente principal à esquerda, com o modelo e os tokens no contexto dele, e os agentes à direita, o mais novo
em cima, cada um com a bolinha, a descrição, o tempo e os tokens ("7m 14s · 168,5k tokens"); um agente chamado por
outro fica embaixo de quem o chamou. Um clique num agente abre a ficha dele: "Rodando · general-purpose · Sonnet 5.5 ·
segundo plano", quem o chamou, o tempo e os tokens, o que ele está fazendo enquanto roda e a resposta. O Esc volta da
ficha e fecha o mapa; o `ClosePanel()` também fecha.

Não há nada a configurar: o mapa sai das linhas que o `AppendLine` já recebe. As chamadas da ferramenta Agent, as
linhas `system/task_started`, `task_progress`, `task_updated` e `task_notification` do claude e o resultado da chamada
Agent preenchem o `ChatConversation.Agents` (`AgentInfo`: descrição, tipo, modelo, estado, início, tempo, tokens, usos
de ferramenta, atividade, resultado, quem chamou e profundidade) e o `RunningAgents`; um comando que um agente roda
(`local_bash`) não é agente. O `LoadTranscript` monta o mesmo mapa a partir de um arquivo de sessão, em que cada fim
vem numa mensagem `<task-notification>` (que fica fora da lista); um agente sem fim ali aparece como parado, e uma linha
dele que chegue depois, ao vivo (as linhas de tarefa dele, ou uma linha do próprio agente), o põe para rodar de novo. O
tempo de um agente rodando conta pelo `Clock`. O chip aparece assim que o `Agents` tem um, ao vivo ou vindo de um
arquivo de sessão.

O cartão principal diz o `ChatConversation.Title`, que o host define, ou "Esta sessão" sem ele; um clique o abre, com
"Trabalhando" ou "Ocioso", os agentes e quantos estão em cada estado. O `/tasks` (e o `/bashes`) abre o mapa. A bolinha
do chip fica azul enquanto um agente espera uma permissão, verde enquanto os agentes trabalham, vermelha quando nada
trabalha e um falhou, e cinza no resto.

Embaixo da árvore, enquanto o `ChatConversation.BackgroundTasks` tiver alguma, o mapa lista os workflows rodando em
segundo plano: "2 tarefas em segundo plano · clique numa tarefa para ver os detalhes", e uma linha para cada, desenhada
como a de um agente, com a descrição (ou "workflow") e "workflow · 2m 3s". A linha some assim que o retrato do claude
deixa de ter a tarefa. Um clique abre o detalhe da tarefa: "Rodando · 5s", e um botão **Parar** quando o seu app sabe
parar a tarefa. Enquanto o pedido espera, o botão diz "Parando…"; quando o
claude recusa, "Não foi possível parar a tarefa. Ela pode já ter terminado." aparece embaixo dele e o botão volta. Um
detalhe que ficou aberto guarda a tarefa depois que ela termina, com o jeito como terminou ("Parado · 5s", "Terminado",
"Encerrado") e um tempo que não anda mais. O botão só aparece enquanto o seu app trata o `TaskStopRequested`: ponha em
`e.RequestId` o id que você manda, dentro do tratador, e escreva o `StdinMessages.StopTask` para o claude:

```csharp
// parar um workflow em segundo plano: a resposta do claude só cita o id de pedido que você põe aqui
conversation.TaskStopRequested += (_, e) =>
    Send(StdinMessages.StopTask(e.RequestId = "req_" + ++ids, e.TaskId));
```

O claude encerra a tarefa e só depois responde, então a tarefa costuma sair do retrato antes de a resposta chegar; uma
tarefa que o claude diz ter parado fica "Parado" mesmo sem notificação que diga isso. Um tratador que deixa o
`RequestId` vazio não mandou nada, e o pedido falha na hora. Uma sessão nova esquece os pedidos que ainda esperam.

A ficha da extensão
também traz o prompt do agente, as chamadas de ferramenta dele, "Open transcript" e "Stop agent", que precisam da
transcrição do próprio agente e de um jeito de pará-lo; eles não estão aqui.

## Respostas marcadas

O botão de marcar embaixo de uma resposta a marca, e a lista é o `ChatConversation.Bookmarks`, público e observável, na
ordem em que foram marcadas (ela esvazia junto com os itens). A linha "Respostas marcadas" da paleta de comandos, ou o
`ClaudeChatView.ShowBookmarks()` e o `HideBookmarks()`, mostra a lista num painel ao lado da conversa (embaixo dela numa
view estreita e no layout de toque), com uma barra para redimensionar (o clique duplo restaura o tamanho), a idade de
cada resposta ("há 5 min", reescrita a cada minuto enquanto o painel aparece), "Mostrar na conversa" e "Desmarcar
resposta". É um painel lateral, não uma camada: os modais, o Diff View, o documento do plano e a prévia de imagem o
cobrem, e o Esc só o fecha enquanto o teclado está nele. Funciona também numa view somente leitura.

## Anel de contexto

Quando mais da metade da janela de contexto está em uso, a barra mostra o anel da extensão: uma pizza de 20 px no
laranja argila do botão de enviar, que enche em três degraus (50, 75 e 99 %), com a dica "29% do contexto restante até
o auto-compactar." Ele lê o `ChatConversation.ContextUsage`, que a resposta do `get_context_usage` preenche; por isso
peça o uso quando quiser que o anel se mova (depois de cada resposta, por exemplo):

```csharp
conversation.PropertyChanged += (_, e) =>
{
    if (e.PropertyName == nameof(ChatConversation.IsBusy) && !conversation.IsBusy)
        Send(StdinMessages.GetContextUsage("req_" + ++ids));
};
```

Um clique no anel abre o painel do `/context` (dispara o `CommandInvoked` com `context`, como o comando). A extensão
compacta a conversa nesse clique; aqui um clique sem querer não pode fazer isso, então ele só mostra os números. As
cores são `ClaudeChat.ContextRingTrack` e `ClaudeChat.ContextRingFill`.

## Abrir uma sessão gravada

O Claude Code guarda cada sessão em `~/.claude/projects/<pasta>/<id da sessão>.jsonl`. Para mostrar uma:

```csharp
conversation.WorkingDirectory = @"C:\work\my-app"; // caminhos dentro desta pasta aparecem relativos
conversation.LoadTranscript(File.ReadLines(sessionFile));
```

O `LoadTranscript` substitui o que a conversa tinha. As linhas que não fazem parte da conversa (anexos, histórico de
arquivos e afins) são puladas.

## Plano e permissão

No desktop, o pedido de permissão pergunta como a extensão 2.1.310: um título que diz a ferramenta e no que ela mexe, o
comando, o diff ou a entrada embaixo, e as respostas numeradas na ordem em que aparecem (o dígito depois do último vai
para o campo, e o 4 também quando há duas; "Não" recusa na hora com o que estiver escrito nele). ↑ e ↓ passam pelas
respostas e depois pelo campo; a ↓ para no campo, e cada ↓ apertada ali além do fim pede uma ↑ para desfazer antes de a ↑
voltar a subir (uma ↓ segurada conta só o primeiro toque, não as repetições do teclado, e a contagem recomeça quando o teclado sai do campo ou o pedido muda), enquanto a
↑ na primeira resposta dá a volta para o campo. A opção 2 diz a regra e onde ela fica guardada (por
exemplo, "este projeto (só você)") e, quando o claude oferece junto uma troca de modo, o que ela faz ("Sim, permitir
touch a.txt para este projeto (só você), e todas as edições para esta sessão"; `AllowAlwaysAndAllEdits`,
`AllowAlwaysAndNormalMode` e `AllowAlwaysAndMode` em `ChatStrings`). As respostas ficam desligadas por 500 ms depois que
o cartão aparece, e um pedido que chega enquanto a pessoa digita espera até a digitação parar. Embaixo do que a
ferramenta vai fazer, o cartão diz por que o claude pergunta quando é uma checagem de segurança, um comando composto ou um
conector do claude.ai (`PendingPermission.AskReason`), e o que um hook `PreToolUse` disse quando foi ele que perguntou,
sob "Um hook diz:" (`PendingPermission.HookReason`); os campos crus são `DecisionReason`, `DecisionReasonType`,
`DecisionReasonCode` e `McpServerSource`. O cartão tem no máximo 70% da altura da view; numa view baixa o comando, o diff
ou os motivos cedem altura e rolam por dentro, e o título, as respostas, o campo e "Esc para cancelar" ficam inteiros. Um
botão no alto, à direita, dobra o cartão até o título, para ler a conversa que está atrás. O layout de toque mantém o
pedido como era na 0.5.0, fora o plano.

O que o seu app faz é o que ele já fazia: mandar o que `PermissionAnswered` e `PermissionModeRequested` trazem e dar à
view todas as linhas que o claude escreve, os erros também.

```csharp
conversation.PermissionAnswered += (_, e) => Send(StdinMessages.PermissionResponse(e));
conversation.PermissionModeRequested += (_, e) => Send(StdinMessages.SetPermissionMode("req_" + ++ids, e.Mode));
```

Um pedido de `ExitPlanMode` é o cartão do plano, "Aceitar este plano?", e o plano abre como um documento sobre a lista.
Três coisas que o host precisa saber:

- **O primeiro "Sim" depende de `ClaudeChatView.AvailableModes`.** Com `auto` entre eles, a opção diz "Sim, e usar o
  modo automático" e pede `auto`; sem ele, "Sim, e aceitar as edições automaticamente", e pede `acceptEdits`. "Sim, e aprovar as
  edições uma a uma" pede `default`.
- **Um "Sim" dispara dois eventos, nesta ordem e sem espera entre eles:** `PermissionModeRequested` com o modo e depois
  `PermissionAnswered` com Allow. Mande-os ao claude na ordem em que chegam, porque o claude os aplica na ordem em que
  os lê. Se o claude responder a um pedido de controle com erro depois de um pedido de `auto`, o componente pede
  `acceptEdits`. Ele não sabe qual pedido falhou (os ids são seus), então um erro de qualquer outro pedido de controle
  nessa janela tem o mesmo efeito; o pior caso é `acceptEdits`, o modo mais restritivo.
- **"Não, continuar planejando" é uma recusa com mensagem:** `PermissionAnsweredEventArgs.Message` traz o que a pessoa escreveu
  e, havendo comentários no plano, os comentários e os trechos em que foram feitos. Uma recusa nunca passa de 4.000
  caracteres (os trechos são encurtados primeiro, depois os comentários, depois o texto digitado).

O documento fecha quando o plano é aprovado e fica depois de um "Não". O Esc, o x e `CloseTopLayer()` o fecham, uma camada
por vez; só um Esc com o cartão por cima é "Não". Selecione um trecho para comentá-lo: os comentários esperam no cartão
("Continuar planejando") até a pessoa mandá-los como retorno. Enquanto a caixa de comentário tem um rascunho, nenhuma
outra seleção toma a caixa: o trecho fica preso até o comentário ser enviado, cancelado ou fechado com Esc. A linha do plano na lista o abre de novo.

### Uma pergunta

Um pedido de `AskUserQuestion` não é um sim ou um não: o claude faz de uma a quatro perguntas, cada uma com algumas
opções, e espera as respostas. O layout de desktop o desenha como um cartão próprio, na moldura do cartão de permissão (a
mesma pausa antes de uma resposta valer, o mesmo botão de dobrar, a mesma espera enquanto a pessoa digita na caixa de
mensagem). Há uma aba para cada pergunta, com o cabeçalho curto dela; a pergunta à vista tem um botão de opção para cada
alternativa (uma caixa de seleção para cada, quando mais de uma pode ser escolhida) e "Outra" por último, cujo campo
recebe uma resposta com as palavras da própria pessoa. Quando toda pergunta tem resposta, "Enviar respostas" as manda; enquanto outra pergunta que não a à vista está sem
resposta, o botão diz "Próxima pergunta" e leva à próxima pergunta sem resposta (dando a volta até a primeira, nunca a uma
já respondida). O Esc e o x ("Cancelar") recusam. As teclas: ↑ e ↓ percorrem as opções e "Outra", ← e → trocam a pergunta,
Espaço e Enter escolhem, e os dígitos 1 a 9 (a fileira de dígitos, o teclado numérico e a tecla física quando o layout digita
outro caractere, como no AZERTY; o Shift sozinho vale quando a tecla digita um algarismo, o Ctrl, o Alt e o AltGr não)
escolhem a opção daquele número e não enviam nada. No desktop, uma marca com o número fica à direita de cada rótulo, e só aparece com o teclado nas opções do cartão (não na "Outra", não com o foco fora do cartão); a
décima opção, e a "Outra" quando o número dela passaria de 9, ficam sem tecla e sem marca, e o layout de toque não tem
marcas. Um dígito segurado age uma vez. Com o botão ativo, o Enter em qualquer opção escolhida (uma caixa de seleção e a
"Outra" também) faz na hora o que o botão faz, passando para a próxima pergunta sem resposta ou enviando, e depois de uma
"Próxima pergunta" pelo teclado o foco vai para as opções da pergunta nova. A dica sob o botão diz "Enter para continuar ·
Esc para cancelar" ou "Enter para enviar · Esc para cancelar" onde o Enter faz isso, e "Esc para cancelar" onde não faz. No
campo de "Outra", o Enter passa adiante e o Shift+Enter quebra a linha; a resposta digitada sai só com quebras de linha `\n`, também quando a colagem trouxe `\r\n`. Um clique numa escolha única passa adiante sozinho
um instante depois. Uma opção que vem com prévia a mostra ao lado das opções (embaixo delas numa view estreita) enquanto
está realçada, na hora para o teclado e, para o mouse, depois que ele pousa na opção. O layout de toque tem o mesmo
cartão, feito para o dedo: as abas rolam numa faixa, e só um toque decide para onde o teclado vai. Um pedido sem perguntas
legíveis, ou cuja entrada já traz respostas, diz "Nenhuma pergunta recebida" e só pode ser recusado.

`PendingPermission.Questions` traz as perguntas do pedido, lidas uma vez quando ele chega (null para qualquer outra
ferramenta). Quando o cartão envia, `PermissionAnswered` leva as respostas em `PermissionAnsweredEventArgs.Answers`, na
ordem das perguntas, e um app que repassa o que o evento traz não muda: `e.ToCommand()` e
`StdinMessages.PermissionResponse(e)` já põem as respostas no que escrevem. Um app que desenha o próprio cartão entrega as
respostas com `AnswerQuestions`, que as confere antes (cada pergunta respondida uma vez, nenhuma vazia, nenhuma que não foi
feita) e lança uma exceção antes de o pedido sair da fila se elas não servirem.

```csharp
using System.Linq;

conversation.PermissionAnswered += (_, e) => Send(StdinMessages.PermissionResponse(e));

// num app com o próprio cartão:
if (conversation.CurrentPermission is { Questions: { } asked } request)
{
    var answers = asked.Select(q => new QuestionAnswer(q.Question, "Minha escolha")).ToList();
    conversation.AnswerQuestions(request, answers);
}
```

Quando o cartão se foi, a chamada é uma linha da conversa, "Pergunta" ou "Perguntas", com uma linha que diz como
terminou ("Respondida · 2 perguntas", "Recusada", "A sessão terminou antes da resposta"). A linha abre nas perguntas, com
as opções escolhidas marcadas e as outras esmaecidas, e "Outra" com o que foi digitado. Uma nota escrita ao lado de uma
resposta (outro app pode mandar uma) não aparece; quando o claude não diz qual pedaço é a resposta, uma nota com aspas aparece
como parte dela.

## Chamadas de ferramenta

Cada chamada é uma linha da lista, desenhada como a extensão 2.1.310 a desenha: Bash e PowerShell com o comando numa
caixa IN (e um botão de copiar), Edit e Write com uma linha embaixo do nome (a mudança líquida de linhas) e o diff, Glob,
Grep e as ferramentas da web com uma linha que abre a saída, Agent com o prompt, as ferramentas MCP como "servidor
[ferramenta]" e o Claude in Chrome como "Claude in Chrome [ação]". Nada a configurar: elas vêm das linhas que o
`AppendLine` já recebe. O que o seu app pode querer saber:

- **Uma chamada aparece quando a entrada dela termina,** não como uma linha vazia quando o bloco começa; assim, quem lê
  `ChatConversation.Items` a vê um pouco mais tarde que antes. As chamadas de `ToolSearch`, e os resultados delas, nunca
  aparecem.
- **Um comando em execução mostra o que já imprimiu** quando o seu app trata o `TaskOutputRequested` (veja o
  [Início rápido](#início-rápido)): uma segunda caixa embaixo do cartão dele, com uma linha OUT só (o visual das
  linhas OUT do cartão), que rola depois de 240 px e acompanha o fim a menos que a pessoa tenha rolado para cima, e diz
  "Mostrando o fim de 1.5MB de saída." sob o texto quando o claude guardou só o fim. A linha pergunta uma vez por segundo
  enquanto está na tela, e deixa de perguntar por aquele comando depois da terceira leitura que falha; a caixa some quando
  o resultado chega ou a chamada para de rodar. Sem tratador não há caixa.
- **A saída de um comando e o erro de uma ferramenta mostram o que um terminal esconderia,** como a extensão mostra. No
  resultado de Bash, PowerShell e TaskOutput os códigos de cor simples somem; o ESC aparece como `␛`, os outros caracteres
  de controle como a figura deles (o sino como `␇`), e os caracteres de formatação e invisíveis como o código deles
  (`\u{200B}`). Um emoji mantém as suas junções e os seus seletores, mas o caractere de não junção de largura zero (ZWNJ)
  entre letras (texto persa) aparece como `\u{200C}` e um seletor de variação depois de uma letra como `\u{FE0F}`. O erro de qualquer chamada mostra os
  mesmos símbolos, com cada retorno de carro como quebra de linha. O que um comando em execução já imprimiu continua sem
  nenhum código de terminal, e mostra só os seus controles bidirecionais, como `\u202E`.
- **Um comando ou uma saída curta que a linha corta abre no lugar.** Um texto da caixa com mais de 250 caracteres ou 3
  linhas abre inteiro com um clique, Enter ou Espaço. Um mais curto também abre, mas só enquanto é mais largo ou mais alto
  que a sua linha. Ele abre então com quebra de linha, sem rolagem lateral. O que cabe não recebe o teclado, e a linha
  mede de novo quando muda de tamanho. Os dois usam `IsInputExpanded` e `IsOutputExpanded`.
- **Um clique num diff da lista abre o Diff View** sobre a view inteira, lado a lado, com o caminho do arquivo no título.
  O Esc, o x dele e `CloseTopLayer()` o fecham (é uma camada, logo abaixo da prévia de imagem), e ele abre também numa view
  somente leitura. Numa view de 500 px de largura ou menos (só o layout desktop) a caixa de um Edit ou de um Write some,
  como na extensão; o layout de toque a mantém.
- **`ToolCallItem` traz mais:** `FullResultText` (o resultado inteiro, no máximo `ToolPresentation.MaxKeptResultChars`
  caracteres; num comando, como a linha dele o mostra), `RejectionReason` (o que a pessoa escreveu ao recusar a chamada),
  `IsOutputExpanded` e `IsInputExpanded` (se uma caixa está aberta por inteiro) e `ResultImages`. Uma chamada recusada
  mostra a bolinha vermelha e, num Edit, num Write ou num comando, uma linha "Motivo:"; não há mais o rótulo "Recusado". Uma chamada de ferramenta que o CLI não executou (`non_execution_kind` `cancelled` ou `interrupted`:
  pulada porque o turno parou numa pergunta, ou interrompida), ou que a pessoa interrompeu enquanto rodava, diz "Parado"
  (`ChatStrings.ToolStopped`), sem bolinha vermelha e sem o texto do claude, ao vivo e ao reabrir a sessão. Um Edit, um Write ou
  uma edição de notebook diz só "Parado", sem a contagem de linhas: o que foi interrompido no meio pode ter feito parte do trabalho.
- **Uma captura de tela do Claude in Chrome** (a ação `computer`) aparece como miniatura, que abre a prévia de imagem,
  só quando o `content` do resultado traz um bloco de imagem; um relay que repassa só texto mostra "Ação concluída". Os
  campos da entrada do Chrome que as linhas leem vêm do esquema da ferramenta, não de uma gravação.
- **Um subagente em segundo plano tem uma linha embaixo da sua** que termina em "digite /tasks para ver a transcrição dele". Se o
  seu claude não tem `/tasks`, troque o texto: `ChatStrings.PortugueseBrazil with { AgentTasksHint = "..." }`. `AgentInfo.Prompt`
  e `AgentInfo.IsWaitingForPermission` estão nos agentes de `ChatConversation.Agents`; um pedido que vem sem `agent_id`
  é tomado como do agente cujo passo pediu.
- **Linhas de Insight, Artifact e notebook.** Um bloco de Insight (um cabeçalho com estrela e "Insight", e uma régua de 20
  ou mais traços de caixa, em código inline) aparece em linhas próprias na cor do texto, sem fundo. A ferramenta Artifact
  diz "Criado", "Aberto" ou "Publicado" com um link "Abrir artefato", só onde o seu app trata o `LinkRequested`. A edição
  de célula de notebook diz "Editar célula do notebook", o estado dela ("Pendente", "Sucesso", "Falhou") e o código novo
  inteiro.
- **Caminhos de arquivo podem abrir no seu app.** Trate o `ChatConversation.PathActivated` e o caminho no cabeçalho de uma
  chamada Read, Edit, Write, MultiEdit ou NotebookEdit, um trecho de código que parece caminho (`src/app/main.css:42`, ou só `main.css:42` quando a extensão é de um tipo de arquivo conhecido; `Node.js` e `res.json` continuam código) e um
  link Markdown que não é URL (`[main](src/app/main.css#L42)`) passam a ser clicáveis, nos dois layouts.
  `PathActivatedEventArgs.Path` é o texto como foi escrito, sem a linha; `Line` vem de `:42`, `:42:7`, `#L42` ou
  `#L42-L51`, e é nulo quando não há. O seu app resolve o caminho contra a pasta dele e abre o arquivo; a view nunca toca
  no disco. Sem tratador nada muda no visual nem no comportamento, como no `LinkRequested`:

  ```csharp
  conversation.PathActivated += (_, e) => {
      var full = Path.GetFullPath(Path.Combine(projectFolder, e.Path));          // o texto pode ser "../../x": fique dentro da pasta
      if (full.StartsWith(Path.GetFullPath(projectFolder) + Path.DirectorySeparatorChar)) OpenFile(full, e.Line);   // seu
  };
  ```
- Os nomes das linhas de Agent, Web Fetch, Web Search e Claude in Chrome são textos do `ChatStrings` (`AgentToolTitle`,
  `WebFetchToolTitle`, `WebSearchToolTitle`, `ChromeToolTitle`), iguais nas duas línguas.

## Modo foco

`ClaudeChatView.FocusView` (false por padrão) esconde o trabalho e deixa a conversa, como o modo foco da extensão. A
sequência de chamadas de ferramenta e pensamentos de cada rodada vira uma linha que se abre para os passos e termina em
"Recolher". Os prompts e o texto do Claude ficam onde estão. O Ctrl+Alt+F alterna, e o interruptor "Modo foco" da paleta de
comandos também (dica "Mostrar só os seus prompts e as respostas do Claude"); a view somente leitura não ouve o atalho. Um app que
quer o modo ligado por padrão define:

```xml
<controls:ClaudeChatView Conversation="{Binding Chat}" FocusView="True" />
```

O que uma dobra mostra:

- **O rótulo:** "3 chamadas de ferramenta" ("1 chamada de ferramenta"), com " · 1 com falha" quando alguma falhou, e "Pensou por 4 s" quando são só
  pensamentos. Uma chamada recusada ou interrompida conta como falha, e a que ficou sem resultado com a sessão ociosa
  também, então um histórico reaberto não pisca.
- **Ao vivo, só enquanto a sessão trabalha:** "Executando Bash…", "Pensando…", "Aguardando permissão…" ou "Aguardando a sua
  resposta…", com a contagem depois, e a bolinha piscando. Um passo que espera permissão mantém a dobra aberta até o pedido
  ser respondido, também quando ele chega depois do fim do turno (um subagente em segundo plano).
- **A lista de tarefas mais recente** (`TodoWrite`) logo depois da dobra da sua sequência.
- **Os subagentes ao vivo** como linhas sob a dobra, aberta ou fechada, na ordem da lista: até 4, ou 3 e "+N agentes a mais"
  com os outros somados. Cada uma traz a descrição e o que faz, depois "1,2k tokens · 3 ferramentas · 1m 5s" com o tempo correndo.

Diferenças da extensão, de propósito: não há a ação "Run in background" (é do host VS Code); não há a cauda de agentes ao
vivo cuja chamada não está em nenhuma dobra; e num histórico reaberto uma chamada sem resultado conta como falha na dobra,
enquanto a linha dela mostra a bolinha cinza.

## Respostas e linha do tempo

Em volta da resposta do Claude, um turno mostra o que a extensão 2.1.310 mostra: "Copiar código" num bloco de código
(sem realce de sintaxe, como na extensão), uma fileira embaixo do turno terminado para copiá-lo e marcar a resposta, um
prompt longo dobrado atrás de "Mostrar mais" (`UserMessageItem.IsTextExpanded`), o prompt do turno na tela fixo no topo
da lista, uma linha de data entre os dias, uma linha de pensamento que conta os tokens, um cartão para a compactação e
uma linha de trabalho com uma estrela e verbos. As palavras de uma resposta podem ser selecionadas com o mouse, por
parágrafos, listas e tabelas, e o Ctrl+C as copia, uma linha por bloco (um bloco de código mantém o "Copiar código"); o
Esc ou um clique fora desfaz a seleção e devolve o teclado à caixa de resposta. Nada a configurar para isso. O que o seu
app pode querer saber:

- **Os polegares e os links dependem do seu app.** A fileira embaixo de um turno só tem "Boa resposta" e "Resposta ruim"
  enquanto o seu app assina o `ChatConversation.FeedbackRequested`, e um link ("Saiba como usamos sua avaliação") só
  enquanto ele assina o `LinkRequested`. A view nunca manda uma avaliação nem abre uma página sozinha:

  ```csharp
  conversation.FeedbackRequested += (_, e) => MandarAvaliacao(e.Item.Uuid, e.Positive, e.Details); // do seu app
  conversation.LinkRequested += (_, e) => AbrirNoNavegador(e.Url);                                // do seu app
  ```

  Os polegares só aparecem embaixo de uma resposta cuja linha trouxe um `uuid` (`AssistantTextItem.Uuid`), e nunca numa
  view somente leitura. O polegar para baixo abre "O que deu errado?", uma camada do `CloseTopLayer()`; aí o `Details` é
  o que a pessoa escreveu. O `Positive` é null quando a pessoa desfaz a avaliação.
- **Propriedades da view** para as configurações da extensão que o seu app lê e repassa: `ScrollToEndOnSend` (true:
  mandar uma mensagem traz a lista de volta ao fim), `PinPrompt` (true: o prompt do turno fica fixado no topo; false:
  ele rola embora com o turno), `EscapeStopsClaude` (true: o Esc na caixa de resposta para o Claude; false: ele segue para o
  seu app), `ShowTimestamps` (true: os horários e as linhas de data),
  `UseCtrlEnterToSend` (false: só Ctrl ou Cmd+Enter envia; veja [A caixa de resposta](#a-caixa-de-resposta)),
  `SpinnerVerbs` e `SpinnerVerbsReplace` (verbos seus para a linha de trabalho, somados aos dela ou sozinhos) e
  `ReduceMotion` (false; o Avalonia 11.0 não sabe perguntar ao sistema, então o seu app a liga quando o usuário quer
  menos movimento).

  ```xml
  <controls:ClaudeChatView Conversation="{Binding Chat}" ShowTimestamps="False" ReduceMotion="True" />
  ```

- **Uma mensagem mandada enquanto o Claude trabalha espera** no fim da lista, em `ChatConversation.QueuedMessages`, e
  não em `Items`, até o claude pegá-la. Escreva todas as mensagens com o `StdinMessages.UserMessage(e)`, que manda o
  `uuid` dela: o claude então avisa quando a pega (`command_lifecycle`). Sem uuid, as mensagens retidas entram na lista
  no próximo pedido à API ou no fim do turno.
- **Itens novos em `Items`:** `MetaLineItem` (uma linha que a conversa diz sobre os próprios comandos, como o que o
  `/copy` fez), `CompactionItem` (onde antes vinha um `NoticeItem` de `NoticeKind.Compacted`), `DividerItem` (o que um
  comando imprimiu numa linha só) e `ExternalMessageItem` (uma mensagem de outro agente, de outra sessão ou de um canal,
  ou o aviso de uma tarefa, onde antes vinha um `UserMessageItem` com a marcação crua). A view tem um modelo para cada
  um; um app com modelos próprios também precisa deles.
- **As duas linhas do advisor.** Quando o Claude chama o advisor (um `server_tool_use` de nome `advisor`), a linha do
  tempo mostra "Advisor" em negrito (`AdvisorCallItem`) e depois o veredito dele (`AdvisorResultItem`), desenhado como
  um pensamento: "O Advisor revisou a conversa", "O Advisor não quis opinar sobre este pedido" ou "Advisor indisponível
  (overloaded)" (`AdvisorResultItem.Outcome`, um `AdvisorOutcome`, e `ErrorCode`). O veredito só abre para o que o
  advisor disse, em Markdown, quando isso veio legível (`CanExpand`); um veredito ocultado, o caso comum, não tem nada a
  abrir, e um indisponível nunca abre. O texto do advisor não faz parte da resposta copiada, e no modo foco as duas
  linhas são passos da dobra delas. Os blocos são `ClaudeCliProtocol.AdvisorUseBlock` e `ClaudeCliProtocol.AdvisorResultBlock`; um app com
  modelos próprios também precisa de modelos para os dois itens.
- **Quem mandou um `ExternalMessageItem`** vem do `origin` da linha: quando há um, a mensagem só vira cartão se esse
  `origin` for o remetente que a mensagem diz (senão, `human` por exemplo, continua texto do usuário); sem nenhum, o
  cartão diz "Remetente não registrado", e uma linha meta sem `origin` fica de fora. Ao vivo, o claude só escreve o
  `origin` nas linhas que repete, e os arquivos de sessão o gravam; por isso, por um relay que não as repete, esses
  cartões só aparecem a partir de um histórico.
- **Linhas de contexto sob um prompt.** O que o IDE mandou junto com um prompt (a saída de um terminal, uma aba do
  navegador, as instruções do navegador, o código selecionado no editor) aparece como linhas sob a mensagem, abertas até o
  conteúdo, e escondidas no modo foco. São o `UserMessageItem.Context`, uma lista de `MessageContext(Kind, Label,
  Content)` com o `Kind` `terminal`, `browser-tab`, `browser-instructions` ou `selection`, preenchida quando um arquivo
  de sessão é lido de volta. Os rótulos ficam na língua em que o item foi montado; os chips da extensão para o arquivo
  aberto e para a seleção não aparecem.
- **Leitores de tela.** As mensagens têm nome ("Você", "Você, na fila", "Claude" e o da ferramenta), um texto escondido
  "Você: ..." vem antes de cada prompt, e uma região viva educada anuncia trabalhando, pronto, compactando, pedidos de
  permissão, perguntas, revisões de plano, erros e cada resposta terminada: no máximo 5 frases esperam, uma é dita a cada
  400 ms, ela faz pausa sob um modal, e uma fila cheia perde a mais antiga. O "Erro: ..." leva a mensagem do próprio
  claude, que é o `TurnCompleted.ErrorMessage`, o `SystemNotice.ErrorMessage` e o `NoticeItem.Message`. O evento vivo dos
  leitores de tela do Win32 no Avalonia 11.0.10 não foi confirmado com um leitor de tela de verdade.
- **O aviso "Modo automático ativado"** aparece numa conversa vazia quando o modo é `auto`, até a pessoa fechá-lo. Guarde
  o `ChatConversation.AutoModeNoticeSeen` entre as sessões e devolva-o; o "Saiba mais" só aparece onde o seu app trata o
  `LinkRequested`.
- **A faixa "Modelo trocado para {modelo}"** aparece acima da caixa de resposta quando as salvaguardas do claude trocam de
  modelo (`system/model_refusal_fallback`, o evento `ClaudeCliProtocol.ModelRefusalFallback`), com "Por quê?" e "Ocultar". Ela é o
  `ChatConversation.LastModelFallback`, e o `DismissModelFallback()` a fecha. Um histórico lido de volta nunca a mostra, e
  ela dá lugar ao aviso do navegador e a um erro do Remote Control.
- **O aviso de mensagem retida de outra sessão** (`system/peer_message_hold`, o evento `ClaudeCliProtocol.PeerMessageHold`,
  mostrado como um `PeerHoldItem`) diz na linha do tempo que o claude retém uma mensagem de outra sessão para você
  revisar, que ainda a retém, que a liberou ou que a descartou, com a causa e, no descarte, o motivo. Depois de um aviso
  que o arquivo de settings de usuário pode mudar, "Abrir o arquivo de settings de usuário" levanta
  `ChatConversation.UserSettingsFileRequested`; o seu app abre o arquivo, e o link só aparece onde ele trata esse evento.
  Um histórico lido de volta nunca o mostra.
- **O aviso de token e chave de API ao mesmo tempo** aparece acima da caixa de resposta, no tom amarelo, quando a resposta do
  `initialize` do claude traz um `auth_conflict` (as origens das duas credenciais, nunca os valores): qual delas ele pode
  não usar, e para manter uma e remover a outra. **O seu app precisa repassar a resposta do `initialize`** (a resposta de
  controle, pelo `AppendLine`) para o aviso aparecer; sem ela nada aparece. É o `ChatConversation.AuthConflict`
  (o `ClaudeCliProtocol.AuthConflictReported` o traz, nulo quando uma resposta não tem); o ✕ o fecha para aquele par de origens
  (`DismissAuthConflict()`), e o `DismissedAuthConflictKey` guarda o par para o seu app manter entre execuções e
  repor. O aviso do navegador, um erro do Remote Control ou a faixa "Modelo trocado" tomam o lugar dele enquanto aparecem.
- **O raio do modo rápido** fica na borda de cima da caixa de resposta enquanto a caixa tem o teclado e o
  `ChatConversation.FastModeState` (o último `fast_mode_state` do `system/init` e de um `result`) é `on` ou `cooldown`; a
  dica diz qual, e nomeia o esforço quando ele é conhecido. Um pedido de acesso à rede do sandbox aparece como "Acesso à
  rede" com o seu host, e o cartão pergunta se permite a conexão com esse host.
- **A linha de trabalho** segue o `ChatConversation.Status` (o que o `system/status` diz: "Compactando...") e o
  `IsRunningStartupHooks` ("Executando os hooks de início...").
- **Onde difere da extensão:** sem realce de sintaxe; as linhas antigas de ferramenta não são podadas (a extensão
  2.1.310 guarda todas); enquanto o Claude trabalha a caixa de resposta diz "Pôr outra mensagem na fila…", sem os
  prompts sugeridos e as dicas de Ctrl+Esc que a extensão mostra ali; e a fileira de ações fica no fim do turno e copia
  o turno inteiro.

## Cores

Todas as cores, as duas fontes, os tamanhos de texto e alguns lugares vêm de recursos chamados `ClaudeChat.*` (as
chaves estão na tabela abaixo). O resto é fixo no tema: os títulos do Markdown (26, 19,5 e 15,2 px), algumas alturas
de linha e os espaçamentos, cantos e alturas medidos da extensão. No [layout de toque](#layout-de-toque) os tamanhos e
os lugares têm os valores do celular. Redefina qualquer chave nos recursos da view:

```xml
<cvc:ClaudeChatView>
  <cvc:ClaudeChatView.Resources>
    <SolidColorBrush x:Key="ClaudeChat.Background" Color="#101010" />
  </cvc:ClaudeChatView.Resources>
</cvc:ClaudeChatView>
```

As cores padrão são as do tema "Dark 2026" do VS Code. Para as do "Dark Modern", junte o dicionário dele aos recursos
da view:

```xml
<cvc:ClaudeChatView>
  <cvc:ClaudeChatView.Resources>
    <ResourceDictionary>
      <ResourceDictionary.MergedDictionaries>
        <ResourceInclude Source="avares://ClaudeVisualChat.Avalonia/Themes/DarkModern.axaml" />
      </ResourceDictionary.MergedDictionaries>
    </ResourceDictionary>
  </cvc:ClaudeChatView.Resources>
</cvc:ClaudeChatView>
```

As chaves, todas com o prefixo `ClaudeChat.`:

| Grupo | Chaves |
| --- | --- |
| Cores do tema (mudam com o tema do VS Code) | `Background`, `Surface`, `Border`, `BorderStrong`, `Foreground`, `ForegroundMuted`, `Accent`, `AccentFill`, `AccentForeground`, `FocusBorder`, `Warning`, `Error`, `Success`, `InputBackground`, `InputBorder`, `InputActiveBorder`, `PermissionActiveBorder`, `InputPlaceholder`, `HoverBackground`, `OptionBorder`, `TimelineLine`, `Dot`, `ToolBackground`, `CodeBackground`, `CodeForeground`, `CodeBlockBackground`, `PillBackground`, `PillHoverBackground`, `DisabledForeground` (a linha de data) |
| Cores próprias da extensão | `DotSucceeded`, `DotFailed`, `DotRejected` (sem uso desde a 0.6.0), `SendBackground`, `SendForeground`, `FocusRing`, `Spinner`, `PlanCommentHighlight`, `SecondaryButtonBackground`, `UltrathinkGradient` e `UltrathinkShine` (a palavra `ultrathink` na caixa de resposta; os valores do claro estão em [A caixa de resposta](#a-caixa-de-resposta)) |
| Sombras da caixa de resposta e das caixas de ferramenta (`BoxShadows`) | `ComposerShadow`, `ComposerFocusShadow`, `ComposerFocusShadowAcceptEdits`, `ComposerFocusShadowPlan`, `ComposerFocusShadowAuto`, `ToolContentFocusShadow` (o foco de uma caixa de ferramenta) |
| Diff | `DiffBackground`, `DiffForeground`, `DiffRemoved`, `DiffAdded`, `DiffRemovedText`, `DiffAddedText`, `DiffHatch`, `DiffGuide`, `DiffCurrentLine`, `DiffSign`, `DiffShadow`, `DiffFade`, `DiffExpandHover`, `DiffExpandPillHoverBorder`, `DiffViewShadow` |
| Fontes | `FontFamily` (`Segoe UI, Segoe WPC, Inter, sans-serif`), `MonoFontFamily` (`Consolas, Courier New, monospace`) |
| Tamanhos | `FontSize`, `LineHeight`, `SmallFontSize`, `SmallLineHeight`, `CodeFontSize`, `EditorFontSize`, `EditorLineHeight`, `PromptFontSize`, `PromptLineHeight`, `PromptCodeFontSize`, `PromptHintFontSize`, `WorkingGlyphFontSize` (a estrela da linha de trabalho), `WorkingRowHeight` |
| Lugares | `ListPadding`, `ComposerMaxWidth`, `ScrollBarGutter`, `PromptDetailMaxHeight` (o comando ou o diff de um pedido de permissão: um mais alto rola; sem limite no desktop por padrão, onde o cartão cabe na view, e 240 no layout de toque), `PromptDetailPeekHeight` (o mesmo enquanto o campo do "Não" do layout de toque está aberto), `PlanCommentsMaxHeight` (a lista de comentários no cartão do plano), `FeedbackFieldHeight` (o campo de "O que deu errado?") |
| Ícones (`StreamGeometry`) | `Icon.ModeDefault`, `Icon.ModeAcceptEdits`, `Icon.ModePlan`, `Icon.ModeAuto`, `Icon.Send`, `Icon.Chevron`, `Icon.ChevronDown`, `Icon.ChevronUp`, `Icon.Add`, `Icon.Slash`, `Icon.Check`, `Icon.Clock`, `Icon.Close`, `Icon.Remove`, `Icon.ArrowLeft`, `Icon.FilePdf`, `Icon.FileText`, `Icon.Table`, `Icon.Copy`, `Icon.Mic`, `Icon.Refresh`, `Icon.Photo`, `Icon.Globe`, `Icon.Remote`, `Icon.External`, `Icon.Bookmark`, `Icon.ThumbUp`, `Icon.ThumbDown` |
| Menus e paleta de comandos | `MenuBackground`, `MenuForeground`, `ListHoverBackground`, `ListActiveBackground`, `ListActiveForeground`, `EffortThumbShadow` |
| Anexos | `AttachmentBackground`, `AttachmentHoverBorder`, `AttachmentRemoveFade`, `ThumbnailHoverBorder`, `PreviewOverlay`, `PreviewShadow` |
| Mapa de agentes e anel de contexto | `ModalOverlay`, `AgentRunning`, `AgentWaiting`, `ContextRingTrack`, `ContextRingFill` |
| Faixas e Remote Control | `BannerBackground`, `BannerForeground`, `BannerTint`, `BannerErrorBackground`, `BannerErrorForeground`, `RemoteControlForeground`, `RemoteControlHoverBackground`, `RemoteControlHoverForeground` |
| Modais `/context` e `/usage` | `ContextColor1` a `ContextColor8` (as cores de gráfico da barra de contexto), `PanelShadow` |
| Aviso do modo automático | `AutoNoticeShadow` (e o ícone `Icon.Bolt`) |
| Layout de toque (veja [Layout de toque](#layout-de-toque)) | `UserBubble`, `SheetBackground`, `SheetGroupBackground`, `SheetHandle`, `SheetOverlay`, `PermissionWarningBorder` |

O `ScrollBarGutter` é o espaço que a lista deixa à direita para uma barra de rolagem desenhada por cima dela, como a do
Fluent. Uma barra com coluna própria, como a do Simple, já tem o seu espaço, e a lista fica com a largura toda. No
desktop a barra da lista fica larga, como a da extensão, onde a do Fluent viraria um fio até o ponteiro passar por cima;
o layout de toque mantém a barra que se esconde. Um estilo acrescentado aos `Styles` da própria vista (depois dos do
componente) em `ScrollViewer#Scroller`, com `AllowAutoHide` em true, traz a barra fina de volta.

## Textos

Os textos vêm do `ChatStrings`: `ChatStrings.English` (o padrão) ou `ChatStrings.PortugueseBrazil`. Ele é um record,
então troque só o que precisar, por cópia:

```csharp
Chat.Strings = ChatStrings.PortugueseBrazil;
Chat.Strings = ChatStrings.PortugueseBrazil with { InputPlaceholder = "Pergunte ao Claude…", TimeFormat = "H:mm" };
```

Os números usam os separadores do próprio record (`ThousandsSeparator` e `DecimalSeparator`), nunca a cultura do
sistema.

## Somente leitura

Defina `IsReadOnly` para mostrar uma conversa sem deixar o usuário agir sobre ela: uma sessão encerrada, uma máquina
fora do ar, um visualizador.

```xml
<controls:ClaudeChatView Conversation="{Binding Chat}" IsReadOnly="True" />
```

A caixa de resposta e o pedido de permissão ficam ocultos, e a view não aceita arquivos soltos; a lista continua sendo
desenhada, rolando e deixando selecionar o texto. Os pedidos pendentes continuam em
`ChatConversation.PendingPermissions` e a caixa de resposta guarda o rascunho, então voltar `IsReadOnly` para `false`
mostra tudo de novo. Os polegares embaixo de uma resposta e o degradê sobre a caixa de resposta também somem; copiar e
marcar uma resposta continuam valendo.

## Layout de toque

![O app de exemplo no layout de toque, tocando uma sessão gravada: uma edição e um arquivo novo. A mensagem do usuário é um balão à direita, a resposta não tem linha do tempo, cada chamada de ferramenta é um bloco, e a caixa de resposta tem a sua barra](docs/screenshot-touch-pt.png)

Defina `Layout` como `ChatLayout.Touch` para montar a view para um dedo no celular, no estilo do app Claude da
Anthropic, em vez do layout da extensão. `Desktop` é o padrão e não muda. Tudo dentro da view segue o `Layout`; cada
parte que muda com ele ganha a pseudoclasse `:touch`.

```xml
<cvc:ClaudeChatView Conversation="{Binding Chat}"
                    Layout="Touch"
                    Dictation="{Binding Dictation}"
                    UsageSheetContent="{Binding Medidores}" />
```

O que muda:

- **A lista.** Texto de 15 px numa linha de 22,5 px e nenhuma linha do tempo: tudo começa na margem. A mensagem do
  usuário é um balão à direita, com no máximo 85 % da largura da lista e sem hora. Uma chamada de ferramenta é um
  bloco com moldura e a bolinha de estado no começo do cabeçalho. Um turno terminado acaba com um botão de copiar (⧉)
  que põe na área de transferência o que o Claude escreveu no turno, no lugar da linha de duração, tokens e custo. O
  chip de agentes fica no fim da lista ("Agentes · 2 rodando") e abre o mapa de agentes.
- **A caixa de resposta.** Uma caixa arredondada com o texto sobre uma barra de alvos de 44 px: **+**, a pílula do
  modelo, o anel de contexto (desde o primeiro token, com o arco na parte usada e não nos degraus da extensão), o
  microfone (veja abaixo) e enviar, ou parar enquanto o Claude trabalha. Enter quebra a linha e Ctrl ou Cmd+Enter envia.
  O placeholder continua "Digite / para ver os comandos". O botão **/**, o chip do Remote Control e o seletor de modo
  não estão na barra: a folha do **+** tem os três. O layout de toque não desenha o relógio do cache. A pílula do modelo
  termina em reticências, o nível primeiro, quando a barra deixa menos espaço do que o nome e o nível pedem. Enviar não
  devolve o teclado à caixa: o teclado da tela subiria sobre a resposta. Um dedo num botão da barra fecha esse teclado
  ao encostar, e a barra desce de baixo dele; o toque vale assim mesmo quando o dedo sai de onde encostou. No Android o
  teclado recebe o texto inteiro da caixa, não a linha em que o cursor está (que é o que a caixa de texto do Avalonia
  11.0 informa), e uma palavra que quebra de linha enquanto é digitada fica com as letras dela.
- **Folhas.** A pílula do modelo, o **+** e o anel de contexto abrem, cada um, uma folha que sobe da base da view. O ✕,
  o Esc ou um toque no véu sobre o resto da view a fecha, e uma página dentro da folha tem uma seta de voltar.
  - *Selecionar modelo*: os modelos, cada um com a sua descrição (o `ChatStrings.ModelDescriptions` traduz as do
    claude) e o atual marcado; para um modelo que aceita effort, uma linha "Esforço" que abre os níveis dele.
  - *Adicionar* (o **+**): "Foto ou arquivo" (o diálogo de arquivos), "Comandos" (a paleta de comandos), "Modo" (os
    modos de permissão), "Navegador" e "Remote Control" com o estado deles e, enquanto o Remote Control está conectado
    e tem um link, "Abrir claude.ai/code", que dispara `RemoteControlLinkRequested`.
  - *Uso* (o anel): a janela de contexto por categoria e, embaixo dela, o que o seu app põe em `UsageSheetContent` ou
    os limites do plano que o claude informou. Ela toma o lugar dos painéis `/context` e `/usage`, que não são
    desenhados neste layout; `ShownPanel` e `CommandInvoked` funcionam como antes, e o ↻ pede os dados de novo.
- **O pedido de permissão** faz uma pergunta curta ("Editar OrderService.cs?", "Rodar este comando?") com o comando ou
  o diff embaixo, e as respostas atravessam o bloco com 48 px. Enquanto um espera, nenhuma folha abre (a que estiver
  aberta fecha quando ele chega) e o teclado não vai para ninguém: uma caixa de resposta que o pegasse de volta depois
  de uma resposta faria subir o teclado da tela.
- **O mapa de agentes.** O subtítulo quebra a linha e fala em toque. Quando a árvore não cabe na largura do mapa (um
  celular em pé), ela desce: o cartão do agente principal em cima e os agentes embaixo dele, todos na largura do mapa, e
  quem foi chamado por outro agente continua 32 px para dentro, embaixo de quem chamou; o mapa rola só para baixo. Onde
  ela cabe (um tablet), é a do desktop. O cabeçalho das tarefas em segundo plano também fala em toque, e as linhas
  delas, embaixo dos agentes, têm a largura das dos agentes.
- **Alvos.** O que o dedo toca tem 44 px no mínimo: os botões da barra, as linhas das folhas e da paleta de comandos, o
  ✕ das faixas, da prévia de imagem e do mapa de agentes, e a seta de voltar dele. Uma linha da paleta roda o comando
  no toque, não no pressionar, então um dedo que rola a lista não roda nada.

### O que o seu app acrescenta à folha de uso

`UsageSheetContent` é o que a folha de uso mostra embaixo da janela de contexto, no lugar dos limites do plano: os
medidores do seu app, por exemplo. Um controle aparece como é; qualquer outro objeto vira um controle pelos modelos de
dados que o seu app tem (os da view, os da janela dela ou os da aplicação), como num `ContentControl`. Só é desenhado
no layout de toque e só enquanto a folha está aberta.

```xml
<cvc:ClaudeChatView Layout="Touch" UsageSheetContent="{Binding Medidores}">
  <cvc:ClaudeChatView.DataTemplates>
    <DataTemplate DataType="vm:Medidores">
      <ProgressBar Value="{Binding PorcentagemDaSessao}" Maximum="100" />
    </DataTemplate>
  </cvc:ClaudeChatView.DataTemplates>
</cvc:ClaudeChatView>
```

### Ditado

O microfone é do seu app: o componente não tem reconhecimento de voz. Entregue à view um `IChatDictation` e a barra do
layout de toque ganha um microfone enquanto o `IsAvailable` dele for verdadeiro. O layout desktop nunca tem um.

```csharp
public interface IChatDictation
{
    bool IsAvailable { get; }                  // por exemplo, o modelo do idioma está no aparelho
    event EventHandler? AvailabilityChanged;   // disparado quando o IsAvailable muda; pode vir de qualquer thread
    Task<string?> ListenAsync(IProgress<string>? partial, CancellationToken stop);
}

Chat.Dictation = new MeuDitado(); // o seu
```

Um toque no microfone pede uma escuta, na thread da UI. A caixa fica travada enquanto ela dura: o que foi ouvido até
agora (`partial`) entra nela na posição do cursor, com um espaço de cada lado das palavras, e o que o `ListenAsync`
devolve é o texto final. Um segundo toque cancela o `stop`: o `ListenAsync` encerra a escuta antes da hora e devolve o
que ouviu (null para nada); não lança exceção. O que foi ouvido nunca é enviado sozinho. O cursor termina depois das
palavras, e o teclado só volta para a caixa se ela o tinha quando o dedo desceu: o componente nunca faz subir o teclado
da tela por conta própria. A escuta é cortada, e o que voltar depois é ignorado, quando outra conversa é mostrada, o
layout muda, a view vira somente leitura ou sai da janela, ou o ditado some ou deixa de estar disponível; as palavras
que já estão na caixa ficam. Um texto posto na caixa durante a escuta (uma mensagem que o seu app devolve com
`UndoSubmit`, um comando da paleta) também fica, e as palavras vão depois dele.

### O botão de voltar

O botão de voltar do celular não chega à view como Esc. Chame `CloseTopLayer()` a partir dele: ele fecha uma camada por
chamada, a de cima primeiro, e devolve se fechou alguma.

```csharp
void OnBackPressed()
{
    if (!Chat.CloseTopLayer()) Voltar(); // o seu: nada da view estava aberto
}
```

As camadas, a de cima primeiro: a prévia de imagem; o Diff View; o "O que deu errado?" de uma avaliação ruim; um menu da
caixa de resposta (os comandos ou os modelos); uma folha (a de uso antes das outras, e uma página dentro de uma folha
volta para a primeira antes de a folha fechar); a caixa de um comentário no plano; a ficha de um agente no mapa de
agentes, que volta para o mapa; o painel que estiver aberto (o mapa de agentes ou os painéis `/context` e `/usage` do
layout desktop); o documento do plano; o painel de bookmarks; e o campo onde o usuário escreve por que recusou um pedido. Um pedido de
permissão não é camada: tem de ser respondido.

### As suas partes embaixo de uma folha

Uma folha escurece a view com o véu dela, e um toque no véu a fecha. O que o seu app desenha fora da view (uma barra no
topo com um botão de voltar e um título, por exemplo) fica aceso, a não ser que o seu app o escureça também. `IsSheetOpen`
é verdadeira enquanto uma folha está na tela (a de modelo, a do **+** ou a de uso); é uma propriedade só de leitura que um
binding acompanha, e ela acompanha todo jeito de uma folha fechar, inclusive os que a view faz sozinha (outra conversa, o
layout de volta a `Desktop`, a view somente leitura, um pedido de permissão). A folha de uso é só informação, então fica
aberta quando a view vira somente leitura, e a `IsSheetOpen` continua verdadeira com ela. `DismissSheet()` faz o que um toque no véu da
folha de cima faz e devolve true, ou devolve false e não fecha nada quando não há folha aberta. A cor do véu é o recurso
`ClaudeChat.SheetOverlay`.

```xml
<Grid RowDefinitions="56,*">
  <local:BarraDoTopo />
  <cvc:ClaudeChatView Name="Chat" Grid.Row="1" Layout="Touch" />
  <!-- sobre a barra do topo, enquanto uma folha escurece a view -->
  <Border Background="{DynamicResource ClaudeChat.SheetOverlay}" Focusable="False"
          IsVisible="{Binding #Chat.IsSheetOpen}" PointerPressed="OnVeuPressionado" />
</Grid>
```

```csharp
void OnVeuPressionado(object? sender, PointerPressedEventArgs e)
{
    e.Handled = true;          // nada embaixo do véu recebe o toque
    Chat.DismissSheet();
}
```

O tema da view define `ClaudeChat.SheetOverlay` dentro da view, então uma parte de fora só acha a chave onde o seu app também
a tem: junte `Themes/DarkModern.axaml` aos recursos do pai das duas (ou defina a chave ali, com a cor que você dá à view).
Diferente do `CloseTopLayer()`, o `DismissSheet()` fecha a folha inteira de qualquer página dela, como o véu, e não mexe em
nenhuma outra camada.

### Cores e tamanhos

As cores do layout de toque são chaves do tema como as outras, também com o prefixo `ClaudeChat.`. `UserBubble` (o balão do usuário),
`SheetBackground`, `SheetGroupBackground` (os blocos de linhas de uma folha e os botões da barra), `SheetHandle` (a alça de
uma folha) e `SheetOverlay` (o véu sobre o resto da view) estão no "Dark 2026" e no "Dark Modern". `PermissionWarningBorder`
(a moldura de um pedido) está só no "Dark 2026": o "Dark Modern" não a define, então ela fica com a cor do "Dark 2026".
Os tamanhos são as mesmas chaves `ClaudeChat.*` do desktop, com os valores do celular, em `Themes/Touch.axaml`; a view
junta esse arquivo aos seus recursos enquanto o `Layout` é `Touch` e o tira quando o layout volta, então o seu app não faz
nada. Uma chave que o seu app redefine nos recursos da view continua valendo:

```xml
<cvc:ClaudeChatView Layout="Touch">
  <cvc:ClaudeChatView.Resources>
    <x:Double x:Key="ClaudeChat.FontSize">16</x:Double>
  </cvc:ClaudeChatView.Resources>
</cvc:ClaudeChatView>
```

O exemplo toca uma gravação numa janela do tamanho de um celular:
`dotnet run --project samples/ClaudeVisualChat.Sample -- --touch` (veja [App de exemplo](#app-de-exemplo)).

## Limitações

- O formato stream-json não é uma API estável e pode mudar entre versões do `claude`. O controle foi feito com o
  `claude` 2.1.286 e ignora o que não conhece; assim, um tipo novo de linha fica de fora em vez de quebrar a view.
- Alguns botões da extensão não estão aqui, porque dependem de recursos do host: na ficha de um agente, a transcrição
  dele e o "Stop agent". O microfone existe no layout de toque, quando o seu app entrega à view o ditado dele (veja
  [Ditado](#ditado)); o layout desktop não tem.
- Fica fora desta versão, como a extensão 2.1.310 os tem: o LaTeX (a extensão o desenha com KaTeX, e esta versão não
  traz dependência nova); o cartão "Session paused" e o do modo automático cobrado, que precisam do
  `request_user_dialog`, recusado pela máquina do host; a sugestão de tornar o modo automático o padrão (precisa do
  `auto_default_nudge`); as sugestões de prompt (precisam do `--prompt-suggestions`, que a máquina não passa); o Code
  Mode (o `claude -p` não o roda); o sufixo "Ultracode" do chip do modelo (precisa do `get_settings`, que a máquina
  corta); e um texto de "Por quê?" para cada categoria da troca de modelo (há um texto genérico). O mapa de agentes não
  tem a linha de cauda para um agente vivo fora de qualquer dobra: o mapa o lista. O CHANGELOG (em inglês) lista o que
  fica de fora em "Waiting".
- Também fica de fora, como a extensão 2.1.330 os tem: o cartão das primeiras sessões e a tela inicial com sugestões
  de tarefa (o `claude` só os entrega à extensão); shells e monitors nas tarefas em segundo plano do mapa de agentes
  (ele lista só os workflows). O anel de foco de alto contraste do cartão de permissão e o Esc
  fora da caixa de mensagem também não foram trazidos.
- Também fica de fora do cartão de pergunta: o `interrupt` que a extensão manda com uma recusa; a volta do cartão ao
  reabrir uma sessão (a linha dele diz que a sessão terminou antes da resposta); o modo estendido do CLI; notas e prévia
  escolhida (`annotations`); a direção da direita para a esquerda; a animação da escolha; e esconder a caixa de mensagem
  com um cartão aberto.

## App de exemplo

O `samples/ClaudeVisualChat.Sample` toca as sessões gravadas de `tests/fixtures` (uma edição, comandos Bash, um
subagente, um erro, um pedido negado, uma interrupção, trocas de modo e de modelo, uma imagem, comandos `/`, uma troca de
effort, um plano aprovado, em modo automático e recusado com retorno, uma mensagem na fila, um hook que bloqueia, e uma pergunta respondida pelas opções, respondida com as palavras da pessoa, recusada, e uma ao lado de uma ferramenta pulada) como
stream ao vivo ou como sessão gravada, em inglês ou em português. O painel da direita mostra cada evento que a view devolve e a linha que o seu app
escreveria no stdin por ele. Mais uma sessão, a `agents`, é inventada no próprio exemplo (`DemoSession.cs`), porque
nenhuma gravação curta a tem: sete agentes (um chamado por outro, três ainda trabalhando), 71 % do contexto em uso e
um arquivo deixado na caixa de resposta. Mandá-lo mostra um envio de mentira, o progresso e a mensagem com a linha
marcadora. Outras duas são inventadas no `TourSession.cs`, para o que nenhuma gravação tem: a `tour` (um plano para
aprovar e comentar, selecionando texto no documento dele, uma compactação, uma mensagem de outra sessão, a faixa "Switched
to", uma resposta com bookmark e o raio do modo rápido na borda de cima da caixa de resposta, quando a caixa tem o teclado)
e a `auto-mode` (uma conversa vazia no modo automático, com o aviso "Auto mode is enabled"). A `live-output`
(`LiveOutputSession.cs`) roda um `npm test` por 8 s: o exemplo trata o `TaskOutputRequested`, o log mostra uma linha
`TaskOutputRequested` por segundo, e a caixa embaixo do comando cresce duas linhas a cada resposta até o resultado
chegar. O log mostra também
`SubmitUndone`, `LinkRequested` e `FeedbackRequested`; o exemplo escuta os dois últimos, então os links e os polegares
aparecem.

```sh
dotnet run --project samples/ClaudeVisualChat.Sample
```

Com `--touch` a janela é a tela de um celular (412×892) com a view sozinha dentro, no layout de toque. A barra e o log
do exemplo não têm lugar ao lado dela; por isso a gravação e o idioma vêm da linha de comando (`--scenario`, `--lang`),
e ela toca quando a janela abre.

```sh
dotnet run --project samples/ClaudeVisualChat.Sample -- --touch
```

Ele também tira os prints desta página sem abrir nada na tela: toca uma gravação até o fim, responde sim a cada
pedido, salva a janela em 1280×800 (412×892 com `--touch`) e sai.

```sh
dotnet run --project samples/ClaudeVisualChat.Sample -- --screenshot docs/screenshot.png --scenario edit
dotnet run --project samples/ClaudeVisualChat.Sample -- --screenshot docs/screenshot-pt.png --scenario edit --lang pt
dotnet run --project samples/ClaudeVisualChat.Sample -- --screenshot docs/screenshot-agents.png --scenario agents
dotnet run --project samples/ClaudeVisualChat.Sample -- --screenshot docs/screenshot-agents-pt.png --scenario agents --lang pt
dotnet run --project samples/ClaudeVisualChat.Sample -- --touch --screenshot docs/screenshot-touch.png --scenario edit
dotnet run --project samples/ClaudeVisualChat.Sample -- --touch --screenshot docs/screenshot-touch-pt.png --scenario edit --lang pt
```

Com `--history`, o print mostra o arquivo de sessão da gravação em vez do stream. O print da `agents` também manda o
arquivo (parado em 42 %) com uma mensagem e abre o mapa de agentes.

## Gravar sessões novas

Desde a 0.12.0 o gravador mora no [claude-cli-protocol](https://github.com/carlosdealmeida/claude-cli-protocol), junto
com o protocolo: o `tools/gravar.py` e os cenários do `tools/cenarios.json` estão lá, e aquele repositório grava todos
os cenários de novo a cada semana. Um cenário novo é gravado lá, e os dois arquivos dele, `<cenário>.stream.ndjson` e
`<cenário>.transcript.jsonl`, são copiados para `tests/fixtures` aqui. As gravações deste repositório são as que os
testes da tela usaram quando foram escritos: elas ficam como estão quando aquele repositório grava de novo.

O `FixturePrivacyTests` procura nos arquivos pastas de usuário que não sejam a do `demo` e, quando você as escreve uma por
linha em `tests/private-words.txt` (que o git ignora), as suas próprias palavras: o seu nome de usuário, a empresa, os
clientes. Essas palavras só são conferidas quando o arquivo existe. Mesmo assim, leia os arquivos antes do commit. Uma
gravação com o resumo de uma compactação traz um texto que o modelo escreve a partir de todo o seu contexto, e esse
contexto inclui as suas próprias instruções para o claude: leia o resumo antes de fazer o commit da gravação.

## Compilar

```sh
dotnet build -c Release
dotnet test
```

Os testes de UI rodam sem tela (headless), com o Skia e as fontes do sistema. Por isso, no Linux, instale uma fonte
antes (por exemplo, `sudo apt-get install fonts-dejavu-core`). Onde faltam a Segoe UI e a Consolas, a view usa as
fontes sans-serif e monospace do sistema.

## Licença

[MIT](LICENSE). Copyright (c) 2026 carlosdealmeida.
