# Guia de estudo: scoreLog

Este guia é para você dominar o projeto a ponto de explicá-lo numa entrevista, inclusive em inglês, sem
decorar. Para cada ideia: o que é, por que está aqui, onde está no código e o que perguntariam sobre ela.

Ordem sugerida: leia a seção 1, percorra o código na ordem da seção 3 e depois treine as perguntas da
seção 5 em voz alta.

---

## 1. O projeto em 30 segundos

> "scoreLog is a leaderboard API for my Unity game, in ASP.NET Core and PostgreSQL. The interesting part is
> anti-cheat: the server starts each match on its own clock and gives the game a signed ticket; a score is
> only accepted with that ticket, once, from the player who started the match, and only if it's physically
> possible for how long the match lasted. Every defence has an integration test that performs the attack
> against a real database, and the README has a threat model that is honest about what it can't stop."

Ajuste a ênfase conforme a vaga:

| Vaga | Comece por | Termine com |
| --- | --- | --- |
| **Games** | o problema real: ranking que todo mundo trapaceia; regras de plausibilidade como decisão de game design | o limite: o cliente é autoritativo, a solução de verdade é validar replays ou tornar o servidor autoritativo |
| **Software** | arquitetura, EF Core, migrations, testes de integração com Postgres real, CI com avisos como erro | decisões e trade-offs (SQL à mão no ranking, uma API mínima, `TimeProvider`) |
| **Segurança** | o modelo de ameaças: atacante que controla o cliente, fronteira de confiança no relógio e nas assinaturas | os riscos residuais e como você os mitigaria |

---

## 2. Conceitos que você precisa dominar

### 2.1 JWT (JSON Web Token)

- **O que é:** três partes em Base64URL separadas por ponto: `header.payload.signature`. O payload **não é
  criptografado**, só assinado; qualquer um lê. A assinatura (HMAC-SHA256 aqui) prova que quem emitiu tem a
  chave e que nada foi alterado.
- **Claims usados:** `sub` (id do jogador), `iss` (emissor), `aud` (para quem o token serve), `exp`/`nbf`/`iat`
  (tempo), `jti` (id único do token).
- **Ataques clássicos que os testes cobrem** (`PlayerTests`):
  - `alg: none`: token sem assinatura. Defesa: `ValidAlgorithms = [HS256]` e `RequireSignedTokens`.
  - payload editado mantendo a assinatura antiga → a assinatura não bate.
  - token assinado com outra chave.
  - token expirado.
- **HS256 vs RS256:** HS256 usa uma chave simétrica (quem valida também consegue emitir). Serve porque só
  esta API emite e valida. Com vários serviços validando, RS256/ES256 (chave privada só no emissor, pública
  num JWKS) seria melhor. É uma boa pergunta de entrevista.
- **Onde:** `Security/PlayerTokenIssuer.cs`, `Security/ConfigureJwtBearer.cs`, `Security/JwtOptions.cs`.

### 2.2 O ticket da partida e a "confusão de tokens"

- O ticket também é um JWT, mas com **chave própria**, **audience própria** (`scorelog-match-ticket`) e um
  cabeçalho **`typ` próprio** (`match-ticket+jwt`). São três camadas para que um token de acesso nunca seja
  aceito como ticket (e vice-versa). Esse ataque se chama *token confusion* ou *cross-JWT confusion*.
- O ticket prova que **o servidor iniciou aquela partida para aquele jogador**. Ele **não** garante uso único;
  isso é papel do banco (2.3). Separar "autenticidade" (assinatura) de "estado" (banco) é uma ideia central.
- A aplicação **se recusa a iniciar** se as duas chaves forem iguais (`Program.cs`, `.Validate<IOptions<JwtOptions>>`).
- **Onde:** `Security/MatchTicketService.cs`, `Matches/MatchEndpoints.cs`.

### 2.3 Uso único (anti-replay) e concorrência

O coração do projeto está em `Scores/ScoreEndpoints.cs`:

