# Cadastro e licenças na versão apresentável

A página `/conhecer` abre pelo login, pelo cadastro por convite e pelo início do ERP. Os registros fictícios ficam no frontend e podem ser consultados sem conta. A seleção e a estimativa existem durante a visita e não alteram a licença nem o cadastro. O convite segue no fragmento da URL ao alternar entre a demonstração e a tela de cadastro.

## Dados e sequência do cadastro

| Etapa | Informações | Comportamento |
| --- | --- | --- |
| Demonstração | Nenhum dado pessoal | Consultar registros de exemplo, comparar planos e configurar módulos. |
| Conta | Nome completo, e-mail preenchido pelo convite e senha de 15 a 128 caracteres | O e-mail confirma a identidade. O usuário recebe um código de seis dígitos e acompanha o provisionamento. |
| Assinatura futura | Plano, módulos, espaço adicional e, para equipes, assentos | Mostrar a composição do valor antes da confirmação. Manter mudanças contratuais registradas e permitir consulta e cancelamento. |
| Cobrança futura | Identidade de faturamento e dados fiscais exigidos pelo contrato | Coletar quando houver contratação. Usar checkout hospedado para o meio de pagamento e confirmação assíncrona no servidor. |
| Equipe futura | Nome da empresa, responsável pela cobrança e e-mails dos convidados | Atribuir os módulos e as permissões por usuário autorizado, no contexto da empresa ativa. |

## Licenças

| Plano | Espaço de exemplo | Acessos de exemplo | Módulos incluídos de exemplo | Publicidade |
| --- | ---: | --- | ---: | --- |
| Grátis | 250 MB | 3 por dia | 2 | Área fixa demonstrativa no rodapé |
| Individual | 2 GB | 15 por dia | 6 | Sem anúncios |
| Empresarial | 8 GB | Sem limite diário ou de tempo | 6 por usuário | Sem anúncios |

Na simulação, cada assento empresarial custa 70% da configuração Individual equivalente. O armazenamento adicional é compartilhado pela equipe e cobrado à parte. A tela permite simular uma seleção independente em cada assento. O plano Grátis limita a seleção a um conjunto ilustrativo de módulos elegíveis. Os números da tabela e os valores em reais são ilustrativos e ficam no catálogo de demonstração.

Para a liberação, persistir a licença e a revisão do catálogo no servidor, com direitos por conta, empresa e assento. Aplicar a autorização também ao acesso direto por URL e API, e exigir o módulo Animais para emissão e leitura do QR quando a licença estiver ativa. Medir os bytes de dados e anexos que entram na franquia com reserva atômica, considerando escrita concorrente e operações malsucedidas. Definir quando um acesso diário é contado, o fuso da virada e o tratamento da renovação da mesma sessão. Validar alterações de plano e falhas de pagamento sem perder dados nem deixar permissões antigas vigentes. A Evolução #588 concentra esses critérios. A Evolução #589 trata da decisão de isolamento das contas empresariais.

Stripe Checkout permite checkout hospedado para assinaturas e portal de autogestão. O endpoint de eventos deve validar a assinatura, deduplicar eventos, reconciliar o estado contratual e só habilitar cobrança e direitos após confirmação do provedor. O Mercado Pago é uma segunda opção a comparar pelos meios locais e pelo atendimento à cobrança recorrente. [Stripe Checkout](https://stripe.com/br/payments/checkout) · [Eventos de assinatura Stripe](https://docs.stripe.com/billing/subscriptions/webhooks) · [Notificações Mercado Pago](https://www.mercadopago.com.br/developers/pt/docs/checkout-bricks/additional-content/your-integrations/notifications/webhooks)

## Celular e fichas de campo

O QR abre a versão web do GenSW, solicita autenticação quando necessário e é resolvido no servidor na conta e na vinculação em que foi emitido. Mudança da vinculação ou perda das chaves de proteção exige reimpressão. Gerar o código na URL HTTPS que os celulares usarão. Testar primeiro o impresso em tamanho real e no material de identificação. O QR não contém informações do cadastro em texto aberto, mas a ficha impressa contém dados do animal.

Para RFID pecuário, avaliar leitor externo certificado com suporte ao transponder utilizado. O padrão ISO 11784/11785 usa protocolos como FDX-B e HDX a 134,2 kHz. Para o primeiro piloto, um leitor que emule teclado via Bluetooth ou USB pode alimentar busca exata pelo identificador ativo, vinculada à conta. Validar o hardware e o tipo dos brincos antes de oferecer a opção. [ISO 11785](https://www.iso.org/standard/91012.html) · [Leitores e dispositivos certificados pelo ICAR](https://www.icar.org/rfid-devices-currently-certified-for-conformance-with-iso-11784-11785/) · [Ficha técnica de um leitor externo](https://www.allflex.global/wp-content/uploads/2025/07/AllflexLink_Info-Sheet_Datasheet_MSD_2025.pdf)

Na aba de postura, o operador pode tirar uma foto da ficha ou escolher uma imagem JPEG, PNG ou WebP, mantê-la visível no próprio navegador e transcrever o lançamento. A prova de reconhecimento manuscrito, os requisitos do DEVOPS-TI e os custos para VPS estão na [pesquisa de OCR](handwritten-record-sheets.md).

## Interface e integrações autorizadas

A implantação envia `X-Robots-Tag`, e o frontend inclui `robots.txt` e `noindex`. Essas diretivas são respeitadas por rastreadores cooperativos. A proteção dos dados depende da autenticação, da autorização por conta e dos limites de requisições já aplicados no login e na inscrição. Antes da abertura pública, avaliar desafios acessíveis baseados em risco, com validação no servidor, e monitorar abuso de inscrição e credenciais. Um navegador com sessão válida pode apresentar os mesmos sinais visíveis ao servidor que uma pessoa. [RFC 9309](https://www.rfc-editor.org/rfc/rfc9309.html) · [Orientação OWASP](https://cheatsheetseries.owasp.org/cheatsheets/Bot_Management_and_Anti-Automation_Cheat_Sheet.html) · [Validação de Turnstile no servidor](https://developers.cloudflare.com/turnstile/get-started/server-side-validation/)

A Evolução #595 define o canal autorizado dos assistentes. Selecionar provedor e modelo, registrar uma credencial separada do endpoint no servidor, limitar cada ferramenta por escopo e confirmar a escrita de registros. O primeiro cenário previsto é localizar a fêmea, interpretar a postura de 6,6 g e gravar uma vez após revisão.
