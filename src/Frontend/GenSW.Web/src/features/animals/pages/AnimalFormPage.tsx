import { DetailStatus } from '../../../shared/details/DetailsPage'
import { formReturnTarget, listReturnState, readParentReturnState, savedRecordState } from '../../../shared/details/listNavigation'
import { useRecordDetails } from '../../../shared/details/useRecordDetails'
import { useUnsavedChanges } from '../../../shared/navigation/useUnsavedChanges'
import { PageHeader } from '../../../shared/layout/PageHeader'
import { WeightsPanel } from '../evolution/WeightsPanel'
import { ImageGallery } from '../evolution/ImageGallery'
import { useEffect, useState, type FormEvent, type ReactNode } from 'react'
import { Link, useLocation, useNavigate, useOutletContext, useParams } from 'react-router-dom'
import { isHttpError } from '../../../shared/http/httpErrors'
import type { AccountLicense } from '../../auth/services/licenseService'
import { listRacas } from '../../breeds/services/breedsService'
import type { Raca } from '../../breeds/types/breeds'
import { getEspecieById, initializeAnimalSpecies, listEspecies } from '../../species/services/speciesService'
import type { Especie } from '../../species/types/species'
import { listVariedades } from '../../varieties/services/varietiesService'
import type { Variedade } from '../../varieties/types/varieties'
import { createAnimal, getAnimalById, updateAnimal } from '../services/animalsService'
import type { Animal, EscopoAnimal, SexoAnimal } from '../types/animals'
import { AnimalIdentificationsPanel } from '../identifications/components/AnimalIdentificationsPanel'
import { AnimalRegistrationsPanel } from '../registrations/components/AnimalRegistrationsPanel'
import { AnimalFiliationsPanel } from '../filiations/components/AnimalFiliationsPanel'
import { AnimalEggProductionPanel } from '../egg-production/AnimalEggProductionPanel'
import { AnimalPropertiesPanel } from '../../properties/AnimalPropertiesPanel'
import { AnimalRecordTabs } from '../components/AnimalRecordTabs'

type LoadState = 'loading' | 'ready' | 'not-found' | 'error'
const CATALOG_PAGE_SIZE = 100

async function loadAllActive<T>(load: (params: { page: number; pageSize: number; ativo: boolean }) => Promise<{ items: T[]; totalPages: number }>): Promise<T[]> {
  const loaded: T[] = []
  let page = 1
  let totalPages = 1
  do {
    const response = await load({ page, pageSize: CATALOG_PAGE_SIZE, ativo: true })
    loaded.push(...response.items)
    totalPages = response.totalPages
    page += 1
  } while (page <= totalPages)
  return loaded
}

function normalizeText(value: string) { return value.trim().replace(/\s+/g, ' ') }
function label(name: string, ativo: boolean) { return ativo ? name : `${name} (inativa)` }
function appendCurrent<T extends { id: string; ativo: boolean }>(items: T[], current: T | null): T[] {
  return current && !current.ativo ? [...items.filter((item) => item.id !== current.id), current] : items
}

export function AnimalFormPage() {
  const { id } = useParams<{ id: string }>()
  return <AnimalForm id={id} key={id} />
}

