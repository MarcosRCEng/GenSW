# Administração da plataforma GenSW

O gestor do piloto recebe **somente consulta de licenças**. A autorização é global entre as contas do catálogo. Se o escopo aprovado cobrir apenas algumas contas, suspenda a designação até existir controle por conta. A titularidade do host e o papel Admin do ERP não concedem permissões de plataforma.

## Matriz de permissões

| Papel de plataforma | Permissão |
| --- | --- |
| `PlatformOperator` | Apenas sessão pessoal, sem operações sobre contas |
| `PlatformAccountManager` | Consultar licença por ID e localizar por login exato |
| `PlatformLicenseGrant` | Conceder Animais com a permissão de consulta |
| `PlatformLicenseRevoke` | Revogar Animais com a permissão de consulta |
| `PlatformInvitationIssuer` | Emitir convite |
| `PlatformDiagnosticsReader` | Consultar diagnóstico técnico de um vínculo |
| `PlatformPasswordResetIssuer` | Solicitar redefinição para endereço confirmado |
| `PlatformAccountDeactivator` | Iniciar desativação de conta ERP |

Qualquer papel listado permite abrir a sessão de plataforma. Não é preciso somar `PlatformOperator`. Para conceder ou revogar, a consulta é obrigatória porque a resposta do PUT pode revelar o estado da licença, inclusive no conflito. Cada poder adicional exige decisão explícita para aquela ação. A recuperação de funções administrativas fica fora da API.

Use cliente confiável em HTTPS privado. O gestor entra pessoalmente em sessão separada por `POST /api/v1/platform/auth/login`, confere `GET /api/v1/platform/auth/me` e usa as [rotas de licença](account-isolation.md) ou as [operações de suporte](account-enrollment.md) autorizadas. Não há tela administrativa na SPA. O acesso ERP usa outra sessão e o vínculo da própria conta. A redefinição de uma credencial mista alcança as duas audiências. Prefira uma identidade administrativa individual dedicada e um substituto distinto, se aprovado, sem compartilhar senha.

## Preparar a versão

1. Obtenha autorização específica para cada etapa operacional. Mantenha inscrições, envio e provisionamento fechados. Confira host, banco, nome de cluster, revisão e recibo recente do conjunto independente. Preserve a trilha de decisões posterior. Verifique o catálogo antes de migrar.
2. Gere e revise o SQL idempotente de `CatalogDbContext` desde `20261208223105_RetainLicenseAuditAttribution` até `20261217234338_PlatformAdministration`. A migration adiciona a tabela de auditoria e seus índices. Não há migration ERP nesta mudança. Uma base compartilhada requer autorização própria.
3. Prepare primeiro o receptor, verificador e restaurador com suporte ao [manifesto de formato 3](devops-ti-account-backup.md). Só depois atualize o emissor e a lista de migrations esperadas. Valide leitura de `CatalogPlatformAudits` pelo coletor. O comando administrativo precisa consultar a trilha e inserir decisões, administrar identidades e papéis, atualizar o marcador e revogar sessões. Restrinja sua execução ao iniciador protegido. A API não precisa escrever a nova trilha. Não dê ao executor da ferramenta privilégios de DDL ou alteração de eventos anteriores.
4. Reveja todas as atribuições legadas antes da troca de versão. O antigo papel global passa a permitir consulta. Nenhuma migração distribui convites, decisões de licença ou suporte automaticamente. Retire de circulação ferramentas e réplicas anteriores. Uma versão antiga pode voltar a interpretar a consulta como poder global.
5. Teste em ambiente isolado o iniciador de confiança, as duas assinaturas, o acesso pessoal do destinatário, a retirada, a recuperação e o backup. Antes de operar, obtenha do titular a identidade, o ambiente e a ação exatos, os limites do substituto e a custódia independente. O aceite da versão não designa pessoas.

## Executar uma decisão

Use o [procedimento de aprovação e assinatura](platform-approval.md) para todas as ações, inclusive o retorno. Recolha o inventário sob acesso privado de leitura no catálogo confirmado. Compare os UUIDs e o login com a identidade aprovada pelo titular. Verifique o marcador em `CatalogInitialOperator`, as associações efetivas em `CatalogUserRoles` e `CatalogRoles` e a quantidade de linhas `Applied` em `CatalogPlatformAudits`. Confira também atividade, bloqueio e existência de credencial por indicadores, sem exportar valores. Registre os resultados detalhados somente sob custódia privada.

