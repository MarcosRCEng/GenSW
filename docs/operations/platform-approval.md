# Aprovação de papéis da plataforma

Use `platform-apply` em terminal administrativo controlado, após autorização expressa para o ambiente, a identidade e a ação. A API não recebe pedidos de alteração de papéis. A invocação sem comando e as antigas variáveis `InitialAdminBootstrap__*` não concedem acesso. Os comandos `legacy-reserve`, `legacy-verify` e `legacy-publish` seguem o [procedimento de adoção](devops-ti-legacy-adoption.md).

## Custódia e confiança

Aprovador e executor são pessoas diferentes com UUIDs e chaves RSA independentes. Nenhuma delas pode ser a pessoa que recebe ou perde os poderes. Confira essa separação no cadastro de custódia, inclusive se uma pessoa tiver mais de uma identidade. O programa compara UUIDs e chaves, sem identificar a pessoa física por trás de cada cadastro.

Cada signatário mantém sua chave privada cifrada sob custódia própria, fora do servidor. Habilite somente a chave pública previamente conferida por canal independente. Para rotações e perdas, bloqueie a execução, atualize a associação aprovada de UUID e chave pública na configuração protegida e emita novos pedidos. Descarte pedidos assinados com a chave substituída.

O administrador do ambiente deve fixar o executável, a conexão com o catálogo e as âncoras de confiança em um iniciador protegido. Restrinja a identidade de serviço e os arquivos ao mínimo necessário. Impeça que o remetente do pedido, os signatários ou o destinatário troquem o binário, os IDs confiáveis, as chaves públicas, os caminhos ou as variáveis do processo. **Quem pode alterar o ambiente do processo e acessar o catálogo pode substituir a política de confiança.** Sem essa separação, suspenda a operação.

O iniciador injeta somente as configurações necessárias. Todos os arquivos usam caminhos absolutos. Separe os arquivos de confiança dos três arquivos recebidos por solicitação.

| Variável | Conteúdo |
| --- | --- |
| `ConnectionStrings__GenSWCatalog` | Conexão administrativa privada com o catálogo aprovado. Valide a identidade do servidor por canal confiável. |
| `PlatformApproval__ApproverId`, `PlatformApproval__ExecutorId` | UUIDs fixos dos signatários em formato com hífens. |
| `PlatformApproval__ApproverPublicKeyFile`, `PlatformApproval__ExecutorPublicKeyFile` | Um PEM público por arquivo, formato SPKI com rótulo `PUBLIC KEY`, RSA de 2048 a 8192 bits, até 4096 bytes. |
| `PlatformApproval__RequestFile` | Pedido JSON em UTF-8 sem BOM, até 16 KiB. |
| `PlatformApproval__ApproverSignatureFile`, `PlatformApproval__ExecutorSignatureFile` | Assinaturas destacadas binárias correspondentes, até 1024 bytes cada. |

## Preparar o pedido

Confirme o destinatário, a necessidade de cada papel, o ambiente e o plano de retirada. Verifique o recibo e a integridade do [backup independente](devops-ti-account-backup.md), a revisão implantada e o histórico de migrations do catálogo antes de prosseguir. Reserve um UUID novo para cada solicitação. Para criação, reserve também o UUID do novo sujeito. Prefira identidade dedicada, sem vínculo ERP.

Exemplo sintético de primeira designação, com horários ilustrativos e concessão limitada à consulta de licenças.

```json
{
  "RequestId": "10000000-0000-4000-8000-000000000001",
  "ApproverId": "10000000-0000-4000-8000-000000000002",
  "ExecutorId": "10000000-0000-4000-8000-000000000003",
  "IssuedAtUtc": "2026-01-01T12:00:00Z",
  "ExpiresAtUtc": "2026-01-01T12:10:00Z",
  "Cluster": "synthetic",
  "Database": "catalog_test",
  "ExpectedVersion": 0,
  "ExpectedMarker": null,
  "Action": "initial",
  "SubjectId": "10000000-0000-4000-8000-000000000004",
  "UserName": "test.reader",
  "Create": true,
  "ExpectedRoles": [],
  "Roles": ["PlatformAccountManager"],
  "PreviousSubjectId": null,
  "PreviousRoles": []
}
```

Todos os campos são obrigatórios, inclusive listas vazias e valores nulos. Respeite as maiúsculas e minúsculas. Campos repetidos, extras, comentários e papéis desconhecidos ou repetidos invalidam o pedido. A janela em UTC começa em `IssuedAtUtc` e termina antes de `ExpiresAtUtc`, com duração máxima de 15 minutos. Use `Z` ou `+00:00`. Confira os relógios antes das assinaturas.