function AnimalForm({ id }: { id?: string }) {
  const navigate = useNavigate()
  const location = useLocation()
  const pilot = useOutletContext<AccountLicense | null>()?.status === 'active'
  const isEdit = id !== undefined
  const detailPath = id ? `/animais/${id}` : undefined
  const returnTarget = formReturnTarget(location.state, '/animais', detailPath)
  const initialSection = detailPath ? readParentReturnState(location.state, detailPath)?.parentReturn.section : undefined
  const listState = listReturnState(location.state, '/animais')
  const [dirty, setDirty] = useState(false)
  const { markSaved } = useUnsavedChanges(dirty)
  const [loadState, setLoadState] = useState<LoadState>('loading')
  const [retryKey, setRetryKey] = useState(0)
  const [currentAnimal, setCurrentAnimal] = useState<Animal | null>(null)
  const [species, setSpecies] = useState<Especie[]>([])
  const [breeds, setBreeds] = useState<Raca[]>([])
  const [varieties, setVarieties] = useState<Variedade[]>([])
  const [codigoInterno, setCodigoInterno] = useState('')
  const [codigoTouched, setCodigoTouched] = useState(false)
  const [nome, setNome] = useState('')
  const [especieId, setEspecieId] = useState('')
  const [racaId, setRacaId] = useState('')
  const [variedadeId, setVariedadeId] = useState('')
  const [sexo, setSexo] = useState<SexoAnimal>(3)
  const [dataNascimento, setDataNascimento] = useState('')
  const [escopo, setEscopo] = useState<EscopoAnimal>(1)
  const [codigoError, setCodigoError] = useState(false)
  const [especieError, setEspecieError] = useState(false)
  const [classificationError, setClassificationError] = useState(false)
  const [saveError, setSaveError] = useState<string | null>(null)
  const [isSaving, setIsSaving] = useState(false)

  useEffect(() => {
    let current = true
    const load = async () => {
      setLoadState('loading'); setSaveError(null); setCurrentAnimal(null)
      let animal: Animal | null = null
      if (id) {
        try { animal = await getAnimalById(id) }
        catch (error: unknown) { if (current) setLoadState(isHttpError(error) && error.status === 404 ? 'not-found' : 'error'); return }
      }
      try {
        const [activeSpecies, activeBreeds, activeVarieties] = await Promise.all([loadAllActive(listEspecies), loadAllActive(listRacas), loadAllActive(listVariedades)])
        if (!current) return
        const historicalSpecies = animal && !animal.especie.ativo ? { id: animal.especie.id, nomeComum: animal.especie.nomeComum, nomeCientifico: null, ativo: false, createdAtUtc: animal.createdAtUtc, updatedAtUtc: animal.updatedAtUtc } : null
        const historicalBreed = animal?.raca && !animal.raca.ativo ? { id: animal.raca.id, especieId: animal.especieId, nome: animal.raca.nome, ativo: false, createdAtUtc: animal.createdAtUtc, updatedAtUtc: animal.updatedAtUtc, especie: { id: animal.especieId, nomeComum: animal.especie.nomeComum, ativo: animal.especie.ativo } } : null
        const historicalVariety = animal?.variedade && !animal.variedade.ativo ? { id: animal.variedade.id, especieId: animal.especieId, nome: animal.variedade.nome, ativo: false, createdAtUtc: animal.createdAtUtc, updatedAtUtc: animal.updatedAtUtc, especie: { id: animal.especieId, nomeComum: animal.especie.nomeComum, ativo: animal.especie.ativo } } : null
        setSpecies(appendCurrent(activeSpecies, historicalSpecies)); setBreeds(appendCurrent(activeBreeds, historicalBreed)); setVarieties(appendCurrent(activeVarieties, historicalVariety))
        setCurrentAnimal(animal); setCodigoInterno(animal?.codigoInterno ?? ''); setNome(animal?.nome ?? ''); setEspecieId(animal?.especieId ?? ''); setRacaId(animal?.racaId ?? ''); setVariedadeId(animal?.variedadeId ?? ''); setSexo(animal?.sexo ?? 3); setDataNascimento(animal?.dataNascimento ?? ''); setEscopo(animal?.escopo ?? 1)
        setLoadState('ready')
      } catch { if (current) setLoadState('error') }
    }
    void load()
    return () => { current = false }
  }, [id, retryKey])

  const selectedBreed = breeds.find((item) => item.id === racaId)
  const selectedVariety = varieties.find((item) => item.id === variedadeId)
  const breedIncompatible = racaId !== '' && (!selectedBreed || selectedBreed.especieId !== especieId)
  const varietyIncompatible = variedadeId !== '' && (!selectedVariety || selectedVariety.especieId !== especieId)
  const visibleBreeds = breeds.filter((item) => item.especieId === especieId || item.id === racaId)
  const visibleVarieties = varieties.filter((item) => item.especieId === especieId || item.id === variedadeId)

  const handleSubmit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    if (isSaving || loadState !== 'ready') return
    const normalizedCode = normalizeText(codigoInterno)
    const selectedSpecies = species.find((item) => item.id === especieId)
    const currentInactiveSpecies = isEdit && currentAnimal?.especieId === especieId && currentAnimal.especie.ativo === false
    const invalidCode = (isEdit && normalizedCode.length === 0) || (!isEdit && codigoTouched && normalizedCode.length === 0)
    const invalidSpecies = !selectedSpecies || (!selectedSpecies.ativo && !currentInactiveSpecies)
    const invalidClassifications = breedIncompatible || varietyIncompatible || (selectedBreed !== undefined && !selectedBreed.ativo && currentAnimal?.racaId !== selectedBreed.id) || (selectedVariety !== undefined && !selectedVariety.ativo && currentAnimal?.variedadeId !== selectedVariety.id)
    setCodigoError(invalidCode); setEspecieError(invalidSpecies); setClassificationError(invalidClassifications); setSaveError(null)
    if (invalidCode || invalidSpecies || invalidClassifications) return

    const common = { nome: normalizeText(nome) || null, especieId, racaId: racaId || null, variedadeId: variedadeId || null, sexo, dataNascimento: dataNascimento || null, escopo }
    const request = isEdit ? { codigoInterno: normalizedCode, ...common } : normalizedCode ? { codigoInterno: normalizedCode, ...common } : common
    setIsSaving(true)
    try {
      if (isEdit && id) await updateAnimal(id, request as Parameters<typeof updateAnimal>[1])
      else await createAnimal(request)
      markSaved(); setDirty(false); navigate(returnTarget.to, { state: savedRecordState(returnTarget.state, returnTarget.to) })
    } catch (error: unknown) {
      if (isHttpError(error) && error.status === 409) setSaveError(error.code ? error.detail || 'Alteração incompatível com filiação/pesagens existentes.' : 'Já existe um animal com esse código interno.')
      else if (isHttpError(error) && error.status === 404) setSaveError('Animal ou classificação não encontrada.')
      else if (isHttpError(error) && error.status === 400) setSaveError('Os dados informados para o animal são inválidos.')
      else setSaveError('Não foi possível salvar o animal.')
    } finally { setIsSaving(false) }
  }

  const control = 'mt-1 w-full rounded-lg border border-slate-300 bg-white px-3 py-2 text-slate-900 focus:border-emerald-600 focus:outline-none focus:ring-2 focus:ring-emerald-600/20 disabled:cursor-not-allowed disabled:bg-slate-100'
  const backLink = <Link className="inline-flex rounded-lg border border-slate-300 bg-white px-4 py-2 text-sm font-semibold text-slate-700" to={listState?.list.path ?? '/animais'} state={listState}>Voltar para Animais</Link>
  if (loadState === 'loading') return <main className="flex min-h-screen items-center justify-center bg-slate-50 px-6"><p role="status">Carregando {isEdit ? 'animal' : 'catálogos'}…</p></main>
  if (isEdit && loadState === 'not-found') return <main className="min-h-screen bg-slate-50 px-4 py-8"><section className="mx-auto max-w-2xl rounded-2xl border border-slate-200 bg-white p-8 shadow-sm"><h1>Animal não encontrado.</h1>{backLink}</section></main>
  if (loadState === 'error') return <main className="min-h-screen bg-slate-50 px-4 py-8"><section className="mx-auto max-w-2xl rounded-2xl border border-slate-200 bg-white p-8 text-center shadow-sm"><p role="alert">Não foi possível carregar {isEdit ? 'o animal' : 'os catálogos'}.</p><button onClick={() => setRetryKey((key) => key + 1)} type="button">Tentar novamente</button></section></main>

  const generalForm = <form className="max-w-2xl space-y-6 rounded-2xl border border-slate-200 bg-white p-6 shadow-sm" noValidate onChangeCapture={() => setDirty(true)} onSubmit={handleSubmit}>
    <div><label className="text-sm font-medium text-slate-700" htmlFor="animal-code">Código interno</label><input aria-invalid={codigoError} className={control} id="animal-code" onChange={(event) => { setCodigoInterno(event.target.value); setCodigoTouched(true); setCodigoError(false) }} onFocus={() => setCodigoTouched(true)} type="text" value={codigoInterno} />{!isEdit && !codigoTouched && codigoInterno === '' ? <p className="mt-1 text-sm text-slate-600">O código será gerado automaticamente se permanecer vazio.</p> : null}{codigoError ? <p className="mt-1 text-sm text-red-700">Informe um código interno não vazio.</p> : null}</div>
    <div><label className="text-sm font-medium text-slate-700" htmlFor="animal-name">Nome</label><input className={control} id="animal-name" maxLength={200} onChange={(event) => setNome(event.target.value)} type="text" value={nome} /></div>
    <div><label className="text-sm font-medium text-slate-700" htmlFor="animal-species">Espécie</label><select aria-invalid={especieError} className={control} id="animal-species" onChange={(event) => { setEspecieId(event.target.value); setEspecieError(false); setClassificationError(false) }} required value={especieId}><option value="">Selecione uma espécie</option>{species.map((item) => <option key={item.id} value={item.id}>{label(item.nomeComum, item.ativo)}</option>)}</select>{especieError ? <p className="mt-1 text-sm text-red-700">Selecione uma espécie ativa.</p> : null}</div>
    <div><label className="text-sm font-medium text-slate-700" htmlFor="animal-breed">Raça</label><select className={control} id="animal-breed" onChange={(event) => { setRacaId(event.target.value); setClassificationError(false) }} value={racaId}><option value="">Nenhuma</option>{visibleBreeds.map((item) => <option key={item.id} value={item.id}>{label(item.nome, item.ativo)}</option>)}</select>{breedIncompatible ? <p className="mt-1 text-sm text-amber-700">A raça selecionada não pertence à espécie selecionada.</p> : null}</div>
    <div><label className="text-sm font-medium text-slate-700" htmlFor="animal-variety">Variedade</label><select className={control} id="animal-variety" onChange={(event) => { setVariedadeId(event.target.value); setClassificationError(false) }} value={variedadeId}><option value="">Nenhuma</option>{visibleVarieties.map((item) => <option key={item.id} value={item.id}>{label(item.nome, item.ativo)}</option>)}</select>{varietyIncompatible ? <p className="mt-1 text-sm text-amber-700">A variedade selecionada não pertence à espécie selecionada.</p> : null}{classificationError ? <p className="mt-1 text-sm text-red-700">Corrija ou limpe as classificações incompatíveis.</p> : null}</div>
    <div><label className="text-sm font-medium text-slate-700" htmlFor="animal-sex">Sexo</label><select className={control} id="animal-sex" onChange={(event) => setSexo(Number(event.target.value) as SexoAnimal)} value={sexo}><option value="1">Macho</option><option value="2">Fêmea</option><option value="3">Indeterminado</option></select></div>
    <div><label className="text-sm font-medium text-slate-700" htmlFor="animal-scope">Escopo</label><select className={control} id="animal-scope" onChange={(event) => setEscopo(Number(event.target.value) as EscopoAnimal)} value={escopo}><option value="1">Operacional</option><option value="2">Referência</option></select></div>
    <div><label className="text-sm font-medium text-slate-700" htmlFor="animal-birth-date">Data de nascimento</label><input className={control} id="animal-birth-date" onChange={(event) => setDataNascimento(event.target.value)} type="date" value={dataNascimento} /></div>
    {!isEdit && <p className="text-sm text-slate-600">A propriedade é opcional. Após salvar, você pode vincular uma unidade física na edição do animal.</p>}{saveError ? <p className="text-sm font-medium text-red-700" role="alert">{saveError}</p> : null}<div className="flex flex-wrap gap-3"><button className="rounded-lg bg-emerald-700 px-4 py-2 text-sm font-semibold text-white disabled:opacity-60" disabled={isSaving || (!isEdit && species.length === 0)} type="submit">{isSaving ? 'Salvando…' : 'Salvar'}</button><Link className="rounded-lg border border-slate-300 bg-white px-4 py-2 text-sm font-semibold" to={returnTarget.to} state={returnTarget.state}>Cancelar</Link></div>
  </form>

  const pendingClassification = currentAnimal !== null && (
    especieId !== currentAnimal.especieId ||
    racaId !== (currentAnimal.racaId ?? '') ||
    sexo !== currentAnimal.sexo
  )
  return <main className="min-h-screen bg-slate-50 px-4 py-8 sm:px-6 lg:px-8">
    <div className={isEdit ? 'mx-auto max-w-5xl' : 'mx-auto max-w-2xl'}>
      <PageHeader
        title={isEdit ? 'Editar animal' : 'Novo animal'}
        context={currentAnimal && <span className="flex flex-wrap items-center gap-x-2 gap-y-1">
          <strong className="text-slate-900">{currentAnimal.nome || currentAnimal.codigoInterno}</strong>
          {currentAnimal.nome && <span>{currentAnimal.codigoInterno}</span>}
          <DetailStatus active={currentAnimal.ativo} />
        </span>}
        back={{ to: returnTarget.to, state: returnTarget.state, label: detailPath === returnTarget.to ? 'Voltar para animal' : 'Voltar para Animais' }}
      />
      <div className="mt-8 space-y-4">
        {!isEdit && !species.length && (
          pilot ? <InitialSpeciesForm
            controlClass={control}
            onReady={(initial) => { setSpecies([initial]); setEspecieId(initial.id) }}
            onReload={() => setRetryKey((key) => key + 1)}
          /> : <p>Cadastre uma espécie ativa em <Link className="underline" to="/especies">Espécies</Link> para continuar.</p>
        )}
        {currentAnimal ? <EditAnimalTabs
          animal={currentAnimal}
          generalForm={generalForm}
          initialSection={initialSection}
          pendingClassification={pendingClassification}
          speciesOviparous={species.find((item) => item.id === currentAnimal.especieId)?.ovipara}
        /> : (!pilot || species.length > 0) && generalForm}
      </div>
    </div>
  </main>
}

