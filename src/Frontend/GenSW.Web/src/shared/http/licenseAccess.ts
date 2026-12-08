const licenseEvents = new EventTarget()
const accessDenied = 'access-denied'

export function reportLicenseAccessDenied() {
  licenseEvents.dispatchEvent(new Event(accessDenied))
}

export function subscribeToLicenseAccessDenied(listener: () => void) {
  licenseEvents.addEventListener(accessDenied, listener)
  return () => licenseEvents.removeEventListener(accessDenied, listener)
}
