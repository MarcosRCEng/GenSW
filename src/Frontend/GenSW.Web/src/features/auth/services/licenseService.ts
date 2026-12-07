import { httpRequest } from '../../../shared/http/httpClient'
import { InvalidApiResponseError } from '../../../shared/http/httpErrors'

const statuses = ['compatibility', 'active', 'pending', 'revoked', 'unavailable'] as const

export type AccountLicense = {
  accountId: string
  catalogRevision: number
  revision: number
  status: typeof statuses[number]
  modules: readonly string[]
}

export async function getAccountLicense(signal: AbortSignal): Promise<AccountLicense> {
  const value = await httpRequest<Partial<AccountLicense> | null>('/auth/license', { authenticated: true, signal })
  if (!value || !statuses.some((status) => status === value.status) ||
      !Array.isArray(value.modules) || value.modules.some((module) => typeof module !== 'string') ||
      typeof value.accountId !== 'string' ||
      !Number.isSafeInteger(value.catalogRevision) || !Number.isSafeInteger(value.revision)) {
    throw new InvalidApiResponseError('A API retornou uma licença inválida.')
  }
  return value as AccountLicense
}