function InitialSpeciesForm({ controlClass, onReady, onReload }: {
  controlClass: string
  onReady: (species: Especie) => void
  onReload: () => void
}) {
  const [name, setName] = useState('')
  const [oviparous, setOviparous] = useState(false)
  const [pending, setPending] = useState(false)
  const [error, setError] = useState<string>()
  const [conflict, setConflict] = useState(false)

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (pending || !name.trim()) return
    setPending(true)
    setError(undefined)
    setConflict(false)
    try {
      onReady(await initializeAnimalSpecies(normalizeText(name), oviparous))
    } catch (failure) {
      if (isHttpError(failure) && failure.status === 409) {
        setConflict(true)
        setError(failure.detail || 'A espécie inicial não está disponível para cadastro.')
      } else {
        setError('Não foi possível cadastrar a espécie. Tente novamente.')
      }
    } finally {
      setPending(false)
    }
  }

  return <form className="space-y-4 rounded-2xl border border-slate-200 bg-white p-6" onSubmit={submit}>
    <h2 className="text-lg font-semibold">Espécie do primeiro animal</h2>
    <p>Cadastre a espécie que você usará no primeiro animal da conta.</p>
    <div>
      <label className="text-sm font-medium" htmlFor="initial-species-name">Nome comum da espécie</label>
      <input className={controlClass} id="initial-species-name" value={name}
        onChange={(event) => setName(event.target.value)} disabled={pending} required maxLength={200} />
    </div>
    <label className="flex items-center gap-2 text-sm">
      <input type="checkbox" checked={oviparous} onChange={(event) => setOviparous(event.target.checked)} disabled={pending} />
      Espécie ovípara
    </label>
    {error && <p role="alert" className="text-sm text-red-700">{error}</p>}
    <div className="flex flex-wrap gap-3">
      <button className="gensw-primary-action" type="submit" disabled={pending || !name.trim()}>Cadastrar espécie</button>
      {conflict && <button className="gensw-secondary-action" type="button" onClick={onReload}>Atualizar espécies</button>}
    </div>
  </form>
}

