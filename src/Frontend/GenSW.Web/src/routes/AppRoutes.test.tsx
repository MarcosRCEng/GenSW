import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import { vi } from 'vitest'
import {
  bootstrapSession,
  login as loginSession,
  logout as logoutSession,
  subscribeToSessionInvalidation,
} from '../features/auth/services/authService'
import type { CurrentUser } from '../features/auth/types/auth'
import { AuthProvider } from '../features/auth/providers/AuthProvider'
import { createRaca, getRacaById, listRacas, setRacaAtivo, updateRaca } from '../features/breeds/services/breedsService'
import type { Raca } from '../features/breeds/types/breeds'
import { createAnimal, getAnimalById, listAnimals, setAnimalAtivo, updateAnimal } from '../features/animals/services/animalsService'
import type { Animal } from '../features/animals/types/animals'
import {
  createPessoa,
  getPessoaById,
  listPessoas,
  setPessoaAtivo,
  updatePessoa,
} from '../features/people/services/peopleService'
import { TipoPessoa, type Pessoa } from '../features/people/types/people'
import { createEspecie, getEspecieById, listEspecies, setEspecieAtivo, updateEspecie } from '../features/species/services/speciesService'
import type { Especie } from '../features/species/types/species'
import { createVariedade, getVariedadeById, listVariedades, setVariedadeAtivo, updateVariedade } from '../features/varieties/services/varietiesService'
import type { Variedade } from '../features/varieties/types/varieties'
import { httpRequest } from '../shared/http/httpClient'
import { reportLicenseAccessDenied } from '../shared/http/licenseAccess'
import { AppRoutes } from './AppRoutes'

vi.mock('../shared/http/httpClient', () => ({ httpRequest: vi.fn() }))

vi.mock('../features/auth/services/enrollmentService', () => ({ getEnrollmentAvailability: () => Promise.resolve(false) }))

vi.mock('../features/auth/services/authService', () => ({
  bootstrapSession: vi.fn(),
  login: vi.fn(),
  logout: vi.fn(),
  subscribeToSessionInvalidation: vi.fn(),
}))

vi.mock('../features/people/services/peopleService', () => ({
  createPessoa: vi.fn(),
  getPessoaById: vi.fn(),
  listPessoas: vi.fn(),
  setPessoaAtivo: vi.fn(),
  updatePessoa: vi.fn(),
}))

vi.mock('../features/species/services/speciesService', () => ({
  createEspecie: vi.fn(), getEspecieById: vi.fn(), listEspecies: vi.fn(), setEspecieAtivo: vi.fn(), updateEspecie: vi.fn(),
}))

vi.mock('../features/breeds/services/breedsService', () => ({
  createRaca: vi.fn(), getRacaById: vi.fn(), listRacas: vi.fn(), setRacaAtivo: vi.fn(), updateRaca: vi.fn(),
}))

vi.mock('../features/animals/services/animalsService', () => ({
  createAnimal: vi.fn(), getAnimalById: vi.fn(), listAnimals: vi.fn(), setAnimalAtivo: vi.fn(), updateAnimal: vi.fn(),
}))

vi.mock('../features/varieties/services/varietiesService', () => ({
  createVariedade: vi.fn(), getVariedadeById: vi.fn(), listVariedades: vi.fn(), setVariedadeAtivo: vi.fn(), updateVariedade: vi.fn(),
}))

const currentUser: CurrentUser = {
  userId: 'b7f14f7b-a8ff-499e-885f-a62c693de76c',
  subjectId: 'b7f14f7b-a8ff-499e-885f-a62c693de76c',
  erpActorId: 'b7f14f7b-a8ff-499e-885f-a62c693de76c',
  pessoaId: '8a11a958-982d-49f4-8ba9-cbe5db840cd4',
  nome: 'Marina Silva',
  userName: 'marina',
  roles: [],
}

const activePerson: Pessoa = {
  id: 'person-1',
  tipoPessoa: TipoPessoa.Fisica,
  nome: 'Marina Silva',
  nomeFantasia: null,
  ativo: true,
  createdAtUtc: '2026-08-20T12:00:00Z',
  updatedAtUtc: '2026-08-20T12:00:00Z',
}

