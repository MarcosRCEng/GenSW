import { fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { createMemoryRouter, Link, MemoryRouter, Outlet, Route, RouterProvider, Routes } from 'react-router-dom'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { httpRequest } from '../../../shared/http/httpClient'
import { HttpError } from '../../../shared/http/httpErrors'
import { UnsavedChangesProvider } from '../../../shared/navigation/UnsavedChangesProvider'
import type { AccountLicense } from '../../auth/services/licenseService'
import { AnimalEggProductionPanel } from './AnimalEggProductionPanel'

vi.mock('../../../shared/http/httpClient', () => ({ httpRequest: vi.fn() }))

const entry = { id: 'egg-1', dataPostura: '2026-11-15', pesoGramas: 12.5, observacao: 'Registro acidental' }
const page = (items = [entry], currentPage = 1, totalPages = 1, totalItems = items.length) => ({ items, page: currentPage, totalPages, totalItems, metricas: { totalLancamentos: totalItems, pesoMedioGramas: 12.5, pesoMinimoGramas: 12.5, pesoMaximoGramas: 12.5, pesoPadraoGramas: null, diasAtePesoPadrao: null } })
const show = (readOnly = false) => render(<MemoryRouter><AnimalEggProductionPanel animalId="animal-1" readOnly={readOnly} /></MemoryRouter>)

it.each([
  ['active', ['animais'], false],
  ['active', ['animais', 'producao-animal'], true],
  ['compatibility', [], true],
] satisfies [AccountLicense['status'], string[], boolean][])(
  'respeita o acesso à Ponte de Ovos na licença %s com módulos %j',
  async (status, modules, visible) => {
    const license: AccountLicense = { accountId: 'account-1', catalogRevision: 1, revision: 1, status, modules }
    vi.mocked(httpRequest).mockResolvedValue(page())
    render(<MemoryRouter><Routes>
      <Route element={<Outlet context={license} />}>
        <Route index element={<AnimalEggProductionPanel animalId="animal-1" readOnly />} />
      </Route>
    </Routes></MemoryRouter>)

    await screen.findByText('Registro acidental')
    const link = screen.queryByRole('link', { name: 'Conferir lançamentos na ponte de ovos' })
    if (visible) expect(link).toHaveAttribute('href', '/producao/ponte-ovos?animalId=animal-1')
    else expect(link).not.toBeInTheDocument()
  },
)

describe('Foto de ficha de campo', () => {
  const createPreview = vi.fn()
  const releasePreview = vi.fn()

  beforeEach(() => {
    vi.mocked(httpRequest).mockReset().mockResolvedValue(page())
    createPreview.mockReset().mockReturnValueOnce('blob:ficha-1').mockReturnValueOnce('blob:ficha-2')
    releasePreview.mockClear()
    vi.stubGlobal('URL', class extends URL {
      static createObjectURL = createPreview
      static revokeObjectURL = releasePreview
    })
  })

  afterEach(() => vi.unstubAllGlobals())

  it('abre foto local, permite substituir ou remover e envia só os campos digitados', async () => {
    show()
    await screen.findByText('Registro acidental')
    fireEvent.click(screen.getByText('Conferir ficha de campo por foto'))
    const camera = screen.getByLabelText('Tirar foto')
    const picker = screen.getByLabelText('Escolher imagem')
    expect(camera).toHaveAttribute('capture', 'environment')
    expect(picker).not.toHaveAttribute('capture')
    const original = new File(['imagem'], 'ficha.jpg', { type: 'image/jpeg' })
    fireEvent.change(camera, { target: { files: [original] } })
    expect(screen.getByRole('img', { name: 'Foto da ficha de campo' })).toHaveAttribute('src', 'blob:ficha-1')
    expect(httpRequest).toHaveBeenCalledTimes(1)
    fireEvent.change(picker, { target: { files: [new File(['página'], 'ficha.pdf', { type: 'application/pdf' })] } })
    expect(screen.getByRole('alert')).toHaveTextContent('Selecione uma foto em JPEG, PNG ou WebP.')
    expect(screen.getByRole('img')).toHaveAttribute('src', 'blob:ficha-1')
    fireEvent.change(picker, { target: { files: [new File(['imagem'], 'ficha.webp', { type: 'image/webp' })] } })
    expect(screen.getByRole('img')).toHaveAttribute('src', 'blob:ficha-2')
    expect(releasePreview).toHaveBeenCalledWith('blob:ficha-1')
    fireEvent.change(screen.getByLabelText('Data da postura'), { target: { value: '2026-11-15' } })
    fireEvent.change(screen.getByRole('spinbutton', { name: 'Peso em gramas' }), { target: { value: '6.6' } })
    fireEvent.click(screen.getByRole('button', { name: 'Adicionar' }))
    await waitFor(() => expect(httpRequest).toHaveBeenCalledWith('/animais/animal-1/producoes-ovos', {
      method: 'POST', authenticated: true, body: { dataPostura: '2026-11-15', pesoGramas: 6.6, observacao: null },
    }))
    fireEvent.click(screen.getByRole('button', { name: 'Remover foto' }))
    expect(screen.queryByRole('img')).not.toBeInTheDocument()
    expect(releasePreview).toHaveBeenCalledWith('blob:ficha-2')
    expect(picker).toHaveFocus()
  })

  it('preserva o aviso de rascunho para os campos do formulário e libera a foto ao sair', async () => {
    const router = createMemoryRouter([
      { path: '/', element: <UnsavedChangesProvider><AnimalEggProductionPanel animalId="animal-1" /><Link to="/sair">Sair do cadastro</Link></UnsavedChangesProvider> },
      { path: '/sair', element: <h1>Lista de animais</h1> },
    ])
    render(<RouterProvider router={router} />)
    await screen.findByText('Registro acidental')
    fireEvent.click(screen.getByText('Conferir ficha de campo por foto'))
    fireEvent.change(screen.getByLabelText('Escolher imagem'), { target: { files: [new File(['imagem'], 'ficha.png', { type: 'image/png' })] } })
    fireEvent.change(screen.getByRole('textbox', { name: 'Observação' }), { target: { value: 'Rascunho' } })
    fireEvent.click(screen.getByRole('link', { name: 'Sair do cadastro' }))
    const warning = await screen.findByRole('dialog', { name: 'Descartar alterações?' })
    fireEvent.click(within(warning).getByRole('button', { name: 'Descartar e sair' }))
    expect(await screen.findByRole('heading', { name: 'Lista de animais' })).toBeInTheDocument()
    expect(releasePreview).toHaveBeenCalledWith('blob:ficha-1')
  })

  it('exibe a conferência apenas na ficha editável', async () => {
    show(true)
    expect(await screen.findByText('Registro acidental')).toBeInTheDocument()
    expect(screen.queryByText('Conferir ficha de campo por foto')).not.toBeInTheDocument()
  })
})

describe('Exclusão de postura', () => {
  beforeEach(() => vi.mocked(httpRequest).mockReset())

  it('confirma antes de excluir e atualiza a listagem e métricas', async () => {
    let deleted = false
    vi.mocked(httpRequest).mockImplementation(async (_path, options) => {
      if (options?.method === 'DELETE') { deleted = true; return undefined }
      return page(deleted ? [] : [entry])
    })
    show()
    fireEvent.click(await screen.findByRole('button', { name: 'Editar' }))
    expect(httpRequest).toHaveBeenCalledWith('/animais/animal-1/producoes-ovos?page=1&pageSize=10&includeHistory=false', expect.objectContaining({ authenticated: true }))
    fireEvent.change(screen.getByRole('textbox', { name: 'Observação' }), { target: { value: 'Rascunho da postura' } })
    fireEvent.click(screen.getByRole('button', { name: /Excluir postura de 2026-11-15/ }))
    const dialog = screen.getByRole('dialog', { name: 'Excluir lançamento de postura?' })
    expect(dialog).toHaveTextContent('Esta ação não pode ser desfeita.')
    const cancel = within(dialog).getByRole('button', { name: 'Cancelar' })
    expect(cancel).toHaveFocus()
    expect(screen.getByText('lançamentos')).toHaveTextContent(/^1\s*lançamentos$/)
    fireEvent.click(cancel)
    expect(httpRequest).not.toHaveBeenCalledWith(expect.anything(), expect.objectContaining({ method: 'DELETE' }))
    expect(screen.getByRole('textbox', { name: 'Observação' })).toHaveValue('Rascunho da postura')
    fireEvent.click(screen.getByRole('button', { name: /Excluir postura de 2026-11-15/ }))
    fireEvent.click(screen.getByRole('button', { name: 'Confirmar exclusão' }))
    await waitFor(() => expect(httpRequest).toHaveBeenCalledWith('/animais/animal-1/producoes-ovos/egg-1', { method: 'DELETE', authenticated: true }))
    expect(await screen.findByText('Nenhuma produção de ovos registrada.')).toBeInTheDocument()
    expect(screen.getByRole('status')).toHaveTextContent('Lançamento de postura excluído.')
    expect(screen.getByText('lançamentos')).toHaveTextContent(/^0\s*lançamentos$/)
    expect(screen.getByRole('textbox', { name: 'Observação' })).toHaveValue('')
  })

  it('informa conflito sem remover postura vinculada e oculta a ação no modo leitura', async () => {
    vi.mocked(httpRequest).mockImplementation(async (_path, options) => {
      if (options?.method === 'DELETE') throw new HttpError(409)
      return page()
    })
    const view = show()
    fireEvent.click(await screen.findByRole('button', { name: /Excluir postura de 2026-11-15/ }))
    fireEvent.click(screen.getByRole('button', { name: 'Confirmar exclusão' }))
    const alert = await screen.findByRole('alert')
    expect(alert).toHaveTextContent('Com ponte vitalícia')
    expect(alert).toHaveTextContent('administrador para revisar a prévia de tratamento')
    expect(alert).toHaveTextContent('Compensar entrada integral')
    expect(alert).toHaveTextContent('Invalidar associação documental')
    expect(alert).toHaveTextContent('Conferências e provas')
    expect(alert).toHaveTextContent('A postura permanece no histórico após o tratamento.')
    expect(screen.getByText('Registro acidental')).toBeInTheDocument()
    view.unmount()
    show(true)
    expect(await screen.findByText('Registro acidental')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /Excluir postura/ })).not.toBeInTheDocument()
  })

  it('volta à última página existente se a página atual sumir durante a exclusão', async () => {
    const firstPageEntry = { ...entry, id: 'egg-3', dataPostura: '2026-11-16', observacao: 'Postura da primeira página' }
    const firstPage = Array.from({ length: 10 }, (_, index) => index === 0 ? firstPageEntry : {
      ...firstPageEntry, id: `first-${index}`, observacao: '',
    })
    let deleted = false
    vi.mocked(httpRequest).mockImplementation(async (path, options) => {
      if (options?.method === 'DELETE') { deleted = true; return undefined }
      if (path === '/animais/animal-1/producoes-ovos?page=2&pageSize=10&includeHistory=false') return deleted ? page([], 2, 1, 10) : page([entry], 2, 2, 11)
      return page(firstPage, 1, deleted ? 1 : 2, deleted ? 10 : 11)
    })
    show()
    await screen.findByText(firstPageEntry.observacao)
    fireEvent.click(screen.getAllByRole('button', { name: 'Editar' })[0])
    fireEvent.change(screen.getByRole('textbox', { name: 'Observação' }), { target: { value: 'Rascunho da primeira página' } })
    fireEvent.click(screen.getByRole('button', { name: 'Próximas produções' }))
    fireEvent.click(await screen.findByRole('button', { name: /Excluir postura de 2026-11-15/ }))
    expect(screen.getByRole('navigation', { name: 'Paginação da produção de ovos' })).toHaveTextContent('11–11 de 11 · Página 2 de 2')
    fireEvent.click(screen.getByRole('button', { name: 'Confirmar exclusão' }))
    expect(await screen.findByText(firstPageEntry.observacao)).toBeInTheDocument()
    expect(screen.getByText('lançamentos')).toHaveTextContent(/^10\s*lançamentos$/)
    expect(screen.getByRole('textbox', { name: 'Observação' })).toHaveValue('Rascunho da primeira página')
  })
})