interface EditAnimalTabsProps {
  animal: Animal
  generalForm: ReactNode
  initialSection?: string
  pendingClassification: boolean
  speciesOviparous?: boolean
}

function EditAnimalTabs({ animal, generalForm, initialSection, pendingClassification, speciesOviparous }: EditAnimalTabsProps) {
  const speciesIdToCheck = animal.sexo === 2 && speciesOviparous === undefined ? animal.especieId : undefined
  const { record: species, state, retry } = useRecordDetails(speciesIdToCheck, getEspecieById)
  const showEggProduction = animal.sexo === 2 && (speciesOviparous ?? species?.ovipara) === true

  return <>
    {speciesIdToCheck && state !== 'ready' && state !== 'loading' && <div className="flex flex-wrap items-center gap-3 text-sm">
      <p role="alert">Não foi possível verificar se a aba Postura se aplica a este animal.</p>
      <button className="page-back" onClick={retry} type="button">Consultar espécie novamente</button>
    </div>}
    <AnimalRecordTabs initialSection={initialSection} panels={{
      ficha: generalForm,
      'producoes-ovos': showEggProduction ? <AnimalEggProductionPanel animalId={animal.id} /> : undefined,
      pesagens: <WeightsPanel animalId={animal.id} birth={animal.dataNascimento} />,
      genealogia: <AnimalFiliationsPanel animalId={animal.id} pendingClassification={pendingClassification} />,
      propriedade: <AnimalPropertiesPanel animalId={animal.id} />,
      identificacoes: <AnimalIdentificationsPanel animalId={animal.id} />,
      registros: <AnimalRegistrationsPanel animalId={animal.id} />,
      imagens: <ImageGallery ownerId={animal.id} kind="animais" />,
    }} />
  </>
}
