# Isolamento do HiGHS no DEVOPS-TI

A imagem da API inclui Bubblewrap sem setuid. No Docker com AppArmor, instale o perfil
`gensw-api-solver` no host, carregue-o com `apparmor_parser -r -T` e gere o perfil seccomp
amd64 com `python3 prepare-seccomp.py solver-seccomp.json`. O gerador verifica o SHA-256
da [lista de permissões do Moby](https://github.com/moby/profiles/tree/seccomp/v0.3.0/seccomp)
e adiciona as chamadas usadas pelo Bubblewrap para construir o seu namespace.

Para aplicar a política, defina `GENSW_SOLVER_SECCOMP_FILE` com o caminho absoluto do
JSON no host e inclua `solver/compose.yaml` como último arquivo da configuração Compose.
Isso seleciona apenas o serviço `api`. Mantenha o perfil AppArmor em `/etc/apparmor.d`
para carregamento no boot. A API continua como usuário sem privilégios, com
sistema de arquivos base em leitura, capacidades removidas e `no-new-privileges`.

O worker Linux instala um segundo filtro seccomp em todas as suas threads antes
de consumir a solicitação e carregar o HiGHS. Esse filtro impede criar ou entrar
em novos namespaces e alterar os mounts. Na imagem Docker, o worker é publicado
com Native AOT para funcionar sem uma montagem de `/proc` e sem os volumes da API.
O launcher limita o tempo do processo
ao orçamento restante do cálculo, com um watchdog de segurança independente.

No DEVOPS-TI, valide prontidão, imagens autenticadas, isolamento e cancelamento
com dados sintéticos antes da publicação. Para reverter a atualização de runtime,
volte para a imagem e a configuração anteriores da API e confira a SPA, a
prontidão e o Redmine. Nenhuma dessas operações exige migration.
