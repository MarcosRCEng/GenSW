import { useEffect, useState } from 'react'
import { getEnrollmentAvailability } from '../services/enrollmentService'

export function useEnrollmentAvailability(): boolean | null {
  const [enabled, setEnabled] = useState<boolean | null>(null)

  useEffect(() => {
    const controller = new AbortController()

    void getEnrollmentAvailability(controller.signal).then(
      (result) => { if (!controller.signal.aborted) setEnabled(result) },
      () => { if (!controller.signal.aborted) setEnabled(false) },
    )

    return () => controller.abort()
  }, [])

  return enabled
}