- `Cluster` e `Database` devem coincidir com `cluster_name` e o banco efetivo do PostgreSQL.
- `ExpectedVersion` conta as linhas `Applied` de `CatalogPlatformAudits`. Uma substituição registra dois sujeitos. `ExpectedMarker` contém o UUID atual de `CatalogInitialOperator.SubjectId` ou `null` se o marcador estiver ausente.
- `SubjectId` e `UserName` identificam o destinatário exato. Use `Create: true` somente para um sujeito novo. `ExpectedRoles` descreve os papéis de plataforma atuais e `Roles` contém o conjunto final completo.
- `initial` estabelece o primeiro responsável com apenas `PlatformAccountManager`. Exige ausência do marcador e de concessões desse papel. `set` define o conjunto exato, inclusive `[]` para a retirada integral de quem não é o responsável atual.
- `replace` transfere a responsabilidade. `recover` permite a transferência mesmo se o responsável anterior estiver inativo ou sem consulta. Nessas ações, informe o UUID do responsável atual em `PreviousSubjectId` e seus papéis atuais em `PreviousRoles`. Ele perde todos os poderes de plataforma e o novo responsável deve ter ao menos consulta. Se existir gestor legado sem marcador, use `recover` indicando o gestor a substituir e `ExpectedMarker` nulo. Em `initial` e `set` use `null` e `[]` nos campos do substituído.

`PlatformOperator` admite a sessão de plataforma. `PlatformAccountManager` permite consultar licenças. `PlatformLicenseGrant` e `PlatformLicenseRevoke` exigem também o papel de consulta. Convites, diagnóstico, início de redefinição de senha e desativação exigem respectivamente `PlatformInvitationIssuer`, `PlatformDiagnosticsReader`, `PlatformPasswordResetIssuer` e `PlatformAccountDeactivator`. Justifique cada poder adicional separadamente.

## Assinar fora do servidor

Cada signatário verifica a mesma cópia final do pedido contra a autorização e o inventário atual. Execute o comando abaixo em cada estação independente. As variáveis de shell indicam caminhos dos arquivos. Use uma saída distinta para cada signatário. Deixe o OpenSSL solicitar a frase de proteção localmente.

```sh
openssl dgst -sha256 -sign "$CHAVE_PRIVADA" \
  -sigopt rsa_padding_mode:pss -sigopt rsa_pss_saltlen:32 \
  -sigopt rsa_mgf1_md:sha256 -out "$ASSINATURA" pedido.json
```

Para conferir cada assinatura com a chave pública previamente cadastrada, use o mesmo arquivo de entrada.

```sh
openssl dgst -sha256 -verify "$CHAVE_PUBLICA" \
  -sigopt rsa_padding_mode:pss -sigopt rsa_pss_saltlen:32 \
  -sigopt rsa_mgf1_md:sha256 -signature "$ASSINATURA" pedido.json
```

Transfira por canal privado apenas o pedido e as duas assinaturas binárias. Preserve todos os bytes, inclusive as quebras de linha. Uma alteração exige duas novas assinaturas. Mantenha chaves privadas, senhas, pedidos, assinaturas e configuração fora do repositório, de chamados e de logs.

## Aplicar e conferir

O iniciador protegido deve executar o comando exato em terminal interativo privado sem redirecionamento, gravação de teclas ou transcrição.

```sh
dotnet GenSW.AdminBootstrap.dll platform-apply
```

1. O executor informa, sem eco, os UUIDs da solicitação e do executor, o cluster, o banco, a ação, o UUID e o login do destinatário e, quando aplicável, o UUID do substituído. Use UUIDs com hífens e os textos exatos aprovados. Esc cancela.
2. Na criação, na ampliação de poderes e nas ações `initial`, `replace` e `recover`, entregue o terminal ao destinatário para que digite pessoalmente sua senha sem eco. A criação exige confirmação da nova senha de 15 a 1024 caracteres. A retirada simples por `set` dispensa a senha.
3. Confira o resultado e a auditoria privada. `Applied` indica alteração efetivada, `Unchanged` indica conjunto já satisfeito e `Replay` identifica repetição de solicitação já aceita com o mesmo SHA-256. Esses resultados retornam código 0. Comando inválido retorna 1, recusa retorna 2 e falha retorna 3. Recusas anteriores à transação podem não produzir registro no catálogo. Em caso de falha, confira o estado e a auditoria antes de repetir. Para corrigir dados ou divergência de versão, prepare outro pedido com nova revisão do estado e duas assinaturas.
4. Confira as linhas por sujeito, horário UTC, aprovador, executor, hash do pedido, ação, papéis antes e depois e resultado. As mudanças efetivas revogam as sessões de plataforma dos afetados. Valide a recusa das sessões antigas e solicite ao destinatário novo login pessoal em sessão separada. Confira os poderes mínimos e a saída, preservando a conta ERP e as licenças reais.
5. Verifique uma nova cópia independente e seu recibo. Para desfazer uma concessão, autorize outra operação sobre o estado atual. Transfira a responsabilidade antes de retirar a consulta do titular do marcador. Preserve a auditoria e as revogações posteriores ao backup durante qualquer recuperação.
