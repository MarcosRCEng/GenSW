import { Link, useOutletContext } from 'react-router-dom'
import type { AccountLicense } from '../services/licenseService'
import { useAuth } from '../hooks/useAuth'
import { ModuleNavigation } from '../navigation/ModuleNavigation'
import { PageHeader } from '../../../shared/layout/PageHeader'

const licenseStatus: Record<AccountLicense['status'], string> = {
  compatibility: 'Acesso existente preservado',
  active: 'Piloto ativo',
  pending: 'Aguardando liberação',
  revoked: 'Acesso revogado',
  unavailable: 'Licença indisponível',
}

export function AuthenticatedHomePage() {
  const { user } = useAuth()
  const license = useOutletContext<AccountLicense>()

  if (!user) {
    return null
  }

  return (
    <main className="mx-auto min-h-screen max-w-7xl px-4 py-8 sm:px-6 lg:px-8">
      <PageHeader title="ERP agropecuário modular" />

      <div className="mt-8 rounded-2xl border border-slate-200 bg-white p-5 sm:p-6">
        <p className="break-words text-xl font-semibold text-slate-900">Olá, {user.nome}</p>
        <p className="mt-2 break-words text-sm text-slate-600">Usuário: {user.userName}</p>
        <h2 className="mt-4 text-base font-semibold text-slate-900">Licença da conta</h2>
        <p className="mt-1 text-sm text-slate-700">{licenseStatus[license.status]}</p>
        {license.modules.length === 0 && <p className="mt-1 text-sm text-slate-700">Nenhum módulo liberado.</p>}
        <Link className="mt-4 inline-block text-sm font-semibold text-emerald-800 underline underline-offset-4" to="/conhecer">
          Ver demonstração e planos
        </Link>
      </div>

      {license.modules.length > 0 && <ModuleNavigation allowedModules={license.status === 'compatibility' ? undefined : license.modules} />}
    </main>
  )
}
