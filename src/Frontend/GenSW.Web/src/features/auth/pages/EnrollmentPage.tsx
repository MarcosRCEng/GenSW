import { useEffect, useRef, useState, type FormEvent } from 'react'
import { Link, useLocation, useNavigate } from 'react-router-dom'
import { isHttpError } from '../../../shared/http/httpErrors'
import { useEnrollmentAvailability } from '../hooks/useEnrollmentAvailability'
import {
  confirmEnrollment,
  getEnrollmentState,
  isEnrollmentId,
  readEnrollmentInvitation,
  requestEnrollment,
  resendEnrollmentCode,
  type EnrollmentState,
} from '../services/enrollmentService'
import { AuthCard } from './AuthCard'

interface Enrollment {
  id: string
  state: EnrollmentState | 'checking'
}

const receiptKey = 'gensw.enrollment.receipt'
const statusInterval = 4000
const inputStyle = 'mt-2 block w-full rounded-lg border border-slate-300 px-3 py-2 text-slate-900 outline-none transition focus:border-emerald-600 focus:ring-2 focus:ring-emerald-100 disabled:bg-slate-100'
const primaryStyle = 'flex w-full justify-center rounded-lg bg-emerald-700 px-4 py-2.5 text-sm font-semibold text-white transition hover:bg-emerald-800 focus:outline-none focus:ring-2 focus:ring-emerald-600 focus:ring-offset-2 disabled:cursor-not-allowed disabled:opacity-60'
const linkStyle = 'font-semibold text-emerald-800 underline underline-offset-4 hover:text-emerald-950 disabled:cursor-not-allowed disabled:opacity-60'
const deliveryMessage = 'Se a inscrição puder prosseguir, você receberá um código no e-mail informado.'
const unavailableMessage = 'Não foi possível concluir esta etapa. Tente novamente.'
const invalidInvitationMessage = 'O convite é inválido ou expirou. Solicite um novo link.'

function recoverEnrollment(): Enrollment | null {
  try {
    const id = sessionStorage.getItem(receiptKey)
    if (isEnrollmentId(id)) return { id, state: 'checking' }
  } catch { /* The current page can continue with the in-memory receipt. */ }

  return null
}

function storeReceipt(id: string | null): void {
  try {
    if (id === null) sessionStorage.removeItem(receiptKey)
    else sessionStorage.setItem(receiptKey, id)
  } catch { /* The current page can continue with the in-memory receipt. */ }
}

function errorMessage(error: unknown): string {
  return isHttpError(error) && error.status === 429
    ? 'Muitas tentativas. Aguarde antes de tentar novamente.'
    : unavailableMessage
}

