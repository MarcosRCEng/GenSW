import { httpRequest } from '../../../shared/http/httpClient'
import { InvalidApiResponseError } from '../../../shared/http/httpErrors'
import { isAnimalQrToken } from './animalQrNavigation'

export async function getAnimalQrToken(id: string): Promise<string> {
  const response = await httpRequest<{ token?: unknown }>(`/animais/${encodeURIComponent(id)}/qr`, { authenticated: true })
  if (!isAnimalQrToken(response?.token)) throw new InvalidApiResponseError()
  return response.token
}

export async function resolveAnimalQr(token: string): Promise<string> {
  const response = await httpRequest<{ animalId?: unknown }>('/animais/qr/resolver', {
    authenticated: true, method: 'POST', body: { token },
  })
  const id = response?.animalId
  if (typeof id !== 'string' || !/^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(id)) {
    throw new InvalidApiResponseError()
  }
  return id
}