const activeSpecies: Especie = {
  id: 'species-1', nomeComum: 'Cão doméstico', nomeCientifico: 'Canis familiaris', ativo: true,
  createdAtUtc: '2026-08-31T12:00:00Z', updatedAtUtc: '2026-08-31T12:00:00Z',
}

const activeBreed: Raca = {
  id: 'breed-1', especieId: activeSpecies.id, nome: 'Pastor Alemão', ativo: true,
  createdAtUtc: '2026-09-01T12:00:00Z', updatedAtUtc: '2026-09-01T12:00:00Z',
  especie: { id: activeSpecies.id, nomeComum: activeSpecies.nomeComum, ativo: true },
}

const activeVariety: Variedade = {
  id: 'variety-1', especieId: activeSpecies.id, nome: 'Variedade padrão', ativo: true,
  createdAtUtc: '2026-09-01T12:00:00Z', updatedAtUtc: '2026-09-01T12:00:00Z',
  especie: { id: activeSpecies.id, nomeComum: activeSpecies.nomeComum, ativo: true },
}

const activeAnimal: Animal = {
  id: 'animal-1', codigoInterno: 'AN-000001', nome: 'Bela', especieId: activeSpecies.id, racaId: activeBreed.id, variedadeId: activeVariety.id,
  sexo: 2, dataNascimento: null, escopo: 1, ativo: true, createdAtUtc: '2026-09-08T12:00:00Z', updatedAtUtc: '2026-09-08T12:00:00Z',
  especie: { id: activeSpecies.id, nomeComum: activeSpecies.nomeComum, ativo: true }, raca: { id: activeBreed.id, nome: activeBreed.nome, ativo: true }, variedade: { id: activeVariety.id, nome: activeVariety.nome, ativo: true },
}

function renderApplication(initialPath: string) {
  return render(
    <MemoryRouter initialEntries={[initialPath]}>
      <AuthProvider>
        <AppRoutes />
      </AuthProvider>
    </MemoryRouter>,
  )
}

