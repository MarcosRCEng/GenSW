import { useRef, type MouseEvent, type PointerEvent } from 'react'

const tapInterval = 350
const tapDistance = 24

type Tap = {
  link: HTMLAnchorElement
  x: number
  y: number
  time: number
}

function distance(tap: Tap, event: PointerEvent) {
  return Math.hypot(tap.x - event.clientX, tap.y - event.clientY)
}

export function useDoubleLinkActivation<Container extends HTMLElement>(
  linkFor: (target: EventTarget, container: Container) => HTMLAnchorElement | null | undefined,
) {
  const contact = useRef<(Tap & { pointerId: number }) | null>(null)
  const previousTap = useRef<Tap | null>(null)
  const touchActivated = useRef<Tap | null>(null)

  function cancelTap() {
    contact.current = previousTap.current = null
  }

  function onPointerDown(event: PointerEvent<Container>) {
    if (event.pointerType !== 'touch') return
    const link = event.isPrimary && !event.defaultPrevented && linkFor(event.target, event.currentTarget)
    if (!link) {
      cancelTap()
      return
    }
    contact.current = {
      link, x: event.clientX, y: event.clientY, time: event.timeStamp, pointerId: event.pointerId,
    }
  }

  function onPointerUp(event: PointerEvent<Container>) {
    if (event.pointerType !== 'touch') return
    const start = contact.current
    contact.current = null
    if (!start || start.pointerId !== event.pointerId || event.defaultPrevented ||
      start.link !== linkFor(event.target, event.currentTarget) ||
      event.timeStamp - start.time > tapInterval || distance(start, event) > tapDistance) {
      cancelTap()
      return
    }
    const previous = previousTap.current
    const currentTap = { link: start.link, x: event.clientX, y: event.clientY, time: event.timeStamp }
    if (previous?.link === start.link && event.timeStamp - previous.time <= tapInterval && distance(previous, event) <= tapDistance) {
      previousTap.current = null
      // Some browsers also send a native double click after a double tap.
      touchActivated.current = currentTap
      start.link.click()
    } else {
      previousTap.current = currentTap
    }
  }

  function onDoubleClick(event: MouseEvent<Container>) {
    if (event.defaultPrevented || event.button !== 0 || event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return
    const link = linkFor(event.target, event.currentTarget)
    if (!link) return
    const activated = touchActivated.current
    if (activated?.link === link && event.timeStamp - activated.time <= tapInterval) return
    link.click()
  }

  return { onDoubleClick, onPointerDown, onPointerUp, onPointerCancel: cancelTap }
}
