import { useMemo } from 'react'
import { Link, useLocation, useParams } from 'react-router-dom'
import qrcode from 'qrcode-generator'
import { DetailsPage } from '../../../shared/details/DetailsPage'
import { parentReturnState, recordEditState } from '../../../shared/details/listNavigation'
import { useRecordDetails } from '../../../shared/details/useRecordDetails'
import { getEspecieById } from '../../species/services/speciesService'
import { getAnimalById } from '../services/animalsService'
import type { Animal } from '../types/animals'
import { animalQrDestination } from './animalQrNavigation'
import { getAnimalQrToken } from './animalQrService'
import './AnimalFieldSheetPage.css'

export function AnimalFieldSheetPage() {
  const { id } = useParams<{ id: string }>()
  return <AnimalFieldSheetRecord key={id} id={id} />
}

function AnimalFieldSheetRecord({ id }: { id?: string }) {
  const { record: animal, state, retry } = useRecordDetails(id, getAnimalById)
  const parentPath = id ? `/animais/${id}` : '/animais'

  return <DetailsPage title="Ficha de campo" listPath={parentPath} listLabel={id ? 'o cadastro' : 'Animais'} state={state} onRetry={retry}>
    {animal && <AnimalFieldSheet animal={animal} />}
  </DetailsPage>
}

function AnimalFieldSheet({ animal }: { animal: Animal }) {
  const { record: token, state, retry } = useRecordDetails(animal.id, getAnimalQrToken)
  const location = useLocation()
  const parentPath = `/animais/${animal.id}`
  const editPath = `${parentPath}/editar`
  const editStateFor = (section: string) => recordEditState(
    parentReturnState(location.state, parentPath, { section }), '/animais', parentPath,
  )
  const { record: species, state: speciesState, retry: retrySpecies } = useRecordDetails(animal.sexo === 2 ? animal.especieId : undefined, getEspecieById)
  const includeEggWeight = species?.ovipara === true
  const qrUrl = token ? new URL(animalQrDestination(token), window.location.origin).href : undefined
  const qrImage = useMemo(() => {
    if (!qrUrl) return undefined
    const code = qrcode(0, 'M')
    code.addData(qrUrl)
    code.make()
    const svg = code.createSvgTag({ scalable: true }).replace('<svg ', '<svg shape-rendering="crispEdges" ')
    return `data:image/svg+xml;charset=utf-8,${encodeURIComponent(svg)}`
  }, [qrUrl])
  const fileCode = animal.codigoInterno.replace(/[^\p{L}\p{N}_-]+/gu, '-')

  if (!qrUrl || !qrImage) {
    if (state === 'loading') return <p role="status">Gerando QR Code…</p>
    return <div className="space-y-3">
      <p role="alert">Não foi possível gerar o QR Code para este cadastro.</p>
      <button className="button-secondary" type="button" onClick={retry}>Tentar novamente</button>
    </div>
  }

  if (animal.sexo === 2 && speciesState !== 'ready') {
    if (speciesState === 'loading') return <p role="status">Preparando campos da ficha…</p>
    return <div className="space-y-3">
      <p role="alert">Não foi possível consultar os dados da espécie.</p>
      <button className="button-secondary" type="button" onClick={retrySpecies}>Tentar novamente</button>
    </div>
  }

  return <>
    <div className="animal-field-tools flex flex-wrap gap-3">
      <button className="button-primary" type="button" onClick={() => window.print()}>Imprimir ficha</button>
      <a className="button-secondary" download={`qr-${fileCode}.svg`} href={qrImage}>Baixar QR Code</a>
      <Link className="button-secondary" to={editPath} state={editStateFor('pesagens')}>Lançar pesagem</Link>
      {includeEggWeight && <Link className="button-secondary" to={editPath} state={editStateFor('producoes-ovos')}>Lançar postura</Link>}
    </div>
    <article className="animal-field-sheet" aria-label="Prévia da ficha de campo">
      <header className="animal-field-header">
        <div>
          <p className="animal-field-brand">GenSW</p>
          <h2>Ficha de campo</h2>
          <p className="animal-field-animal">{animal.codigoInterno}{animal.nome ? ` · ${animal.nome}` : ''}</p>
          <p>{animal.especie.nomeComum}</p>
        </div>
        <a href={qrUrl} aria-label="Abrir este cadastro pelo QR Code">
          <img src={qrImage} alt="QR Code do cadastro" width="160" height="160" />
        </a>
      </header>
      <p className="animal-field-instructions">Uma observação por linha. Escreva em letra de forma e use gramas para os pesos.</p>
      <table className="animal-field-table">
        <thead><tr><th>Data<br /><small>dd/mm/aaaa</small></th><th>Peso do animal<br />(g)</th>{includeEggWeight && <th>Peso do ovo<br />(g)</th>}<th>Observação</th></tr></thead>
        <tbody>{Array.from({ length: 10 }, (_, row) => <tr key={row}>
          <td /><td />{includeEggWeight && <td />}<td />
        </tr>)}</tbody>
      </table>
      <footer className="animal-field-footer">
        <p>Aponte a câmera para o QR Code para acessar o cadastro no GenSW.</p>
        <small>Ficha de campo · v1</small>
      </footer>
    </article>
  </>
}
