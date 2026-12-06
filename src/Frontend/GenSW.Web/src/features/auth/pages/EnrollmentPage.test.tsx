import { act, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import { vi } from 'vitest'
import { HttpError, NetworkError } from '../../../shared/http/httpErrors'
import * as enrollment from '../services/enrollmentService'
import { EnrollmentPage } from './EnrollmentPage'

vi.mock('../services/enrollmentService', async (importOriginal) => ({
  ...await importOriginal<typeof enrollment>(),
  getEnrollmentAvailability: vi.fn(),
  readEnrollmentInvitation: vi.fn(),
  requestEnrollment: vi.fn(),
  confirmEnrollment: vi.fn(),
  resendEnrollmentCode: vi.fn(),
  getEnrollmentState: vi.fn(),
}))

const id = 'a6a90b8d-7e95-4d43-b022-8779f99f2204'
const receiptKey = 'gensw.enrollment.receipt'
const invitationUrl = '/cadastro#convite=convite-sintetico'

function renderEnrollment(path = '/cadastro') {
  return render(
    <MemoryRouter initialEntries={[path]}>
      <Routes>
        <Route element={<EnrollmentPage />} path="/cadastro" />
        <Route element={<h1>Acessar o sistema</h1>} path="/login" />
      </Routes>
    </MemoryRouter>,
  )
}

describe('EnrollmentPage', () => {
  beforeEach(() => {
    sessionStorage.clear()
    vi.resetAllMocks()
    vi.mocked(enrollment.getEnrollmentAvailability).mockResolvedValue(true)
    vi.mocked(enrollment.readEnrollmentInvitation).mockResolvedValue('pessoa@example.test')
  })

  it('solicita, reenvia, confirma e libera o link de entrada quando a conta estiver pronta', async () => {
    vi.mocked(enrollment.requestEnrollment).mockResolvedValue(id)
    vi.mocked(enrollment.resendEnrollmentCode).mockResolvedValue()
    vi.mocked(enrollment.confirmEnrollment).mockResolvedValue('provisioning')
    let finishProvisioning: (state: enrollment.EnrollmentState) => void = () => undefined
    vi.mocked(enrollment.getEnrollmentState).mockImplementation(() => new Promise((resolve) => { finishProvisioning = resolve }))

    renderEnrollment(invitationUrl)
    fireEvent.change(await screen.findByLabelText('Nome completo'), { target: { value: 'Pessoa Sintética' } })
    expect(screen.getByLabelText('E-mail')).toHaveValue('pessoa@example.test')
    expect(screen.getByLabelText('E-mail')).toHaveAttribute('readonly')
    fireEvent.change(screen.getByLabelText('Senha'), { target: { value: 'senha-exclusiva-de-teste' } })
    fireEvent.click(screen.getByRole('button', { name: 'Enviar inscrição' }))

    const input = await screen.findByLabelText('Código de confirmação')
    expect(enrollment.requestEnrollment).toHaveBeenCalledWith({
      name: 'Pessoa Sintética', email: 'pessoa@example.test', password: 'senha-exclusiva-de-teste',
      invitation: 'convite-sintetico', requestId: expect.any(String),
    })
    expect(sessionStorage.getItem(receiptKey)).toBe(id)
    expect(screen.queryByLabelText('Senha')).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Reenviar código' }))
    expect(await screen.findByRole('status')).toHaveTextContent('Reenvio solicitado.')
    expect(enrollment.resendEnrollmentCode).toHaveBeenCalledWith(id)

    fireEvent.change(input, { target: { value: '012345' } })
    fireEvent.click(screen.getByRole('button', { name: 'Confirmar código' }))
    expect(await screen.findByText('Conta em preparação')).toBeInTheDocument()
    expect(enrollment.confirmEnrollment).toHaveBeenCalledWith(id, '012345')
    expect(screen.queryByRole('link', { name: 'Ir para o login' })).toBeNull()
    expect(screen.queryByLabelText('Código de confirmação')).toBeNull()

    await act(async () => { finishProvisioning('active') })
    fireEvent.click(await screen.findByRole('link', { name: 'Ir para o login' }))
    expect(screen.getByRole('heading', { name: 'Acessar o sistema' })).toBeInTheDocument()
    expect(sessionStorage.getItem(receiptKey)).toBeNull()
  })

  it('reutiliza o identificador ao repetir o envio e gera outro quando o formulário muda', async () => {
    vi.mocked(enrollment.requestEnrollment).mockRejectedValue(new NetworkError())
    renderEnrollment(invitationUrl)
    const name = await screen.findByLabelText('Nome completo')
    fireEvent.change(name, { target: { value: 'Pessoa Sintética' } })
    fireEvent.change(screen.getByLabelText('Senha'), { target: { value: 'senha-exclusiva-de-teste' } })
    const submit = screen.getByRole('button', { name: 'Enviar inscrição' })

    fireEvent.click(submit)
    await screen.findByRole('alert')
    fireEvent.click(submit)
    await screen.findByRole('alert')
    fireEvent.change(name, { target: { value: 'Outra Pessoa Sintética' } })
    fireEvent.click(submit)
    await screen.findByRole('alert')

    const ids = vi.mocked(enrollment.requestEnrollment).mock.calls.map(([data]) => data.requestId)
    expect(ids).toHaveLength(3)
    expect(ids[0]).toBe(ids[1])
    expect(ids[2]).not.toBe(ids[1])
  })

  it('retoma a inscrição na mesma aba e conserva a etapa de confirmação após código rejeitado', async () => {
    sessionStorage.setItem(receiptKey, id)
    vi.mocked(enrollment.getEnrollmentState).mockResolvedValue('pending')
    vi.mocked(enrollment.confirmEnrollment).mockRejectedValue(new HttpError(400))
    renderEnrollment()

    const input = await screen.findByLabelText('Código de confirmação')
    fireEvent.change(input, { target: { value: '111111' } })
    fireEvent.click(screen.getByRole('button', { name: 'Confirmar código' }))

    expect(await screen.findByRole('alert')).toHaveTextContent('Não foi possível confirmar o código.')
    expect(input).toHaveValue('')
    expect(enrollment.requestEnrollment).not.toHaveBeenCalled()
  })

  it('recupera uma confirmação gravada quando a resposta da confirmação falha', async () => {
    sessionStorage.setItem(receiptKey, id)
    vi.mocked(enrollment.getEnrollmentState).mockResolvedValueOnce('pending').mockResolvedValueOnce('provisioning').mockResolvedValue('active')
    vi.mocked(enrollment.confirmEnrollment).mockRejectedValue(new NetworkError())
    renderEnrollment()

    fireEvent.change(await screen.findByLabelText('Código de confirmação'), { target: { value: '012345' } })
    fireEvent.click(screen.getByRole('button', { name: 'Confirmar código' }))

    expect(await screen.findByRole('link', { name: 'Ir para o login' })).toBeInTheDocument()
    expect(enrollment.confirmEnrollment).toHaveBeenCalledTimes(1)
    expect(enrollment.requestEnrollment).not.toHaveBeenCalled()
  })

  it('não apresenta o formulário quando o ingresso está desabilitado', async () => {
    vi.mocked(enrollment.getEnrollmentAvailability).mockResolvedValue(false)
    renderEnrollment(invitationUrl)

    expect(await screen.findByRole('status')).toHaveTextContent('Verificando disponibilidade')
    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('Inscrições indisponíveis'))
    expect(screen.queryByLabelText('E-mail')).toBeNull()
    expect(enrollment.readEnrollmentInvitation).not.toHaveBeenCalled()
  })

  it('orienta o uso do link quando aberto sem convite e bloqueia um convite recusado', async () => {
    const without = renderEnrollment()
    expect(await screen.findByText(/abra o link de convite/i)).toBeInTheDocument()
    expect(screen.queryByLabelText('Nome completo')).toBeNull()
    without.unmount()

    vi.mocked(enrollment.readEnrollmentInvitation).mockRejectedValue(new HttpError(403))
    renderEnrollment(invitationUrl)
    expect(await screen.findByRole('alert')).toHaveTextContent('O convite é inválido ou expirou.')
    expect(screen.queryByLabelText('Nome completo')).toBeNull()
  })
})