```csharp
db.Matches
  .Where(m => m.Id == ticket.MatchId && m.PlayerId == ticket.PlayerId && m.Status == MatchStatus.Pending)
  .ExecuteUpdateAsync(...);   // UPDATE ... WHERE status = 'Pending'
```

- **Por que não "ler, checar e depois salvar"?** Porque entre a leitura e a escrita outra requisição pode
  ler o mesmo estado. Isso é uma *race condition* do tipo **TOCTOU** (*time of check to time of use*).
  Com 20 envios simultâneos, vários passariam.
- **Por que o UPDATE condicional resolve:** no PostgreSQL (nível de isolamento padrão *READ COMMITTED*), o
  primeiro UPDATE trava a linha. Os outros esperam e, quando o primeiro faz commit, **reavaliam o WHERE**,
  veem `status = 'Accepted'` e atualizam 0 linhas. Resultado: exatamente um vencedor, e 0 linhas vira 409.
- O teste `Submit_SameTicketConcurrently_ExactlyOneIsAccepted` dispara 20 requisições ao mesmo tempo.
  Durante o desenvolvimento, removi a condição `Status == Pending` para conferir que esse teste e o de
  reenvio realmente falham sem ela (um "teste de mutação" manual).
- O mesmo princípio aparece no cadastro: o nome único é garantido pelo **índice único do banco**, não por um
  "existe? então insere" (`Register_SameNameConcurrently_ExactlyOneSucceeds`).

### 2.4 Relógio do servidor e plausibilidade

- **Fronteira de confiança:** tudo que vem do cliente é falsificável, inclusive "quanto tempo a partida
  durou". Por isso `POST /matches` **não tem corpo**: o início vem do relógio do servidor e fica no banco.
  A duração é `agora − started_at`, os dois do servidor.
- **Regras** (`Scores/ScorePlausibility.cs`): duração mínima, duração máxima, pontos por segundo e teto
  absoluto. Elas ficam em `appsettings.json` porque são **decisões de game design**. Os valores atuais são
  placeholders. Para defini-los de verdade: meça partidas reais e coloque o limite um pouco acima do que os
  melhores jogadores honestos alcançam.
