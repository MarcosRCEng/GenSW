import { httpRequest } from '../../../shared/http/httpClient'
import { InvalidApiResponseError } from '../../../shared/http/httpErrors'

export type EnrollmentState = 'pending' | 'provisioning' | 'active'

interface EnrollmentRequest {
  name: string
  email: string
  password: string
  invitation: string
  requestId: string
}

const endpoint = '/enrollment'
const receiptPattern = /^[\da-f]{8}-[\da-f]{4}-[\da-f]{4}-[\da-f]{4}-[\da-f]{12}$/i

export function isEnrollmentId(value: unknown): value is string {
  return typeof value === 'string' && receiptPattern.test(value)
}

function parseState(value: unknown): EnrollmentState {
  if (typeof value === 'object' && value !== null && 'state' in value) {
    if (value.state === 'pending' || value.state === 'provisioning' || value.state === 'active') {
      return value.state
    }
  }

  throw new InvalidApiResponseError()
}

export async function getEnrollmentAvailability(signal: AbortSignal): Promise<boolean> {
  const result = await httpRequest<unknown>(`${endpoint}/availability`, { signal })
  return typeof result === 'object' && result !== null && 'enabled' in result && result.enabled === true
}

export async function readEnrollmentInvitation(invitation: string, signal: AbortSignal): Promise<string> {
  const result = await httpRequest<unknown>(`${endpoint}/invitation`, {
    method: 'POST', body: { invitation }, signal,
  })
  if (typeof result === 'object' && result !== null && 'email' in result && typeof result.email === 'string') {
    return result.email
  }
  throw new InvalidApiResponseError()
}

export async function requestEnrollment(data: EnrollmentRequest): Promise<string> {
  const result = await httpRequest<unknown>(endpoint, { method: 'POST', body: data })
  if (typeof result === 'object' && result !== null && 'enrollmentId' in result && isEnrollmentId(result.enrollmentId)) {
    return result.enrollmentId
  }

  throw new InvalidApiResponseError()
}

export async function confirmEnrollment(id: string, code: string): Promise<Exclude<EnrollmentState, 'pending'>> {
  const state = parseState(await httpRequest<unknown>(`${endpoint}/${id}/confirm`, { method: 'POST', body: { code } }))
  if (state === 'pending') throw new InvalidApiResponseError()
  return state
}

export async function resendEnrollmentCode(id: string): Promise<void> {
  await httpRequest<unknown>(`${endpoint}/${id}/resend`, { method: 'POST' })
}

export async function getEnrollmentState(id: string, signal?: AbortSignal): Promise<EnrollmentState> {
  return parseState(await httpRequest<unknown>(`${endpoint}/${id}`, { signal }))
}
