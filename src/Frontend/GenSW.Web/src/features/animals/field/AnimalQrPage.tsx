import { Link, Navigate, useLocation } from 'react-router-dom'
import { useRecordDetails } from '../../../shared/details/useRecordDetails'
import { isAnimalQrToken } from './animalQrNavigation'
import { resolveAnimalQr } from './animalQrService'

export function AnimalQrPage() {
  const token = useLocation().hash.slice(1)
  return <AnimalQrLookup key={token} token={isAnimalQrToken(token) ? token : undefined} />
}

function AnimalQrLookup({ token }: { token?: string }) {
  const { record: id, state, retry } = useRecordDetails(token, resolveAnimalQr)
  if (id) return <Navigate replace to={`/animais/${id}`} />

  return <main className="mx-auto max-w-lg p-6 sm:p-10">
    <h1 className="text-2xl font-bold text-slate-900">Abrir cadastro pelo QR Code</h1>
    {state === 'loading' ? <p className="mt-4 text-slate-600" role="status">Verificando o código…</p> : <>
      <p className="mt-4 text-slate-700" role="alert">{state === 'error'
        ? 'Não foi possível verificar o código agora.'
        : 'Este código não está disponível para a conta atual.'}</p>
      <div className="mt-5 flex flex-wrap gap-3">
        {state === 'error' && <button className="button-secondary" onClick={retry} type="button">Tentar novamente</button>}
        <Link className="button-secondary" to="/animais">Voltar para Animais</Link>
      </div>
    </>}
  </main>
}