- **Recusa queima o ticket:** sem isso, o trapaceiro faria uma busca binária ("1 milhão? recusado. 500 mil?
  recusado...") até achar o limite. E a resposta 422 é genérica de propósito; o motivo exato fica só no banco
  e no log, para moderação.
- **`TimeProvider`:** em vez de `DateTime.UtcNow` espalhado pelo código, o relógio é injetado. Nos testes
  entra um `FakeTimeProvider`, e "esperar 60 segundos" vira `Clock.Advance(...)`: rápido e determinístico.
  A validação de expiração do JWT também usa esse relógio (`LifetimeValidator`), senão os testes de expiração
  não funcionariam.

### 2.5 Rate limiting

- **Algoritmo:** janela fixa (*fixed window*), da biblioteca nativa `System.Threading.RateLimiting`.
  Alternativas: *sliding window* (sem rajada na virada da janela) e *token bucket* (permite rajadas
  controladas). Saiba explicar a diferença.
- **Três políticas** (`Security/RateLimiting.cs`):
  1. **Por IP, global:** qualquer requisição. O `/health` fica de fora para o orquestrador nunca ser bloqueado.
  2. **Cadastro por IP:** mais restrita, porque criar contas é o que permite contornar o limite por jogador.
  3. **Por jogador:** chaveada no `sub` do JWT. Trocar de IP (VPN, 4G) não zera o contador.
- **IPv6 /64:** um usuário doméstico normalmente recebe um bloco /64 inteiro (2^64 endereços). Contar por
  endereço daria um limite novo a cada endereço. Por isso o código zera os últimos 64 bits.
- **Ordem dos middlewares:** `UseAuthentication` → `UseRateLimiter` → `UseAuthorization`. O limitador
  precisa rodar depois da autenticação para saber quem é o jogador.
- **Limitações que você deve citar:** contadores em memória (cada réplica tem os seus; para escalar, Redis),
  e atrás de proxy reverso é preciso configurar *forwarded headers* confiando **só** no proxy. Confiar
  cegamente em `X-Forwarded-For` deixa qualquer um escolher o próprio IP.

### 2.6 XSS e validação de entrada

- **XSS armazenado:** o atacante salva `<script>` no nome, e esse nome aparece para **todos** que abrem o
  ranking. É mais grave que o refletido.
- **Allowlist vs blocklist/sanitização:** em vez de tentar remover o que é perigoso (sempre esquecemos
  algo), aceitamos só um conjunto pequeno e chato de caracteres e **recusamos** o resto. Isso cobre de
  graça: tags HTML, aspas, quebras de linha, caracteres invisíveis (`​`) e **homóglifos** (o "о"
  cirílico em "Jоhn").
- **A pegadinha do `$` em regex .NET:** `$` casa antes de um `\n` final, então `"Nome\n"` passaria.
  Por isso usei `\z` (fim absoluto). O teste com `"Name\n"` prova isso: troquei `\z` por `$` e o teste falhou.
- **ReDoS:** o tamanho é checado antes da regex, então a entrada da regex tem no máximo 16 caracteres.
- **Defesa em profundidade na página** (mesmo que um nome malicioso entrasse no banco):
  - o JavaScript só usa `textContent`/`createElement`, nunca `innerHTML`;
  - a CSP `default-src 'none'; script-src 'self'` sem `'unsafe-inline'` impede scripts injetados;
  - `nosniff`, `X-Frame-Options: DENY` e `frame-ancestors 'none'` (contra clickjacking).
- **Trade-off assumido:** nomes como "João" são recusados. Suportar Unicode com segurança exigiria detecção
  de caracteres confundíveis (*Unicode confusables*, UTS #39).

### 2.7 EF Core, migrations e o SQL à mão

- **Migrations** (`Data/Migrations`) versionam o esquema junto com o código. O teste `Migrations_MatchTheModel`
  falha se alguém mudar uma entidade e esquecer de gerar a migration.
- **snake_case** (pacote EFCore.NamingConventions) para seguir a convenção do PostgreSQL.
- **Índice parcial** `WHERE status = 'Accepted'`, sob medida para a consulta do ranking.
- **Ranking com `DISTINCT ON`:** o EF Core 10 não traduziu `GroupBy(...).First()` com navegação (deu
  exceção). Escrevi o SQL à mão com `SqlQuery($"...")`. Como o parâmetro é uma `FormattableString`, o
  `{limit}` vira **parâmetro SQL**, não texto concatenado. Saiba explicar por que isso evita SQL injection.

### 2.8 Testes de integração com banco real

- **Por que não o provedor InMemory do EF?** Ele não tem transações, locks, índices únicos de verdade nem
  `DISTINCT ON`. Justamente as defesas principais (uso único, nome único) dependem do comportamento real do
  PostgreSQL.
- **`WebApplicationFactory<Program>`** sobe a API inteira em memória (sem rede), com a configuração trocada
  para os testes (`Infrastructure/ScoreLogApiFactory.cs`).
- **Isolamento:** cada classe de teste cria um banco com nome aleatório, aplica as migrations e o apaga no
  fim. As classes rodam em paralelo sem interferir umas nas outras.
- **IP falso:** o `TestServer` não tem socket, então um `IStartupFilter` registrado **só nos testes** lê o IP
  de um cabeçalho. O código de produção nunca confia nesse cabeçalho.
- **Teste instável que apareceu:** o teste de configuração inválida às vezes falhava sob carga, porque um
  host que não inicia também solta um `ObjectDisposedException` secundário ao desligar. A correção foi testar
  o que importa (uma `OptionsValidationException` está entre os motivos), não o detalhe.

### 2.9 Configuração que falha cedo

`ValidateDataAnnotations()` + `.Validate(...)` + `ValidateOnStart()`: chave curta, chaves iguais, duração mínima
maior que a máxima... a API **não sobe**. É melhor falhar no deploy do que rodar insegura. E a mensagem de
erro nunca mostra o valor da chave (há teste para isso).

### 2.10 Docker e CI

- **Dockerfile multi-stage:** a imagem final só tem o runtime, sem SDK. O `restore` fica numa camada
  separada, para cache. O processo roda como o usuário **não-root** `app` (`USER $APP_UID`).
- **Compose:** as portas ficam presas a `127.0.0.1` (o banco não aparece para a rede local), e os segredos
  têm padrões *dev-only* que se sobrescrevem por `.env`.
- **CI** (`.github/workflows/ci.yml`):
  - build com avisos como erro, `dotnet format` e testes contra um Postgres de serviço;
  - um job que constrói a imagem, sobe o Compose e roda `scripts/smoke-test.sh`.
- **Cadeia de suprimentos:**
  - actions fixadas por **SHA** (uma tag pode ser movida por quem comprometer o repositório da action);
  - `permissions: contents: read`;
  - `persist-credentials: false`;
  - NuGet audit quebrando o build com dependências vulneráveis;
  - Dependabot.

---

## 3. Percurso pelo código (ordem de leitura)

1. `src/ScoreLog.Api/Program.cs`: tudo é registrado aqui; repare na ordem dos middlewares.
2. `Domain/Match.cs` e `Data/ScoreLogDbContext.cs`: o modelo e o índice parcial.
3. `Players/PlayerNameRules.cs` → `Players/PlayerEndpoints.cs`.
4. `Security/MatchTicketService.cs` → `Matches/MatchEndpoints.cs`.
5. `Scores/ScoreEndpoints.cs` (a parte mais importante) → `Scores/ScorePlausibility.cs`.
6. `Leaderboard/LeaderboardEndpoints.cs`.
7. `Security/RateLimiting.cs`, `Security/SecurityHeaders.cs`, `wwwroot/app.js`.
8. Os testes, nesta ordem: `ScoreSubmissionTests`, `ScorePlausibilityTests`, `RateLimitTests`, `PlayerTests`.
   Leia cada nome de teste como uma frase: eles foram escritos para isso.

---

## 4. Como contar a história (formato STAR)

**Situação:** meu jogo na Unity precisava de ranking online, e rankings online são o primeiro alvo de
trapaça: basta interceptar a requisição e mandar 99999999.

**Tarefa:** criar uma API em que cada linha do ranking corresponda a uma partida real, enviada uma única vez,
pelo jogador certo, e fisicamente possível. E provar isso com testes.

**Ação:** modelei as ameaças primeiro (o atacante controla o cliente por inteiro). Depois coloquei a confiança
só no que o servidor controla: relógio, assinaturas e banco. Implementei ticket assinado, uso único com UPDATE
atômico, regras de plausibilidade configuráveis, rate limiting em três níveis e allowlist de nomes com CSP. Para
cada defesa, escrevi um teste que executa o ataque contra PostgreSQL real.

**Resultado:** 77 testes de integração, CI que roda tudo e sobe a stack em Docker, e um README que lista também
o que o sistema **não** impede. Esta última parte costuma impressionar mais do que a lista de defesas.

---

## 5. Perguntas prováveis (e o caminho da resposta)

**"Se o payload do JWT é legível, o que impede o jogador de editar o score dentro do ticket?"**
O score não está no ticket. E qualquer edição invalida a assinatura HMAC; o teste
`Submit_WithTicketPointingToAnotherMatch_Returns403` edita o `mid` e é recusado.

**"Por que assinar o ticket se a partida já está no banco?"**
Defesa em camadas e custo. Um ticket inválido é recusado sem tocar no banco. A assinatura também liga o
ticket a um jogador e tem expiração própria. Mas o uso único precisa do banco, porque uma assinatura não
"lembra" que já foi usada.

**"Como você garante que dois envios simultâneos não contam duas vezes?"**
UPDATE condicional com `WHERE status = 'Pending'`, lock de linha e reavaliação do WHERE em READ COMMITTED
(2.3). Cite o teste com 20 requisições paralelas e a mutação manual.

**"Um jogador pode trapacear mesmo assim?"**
Sim: mandando a pontuação máxima *plausível*. Sem simular o jogo no servidor não dá para saber o que aconteceu
na partida. Próximos passos: enviar os inputs da partida e re-simular no servidor (replay validation), tornar o
servidor autoritativo dos eventos de pontuação, ou detectar outliers estatísticos para moderação. Para jogos
competitivos, um servidor autoritativo de verdade.

**"Por que 422 sem dizer o motivo? Não é ruim para o desenvolvedor?"**
É um trade-off: o motivo ajudaria o trapaceiro a calibrar. O motivo fica no banco e no log, então quem
desenvolve e modera vê tudo, e o cliente não.

**"Por que rate limit por jogador se já existe por IP?"**
Porque IP é barato de trocar (VPN, 4G, IPv6) e o jogador autenticado não. E o limite de cadastro por IP
encarece a criação de jogadores novos para contornar o limite por jogador.

**"E se a API estiver atrás de um load balancer?"**
Todos os clientes chegariam com o IP do balanceador. Configuraria `ForwardedHeadersOptions` com o balanceador
como único proxy confiável. Com várias réplicas, mudaria os contadores para Redis.

**"Por que recusar o nome em vez de escapar o HTML na saída?"**
Faço os dois. Escapar na saída (`textContent`) é a defesa principal contra XSS. A allowlist na entrada protege
contra o que o escape não resolve: impersonação por homóglifos, caracteres invisíveis e quebras de layout. E ela
protege outros clientes que vão exibir o nome (o jogo na Unity, por exemplo), que podem não escapar nada.

**"Por que não usar o InMemory do EF nos testes?"**
Ver 2.8: as defesas dependem de locks, índices únicos e SQL específico do PostgreSQL.

**"O que você faria diferente / próximo passo?"**
- RS256 com JWKS se outros serviços precisarem validar tokens.
- Revogação de token (lista de `jti` ou versão de sessão no jogador).
- Rate limit distribuído (Redis).
- Contas de verdade (login com senha ou provedor de identidade da plataforma).
- Painel de moderação lendo as partidas recusadas.
- O cliente Unity.

---

## 6. Exercícios para fixar

1. Remova `&& m.Status == MatchStatus.Pending` do UPDATE e rode `dotnet test`. Quais testes falham? Por quê?
2. Troque `\z` por `$` em `PlayerNameRules` e veja qual caso de teste quebra.
3. Mude o `MaxPointsPerSecond` em `ScorePlausibilityTests.RulesFactory` e ajuste os casos de borda.
4. Escreva um teste: um jogador com token válido cujo registro foi apagado do banco tenta iniciar partida.
   (Dica: a resposta hoje é 401; ache onde está isso.)
5. Troque a janela fixa por *sliding window* em `RateLimiting.cs` e explique o que muda para um atacante.
6. Desenhe no papel o diagrama de sequência do README sem olhar.

---

## 7. O que foi e o que não foi verificado

Seja honesto sobre isso se perguntarem:

- **Verificado no ambiente de desenvolvimento:**
  - build sem avisos;
  - os 77 testes contra PostgreSQL 16 real;
  - `dotnet format` limpo;
  - os passos do Dockerfile (restore e publish) reproduzidos fora do Docker;
  - o `smoke-test.sh` passando contra a API publicada;
  - a página aberta em navegador headless nos temas claro e escuro, sem erros de CSP no console.
- **Não verificado ali:** o build da imagem Docker e o `docker compose up`, porque o ambiente não acessava
  Docker Hub nem o registro da Microsoft. Isso é verificado pelo CI. Confira a aba *Actions* do repositório.
- **Diferença de versão:** os testes locais rodaram no PostgreSQL 16; o Compose e o CI usam o 17.