describe('AppRoutes', () => {
  beforeEach(() => {
    vi.mocked(loginSession).mockResolvedValue(currentUser)
    vi.mocked(logoutSession).mockResolvedValue()
    vi.mocked(subscribeToSessionInvalidation).mockReturnValue(vi.fn())
    vi.mocked(httpRequest).mockImplementation(async (path) => {
      if (path === '/auth/license') return { accountId: 'account', catalogRevision: 1, revision: 1, status: 'compatibility', modules: ['animais', 'estoque', 'financeiro', 'pessoas', 'producao-animal', 'produtos', 'propriedades', 'reproducao', 'taxonomia', 'transformacoes'] }
      if (path.startsWith('/estoque/') && path.includes('?')) return { items: [], page: 1, pageSize: 25, totalItems: 0, totalPages: 0, observadoEmUtc: '2026-10-08T15:00:00Z', sequenciaAte: '1' }
      if (path.startsWith('/itens?')) return { items: [], page: 1, pageSize: 10, totalItems: 0, totalPages: 0 }
      if (path.startsWith('/propriedades?')) return { items: [], page: 1, pageSize: 25, totalItems: 0, totalPages: 0 }
      if (path === '/financeiro/configuracao') return null
      if (path === '/financeiro/categorias' || path === '/financeiro/fechamentos') return []
      if (['/cruzamentos', '/ciclos-reprodutivos', '/proles'].includes(path.split('?')[0])) {
        const pagination = new URLSearchParams(path.split('?')[1])
        expect(pagination.get('page')).toBe('1')
        expect(pagination.get('pageSize')).toBe('25')
        return { items: [], page: 1, pageSize: 25, totalItems: 0, totalPages: 0 }
      }
      throw new Error(`Requisição inesperada no teste: ${path}`)
    })
    vi.mocked(createPessoa).mockResolvedValue(activePerson)
    vi.mocked(getPessoaById).mockResolvedValue(activePerson)
    vi.mocked(setPessoaAtivo).mockResolvedValue(activePerson)
    vi.mocked(updatePessoa).mockResolvedValue(activePerson)
    vi.mocked(listPessoas).mockResolvedValue({
      items: [],
      page: 1,
      pageSize: 25,
      totalItems: 0,
      totalPages: 0,
    })
    vi.mocked(createEspecie).mockResolvedValue(activeSpecies)
    vi.mocked(getEspecieById).mockResolvedValue(activeSpecies)
    vi.mocked(setEspecieAtivo).mockResolvedValue(activeSpecies)
    vi.mocked(updateEspecie).mockResolvedValue(activeSpecies)
    vi.mocked(listEspecies).mockResolvedValue({ items: [], page: 1, pageSize: 25, totalItems: 0, totalPages: 0 })
    vi.mocked(createRaca).mockResolvedValue(activeBreed)
    vi.mocked(getRacaById).mockResolvedValue(activeBreed)
    vi.mocked(setRacaAtivo).mockResolvedValue(activeBreed)
    vi.mocked(updateRaca).mockResolvedValue(activeBreed)
    vi.mocked(listRacas).mockResolvedValue({ items: [], page: 1, pageSize: 25, totalItems: 0, totalPages: 0 })
    vi.mocked(createVariedade).mockResolvedValue(activeVariety)
    vi.mocked(getVariedadeById).mockResolvedValue(activeVariety)
    vi.mocked(setVariedadeAtivo).mockResolvedValue(activeVariety)
    vi.mocked(updateVariedade).mockResolvedValue(activeVariety)
    vi.mocked(listVariedades).mockResolvedValue({ items: [], page: 1, pageSize: 25, totalItems: 0, totalPages: 0 })
    vi.mocked(createAnimal).mockResolvedValue(activeAnimal)
    vi.mocked(getAnimalById).mockResolvedValue(activeAnimal)
    vi.mocked(setAnimalAtivo).mockResolvedValue(activeAnimal)
    vi.mocked(updateAnimal).mockResolvedValue(activeAnimal)
    vi.mocked(listAnimals).mockResolvedValue({ items: [], page: 1, pageSize: 25, totalItems: 0, totalPages: 0 })
  })

  it.each(['/animais', '/financeiro', '/recurso-sem-classificacao'])(
    'bloqueia diretamente %s para a conta piloto sem licença e mantém a situação acessível',
    async (path) => {
      vi.mocked(bootstrapSession).mockResolvedValue(currentUser)
      vi.mocked(httpRequest).mockResolvedValue({ accountId: 'pilot', catalogRevision: 1, revision: 1, status: 'pending', modules: [] })
      renderApplication(path)

      expect(await screen.findByRole('heading', { name: 'Acesso bloqueado pela licença' })).toBeInTheDocument()
      expect(listAnimals).not.toHaveBeenCalled()
      expect(httpRequest).not.toHaveBeenCalledWith('/financeiro/configuracao', expect.anything())
      fireEvent.click(screen.getByRole('link', { name: 'Consultar situação da licença' }))
      expect(await screen.findByText('Aguardando liberação')).toBeInTheDocument()
      expect(screen.queryByRole('link', { name: 'Animais' })).not.toBeInTheDocument()
    },
  )

  it('atualiza a sessão visual após o bloqueio da API com Animais aberto', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(currentUser)
    vi.mocked(httpRequest).mockResolvedValue({ accountId: 'pilot', catalogRevision: 1, revision: 2, status: 'active', modules: ['animais'] })
    renderApplication('/animais')
    expect(await screen.findByRole('heading', { name: 'Animais' })).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Financeiro' })).not.toBeInTheDocument()

    vi.mocked(httpRequest).mockResolvedValue({ accountId: 'pilot', catalogRevision: 1, revision: 3, status: 'revoked', modules: [] })
    act(() => reportLicenseAccessDenied())
    expect(await screen.findByRole('heading', { name: 'Acesso bloqueado pela licença' })).toBeInTheDocument()
    expect(screen.queryByRole('heading', { name: 'Animais' })).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('link', { name: 'Consultar situação da licença' }))
    expect(await screen.findByText('Acesso revogado')).toBeInTheDocument()
    expect(logoutSession).not.toHaveBeenCalled()
  })

  it('mostra loading e não renderiza a rota protegida durante o bootstrap', () => {
    vi.mocked(bootstrapSession).mockReturnValue(new Promise<CurrentUser | null>(() => undefined))

    renderApplication('/')

    expect(screen.getByRole('status')).toHaveTextContent('Carregando sessão…')
    expect(screen.queryByText('ERP agropecuário modular')).not.toBeInTheDocument()
  })

  it('redireciona uma sessão anônima da raiz para o login', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(null)

    renderApplication('/')

    expect(await screen.findByRole('heading', { name: 'Acessar o sistema' })).toBeInTheDocument()
  })

  it('preserva o QR Code durante o login e resolve o animal na sessão autenticada', async () => {
    const id = '38bc3f7b-a8ff-499e-885f-a62c693de76c'
    vi.mocked(bootstrapSession).mockResolvedValue(null)
    vi.mocked(getAnimalById).mockResolvedValueOnce({ ...activeAnimal, id, sexo: 1 })
    const fallback = vi.mocked(httpRequest).getMockImplementation()!
    vi.mocked(httpRequest).mockImplementation((path, options) =>
      path === '/animais/qr/resolver' ? Promise.resolve({ animalId: id }) : fallback(path, options))

    renderApplication('/animais/qr#codigo_opaco-12')

    expect(await screen.findByRole('heading', { name: 'Acessar o sistema' })).toBeInTheDocument()
    expect(httpRequest).not.toHaveBeenCalledWith('/animais/qr/resolver', expect.anything())
    fireEvent.change(screen.getByLabelText('Usuário'), { target: { value: 'marina' } })
    fireEvent.change(screen.getByLabelText('Senha'), { target: { value: 'senha' } })
    fireEvent.click(screen.getByRole('button', { name: 'Entrar' }))

    expect(await screen.findByRole('link', { name: 'Ficha de campo e QR Code' })).toHaveAttribute('href', `/animais/${id}/ficha-campo`)
    expect(httpRequest).toHaveBeenCalledWith('/animais/qr/resolver', {
      authenticated: true, method: 'POST', body: { token: 'codigo_opaco-12' },
    })
    expect(getAnimalById).toHaveBeenCalledWith(id)
  })

  it('exibe a ficha preenchível com QR Code do cadastro e download da etiqueta', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(currentUser)
    vi.mocked(getEspecieById).mockResolvedValueOnce({ ...activeSpecies, ovipara: true })
    const fallback = vi.mocked(httpRequest).getMockImplementation()!
    vi.mocked(httpRequest).mockImplementation((path, options) =>
      path.endsWith('/qr') ? Promise.resolve({ token: 'codigo_opaco-34' }) : fallback(path, options))

    renderApplication('/animais/animal-1/ficha-campo')

    const qr = await screen.findByRole('img', { name: 'QR Code do cadastro' })
    const download = screen.getByRole('link', { name: 'Baixar QR Code' })
    expect(qr.getAttribute('src')).toMatch(/^data:image\/svg\+xml;/)
    expect(download).toHaveAttribute('href', qr.getAttribute('src'))
    expect(download).toHaveAttribute('download', 'qr-AN-000001.svg')
    expect(screen.getByRole('link', { name: 'Abrir este cadastro pelo QR Code' })).toHaveAttribute('href', `${window.location.origin}/animais/qr#codigo_opaco-34`)
    expect(screen.getByRole('columnheader', { name: /Peso do ovo/ })).toBeInTheDocument()
    expect(within(screen.getByRole('table')).getAllByRole('row')).toHaveLength(11)
  })

  it('redireciona um usuário autenticado do login para a área protegida', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(currentUser)

    renderApplication('/login')

    expect(await screen.findByText('Olá, Marina Silva')).toBeInTheDocument()
    expect(screen.getByText('Usuário: marina')).toBeInTheDocument()
  })

  it('encerra a sessão local e navega para o login', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(currentUser)

    renderApplication('/')

    fireEvent.click(await screen.findByRole('button', { name: 'Sair' }))

    await waitFor(() => expect(logoutSession).toHaveBeenCalledOnce())
    expect(await screen.findByRole('heading', { name: 'Acessar o sistema' })).toBeInTheDocument()
  })

  it('protege a rota de pessoas para usuário anônimo', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(null)

    renderApplication('/pessoas')

    expect(await screen.findByRole('heading', { name: 'Acessar o sistema' })).toBeInTheDocument()
  })

  it('renderiza a rota de pessoas para usuário autenticado', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(currentUser)

    renderApplication('/pessoas')

    expect(await screen.findByRole('heading', { name: 'Pessoas' })).toBeInTheDocument()
  })

  it('navega da home autenticada para pessoas', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(currentUser)

    renderApplication('/')

    fireEvent.click(await screen.findByRole('link', { name: 'Pessoas' }))

    expect(await screen.findByRole('heading', { name: 'Pessoas' })).toBeInTheDocument()
  })

  it('protege a rota de criação para usuário anônimo', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(null)

    renderApplication('/pessoas/nova')

    expect(await screen.findByRole('heading', { name: 'Acessar o sistema' })).toBeInTheDocument()
  })

  it('renderiza a rota de criação para usuário autenticado', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(currentUser)

    renderApplication('/pessoas/nova')

    expect(await screen.findByRole('heading', { name: 'Nova pessoa' })).toBeInTheDocument()
  })

  it('protege a rota de edição para usuário anônimo', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(null)

    renderApplication('/pessoas/person-1/editar')

    expect(await screen.findByRole('heading', { name: 'Acessar o sistema' })).toBeInTheDocument()
  })

  it('renderiza a rota de edição para usuário autenticado', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(currentUser)

    renderApplication('/pessoas/person-1/editar')

    expect(await screen.findByRole('heading', { name: 'Editar pessoa' })).toBeInTheDocument()
    expect(getPessoaById).toHaveBeenCalledWith('person-1')
  })

  it('protege as rotas de espécies para usuário anônimo', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(null)
    const list = renderApplication('/especies')
    expect(await screen.findByRole('heading', { name: 'Acessar o sistema' })).toBeInTheDocument()
    list.unmount()
    const create = renderApplication('/especies/nova')
    expect(await screen.findByRole('heading', { name: 'Acessar o sistema' })).toBeInTheDocument()
    create.unmount()
    renderApplication('/especies/species-1/editar')
    expect(await screen.findByRole('heading', { name: 'Acessar o sistema' })).toBeInTheDocument()
  })

  it('renderiza as rotas de lista, criação e edição de espécies para usuário autenticado', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(currentUser)
    const list = renderApplication('/especies')
    expect(await screen.findByRole('heading', { name: 'Espécies' })).toBeInTheDocument()
    list.unmount()
    const create = renderApplication('/especies/nova')
    expect(await screen.findByRole('heading', { name: 'Nova espécie' })).toBeInTheDocument()
    create.unmount()
    renderApplication('/especies/species-1/editar')
    expect(await screen.findByRole('heading', { name: 'Editar espécie' })).toBeInTheDocument()
  })

  it('navega da home autenticada para espécies', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(currentUser)
    renderApplication('/')
    fireEvent.click(await screen.findByRole('link', { name: 'Espécies' }))
    expect(await screen.findByRole('heading', { name: 'Espécies' })).toBeInTheDocument()
  })

  it('protege as três rotas de raças para usuário anônimo', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(null)
    for (const path of ['/racas', '/racas/nova', '/racas/breed-1/editar']) {
      const view = renderApplication(path)
      expect(await screen.findByRole('heading', { name: 'Acessar o sistema' })).toBeInTheDocument()
      view.unmount()
    }
  })

  it('renderiza as três rotas de raças para usuário autenticado', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(currentUser)
    const list = renderApplication('/racas')
    expect(await screen.findByRole('heading', { name: 'Raças' })).toBeInTheDocument()
    list.unmount()
    const create = renderApplication('/racas/nova')
    expect(await screen.findByRole('heading', { name: 'Nova raça' })).toBeInTheDocument()
    create.unmount()
    renderApplication('/racas/breed-1/editar')
    expect(await screen.findByRole('heading', { name: 'Editar raça' })).toBeInTheDocument()
    expect(getRacaById).toHaveBeenCalledWith('breed-1')
  })

  it('protege as três rotas de variedades para usuário anônimo', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(null)
    for (const path of ['/variedades', '/variedades/nova', '/variedades/variety-1/editar']) {
      const view = renderApplication(path)
      expect(await screen.findByRole('heading', { name: 'Acessar o sistema' })).toBeInTheDocument()
      view.unmount()
    }
  })

  it('renderiza as três rotas de variedades para usuário autenticado', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(currentUser)
    const list = renderApplication('/variedades')
    expect(await screen.findByRole('heading', { name: 'Variedades' })).toBeInTheDocument()
    list.unmount()
    const create = renderApplication('/variedades/nova')
    expect(await screen.findByRole('heading', { name: 'Nova variedade' })).toBeInTheDocument()
    create.unmount()
    renderApplication('/variedades/variety-1/editar')
    expect(await screen.findByRole('heading', { name: 'Editar variedade' })).toBeInTheDocument()
    expect(getVariedadeById).toHaveBeenCalledWith('variety-1')
  })

  it('mantém os recursos atuais na região de cadastros básicos', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(currentUser)
    renderApplication('/')

    const cadastros = await screen.findByRole('region', { name: 'Cadastros básicos' })
    const basicLinks = [
      ['Pessoas', '/pessoas'],
      ['Espécies', '/especies'],
      ['Raças', '/racas'],
      ['Variedades', '/variedades'],
      ['Animais', '/animais'],
    ]
    for (const [name, path] of basicLinks) {
      expect(within(cadastros).getByRole('link', { name })).toHaveAttribute('href', path)
    }
    expect(cadastros).not.toHaveTextContent(/Financeiro|Fluxo de caixa|Cruzamentos/)
    expect(cadastros.querySelector('a[href="/financeiro"]')).not.toBeInTheDocument()
  })

  it('navega da home autenticada para raças e variedades', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(currentUser)
    const breeds = renderApplication('/')
    fireEvent.click(await screen.findByRole('link', { name: 'Raças' }))
    expect(await screen.findByRole('heading', { name: 'Raças' })).toBeInTheDocument()
    breeds.unmount()

    const varieties = renderApplication('/')
    fireEvent.click(await screen.findByRole('link', { name: 'Variedades' }))
    expect(await screen.findByRole('heading', { name: 'Variedades' })).toBeInTheDocument()
    varieties.unmount()
  })

  it('protege as três rotas de animais para usuário anônimo', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(null)
    for (const path of ['/animais', '/animais/nova', '/animais/animal-1/editar']) {
      const view = renderApplication(path)
      expect(await screen.findByRole('heading', { name: 'Acessar o sistema' })).toBeInTheDocument()
      view.unmount()
    }
  })

  it('renderiza as rotas de lista, criação e edição de animais para usuário autenticado', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(currentUser)
    const list = renderApplication('/animais')
    expect(await screen.findByRole('heading', { name: 'Animais' })).toBeInTheDocument()
    list.unmount()
    const create = renderApplication('/animais/nova')
    expect(await screen.findByRole('heading', { name: 'Novo animal' })).toBeInTheDocument()
    create.unmount()
    renderApplication('/animais/animal-1/editar')
    expect(await screen.findByRole('heading', { name: 'Editar animal' })).toBeInTheDocument()
    expect(getAnimalById).toHaveBeenCalledWith('animal-1')
  })

  it('expõe Animais em Cadastros básicos e navega para a lista a partir da home autenticada', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(currentUser)
    renderApplication('/')
    const cadastros = await screen.findByRole('region', { name: 'Cadastros básicos' })
    const animalsLink = within(cadastros).getByRole('link', { name: 'Animais' })
    expect(animalsLink).toHaveAttribute('href', '/animais')
    fireEvent.click(animalsLink)
    expect(await screen.findByRole('heading', { name: 'Animais' })).toBeInTheDocument()
  })

  it('oferece Fluxo de caixa somente no módulo Financeiro de Processos gerenciais', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(currentUser)
    renderApplication('/')

    const management = await screen.findByRole('region', { name: 'Processos gerenciais' })
    const financial = within(management).getByRole('article', { name: 'Financeiro' })
    expect(within(financial).getByRole('heading', { name: 'Financeiro' })).toBeInTheDocument()
    expect(financial).toHaveTextContent('Disponível')
    const cashFlow = within(financial).getByRole('link', { name: 'Fluxo de caixa' })
    expect(cashFlow).toHaveAttribute('href', '/financeiro')
    expect(screen.getAllByRole('link', { name: 'Fluxo de caixa' })).toEqual([cashFlow])

    const basic = screen.getByRole('region', { name: 'Cadastros básicos' })
    expect(basic).not.toHaveTextContent(/Financeiro|Fluxo de caixa/)
    expect(basic.querySelector('a[href="/financeiro"]')).not.toBeInTheDocument()
  })

  it('abre Fluxo de caixa pela home e permite voltar ao início', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(currentUser)
    renderApplication('/')

    fireEvent.click(await screen.findByRole('link', { name: 'Fluxo de caixa' }))

    expect(await screen.findByRole('heading', { name: 'Fluxo de caixa' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Financeiro' })).toHaveClass('is-active')
    await screen.findByText('Um Admin precisa configurar o início do controle.')
    const homeLink = screen.getByRole('link', { name: 'Ir para Início' })
    expect(homeLink).toHaveAttribute('href', '/')
    fireEvent.click(homeLink)

    expect(await screen.findByRole('region', { name: 'Processos gerenciais' })).toBeInTheDocument()
  })

  it('mantém o acesso direto a /financeiro para usuário autenticado', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(currentUser)
    renderApplication('/financeiro')

    expect(await screen.findByRole('heading', { name: 'Fluxo de caixa' })).toBeInTheDocument()
    await screen.findByText('Um Admin precisa configurar o início do controle.')
  })

  it('protege /financeiro para usuário anônimo sem carregar dados financeiros', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(null)
    renderApplication('/financeiro')

    expect(await screen.findByRole('heading', { name: 'Acessar o sistema' })).toBeInTheDocument()
    expect(screen.queryByRole('heading', { name: 'Fluxo de caixa' })).not.toBeInTheDocument()
    expect(httpRequest).not.toHaveBeenCalled()
  })

  it.each([
    '/estoque', '/estoque/saldos', '/estoque/locais', '/estoque/locais/novo',
    '/estoque/locais/id', '/estoque/locais/id/editar', '/estoque/locais/id/comandos/ativo',
    '/estoque/lotes', '/estoque/lotes/novo', '/estoque/lotes/id', '/estoque/lotes/id/editar',
    '/estoque/lotes/id/comandos/validade', '/estoque/movimentos', '/estoque/movimentos/id',
    '/estoque/reconciliacao', '/estoque/operacoes/entrada', '/estoque/operacoes/abertura',
    '/pessoas/id', '/especies/id', '/racas/id', '/variedades/id', '/animais/id', '/animais/comparar?animalId=id',
    '/propriedades', '/propriedades/nova', '/propriedades/id', '/propriedades/id/editar',
    '/cruzamentos/id', '/ciclos-reprodutivos/id', '/proles/id',
    '/financeiro/categorias/id', '/financeiro/lancamentos/id',
    '/animais/owner/identificacoes/id', '/animais/owner/registros/id',
    '/animais/owner/pesagens/id', '/animais/owner/producoes-ovos/id',
    '/animais/owner/imagens/id', '/variedades/owner/imagens/id',
  ])('protege consulta direta %s antes de buscar registros', async (path) => {
    vi.mocked(bootstrapSession).mockResolvedValue(null)
    renderApplication(path)
    expect(await screen.findByRole('heading', { name: 'Acessar o sistema' })).toBeInTheDocument()
    expect(httpRequest).not.toHaveBeenCalled()
    for (const getter of [getPessoaById, getEspecieById, getRacaById, getVariedadeById, getAnimalById]) {
      expect(getter).not.toHaveBeenCalled()
    }
  })

  it('agrupa Cruzamentos, Ciclos reprodutivos e Proles no módulo Reprodução', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(currentUser)
    renderApplication('/')

    const operations = await screen.findByRole('region', { name: 'Produção e operações' })
    const reproduction = within(operations).getByRole('article', { name: 'Reprodução' })
    expect(reproduction).toHaveTextContent('Disponível')
    for (const [name, path] of [
      ['Cruzamentos', '/cruzamentos'],
      ['Ciclos reprodutivos', '/ciclos-reprodutivos'],
      ['Proles', '/proles'],
    ]) {
      expect(within(reproduction).getByRole('link', { name })).toHaveAttribute('href', path)
    }
  })

  it.each([
    ['Cruzamentos', 'Nenhum cruzamento encontrado.'],
    ['Propriedades', 'Nenhuma propriedade encontrada.'],
    ['Ciclos reprodutivos', 'Nenhum ciclo encontrado.'],
    ['Proles', 'Nenhuma prole encontrada.'],
  ])('mantém %s acessível a partir da home autenticada', async (name, emptyMessage) => {
    vi.mocked(bootstrapSession).mockResolvedValue(currentUser)
    renderApplication('/')

    fireEvent.click(await screen.findByRole('link', { name }))

    expect(await screen.findByRole('heading', { name })).toBeInTheDocument()
    if (emptyMessage) await screen.findByText(emptyMessage)
    const homeLink = screen.getByRole('link', { name: 'Ir para Início' })
    expect(homeLink).toHaveAttribute('href', '/')
    fireEvent.click(homeLink)
    expect(await screen.findByRole('region', { name: 'Produção e operações' })).toBeInTheDocument()
  })

  it('identifica módulos planejados sem oferecer ações ou links falsos', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(currentUser)
    renderApplication('/')

    await screen.findByRole('region', { name: 'Cadastros básicos' })
    const plannedAreas = [
      { area: 'Produção e operações', modules: ['Produção agrícola', 'Genética'] },
      { area: 'Processos gerenciais', modules: ['Compras', 'Vendas', 'Fiscal', 'Contábil', 'Relatórios', 'BI / Indicadores'] },
    ]
    for (const { area, modules } of plannedAreas) {
      const region = screen.getByRole('region', { name: area })
      for (const name of modules) {
        const module = within(region).getByRole('article', { name })
        expect(module).toHaveTextContent('Planejado')
        expect(module).toHaveTextContent('indisponível')
        expect(within(module).queryByRole('link')).not.toBeInTheDocument()
        expect(within(module).queryByRole('button')).not.toBeInTheDocument()
        expect(module.querySelector('[href], [tabindex]')).not.toBeInTheDocument()
      }
    }
    expect(within(screen.getByRole('main')).getAllByRole('link').map((link) => link.getAttribute('href')).sort()).toEqual([
      '/animais', '/ciclos-reprodutivos', '/conhecer', '/cruzamentos', '/custos-materiais', '/especies',
      '/estoque/locais', '/estoque/lotes', '/estoque/movimentos', '/estoque/reconciliacao', '/estoque/saldos',
      '/financeiro', '/itens', '/itens/categorias', '/pessoas', '/producao/formulacao', '/producao/ordens', '/producao/ponte-ovos', '/producao/receitas', '/proles', '/propriedades', '/racas', '/variedades',
    ])
  })
  it('disponibiliza Estoque na home e abre Saldos autenticado', async () => {
    vi.mocked(bootstrapSession).mockResolvedValue(currentUser)
    renderApplication('/')
    const module = await screen.findByRole('article', { name: 'Estoque' })
    expect(module).toHaveTextContent('Disponível')
    fireEvent.click(within(module).getByRole('link', { name: 'Saldos' }))
    expect(await screen.findByRole('heading', { name: 'Saldos de estoque' })).toBeInTheDocument()
    await screen.findByText('Nenhum registro encontrado.')
  })
})
