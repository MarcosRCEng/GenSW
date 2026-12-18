# Autoinscrição no piloto privado

Use o ingresso HTTPS privado e a mesma origem para SPA e `/api/v1`, conforme o [runbook da #577](devops-ti-mobile.md). A política do ingresso limita quem chega ao cadastro. `Enrollment__Enabled=true` disponibiliza a jornada de inscrição pelo convite.

## Emitir um convite

1. Com autorização para a rodada e uma sessão da plataforma no papel `PlatformInvitationIssuer`, envie `POST /api/v1/platform/accounts/enrollment-invitations` com `email` e, opcionalmente, `validForMinutes` entre 1 e 1440. A resposta contém `path` e `expiresAtUtc`. Sem duração explícita, o link vale 24 horas.
2. Anexe o `path` retornado à origem HTTPS privada do GenSW e entregue o link pelo canal privado aprovado. O link contém o convite protegido pela chave do GenSW no fragmento `#convite=`. O token fica fora da URL enviada ao proxy. Guarde o link apenas no canal de entrega.
3. O convidado abre o link e confere o e-mail preenchido pelo GenSW. Ele informa seu nome, escolhe sua senha e solicita o código. O servidor confere o vínculo entre o convite e o e-mail antes de registrar a inscrição e entregar o código. O código confirma a propriedade da caixa. O login fica disponível após o provisionamento.

A emissão prepara o link, inclusive com a inscrição fechada. O código só é enviado quando o convidado pede a inscrição em uma janela em que ela está habilitada. A confirmação e o reenvio de uma inscrição já iniciada usam o recibo da jornada.

## Código e entrega

O endereço de e-mail verificado é o login da conta. O código de seis dígitos expira em dez minutos. A inscrição admite cinco tentativas inválidas no total, até três reenvios com intervalo de um minuto e dura 24 horas enquanto não for confirmada. O catálogo guarda o HMAC vinculado ao identificador da inscrição e o verificador da senha até a confirmação ou a expiração. A confirmação consome o código na transação que cria a identidade e a reserva. O reenvio invalida o código anterior. Repetir o envio com o mesmo `requestId` e endereço devolve o mesmo recibo. O recibo opaco permite acompanhar a situação e fica na sessão da aba. As respostas de pedido e reenvio são uniformes para inscrições elegíveis, identidades existentes e pedidos limitados.

| Configuração do serviço | Valor ou finalidade |
| --- | --- |
| `Enrollment__Enabled` | Habilita o cadastro e o processamento das reservas confirmadas. O padrão é desabilitado. |
| `Enrollment__CodeKey` | Chave aleatória com pelo menos 32 bytes em Base64, compartilhada pelas instâncias por um provedor externo de segredos. Rotacionar invalida códigos que estavam pendentes. |
| `Enrollment__Delivery__Mode` | `SyntheticPickup` em `Testing` ou `Smtp` fora de `Testing`. |
| `Enrollment__Delivery__PickupDirectory` | Diretório temporário privado, fora do checkout e da raiz web. Só o ensaio tem acesso às mensagens sintéticas. Elimine-as ao encerrar. |
| `Enrollment__Delivery__ExternalDeliveryAuthorized` | Habilite com autorização específica para envio externo. |
| `Enrollment__Delivery__Host`, `Port`, `From`, `User`, `Password` | Relay SMTP autenticado com STARTTLS. Forneça os valores pelo ambiente protegido e limite a saída ao relay aprovado. |

A entrega ocorre após a gravação do digest. Se o relay falhar, a inscrição continua pendente e um reenvio pode emitir outro código. Logs de falha usam apenas o identificador interno. O ambiente sintético grava JSON apenas no diretório de ensaio e dispensa SMTP.

### Configurar a entrega real por e-mail

1. Escolha o serviço que enviará mensagens em nome do GenSW. Peça ao administrador de e-mail a confirmação do servidor SMTP, da porta com STARTTLS, da identidade autorizada para autenticação e do endereço remetente verificado. A configuração do GenSW usa SMTP com atualização para TLS por STARTTLS.
2. Use uma credencial dedicada ao envio e guarde-a na configuração protegida da API. Preencha `Enrollment__Delivery__Host`, `Port`, `From`, `User` e `Password` e use `Mode=Smtp`. Configure `Enrollment__CodeKey` por meio do armazenamento protegido de segredos. Conserve a chave entre reinícios e compartilhe-a apenas entre as instâncias autorizadas.
3. Restrinja a saída ao relay aprovado. Para a primeira rodada, confira a política de destinatários no relay e emita convites apenas para as caixas aprovadas. Depois da autorização de envio real, use `Enrollment__Delivery__ExternalDeliveryAuthorized=true` e abra `Enrollment__Enabled` somente na janela acordada. Verifique STARTTLS, autenticação, remetente e recebimento do código na caixa autorizada.

## Provisionar e verificar

Prepare o catálogo PostgreSQL e seus papéis conforme [Isolamento de contas](account-isolation.md). Gere o SQL idempotente dos dois contextos. Revise o SQL, a identidade e o histórico EF do catálogo antes de aplicar. Para o ERP gere desde a versão inicial, revise as sementes e configure a revisão exata. O provisionador calcula SHA-256 sobre o SQL EF em UTF-8 sem BOM com finais de linha LF. Em cada base nova ele confere o cluster, a identidade da base e o histórico antes da primeira aplicação ou retomada.

| Configuração do serviço | Valor ou finalidade |
| --- | --- |
| `EnrollmentProvisioning__ProvisionerConnection` | Conexão a um banco administrativo de um cluster exclusivo para provisionamento. Papel dedicado com `LOGIN CREATEDB CREATEROLE NOINHERIT` e sem superusuário, replicação ou bypass de RLS. Use PostgreSQL 16 ou superior. |
| `EnrollmentProvisioning__ExpectedClusterName` | Valor explícito e exclusivo de `cluster_name` no PostgreSQL preparado. |
| `EnrollmentProvisioning__MigrationTarget`, `MigrationSqlSha256` | Identificador da última migration ERP da revisão e hash do SQL aprovado. Gere de novo para cada revisão a provisionar. |
| `EnrollmentProvisioning__SecretRoot` | Raiz privada de credenciais cifradas, fora das imagens e do checkout. Permita leitura e escrita ao serviço e aplique ACL restrita no Windows ou permissão `0700` em Unix. |
| `EnrollmentProvisioning__VolumeRoot` | Pai efetivo dos volumes gerenciados, fora da raiz web e dos segredos. Monte em leitura e escrita e conceda acesso restrito à identidade da API. |
| `DataProtection__KeyRingDirectory` | Anel de chaves persistente e compartilhado da aplicação, com acesso restrito. As credenciais provisionadas dependem das chaves históricas desse anel. |

Revogue `CONNECT` de `PUBLIC` nas bases que aceitam conexão, incluindo as administrativas e os templates aplicáveis, no cluster dedicado. Conceda acesso explicitamente a cada papel. O papel de catálogo só precisa do catálogo. Use um papel de migração e propriedade, um papel restrito de runtime e um papel independente para a barreira por base. Exija autenticação SCRAM, configure TLS conforme o ambiente e mantenha desabilitada a gravação de parâmetros SQL do provisionador, inclusive em erros. Em Compose, injete a configuração pelo arquivo privado da API e acrescente os dois mounts privados, com as permissões da identidade do contêiner. Conserve a rede do PostgreSQL interna.

As referências são geradas pelo servidor. O vínculo fica reservado até a confirmação, a aplicação das migrations, a preparação da projeção local com papel ERP `Admin`, a conferência do acesso dos papéis e dos marcadores do banco e do volume. As sementes são as referências das migrations e a projeção inicial do titular. As imagens ficam diretamente no volume individual. A API só publica pelo `AccountLifecycle.ActivateAsync` após conferir a prontidão. Login e renovação usam o vínculo verificado pela #581.

Após falha, consulte a fase e a próxima tentativa no catálogo. O trabalhador serializa por reserva e repete as etapas, com intervalo crescente de cinco segundos a cinco minutos. Corrija a causa da fase registrada e acompanhe a próxima tentativa. Preserve conta, vínculo, marcadores e credenciais durante a recuperação. Ao suspender novas inscrições, mantenha a configuração dos destinos gerenciados para contas ativas e considere o processamento das reservas em curso.

## Administração de plataforma

Consulte a [administração da plataforma](platform-administration.md) antes de atribuir ou retirar papéis. O gestor do piloto com apenas `PlatformAccountManager` pode consultar licenças. A emissão de convites e cada operação de suporte exigem permissões independentes.

- O operador com `PlatformPasswordResetIssuer` solicita a redefinição em `POST /api/v1/platform/accounts/{id}/password-reset`. O serviço só envia o código ao endereço verificado existente no catálogo. A resposta uniforme 202 não confirma a entrega.
- O destinatário conclui em `POST /api/v1/auth/password-reset/{grantId}/complete` com `code` e `password`. O código aleatório de uso único expira em 15 minutos e uma nova emissão substitui a anterior. A alteração de senha, o consumo e a revogação transacional das sessões usam `CatalogCredentialRevocation.LockAndRevokeSessionsAsync`.
- A desativação da conta ERP exige `PlatformAccountDeactivator` e usa `POST /api/v1/platform/accounts/{id}/deactivate`. Um 202 sinaliza que o acesso já foi bloqueado centralmente e a barreira precisa retomar. Repita a operação após recuperar o destino. O 200 confirma a desativação. O banco, o volume e os papéis de plataforma permanecem preservados.

## Continuidade

- **#583.** Reexecute duas autoinscrições no ingresso sintético Linux. Compare IDs, histórico e marcadores, prove a negação de conexão cruzada e as permissões do runtime e da barreira. Exercite login, refresh, reset, desativação, imagens autenticadas, jobs e locks de volume no host de ensaio. O ensaio inicial pode usar `AccountEnrollmentApiTests`, com os hashes dos SQL revisados em `GENSW_582_CATALOG_SQL_SHA256` e `GENSW_582_ERP_SQL_SHA256`. Para o ensaio no navegador, defina também `GENSW_582_BROWSER_API_DLL` e `GENSW_582_BROWSER_MANIFEST`. Inicie o Chrome com a SPA no proxy HTTPS local, abra o caminho de convite indicado em `invitationPaths` para cada caixa sintética e crie o diretório de volume indicado após verificar as recusas de login. Escreva o arquivo `<manifesto>.done` após concluir ambas as jornadas. O teste confere as duas publicações após esse sinal.
- **#578.** Capture o catálogo e as reservas pendentes, bancos e volumes com pares de marcadores verificados. Use credencial de backup própria e custódia cifrada para as credenciais gerenciadas e o anel de chaves. No ensaio de recuperação, prepare primeiro o catálogo isolado, credenciais e chaves, depois os bancos e seus volumes. Confirme o histórico EF, os marcadores, o ator e a geração antes de permitir a resolução do vínculo. Exercite restauração de uma conta e retomada de uma reserva parcial com as demais contas disponíveis. Documente horários, verificações, RPO, RTO e o procedimento de alerta.
