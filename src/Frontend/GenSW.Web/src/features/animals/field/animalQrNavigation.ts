export const animalQrPath = '/animais/qr'

export function isAnimalQrToken(value: unknown): value is string {
  return typeof value === 'string' && value.length > 0 && value.length <= 256 && !/[^A-Za-z0-9_-]/.test(value)
}

export function animalQrDestination(token: string): string {
  return `${animalQrPath}#${token}`
}

export function destinationAfterLogin(hash: string): string {
  const token = hash.startsWith('#animal-qr=') ? hash.slice('#animal-qr='.length) : undefined
  return isAnimalQrToken(token) ? animalQrDestination(token) : '/'
}
