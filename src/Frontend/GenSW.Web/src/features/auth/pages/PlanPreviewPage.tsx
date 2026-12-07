import { useRef, useState, type MouseEvent } from 'react'
import { Link, useLocation } from 'react-router-dom'
import { navigationModules } from '../navigation/modules'
import {
  additionalModuleCents,
  additionalStorageCents,
  additionalStorageMb,
  demoRecords,
  formatPreviewPrice,
  formatPreviewStorage,
  freePreviewModuleIds,
  previewSeatCents,
  previewPlans,
  teamDiscountPercent,
  type PreviewPlan,
} from '../preview/catalog'

const modules = navigationModules.filter((module) => module.state === 'available')
const pill = 'rounded-full bg-emerald-100 px-2.5 py-1 text-xs font-semibold text-emerald-900'
const primary = 'inline-flex min-h-11 items-center justify-center rounded-md bg-emerald-800 px-4 py-2 text-sm font-semibold text-white hover:bg-emerald-900 focus-visible:outline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-emerald-700'
const input = 'mt-2 block w-full rounded-md border border-slate-400 bg-white px-3 py-2 text-slate-900 focus-visible:outline focus-visible:outline-2 focus-visible:outline-emerald-700'
type ModuleSelection = { moduleIds: string[]; extraModules: number }
type Team = { seats: number; activeSeat: number; selections: Partial<Record<number, ModuleSelection>> }

const emptySelection: ModuleSelection = { moduleIds: [], extraModules: 0 }

