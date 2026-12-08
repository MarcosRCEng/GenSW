import { fireEvent, render, screen, within } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import { describe, expect, it } from 'vitest'
import { navigationModules } from '../navigation/modules'
import { demoRecords, formatPreviewPrice } from '../preview/catalog'
import { PlanPreviewPage } from './PlanPreviewPage'

function renderPreview(path = '/conhecer') {
  render(<MemoryRouter initialEntries={[path]}><PlanPreviewPage /></MemoryRouter>)
}

describe('PlanPreviewPage', () => {
  it('shows example records for each available module and lets visitors inspect their details', () => {
    renderPreview()
    expect(Object.keys(demoRecords).sort()).toEqual(navigationModules.filter((module) => module.state === 'available').map((module) => module.id).sort())
    fireEvent.click(screen.getByRole('button', { name: /aurora/i }))
    expect(screen.getByText('154 g')).toBeVisible()
    fireEvent.change(screen.getByLabelText('Módulo de demonstração'), { target: { value: 'producao-animal' } })
    fireEvent.click(screen.getByRole('button', { name: /postura de aurora/i }))
    expect(screen.getByText('6,6 g')).toBeVisible()
    expect(screen.queryByText('154 g')).toBeNull()
  })

  it('enforces the simulated free cap and preserves each plan selection while comparing', () => {
    renderPreview()
    const moduleChoices = within(screen.getByRole('group', { name: 'Módulos disponíveis' }))
    const animals = moduleChoices.getByRole('checkbox', { name: /^Animais/ })
    const people = moduleChoices.getByRole('checkbox', { name: /^Pessoas/ })
    const taxonomy = moduleChoices.getByRole('checkbox', { name: /^Taxonomia/ })
    fireEvent.click(animals)
    fireEvent.click(people)
    expect(taxonomy).toBeDisabled()
    expect(moduleChoices.queryByRole('checkbox', { name: /^Financeiro/ })).toBeNull()
    expect(screen.getByText(/0 módulos restantes/)).toBeVisible()
    expect(screen.getByRole('complementary', { name: 'Anúncio demonstrativo' })).toBeVisible()

    fireEvent.click(screen.getByRole('radio', { name: /^Individual/ }))
    expect(taxonomy).toBeEnabled()
    expect(moduleChoices.getByRole('checkbox', { name: /^Financeiro/ })).toBeEnabled()
    expect(animals).not.toBeChecked()
    expect(screen.queryByRole('complementary')).toBeNull()
    fireEvent.click(screen.getByRole('radio', { name: /^Grátis/ }))
    expect(animals).toBeChecked()
    fireEvent.click(people)
    expect(taxonomy).toBeEnabled()
    expect(screen.getByText(/1 módulo restante/)).toBeVisible()
  })

  it('calculates the team discount per user plus the shared storage supplement', () => {
    renderPreview()
    fireEvent.click(screen.getByRole('radio', { name: /^Empresarial/ }))
    const summary = screen.getByRole('status', { name: 'Resumo da simulação' })
    const total = (cents: number) => within(summary).getByText((_content, element) =>
      element?.tagName === 'P' && element.textContent === `${formatPreviewPrice(cents)} / mês · simulação`,
    )
    expect(total(8260)).toBeVisible()
    fireEvent.change(screen.getByRole('combobox', { name: /módulos adicionais/i }), { target: { value: '1' } })
    fireEvent.change(screen.getByRole('combobox', { name: /armazenamento adicional/i }), { target: { value: '2' } })
    fireEvent.change(screen.getByRole('combobox', { name: 'Usuários' }), { target: { value: '3' } })
    expect(total(14610)).toBeVisible()
    fireEvent.change(screen.getByRole('combobox', { name: 'Configurar módulos de' }), { target: { value: '2' } })
    expect(screen.getByRole('combobox', { name: /módulos adicionais/i })).toHaveValue('0')
    expect(within(summary).getByText(/Usuário 2 · 6 módulos restantes · 10 GB/)).toBeVisible()
    fireEvent.change(screen.getByRole('combobox', { name: /módulos adicionais/i }), { target: { value: '2' } })
    expect(total(15450)).toBeVisible()
    fireEvent.change(screen.getByRole('combobox', { name: 'Configurar módulos de' }), { target: { value: '1' } })
    expect(screen.getByRole('combobox', { name: /módulos adicionais/i })).toHaveValue('1')
    expect(within(summary).getByText(/7 módulos restantes · 10 GB/)).toBeVisible()
  })

  it('returns an invitation only in the registration URL fragment', () => {
    renderPreview('/conhecer#convite=convite-exemplo')
    expect(screen.getByRole('link', { name: 'Voltar ao convite' })).toHaveAttribute('href', '/cadastro#convite=convite-exemplo')
  })
})