function EnrollmentJourney({ invitation }: { invitation: string | null }) {
  const navigate = useNavigate()
  const [enrollment, setEnrollment] = useState(() => invitation ? null : recoverEnrollment())
  const [verification, setVerification] = useState<{ token: string; email: string | null } | null>(null)
  const [busy, setBusy] = useState<'request' | 'confirm' | 'resend' | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [resent, setResent] = useState(false)
  const requestId = useRef<string | null>(null)
  const id = enrollment?.id
  const state = enrollment?.state
  const verified = verification?.token === invitation ? verification : null

  useEffect(() => {
    if (!invitation) return

    const controller = new AbortController()
    void readEnrollmentInvitation(invitation, controller.signal).then((email) => {
      if (!controller.signal.aborted) setVerification({ token: invitation, email })
    }).catch((failure: unknown) => {
      if (controller.signal.aborted) return
      setVerification({ token: invitation, email: null })
      setError(isHttpError(failure) && (failure.status === 400 || failure.status === 403)
        ? invalidInvitationMessage
        : errorMessage(failure))
    })
    return () => controller.abort()
  }, [invitation])

  useEffect(() => {
    if (!id || (state !== 'checking' && state !== 'provisioning')) return

    const controller = new AbortController()
    let timer: number | undefined
    const check = async () => {
      try {
        const current = await getEnrollmentState(id, controller.signal)
        if (controller.signal.aborted) return
        setError(null)
        if (current !== state) {
          setEnrollment({ id, state: current })
          return
        }
      } catch {
        if (controller.signal.aborted) return
        setError('Não foi possível consultar a inscrição. Vamos tentar novamente.')
      }

      timer = window.setTimeout(() => void check(), statusInterval)
    }

    void check()
    return () => {
      controller.abort()
      window.clearTimeout(timer)
    }
  }, [id, state])

  async function submitEnrollment(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy || !invitation || !verified?.email) return

    const form = new FormData(event.currentTarget)
    setError(null)
    setBusy('request')
    try {
      requestId.current ??= crypto.randomUUID()
      const id = await requestEnrollment({
        name: String(form.get('name')).trim(),
        email: verified.email,
        password: String(form.get('password')),
        invitation,
        requestId: requestId.current,
      })
      storeReceipt(id)
      setEnrollment({ id, state: 'pending' })
      navigate('/cadastro', { replace: true })
    } catch (error) {
      if (isHttpError(error) && error.status === 403) {
        setVerification({ token: invitation, email: null })
        setError(invalidInvitationMessage)
      } else {
        setError(isHttpError(error) && error.status === 400
          ? 'Confira o nome e a senha informados.'
          : errorMessage(error))
      }
    } finally {
      setBusy(null)
    }
  }

  async function submitCode(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!id || busy) return

    const form = event.currentTarget
    const code = String(new FormData(form).get('code'))
    setError(null)
    setResent(false)
    setBusy('confirm')
    try {
      const state = await confirmEnrollment(id, code)
      setEnrollment({ id, state })
    } catch (error) {
      // The server may have committed the confirmation before the response was interrupted.
      const current = await getEnrollmentState(id).catch(() => 'pending' as const)
      if (current !== 'pending') setEnrollment({ id, state: current })
      else {
        form.reset()
        setError(isHttpError(error) && error.status === 400
          ? 'Não foi possível confirmar o código. Confira o código ou solicite um novo.'
          : errorMessage(error))
      }
    } finally {
      setBusy(null)
    }
  }

  async function resendCode() {
    if (!id || busy) return

    setError(null)
    setResent(false)
    setBusy('resend')
    try {
      await resendEnrollmentCode(id)
      setResent(true)
    } catch (error) {
      setError(errorMessage(error))
    } finally {
      setBusy(null)
    }
  }

  return (
    <>
      {!enrollment && !invitation && (
        <p className="mt-3 text-sm leading-6 text-slate-600">Abra o link de convite recebido para solicitar uma conta.</p>
      )}
      {!enrollment && invitation && !verified && (
        <p className="mt-3 text-sm leading-6 text-slate-600" role="status">Verificando o convite…</p>
      )}
      {!enrollment && verified?.email && (
        <form className="mt-6 space-y-5" onChange={() => { requestId.current = null }} onSubmit={submitEnrollment}>
          <label className="block text-sm font-medium text-slate-700" htmlFor="enrollment-name">
            Nome completo
            <input autoComplete="name" autoFocus className={inputStyle} disabled={busy !== null}
              id="enrollment-name" maxLength={200} name="name" required />
          </label>
          <label className="block text-sm font-medium text-slate-700" htmlFor="enrollment-email">
            E-mail
            <input className={`${inputStyle} bg-slate-100`} id="enrollment-email" readOnly
              type="email" value={verified.email} />
          </label>
          <div>
            <label className="block text-sm font-medium text-slate-700" htmlFor="enrollment-password">Senha</label>
            <input aria-describedby="enrollment-password-help" autoComplete="new-password" className={inputStyle} disabled={busy !== null}
              id="enrollment-password" maxLength={128} minLength={15} name="password" required type="password" />
            <p className="mt-2 text-sm text-slate-600" id="enrollment-password-help">Use de 15 a 128 caracteres.</p>
          </div>
          <button className={primaryStyle} disabled={busy !== null} type="submit">
            {busy === 'request' ? 'Enviando…' : 'Enviar inscrição'}
          </button>
        </form>
      )}

      {state === 'pending' && (
        <>
          <p className="mt-3 text-sm leading-6 text-slate-600">{deliveryMessage}</p>
          <form className="mt-6 space-y-5" onSubmit={submitCode}>
            <div>
              <label className="block text-sm font-medium text-slate-700" htmlFor="enrollment-code">Código de confirmação</label>
              <input aria-describedby="enrollment-code-help" autoComplete="one-time-code" autoFocus className={inputStyle} disabled={busy !== null} id="enrollment-code"
                inputMode="numeric" maxLength={6} name="code" pattern="[0-9]{6}" required />
              <p className="mt-2 text-sm text-slate-600" id="enrollment-code-help">O código de seis dígitos vale por 10 minutos.</p>
            </div>
            <button className={primaryStyle} disabled={busy !== null} type="submit">
              {busy === 'confirm' ? 'Confirmando…' : 'Confirmar código'}
            </button>
          </form>
          <div className="mt-5 flex flex-wrap gap-x-4 gap-y-2 text-sm">
            <button className={linkStyle} disabled={busy !== null} onClick={() => void resendCode()} type="button">
              {busy === 'resend' ? 'Solicitando…' : 'Reenviar código'}
            </button>
            <button className={linkStyle} disabled={busy !== null} onClick={() => {
              storeReceipt(null)
              requestId.current = null
              setEnrollment(null)
              setError(null)
              setResent(false)
            }} type="button">Usar outro convite</button>
          </div>
          {resent && (
            <p className="mt-3 text-sm leading-6 text-slate-600" role="status">Reenvio solicitado. Se receber um novo código, use o mais recente.</p>
          )}
        </>
      )}

      {state === 'checking' && <p className="mt-3 text-sm leading-6 text-slate-600" role="status">Consultando sua inscrição…</p>}

      {state === 'provisioning' && (
        <div className="mt-5 rounded-lg bg-slate-50 p-4 text-sm leading-6 text-slate-700" role="status">
          <p className="font-semibold">Conta em preparação</p>
          <p className="mt-1">Seu código foi confirmado. Você poderá entrar assim que seu ambiente estiver pronto.</p>
        </div>
      )}

      {state === 'active' && (
        <>
          <p className="mt-3 text-sm leading-6 text-slate-700" role="status">
            Sua conta está pronta. Entre com o e-mail e a senha da inscrição.
          </p>
          <Link className={`${primaryStyle} mt-6`} onClick={() => storeReceipt(null)} to="/login">Ir para o login</Link>
        </>
      )}

      {error && <p className="mt-4 rounded-lg bg-red-50 px-3 py-2 text-sm text-red-700" role="alert">{error}</p>}

      <div className="mt-6 flex flex-wrap gap-x-4 gap-y-2 text-sm">
        {state !== 'active' && <Link className={linkStyle} to="/login">Voltar ao login</Link>}
        <Link
          className={linkStyle}
          to={{ pathname: '/conhecer', hash: !enrollment && invitation ? `#${new URLSearchParams({ convite: invitation })}` : undefined }}
        >
          Ver demonstração e planos
        </Link>
      </div>
    </>
  )
}

export function EnrollmentPage() {
  const enabled = useEnrollmentAvailability()
  const { hash } = useLocation()
  const invitation = new URLSearchParams(hash.slice(1)).get('convite') || null

  return (
    <AuthCard title="Solicitar conta">
      {enabled === null && <p className="mt-3 text-sm leading-6 text-slate-600" role="status">Verificando disponibilidade…</p>}
      {enabled === false && (
        <>
          <p className="mt-3 text-sm leading-6 text-slate-600" role="status">Inscrições indisponíveis no momento.</p>
          <Link className={`${linkStyle} mt-6 inline-block text-sm`} to="/login">Voltar ao login</Link>
        </>
      )}
      {enabled && <EnrollmentJourney invitation={invitation} />}
    </AuthCard>
  )
}