export function PlanPreviewPage() {
  const { hash } = useLocation()
  const invitation = new URLSearchParams(hash.slice(1)).get('convite')
  const demo = useRef<HTMLElement>(null)
  const showDemo = (event: MouseEvent<HTMLAnchorElement>) => {
    event.preventDefault()
    demo.current?.scrollIntoView()
    demo.current?.focus({ preventScroll: true })
  }

  const [plan, setPlan] = useState<PreviewPlan>(previewPlans[0])
  const [personalSelections, setPersonalSelections] = useState({
    gratis: emptySelection, individual: emptySelection,
  })
  const [storage, setStorage] = useState({ gratis: 0, individual: 0, empresarial: 0 })
  const [team, setTeam] = useState<Team>({ seats: 2, activeSeat: 1, selections: {} })
  const [demoModuleId, setDemoModuleId] = useState('animais')
  const [demoCode, setDemoCode] = useState<string | null>(null)
  const isTeam = plan.id === 'empresarial'
  const selection = plan.id === 'empresarial' ? team.selections[team.activeSeat] ?? emptySelection : personalSelections[plan.id]
  const { moduleIds, extraModules } = selection
  const extraStorage = storage[plan.id]
  const remainingModules = plan.includedModules + extraModules - moduleIds.length
  const records = demoRecords[demoModuleId] ?? []
  const selectedRecord = records.find((record) => record.code === demoCode)
  const modulePrice = isTeam ? previewSeatCents(plan, 1) - previewSeatCents(plan) : additionalModuleCents
  const seatChoices = Array.from({ length: team.seats }, (_, index) => index + 1)
  const seatCents = isTeam
    ? seatChoices.reduce((total, seat) => total + previewSeatCents(plan, team.selections[seat]?.extraModules), 0)
    : previewSeatCents(plan, extraModules)
  const monthlyCents = seatCents + extraStorage * additionalStorageCents
  const eligibleModules = plan.id === 'gratis' ? modules.filter((module) => freePreviewModuleIds.includes(module.id)) : modules
  const extraModuleOptions = eligibleModules.length - plan.includedModules

  function updateSelection(next: Partial<ModuleSelection>) {
    const updated = { ...selection, ...next }
    if (plan.id === 'empresarial') {
      setTeam({ ...team, selections: { ...team.selections, [team.activeSeat]: updated } })
    } else {
      setPersonalSelections({ ...personalSelections, [plan.id]: updated })
    }
  }

  function selectModule(id: string) {
    if (moduleIds.includes(id)) updateSelection({ moduleIds: moduleIds.filter((picked) => picked !== id) })
    else if (remainingModules > 0) updateSelection({ moduleIds: [...moduleIds, id] })
  }

  return (
    <main className="min-h-screen bg-[#f5f7f3] text-slate-900">
      <a className="sr-only focus:not-sr-only focus:absolute focus:z-30 focus:bg-white focus:px-4 focus:py-2" href="#demonstracao" onClick={showDemo}>
        Ir para a demonstração
      </a>
      <header className="border-b border-emerald-900/10 bg-white">
        <div className="mx-auto flex max-w-6xl items-center justify-between gap-4 px-4 py-4 sm:px-8">
          <span className="text-lg font-bold tracking-tight text-emerald-950">GenSW</span>
          <Link className="text-sm font-semibold text-emerald-900 underline underline-offset-4" to="/login">Acessar conta</Link>
        </div>
      </header>

      <div className="mx-auto grid max-w-6xl gap-10 px-4 pb-8 pt-6 sm:px-8 sm:pt-10">
        <section className="rounded-2xl bg-[#123228] px-6 py-9 text-white sm:px-10 sm:py-12">
          <h1 className="max-w-xl text-3xl font-bold leading-tight tracking-tight sm:text-5xl">Conheça o ERP agropecuário GenSW</h1>
          <p className="mt-4 max-w-xl text-sm leading-relaxed text-emerald-50 sm:text-base">
            Explore cadastros fictícios, compare os planos e simule a combinação de módulos para sua operação.
          </p>
          <a className="mt-6 inline-flex min-h-11 items-center rounded-md bg-emerald-100 px-4 py-2 text-sm font-semibold text-emerald-950 hover:bg-white" href="#demonstracao" onClick={showDemo}>
            Explorar demonstração
          </a>
        </section>

        <section aria-labelledby="demo-heading" className="scroll-mt-4 rounded-xl border border-slate-200 bg-white" id="demonstracao" ref={demo} tabIndex={-1}>
          <div className="flex flex-wrap items-center justify-between gap-3 border-b border-slate-200 px-4 py-4 sm:px-6">
            <h2 className="text-xl font-semibold tracking-tight" id="demo-heading">Demonstração</h2>
            <span className={pill}>Dados fictícios</span>
          </div>
          <div className="grid gap-4 p-4 sm:grid-cols-[minmax(10rem,15rem)_1fr] sm:p-6">
            <label className="text-sm font-medium">
              Módulo de demonstração
              <select className={input} onChange={(event) => { setDemoModuleId(event.target.value); setDemoCode(null) }} value={demoModuleId}>
                {modules.map((module) => <option key={module.id} value={module.id}>{module.name}</option>)}
              </select>
            </label>
            <div>
              <ul className="divide-y divide-slate-200 overflow-hidden rounded-lg border border-slate-200">
                {records.map((record) => (
                  <li key={record.code}>
                    <button
                      aria-expanded={demoCode === record.code}
                      className="flex w-full flex-wrap items-center justify-between gap-2 px-4 py-3 text-left hover:bg-emerald-50 focus-visible:outline focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-emerald-700"
                      onClick={() => setDemoCode(demoCode === record.code ? null : record.code)}
                      type="button"
                    >
                      <span>
                        <span className="block text-xs font-medium tracking-wide text-slate-600">{record.code}</span>
                        <span className="block text-sm font-semibold">{record.title}</span>
                      </span>
                      <span className={pill}>{record.status}</span>
                    </button>
                    {selectedRecord === record && (
                      <dl className="grid grid-cols-2 gap-3 border-t border-emerald-100 bg-emerald-50/60 px-4 py-3 text-sm">
                        {Object.entries(record.fields).map(([field, value]) => (
                          <div key={field}><dt className="text-slate-600">{field}</dt><dd className="font-medium">{value}</dd></div>
                        ))}
                      </dl>
                    )}
                  </li>
                ))}
              </ul>
              <p className="mt-2 text-sm text-slate-600">Selecione um registro para consultar os detalhes.</p>
            </div>
          </div>
        </section>

        <section aria-labelledby="plans-heading">
          <h2 className="text-2xl font-semibold tracking-tight" id="plans-heading">Escolha um plano</h2>
          <p className="mt-1 text-sm text-slate-600">Valores e limites ilustrativos para a simulação.</p>
          <fieldset className="mt-4 grid gap-3 sm:grid-cols-3">
            <legend className="sr-only">Planos do GenSW</legend>
            {previewPlans.map((option) => (
              <label key={option.id} className={`block cursor-pointer rounded-xl border p-4 focus-within:outline focus-within:outline-2 focus-within:outline-offset-2 focus-within:outline-emerald-700 ${plan.id === option.id ? 'border-emerald-700 bg-emerald-50' : 'border-slate-300 bg-white hover:border-emerald-700'}`}>
                <span className="flex items-center justify-between gap-2">
                  <span className="text-lg font-semibold">{option.name}</span>
                  <input checked={plan.id === option.id} className="size-4 accent-emerald-800" name="plano" onChange={() => setPlan(option)} type="radio" value={option.id} />
                </span>
                <span className="mt-1 block text-sm text-slate-600">{option.caption}</span>
                <span className="mt-3 block text-sm font-semibold">{formatPreviewPrice(previewSeatCents(option))}{option.id === 'empresarial' ? ' / usuário / mês' : ' / mês'}</span>
                <span className="mt-2 block text-sm">{formatPreviewStorage(option.storageMb)} de armazenamento · {option.includedModules} módulos</span>
                <span className="mt-1 block text-sm">{option.sessionsPerDay === null ? 'Sem limite diário de acessos ou tempo' : `${option.sessionsPerDay} acessos por dia`}</span>
                <span className="mt-1 block text-sm">{option.ads ? 'Com anúncios fixos' : 'Sem anúncios'}</span>
                {option.id === 'empresarial' && <span className="mt-1 block text-sm font-semibold text-emerald-900">{teamDiscountPercent}% menos por usuário</span>}
              </label>
            ))}
          </fieldset>
        </section>

        <section aria-labelledby="modules-heading">
          <h2 className="text-2xl font-semibold tracking-tight" id="modules-heading">Selecione os módulos</h2>
          {plan.id === 'empresarial' && (
            <p className="mt-1 text-sm text-slate-600">Escolha um usuário para configurar seus módulos. O armazenamento é compartilhado pela equipe.</p>
          )}
          {plan.id !== 'gratis' && (
            <div className="mt-4 grid items-start gap-3 rounded-lg border border-slate-200 bg-white p-4 text-sm font-medium sm:grid-cols-2 lg:grid-cols-4">
              {isTeam && (
                <>
                  <label>
                    Usuários
                    <select className={input} onChange={(event) => {
                      const seats = Number(event.target.value)
                      setTeam({ ...team, seats, activeSeat: Math.min(team.activeSeat, seats) })
                    }} value={team.seats}>
                      {Array.from({ length: 20 }, (_, index) => index + 1).map((count) => <option key={count} value={count}>{count}</option>)}
                    </select>
                  </label>
                  <label>
                    Configurar módulos de
                    <select className={input} onChange={(event) => setTeam({ ...team, activeSeat: Number(event.target.value) })} value={team.activeSeat}>
                      {seatChoices.map((seat) => <option key={seat} value={seat}>Usuário {seat}</option>)}
                    </select>
                  </label>
                </>
              )}
              <label>
                Módulos adicionais {plan.id === 'empresarial' ? 'por usuário' : ''}
                <select
                  className={input}
                  onChange={(event) => updateSelection({ extraModules: Number(event.target.value) })}
                  value={extraModules}
                >
                  {Array.from({ length: extraModuleOptions + 1 }, (_, count) => (
                    <option disabled={count + plan.includedModules < moduleIds.length} key={count} value={count}>{count}</option>
                  ))}
                </select>
                <span className="mt-1 block text-xs font-normal text-slate-600">
                  {formatPreviewPrice(modulePrice)} por módulo ao mês
                </span>
              </label>
              <label>
                Armazenamento adicional
                <select className={input} onChange={(event) => setStorage({ ...storage, [plan.id]: Number(event.target.value) })} value={extraStorage}>
                  {[0, 1, 2, 3, 4].map((count) => <option key={count} value={count}>{count} GB</option>)}
                </select>
                <span className="mt-1 block text-xs font-normal text-slate-600">{formatPreviewPrice(additionalStorageCents)} por GB ao mês</span>
              </label>
            </div>
          )}
          <fieldset className="mt-4 grid gap-2 sm:grid-cols-2">
            <legend className="sr-only">Módulos disponíveis</legend>
            {eligibleModules.map((module) => {
              const checked = moduleIds.includes(module.id)
              return (
                <label className={`flex items-start gap-3 rounded-lg border p-3 ${checked ? 'border-emerald-700 bg-emerald-50' : 'border-slate-200 bg-white'}`} key={module.id}>
                  <input checked={checked} className="mt-1 size-4 shrink-0 accent-emerald-800" disabled={!checked && remainingModules === 0}
                    name="modulos" onChange={() => selectModule(module.id)} type="checkbox" value={module.id} />
                  <span>
                    <span className="block text-sm font-semibold">{module.name}</span>
                    <span className="mt-1 block text-sm text-slate-600">{module.description}</span>
                  </span>
                </label>
              )
            })}
          </fieldset>
        </section>
      </div>

      <footer className="sticky bottom-0 z-10 border-t border-slate-300 bg-white pb-[env(safe-area-inset-bottom)] shadow-[0_-6px_24px_rgba(15,23,42,0.08)]">
        {plan.ads && (
          <aside aria-label="Anúncio demonstrativo" className="border-b border-emerald-100 bg-emerald-50 px-4 py-1 text-center text-xs text-emerald-950">
            Anúncio demonstrativo do plano Grátis
          </aside>
        )}
        <div className="mx-auto flex max-w-6xl flex-wrap items-center justify-between gap-2 px-4 py-2.5 sm:px-8">
          <div aria-label="Resumo da simulação" className="text-sm" role="status">
            <p className="font-semibold">{isTeam ? `Usuário ${team.activeSeat} · ` : ''}{remainingModules} {remainingModules === 1 ? 'módulo restante' : 'módulos restantes'} · {formatPreviewStorage(plan.storageMb + extraStorage * additionalStorageMb)}</p>
            <p className="text-slate-600">{formatPreviewPrice(monthlyCents)} / mês · simulação</p>
          </div>
          <Link
            className={primary}
            to={{ pathname: '/cadastro', hash: invitation ? `#${new URLSearchParams({ convite: invitation })}` : undefined }}
          >
            {invitation ? 'Voltar ao convite' : 'Já tenho convite'}
          </Link>
        </div>
      </footer>
    </main>
  )
}
