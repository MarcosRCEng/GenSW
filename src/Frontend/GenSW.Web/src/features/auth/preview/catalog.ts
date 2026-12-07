export const previewPlans = [
  {
    id: 'gratis', name: 'Grátis', caption: 'Para começar com o essencial',
    storageMb: 250, includedModules: 2, sessionsPerDay: 3, ads: true,
  },
  {
    id: 'individual', name: 'Individual', caption: 'Para organizar sua operação',
    storageMb: 2048, includedModules: 6, sessionsPerDay: 15, ads: false,
  },
  {
    id: 'empresarial', name: 'Empresarial', caption: 'Para equipes com acessos por usuário',
    storageMb: 8192, includedModules: 6, sessionsPerDay: null, ads: false,
  },
] as const

export type PreviewPlan = (typeof previewPlans)[number]

export const freePreviewModuleIds: readonly string[] = ['pessoas', 'taxonomia', 'animais', 'propriedades', 'estoque']

export const individualMonthlyCents = 5900
export const teamDiscountPercent = 30
export const additionalModuleCents = 600
export const additionalStorageCents = 900
export const additionalStorageMb = 1024

export function previewSeatCents(plan: PreviewPlan, extraModules = 0) {
  if (plan.id === 'gratis') return 0
  const individualCents = individualMonthlyCents + extraModules * additionalModuleCents
  return plan.id === 'empresarial'
    ? Math.round(individualCents * (100 - teamDiscountPercent) / 100)
    : individualCents
}

const currency = new Intl.NumberFormat('pt-BR', { style: 'currency', currency: 'BRL' })
export function formatPreviewPrice(cents: number) {
  return currency.format(cents / 100)
}

export function formatPreviewStorage(mb: number) {
  return mb >= 1024 && mb % 1024 === 0 ? `${mb / 1024} GB` : `${mb} MB`
}

type DemoRecord = { code: string; title: string; status: string; fields: Record<string, string> }

// These cases are fictional and are never sent to the ERP API.
export const demoRecords: Readonly<Partial<Record<string, readonly DemoRecord[]>>> = {
  pessoas: [
    { code: 'DEMO-P01', title: 'Associação Campo das Nuvens', status: 'Ativo', fields: { Tipo: 'Pessoa jurídica', Vínculo: 'Fornecedor demonstrativo', Município: 'Município fictício' } },
  ],
  taxonomia: [
    { code: 'DEMO-T01', title: 'Codorna japonesa', status: 'Ativo', fields: { Espécie: 'Coturnix japonica', Variedade: 'Marrom', Uso: 'Produção de ovos' } },
  ],
  animais: [
    { code: 'DEMO-A01', title: 'Aurora', status: 'Ativo', fields: { Espécie: 'Codorna japonesa', Sexo: 'Fêmea', Localização: 'Viveiro 02', 'Última pesagem': '154 g' } },
    { code: 'DEMO-A02', title: 'Bento', status: 'Ativo', fields: { Espécie: 'Codorna japonesa', Sexo: 'Macho', Localização: 'Viveiro 01', 'Última pesagem': '135 g' } },
  ],
  produtos: [
    { code: 'DEMO-I01', title: 'Milho moído', status: 'Ativo', fields: { Tipo: 'Insumo', 'Unidade base': 'kg', Categoria: 'Grãos' } },
  ],
  propriedades: [
    { code: 'DEMO-L01', title: 'Sítio Campo das Nuvens', status: 'Ativo', fields: { Tipo: 'Unidade produtiva', Instalação: 'Viveiro 02', Ocupação: '2 animais de exemplo' } },
  ],
  reproducao: [
    { code: 'DEMO-R01', title: 'Cruzamento Aurora × Bento', status: 'Em acompanhamento', fields: { Matriz: 'Aurora', Reprodutor: 'Bento', 'Tipo de ciclo': 'Incubação' } },
  ],
  transformacoes: [
    { code: 'DEMO-O01', title: 'Ordem de mistura de ração', status: 'Planejada', fields: { Receita: 'Ração experimental', Quantidade: '12 kg', Versão: '1' } },
  ],
  'producao-animal': [
    { code: 'DEMO-E01', title: 'Postura de Aurora', status: 'Registrado', fields: { Animal: 'Aurora', Quantidade: '1 ovo', Peso: '6,6 g', Origem: 'Viveiro 02' } },
  ],
  estoque: [
    { code: 'DEMO-S01', title: 'Lote de milho moído', status: 'Disponível', fields: { Local: 'Depósito principal', Saldo: '24 kg', Unidade: 'kg' } },
  ],
  financeiro: [
    { code: 'DEMO-F01', title: 'Compra de milho moído', status: 'Pago', fields: { Tipo: 'Saída', Valor: 'R$ 78,00', Categoria: 'Alimentação' } },
  ],
}
