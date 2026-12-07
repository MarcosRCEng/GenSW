import { useEffect, useMemo, useState } from 'react'
import { Link, useLocation } from 'react-router-dom'
import { AppShell } from '../../../shared/layout/AppShell'
import { subscribeToLicenseAccessDenied } from '../../../shared/http/licenseAccess'
import { activeNavigation } from '../navigation/modules'
import { getAccountLicense, type AccountLicense } from '../services/licenseService'

export function LicensedApp() {
  const { pathname, search, hash } = useLocation()
  const location = useMemo(() => ({ pathname, search, hash }), [pathname, search, hash])
  const [attempt, setAttempt] = useState(0)
  const [deniedAt, setDeniedAt] = useState<typeof location>()
  const denied = deniedAt === location
  const [result, setResult] = useState<{
    location: typeof location
    attempt: number
    denied: boolean
    license: AccountLicense | null
  }>()

  useEffect(() => subscribeToLicenseAccessDenied(() => setDeniedAt(location)), [location])

  useEffect(() => {
    const check = new AbortController()
    void getAccountLicense(check.signal)
      .then((license) => {
        if (!check.signal.aborted) setResult({ location, attempt, denied, license })
      })
      .catch(() => {
        if (!check.signal.aborted) setResult({ location, attempt, denied, license: null })
      })
    return () => check.abort()
  }, [location, attempt, denied])

  const current = result?.location === location && result.attempt === attempt && result.denied === denied ? result : undefined
  const license = current?.license
  const module = activeNavigation(location.pathname.toLowerCase())?.module
  const home = location.pathname === '/'
  const blocked = denied || (!home && license?.status !== 'compatibility' &&
    (!module || !license?.modules.includes(module.id)))

  function retry() {
    setDeniedAt(undefined)
    setAttempt((previous) => previous + 1)
  }

  const feedback = !current && !denied ? (
    <p className="p-6" role="status">Consultando licença…</p>
  ) : current && !license ? (
    <main className="space-y-4 p-6">
      <h1 className="text-xl font-semibold">Licença indisponível</h1>
      <p role="alert">Não foi possível consultar a licença da conta.</p>
      <button type="button" className="gensw-primary-action" onClick={retry}>Tentar novamente</button>
    </main>
  ) : blocked ? (
    <main className="space-y-4 p-6">
      <h1 className="text-xl font-semibold">Acesso bloqueado pela licença</h1>
      <p role="alert">A licença da sua conta não permite acessar este recurso.</p>
      <Link className="font-semibold text-emerald-800 underline" to="/">Consultar situação da licença</Link>
    </main>
  ) : undefined

  const navigationLicense = current ? current.license : denied ? null : result?.license ?? null
  return <AppShell license={navigationLicense} feedback={feedback} />
}