| Ação | Pré-condição e resultado |
| --- | --- |
| `initial` | Sem marcador e sem gestor. Catálogo ERP já povoado é admissível. Cria identidade dedicada ou vincula o sujeito exato já ativo com senha confirmada. O único papel final é consulta. |
| `set` | Responsável atual ativo, com credencial, sem bloqueio e com consulta. Informe o conjunto final completo de papéis de plataforma. Uma lista vazia retira todos do alvo, exceto do responsável. Transferir a responsabilidade exige outra ação. |
| `replace` | Responsável atual disponível. Designa outro sujeito com ao menos consulta e retira todos os poderes de plataforma do anterior na mesma transação. |
| `recover` | Perda de credencial, impedimento do responsável ou marcador mantido sem gestor habilitado após recuperação. Autorize independentemente um sujeito diferente. O titular anterior não precisa entrar ou ceder sua senha. O sucessor confirma a própria identidade e recebe somente o conjunto aprovado. |

O marcador identifica o responsável atual. A transferência registra os dois sujeitos e atualiza o marcador. Em catálogo legado sem marcador e com gestor, use `recover` com `ExpectedMarker` nulo e identifique o gestor a substituir em `PreviousSubjectId`. A consulta dele deve estar comprovada. A operação cria o marcador para o sucessor e retira as atribuições do substituído.

As demais contas e os papéis ERP permanecem intactos. Para reduzir a janela de indisponibilidade, quando o gestor estiver disponível, use primeiro `set` para preparar o sucessor com consulta e confirme o login. Emita nova autorização para a transferência com a versão atual. Não atribua poderes ao suplente sem decisão específica.

## Verificar a alteração e o retorno

- Compare o comprovante com `CatalogPlatformAudits`. A trilha registra solicitação e SHA-256, aprovador, executor, alvo, ação, papéis anteriores e efetivos, horário UTC e resultado. Uma recusa semântica no catálogo confirmado consome o pedido. Pedidos malformados, assinaturas inválidas, ambiente incorreto e expiração são recusados sem escrever no catálogo. Registre a ocorrência no controle externo protegido, sem valores privados.
- O bloqueio administrativo serializa as decisões. A versão conta linhas aplicadas. Uma troca avança duas unidades. Um reenvio idêntico aceito retorna `Replay` sem repetir efeitos. Esse resultado confirma somente o registro histórico. Consulte o estado corrente antes de prosseguir. Mudanças concorrentes ou pedidos divergentes exigem novo inventário e nova autorização.
- Confirme que **todas** as sessões e renovações anteriores de plataforma dos envolvidos recebem 401, inclusive depois de eventual reatribuição. Solicite login pessoal novo ao destinatário e confira somente permissões aprovadas. Para o gestor do piloto, valide a consulta de licença sem alterar direitos reais. Comprove 403 para ações indevidas somente no ensaio sintético. Encerre com `POST /api/v1/platform/auth/logout` e confira a recusa posterior. Verifique a continuidade da sessão, licença e vínculo ERP quando houver.
- Em falha parcial, interrompa a execução. Mudanças de identidade, retirada, invalidação e auditoria são atômicas. Se a resposta for incerta, verifique pedido, estado, marcador e sessões antes de repetir. Em falha de gravação da trilha, a transação é revertida. Para desfazer uma atribuição confirmada use novo `set` ou nova transferência autorizada, sempre respeitando as revogações posteriores. Nunca reative uma sessão antiga.
- Confirme novo recibo independente e íntegro. Em desastre, recupere em destino isolado, confronte a trilha posterior, revise cada par sujeito e papel e recuse pendências de custódia. Um recorte de conta não deve transferir poderes de plataforma. Se o marcador integral estiver sem responsável válido, mantenha a aplicação fechada e use `recover` antes da retomada. Não retorne à versão de poderes globais, não exclua auditoria e não use edição manual do banco.

## Ensaio reproduzível

Use PostgreSQL local descartável, arquivos sintéticos e variáveis de ambiente de teste. Confira a revisão do SQL antes da execução. Para os testes de recuperação com PostgreSQL, configure `GENSW_TEST_POSTGRES_BIN` para o diretório dos binários locais.

```sh
dotnet test tests/GenSW.API.Tests -c Release --filter "FullyQualifiedName~Platform|FullyQualifiedName~AccountEnrollmentApiTests|FullyQualifiedName~AccountIsolationApiTests|FullyQualifiedName~JwtAndCurrentUserTests|FullyQualifiedName~PostgreSqlRefreshConcurrencyTests"
python -B -m unittest discover -s deploy/devops-ti/backup -v
```

Os testes de reconciliação exercitam a etapa de revisão da recuperação. Para homologar uma implantação, valide também o ciclo de captura cifrada, transporte, restauração e retorno em infraestrutura separada.
